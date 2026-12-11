using System;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Microsoft.Extensions.DependencyInjection;
using BiliLite.Extensions.Notifications;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Player;
using BiliLite.Models.Exceptions;
using BiliLite.Player.Controllers;
using BiliLite.Player.MediaInfos;
using BiliLite.Player.SubPlayers;
using BiliLite.Player.WebPlayer;
using BiliLite.Services;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using BiliLite.Extensions;

namespace BiliLite.Player
{
    /// <summary>
    /// 点播播放器：负责 SubPlayer 选择、状态机推进与回退通知。
    /// </summary>
    public class VideoPlayer : IBiliPlayer2
    {
        private readonly PlayerConfig m_playerConfig;
        private readonly BasePlayerController m_playerController;
        private readonly Panel m_playerHost;
        private readonly MediaPlayerElement m_nativePlayerElement;
        private readonly ShakaPlayerControl m_shakaPlayerControl;
        private readonly List<RealPlayerType> m_triedPlayers = new();
        private readonly object m_bufferLock = new();
        private static readonly ILogger _logger = GlobalLogger.FromCurrentType();

        private ISubPlayer m_subPlayer;
        private RealPlayInfo m_realPlayInfo;
        private double m_rate = 1.0;
        private bool m_abSeeking;
        private bool m_isMuted;
        private double m_lastVolume = 1.0;
        private bool m_isBuffering;
        private bool m_keepPausedAfterSeek;
        private double m_bufferCache;
        private DateTime m_bufferingSuspectStartUtc = DateTime.MinValue;
        private int m_handlingPlayerError;
        private int m_loadVersion;
        private DateTime m_lastBufferingUiNotifyAt = DateTime.MinValue;
        private DateTime m_lastBufferCacheNotifyAt = DateTime.MinValue;
        private static readonly TimeSpan BufferingNotifyMinInterval = TimeSpan.FromMilliseconds(120);
        private static readonly TimeSpan BufferCacheNotifyMinInterval = TimeSpan.FromMilliseconds(120);
        private static readonly TimeSpan BufferingConfirmDelay = TimeSpan.FromMilliseconds(300);

        public VideoPlayer(PlayerConfig playerConfig,
            Panel playerHost,
            MediaPlayerElement nativePlayerElement,
            ShakaPlayerControl shakaPlayerControl,
            BasePlayerController playerController)
        {
            m_playerConfig = playerConfig;
            m_playerHost = playerHost;
            m_playerController = playerController;
            m_nativePlayerElement = nativePlayerElement;
            m_shakaPlayerControl = shakaPlayerControl;
            m_subPlayer = CreateSubPlayer(m_playerConfig.PlayerType, null);
            InitPlayerEvents(m_subPlayer);
        }

        public BaseWebPlayer WebPlayer
        {
            get
            {
                if (m_subPlayer is ISubWebPlayer subWebPlayer)
                {
                    return subWebPlayer.WebPlayer;
                }

                return null;
            }
        }

        public double Volume
        {
            get => m_subPlayer?.Volume ?? 1;
            set
            {
                var normalized = Math.Min(1, Math.Max(0, value));
                if (m_subPlayer != null)
                {
                    m_subPlayer.Volume = normalized;
                    if (!m_isMuted)
                    {
                        m_lastVolume = normalized;
                    }
                }
            }
        }

        public bool IsMuted
        {
            get => m_isMuted;
            set
            {
                _ = SetMuted(value);
            }
        }

        public bool IsBuffering => m_isBuffering;

        public double BufferCache => m_bufferCache;

        public double Position => m_subPlayer?.Position ?? 0;

        public double Duration => m_subPlayer?.Duration ?? m_realPlayInfo?.TotalDuration ?? 0;

        public VideoPlayHistoryHelper.ABPlayHistoryEntry ABPlay { get; set; }

        public event EventHandler<PlayerException> ErrorOccurred;
        public event EventHandler<RealPlayerType> NeedReplacePlayer;
        public event EventHandler<PlayerToastMessage> PlayerToastRequested;
        public event EventHandler<double> PositionChanged;
        public event EventHandler<bool> BufferingChanged;
        public event EventHandler<double> BufferCacheChanged;

        public void SetRealPlayInfo(RealPlayInfo realPlayInfo)
        {
            m_realPlayInfo = realPlayInfo;
            _logger.Info(
                $"VideoPlayer.SetRealPlayInfo: mediaType={realPlayInfo?.PlayMediaType}, preferred={realPlayInfo?.PreferredPlayerType}, isLocal={realPlayInfo?.IsLocal}, singleUrl={SanitizeUrl(realPlayInfo?.SingleUrl)}, dashVideoUrl={SanitizeUrl(realPlayInfo?.DashInfo?.Video?.Url)}");
            m_subPlayer.SetRealPlayInfo(realPlayInfo);
        }

        public CollectInfo GetCollectInfo()
        {
            return m_subPlayer.GetCollectInfo();
        }

        public async Task Load()
        {
            var loadVersion = Interlocked.Increment(ref m_loadVersion);

            if (await TryHandleNativeHighResolutionFallbackBeforeLoadAsync(loadVersion))
            {
                return;
            }

            PrepareSubPlayerForLoad();
            _logger.Info(
                $"VideoPlayer.Load: subPlayer={m_subPlayer?.GetType().Name}, type={m_subPlayer?.Type}, mediaType={m_realPlayInfo?.PlayMediaType}, isLocal={m_realPlayInfo?.IsLocal}, singleUrl={SanitizeUrl(m_realPlayInfo?.SingleUrl)}, dashVideoUrl={SanitizeUrl(m_realPlayInfo?.DashInfo?.Video?.Url)}");
            // 如果启用播放前临时下载完整音频，则在加载播放器前预拉取音频数据并写入临时文件（会增加加载时间）
            var audioUrl = m_realPlayInfo?.DashInfo?.Audio?.Url;
            var isAudioLocalPath = IsLocalPathOrFileUri(audioUrl);
            if (m_playerConfig?.PreloadFullAudioBeforePlay == true
                && m_realPlayInfo?.DashInfo?.Audio != null
                && !string.IsNullOrEmpty(audioUrl)
                && !m_realPlayInfo.IsLocal
                && !isAudioLocalPath)
            {
                try
                {
                    var tempFileService = App.ServiceProvider.GetRequiredService<TempFileService>();
                    var tempFile = await tempFileService.CreateTempFile();
                    // 使用已有的扩展方法获取 buffer（可带 headers）
                    _logger.Info($"VideoPlayer.Load: preload full audio start, audioUrl={SanitizeUrl(audioUrl)}");
                    var buffer = await audioUrl.GetBuffer(m_realPlayInfo.Headers);
                    if (buffer != null)
                    {
                        await FileIO.WriteBufferAsync(tempFile, buffer);
                        // 将音频链接替换为临时文件路径，子播放器会以此路径创建本地源
                        m_realPlayInfo.DashInfo.Audio.Url = tempFile.Path;
                        _logger.Info($"VideoPlayer.Load: preload full audio success, tempPath={tempFile.Path}, size={buffer.Length}");

                        if (m_playerConfig.EnableVolumeNormalization)
                        {
                            var loudness = ClampVolumeNormalizationLoudness(m_playerConfig.VolumeNormalizationLoudness);
                            PlayerToastRequested?.Invoke(this, new PlayerToastMessage("正在进行音量均衡，请稍候"));
                            _logger.Info($"VideoPlayer.Load: start normalize preloaded audio, loudness={loudness:F1}LUFS, source={tempFile.Path}");
                            var normalizedFile = await AppHelper.NormalizeAudioWithFfmpegAsync(tempFile.Path, loudness);
                            if (!string.IsNullOrWhiteSpace(normalizedFile))
                            {
                                m_realPlayInfo.DashInfo.Audio.Url = normalizedFile;
                                PlayerToastRequested?.Invoke(this, new PlayerToastMessage("音量均衡完成"));
                                _logger.Info($"VideoPlayer.Load: normalize preloaded audio success, normalizedPath={normalizedFile}");
                            }
                            else
                            {
                                PlayerToastRequested?.Invoke(this, new PlayerToastMessage("音量均衡失败，已回落到原音频"));
                                _logger.Warn("VideoPlayer.Load: normalize preloaded audio failed, fallback to original temp audio");
                            }
                        }
                    }
                    else
                    {
                        _logger.Warn($"VideoPlayer.Load: preload full audio returned null buffer, audioUrl={SanitizeUrl(audioUrl)}");
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warn("Preload full audio failed", ex);
                }
            }
            else if (m_playerConfig?.PreloadFullAudioBeforePlay == true && isAudioLocalPath)
            {
                _logger.Info($"VideoPlayer.Load: skip preload full audio because audio is local path, audioUrl={SanitizeUrl(audioUrl)}");
            }

            if (loadVersion != Volatile.Read(ref m_loadVersion))
            {
                _logger.Info($"VideoPlayer.Load: stale before subplayer load, subPlayer={m_subPlayer?.GetType().Name}, type={m_subPlayer?.Type}");
                return;
            }

            await m_subPlayer.SetRate(m_rate);
            await m_subPlayer.Load();

            // 仅音频设置随 RealPlayInfo 带下来，各引擎按自身能力应用（WebPlayer 已按仅音频负载加载）
            if (m_realPlayInfo?.AudioOnly == true)
            {
                await m_subPlayer.SetVideoEnable(false);
            }

            if (loadVersion != Volatile.Read(ref m_loadVersion))
            {
                _logger.Info($"VideoPlayer.Load: stale after subplayer load, stop created player, subPlayer={m_subPlayer?.GetType().Name}, type={m_subPlayer?.Type}");
                await m_subPlayer.Stop();
            }
        }

        private static double ClampVolumeNormalizationLoudness(double loudness)
        {
            return Math.Max(-20d, Math.Min(-5d, loudness));
        }

        public async Task Buff()
        {
            await m_subPlayer.Buff();
        }

        public async Task Play()
        {
            m_keepPausedAfterSeek = false;
            _logger.Info($"VideoPlayer.Play: subPlayer={m_subPlayer?.GetType().Name}, type={m_subPlayer?.Type}, isLocal={m_realPlayInfo?.IsLocal}");
            await m_subPlayer.Play();
        }

        public async Task Stop()
        {
            Interlocked.Increment(ref m_loadVersion);
            await m_subPlayer.Stop();
        }

        public async Task Fault()
        {
            Interlocked.Increment(ref m_loadVersion);
            await m_subPlayer.Fault();
        }

        public async Task Pause()
        {
            await m_subPlayer.Pause();
        }

        public async Task Resume()
        {
            m_keepPausedAfterSeek = false;
            await m_subPlayer.Resume();
        }

        public async Task SetRate(double value)
        {
            m_rate = value;
            await m_subPlayer.SetRate(value);
        }

        public async Task SetMuted(bool muted)
        {
            if (m_subPlayer == null)
            {
                m_isMuted = muted;
                return;
            }

            if (muted)
            {
                if (!m_isMuted)
                {
                    m_lastVolume = m_subPlayer.Volume;
                }

                m_isMuted = true;
                await m_subPlayer.SetMuted(true);
                return;
            }

            m_isMuted = false;
            await m_subPlayer.SetMuted(false);

            if (m_subPlayer.Volume <= 0 && m_lastVolume > 0)
            {
                m_subPlayer.Volume = m_lastVolume;
            }
        }

        public async Task SetPosition(double value)
        {
            if (m_subPlayer == null)
            {
                return;
            }

            // 会话层门面：进入子播放器前再夹一次，任何来源的越界值都不允许传到
            // PlaybackSession.Position / TimelineController.Position / HTMLMediaElement.currentTime
            value = PlayerSeek.Normalize(value, Duration);

            // 若用户在暂停态拖动进度，Seek 后应保持暂停，不自动播放。
            if (m_playerController?.PauseState?.IsPaused == true)
            {
                m_keepPausedAfterSeek = true;
            }

            await m_subPlayer.SetPosition(value);
        }

        public async Task SetRatioMode(int mode)
        {
            if (m_subPlayer == null)
            {
                return;
            }

            await m_subPlayer.SetRatioMode(mode);
        }

        public async Task SetVideoEnable(bool enable)
        {
            if (m_subPlayer == null)
            {
                return;
            }

            await m_subPlayer.SetVideoEnable(enable);
        }

        public async Task<byte[]> CaptureAsync()
        {
            if (m_subPlayer == null)
            {
                return null;
            }

            return await m_subPlayer.CaptureAsync();
        }

        public async Task FullWindow()
        {
            await RunOnUiThreadAsync(() =>
            {
                var playerView = m_subPlayer?.PlayerView;
                if (playerView != null)
                {
                    playerView.HorizontalAlignment = HorizontalAlignment.Stretch;
                    playerView.VerticalAlignment = VerticalAlignment.Stretch;
                    playerView.Width = double.NaN;
                    playerView.Height = double.NaN;
                }
            });
        }

        public async Task CancelFullWindow()
        {
            await RunOnUiThreadAsync(() =>
            {
                var playerView = m_subPlayer?.PlayerView;
                if (playerView != null)
                {
                    playerView.HorizontalAlignment = HorizontalAlignment.Stretch;
                    playerView.VerticalAlignment = VerticalAlignment.Center;
                    playerView.Width = double.NaN;
                    playerView.Height = double.NaN;
                }
            });
        }

        public async Task Fullscreen()
        {
            await RunOnUiThreadAsync(() =>
            {
                var playerView = m_subPlayer?.PlayerView;
                if (playerView != null)
                {
                    playerView.HorizontalAlignment = HorizontalAlignment.Stretch;
                    playerView.VerticalAlignment = VerticalAlignment.Stretch;
                }
            });
        }

        public async Task CancelFullscreen()
        {
            await CancelFullWindow();
        }

        public async Task UnLoad()
        {
            if (m_subPlayer == null)
            {
                return;
            }

            Interlocked.Increment(ref m_loadVersion);
            UnLoadPlayerEvents(m_subPlayer);
            await m_subPlayer.Stop();
            // 真正释放子播放器资源：WebPlayer 会在这里关掉 WebView2 实例（含 DevTools），
            // 否则关闭页面后旧页面仍活着继续缓冲/解码。
            (m_subPlayer as IDisposable)?.Dispose();
            EmitBufferingChanged(false, force: true);
            EmitBufferCacheChanged(0, force: true);
        }

        private ISubPlayer CreateSubPlayer(RealPlayerType playerType, RealPlayInfo playInfo)
        {
            if (playInfo?.PlayMediaType == PlayMediaType.MultiFlv)
            {
                // winui3 分支没有 SYEngine，多段 FLV 改用原生 MediaPlayer 尝试
                return new DashNativeSubPlayer(m_playerHost, m_nativePlayerElement);
            }

            if (playInfo?.PlayMediaType == PlayMediaType.Single && playInfo.SingleIsFlv)
            {
                // winui3 分支未引入 FFmpegInteropX，FFmpegInterop 选项统一回落到 SYEngine
                return new DashNativeSubPlayer(m_playerHost, m_nativePlayerElement);
            }

            if (playInfo?.PlayMediaType == PlayMediaType.Dash)
            {
                return playerType switch
                {
                    RealPlayerType.ShakaPlayer => new DashShakaSubPlayer(m_playerHost, m_shakaPlayerControl),
                    RealPlayerType.Native => new DashNativeSubPlayer(m_playerHost, m_nativePlayerElement),
                    // winui3 分支未引入 FFmpegInteropX，FFmpegInterop 选项回落到 Native
                    RealPlayerType.FFmpegInterop => new DashNativeSubPlayer(m_playerHost, m_nativePlayerElement),
                    _ => new DashShakaSubPlayer(m_playerHost, m_shakaPlayerControl),
                };
            }

            return playerType switch
            {
                RealPlayerType.ShakaPlayer => new DashShakaSubPlayer(m_playerHost, m_shakaPlayerControl),
                RealPlayerType.Native => new Mp4NativeSubPlayer(m_playerHost, m_nativePlayerElement),
                RealPlayerType.FFmpegInterop => new DashNativeSubPlayer(m_playerHost, m_nativePlayerElement),
                _ => new DashNativeSubPlayer(m_playerHost, m_nativePlayerElement),
            };
        }

        private void PrepareSubPlayerForLoad()
        {
            var targetType = m_playerConfig.PlayerType;

            var expectedSubPlayerType = GetSubPlayerRuntimeType(targetType, m_realPlayInfo);

            _logger.Info(
                $"VideoPlayer.PrepareSubPlayerForLoad: targetType={targetType}, expected={expectedSubPlayerType?.Name}, current={m_subPlayer?.GetType().Name}, mediaType={m_realPlayInfo?.PlayMediaType}, isLocal={m_realPlayInfo?.IsLocal}");

            if (m_subPlayer != null && m_subPlayer.GetType() == expectedSubPlayerType)
            {
                m_subPlayer.SetRealPlayInfo(m_realPlayInfo);
                return;
            }

            if (m_subPlayer != null)
            {
                UnLoadPlayerEvents(m_subPlayer);
                // 没有走 UnLoad 就换子播放器时，把子播放器自己的可释放资源（如多线程下载器）收掉
                (m_subPlayer as IDisposable)?.Dispose();
            }

            m_subPlayer = CreateSubPlayer(targetType, m_realPlayInfo);
            m_subPlayer.SetRealPlayInfo(m_realPlayInfo);
            _logger.Info($"VideoPlayer.PrepareSubPlayerForLoad: created subPlayer={m_subPlayer?.GetType().Name}, type={m_subPlayer?.Type}");
            InitPlayerEvents(m_subPlayer);
        }

        private Type GetSubPlayerRuntimeType(RealPlayerType playerType, RealPlayInfo playInfo)
        {
            if (playInfo?.PlayMediaType == PlayMediaType.MultiFlv)
            {
                return typeof(DashNativeSubPlayer);
            }

            if (playInfo?.PlayMediaType == PlayMediaType.Single && playInfo.SingleIsFlv)
            {
                return typeof(DashNativeSubPlayer);
            }

            if (playInfo?.PlayMediaType == PlayMediaType.Dash)
            {
                return playerType switch
                {
                    RealPlayerType.ShakaPlayer => typeof(DashShakaSubPlayer),
                    RealPlayerType.Native => typeof(DashNativeSubPlayer),
                    RealPlayerType.FFmpegInterop => typeof(DashNativeSubPlayer),
                    _ => typeof(DashShakaSubPlayer),
                };
            }

            return playerType switch
            {
                RealPlayerType.ShakaPlayer => typeof(DashShakaSubPlayer),
                RealPlayerType.Native => typeof(Mp4NativeSubPlayer),
                RealPlayerType.FFmpegInterop => typeof(DashNativeSubPlayer),
                _ => typeof(DashNativeSubPlayer),
            };
        }

        private static bool IsDash(RealPlayInfo info) => info?.PlayMediaType == PlayMediaType.Dash;

        private static bool IsSingleFlv(RealPlayInfo info) => info?.PlayMediaType == PlayMediaType.Single && info.SingleIsFlv;

        private static bool IsMultiFlv(RealPlayInfo info) => info?.PlayMediaType == PlayMediaType.MultiFlv;

        private List<RealPlayerType> BuildFallbackChain()
        {
            // 单段 FLV 为旧版格式，固定回落链 FFmpegInterop -> SYEngine（Native 槽位），不随自动回落开关变化
            if (IsSingleFlv(m_realPlayInfo))
            {
                return new List<RealPlayerType>
                {
                    RealPlayerType.FFmpegInterop,
                    RealPlayerType.Native,
                };
            }

            if (!SettingService.GetValue(
                    SettingConstants.Player.AUTO_FALLBACK,
                    SettingConstants.Player.DEFAULT_AUTO_FALLBACK))
            {
                var currentType = m_subPlayer?.Type ?? m_realPlayInfo?.PreferredPlayerType ?? m_playerConfig.PlayerType;
                return new List<RealPlayerType> { currentType };
            }

            if (m_realPlayInfo?.FallbackPlayerTypes != null && m_realPlayInfo.FallbackPlayerTypes.Count > 0)
            {
                return m_realPlayInfo.FallbackPlayerTypes;
            }

            if (IsDash(m_realPlayInfo))
            {
                return new List<RealPlayerType>
                {
                    RealPlayerType.ShakaPlayer,
                    RealPlayerType.Native,
                    RealPlayerType.FFmpegInterop,
                };
            }

            if (IsMultiFlv(m_realPlayInfo))
            {
                return new List<RealPlayerType>
                {
                    RealPlayerType.FFmpegInterop,
                };
            }

            return new List<RealPlayerType>
            {
                RealPlayerType.Native,
                RealPlayerType.FFmpegInterop,
            };
        }

        private async void SubPlayer_BufferingStarted(object sender, EventArgs e)
        {
            await RunOnUiThreadAsync(async () =>
            {
                if (m_playerController.PlayState.IsBuffering)
                {
                    return;
                }

                // 缓冲去抖：FFmpegInteropX 等音源会高频轮发 BufferingStarted/Ended，
                // 若在确认窗口内来了 BufferingEnded 则视为瞬态抖动，不进入缓冲态，也不触发重复 Play()
                var suspectStart = DateTime.UtcNow;
                m_bufferingSuspectStartUtc = suspectStart;
                await Task.Delay(BufferingConfirmDelay);
                if (m_playerController.PlayState.IsBuffering || m_bufferingSuspectStartUtc != suspectStart)
                {
                    return;
                }

                EmitBufferingChanged(true);
                await m_playerController.PlayState.Buff();
            });
        }

        private async void SubPlayer_BufferingEnded(object sender, EventArgs e)
        {
            await RunOnUiThreadAsync(async () =>
            {
                m_bufferingSuspectStartUtc = DateTime.MinValue;

                if (!m_playerController.PlayState.IsBuffering)
                {
                    // 未进入缓冲态（瞬态抖动已被过滤），忽略，避免对已播放的流重复调用 Play() 造成重新缓冲
                    return;
                }

                // 自动播放门控：只有允许自动播放或用户已点击播放时才真正启动播放，
                // 否则停留在"已加载完成的等待态"（PauseState 保持暂停），避免打开视频页自动出声。
                var canStartPlayback = m_realPlayInfo?.IsAutoPlay == true || !m_playerController.PauseState.IsPaused;
                if (!canStartPlayback)
                {
                    // 不起播也必须收尾：缓冲遮罩无条件收起，并把播放状态从缓冲收回到可播态。
                    // 否则状态机会永久停留在缓冲态（画面已可播/已在播，中间的“正在缓冲”转圈却一直不消失）。
                    _logger.Debug(
                        $"VideoPlayer.SubPlayer_BufferingEnded: keep paused, settle play state, isAutoPlay={m_realPlayInfo?.IsAutoPlay}, keepPausedAfterSeek={m_keepPausedAfterSeek}");
                    EmitBufferingChanged(false);
                    m_playerController.SettlePlayStateToPlaying();
                    m_keepPausedAfterSeek = false;
                    return;
                }

                EmitBufferingChanged(false);

                await m_playerController.PlayState.Play();

                // 仅当缓冲前本来是暂停态（包括暂停态拖动进度）时保持暂停。
                // 播放中 Seek 后进入缓冲，完成后应继续播放，不应再被错误暂停。
                if (m_keepPausedAfterSeek || m_playerController.PauseState.IsPaused)
                {
                    if (m_playerController.PauseState.IsPaused)
                    {
                        // PauseState 已是暂停态时，PauseState.Pause() 会被视为错误调用，
                        // 这里直接对底层播放器补一次 Pause，确保不会因为 Play() 继续播放。
                        await m_playerController.Player.Pause();
                    }
                    else
                    {
                        await m_playerController.PauseState.Pause();
                    }

                    m_keepPausedAfterSeek = false;
                }
            });
        }

        private async void SubPlayerOnPlayerErrorOccurred(object sender, PlayerException e)
        {
            if (Interlocked.Exchange(ref m_handlingPlayerError, 1) == 1)
            {
                _logger.Warn($"忽略重复播放器错误事件: code={e?.Code}, desc={e?.Description}");
                return;
            }

            await RunOnUiThreadAsync(async () =>
            {
                try
                {
                    _logger.Error($"播放器错误详情: {BuildPlayerErrorContext(e)}");
                    m_playerController.PushError(e);

                    if (e.RetryStrategy == PlayerError.RetryStrategy.NoError)
                    {
                        await m_playerController.PlayState.Stop();
                        return;
                    }

                    var shouldReloadCurrentPlayer = e.RetryStrategy == PlayerError.RetryStrategy.Normal;

                    if (e.Code == PlayerError.PlayerErrorCode.NeedUseOtherPlayerError)
                    {
                        var currentQn = ResolveCurrentQn();
                        var isNativeHighResolutionOnline = IsNativeHighResolutionOnlinePlay();
                        var autoFallbackEnabled = SettingService.GetValue(
                            SettingConstants.Player.AUTO_FALLBACK,
                            SettingConstants.Player.DEFAULT_AUTO_FALLBACK);
                        _logger.Info(
                            $"VideoPlayer.NeedUseOtherPlayerError: current={m_subPlayer?.Type}, mediaType={m_realPlayInfo?.PlayMediaType}, isLocal={m_realPlayInfo?.IsLocal}, qn={currentQn}, isNativeHighResolutionOnline={isNativeHighResolutionOnline}, autoFallbackEnabled={autoFallbackEnabled}");

                        m_triedPlayers.Add(m_subPlayer.Type);
                        var fallbackChain = BuildFallbackChain();
                        var nextType = fallbackChain.FirstOrDefault(x => !m_triedPlayers.Contains(x));
                        if (fallbackChain.Contains(nextType) && !m_triedPlayers.Contains(nextType))
                        {
                            _logger.Warn($"播放器准备回落: from={m_subPlayer?.Type}, to={nextType}, qn={currentQn}, chain={string.Join(",", fallbackChain)}");
                            if (isNativeHighResolutionOnline)
                            {
                                _logger.Warn($"Native播放器不支持高分辨率，准备回落: qn={currentQn}");
                                RequestFallbackPlayer(m_subPlayer.Type, nextType, "当前播放方式不支持当前分辨率");
                            }
                            else
                            {
                                RequestFallbackPlayer(m_subPlayer.Type, nextType, "当前播放失败，正在尝试其他播放方式");
                            }

                            return;
                        }

                        shouldReloadCurrentPlayer = false;
                        if (isNativeHighResolutionOnline && !autoFallbackEnabled)
                        {
                            _logger.Warn($"检测到自动回落关闭，强行继续当前播放方式: current={m_subPlayer?.Type}, qn={currentQn}");
                            RequestAutoFallbackToast("自动回落已关闭，正在强行使用当前播放方式播放视频");
                            shouldReloadCurrentPlayer = true;
                        }

                        _logger.Warn($"播放器回落链已耗尽，不再重载当前播放器: current={m_subPlayer?.Type}, chain={string.Join(",", fallbackChain)}");
                    }

                    await m_playerController.PlayState.Fault();
                    NotificationShowExtensions.ShowMessageToast($"播放失败: {e.Description}");
                    _logger.Error($"播放失败: {e.Description}");

                    if (shouldReloadCurrentPlayer)
                    {
                        await m_playerController.PlayState.Stop();
                        await m_playerController.PlayState.Load();
                    }

                    ErrorOccurred?.Invoke(this, e);
                }
                finally
                {
                    Interlocked.Exchange(ref m_handlingPlayerError, 0);
                }
            });
        }

        private string BuildPlayerErrorContext(PlayerException e)
        {
            var playState = m_playerController?.PlayState?.GetType().Name ?? "Unknown";
            var pauseState = m_playerController?.PauseState?.GetType().Name ?? "Unknown";
            var subPlayerType = m_subPlayer?.Type.ToString() ?? "Unknown";
            var retryCount = m_playerController?.RetryCount ?? 0;
            var triedPlayers = m_triedPlayers.Count > 0 ? string.Join(",", m_triedPlayers) : "none";
            var fallbackChain = string.Join(",", BuildFallbackChain());
            var mediaType = m_realPlayInfo?.PlayMediaType.ToString() ?? "Unknown";
            var preferredPlayer = m_realPlayInfo?.PreferredPlayerType.ToString() ?? "Unknown";
            var autoPlay = m_realPlayInfo?.IsAutoPlay.ToString() ?? "Unknown";
            var singleUrl = SanitizeUrl(m_realPlayInfo?.SingleUrl);
            var manualUrl = SanitizeUrl(m_realPlayInfo?.ManualPlayUrl);
            var dashVideoUrl = SanitizeUrl(m_realPlayInfo?.DashInfo?.Video?.Url);
            var collectUrl = SanitizeUrl(m_subPlayer?.GetCollectInfo()?.Url);

            return $"code={e.Code}, retryStrategy={e.RetryStrategy}, desc={e.Description}, " +
                   $"playState={playState}, pauseState={pauseState}, subPlayerType={subPlayerType}, " +
                   $"retryCount={retryCount}, triedPlayers={triedPlayers}, fallbackChain={fallbackChain}, " +
                   $"mediaType={mediaType}, preferredPlayer={preferredPlayer}, autoPlay={autoPlay}, " +
                   $"singleUrl={singleUrl}, manualUrl={manualUrl}, dashVideoUrl={dashVideoUrl}, collectUrl={collectUrl}";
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

        private bool IsNativeHighResolutionOnlinePlay()
        {
            if (m_subPlayer?.Type != RealPlayerType.Native || m_realPlayInfo?.IsLocal == true)
            {
                return false;
            }

            return ResolveCurrentQn() >= 120;
        }

        private void RequestFallbackPlayer(RealPlayerType currentType, RealPlayerType nextType, string reason)
        {
            var toastMessage = string.IsNullOrWhiteSpace(reason)
                ? $"当前播放方式播放失败，正在从 {currentType} 切换到 {nextType}"
                : $"{reason}，正在从 {currentType} 切换到 {nextType}";

            RequestAutoFallbackToast(toastMessage);
            NeedReplacePlayer?.Invoke(this, nextType);
        }

        /// <summary>
        /// 自动回落相关提示，提示中的「关闭」按钮可单次关闭，设置中可永久关闭
        /// </summary>
        private void RequestAutoFallbackToast(string message)
        {
            if (!SettingService.GetValue(SettingConstants.Player.AUTO_FALLBACK_TIP,
                    SettingConstants.Player.DEFAULT_AUTO_FALLBACK_TIP))
            {
                return;
            }

            PlayerToastRequested?.Invoke(this, new PlayerToastMessage(message)
            {
                ShowCloseButton = true,
            });
        }

        private async Task<bool> TryHandleNativeHighResolutionFallbackBeforeLoadAsync(int loadVersion)
        {
            var qn = ResolveCurrentQn();
            var isDash = IsDash(m_realPlayInfo);
            var isOnline = m_realPlayInfo?.IsLocal != true;
            var targetPlayerType = m_playerConfig?.PlayerType ?? RealPlayerType.Native;
            var isNativeTarget = targetPlayerType == RealPlayerType.Native;
            var shouldGuard = isDash && isOnline && isNativeTarget && qn >= 120;

            _logger.Info(
                $"VideoPlayer.Load.NativeHighQnGuard: shouldGuard={shouldGuard}, target={targetPlayerType}, mediaType={m_realPlayInfo?.PlayMediaType}, isLocal={m_realPlayInfo?.IsLocal}, qn={qn}");

            if (!shouldGuard)
            {
                return false;
            }

            var autoFallbackEnabled = SettingService.GetValue(
                SettingConstants.Player.AUTO_FALLBACK,
                SettingConstants.Player.DEFAULT_AUTO_FALLBACK);

            if (!autoFallbackEnabled)
            {
                _logger.Warn($"Native高分辨率前置检测命中，但自动回落已关闭，继续当前播放方式: qn={qn}");
                RequestAutoFallbackToast("自动回落已关闭，正在强行使用当前播放方式播放视频");
                return false;
            }

            if (loadVersion != Volatile.Read(ref m_loadVersion))
            {
                _logger.Info("Native高分辨率前置回落取消：loadVersion 已过期");
                return true;
            }

            m_triedPlayers.Add(RealPlayerType.Native);
            var fallbackChain = BuildFallbackChain();
            var nextType = fallbackChain.FirstOrDefault(x => !m_triedPlayers.Contains(x));

            if (fallbackChain.Contains(nextType) && !m_triedPlayers.Contains(nextType))
            {
                _logger.Warn(
                    $"Native高分辨率前置回落触发: from=Native, to={nextType}, qn={qn}, chain={string.Join(",", fallbackChain)}");
                RequestFallbackPlayer(targetPlayerType, nextType, "当前播放方式不支持当前分辨率");
                return true;
            }

            _logger.Warn($"Native高分辨率前置回落未找到可用目标，继续当前播放方式: qn={qn}, chain={string.Join(",", fallbackChain)}");
            return false;
        }

        private int ResolveCurrentQn()
        {
            var dashQn = m_realPlayInfo?.DashInfo?.Video?.ID;
            if (dashQn.HasValue)
            {
                return dashQn.Value;
            }

            return 0;
        }

        private async void SubPlayer_MediaOpened(object sender, EventArgs e)
        {
            await RunOnUiThreadAsync(async () =>
            {
                _logger.Info(
                    $"VideoPlayer.SubPlayer_MediaOpened: subPlayer={m_subPlayer?.GetType().Name}, type={m_subPlayer?.Type}, duration={m_subPlayer?.Duration}, position={m_subPlayer?.Position}, isLocal={m_realPlayInfo?.IsLocal}");

                var nativePlayerView = m_subPlayer?.PlayerView as MediaPlayerElement;
                if (m_subPlayer is not ISubWebPlayer && nativePlayerView?.MediaPlayer == null && m_realPlayInfo?.IsAutoPlay == true)
                {
                    _logger.Info(
                        $"VideoPlayer.SubPlayer_MediaOpened: attach media player early, subPlayer={m_subPlayer?.GetType().Name}, type={m_subPlayer?.Type}");
                    try
                    {
                        await m_subPlayer.Play();
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn($"VideoPlayer.SubPlayer_MediaOpened early Play failed: {ex.Message}");
                    }
                }

                await m_playerController.PlayState.Buff();
                if (m_realPlayInfo?.IsAutoPlay == true && m_playerController.PauseState.IsPaused)
                {
                    await m_playerController.PauseState.Resume();
                }
            });
        }

        private async void SubPlayer_MediaEnded(object sender, EventArgs e)
        {
            await RunOnUiThreadAsync(async () => { await m_playerController.PlayState.Stop(); });
        }

        private async void SubPlayer_PositionChanged(object sender, double position)
        {
            await RunOnUiThreadAsync(async () =>
            {
                PositionChanged?.Invoke(this, position);

                if (m_abSeeking || ABPlay == null)
                {
                    return;
                }

                if (ABPlay.PointB != 0 && ABPlay.PointB != double.MaxValue && position > ABPlay.PointB)
                {
                    m_abSeeking = true;
                    try
                    {
                        await m_subPlayer.SetPosition(ABPlay.PointA);
                    }
                    finally
                    {
                        m_abSeeking = false;
                    }
                }
            });
        }

        private void SubPlayer_BufferCacheChanged(object sender, double cache)
        {
            _ = RunOnUiThreadAsync(() =>
            {
                EmitBufferCacheChanged(cache);
            });
        }

        private void EmitBufferingChanged(bool isBuffering, bool force = false)
        {
            bool shouldNotify;
            lock (m_bufferLock)
            {
                var now = DateTime.UtcNow;
                shouldNotify = force || m_isBuffering != isBuffering ||
                               (now - m_lastBufferingUiNotifyAt) >= BufferingNotifyMinInterval;
                m_isBuffering = isBuffering;
                if (!shouldNotify)
                {
                    return;
                }

                m_lastBufferingUiNotifyAt = now;
            }

            BufferingChanged?.Invoke(this, isBuffering);
        }

        private void EmitBufferCacheChanged(double cache, bool force = false)
        {
            var normalized = Math.Min(1, Math.Max(0, cache));
            bool shouldNotify;
            lock (m_bufferLock)
            {
                var now = DateTime.UtcNow;
                var delta = Math.Abs(m_bufferCache - normalized);
                shouldNotify = force || delta >= 0.01 ||
                               (now - m_lastBufferCacheNotifyAt) >= BufferCacheNotifyMinInterval;
                m_bufferCache = normalized;
                if (!shouldNotify)
                {
                    return;
                }

                m_lastBufferCacheNotifyAt = now;
            }

            BufferCacheChanged?.Invoke(this, normalized);
        }

        private void InitPlayerEvents(ISubPlayer subPlayer)
        {
            subPlayer.PlayerErrorOccurred += SubPlayerOnPlayerErrorOccurred;
            subPlayer.MediaOpened += SubPlayer_MediaOpened;
            subPlayer.MediaEnded += SubPlayer_MediaEnded;
            subPlayer.BufferingStarted += SubPlayer_BufferingStarted;
            subPlayer.BufferingEnded += SubPlayer_BufferingEnded;
            subPlayer.BufferCacheChanged += SubPlayer_BufferCacheChanged;
            subPlayer.PositionChanged += SubPlayer_PositionChanged;

            subPlayer.Volume = m_isMuted ? 0 : m_lastVolume;
            _ = subPlayer.SetMuted(m_isMuted);
        }

        private void UnLoadPlayerEvents(ISubPlayer subPlayer)
        {
            subPlayer.PlayerErrorOccurred -= SubPlayerOnPlayerErrorOccurred;
            subPlayer.MediaOpened -= SubPlayer_MediaOpened;
            subPlayer.MediaEnded -= SubPlayer_MediaEnded;
            subPlayer.BufferingStarted -= SubPlayer_BufferingStarted;
            subPlayer.BufferingEnded -= SubPlayer_BufferingEnded;
            subPlayer.BufferCacheChanged -= SubPlayer_BufferCacheChanged;
            subPlayer.PositionChanged -= SubPlayer_PositionChanged;
        }

        private static async Task RunOnUiThreadAsync(Action action)
        {
            if (action == null)
            {
                return;
            }

            var dispatcher = App.MainWindow?.DispatcherQueue;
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

            await dispatcher.RunAsync(DispatcherQueuePriority.Normal, () => action());
        }

        private static async Task RunOnUiThreadAsync(Func<Task> action)
        {
            if (action == null)
            {
                return;
            }

            var dispatcher = App.MainWindow?.DispatcherQueue;
            if (dispatcher == null)
            {
                await action();
                return;
            }

            if (dispatcher.HasThreadAccess)
            {
                await action();
                return;
            }

            var completionSource = new TaskCompletionSource<bool>();
            await dispatcher.RunAsync(DispatcherQueuePriority.Normal, async () =>
            {
                try
                {
                    await action();
                    completionSource.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    completionSource.TrySetException(ex);
                }
            });

            await completionSource.Task;
        }

        internal static async Task<byte[]> RenderElementToPngBytesAsync(UIElement element, double dpi)
        {
            if (element == null)
            {
                return null;
            }

            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await bitmap.RenderAsync(element);
            var pixelBuffer = await bitmap.GetPixelsAsync();

            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder
                .CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                (uint)bitmap.PixelWidth,
                (uint)bitmap.PixelHeight,
                dpi,
                dpi,
                pixelBuffer.ToArray());
            await encoder.FlushAsync();

            var dataReader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
            await dataReader.LoadAsync((uint)stream.Size);
            var bytes = new byte[(int)stream.Size];
            dataReader.ReadBytes(bytes);
            dataReader.Dispose();
            return bytes;
        }

        /// <summary>
        /// 抓取 MediaPlayer 当前画面并编码成 PNG。
        /// 视频画面是合成器渲染的，RenderTargetBitmap 只能拿到黑图，必须走帧服务模式
        /// （IsVideoFrameServerEnabled + VideoFrameAvailable + CopyFrameToVideoSurface）。
        /// 帧服务模式期间 MediaPlayerElement 不会自动渲染，所以拿到帧后立刻恢复原状态。
        /// </summary>
        internal static async Task<byte[]> CaptureMediaPlayerFrameToPngBytesAsync(MediaPlayer mediaPlayer,
            double fallbackWidth, double fallbackHeight)
        {
            if (mediaPlayer?.PlaybackSession == null)
            {
                return null;
            }

            var session = mediaPlayer.PlaybackSession;
            var width = session.NaturalVideoWidth;
            var height = session.NaturalVideoHeight;
            if (width == 0 || height == 0)
            {
                width = (uint)Math.Max(0, Math.Round(fallbackWidth));
                height = (uint)Math.Max(0, Math.Round(fallbackHeight));
            }

            if (width == 0 || height == 0)
            {
                _logger.Warn($"MediaPlayer 帧捕获跳过：拿不到画面尺寸 width={width}, height={height}");
                return null;
            }

            var wasFrameServerEnabled = mediaPlayer.IsVideoFrameServerEnabled;
            var completionSource = new TaskCompletionSource<bool>();
            CanvasBitmap canvasBitmap = null;

            void OnVideoFrameAvailable(MediaPlayer sender, object args)
            {
                if (completionSource.Task.IsCompleted)
                {
                    return;
                }

                try
                {
                    sender.CopyFrameToVideoSurface(canvasBitmap);
                    completionSource.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    completionSource.TrySetException(ex);
                }
            }

            try
            {
                var canvasDevice = CanvasDevice.GetSharedDevice();
                using var softwareBitmap = new SoftwareBitmap(BitmapPixelFormat.Rgba8, (int)width, (int)height,
                    BitmapAlphaMode.Ignore);
                canvasBitmap = CanvasBitmap.CreateFromSoftwareBitmap(canvasDevice, softwareBitmap);

                mediaPlayer.VideoFrameAvailable += OnVideoFrameAvailable;
                mediaPlayer.IsVideoFrameServerEnabled = true;

                // 暂停时不产生新帧，主动步进一帧触发解码；播放中则等下一帧即可
                if (session.PlaybackState != MediaPlaybackState.Playing)
                {
                    try
                    {
                        mediaPlayer.StepForwardOneFrame();
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("MediaPlayer 步进帧触发失败", ex);
                    }
                }

                var completed = await Task.WhenAny(completionSource.Task, Task.Delay(2000));
                if (completed != completionSource.Task ||
                    completionSource.Task.Status != TaskStatus.RanToCompletion)
                {
                    _logger.Warn("MediaPlayer 帧捕获超时或失败");
                    return null;
                }

                using var stream = new InMemoryRandomAccessStream();
                await canvasBitmap.SaveAsync(stream, CanvasBitmapFileFormat.Png);
                stream.Seek(0);
                var bytes = new byte[stream.Size];
                using var dataReader = new DataReader(stream.GetInputStreamAt(0));
                await dataReader.LoadAsync((uint)stream.Size);
                dataReader.ReadBytes(bytes);
                _logger.Info($"MediaPlayer 帧捕获成功: {width}x{height}, {bytes.Length} bytes");
                return bytes;
            }
            catch (Exception ex)
            {
                _logger.Warn("MediaPlayer 帧捕获异常", ex);
                return null;
            }
            finally
            {
                mediaPlayer.VideoFrameAvailable -= OnVideoFrameAvailable;
                mediaPlayer.IsVideoFrameServerEnabled = wasFrameServerEnabled;
                canvasBitmap?.Dispose();
            }
        }

        internal static void ApplyStretch(MediaPlayerElement playerElement, RealPlayInfo playInfo, int mode)
        {
            if (playerElement == null)
            {
                return;
            }

            switch (mode)
            {
                case 0:
                    playerElement.Width = double.NaN;
                    playerElement.Height = double.NaN;
                    playerElement.Stretch = Stretch.Uniform;
                    break;
                case 1:
                    playerElement.Width = double.NaN;
                    playerElement.Height = double.NaN;
                    playerElement.Stretch = Stretch.UniformToFill;
                    break;
                case 2:
                    playerElement.Stretch = Stretch.Fill;
                    playerElement.Height = double.NaN;
                    playerElement.Width = double.NaN;
                    break;
                case 3:
                    playerElement.Stretch = Stretch.Fill;
                    playerElement.Height = double.NaN;
                    playerElement.Width = double.NaN;
                    break;
                case 4:
                    if (playInfo?.DashInfo?.Video != null && playInfo.DashInfo.Video.Height != 0)
                    {
                        playerElement.Stretch = Stretch.Fill;
                    }
                    else
                    {
                        playerElement.Stretch = Stretch.None;
                        playerElement.Width = double.NaN;
                        playerElement.Height = double.NaN;
                    }
                    break;
                default:
                    break;
            }
        }

        /// <summary>
        /// 把 MediaSource 包成挂了系统媒体显示信息（标题/封面）的播放项。
        /// MediaPlayer 自己维护的系统媒体会话读取的是播放项的显示属性，
        /// 只设置 SystemMediaTransportControls.DisplayUpdater 会被它覆盖掉。
        /// </summary>
        internal static async Task<MediaPlaybackItem> CreateSystemMediaPlaybackItemAsync(MediaSource source, RealPlayInfo playInfo)
        {
            if (source == null)
            {
                return null;
            }

            var playbackItem = new MediaPlaybackItem(source);
            return await ApplySystemMediaDisplayPropertiesAsync(playbackItem, playInfo);
        }

        /// <summary>
        /// 给播放项挂上系统媒体控制显示信息（标题/封面）
        /// </summary>
        internal static async Task<MediaPlaybackItem> ApplySystemMediaDisplayPropertiesAsync(MediaPlaybackItem playbackItem, RealPlayInfo playInfo)
        {
            if (playbackItem == null || playInfo == null)
            {
                return playbackItem;
            }

            try
            {
                var displayProperties = playbackItem.GetDisplayProperties();
                displayProperties.Type = MediaPlaybackType.Video;
                if (!string.IsNullOrWhiteSpace(playInfo.Title))
                {
                    displayProperties.VideoProperties.Title = playInfo.Title;
                }
                displayProperties.Thumbnail = await CreateSystemMediaThumbnailAsync(playInfo.Cover);
                playbackItem.ApplyDisplayProperties(displayProperties);
                _logger.Info($"系统媒体显示信息已设置: title={playInfo.Title}, cover={playInfo.Cover}, hasThumbnail={displayProperties.Thumbnail != null}");
            }
            catch (Exception ex)
            {
                _logger.Warn($"设置播放项系统媒体显示信息失败: cover={playInfo.Cover}", ex);
            }

            return playbackItem;
        }

        /// <summary>
        /// 创建系统媒体控制用的封面引用，支持网络地址、协议相对地址（//开头）和本地文件路径
        /// </summary>
        internal static async Task<RandomAccessStreamReference> CreateSystemMediaThumbnailAsync(string cover)
        {
            if (string.IsNullOrWhiteSpace(cover))
            {
                return null;
            }

            try
            {
                if (cover.StartsWith("//"))
                {
                    cover = "https:" + cover;
                }
                if (cover.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    return RandomAccessStreamReference.CreateFromUri(new Uri(cover));
                }

                var coverFile = await StorageFile.GetFileFromPathAsync(cover);
                return RandomAccessStreamReference.CreateFromFile(coverFile);
            }
            catch (Exception ex)
            {
                _logger.Warn($"创建系统媒体封面失败: {cover}", ex);
                return null;
            }
        }
    }
}
