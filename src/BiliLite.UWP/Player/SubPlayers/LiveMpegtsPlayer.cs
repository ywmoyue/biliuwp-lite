using BiliLite.Models.Common.Player;
using BiliLite.Models.Common;
using BiliLite.Player.MediaInfos;
using BiliLite.Player.WebPlayer.Models;
using BiliLite.Player.WebPlayer;
using BiliLite.Services;
using System;
using System.Threading.Tasks;
using System.Linq;
using Windows.UI.Xaml;

namespace BiliLite.Player.SubPlayers;

public class LiveMpegtsPlayer : ISubPlayer, ISubWebPlayer
{
    private MpegtsPlayerControl m_playerControl;
    private PlayerConfig m_playerConfig;
    private string m_url;
    private double m_position;
    private bool m_usingAudioOnlyStream;

    public LiveMpegtsPlayer(PlayerConfig playerConfig, MpegtsPlayerControl playerControl)
    {
        m_playerConfig = playerConfig;
        m_playerControl = playerControl;
        InitPlayerEvent();
    }

    public override RealPlayerType Type { get; } = RealPlayerType.Mpegts;

    public BaseWebPlayer WebPlayer => m_playerControl;

    public override double Volume
    {
        get => m_playerControl.Volume;
        set => m_playerControl.SetVolume(value);
    }

    public override double Position => m_position;

    public override FrameworkElement PlayerView => m_playerControl;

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
        var urls = m_realPlayInfo.PlayUrls;
        var useAudioOnly = m_realPlayInfo.AudioOnly && urls?.AudioFlvUrls != null && urls.AudioFlvUrls.Count > 0;
        var targetUrls = useAudioOnly ? urls.AudioFlvUrls : urls?.FlvUrls;

        // Mpegts 不支持 hls流
        if (targetUrls == null || targetUrls.Count == 0)
        {
            if ((useAudioOnly && urls?.AudioHlsUrls?.Count > 0) || urls?.HlsUrls != null)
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

        // Mpegts 仅支持 FLV，固定传 Flv 确保 contentType 为 video/x-flv
        await m_playerControl.LoadLiveUrl(m_url, LivePlayerMode.Flv.ToString());
        await SetRate(m_rate);
    }

    public override async Task Buff()
    {
    }

    public override async Task Play()
    {
        await m_playerControl.Resume();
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
        await m_playerControl.Pause();
    }

    public override async Task Resume()
    {
        await m_playerControl.Resume();
    }

    public override async Task SetRate(double value)
    {
        m_rate = value;
        await m_playerControl.SetRate(value);
    }

    public override async Task SetPosition(double value)
    {
        value = NormalizeSeekPosition(value);
        m_position = value;
        await m_playerControl.Seek(value);
    }

    /// <summary>
    /// 仅音频模式：有纯音频流地址时自动在纯音频流与普通复用流之间切换；
    /// 无纯音频流地址时退化为只切换画面显示。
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

        var hasAudioStream = m_realPlayInfo?.PlayUrls?.AudioFlvUrls != null && m_realPlayInfo.PlayUrls.AudioFlvUrls.Count > 0;
        var targetUseAudioStream = audioOnly && hasAudioStream;
        if (targetUseAudioStream != m_usingAudioOnlyStream)
        {
            await Load();
        }

        await m_playerControl.SetAudioOnly(audioOnly);
    }

    private async Task StopCore()
    {
        await m_playerControl.Pause();
    }

    private void InitPlayerEvent()
    {
        m_playerControl.PlayerLoaded += ShakaPlayerControl_PlayerLoaded;
        m_playerControl.Ended += ShakaPlayerControlOnEnded;
        m_playerControl.PositionChanged += ShakaPlayerControlOnPositionChanged;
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
