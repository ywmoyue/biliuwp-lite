using System;
using System.Threading.Tasks;
using BiliLite.Controls;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Player;
using BiliLite.Player.MediaInfos;
using BiliLite.Player.WebPlayer;
using BiliLite.Player.WebPlayer.Models;
using BiliLite.Services;
using Windows.UI.Xaml;

namespace BiliLite.Player.SubPlayers
{
    public class LiveShakaPlayer : ISubPlayer, ISubWebPlayer
    {
        private ShakaPlayerControl m_ShakaPlayerControl;
        private PlayerConfig m_playerConfig;
        private string m_url;
        private double m_position;
        private bool m_usingAudioOnlyStream;

        public LiveShakaPlayer(PlayerConfig playerConfig, ShakaPlayerControl shakaPlayerControl)
        {
            m_playerConfig = playerConfig;
            m_ShakaPlayerControl = shakaPlayerControl;
            InitPlayerEvent();
        }

        public override RealPlayerType Type { get; } = RealPlayerType.ShakaPlayer;

        public BaseWebPlayer WebPlayer => m_ShakaPlayerControl;

        public override double Volume
        {
            get => m_ShakaPlayerControl.Volume;
            set => m_ShakaPlayerControl.SetVolume(value);
        }

        public override double Position => m_position;

        public override FrameworkElement PlayerView => m_ShakaPlayerControl;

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
                    WebPlayer = m_ShakaPlayerControl,
                },
                RealPlayInfo = m_realPlayInfo,
                Type = "ShakaPlayer",
                Url = m_url,
            };
        }

        public override async Task Load()
        {
            var urls = m_realPlayInfo.PlayUrls;
            var hasAudioFlv = urls?.AudioFlvUrls != null && urls.AudioFlvUrls.Count > 0;
            var autoFallback = SettingService.GetValue(
                SettingConstants.Player.AUTO_FALLBACK,
                SettingConstants.Player.DEFAULT_AUTO_FALLBACK);

            // B站 CDN 的纯音频流（only_audio=1）仅在 FLV 上生效；
            // ShakaPlayer 不支持 FLV，开启自动回落时切换给支持 FLV 的播放器。
            if (m_realPlayInfo.AudioOnly && hasAudioFlv && autoFallback)
            {
                EmitError(PlayerError.PlayerErrorCode.NeedUseOtherPlayerError, "纯音频模式需要切换至支持 FLV 的播放器", PlayerError.RetryStrategy.Normal);
                return;
            }

            var useAudioOnly = m_realPlayInfo.AudioOnly && urls?.AudioHlsUrls != null && urls.AudioHlsUrls.Count > 0;
            var targetUrls = useAudioOnly ? urls.AudioHlsUrls : urls?.HlsUrls;

            // shakaPlayer 不支持 flv流
            if (targetUrls == null || targetUrls.Count == 0)
            {
                if ((useAudioOnly && urls?.AudioFlvUrls?.Count > 0) || urls?.FlvUrls != null)
                {
                    EmitError(PlayerError.PlayerErrorCode.NeedUseOtherPlayerError, "需要切换其他播放器", PlayerError.RetryStrategy.Normal);
                    return;
                }
                EmitError(PlayerError.PlayerErrorCode.PlayUrlError, "获取播放地址失败", PlayerError.RetryStrategy.NoRetry);
                return;
            }

            var defaultPlayerMode = m_playerConfig.PlayMode;
            var selectRouteLine = m_playerConfig.SelectedRouteLine;
            var url = "";
            var manualUrl = m_realPlayInfo.ManualPlayUrl;

            if (!useAudioOnly && !string.IsNullOrEmpty(manualUrl) && SettingService.GetValue(SettingConstants.Live.LOW_DELAY_MODE,
                    SettingConstants.Live.DEFAULT_LOW_DELAY_MODE))
            {
                url = manualUrl;
            }
            else
            {
                var safeIndex = selectRouteLine >= 0 && selectRouteLine < targetUrls.Count ? selectRouteLine : 0;
                url = targetUrls[safeIndex].Url;
            }

            m_usingAudioOnlyStream = useAudioOnly;
            m_url = url;

            // ShakaPlayer 仅支持 HLS，固定传 Hls 确保 contentType 为 application/vnd.apple.mpegurl
            await m_ShakaPlayerControl.LoadLiveUrl(m_url, LivePlayerMode.Hls.ToString());
            await SetRate(m_rate);
        }

        public override async Task Buff()
        {
        }

        public override async Task Play()
        {
            await m_ShakaPlayerControl.Resume();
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
            await m_ShakaPlayerControl.Pause();
        }

        public override async Task Resume()
        {
            await m_ShakaPlayerControl.Resume();
        }

        public override async Task SetRate(double value)
        {
            m_rate = value;
            await m_ShakaPlayerControl.SetRate(value);
        }

        public override async Task SetPosition(double value)
        {
            value = NormalizeSeekPosition(value);
            m_position = value;
            await m_ShakaPlayerControl.Seek(value);
        }

        /// <summary>
        /// 仅音频模式：有纯音频流地址时自动在纯音频流与普通复用流之间切换；
        /// 无纯音频流地址时退化为只切换画面显示。
        /// </summary>
        public override async Task SetVideoEnable(bool enable)
        {
            if (m_ShakaPlayerControl == null)
            {
                return;
            }

            var audioOnly = !enable;
            if (m_realPlayInfo != null)
            {
                m_realPlayInfo.AudioOnly = audioOnly;
            }

            var hasAudioStream = (m_realPlayInfo?.PlayUrls?.AudioHlsUrls != null && m_realPlayInfo.PlayUrls.AudioHlsUrls.Count > 0)
                || (m_realPlayInfo?.PlayUrls?.AudioFlvUrls != null && m_realPlayInfo.PlayUrls.AudioFlvUrls.Count > 0);
            var autoFallback = SettingService.GetValue(
                SettingConstants.Player.AUTO_FALLBACK,
                SettingConstants.Player.DEFAULT_AUTO_FALLBACK);
            var needSwitchPlayer = audioOnly
                && m_realPlayInfo?.PlayUrls?.AudioFlvUrls?.Count > 0
                && autoFallback;
            var targetUseAudioStream = audioOnly && hasAudioStream;
            if (needSwitchPlayer || targetUseAudioStream != m_usingAudioOnlyStream)
            {
                await Load();
                if (needSwitchPlayer)
                {
                    return;
                }
            }

            await m_ShakaPlayerControl.SetAudioOnly(audioOnly);
        }

        private async Task StopCore()
        {
            await m_ShakaPlayerControl.Pause();
        }

        private void InitPlayerEvent()
        {
            m_ShakaPlayerControl.PlayerLoaded += ShakaPlayerControl_PlayerLoaded;
            m_ShakaPlayerControl.Ended += ShakaPlayerControlOnEnded;
            m_ShakaPlayerControl.PositionChanged += ShakaPlayerControlOnPositionChanged;
        }

        private void ShakaPlayerControlOnPositionChanged(object sender, double e)
        {
            m_position = e;
            PositionChanged?.Invoke(this, e);
        }

        private void ShakaPlayerControlOnEnded(object sender, EventArgs e)
        {
            MediaEnded?.Invoke(this, EventArgs.Empty);
        }

        private async void ShakaPlayerControl_PlayerLoaded(object sender, ShakaPlayerLoadedData e)
        {
            MediaOpened?.Invoke(this, EventArgs.Empty);
            await Task.Delay(50);
            BufferingStarted?.Invoke(this, EventArgs.Empty);
            await Task.Delay(50);
            BufferingEnded?.Invoke(this, EventArgs.Empty);
        }
    }
}
