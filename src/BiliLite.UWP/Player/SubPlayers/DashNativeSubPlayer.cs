using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using BiliLite.Models.Common.Player;
using BiliLite.Models.Common.Video.PlayUrlInfos;
using BiliLite.Player.MediaInfos;
using BiliLite.Player.RangeDownload;
using BiliLite.Services;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.Web.Http;
using Windows.Storage;

namespace BiliLite.Player.SubPlayers
{
    public class DashNativeSubPlayer : ISubPlayer, IDisposable
    {
        private static readonly ILogger _logger = GlobalLogger.FromCurrentType();
        private readonly Panel m_playerHost;
        private readonly bool m_useSharedPlayerElement;
        private MediaPlayerElement m_playerElement;
        private MediaPlayer m_mediaPlayer;
        private MediaPlayer m_audioPlayer;
        private MediaTimelineController m_timelineController;
        private string m_url;
        private bool m_isBuffering;
        private double m_bufferCache;
        private double m_volume = 1;
        private bool m_isMuted;
        private MediaPlaybackState m_lastPlaybackState = MediaPlaybackState.None;
        private bool m_waitingForPlayableStatePromotion;

        // 多线程下载，未开启或地址不适用时为空
        private readonly List<MultiThreadRangeDownloader> m_rangeDownloaders = new List<MultiThreadRangeDownloader>();
        // 当前 AdaptiveMediaSource / 本地媒体的底层 MediaSource，释放时显式 Dispose，
        // 避免其内部 HttpClient 与 DownloadRequested 闭包只能等 GC 兜底
        private MediaSource m_currentMediaSource;
        private MediaSource m_currentAudioMediaSource;
        private HttpClient m_manifestHttpClient;

        public DashNativeSubPlayer(Panel playerHost, MediaPlayerElement sharedPlayerElement = null)
        {
            m_playerHost = playerHost;
            if (sharedPlayerElement != null)
            {
                m_playerElement = sharedPlayerElement;
                m_useSharedPlayerElement = true;
            }
        }

        public override RealPlayerType Type { get; } = RealPlayerType.Native;

        public override double Volume
        {
            get => m_mediaPlayer?.Volume ?? m_audioPlayer?.Volume ?? m_volume;
            set
            {
                m_volume = value;
                if (m_mediaPlayer != null)
                {
                    m_mediaPlayer.Volume = value;
                }

                if (m_audioPlayer != null)
                {
                    m_audioPlayer.Volume = value;
                }
            }
        }

        public override double Position => m_timelineController?.Position.TotalSeconds
            ?? m_mediaPlayer?.PlaybackSession?.Position.TotalSeconds
            ?? m_audioPlayer?.PlaybackSession?.Position.TotalSeconds
            ?? 0;

        public override FrameworkElement PlayerView => m_playerElement;

        public override double Duration
        {
            get
            {
                var duration = m_mediaPlayer?.PlaybackSession?.NaturalDuration.TotalSeconds
                               ?? m_audioPlayer?.PlaybackSession?.NaturalDuration.TotalSeconds
                               ?? 0;
                return duration > 0 ? duration : base.Duration;
            }
        }

        public override bool IsMuted
        {
            get => m_isMuted;
            set
            {
                m_isMuted = value;
                if (m_mediaPlayer != null)
                {
                    m_mediaPlayer.IsMuted = value;
                }

                if (m_audioPlayer != null)
                {
                    m_audioPlayer.IsMuted = value;
                }
            }
        }

        public override bool IsBuffering => m_isBuffering;

        public override double BufferCache => m_bufferCache;

        public override event EventHandler MediaOpened;
        public override event EventHandler MediaEnded;
        public override event EventHandler BufferingStarted;
        public override event EventHandler BufferingEnded;
        public override event EventHandler<double> PositionChanged;

        public override CollectInfo GetCollectInfo()
        {
            return new CollectInfo()
            {
                Data = new MediaPlayerCollectInfoData
                {
                    MediaPlayer = m_mediaPlayer,
                },
                RealPlayInfo = m_realPlayInfo,
                Type = "DashNative",
                Url = m_url,
            };
        }

        public override async Task Load()
        {
            if (m_realPlayInfo?.DashInfo?.Video?.Url == null)
            {
                EmitError(PlayerError.PlayerErrorCode.PlayUrlError, "Dash 视频地址为空", PlayerError.RetryStrategy.NoRetry);
                return;
            }

            m_url = m_realPlayInfo.DashInfo.Video.Url;
            _logger.Info(
                $"DashNative.Load start: isLocal={m_realPlayInfo?.IsLocal}, videoUrl={SanitizeUrl(m_realPlayInfo?.DashInfo?.Video?.Url)}, audioUrl={SanitizeUrl(m_realPlayInfo?.DashInfo?.Audio?.Url)}");
            await StopCore(detachElement: false);

            var audioUrl = m_realPlayInfo.DashInfo.Audio?.Url;
            var shouldUseDualPlayers = !string.IsNullOrWhiteSpace(audioUrl)
                && (m_realPlayInfo.IsLocal || IsLocalPathOrFileUri(audioUrl));
            if (shouldUseDualPlayers)
            {
                await LoadDashWithDualPlayersAsync();
                await SetRate(m_rate);
                return;
            }

            m_mediaPlayer = CreateVideoPlayer(autoPlay: m_realPlayInfo?.IsAutoPlay == true, trackBuffering: true);

            if (m_realPlayInfo.IsLocal)
            {
                var videoFile = await LoadLocalFileAsync(m_url);
                var videoBasicProperties = await videoFile.GetBasicPropertiesAsync();
                _logger.Info(
                    $"DashNative.Load local single source: videoPath={videoFile.Path}, videoType={videoFile.FileType}, videoSize={videoBasicProperties.Size}, audioUrl={SanitizeUrl(m_realPlayInfo.DashInfo.Audio?.Url)}");
                m_currentMediaSource = MediaSource.CreateFromStorageFile(videoFile);
                m_mediaPlayer.Source = await VideoPlayer.CreateSystemMediaPlaybackItemAsync(
                    m_currentMediaSource, m_realPlayInfo);
            }
            else
            {
                var adaptiveMediaSource = await CreateAdaptiveMediaSource(m_realPlayInfo.DashInfo, m_realPlayInfo.UserAgent, m_realPlayInfo.Referer);
                if (adaptiveMediaSource != null)
                {
                    m_currentMediaSource = MediaSource.CreateFromAdaptiveMediaSource(adaptiveMediaSource);
                    m_mediaPlayer.Source = await VideoPlayer.CreateSystemMediaPlaybackItemAsync(
                        m_currentMediaSource, m_realPlayInfo);
                }
                else
                {
                    _logger.Warn($"DashNative 自建 MPD 失败，回退直连视频流: url={SanitizeUrl(m_url)}");
                    m_currentMediaSource = MediaSource.CreateFromUri(new Uri(m_url));
                    m_mediaPlayer.Source = await VideoPlayer.CreateSystemMediaPlaybackItemAsync(
                        m_currentMediaSource, m_realPlayInfo);
                }
            }

            _logger.Info($"DashNative.Load source assigned: isLocal={m_realPlayInfo?.IsLocal}, sourceNull={m_mediaPlayer.Source == null}");

            Volume = m_volume;
            IsMuted = m_isMuted;
            await SetRate(m_rate);
        }

        private async Task<AdaptiveMediaSource> CreateAdaptiveMediaSource(BiliDashPlayUrlInfo dashInfo, string userAgent, string referer)
        {
            try
            {
                m_manifestHttpClient?.Dispose();
                m_manifestHttpClient = new HttpClient();
                var httpClient = m_manifestHttpClient;
                if (!string.IsNullOrWhiteSpace(userAgent))
                {
                    httpClient.DefaultRequestHeaders.Add("User-Agent", userAgent);
                }

                if (!string.IsNullOrWhiteSpace(referer))
                {
                    httpClient.DefaultRequestHeaders.Add("Referer", referer);
                }

                var mpdStr = BuildDashMpd(dashInfo);
                var stream = new MemoryStream(Encoding.UTF8.GetBytes(mpdStr)).AsInputStream();
                var source = await AdaptiveMediaSource.CreateFromStreamAsync(
                    stream,
                    new Uri(dashInfo.Video.Url),
                    "application/dash+xml",
                    httpClient);

                if (source.Status != AdaptiveMediaSourceCreationStatus.Success)
                {
                    _logger.Warn($"DashNative 创建 AdaptiveMediaSource 失败: status={source.Status}, url={SanitizeUrl(dashInfo?.Video?.Url)}");
                    return null;
                }

                source.MediaSource.AdvancedSettings.AllSegmentsIndependent = true;

                // 多线程下载：未开启或地址不适用时两个下载器都是 null，行为与原来一致
                var audioUrl = dashInfo.Audio?.Url;
                var videoRangeDownloader = MultiThreadRangeDownloader.TryCreate(dashInfo.Video, userAgent, referer);
                var audioRangeDownloader = MultiThreadRangeDownloader.TryCreate(dashInfo.Audio, userAgent, referer);
                if (videoRangeDownloader != null)
                {
                    m_rangeDownloaders.Add(videoRangeDownloader);
                }

                if (audioRangeDownloader != null)
                {
                    m_rangeDownloaders.Add(audioRangeDownloader);
                }

                if (videoRangeDownloader != null || audioRangeDownloader != null)
                {
                    _logger.Info($"DashNative 多线程下载已启用: video={videoRangeDownloader != null}, audio={audioRangeDownloader != null}");
                }

                var hasAudio = !string.IsNullOrWhiteSpace(audioUrl);
                if (hasAudio || videoRangeDownloader != null || audioRangeDownloader != null)
                {
                    source.MediaSource.DownloadRequested += (sender, args) =>
                    {
                        var isAudio = args.ResourceContentType == "audio/mp4";
                        if (isAudio && hasAudio)
                        {
                            args.Result.ResourceUri = new Uri(audioUrl);
                        }

                        (isAudio ? audioRangeDownloader : videoRangeDownloader)?.HandleDownloadRequested(args);
                    };
                }

                return source.MediaSource;
            }
            catch (Exception ex)
            {
                _logger.Error($"DashNative 创建 AdaptiveMediaSource 异常: url={SanitizeUrl(dashInfo?.Video?.Url)}", ex);
                return null;
            }
        }

        /// <summary>
        /// 释放多线程下载器。要等播放器的 Source 释放之后再调用，避免请求落在已释放的下载器上
        /// </summary>
        private void DisposeRangeDownloaders()
        {
            if (m_rangeDownloaders.Count > 0)
            {
                _logger.Info($"DashNative 释放 {m_rangeDownloaders.Count} 个多线程下载器");
            }
            foreach (var rangeDownloader in m_rangeDownloaders)
            {
                rangeDownloader.Dispose();
            }

            m_rangeDownloaders.Clear();
        }

        public void Dispose()
        {
            DisposeRangeDownloaders();
        }

        private static string SanitizeUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return "null";
            }

            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return $"{uri.Scheme}://{uri.Host}{uri.AbsolutePath}";
            }

            return "invalid_url";
        }

        private static string BuildDashMpd(BiliDashPlayUrlInfo dashInfo)
        {
            if (!string.IsNullOrWhiteSpace(dashInfo?.Audio?.Url))
            {
                return $@"<MPD xmlns=""urn:mpeg:DASH:schema:MPD:2011"" profiles=""urn:mpeg:dash:profile:isoff-on-demand:2011"" type=""static"">
  <Period start=""PT0S"">
    <AdaptationSet>
      <ContentComponent contentType=""video"" id=""1"" />
      <Representation bandwidth=""{dashInfo.Video.BandWidth}"" codecs=""{dashInfo.Video.Codecs}"" height=""{dashInfo.Video.Height}"" id=""{dashInfo.Video.ID}"" mimeType=""{dashInfo.Video.MimeType}"" width=""{dashInfo.Video.Width}"" startWithSap=""{dashInfo.Video.StartWithSap}"">
        <BaseURL></BaseURL>
        <SegmentBase indexRange=""{dashInfo.Video.SegmentBaseIndexRange}"">
          <Initialization range=""{dashInfo.Video.SegmentBaseInitialization}"" />
        </SegmentBase>
      </Representation>
    </AdaptationSet>
    <AdaptationSet>
      <ContentComponent contentType=""audio"" id=""2"" />
      <Representation bandwidth=""{dashInfo.Audio.BandWidth}"" codecs=""{dashInfo.Audio.Codecs}"" id=""{dashInfo.Audio.ID}"" mimeType=""{dashInfo.Audio.MimeType}"">
        <BaseURL></BaseURL>
        <SegmentBase indexRange=""{dashInfo.Audio.SegmentBaseIndexRange}"">
          <Initialization range=""{dashInfo.Audio.SegmentBaseInitialization}"" />
        </SegmentBase>
      </Representation>
    </AdaptationSet>
  </Period>
</MPD>";
            }

            return $@"<MPD xmlns=""urn:mpeg:DASH:schema:MPD:2011"" profiles=""urn:mpeg:dash:profile:isoff-on-demand:2011"" type=""static"">
  <Period start=""PT0S"">
    <AdaptationSet>
      <ContentComponent contentType=""video"" id=""1"" />
      <Representation bandwidth=""{dashInfo.Video.BandWidth}"" codecs=""{dashInfo.Video.Codecs}"" height=""{dashInfo.Video.Height}"" id=""{dashInfo.Video.ID}"" mimeType=""{dashInfo.Video.MimeType}"" width=""{dashInfo.Video.Width}"" startWithSap=""{dashInfo.Video.StartWithSap}"">
        <BaseURL></BaseURL>
        <SegmentBase indexRange=""{dashInfo.Video.SegmentBaseIndexRange}"">
          <Initialization range=""{dashInfo.Video.SegmentBaseInitialization}"" />
        </SegmentBase>
      </Representation>
    </AdaptationSet>
  </Period>
</MPD>";
        }

        public override async Task Buff()
        {
        }

        public override async Task Play()
        {
            await RunOnUiThreadAsync(() =>
            {
                EnsurePlayerElement();
                _logger.Info(
                    $"DashNative.Play: elementHasPlayer={m_playerElement.MediaPlayer != null}, samePlayer={ReferenceEquals(m_playerElement.MediaPlayer, m_mediaPlayer)}, hasAudioPlayer={m_audioPlayer != null}, visibility={m_playerElement.Visibility}, width={m_playerElement.ActualWidth}, height={m_playerElement.ActualHeight}");
                if (!AttachPlayerElement())
                {
                    _logger.Warn("DashNative.Play: attach player element failed, skip this play cycle");
                    return;
                }

                if (m_playerElement.MediaPlayer != m_mediaPlayer)
                {
                    m_playerElement.SetMediaPlayer(m_mediaPlayer);
                    _logger.Info("DashNative.Play: MediaPlayerElement.SetMediaPlayer completed");
                }

                if (m_timelineController != null)
                {
                    if (m_timelineController.State == MediaTimelineControllerState.Paused)
                    {
                        m_timelineController.Resume();
                    }
                    else
                    {
                        m_timelineController.Start();
                    }
                }
                else
                {
                    m_mediaPlayer?.Play();
                }

                _logger.Info($"DashNative.Play: playbackState={m_mediaPlayer?.PlaybackSession?.PlaybackState}, autoPlay={m_mediaPlayer?.AutoPlay}");
            });
        }

        public override async Task Stop()
        {
            await StopCore(detachElement: !m_useSharedPlayerElement);
        }

        public override async Task Fault()
        {
            await StopCore(detachElement: !m_useSharedPlayerElement);
        }

        public override async Task Pause()
        {
            if (m_timelineController != null)
            {
                m_timelineController.Pause();
                return;
            }

            m_mediaPlayer?.Pause();
        }

        public override async Task Resume()
        {
            await RunOnUiThreadAsync(() =>
            {
                EnsurePlayerElement();
                if (!AttachPlayerElement())
                {
                    _logger.Warn("DashNative.Resume: attach player element failed, skip resume bind");
                    return;
                }

                if (m_playerElement.MediaPlayer != m_mediaPlayer)
                {
                    m_playerElement.SetMediaPlayer(m_mediaPlayer);
                }
            });

            if (m_timelineController != null)
            {
                if (m_timelineController.State == MediaTimelineControllerState.Paused)
                {
                    m_timelineController.Resume();
                }
                else
                {
                    m_timelineController.Start();
                }

                return;
            }

            m_mediaPlayer?.Play();
        }

        public override async Task SetRate(double value)
        {
            m_rate = value;
            if (m_timelineController != null)
            {
                m_timelineController.ClockRate = value;
                return;
            }

            if (m_mediaPlayer?.PlaybackSession != null)
            {
                m_mediaPlayer.PlaybackSession.PlaybackRate = value;
            }
        }

        public override async Task SetPosition(double value)
        {
            value = NormalizeSeekPosition(value);
            if (m_timelineController != null)
            {
                _logger.Debug($"DashNative.SetPosition(timeline): position={value:F3}, duration={Duration:F3}, " +
                              $"state={m_timelineController.State}, clockRate={m_timelineController.ClockRate}");
                try
                {
                    m_timelineController.Position = TimeSpan.FromSeconds(value);
                }
                catch (Exception ex)
                {
                    // 只记录再抛出：TimelineController.Position 仍然拒绝该值时就是这句 E_INVALIDARG
                    _logger.Error($"DashNative.SetPosition(timeline) 失败: position={value:F3}, duration={Duration:F3}, " +
                                  $"HResult=0x{ex.HResult:X8}, {ex.Message}", ex);
                    throw;
                }

                return;
            }

            if (m_mediaPlayer?.PlaybackSession != null)
            {
                _logger.Debug($"DashNative.SetPosition(session): position={value:F3}, duration={Duration:F3}, " +
                              $"state={m_mediaPlayer.PlaybackSession.PlaybackState}, canSeek={m_mediaPlayer.PlaybackSession.CanSeek}");
                try
                {
                    m_mediaPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(value);
                }
                catch (Exception ex)
                {
                    // 定位用：只记录再抛出，PlaybackSession.Position 越界时就是这句 E_INVALIDARG
                    _logger.Error($"DashNative.SetPosition(session) 失败: position={value:F3}, duration={Duration:F3}, " +
                                  $"HResult=0x{ex.HResult:X8}, {ex.Message}", ex);
                    throw;
                }

                return;
            }

            _logger.Warn($"DashNative.SetPosition: 播放器未就绪，忽略 position={value:F3}");
        }

        private async Task StopCore(bool detachElement = true)
        {
            var hasTimelineController = m_timelineController != null;
            if (m_timelineController != null)
            {
                TryRun("DashNative StopCore timeline", () => m_timelineController.Pause());
            }

            // 必须先解绑显示控件再释放播放器：反过来控件会继续持有已释放的播放器，
            // 关闭/切换标签页后最后的画面会残留在其它页面上（见 #1498）
            await RunOnUiThreadAsync(() =>
            {
                m_playerElement?.SetMediaPlayer(null);
            });

            if (m_audioPlayer != null)
            {
                var audioPlayer = m_audioPlayer;
                m_audioPlayer = null;
                TryRun("DashNative StopCore audio", () =>
                {
                    if (hasTimelineController)
                    {
                        audioPlayer.TimelineController = null;
                    }
                    else
                    {
                        audioPlayer.Pause();
                    }
                    audioPlayer.Source = null;
                });
                TryRun("DashNative StopCore audio events", () =>
                {
                    audioPlayer.MediaFailed -= AudioPlayerOnMediaFailed;
                    audioPlayer.PlaybackSession.BufferingStarted -= PlaybackSessionOnBufferingStarted;
                    audioPlayer.PlaybackSession.BufferingProgressChanged -= PlaybackSessionOnBufferingProgressChanged;
                    audioPlayer.PlaybackSession.BufferingEnded -= PlaybackSessionOnBufferingEnded;
                });
                TryRun("DashNative StopCore audio dispose", () => audioPlayer.Dispose());
            }

            if (m_mediaPlayer != null)
            {
                var mediaPlayer = m_mediaPlayer;
                m_mediaPlayer = null;
                TryRun("DashNative StopCore video", () =>
                {
                    if (hasTimelineController)
                    {
                        mediaPlayer.TimelineController = null;
                    }
                    else
                    {
                        mediaPlayer.Pause();
                    }
                    mediaPlayer.Source = null;
                });
                TryRun("DashNative StopCore video events", () =>
                {
                    mediaPlayer.MediaOpened -= MediaPlayerOnMediaOpened;
                    mediaPlayer.MediaEnded -= MediaPlayerOnMediaEnded;
                    mediaPlayer.MediaFailed -= MediaPlayerOnMediaFailed;
                    mediaPlayer.PlaybackSession.PlaybackStateChanged -= PlaybackSessionOnPlaybackStateChanged;
                    mediaPlayer.PlaybackSession.BufferingStarted -= PlaybackSessionOnBufferingStarted;
                    mediaPlayer.PlaybackSession.BufferingProgressChanged -= PlaybackSessionOnBufferingProgressChanged;
                    mediaPlayer.PlaybackSession.BufferingEnded -= PlaybackSessionOnBufferingEnded;
                    mediaPlayer.PlaybackSession.PositionChanged -= PlaybackSessionOnPositionChanged;
                });
                TryRun("DashNative StopCore video dispose", () => mediaPlayer.Dispose());
            }

            // 播放器的 Source 已经释放，再释放底层 MediaSource 与多线程下载器
            DisposeMediaResources();
            DisposeRangeDownloaders();

            m_timelineController = null;
            m_isBuffering = false;
            m_bufferCache = 0;
            m_lastPlaybackState = MediaPlaybackState.None;
            m_waitingForPlayableStatePromotion = false;
            await RunOnUiThreadAsync(() =>
            {
                if (m_playerElement == null || !detachElement)
                {
                    return;
                }

                try
                {
                    m_playerHost?.Children.Remove(m_playerElement);
                }
                catch (Exception ex)
                {
                    _logger.Warn($"DashNative.StopCore remove element failed: {ex.Message}");
                }
            });
        }

        private void DisposeMediaResources()
        {
            DisposeMediaSource(ref m_currentMediaSource);
            DisposeMediaSource(ref m_currentAudioMediaSource);
            if (m_manifestHttpClient != null)
            {
                var httpClient = m_manifestHttpClient;
                m_manifestHttpClient = null;
                TryRun("DashNative 释放 MPD HttpClient", () => httpClient.Dispose());
            }
        }

        private void DisposeMediaSource(ref MediaSource mediaSource)
        {
            var source = mediaSource;
            mediaSource = null;
            if (source == null) return;
            TryRun("DashNative 释放 MediaSource", () => source.Dispose());
        }

        private void TryRun(string stage, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _logger.Warn($"{stage}: {ex.Message}");
            }
        }

        private void PlaybackSessionOnPositionChanged(MediaPlaybackSession sender, object args)
        {
            var position = sender?.Position.TotalSeconds ?? 0;
            PositionChanged?.Invoke(this, position);
        }

        private void PlaybackSessionOnPlaybackStateChanged(MediaPlaybackSession sender, object args)
        {
            m_lastPlaybackState = sender?.PlaybackState ?? MediaPlaybackState.None;
            var buffer = TryGetBufferingProgress(sender);
            _logger.Info(
                $"DashNative.PlaybackStateChanged: state={sender?.PlaybackState}, position={sender?.Position.TotalSeconds}, naturalDuration={sender?.NaturalDuration.TotalSeconds}, buffer={buffer}");

            TryPromotePlayableStateAfterBuffering(sender, "PlaybackStateChanged");
        }

        private void PlaybackSessionOnBufferingStarted(MediaPlaybackSession sender, object args)
        {
            m_isBuffering = true;
            m_waitingForPlayableStatePromotion = true;
            BufferingStarted?.Invoke(this, EventArgs.Empty);
        }

        private void PlaybackSessionOnBufferingProgressChanged(MediaPlaybackSession sender, object args)
        {
            m_bufferCache = TryGetBufferingProgress(sender);
            EmitBufferCacheChanged(m_bufferCache);
        }

        private static double TryGetBufferingProgress(MediaPlaybackSession session)
        {
            if (session == null)
            {
                return 0;
            }

            try
            {
                return session.BufferingProgress;
            }
            catch
            {
                return 0;
            }
        }

        private void PlaybackSessionOnBufferingEnded(MediaPlaybackSession sender, object args)
        {
            m_isBuffering = false;
            m_bufferCache = 1;
            m_waitingForPlayableStatePromotion = false;
            EmitBufferCacheChanged(m_bufferCache);
            BufferingEnded?.Invoke(this, EventArgs.Empty);
        }

        // Native DASH 偶发会先收到 Paused/Playing，再收到 MediaOpened。
        // 外层此时会在 MediaOpened 里把 PlayState 推到 Buffering，所以这里只在确认底层已可播后补一次 BufferingEnded。
        private void TryPromotePlayableStateAfterBuffering(MediaPlaybackSession session, string source)
        {
            if (!m_waitingForPlayableStatePromotion || session == null)
            {
                return;
            }

            var playbackState = session.PlaybackState;
            if (playbackState != MediaPlaybackState.Playing &&
                playbackState != MediaPlaybackState.Paused &&
                (m_lastPlaybackState == MediaPlaybackState.Playing || m_lastPlaybackState == MediaPlaybackState.Paused))
            {
                playbackState = m_lastPlaybackState;
            }

            var hasOpened = session.NaturalDuration > TimeSpan.Zero;
            var isPlayableState = playbackState == MediaPlaybackState.Playing ||
                                  playbackState == MediaPlaybackState.Paused;
            if (!hasOpened || !isPlayableState)
            {
                return;
            }

            _logger.Info(
                $"DashNative.{source} fallback BufferingEnded: state={playbackState}, position={session.Position.TotalSeconds}, duration={session.NaturalDuration.TotalSeconds}");
            PlaybackSessionOnBufferingEnded(session, EventArgs.Empty);
        }

        private void SchedulePlayableStatePromotionAfterMediaOpened(MediaPlaybackSession session)
        {
            _ = RunOnUiThreadAsync(async () =>
            {
                await Task.Yield();

                var playbackSession = m_mediaPlayer?.PlaybackSession ?? session;
                if (playbackSession == null)
                {
                    return;
                }

                // MediaOpened 的订阅方会先把外层状态推进到 Buffering，下一拍再根据底层实际播放态决定是否补结束事件。
                if (playbackSession.PlaybackState == MediaPlaybackState.None)
                {
                    playbackSession = session;
                }

                TryPromotePlayableStateAfterBuffering(playbackSession, "MediaOpened");
            });
        }

        public override async Task SetRatioMode(int mode)
        {
            await RunOnUiThreadAsync(() =>
            {
                EnsurePlayerElement();
                VideoPlayer.ApplyStretch(m_playerElement, m_realPlayInfo, mode);
            });
        }

        public override async Task SetVideoEnable(bool enable)
        {
            await RunOnUiThreadAsync(() =>
            {
                EnsurePlayerElement();
                m_playerElement.Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
                if (enable)
                {
                    // 恢复画面：重新挂回 timeline，由控制器统一驱动音画
                    if (m_mediaPlayer != null && m_timelineController != null
                        && !ReferenceEquals(m_mediaPlayer.TimelineController, m_timelineController))
                    {
                        m_mediaPlayer.TimelineController = m_timelineController;
                    }
                    return;
                }

                // 音视频是两条独立 MediaPlayer，由同一个 timeline 控制器驱动。
                // 仅音频时只停视频那一路：先解绑 timeline 再暂停，音频与 timeline 继续推进。
                if (m_mediaPlayer != null && m_timelineController != null
                    && ReferenceEquals(m_mediaPlayer.TimelineController, m_timelineController))
                {
                    m_mediaPlayer.TimelineController = null;
                    m_mediaPlayer.Pause();
                }
            });
        }

        private MediaPlayer CreateVideoPlayer(bool autoPlay, bool trackBuffering)
        {
            var mediaPlayer = new MediaPlayer();
            mediaPlayer.AutoPlay = autoPlay;
            mediaPlayer.MediaOpened += MediaPlayerOnMediaOpened;
            mediaPlayer.MediaEnded += MediaPlayerOnMediaEnded;
            mediaPlayer.MediaFailed += MediaPlayerOnMediaFailed;
            mediaPlayer.PlaybackSession.PlaybackStateChanged += PlaybackSessionOnPlaybackStateChanged;
            if (trackBuffering)
            {
                mediaPlayer.PlaybackSession.BufferingStarted += PlaybackSessionOnBufferingStarted;
                mediaPlayer.PlaybackSession.BufferingProgressChanged += PlaybackSessionOnBufferingProgressChanged;
                mediaPlayer.PlaybackSession.BufferingEnded += PlaybackSessionOnBufferingEnded;
            }

            mediaPlayer.PlaybackSession.PositionChanged += PlaybackSessionOnPositionChanged;
            return mediaPlayer;
        }

        private void EnsurePlayerElement()
        {
            if (m_playerElement != null)
            {
                return;
            }

            m_playerElement = new MediaPlayerElement
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Width = double.NaN,
                Height = double.NaN,
            };
        }

        private bool AttachPlayerElement()
        {
            EnsurePlayerElement();
            if (m_playerHost == null)
            {
                return false;
            }

            if (m_playerElement.Parent == m_playerHost || m_playerHost.Children.Contains(m_playerElement))
            {
                return true;
            }

            if (m_useSharedPlayerElement)
            {
                _logger.Warn("DashNative.AttachPlayerElement shared element missing from host; skip dynamic insert");
                return false;
            }

            if (m_playerElement.Parent is Panel oldParent)
            {
                try
                {
                    oldParent.Children.Remove(m_playerElement);
                }
                catch (Exception ex)
                {
                    _logger.Warn($"DashNative.AttachPlayerElement remove old parent failed: {ex.Message}");
                }
            }

            try
            {
                m_playerHost.Children.Insert(0, m_playerElement);
                return true;
            }
            catch (Exception ex)
            {
                _logger.Warn($"DashNative.AttachPlayerElement Insert failed, fallback to Add: {ex.Message}");
                try
                {
                    if (!m_playerHost.Children.Contains(m_playerElement))
                    {
                        m_playerHost.Children.Add(m_playerElement);
                    }
                    return m_playerElement.Parent == m_playerHost || m_playerHost.Children.Contains(m_playerElement);
                }
                catch (Exception addEx)
                {
                    _logger.Warn($"DashNative.AttachPlayerElement fallback Add failed: {addEx.Message}");
                    return false;
                }
            }
        }

        private async Task LoadDashWithDualPlayersAsync()
        {
            var videoUrl = m_realPlayInfo.DashInfo.Video.Url;
            var audioUrl = m_realPlayInfo.DashInfo.Audio.Url;
            var isVideoLocal = IsLocalPathOrFileUri(videoUrl);
            var isAudioLocal = IsLocalPathOrFileUri(audioUrl);
            StorageFile videoFile = null;
            StorageFile audioFile = null;

            if (isVideoLocal)
            {
                videoFile = await LoadLocalFileAsync(videoUrl);
            }

            if (isAudioLocal)
            {
                audioFile = await LoadLocalFileAsync(audioUrl);
            }

            var videoBasicProperties = videoFile == null ? null : await videoFile.GetBasicPropertiesAsync();
            var audioBasicProperties = await audioFile.GetBasicPropertiesAsync();

            _logger.Info(
                $"DashNative.Load dual source: videoUrl={SanitizeUrl(videoUrl)}, videoPath={(videoFile?.Path ?? "remote")}, videoType={(videoFile?.FileType ?? "remote")}, videoSize={(videoBasicProperties?.Size ?? 0)}, audioPath={audioFile.Path}, audioType={audioFile.FileType}, audioSize={audioBasicProperties.Size}");

            m_mediaPlayer = CreateVideoPlayer(autoPlay: false, trackBuffering: !isVideoLocal);
            m_audioPlayer = new MediaPlayer();
            m_audioPlayer.AutoPlay = false;
            m_audioPlayer.MediaFailed += AudioPlayerOnMediaFailed;
            if (isVideoLocal)
            {
                m_audioPlayer.PlaybackSession.BufferingStarted += PlaybackSessionOnBufferingStarted;
                m_audioPlayer.PlaybackSession.BufferingProgressChanged += PlaybackSessionOnBufferingProgressChanged;
                m_audioPlayer.PlaybackSession.BufferingEnded += PlaybackSessionOnBufferingEnded;
            }

            m_timelineController = new MediaTimelineController();
            m_mediaPlayer.TimelineController = m_timelineController;
            m_audioPlayer.TimelineController = m_timelineController;

            if (isVideoLocal)
            {
                m_currentMediaSource = MediaSource.CreateFromStorageFile(videoFile);
                m_mediaPlayer.Source = await VideoPlayer.CreateSystemMediaPlaybackItemAsync(
                    m_currentMediaSource, m_realPlayInfo);
                _logger.Info($"DashNative.Load dual video source: local file path={videoFile.Path}, type={videoFile.FileType}");
            }
            else
            {
                // In dual-player mode (remote video + local audio), keep header-aware loading path for remote video.
                var videoOnlyDashInfo = CloneDashInfoWithoutAudio(m_realPlayInfo.DashInfo);
                var adaptiveMediaSource = await CreateAdaptiveMediaSource(videoOnlyDashInfo, m_realPlayInfo.UserAgent, m_realPlayInfo.Referer);
                if (adaptiveMediaSource != null)
                {
                    m_currentMediaSource = MediaSource.CreateFromAdaptiveMediaSource(adaptiveMediaSource);
                    m_mediaPlayer.Source = await VideoPlayer.CreateSystemMediaPlaybackItemAsync(
                        m_currentMediaSource, m_realPlayInfo);
                    _logger.Info(
                        $"DashNative.Load dual video source: adaptive source created, videoUrl={SanitizeUrl(videoUrl)}, hasUserAgent={!string.IsNullOrWhiteSpace(m_realPlayInfo?.UserAgent)}, hasReferer={!string.IsNullOrWhiteSpace(m_realPlayInfo?.Referer)}");
                }
                else
                {
                    _logger.Warn(
                        $"DashNative.Load dual video source: adaptive source failed, fallback CreateFromUri, videoUrl={SanitizeUrl(videoUrl)}");
                    m_currentMediaSource = MediaSource.CreateFromUri(new Uri(videoUrl));
                    m_mediaPlayer.Source = await VideoPlayer.CreateSystemMediaPlaybackItemAsync(
                        m_currentMediaSource, m_realPlayInfo);
                }
            }

            m_currentAudioMediaSource = MediaSource.CreateFromStorageFile(audioFile);
            m_audioPlayer.Source = await VideoPlayer.CreateSystemMediaPlaybackItemAsync(
                m_currentAudioMediaSource, m_realPlayInfo);

            Volume = m_volume;
            IsMuted = m_isMuted;
        }

        private static BiliDashPlayUrlInfo CloneDashInfoWithoutAudio(BiliDashPlayUrlInfo source)
        {
            if (source == null)
            {
                return null;
            }

            return new BiliDashPlayUrlInfo
            {
                Duration = source.Duration,
                MinBufferTime = source.MinBufferTime,
                Video = source.Video,
                Audio = null,
            };
        }

        private static async Task<StorageFile> LoadLocalFileAsync(string url)
        {
            var localPath = NormalizeLocalPath(url);
            return await StorageFile.GetFileFromPathAsync(localPath);
        }

        private static bool IsLocalPathOrFileUri(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }

            if (Path.IsPathRooted(url))
            {
                return true;
            }

            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile;
        }

        private static string NormalizeLocalPath(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                return uri.LocalPath;
            }

            return url;
        }

        public override async Task<byte[]> CaptureAsync()
        {
            byte[] result = null;
            await RunOnUiThreadAsync(async () =>
            {
                result = await VideoPlayer.RenderElementToPngBytesAsync(m_playerElement, 96);
            });
            return result;
        }

        private async Task RunOnUiThreadAsync(Action action)
        {
            if (action == null)
            {
                return;
            }

            var dispatcher = m_playerHost?.Dispatcher ?? m_playerElement?.Dispatcher;
            if (dispatcher == null)
            {
                action();
                return;
            }

            if (dispatcher.HasThreadAccess)
            {
                action();
                return;
            }

            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => action());
        }

        private async Task RunOnUiThreadAsync(Func<Task> action)
        {
            if (action == null)
            {
                return;
            }

            Task innerTask = null;
            await RunOnUiThreadAsync(() =>
            {
                innerTask = action();
            });

            if (innerTask != null)
            {
                await innerTask;
            }
        }

        private void AudioPlayerOnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            _logger.Error(
                $"DashNative Audio MediaFailed: error={args?.Error}, errorMessage={args?.ErrorMessage}, extendedErrorCode={args?.ExtendedErrorCode}, url={SanitizeUrl(m_realPlayInfo?.DashInfo?.Audio?.Url)}");
            EmitError(PlayerError.PlayerErrorCode.NeedUseOtherPlayerError, args.ErrorMessage, PlayerError.RetryStrategy.Normal);
        }

        private void MediaPlayerOnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            _logger.Error(
                $"DashNative MediaFailed: error={args?.Error}, errorMessage={args?.ErrorMessage}, extendedErrorCode={args?.ExtendedErrorCode}, url={SanitizeUrl(m_url)}");
            EmitError(PlayerError.PlayerErrorCode.NeedUseOtherPlayerError, args.ErrorMessage, PlayerError.RetryStrategy.Normal);
        }

        private void MediaPlayerOnMediaEnded(MediaPlayer sender, object args)
        {
            MediaEnded?.Invoke(this, EventArgs.Empty);
        }

        private void MediaPlayerOnMediaOpened(MediaPlayer sender, object args)
        {
            _ = RunOnUiThreadAsync(() =>
            {
                m_waitingForPlayableStatePromotion = true;
                _logger.Info(
                $"DashNative.MediaOpened: video={sender?.PlaybackSession?.NaturalVideoWidth}x{sender?.PlaybackSession?.NaturalVideoHeight}, duration={sender?.PlaybackSession?.NaturalDuration.TotalSeconds}, position={sender?.PlaybackSession?.Position.TotalSeconds}, elementVisibility={m_playerElement?.Visibility}, elementSize={m_playerElement?.ActualWidth}x{m_playerElement?.ActualHeight}");
                MediaOpened?.Invoke(this, EventArgs.Empty);
                SchedulePlayableStatePromotionAfterMediaOpened(sender?.PlaybackSession);
            });
        }
    }
}
