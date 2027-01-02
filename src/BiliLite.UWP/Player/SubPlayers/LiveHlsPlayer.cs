using System;
using FFmpegInteropX;
using System.Threading.Tasks;
using Windows.Media.Playback;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using BiliLite.Models.Common.Player;
using BiliLite.Player.SubPlayers;
using BiliLite.Player.MediaInfos;
using System.Linq;
using BiliLite.Models.Common;
using BiliLite.Services;

namespace BiliLite.Player
{
    public class LiveHlsPlayer : ISubPlayer
    {
        private MediaPlayer m_mediaPlayer;
        private FFmpegInteropX.FFmpegMediaSource m_fFmpegMediaSource;
        private readonly MediaSourceConfig m_config;
        private PlayerConfig m_playerConfig;
        private MediaPlayerElement m_playerElement;
        private string m_url;
        private double m_bufferCache;

        public LiveHlsPlayer(PlayerConfig playerConfig, MediaPlayerElement playerElement)
        {
            m_playerConfig = playerConfig;
            m_playerElement = playerElement;
            m_mediaPlayer = new MediaPlayer();
            InitPlayerEvent();
            m_config = new MediaSourceConfig();
            m_config.FFmpegOptions.Add("rtsp_transport", "tcp");
            m_config.FFmpegOptions.Add("user_agent", "Mozilla/5.0 BiliDroid/1.12.0 (bbcallen@gmail.com)");
            m_config.FFmpegOptions.Add("referer", "https://live.bilibili.com/");

            m_config.FFmpegOptions.Add("reconnect_streamed", 1);
            m_config.FFmpegOptions.Add("reconnect_on_http_error", "404"); //刚开播时会404, 但一会就好了
            m_config.FFmpegOptions.Add("reconnect_delay_max", 10);

            if (SettingService.GetValue(SettingConstants.Live.LOW_DELAY_MODE, false))
            {
                m_config.FFmpegOptions.Add("flags", "low_delay");
                m_config.FFmpegOptions.Add("fflags", "nobuffer");
                m_config.FFmpegOptions.Add("tune", "zerolatency");
                m_config.FFmpegOptions.Add("preset", "ultrafast");
                //m_config.FFmpegOptions.Add("analyzeduration", 1);
                m_config.FFmpegOptions.Add("strict", "experimental");
                m_config.FFmpegOptions.Add("framedrop", "");
                m_config.FFmpegOptions.Add("max_delay", 0);

                //m_config.FFmpegOptions.Add("use_wallclock_as_timestamps", 1);
                //m_config.FFmpegOptions.Add("avioflags", "direct");
                m_config.DefaultBufferTimeUri = TimeSpan.FromMilliseconds(1); //低延迟模式测试
                m_config.FastSeek = true;
                m_config.FastSeekCleanAudio = true;
                m_config.FastSeekSmartStreamSwitching = true;
            }
        }

        public override RealPlayerType Type { get; } = RealPlayerType.FFmpegInterop;

        public override double Volume
        {
            get => m_mediaPlayer.Volume;
            set => m_mediaPlayer.Volume = value;
        }

        public override double Position => m_mediaPlayer?.PlaybackSession?.Position.TotalSeconds ?? 0;

        public override FrameworkElement PlayerView => m_playerElement;

        public override bool IsBuffering => m_mediaPlayer?.PlaybackSession?.PlaybackState == MediaPlaybackState.Buffering;

        public override double BufferCache => m_bufferCache;

        public override event EventHandler MediaOpened;
        public override event EventHandler MediaEnded;
        public override event EventHandler BufferingStarted;
        public override event EventHandler BufferingEnded;
        public override event EventHandler<double> PositionChanged;

        private void InitPlayerEvent()
        {
            m_mediaPlayer.PlaybackSession.PlaybackStateChanged += PlaybackSession_PlaybackStateChanged; ;
            m_mediaPlayer.PlaybackSession.BufferingStarted += PlaybackSession_BufferingStarted;
            m_mediaPlayer.PlaybackSession.BufferingProgressChanged += PlaybackSession_BufferingProgressChanged;
            m_mediaPlayer.PlaybackSession.BufferingEnded += PlaybackSession_BufferingEnded;
            m_mediaPlayer.PlaybackSession.PositionChanged += PlaybackSession_PositionChanged;
            m_mediaPlayer.MediaOpened += MediaPlayer_MediaOpened;
            m_mediaPlayer.MediaEnded += MediaPlayer_MediaEnded; ;
            m_mediaPlayer.MediaFailed += MediaPlayer_MediaFailed;
        }

        private void MediaPlayer_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            //switch (args.Error)
            //{
            //    case MediaPlayerError.Aborted:
            //        break;
            //    case MediaPlayerError.DecodingError:
            //        break;

            //    case MediaPlayerError.Unknown:
            //        break;
            //    case MediaPlayerError.NetworkError:
            //        break;
            //    case MediaPlayerError.SourceNotSupported:
            //        break;
            //    default:
            //        throw new ArgumentOutOfRangeException();
            //}
            EmitError(PlayerError.PlayerErrorCode.UnknownError, "");
        }

        private void ReloadConfig()
        {
            m_config.VideoDecoderMode = m_playerConfig.EnableHw ? VideoDecoderMode.ForceSystemDecoder : VideoDecoderMode.ForceFFmpegSoftwareDecoder;
        }

        private void MediaPlayer_MediaEnded(MediaPlayer sender, object args)
        {
            MediaEnded?.Invoke(this, EventArgs.Empty);
        }

        private void MediaPlayer_MediaOpened(MediaPlayer sender, object args)
        {
            MediaOpened?.Invoke(this, EventArgs.Empty);
        }

        private void PlaybackSession_BufferingEnded(MediaPlaybackSession sender, object args)
        {
            BufferingEnded?.Invoke(this, EventArgs.Empty);
        }

        private void PlaybackSession_BufferingProgressChanged(MediaPlaybackSession sender, object args)
        {
            m_bufferCache = Math.Min(1, Math.Max(0, sender?.BufferingProgress ?? 0));
            EmitBufferCacheChanged(m_bufferCache);
        }

        private void PlaybackSession_BufferingStarted(MediaPlaybackSession sender, object args)
        {
            BufferingStarted?.Invoke(this, EventArgs.Empty);
        }

        private void PlaybackSession_PlaybackStateChanged(MediaPlaybackSession sender, object args)
        {
        }

        private void PlaybackSession_PositionChanged(MediaPlaybackSession sender, object args)
        {
            PositionChanged?.Invoke(this, sender?.Position.TotalSeconds ?? 0);
        }

        private async Task StopCore()
        {
            if (m_mediaPlayer != null)
            {
                m_mediaPlayer.Pause();
                m_mediaPlayer.Source = null;
            }
            if (m_fFmpegMediaSource != null)
            {
                m_fFmpegMediaSource.Dispose();
                m_fFmpegMediaSource = null;
            }
            await m_playerElement.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                m_playerElement.SetMediaPlayer(null);
            });
        }

        public override CollectInfo GetCollectInfo()
        {
            return new CollectInfo()
            {
                Data = new FFMpegInteropMssCollectInfoData()
                {
                    FFMpegInteropMss = m_fFmpegMediaSource,
                    MediaPlayer = m_mediaPlayer,
                },
                RealPlayInfo = m_realPlayInfo,
                Type = "LiveHls",
                Url = m_url,
            };
        }

        public override async Task Load()
        {
            ReloadConfig();
            var urls = m_realPlayInfo.PlayUrls;
            if (urls.HlsUrls == null && urls.FlvUrls == null && urls.AudioHlsUrls == null && urls.AudioFlvUrls == null)
            {
                EmitError(PlayerError.PlayerErrorCode.PlayUrlError, "获取播放地址失败", PlayerError.RetryStrategy.NoRetry);
                return;
            }

            var hasAudioStream = HasAudioOnlyStream(urls);
            var useAudioOnly = m_realPlayInfo.AudioOnly && hasAudioStream;
            var hlsUrls = useAudioOnly ? urls.AudioHlsUrls : urls.HlsUrls;
            var flvUrls = useAudioOnly ? urls.AudioFlvUrls : urls.FlvUrls;

            var defaultPlayerMode = useAudioOnly ? LivePlayerMode.Flv : m_playerConfig.PlayMode;
            var selectRouteLine = m_playerConfig.SelectedRouteLine;
            var url = "";
            var manualUrl = m_realPlayInfo.ManualPlayUrl;

            if (!useAudioOnly && !string.IsNullOrEmpty(manualUrl) && SettingService.GetValue(SettingConstants.Live.LOW_DELAY_MODE, SettingConstants.Live.DEFAULT_LOW_DELAY_MODE))
            {
                url = manualUrl;
            }
            else
            {
                url = PickStreamUrl(hlsUrls, flvUrls, defaultPlayerMode, selectRouteLine);
                url ??= flvUrls?.FirstOrDefault(x => x.Url != null)?.Url
                    ?? hlsUrls?.FirstOrDefault(x => x.Url != null)?.Url;
            }

            if (string.IsNullOrEmpty(url))
            {
                EmitError(PlayerError.PlayerErrorCode.PlayUrlError, "获取播放地址失败", PlayerError.RetryStrategy.NoRetry);
                return;
            }

            m_usingAudioOnlyStream = useAudioOnly;
            m_url = url;

            m_fFmpegMediaSource = await FFmpegMediaSource.CreateFromUriAsync(url, m_config);
            m_mediaPlayer.AutoPlay = true;
            m_mediaPlayer.Source = m_fFmpegMediaSource.CreateMediaPlaybackItem();
            await SetRate(m_rate);
        }

        private bool m_usingAudioOnlyStream;

        private static bool HasAudioOnlyStream(RealPlayUrls urls)
        {
            return (urls?.AudioHlsUrls != null && urls.AudioHlsUrls.Count > 0)
                || (urls?.AudioFlvUrls != null && urls.AudioFlvUrls.Count > 0);
        }

        private static string PickStreamUrl(
            System.Collections.Generic.List<BasePlayUrlInfo> hlsUrls,
            System.Collections.Generic.List<BasePlayUrlInfo> flvUrls,
            LivePlayerMode mode,
            int routeLine)
        {
            var primary = mode == LivePlayerMode.Hls ? hlsUrls : flvUrls;
            var secondary = mode == LivePlayerMode.Hls ? flvUrls : hlsUrls;

            if (primary != null && primary.Count > 0)
            {
                var idx = routeLine >= 0 && routeLine < primary.Count ? routeLine : 0;
                return primary[idx].Url;
            }

            if (secondary != null && secondary.Count > 0)
            {
                var idx = routeLine >= 0 && routeLine < secondary.Count ? routeLine : 0;
                return secondary[idx].Url;
            }

            return null;
        }

        public override async Task Buff()
        {
        }

        public override async Task Play()
        {
            await m_playerElement.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                m_playerElement.SetMediaPlayer(m_mediaPlayer);
            });
        }

        public override async Task Stop()
        {
            await StopCore();
        }

        public override async Task Fault()
        {
            await StopCore();
        }

        public override async Task Pause()
        {
            m_mediaPlayer.Pause();
        }

        public override async Task Resume()
        {
            m_mediaPlayer.Play();
        }

        public override async Task SetRate(double value)
        {
            m_rate = value;
            if (m_mediaPlayer?.PlaybackSession != null)
            {
                m_mediaPlayer.PlaybackSession.PlaybackRate = value;
            }
        }

        public override async Task SetPosition(double value)
        {
            value = NormalizeSeekPosition(value);
            if (m_mediaPlayer?.PlaybackSession != null)
            {
                m_mediaPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(value);
            }
        }

        /// <summary>
        /// 仅音频模式：有纯音频流地址时自动在纯音频流与普通复用流之间切换；
        /// 无纯音频流地址时退化为仅隐藏画面（不暂停，避免声音中断）。
        /// </summary>
        public override async Task SetVideoEnable(bool enable)
        {
            var audioOnly = !enable;
            if (m_realPlayInfo != null)
            {
                m_realPlayInfo.AudioOnly = audioOnly;
            }

            var targetUseAudioStream = audioOnly && HasAudioOnlyStream(m_realPlayInfo?.PlayUrls);
            if (targetUseAudioStream != m_usingAudioOnlyStream)
            {
                await Load();
            }

            if (m_playerElement != null)
            {
                m_playerElement.Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }
}
