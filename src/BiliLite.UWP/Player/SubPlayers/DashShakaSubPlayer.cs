using System;
using System.Threading.Tasks;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Player;
using BiliLite.Player.MediaInfos;
using BiliLite.Player.ShakaPlayer.Extensions;
using BiliLite.Player.WebPlayer;
using BiliLite.Player.WebPlayer.Models;
using BiliLite.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliLite.Player.SubPlayers
{
    public class DashShakaSubPlayer : ISubPlayer, ISubWebPlayer, IDisposable
    {
        private static readonly ILogger _logger = GlobalLogger.FromCurrentType();
        private readonly Panel m_playerHost;
        private readonly bool m_useSharedPlayerControl;
        private bool m_playerControlEventsBound;
        private ShakaPlayerControl m_playerControl;
        private string m_url;
        private double m_position;
        private bool m_isBuffering;
        private double m_bufferCache = 1;
        private bool m_isMuted;
        private double m_duration;
        private bool m_isPlaying;
        // 仅音频切换会重载播放器页面，重载完成后按此标记恢复播放状态
        private bool m_resumeAfterLoad;
        // 当前是否使用 DASH(MPD) 模式；该模式下播放失败需要回退到音视频分离模式
        private bool m_usingDashMode;
        private bool m_dashModeFallbackDone;

        public DashShakaSubPlayer(Panel playerHost, ShakaPlayerControl sharedPlayerControl = null)
        {
            m_playerHost = playerHost;
            if (sharedPlayerControl != null)
            {
                m_playerControl = sharedPlayerControl;
                m_useSharedPlayerControl = true;
            }
        }

        public override RealPlayerType Type { get; } = RealPlayerType.ShakaPlayer;

        public BaseWebPlayer WebPlayer => m_playerControl;

        public override double Volume
        {
            get => m_playerControl?.Volume ?? 1;
            set => m_playerControl?.SetVolume(value);
        }

        public override double Position => m_position;

        public override FrameworkElement PlayerView => m_playerControl;

        public override double Duration => m_duration > 0
            ? m_duration
            : base.Duration;

        public override bool IsMuted
        {
            get => m_isMuted;
            set => m_isMuted = value;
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
                Data = new ShakaPlayerCollectInfoData()
                {
                    WebPlayer = m_playerControl,
                },
                RealPlayInfo = m_realPlayInfo,
                Type = "ShakaPlayer",
                Url = m_url,
            };
        }

        public override async Task Load()
        {
            var audioOnly = m_realPlayInfo?.AudioOnly == true;
            var dashInfo = m_realPlayInfo?.DashInfo;
            var audioUrl = dashInfo?.Audio?.Url ?? string.Empty;
            if (dashInfo?.Video?.Url == null
                && !(audioOnly && !string.IsNullOrEmpty(audioUrl)))
            {
                EmitError(PlayerError.PlayerErrorCode.PlayUrlError, "Dash 视频地址为空", PlayerError.RetryStrategy.NoRetry);
                return;
            }

            if (audioOnly && string.IsNullOrEmpty(audioUrl))
            {
                EmitError(PlayerError.PlayerErrorCode.PlayUrlError, "Dash 音频地址为空", PlayerError.RetryStrategy.NoRetry);
                return;
            }

            var isLocal = m_realPlayInfo.IsLocal;
            // 容器类型：在线取 playurl 的 mimeType，本地按扩展名判断（FLAC 可能是 m4s 容器内的编码，不能按 codec 猜）
            var videoContentType = ShakaExtensions.ResolveVideoContentType(isLocal,
                dashInfo?.Video?.MimeType);
            var audioContentType = ShakaExtensions.ResolveAudioContentType(audioUrl, isLocal,
                dashInfo?.Audio?.MimeType);

            EnsurePlayerControl();
            AttachPlayerControl();
            m_url = dashInfo.Video?.Url;
            m_dashModeFallbackDone = false;
            m_usingDashMode = false;

            // Dash 模式优先：即使当前是仅音频起播，也把 MPD 一起下发，
            // 这样切回视频时仍回到单播放器 DASH 模式，而不是变成音视频分离。
            if (IsDashModeEnabled() && ShakaExtensions.CanBuildDashManifest(dashInfo))
            {
                var mpd = await BuildDashManifest(audioUrl);
                if (!string.IsNullOrWhiteSpace(mpd))
                {
                    m_usingDashMode = true;
                    _logger.Info($"Shaka.Load: 使用 DASH(MPD) 模式播放, audioOnly={audioOnly}");
                    // 音频地址一并下发：运行时切仅音频时页面直接用 audio 元素承载音轨
                    await m_playerControl.LoadDashManifest(mpd, audioUrl, audioContentType, isLocal, audioOnly);
                    await SetRate(m_rate);
                    return;
                }
            }

            await m_playerControl.LoadUrl(m_url, audioUrl, isLocal, audioOnly,
                videoContentType, audioContentType);
            await SetRate(m_rate);
        }

        private static bool IsDashModeEnabled()
        {
            return SettingService.GetValue(SettingConstants.Player.WEB_PLAYER_DASH_MODE,
                SettingConstants.Player.DEFAULT_WEB_PLAYER_DASH_MODE);
        }

        private async Task<string> BuildDashManifest(string audioUrl)
        {
            try
            {
                var dashInfo = m_realPlayInfo?.DashInfo;
                var videoUrl = await m_playerControl.MapLocalUrl(dashInfo?.Video?.Url, m_realPlayInfo.IsLocal);
                var mappedAudioUrl = await m_playerControl.MapLocalUrl(audioUrl, m_realPlayInfo.IsLocal);
                // playurl 有时不返回 dash 时长，用播放信息里的总时长兜底，保证 MPD 时间轴有权威时长
                var duration = dashInfo?.Duration > 0 ? dashInfo.Duration : m_realPlayInfo?.TotalDuration ?? 0;
                return ShakaExtensions.BuildDashManifest(dashInfo, videoUrl, mappedAudioUrl, duration);
            }
            catch (Exception ex)
            {
                _logger.Warn("Shaka.Load: 生成 DASH MPD 失败，回退音视频分离模式", ex);
                return null;
            }
        }

        /// <summary>
        /// 运行时切换仅音频：页面内暂停并冻结 video、由 audio 元素接管音轨，不重新导航页面。
        /// （直播侧同样是轻量切换，见 LiveShakaPlayer；两者的差异只在页面内部实现。）
        /// </summary>
        public override async Task SetVideoEnable(bool enable)
        {
            if (m_playerControl == null)
            {
                return;
            }

            var audioOnly = !enable;
            if (m_realPlayInfo != null)
            {
                m_realPlayInfo.AudioOnly = audioOnly;
            }

            await m_playerControl.SetAudioOnly(audioOnly);
        }

        public override async Task Buff()
        {
        }

        public override async Task Play()
        {
            EnsurePlayerControl();
            AttachPlayerControl();
            m_isPlaying = true;
            await m_playerControl.Resume();
        }

        public override async Task Stop()
        {
            m_isPlaying = false;
            if (m_playerControl == null)
            {
                return;
            }

            await m_playerControl.Pause();
            ReleasePlayerControl();
        }

        public override async Task Fault()
        {
            m_isPlaying = false;
            if (m_playerControl == null)
            {
                return;
            }

            await m_playerControl.Pause();
            ReleasePlayerControl();
        }

        public override async Task Pause()
        {
            m_isPlaying = false;
            if (m_playerControl == null)
            {
                return;
            }

            await m_playerControl.Pause();
        }

        public override async Task Resume()
        {
            EnsurePlayerControl();
            AttachPlayerControl();
            m_isPlaying = true;
            await m_playerControl.Resume();
        }

        public override async Task SetRate(double value)
        {
            m_rate = value;
            if (m_playerControl == null)
            {
                return;
            }

            await m_playerControl.SetRate(value);
        }

        public override async Task SetPosition(double value)
        {
            value = NormalizeSeekPosition(value);
            m_position = value;
            if (m_playerControl == null)
            {
                return;
            }

            await m_playerControl.Seek(value);
        }

        public override async Task SetMuted(bool muted)
        {
            await base.SetMuted(muted);
            if (muted)
            {
                if (m_playerControl == null)
                {
                    return;
                }

                await m_playerControl.SetVolume(0);
                return;
            }

            var volume = m_lastVolumeBeforeMuted <= 0 ? 1 : m_lastVolumeBeforeMuted;
            if (m_playerControl != null)
            {
                await m_playerControl.SetVolume(volume);
            }
        }

        public override async Task<byte[]> CaptureAsync()
        {
            if (m_playerControl == null)
            {
                return null;
            }

            // 仅音频模式没有画面可截取
            if (m_realPlayInfo?.AudioOnly == true)
            {
                return null;
            }

            return await m_playerControl.CaptureVideo();
        }

        private void InitPlayerEvent()
        {
            m_playerControl.PlayerLoaded += PlayerControlOnPlayerLoaded;
            m_playerControl.Ended += PlayerControlOnEnded;
            m_playerControl.PositionChanged += PlayerControlOnPositionChanged;
            m_playerControl.PlaybackFailed += PlayerControlOnPlaybackFailed;
        }

        private void UnInitPlayerEvent()
        {
            if (m_playerControl == null)
            {
                return;
            }

            m_playerControl.PlayerLoaded -= PlayerControlOnPlayerLoaded;
            m_playerControl.Ended -= PlayerControlOnEnded;
            m_playerControl.PositionChanged -= PlayerControlOnPositionChanged;
            m_playerControl.PlaybackFailed -= PlayerControlOnPlaybackFailed;
        }

        private void EnsurePlayerControl()
        {
            if (m_playerControl == null)
            {
                m_playerControl = new ShakaPlayerControl
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Width = double.NaN,
                    Height = double.NaN,
                };
                InitPlayerEvent();
                m_playerControlEventsBound = true;
                return;
            }

            // 共享控件在 Release 时不会置空，复用前需重新绑定事件。
            if (m_useSharedPlayerControl && !m_playerControlEventsBound)
            {
                InitPlayerEvent();
                m_playerControlEventsBound = true;
            }
        }

        private void AttachPlayerControl()
        {
            if (m_playerControl == null)
            {
                return;
            }

            if (m_playerControl.Parent == m_playerHost)
            {
                return;
            }

            if (m_useSharedPlayerControl)
            {
                _logger.Warn("Shaka.AttachPlayerControl shared control missing from host; skip dynamic insert");
                return;
            }

            if (m_playerControl.Parent is Panel oldParent)
            {
                oldParent.Children.Remove(m_playerControl);
            }

            m_playerHost?.Children.Insert(0, m_playerControl);
        }

        private void ReleasePlayerControl()
        {
            if (m_playerControl == null)
            {
                return;
            }

            UnInitPlayerEvent();
            m_playerControlEventsBound = false;
            if (m_useSharedPlayerControl)
            {
                // 共享控件由 XAML 声明承载并复用，不销毁、不从宿主移除。
                return;
            }

            m_playerHost?.Children.Remove(m_playerControl);
            m_playerControl.Dispose();
            m_playerControl = null;
        }

        /// <summary>
        /// 释放子播放器：页面关闭/切换播放器时调用。
        /// 共享的 ShakaPlayerControl 由 XAML 声明承载，不能整体销毁，但必须关掉它内部的 WebView2 实例，
        /// 否则关掉页面后页面进程、解码器和 DevTools 窗口都不会释放。
        /// </summary>
        public void Dispose()
        {
            UnInitPlayerEvent();
            m_playerControlEventsBound = false;
            if (m_useSharedPlayerControl)
            {
                m_playerControl?.Stop();
                return;
            }

            ReleasePlayerControl();
        }

        private void PlayerControlOnPositionChanged(object sender, double e)
        {
            m_position = e;
            PositionChanged?.Invoke(this, e);
        }

        /// <summary>
        /// DASH(MPD) 模式播放失败（如 CDN 不允许跨域）时回退到音视频分离模式，避免黑屏无法恢复。
        /// </summary>
        private async void PlayerControlOnPlaybackFailed(object sender, string message)
        {
            if (!m_usingDashMode || m_dashModeFallbackDone || m_playerControl == null)
            {
                return;
            }

            m_dashModeFallbackDone = true;
            m_usingDashMode = false;
            _logger.Warn($"Shaka: DASH(MPD) 模式播放失败，回退音视频分离模式：{message}");

            var position = m_position;
            m_resumeAfterLoad = m_isPlaying;
            var audioUrl = m_realPlayInfo?.DashInfo?.Audio?.Url ?? string.Empty;
            await m_playerControl.LoadUrl(m_url, audioUrl, m_realPlayInfo?.IsLocal == true);
            await SetPosition(position);
        }

        private void PlayerControlOnEnded(object sender, EventArgs e)
        {
            MediaEnded?.Invoke(this, EventArgs.Empty);
        }

        private async void PlayerControlOnPlayerLoaded(object sender, ShakaPlayerLoadedData e)
        {
            m_duration = e?.Duration ?? 0;
            MediaOpened?.Invoke(this, EventArgs.Empty);
            await Task.Delay(50);
            m_isBuffering = true;
            m_bufferCache = 0;
            EmitBufferCacheChanged(m_bufferCache);
            BufferingStarted?.Invoke(this, EventArgs.Empty);
            await Task.Delay(50);
            m_isBuffering = false;
            m_bufferCache = 1;
            EmitBufferCacheChanged(m_bufferCache);
            BufferingEnded?.Invoke(this, EventArgs.Empty);

            // 仅音频切换会重载播放器页面，这里恢复重载前的播放/暂停状态
            if (!m_resumeAfterLoad)
            {
                return;
            }

            m_resumeAfterLoad = false;
            m_isPlaying = true;
            await m_playerControl.Resume();
        }
    }
}
