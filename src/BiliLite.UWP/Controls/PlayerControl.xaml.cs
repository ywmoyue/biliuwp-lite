using Atelier39;
using BiliLite.Controls.Common;
using BiliLite.Controls.Dialogs;
using BiliLite.Converters;
using BiliLite.Extensions;
using BiliLite.Extensions.Notifications;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Danmaku;
using BiliLite.Models.Common.Player;
using BiliLite.Models.Common.Video;
using BiliLite.Models.Common.Video.PlayUrlInfos;
using BiliLite.Models.Exceptions;
using BiliLite.Modules;
using BiliLite.Modules.ExtraInterface;
using BiliLite.Modules.Player;
using BiliLite.Player;
using BiliLite.Player.Controllers;
using BiliLite.Player.MediaInfos;
using BiliLite.Player.States.PlayStates;
using BiliLite.Services;
using BiliLite.Services.Interfaces;
using BiliLite.ViewModels;
using BiliLite.ViewModels.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using NSDanmaku.Model;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Display;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System.Display;
using Windows.UI;
using Windows.UI.Input;
using Windows.UI.Text;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;
using PlayInfo = BiliLite.Models.Common.Video.PlayInfo;
//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了“用户控件”项模板

namespace BiliLite.Controls
{
    public sealed partial class PlayerControl : UserControl, IDisposable
    {
        private static readonly ILogger _logger = GlobalLogger.FromCurrentType();
        private readonly DanmakuEngineType m_danmakuEngine;
        private readonly bool m_useNsDanmaku = true;
        private readonly IDanmakuController m_danmakuController;
        private readonly VideoDanmakuSettingsControlViewModel m_danmakuSettingsControlViewModel;
        private readonly PlayControlViewModel m_viewModel;
        private readonly PlayerToastService m_playerToastService;
        private readonly PlaySpeedMenuService m_playSpeedMenuService;
        private readonly SoundQualitySliderTooltipConverter m_soundQualitySliderTooltipConverter;
        private readonly QualitySliderTooltipConverter m_qualitySliderTooltipConverter;
        private readonly PlaySpeedSliderTooltipConverter m_playSpeedSliderTooltipConverter;
        public event PropertyChangedEventHandler PropertyChanged;
        private GestureRecognizer gestureRecognizer;
        private bool m_firstMediaPlayed;
        private ThemeService m_themeService;
        private bool m_isLocalFileMode;
        private readonly IPlayerSponsorBlockControl m_playerSponsorBlockControl;
        private readonly IPlayerControlToolBar m_playerControlToolBar;
        private readonly BasePlayerController m_playerController;
        private readonly PlayerConfig m_videoPlayerConfig;
        private RealPlayInfo m_realPlayInfo;
        private VideoPlayer m_videoPlayer;
        private bool m_ignoreNextStoppedState;
        private bool m_newPlayerBuffering;
        private double m_newPlayerBufferCache;
        private bool m_isDisposing;
        private bool m_isLoaded;
        private bool m_isDisposed;
        private double m_pendingSeekPosition = -1;
        private DateTime m_lastBufferingUiUpdateAt = DateTime.MinValue;
        private static readonly TimeSpan BufferingUiUpdateInterval = TimeSpan.FromMilliseconds(120);
        private bool m_lockPlayerVolume;
        private bool m_updatingVolumeSlider;

        /// <summary>
        /// 鼠标滚轮每一格（120）调节的音量比例
        /// </summary>
        private const double WHEEL_VOLUME_STEP = 0.05;
        private const int WHEEL_DELTA_UNIT = 120;
        private bool m_hasReportedHistory = false;

        private void UpdatePlayerHostVisibility(RealPlayerType playerType)
        {
            m_viewModel.RealPlayerType = playerType;
            var showWebPlayerToolbarButton = playerType == RealPlayerType.ShakaPlayer || playerType == RealPlayerType.Mpegts;
            m_viewModel.ShowWebPlayerToolbarButton = showWebPlayerToolbarButton;
            if (!showWebPlayerToolbarButton)
            {
                m_viewModel.ShowWebPlayerToolbar = false;
            }
        }

        private void DoPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        InteractionVideoVM interactionVideoVM;

        public Canvas PlayerToastContainer => ToolTipContainer;

        /// <summary>
        /// 铺满窗口事件
        /// </summary>
        public event EventHandler<bool> FullWindowEvent;
        /// <summary>
        /// 全屏事件
        /// </summary>
        public event EventHandler<bool> FullScreenEvent;
        /// <summary>
        /// 全部播放完毕
        /// </summary>
        public event EventHandler AllMediaEndEvent;
        /// <summary>
        /// 切换剧集事件
        /// </summary>

        public event EventHandler<int> ChangeEpisodeEvent;
        public event EventHandler<PlayState> PlayStateChanged;
        public event EventHandler<PlayStateChangedEventArgs> PlayStateChangedV2;
        /// <summary>
        /// 播放列表
        /// </summary>
        public List<PlayInfo> PlayInfos { get; set; }
        /// <summary>
        /// 当前播放
        /// </summary>
        public int CurrentPlayIndex { get; set; }

        public bool IsPlaying => GetCurrentPlayState() == PlayState.Playing;

        /// <summary>
        /// 当前播放
        /// </summary>
        public PlayInfo CurrentPlayItem { get; set; }
        readonly PlayerVM playerHelper;
        readonly NSDanmaku.Helper.DanmakuParse danmakuParse;
        private BiliPlayUrlQualitesInfo _playUrlInfo;
        private PlayerKeyRightAction m_playerKeyRightAction;
        /// <summary>
        /// 播放地址信息
        /// </summary>
        public BiliPlayUrlQualitesInfo playUrlInfo
        {
            get { return _playUrlInfo; }
            set { _playUrlInfo = value; DoPropertyChanged("playUrlInfo"); }
        }

        private readonly bool m_autoSkipOpEdFlag = false;
        private DispatcherTimer m_autoRefreshTimer;
        private DispatcherTimer m_positionTimer;
        DispatcherTimer danmuTimer;
        /// <summary>
        /// 弹幕信息
        /// </summary>
        IDictionary<int, List<NSDanmaku.Model.DanmakuModel>> danmakuPool = new Dictionary<int, List<NSDanmaku.Model.DanmakuModel>>();
        List<int> danmakuLoadedSegment;
        DisplayRequest dispRequest;
        SystemMediaTransportControls _systemMediaTransportControls;
        DispatcherTimer timer_focus;
        private readonly DanmakuListControl m_danmakuListControl;
        public double CurrentPosition => GetCurrentPosition();

        // TODO: 后续迁移新版状态模式，不再维护这个旧版枚举状态方法
        private PlayState GetCurrentPlayState()
        {
            var playState = m_viewModel.CurrentPlayState ?? m_playerController?.PlayState;
            if (playState == null)
            {
                return PlayState.End;
            }

            if (playState.IsFault)
            {
                return PlayState.Error;
            }

            if (playState.IsStopped || playState.IsIdle)
            {
                return PlayState.End;
            }

            if (playState.IsLoading)
            {
                return PlayState.Loading;
            }

            if (playState.IsBuffering || playState.IsPlaying)
            {
                return m_playerController?.PauseState?.IsPaused == true
                    ? PlayState.Pause
                    : PlayState.Playing;
            }

            return PlayState.End;
        }

        private double GetCurrentPosition() => m_videoPlayer?.Position ?? 0;

        private double GetCurrentDuration()
        {
            var playerDuration = m_videoPlayer?.Duration ?? 0;
            if (playerDuration > 0)
            {
                return playerDuration;
            }

            return CurrentPlayItem?.duration ?? 0;
        }
        /// <summary>
        /// 当前选中的字幕名称
        /// </summary>
        private string CurrentSubtitleName { get; set; } = "无";

        DisplayInformation displayInformation = DisplayInformation.GetForCurrentView();

        public PlayerControl()
        {
            m_viewModel = new PlayControlViewModel();
            m_playSpeedMenuService = App.ServiceProvider.GetRequiredService<PlaySpeedMenuService>();
            m_playerToastService = App.ServiceProvider.GetRequiredService<PlayerToastService>();
            m_themeService = App.ServiceProvider.GetRequiredService<ThemeService>();
            m_playerToastService.Init(this);
            InitializeComponent();

            m_videoPlayerConfig = new PlayerConfig();
            m_videoPlayerConfig.PlayerType = (RealPlayerType)SettingService.GetValue(
                SettingConstants.Player.USE_REAL_PLAYER_TYPE,
                (int)SettingConstants.Player.DEFAULT_USE_REAL_PLAYER_TYPE);
            m_videoPlayerConfig.PreloadFullAudioBeforePlay = SettingService.GetValue<bool>(SettingConstants.Player.PRELOAD_FULL_AUDIO_BEFORE_PLAY, SettingConstants.Player.DEFAULT_PRELOAD_FULL_AUDIO_BEFORE_PLAY);
            m_videoPlayerConfig.EnableVolumeNormalization = SettingService.GetValue(
                SettingConstants.Player.VOLUME_NORMALIZATION,
                SettingConstants.Player.DEFAULT_VOLUME_NORMALIZATION);
            m_videoPlayerConfig.VolumeNormalizationLoudness = SettingService.GetValue(
                SettingConstants.Player.VOLUME_NORMALIZATION_LOUDNESS,
                SettingConstants.Player.DEFAULT_VOLUME_NORMALIZATION_LOUDNESS);
            m_realPlayInfo = new RealPlayInfo();
            m_playerController = PlayerControllerFactory.Create(PlayerType.Video);
            UpdatePlayerHostVisibility(m_videoPlayerConfig.PlayerType);
            m_videoPlayer = new VideoPlayer(m_videoPlayerConfig, PlayerHost, PlayerHostMediaPlayerElement, PlayerHostShakaPlayer, m_playerController);
            m_videoPlayer.SetRealPlayInfo(m_realPlayInfo);
            m_playerController.SetPlayer(m_videoPlayer);
            m_viewModel.CurrentPlayState = m_playerController.PlayState;
            HookVideoPlayerEvents();

            dispRequest = new DisplayRequest();
            playerHelper = new PlayerVM();
            m_danmakuSettingsControlViewModel = App.ServiceProvider.GetRequiredService<VideoDanmakuSettingsControlViewModel>();

            danmakuParse = new NSDanmaku.Helper.DanmakuParse();
            //每过2秒就设置焦点
            timer_focus = new DispatcherTimer() { Interval = TimeSpan.FromSeconds(2) };
            timer_focus.Tick += Timer_focus_Tick;

            //自动刷新播放地址
            if (SettingService.GetValue(SettingConstants.Player.AUTO_REFRESH_PLAY_URL,
                    SettingConstants.Player.DEFAULT_AUTO_REFRESH_PLAY_URL))
            {
                var timeMin = SettingService.GetValue(SettingConstants.Player.AUTO_REFRESH_PLAY_URL_TIME,
                    SettingConstants.Player.DEFAULT_AUTO_REFRESH_PLAY_URL_TIME);
                m_autoRefreshTimer = new DispatcherTimer();
                m_autoRefreshTimer.Interval = TimeSpan.FromMinutes(timeMin);
                m_autoRefreshTimer.Tick += AutoRefreshTimer_Tick; ;
            }

            danmuTimer = new DispatcherTimer();
            danmuTimer.Interval = TimeSpan.FromSeconds(1);
            danmuTimer.Tick += DanmuTimer_Tick;

            m_positionTimer = new DispatcherTimer() { Interval = TimeSpan.FromMilliseconds(100) };
            m_positionTimer.Tick += PositionTimer_Tick;
            m_autoSkipOpEdFlag = SettingService.GetValue(SettingConstants.Player.AUTO_SKIP_OP_ED,
                SettingConstants.Player.DEFAULT_AUTO_SKIP_OP_ED);

            Loaded += PlayerControl_Loaded;
            Unloaded += PlayerControl_Unloaded;
            m_playerKeyRightAction = (PlayerKeyRightAction)SettingService.GetValue(SettingConstants.Player.PLAYER_KEY_RIGHT_ACTION, (int)PlayerKeyRightAction.ControlProgress);

            gestureRecognizer = new GestureRecognizer();
            InitializeGesture();

            m_soundQualitySliderTooltipConverter = new SoundQualitySliderTooltipConverter();
            m_qualitySliderTooltipConverter = new QualitySliderTooltipConverter();
            m_playSpeedSliderTooltipConverter = new PlaySpeedSliderTooltipConverter(m_playSpeedMenuService);

            m_danmakuEngine = (DanmakuEngineType)SettingService.GetValue(SettingConstants.VideoDanmaku.DANMAKU_ENGINE,
                (int)SettingConstants.VideoDanmaku.DEFAULT_DANMAKU_ENGINE);
            m_useNsDanmaku = m_danmakuEngine == DanmakuEngineType.NSDanmaku;
            switch (m_danmakuEngine)
            {
                case DanmakuEngineType.DirectX:
                    m_danmakuController = App.ServiceProvider.GetRequiredService<DirectXDanmakuController>();
                    m_danmakuController.Init(DanmakuDirectXHost);
                    break;
                case DanmakuEngineType.FrostDanmakuMaster:
                    m_danmakuController = App.ServiceProvider.GetRequiredService<FrostMasterDanmakuController>();
                    m_danmakuController.Init(DanmakuCanvas);
                    break;
                default:
                    m_danmakuController = App.ServiceProvider.GetRequiredService<NsDanmakuController>();
                    m_danmakuController.Init(DanmuControl);
                    break;
            }

            if ((PlayerToolBarStyleTypes)SettingService.GetValue(SettingConstants.Player.PLAYER_TOOL_BAR_STYLE_TYPE,
                    SettingConstants.Player.DEFAULT_PLAYER_TOOL_BAR_STYLE_TYPE) == PlayerToolBarStyleTypes.ComboBox)
            {
                m_playerControlToolBar = App.ServiceProvider.GetRequiredService<PlayerControlToolBarWithComboBox>();
            }
            else
            {
                m_playerControlToolBar = App.ServiceProvider.GetRequiredService<PlayerControlToolBarWithSlider>();
            }
            m_playerControlToolBar.ViewModel = m_viewModel;
            m_playerControlToolBar.PlayerToastService = m_playerToastService;
            m_playerControlToolBar.PlaySpeedChanged += PlayerToolBar_OnPlaySpeedChanged;
            m_playerControlToolBar.QualityChanged += PlayerToolBar_OnQualityChanged;
            m_playerControlToolBar.SoundQualityChanged += PlayerControlToolBar_OnSoundQualityChanged;
            PlayerToolBarsPanel.Children.Add(m_playerControlToolBar as UIElement);

            // 加载 SponsorBlockControl 如果有的话
            if (SettingService.GetValue(SettingConstants.Player.SPONSOR_BLOCK, SettingConstants.Player.DEFAULT_SPONSOR_BLOCK))
            {
                m_playerSponsorBlockControl = App.ServiceProvider.GetService<IPlayerSponsorBlockControl>();
                if (m_playerSponsorBlockControl != null)
                {
                    ExtraToolsPanel.Children.Add(m_playerSponsorBlockControl as UIElement);
                    m_playerSponsorBlockControl.UpdatePosition += PlayerSponsorBlockControlOnUpdatePosition;

                    void PlayerSponsorBlockControlOnUpdatePosition(object sender, double e)
                    {
                        SetPosition(e);
                    }
                }
            }

            m_danmakuListControl = new DanmakuListControl();

            ExtraToolsPanel.Children.Add(m_danmakuListControl);
            m_danmakuListControl.PlayerControl = this;
            m_danmakuListControl.DanmakuController = m_danmakuController;

            m_danmakuController.Clear();

            LoadPlayerSetting();
            LoadDanmuSetting();
            LoadSutitleSetting();
        }

        private async void AutoRefreshTimer_Tick(object sender, object e)
        {
            m_autoRefreshTimer.Stop();
            _postion = GetCurrentPosition();
            var info = await GetPlayUrlQualitesInfo();
            if (!info.Success)
            {
                await NotificationShowExtensions.ShowMessageDialog($"请求信息:\r\n{info.Message}", "读取视频播放地址失败");
            }
            else
            {
                playUrlInfo = info;
                InitSoundQuality();
                InitQuality();
            }
            NotificationShowExtensions.ShowMessageToast("已根据设置自动刷新播放地址");
        }
        private void Timer_focus_Tick(object sender, object e)
        {
            var elent = FocusManager.GetFocusedElement();
            if (elent is Button || elent is AppBarButton || elent is HyperlinkButton || elent is MenuFlyoutItem)
            {
                BtnFoucs.Focus(FocusState.Programmatic);
            }

        }

        bool runing = false;
        bool pointer_in_player = false;
        private async void ShowControl(bool show)
        {
            if (runing) return;
            runing = true;
            if (show)
            {
                BottomImageBtnPlay.Margin = new Thickness(24, 24, 24, 100);
                showControlsFlag = 0;
                control.Visibility = Visibility.Visible;
                await control.FadeInAsync(400);
            }
            else
            {
                if (pointer_in_player)
                {
                    Window.Current.CoreWindow.PointerCursor = null;
                }
                BottomImageBtnPlay.Margin = new Thickness(24, 24, 24, 24);
                await control.FadeOutAsync(400);
                control.Visibility = Visibility.Collapsed;

            }
            runing = false;
        }
        private void PlayerControl_Unloaded(object sender, RoutedEventArgs e)
        {
            m_isLoaded = false;
            Window.Current.CoreWindow.PointerCursor = new Windows.UI.Core.CoreCursor(Windows.UI.Core.CoreCursorType.Arrow, 0);
            DetachSystemMediaTransportControls();
            danmuTimer?.Stop();
            timer_focus?.Stop();
            m_positionTimer?.Stop();

            if (m_danmakuController != null && !m_isDisposed)
            {
                try
                {
                    m_danmakuController.Pause();
                }
                catch (Exception ex)
                {
                    _logger.Warn("PlayerControl.Unloaded 暂停弹幕失败", ex);
                }
            }
        }

        private void DetachSystemMediaTransportControls()
        {
            var controls = _systemMediaTransportControls;
            _systemMediaTransportControls = null;
            if (controls == null) return;
            try
            {
                controls.ButtonPressed -= _systemMediaTransportControls_ButtonPressed;
                controls.DisplayUpdater.ClearAll();
                controls.IsEnabled = false;
            }
            catch (Exception ex)
            {
                _logger.Warn("PlayerControl 释放系统媒体控件失败", ex);
            }
        }

        private void StopPlaybackTimers()
        {
            if (danmuTimer != null)
            {
                danmuTimer.Stop();
                danmuTimer.Tick -= DanmuTimer_Tick;
                danmuTimer = null;
            }
            if (timer_focus != null)
            {
                timer_focus.Stop();
                timer_focus.Tick -= Timer_focus_Tick;
                timer_focus = null;
            }
            if (m_positionTimer != null)
            {
                m_positionTimer.Stop();
                m_positionTimer.Tick -= PositionTimer_Tick;
                m_positionTimer = null;
            }
            if (m_autoRefreshTimer != null)
            {
                m_autoRefreshTimer.Stop();
                m_autoRefreshTimer.Tick -= AutoRefreshTimer_Tick;
                m_autoRefreshTimer = null;
            }
            if (subtitleTimer != null)
            {
                subtitleTimer.Stop();
                subtitleTimer.Tick -= SubtitleTimer_Tick;
                subtitleTimer = null;
            }

            subtitles = null;
            currentSubtitleText = "";
            if (BorderSubtitle != null)
            {
                BorderSubtitle.Visibility = Visibility.Collapsed;
            }
        }

        private async void PlayerControl_Loaded(object sender, RoutedEventArgs e)
        {
            m_isLoaded = true;
            BtnFoucs.Focus(FocusState.Programmatic);
            _systemMediaTransportControls = SystemMediaTransportControls.GetForCurrentView();
            _systemMediaTransportControls.IsPlayEnabled = true;
            _systemMediaTransportControls.IsPauseEnabled = true;
            if (CurrentPlayItem != null)
            {
                await UpdateSystemMediaTransportControlsDisplay();
            }
            if (!m_isLoaded || m_isDisposed || _systemMediaTransportControls == null)
            {
                return;
            }

            _systemMediaTransportControls.ButtonPressed += _systemMediaTransportControls_ButtonPressed;

            danmuTimer.Start();
            timer_focus.Start();
            m_positionTimer.Start();
            if (IsPlaying)
            {
                try
                {
                    m_danmakuController?.Resume();
                }
                catch (Exception ex)
                {
                    _logger.Warn("PlayerControl.Loaded 恢复弹幕失败", ex);
                }
            }
        }

        private async void _systemMediaTransportControls_ButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
        {
            switch (args.Button)
            {
                case SystemMediaTransportControlsButton.Play:
                    await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                    {
                        await Play();
                    });
                    break;
                case SystemMediaTransportControlsButton.Pause:
                    await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        Pause();
                    });
                    break;
                default:
                    break;
            }
        }

        /// <summary>
        /// 更新系统媒体控制（音量浮层）显示的信息，包括封面
        /// </summary>
        private async Task UpdateSystemMediaTransportControlsDisplay()
        {
            if (_systemMediaTransportControls == null || CurrentPlayItem == null) return;

            try
            {
                var updater = _systemMediaTransportControls.DisplayUpdater;
                updater.Type = MediaPlaybackType.Video;
                updater.VideoProperties.Title = CurrentPlayItem.title;
                updater.Thumbnail = await VideoPlayer.CreateSystemMediaThumbnailAsync(CurrentPlayItem.cover);
                updater.Update();
            }
            catch (Exception ex)
            {
                _logger.Warn("更新系统媒体信息失败", ex);
            }
        }

        /// <summary>
        /// 检查音量和亮度是否偏低
        /// </summary>
        private void CheckVolumeAndBrightnessLower()
        {
            // 检查音量是否偏低
            var volume = m_videoPlayer.Volume;
            if (volume > 0.95) return;
            var toolTipText = "";
            if (volume == 0)
            {
                toolTipText = "静音";
            }
            else
            {
                toolTipText = "音量:" + volume.ToString("P");
            }

            m_playerToastService.Show(PlayerToastService.VOLUME_KEY, toolTipText);

            // 检查亮度是否偏低
            if (Math.Abs(Brightness - 1) > 0.8) return;
            m_playerToastService.Show(PlayerToastService.BRIGHTNESS_KEY, "亮度:" + Math.Abs(Brightness - 1).ToString("P"));
        }

        private void LoadDanmuSetting()
        {
            try
            {
                //顶部
                DanmuSettingHideTop.IsOn = SettingService.GetValue<bool>(SettingConstants.VideoDanmaku.HIDE_TOP, false);
                if (DanmuSettingHideTop.IsOn)
                {
                    m_danmakuController.HideTop();
                }
                DanmuSettingHideTop.Toggled += new RoutedEventHandler((e, args) =>
                {
                    SettingService.SetValue<bool>(SettingConstants.VideoDanmaku.HIDE_TOP, DanmuSettingHideTop.IsOn);
                    if (DanmuSettingHideTop.IsOn)
                    {
                        m_danmakuController.HideTop();
                    }
                    else
                    {
                        m_danmakuController.ShowTop();
                    }
                });
                //底部
                DanmuSettingHideBottom.IsOn = SettingService.GetValue<bool>(SettingConstants.VideoDanmaku.HIDE_BOTTOM, false);
                if (DanmuSettingHideBottom.IsOn)
                {
                    m_danmakuController.HideBottom();
                }
                DanmuSettingHideBottom.Toggled += new RoutedEventHandler((e, args) =>
                {
                    SettingService.SetValue<bool>(SettingConstants.VideoDanmaku.HIDE_BOTTOM, DanmuSettingHideBottom.IsOn);
                    if (DanmuSettingHideBottom.IsOn)
                    {
                        m_danmakuController.HideBottom();
                    }
                    else
                    {
                        m_danmakuController.ShowBottom();
                    }
                });
                //滚动
                DanmuSettingHideRoll.IsOn = SettingService.GetValue<bool>(SettingConstants.VideoDanmaku.HIDE_ROLL, false);
                if (DanmuSettingHideRoll.IsOn)
                {
                    m_danmakuController.HideScroll();
                }
                DanmuSettingHideRoll.Toggled += new RoutedEventHandler((e, args) =>
                {
                    SettingService.SetValue<bool>(SettingConstants.VideoDanmaku.HIDE_ROLL, DanmuSettingHideRoll.IsOn);
                    if (DanmuSettingHideRoll.IsOn)
                    {
                        m_danmakuController.HideScroll();
                    }
                    else
                    {
                        m_danmakuController.ShowScroll();
                    }
                });
                //弹幕大小
                m_danmakuController.SetFontZoom(SettingService.GetValue<double>(SettingConstants.VideoDanmaku.FONT_ZOOM, 1));
                DanmuSettingFontZoom.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
                {
                    if (miniWin) return;
                    SettingService.SetValue<double>(SettingConstants.VideoDanmaku.FONT_ZOOM, DanmuSettingFontZoom.Value);
                    m_danmakuController.SetFontZoom(DanmuSettingFontZoom.Value);
                });
                //弹幕显示区域
                m_danmakuController.SetArea(SettingService.GetValue<double>(SettingConstants.VideoDanmaku.AREA, 1));
                DanmuSettingArea.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
                {
                    if (miniWin) return;
                    SettingService.SetValue<double>(SettingConstants.VideoDanmaku.AREA, DanmuSettingArea.Value);
                    m_danmakuController.SetArea(DanmuSettingArea.Value);
                });

                //弹幕速度
                m_danmakuController.SetSpeed(SettingService.GetValue<int>(SettingConstants.VideoDanmaku.SPEED, 10));
                DanmuSettingSpeed.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
                {
                    if (miniWin) return;
                    SettingService.SetValue<int>(SettingConstants.VideoDanmaku.SPEED, (int)DanmuSettingSpeed.Value);
                    m_danmakuController.SetSpeed((int)DanmuSettingSpeed.Value);
                });
                //弹幕顶部距离
                var marginTop = SettingService.GetValue<double>(SettingConstants.VideoDanmaku.TOP_MARGIN, 0);
                m_danmakuController.SetTopMargin(marginTop);
                DanmuTopMargin.Value = marginTop;
                DanmuTopMargin.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
                {
                    SettingService.SetValue<double>(SettingConstants.VideoDanmaku.TOP_MARGIN, DanmuTopMargin.Value);
                    m_danmakuController.SetTopMargin(DanmuTopMargin.Value);
                });
                //弹幕透明度
                m_danmakuController.SetOpacity(SettingService.GetValue<double>(SettingConstants.VideoDanmaku.OPACITY, 1.0));
                DanmuSettingOpacity.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
                {
                    SettingService.SetValue<double>(SettingConstants.VideoDanmaku.OPACITY, DanmuSettingOpacity.Value);
                    m_danmakuController.SetOpacity(DanmuSettingOpacity.Value);
                });
                //弹幕最大值
                DanmuSettingMaxNum.Value = SettingService.GetValue<double>(SettingConstants.VideoDanmaku.MAX_NUM, 0);
                m_danmakuController.SetDensity((int)DanmuSettingMaxNum.Value);
                DanmuSettingMaxNum.ValueChanged += async (e, args) =>
                {
                    SettingService.SetValue<double>(SettingConstants.VideoDanmaku.MAX_NUM, DanmuSettingMaxNum.Value);
                    m_danmakuController.SetDensity((int)DanmuSettingMaxNum.Value);
                    if (!m_useNsDanmaku)
                    {
                        var segIndex = System.Convert.ToInt32(Math.Ceiling(GetCurrentPosition() / (60 * 6d)));
                        if (segIndex <= 0) segIndex = 1;
                        await LoadDanmaku(segIndex);
                    }
                };

                //弹幕云屏蔽等级
                DanmuSettingShieldLevel.Value = SettingService.GetValue<int>(SettingConstants.VideoDanmaku.SHIELD_LEVEL, 0);
                DanmuSettingShieldLevel.ValueChanged += async (e, args) =>
                {
                    SettingService.SetValue<int>(SettingConstants.VideoDanmaku.SHIELD_LEVEL, System.Convert.ToInt32(DanmuSettingShieldLevel.Value));
                    if (!m_useNsDanmaku)
                    {
                        var segIndex = System.Convert.ToInt32(Math.Ceiling(GetCurrentPosition() / (60 * 6d)));
                        if (segIndex <= 0) segIndex = 1;
                        await LoadDanmaku(segIndex);
                    }
                };

                //弹幕加粗
                m_danmakuController.SetBold(SettingService.GetValue<bool>(SettingConstants.VideoDanmaku.BOLD, false));
                DanmuSettingBold.Toggled += new RoutedEventHandler((e, args) =>
                {
                    SettingService.SetValue<bool>(SettingConstants.VideoDanmaku.BOLD, DanmuSettingBold.IsOn);
                    m_danmakuController.SetBold(DanmuSettingBold.IsOn);
                });
                //弹幕样式
                m_danmakuController.SetBolderStyle(SettingService.GetValue<int>(SettingConstants.VideoDanmaku.BORDER_STYLE, 2));
                DanmuSettingStyle.SelectionChanged += new SelectionChangedEventHandler((e, args) =>
                {
                    if (DanmuSettingStyle.SelectedIndex != -1)
                    {
                        SettingService.SetValue<int>(SettingConstants.VideoDanmaku.BORDER_STYLE, DanmuSettingStyle.SelectedIndex);
                    }
                });

                //弹幕字体
                var fontFamily =
                    SettingService.GetValue<string>(SettingConstants.VideoDanmaku.DANMAKU_FONT_FAMILY, string.Empty);
                m_danmakuController.SetFont(fontFamily);
                DanmuSettingFont.Text = fontFamily;
                DanmuSettingFont.QuerySubmitted += (e, args) =>
                {
                    m_danmakuController.SetFont(DanmuSettingFont.Text);
                    SettingService.SetValue(SettingConstants.VideoDanmaku.DANMAKU_FONT_FAMILY, DanmuSettingFont.Text);
                };
                //合并弹幕
                DanmuSettingMerge.IsOn = SettingService.GetValue<bool>(SettingConstants.VideoDanmaku.MERGE, false);
                DanmuSettingMerge.Toggled += async (e, args) =>
                {
                    SettingService.SetValue<bool>(SettingConstants.VideoDanmaku.MERGE, DanmuSettingMerge.IsOn);
                    if (!m_useNsDanmaku)
                    {
                        var segIndex = System.Convert.ToInt32(Math.Ceiling(GetCurrentPosition() / (60 * 6d)));
                        if (segIndex <= 0) segIndex = 1;
                        await LoadDanmaku(segIndex);
                    }
                };
                //屏蔽彩色弹幕
                DanmuSettingDisableColorful.IsOn = SettingService.GetValue<bool>(SettingConstants.VideoDanmaku.DISABLE_COLORFUL, false);
                DanmuSettingDisableColorful.Toggled += async (e, args) =>
                {
                    SettingService.SetValue<bool>(SettingConstants.VideoDanmaku.DISABLE_COLORFUL, DanmuSettingDisableColorful.IsOn);
                    if (!m_useNsDanmaku)
                    {
                        var segIndex = System.Convert.ToInt32(Math.Ceiling(GetCurrentPosition() / (60 * 6d)));
                        if (segIndex <= 0) segIndex = 1;
                        await LoadDanmaku(segIndex);
                    }
                };
                //半屏显示
                //DanmuControl.DanmakuArea = SettingService.GetValue<bool>(SettingConstants.VideoDanmaku.DOTNET_HIDE_SUBTITLE, false)?1:.5;
                //DanmuSettingDotHideSubtitle.Toggled += new RoutedEventHandler((e, args) =>
                //{
                //    SettingService.SetValue<bool>(SettingConstants.VideoDanmaku.DOTNET_HIDE_SUBTITLE, DanmuSettingDotHideSubtitle.IsOn);
                //});

                //弹幕开关
                if (SettingService.GetValue<Visibility>(SettingConstants.VideoDanmaku.SHOW, Visibility.Visible) == Visibility.Visible)
                {
                    m_danmakuController.Show();
                }
                else
                {
                    m_danmakuController.Hide();
                }
                DanmuSettingWords.ItemsSource = m_danmakuSettingsControlViewModel.ShieldWords;
            }
            catch (Exception ex)
            {
                _logger.Warn("加载弹幕设置失败" + ex.Message, ex);
            }
        }
        private void LoadPlayerSetting()
        {
            //音量
            var defaultVolume = SettingService.GetValue<double>(SettingConstants.Player.PLAYER_VOLUME, SettingConstants.Player.DEFAULT_PLAYER_VOLUME);
            m_videoPlayer.Volume = defaultVolume;
            SliderVolume.Value = defaultVolume;

            m_lockPlayerVolume = SettingService.GetValue(SettingConstants.Player.LOCK_PLAYER_VOLUME, SettingConstants.Player.DEFAULT_LOCK_PLAYER_VOLUME);
            SliderVolume.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                if (m_updatingVolumeSlider)
                {
                    return;
                }

                m_videoPlayer.Volume = SliderVolume.Value;
                PersistCurrentVolume();
            });
            //亮度
            lockBrightness = SettingService.GetValue(SettingConstants.Player.LOCK_PLAYER_BRIGHTNESS, SettingConstants.Player.DEFAULT_LOCK_PLAYER_BRIGHTNESS);
            _brightness = SettingService.GetValue<double>(SettingConstants.Player.PLAYER_BRIGHTNESS, SettingConstants.Player.DEFAULT_PLAYER_BRIGHTNESS);
            BrightnessShield.Opacity = _brightness;

            //播放模式
            var selectedValue = (PlayUrlCodecMode)SettingService.GetValue(SettingConstants.Player.DEFAULT_VIDEO_TYPE, (int)DefaultVideoTypeOptions.DEFAULT_VIDEO_TYPE);
            PlayerSettingMode.SelectedItem = DefaultVideoTypeOptions.GetOption(selectedValue);
            PlayerSettingMode.SelectionChanged += (e, args) =>
            {
                SettingService.SetValue(SettingConstants.Player.DEFAULT_VIDEO_TYPE, (int)PlayerSettingMode.SelectedValue);
            };
            //播放列表
            PlayerSettingPlayMode.SelectedIndex = SettingService.GetValue<int>(SettingConstants.Player.DEFAULT_PLAY_MODE, 0);
            PlayerSettingPlayMode.SelectionChanged += new SelectionChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<int>(SettingConstants.Player.DEFAULT_PLAY_MODE, PlayerSettingPlayMode.SelectedIndex);
            });
            //使用其他网站视频
            PlayerSettingUseOtherSite.IsOn = SettingService.GetValue<bool>(SettingConstants.Player.USE_OTHER_SITEVIDEO, false);
            PlayerSettingUseOtherSite.Toggled += new RoutedEventHandler((e, args) =>
            {
                SettingService.SetValue<bool>(SettingConstants.Player.USE_OTHER_SITEVIDEO, PlayerSettingUseOtherSite.IsOn);
            });
            //自动跳转
            PlayerSettingAutoToPosition.IsOn = SettingService.GetValue<bool>(SettingConstants.Player.AUTO_TO_POSITION, true);
            PlayerSettingAutoToPosition.Toggled += new RoutedEventHandler((e, args) =>
            {
                SettingService.SetValue<bool>(SettingConstants.Player.AUTO_TO_POSITION, PlayerSettingAutoToPosition.IsOn);
            });
            //自动跳转
            PlayerSettingAutoNext.IsOn = SettingService.GetValue<bool>(SettingConstants.Player.AUTO_NEXT, true);
            PlayerSettingAutoNext.Toggled += new RoutedEventHandler((e, args) =>
            {
                SettingService.SetValue<bool>(SettingConstants.Player.AUTO_NEXT, PlayerSettingAutoNext.IsOn);
            });
            //播放比例
            PlayerSettingRatio.SelectedIndex = SettingService.GetValue<int>(SettingConstants.Player.RATIO, 0);
            _ = m_videoPlayer.SetRatioMode(PlayerSettingRatio.SelectedIndex);
            PlayerSettingRatio.SelectionChanged += new SelectionChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<int>(SettingConstants.Player.RATIO, PlayerSettingRatio.SelectedIndex);
                _ = m_videoPlayer.SetRatioMode(PlayerSettingRatio.SelectedIndex);
            });
            // 播放倍数
            InitPlaySpeed();

            _autoPlay = SettingService.GetValue<bool>(SettingConstants.Player.AUTO_PLAY, false);
            //A-B播放
            PlayerSettingABPlayMode.Toggled += new RoutedEventHandler((e, args) =>
            {
                if (PlayerSettingABPlayMode.IsOn)
                {
                    PlayerSettingABPlaySetPointA.Visibility = Visibility.Visible;
                }
                else
                {
                    m_videoPlayer.ABPlay = null;

                    VideoPlayHistoryHelper.SetABPlayHistory(CurrentPlayItem, null);
                    PlayerSettingABPlaySetPointA.Visibility = Visibility.Collapsed;
                    PlayerSettingABPlaySetPointB.Visibility = Visibility.Collapsed;
                    PlayerSettingABPlaySetPointA.Content = "设置A点";
                    PlayerSettingABPlaySetPointB.Content = "设置B点";
                }
            });
            //仅播放音频（持久化保存，新视频起播时由 RealPlayInfo.AudioOnly 带到播放器）
            SwitchVideoEnable.IsOn = SettingService.GetValue(SettingConstants.Player.AUDIO_ONLY,
                SettingConstants.Player.DEFAULT_AUDIO_ONLY);
            SwitchVideoEnable.Toggled += (e, args) =>
            {
                SettingService.SetValue(SettingConstants.Player.AUDIO_ONLY, SwitchVideoEnable.IsOn);
                UpdateAudioOnlyIndicator();
                _ = m_videoPlayer.SetVideoEnable(!SwitchVideoEnable.IsOn);
            };
            UpdateAudioOnlyIndicator();
        }

        /// <summary>
        /// 仅音频模式下在画面左下角显示提示按钮（提示当前状态 + 点击恢复画面）
        /// </summary>
        private void UpdateAudioOnlyIndicator()
        {
            if (BottomBtnAudioOnly == null)
            {
                return;
            }

            BottomBtnAudioOnly.Visibility = SwitchVideoEnable.IsOn ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BottomBtnAudioOnly_Click(object sender, RoutedEventArgs e)
        {
            // 复用设置面板的开关，保持状态与持久化一致（Toggled 里会恢复画面）
            SwitchVideoEnable.IsOn = false;
        }
        private void LoadSutitleSetting()
        {
            //字幕加粗
            SubtitleSettingBold.IsOn = SettingService.GetValue<bool>(SettingConstants.Player.SUBTITLE_BOLD, true);
            SubtitleSettingBold.Toggled += new RoutedEventHandler((e, args) =>
            {
                SettingService.SetValue<bool>(SettingConstants.Player.SUBTITLE_BOLD, SubtitleSettingBold.IsOn);
                UpdateSubtitle();
            });

            //字幕大小
            SubtitleSettingSize.Value = SettingService.GetValue<double>(SettingConstants.Player.SUBTITLE_SIZE, 40);
            SubtitleSettingSize.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                if (miniWin) return;
                SettingService.SetValue<double>(SettingConstants.Player.SUBTITLE_SIZE, SubtitleSettingSize.Value);
                UpdateSubtitle();
            });
            //字幕描边颜色
            SubtitleSettingBorderColor.SelectedIndex = SettingService.GetValue<int>(SettingConstants.Player.SUBTITLE_BORDER_COLOR, 0);
            SubtitleSettingBorderColor.SelectionChanged += new SelectionChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<int>(SettingConstants.Player.SUBTITLE_BORDER_COLOR, SubtitleSettingBorderColor.SelectedIndex);
                UpdateSubtitle();
            });
            //字幕边框颜色
            SubtitleSettingOutsideBorderColor.Text = SettingService.GetValue<string>(SettingConstants.Player.SUBTITLE_OUTSIDE_BORDER_COLOR, SettingConstants.Player.DEFAULT_SUBTITLE_OUTSIDE_BORDER_COLOR);
            SubtitleSettingOutsideBorderColor.QuerySubmitted += (e, args) =>
            {
                SettingService.SetValue(SettingConstants.Player.SUBTITLE_OUTSIDE_BORDER_COLOR, SubtitleSettingOutsideBorderColor.Text);
                UpdateSubtitle();
            };
            //字幕颜色
            SubtitleSettingColor.SelectedIndex = SettingService.GetValue<int>(SettingConstants.Player.SUBTITLE_COLOR, 0);
            SubtitleSettingColor.SelectionChanged += new SelectionChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<int>(SettingConstants.Player.SUBTITLE_COLOR, SubtitleSettingColor.SelectedIndex);
                UpdateSubtitle();
            });

            //字幕对齐
            SubtitleSettingAlign.SelectedIndex = SettingService.GetValue<int>(SettingConstants.Player.SUBTITLE_ALIGN, 0);
            SubtitleSettingAlign.SelectionChanged += new SelectionChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<int>(SettingConstants.Player.SUBTITLE_ALIGN, SubtitleSettingAlign.SelectedIndex);
                UpdateSubtitle();
            });

            //字幕透明度
            SubtitleSettingOpacity.Value = SettingService.GetValue<double>(SettingConstants.Player.SUBTITLE_OPACITY, 1.0);
            SubtitleSettingOpacity.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<double>(SettingConstants.Player.SUBTITLE_OPACITY, SubtitleSettingOpacity.Value);
            });
            //字幕底部距离
            SubtitleSettingBottom.Value = SettingService.GetValue<double>(SettingConstants.Player.SUBTITLE_BOTTOM, 40);
            BorderSubtitle.Margin = new Thickness(0, 0, 0, SubtitleSettingBottom.Value);
            SubtitleSettingBottom.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                BorderSubtitle.Margin = new Thickness(0, 0, 0, SubtitleSettingBottom.Value);
                SettingService.SetValue<double>(SettingConstants.Player.SUBTITLE_BOTTOM, SubtitleSettingBottom.Value);
            });
            //字幕转换
            SubtitleSettingToSimplified.IsOn = SettingService.GetValue<bool>(SettingConstants.Player.TO_SIMPLIFIED, true);
            SubtitleSettingToSimplified.Toggled += new RoutedEventHandler((e, args) =>
            {
                SettingService.SetValue<bool>(SettingConstants.Player.TO_SIMPLIFIED, SubtitleSettingToSimplified.IsOn);
                if (SubtitleSettingToSimplified.IsOn)
                {
                    currentSubtitleText = currentSubtitleText.ToSimplifiedChinese();
                    UpdateSubtitle();
                }
            });
        }

        public void LoadSponsorBlock()
        {
            if (CurrentPlayItem == null || CurrentPlayItem.bvid == null) return;
            if (m_playerSponsorBlockControl == null) return;
            m_playerSponsorBlockControl?.LoadSponsorBlock(CurrentPlayItem.bvid, CurrentPlayItem.cid, CurrentPlayItem.duration);
        }

        public void InitializePlayInfo(List<PlayInfo> playInfos, int index)
        {
            //保持屏幕常亮
            dispRequest.RequestActive();

            PlayInfos = playInfos;
            EpisodeList.ItemsSource = PlayInfos;
            if (PlayInfos.Count > 1)
            {
                ShowPlaylistButton = true;
            }
            else if (PlayInfos.Count == 1 && PlayInfos[0].is_interaction)
            {
                ShowPlaylistButton = true;
            }
            else
            {
                ShowPlaylistButton = false;
            }
            EpisodeList.SelectedIndex = index;
        }

        private List<DanmakuItem> FilterFrostDanmaku(IEnumerable<DanmakuItem> danmakus)
        {
            try
            {
                var needDistinct = DanmuSettingMerge.IsOn;
                var level = DanmuSettingShieldLevel.Value;
                var max = System.Convert.ToInt32(DanmuSettingMaxNum.Value);
                //云屏蔽
                danmakus = danmakus.Where(x => x.Weight >= level);
                //去重
                danmakus = danmakus.DistinctIf(needDistinct, new CompareDanmakuItem());

                //关键词
                foreach (var item in m_danmakuSettingsControlViewModel.ShieldWords)
                {
                    danmakus = danmakus.Where(x => !x.Text.Contains(item));
                }
                //用户
                foreach (var item in m_danmakuSettingsControlViewModel.ShieldUsers)
                {
                    danmakus = danmakus.Where(x => !x.MidHash.Equals(item));
                }
                //正则
                foreach (var item in m_danmakuSettingsControlViewModel.ShieldRegulars)
                {
                    danmakus = danmakus.Where(x => !Regex.IsMatch(x.Text, item));
                }

                // 偏移
                if (m_danmakuController.DanmakuViewModel.PositionOffset != 0)
                {
                    danmakus = danmakus.Select(x =>
                    {
                        x.StartMs += (uint)(m_danmakuController.DanmakuViewModel.PositionOffset * 1000);
                        return x;
                    });
                }

                //彩色
                danmakus = danmakus.WhereIf(
                    DanmuSettingDisableColorful.IsOn,
                    x => x.TextColor == Colors.White);

                // 同屏密度
                if (max > 0)
                {
                    // 弹幕按每秒分组，每组取前x项
                    danmakus = danmakus.GroupBy(x => (x.StartMs / 1000) * 1000)
                        .ToDictionary(x => (int)x.Key, x => x.ToList())
                        .SelectMany(x => x.Value.Take(max));
                }

                // 移除当前播放时间之前的弹幕，避免弹幕堆叠
                danmakus = danmakus.Where(x => x.StartMs > GetCurrentPosition() * 1000);

                return danmakus.ToList();
            }
            catch (Exception ex)
            {
                _logger.Error("弹幕筛选错误:" + ex.Message, ex);
                return new List<DanmakuItem>();
            }
        }

        private async Task SelectNsDanmakuAndLoad(int position, double level, bool needDistinct, int max)
        {
            try
            {
                if (danmakuPool != null && danmakuPool.ContainsKey(position))
                {
                    var data = danmakuPool[position] as IEnumerable<DanmakuModel>;
                    data = data.Where(x => true);
                    //云屏蔽
                    data = data.Where(x => x.weight >= level);
                    //去重
                    if (needDistinct)
                    {
                        data = data.Distinct(new CompareDanmakuModel());
                    }
                    //关键词
                    foreach (var item in m_danmakuSettingsControlViewModel.ShieldWords)
                    {
                        data = data.Where(x => !x.text.Contains(item));
                    }
                    //用户
                    foreach (var item in m_danmakuSettingsControlViewModel.ShieldUsers)
                    {
                        data = data.Where(x => !x.sendID.Equals(item));
                    }
                    //正则
                    foreach (var item in m_danmakuSettingsControlViewModel.ShieldRegulars)
                    {
                        data = data.Where(x => !Regex.IsMatch(x.text, item));
                    }

                    // 偏移
                    if (m_danmakuController.DanmakuViewModel.PositionOffset != 0)
                    {
                        data = data.Select(x =>
                        {
                            x.time_s += m_danmakuController.DanmakuViewModel.PositionOffset;
                            x.time += m_danmakuController.DanmakuViewModel.PositionOffset;
                            return x;
                        });
                    }

                    //彩色
                    data = data.WhereIf(
                        DanmuSettingDisableColorful.IsOn,
                        x => x.color == Colors.White);
                    if (max > 0)
                    {
                        data = data.Take(max);
                    }
                    //加载弹幕
                    m_danmakuController.Load(data);
                    data = null;
                }
            }
            catch (Exception ex)
            {
                _logger.Error("弹幕筛选错误:" + ex.Message, ex);
            }
        }

        private async void DanmuTimer_Tick(object sender, object e)
        {
            if (!SettingService.GetValue(SettingConstants.Player.ALWAYS_SHOW_VIDEO_PROGRESS_BAR, SettingConstants.Player.DEFAULT_ALWAYS_SHOW_VIDEO_PROGRESS_BAR))
            {
                if (showControlsFlag != -1)
                {
                    if (showControlsFlag >= 5)
                    {
                        var elent = FocusManager.GetFocusedElement();
                        if (elent is not TextBox && elent is not AutoSuggestBox)
                        {
                            ShowControl(false);
                            showControlsFlag = -1;
                        }
                        //FadeOut.Begin();
                        //control.Visibility = Visibility.Collapsed;

                    }
                    else
                    {
                        showControlsFlag++;
                    }
                }
            }

            var position = Convert.ToInt32(GetCurrentPosition());
            var segIndex = Convert.ToInt32(Math.Ceiling(GetCurrentPosition() / (60 * 6d)));
            if (segIndex <= 0) segIndex = 1;
            if (danmakuLoadedSegment != null && !danmakuLoadedSegment.Contains(segIndex))
            {
                await LoadDanmaku(segIndex);
            }
            else if (position < m_danmakuController.Position && !m_useNsDanmaku && GetCurrentPlayState() == PlayState.Playing)
            {
                await LoadDanmaku(segIndex);
            }

            if (Buffering)
            {
                return;
            }
            if (GetCurrentPlayState() != PlayState.Playing || GridBuffering.Visibility == Visibility.Visible)
            {
                return;
            }

            if (m_danmakuController.DanmakuViewModel.IsHide)
            {
                return;
            }
            m_danmakuController.UpdateTime(position);

            var needDistinct = DanmuSettingMerge.IsOn;
            var level = DanmuSettingShieldLevel.Value;
            var max = System.Convert.ToInt32(DanmuSettingMaxNum.Value);

            if (m_useNsDanmaku)
            {
                await SelectNsDanmakuAndLoad(position, level, needDistinct, max);
            }

            if (GetCurrentPlayState() == PlayState.Pause)
            {
                m_danmakuController.Pause();
            }
        }

        private void PositionTimer_Tick(object sender, object e)
        {
            if (!IsPlaying) return;
            var duration = GetCurrentDuration();
            // 先写 Maximum(Duration) 再写 Value(Position)：避免出现 Value > Maximum 的瞬时非法态
            m_viewModel.Duration = duration > 0 ? duration : 0;
            m_viewModel.Position = PlayerSeek.Normalize(GetCurrentPosition(), duration);
            //PluginCenter.BroadcastPosition(this, GetCurrentPosition());
            if (CurrentPlayItem == null) return;
            if (CurrentPlayItem.EpisodeSkip != null)
            {
                if (!m_autoSkipOpEdFlag) return;
                SkipSection(CurrentPlayItem.EpisodeSkip.Op, "SkipOp", "自动跳过OP");
                SkipSection(CurrentPlayItem.EpisodeSkip.Ed, "SkipEd", "自动跳过ED");
            }

            if (m_playerSponsorBlockControl == null) return;
            if (m_playerSponsorBlockControl.SegmentSkipItems != null)
            {
                foreach (var seg in m_playerSponsorBlockControl.SegmentSkipItems)
                {
                    SkipSection(seg, "SkipSponsor", "");
                }
            }
        }

        private void SkipSection(PlayerSkipItem section, string toastId, string message)
        {
            if (section == null) return;

            var gap = Math.Abs(GetCurrentPosition() - section.Start);
            if (!section.IsSectionValid || gap > 0.5) return; //更大的宽容范围检测

            Task.Delay(TimeSpan.FromSeconds(gap));
            if (section.CategoryEnum == SponsorBlockType.Sponsor && !SettingService.GetValue<bool>(SettingConstants.Player.SPONSOR_BLOCK_TIPS, SettingConstants.Player.DEFAULT_SPONSOR_BLOCK_TIPS))
            {
                SetPosition(section.End);
                m_playerToastService.Show(toastId, $"自动跳过{section.SegmentName}", seg: section);
            }
            else
            {
                var showTime = (long)((section.End - section.Start) * 1000);
                var toastShowTime = Math.Min(10000, Math.Max(500, showTime - 1500));
                m_playerToastService.Show(toastId, $"跳过{section.SegmentName}？", toastShowTime, section, true);
            }
        }

        private async Task SetPlayItem(int index)
        {
            if (PlayInfos == null || PlayInfos.Count == 0)
            {
                return;
            }
            //清空字幕
            subtitles = null;
            subtitleTimer?.Stop();
            subtitleTimer = null;
            Pause();
            m_ignoreNextStoppedState = true;
            await m_playerController.PlayState.Stop();
            m_ignoreNextStoppedState = false;

            m_autoRefreshTimer?.Stop();

            if (index >= PlayInfos.Count)
            {
                index = PlayInfos.Count - 1;
            }

            CurrentPlayIndex = index;
            CurrentPlayItem = PlayInfos[index];
            m_viewModel.Duration = CurrentPlayItem?.duration ?? 0;
            if (CurrentPlayItem.is_interaction)
            {
                ShowPlaylistButton = false;
                ShowPlayNodeButton = true;
            }
            //设置标题
            TopTitle.Text = CurrentPlayItem.title;
            if (_systemMediaTransportControls != null)
            {
                await UpdateSystemMediaTransportControlsDisplay();
            }

            //设置下一集按钮的显示
            if (PlayInfos.Count >= 1 && index != PlayInfos.Count - 1)
            {
                BottomBtnNext.Visibility = Visibility.Visible;
            }
            else
            {
                BottomBtnNext.Visibility = Visibility.Collapsed;
            }
            ChangeEpisodeEvent?.Invoke(this, index);

            playUrlInfo = null;
            //if (CurrentPlayItem.play_mode == VideoPlayType.Season)
            //{
            //   // Player._ffmpegConfig.FFmpegOptions["referer"] = "https://www.bilibili.com/bangumi/play/ep" + CurrentPlayItem.ep_id;
            //}
            m_hasReportedHistory = false;   //重置记录上传状态
            // 新条目要重新经历过一次真实播放，才允许上报历史，避免“只加载未播放”也写历史
            m_firstMediaPlayed = false;
            if (SettingService.GetValue<bool>(SettingConstants.Player.AUTO_TO_POSITION, true))
            {
                _postion = SettingService.GetValue<double>(CurrentPlayItem.season_id != 0 ? "ep" + CurrentPlayItem.ep_id : CurrentPlayItem.cid, 0);

                //从头播放完播视频
                long totalSecend = CurrentPlayItem.duration;
                int lastTimeOffset = SettingService.GetValue(SettingConstants.Player.REPLAY_VIEDO_FROM_END_LAST_TIME,
                    SettingConstants.Player.DEFAULT_REPLAY_VIEDO_FROM_END_LAST_TIME);
                if (totalSecend - _postion < lastTimeOffset && totalSecend > 30)
                {
                    _postion = 0;
                }
                //减去两秒防止视频直接结束了
                if (_postion >= 2) _postion -= 2;
            }
            else
            {
                _postion = 0;
            }

            // 小窗交接过来的进度覆盖历史续播位置
            ApplyHandoffPositionIfNeeded();

            // 重构后进度展示绑定到 ViewModel，
            // 这里提前同步历史进度，避免等待播放状态切换后 UI 仍停留在 0。
            m_viewModel.Position = PlayerSeek.Normalize(_postion, GetCurrentDuration());
            _logger.Trace("SetPlayItem,上报进度");
            await ReportHistory(0);
            await SetDanmaku();

            if (!await CheckDownloaded())
            {
                var info = await GetPlayUrlQualitesInfo();
                if (!info.Success)
                {
                    await NotificationShowExtensions.ShowMessageDialog($"请求信息:\r\n{info.Message}", "读取视频播放地址失败");
                }
                else
                {
                    playUrlInfo = info;
                }
            }

            if (m_isLocalFileMode || playUrlInfo != null)
            {
                InitSoundQuality();
                InitQuality();
            }

            await GetPlayerInfo();

            CheckVolumeAndBrightnessLower();

            m_videoPlayer.ABPlay = VideoPlayHistoryHelper.FindABPlayHistory(CurrentPlayItem);

            var currentAbPlay = m_videoPlayer.ABPlay;
            if (currentAbPlay == null)
            {
                PlayerSettingABPlayMode.IsOn = false;
            }
            else
            {
                PlayerSettingABPlayMode.IsOn = true;
                PlayerSettingABPlaySetPointA.Visibility = Visibility.Visible;
                PlayerSettingABPlaySetPointB.Visibility = Visibility.Visible;
                PlayerSettingABPlaySetPointA.Content = "A: " + TimeSpan.FromSeconds(currentAbPlay.PointA).ToString(@"hh\:mm\:ss\.fff");
                if (currentAbPlay.PointB != double.MaxValue)
                    PlayerSettingABPlaySetPointB.Content = "B: " + TimeSpan.FromSeconds(currentAbPlay.PointB).ToString(@"hh\:mm\:ss\.fff");
            }

            LoadSponsorBlock();
        }


        /// <summary>
        /// 字幕文件
        /// </summary>
        SubtitleModel subtitles;
        /// <summary>
        /// 字幕Timer
        /// </summary>
        DispatcherTimer subtitleTimer;
        /// <summary>
        /// 当前显示的字幕文本
        /// </summary>
        string currentSubtitleText = "";
        /// <summary>
        /// 选择字幕
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Menuitem_Click(object sender, RoutedEventArgs e)
        {

            foreach (ToggleMenuFlyoutItem item in (BottomBtnSelctSubtitle.Flyout as MenuFlyout).Items)
            {
                item.IsChecked = false;
            }
            var menuitem = (sender as ToggleMenuFlyoutItem);
            CurrentSubtitleName = menuitem.Text;
            SettingService.SetValue(SettingConstants.Player.SELECTED_SUBTITLE, $"{CurrentPlayItem.avid}|{menuitem.Text}");
            if (menuitem.Text == "无")
            {
                ClearSubTitle();
            }
            else
            {
                SetSubTitle(menuitem.Tag.ToString());
            }
            menuitem.IsChecked = true;
        }
        /// <summary>
        /// 设置字幕文件
        /// </summary>
        /// <param name="url"></param>
        private async void SetSubTitle(string url)
        {
            try
            {
                subtitles = await playerHelper.GetSubtitle(url);
                if (subtitles != null)
                {
                    //转为简体
                    if (SettingService.GetValue<bool>(SettingConstants.Player.TO_SIMPLIFIED, true) && (CurrentSubtitleName.Contains("繁体") || CurrentSubtitleName.Contains("繁體")))
                    {
                        foreach (var item in subtitles.body)
                        {
                            item.content = item.content.ToSimplifiedChinese();
                        }
                    }
                    subtitleTimer = new DispatcherTimer();
                    subtitleTimer.Interval = TimeSpan.FromMilliseconds(100);
                    subtitleTimer.Tick += SubtitleTimer_Tick;
                    subtitleTimer.Start();
                }
            }
            catch (Exception)
            {
                NotificationShowExtensions.ShowMessageToast("加载字幕失败了");
            }


        }

        private async void SubtitleTimer_Tick(object sender, object e)
        {
            if (GetCurrentPlayState() != PlayState.Playing) return;

            if (subtitles == null)
            {
                return;
            }
            var time = GetCurrentPosition();
            if (subtitles.body == null) return;
            var first = subtitles.body.FirstOrDefault(x => x.from <= time && x.to >= time);
            if (first != null)
            {
                if (first.content == currentSubtitleText) return;
                BorderSubtitle.Visibility = Visibility.Visible;
                BorderSubtitle.Child = await GenerateSubtitleItem(first.content);
                BorderSubtitle.Background = new SolidColorBrush(SubtitleSettingOutsideBorderColor.Text.StrToColor());
                currentSubtitleText = first.content;
            }
            else
            {
                BorderSubtitle.Visibility = Visibility.Collapsed;
                currentSubtitleText = "";
            }
        }

        private async void UpdateSubtitle()
        {
            if (BorderSubtitle.Visibility == Visibility.Visible && currentSubtitleText != "")
            {
                BorderSubtitle.Child = await GenerateSubtitleItem(currentSubtitleText);
            }


        }

        private async Task<Grid> GenerateSubtitleItem(string text)
        {
            //行首行尾加空格，防止字体描边超出
            text = " " + text.Replace("\n", " \n ") + " ";

            var fontSize = (float)SubtitleSettingSize.Value;
            var color = (SubtitleSettingColor.SelectedItem as ComboBoxItem).Tag.ToString().StrToColor();
            var borderColor = (SubtitleSettingBorderColor.SelectedItem as ComboBoxItem).Tag.ToString().StrToColor();

            CanvasHorizontalAlignment canvasHorizontalAlignment = CanvasHorizontalAlignment.Center;
            TextAlignment textAlignment = TextAlignment.Center;
            if (SubtitleSettingAlign.SelectedIndex == 1)
            {
                canvasHorizontalAlignment = CanvasHorizontalAlignment.Left;
                textAlignment = TextAlignment.Left;
            }
            else if (SubtitleSettingAlign.SelectedIndex == 2)
            {
                canvasHorizontalAlignment = CanvasHorizontalAlignment.Right;
                textAlignment = TextAlignment.Right;
            }
            CanvasDevice device = CanvasDevice.GetSharedDevice();
            CanvasTextFormat fmt = new CanvasTextFormat() { FontSize = fontSize, HorizontalAlignment = canvasHorizontalAlignment, };
            var tb = new TextBlock { Text = text, FontSize = fontSize, TextAlignment = textAlignment };
            if (SubtitleSettingBold.IsOn)
            {
                fmt.FontWeight = FontWeights.Bold;
                tb.FontWeight = FontWeights.Bold;
            }

            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            var myBitmap = new CanvasRenderTarget(device, (float)tb.DesiredSize.Width + 4, (float)tb.DesiredSize.Height, displayInformation.LogicalDpi);

            CanvasTextLayout canvasTextLayout = new CanvasTextLayout(device, text, fmt, (float)tb.DesiredSize.Width + 4, (float)tb.DesiredSize.Height);

            CanvasGeometry combinedGeometry = CanvasGeometry.CreateText(canvasTextLayout);

            using (var ds = myBitmap.CreateDrawingSession())
            {
                ds.Clear(Colors.Transparent);
                ds.DrawGeometry(combinedGeometry, borderColor, 4f, new CanvasStrokeStyle()
                {
                    DashStyle = CanvasDashStyle.Solid
                });
                ds.FillGeometry(combinedGeometry, color);
            }
            Image image = new Image();
            BitmapImage im = new BitmapImage();
            using (InMemoryRandomAccessStream oStream = new InMemoryRandomAccessStream())
            {
                await myBitmap.SaveAsync(oStream, CanvasBitmapFileFormat.Png, 1.0f);
                await im.SetSourceAsync(oStream);
            }
            image.Width = tb.DesiredSize.Width;
            image.Source = im;
            image.Stretch = Stretch.Uniform;
            Grid grid = new Grid();

            grid.Tag = text;
            grid.Children.Add(image);

            return grid;
        }


        /// <summary>
        /// 清除字幕
        /// </summary>
        private void ClearSubTitle()
        {
            if (subtitles != null)
            {
                if (subtitleTimer != null)
                {
                    subtitleTimer.Stop();
                    subtitleTimer = null;
                }
                BorderSubtitle.Visibility = Visibility.Collapsed;
                subtitles = null;
            }
        }



        public void ChangePlayIndex(int index)
        {
            ClearSubTitle();
            m_danmakuController.Clear();
            EpisodeList.SelectedIndex = index;
        }
        private async void EpisodeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (EpisodeList.SelectedItem == null)
            {
                return;
            }
            if (!m_hasReportedHistory)
            {
                await ReportHistory(CurrentPosition);
            }
            m_danmakuController.Clear();
            await SetPlayItem(EpisodeList.SelectedIndex);
        }
        private async void NodeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (NodeList.SelectedItem == null || interactionVideoVM.Loading)
            {
                return;
            }
            var item = NodeList.SelectedItem as InteractionEdgeInfoStoryListModel;
            await ChangedNode(item.edge_id, item.cid.ToString());
        }
        private async void SelectChoice_ItemClick(object sender, ItemClickEventArgs e)
        {
            var choice = e.ClickedItem as InteractionEdgeInfoChoiceModel;
            await ChangedNode(choice.id, choice.cid.ToString());

        }
        private async Task ChangedNode(int node_id, string cid)
        {
            InteractionChoices.Visibility = Visibility.Collapsed;
            CurrentPlayItem.cid = cid;

            await interactionVideoVM.GetNodes(node_id);
            m_viewModel.Questions = interactionVideoVM.Info.edges.questions;

            TopTitle.Text = interactionVideoVM.Select.title;
            //if ((interactionVideoVM.Info.edges?.questions?.Count ?? 0) <= 0)
            //{
            //    NotificationShowExtensions.ShowMessageToast("播放完毕，请点击右下角节点，重新开始");
            //    return;
            //}
            _postion = 0;
            _autoPlay = true;
            m_danmakuController.Clear();
            await SetDanmaku();


            if (!await CheckDownloaded())
            {
                var info = await GetPlayUrlQualitesInfo();
                if (!info.Success)
                {
                    await NotificationShowExtensions.ShowMessageDialog($"请求信息:\r\n{info.Message}", "读取视频播放地址失败");
                }
                else
                {
                    playUrlInfo = info;
                    InitSoundQuality();
                    InitQuality();
                }
            }
        }


        double _postion = 0;
        bool _autoPlay = false;
        private async Task SetDanmaku(bool update = false)
        {
            try
            {

                if (CurrentPlayItem.play_mode == VideoPlayType.Download && !update)
                {
                    var danmakuFile = await StorageFile.GetFileFromPathAsync(CurrentPlayItem.LocalPlayInfo.DanmakuPath);
                    if (m_useNsDanmaku)
                    {
                        var danmuList = danmakuParse.ParseBiliBili(await FileIO.ReadTextAsync(danmakuFile));
                        danmakuPool = danmuList.GroupBy(x => x.time_s).ToDictionary(x => x.Key, x => x.ToList());
                        m_danmakuController.LoadDanmakuPool(danmakuPool);
                        TxtDanmuCount.Text = danmuList.Count.ToString();
                        danmuList.Clear();
                        danmuList = null;
                    }
                    else
                    {
                        var file = await FileIO.ReadTextAsync(danmakuFile);
                        var danmuList = BilibiliDanmakuXmlParser.GetDanmakuList(file, null, false, out _, out _, out _);
                        //danmakuPool = danmuList.GroupBy(x => x.StartMs).ToDictionary(x => (int)x.Key, x => (object)x.ToList());

                        m_danmakuController.Load(danmuList);
                        TxtDanmuCount.Text = danmuList.Count.ToString();
                        danmuList.Clear();
                        danmuList = null;
                    }
                }
                else
                {
                    if (update)
                    {
                        var segIndex = Math.Ceiling(GetCurrentPosition() / (60 * 6d));
                        await LoadDanmaku(segIndex.ToInt32());
                        NotificationShowExtensions.ShowMessageToast($"已更新弹幕");
                    }
                    else
                    {
                        await LoadDanmaku(1);
                    }
                    //var danmuList = (await danmakuParse.ParseBiliBili(System.Convert.ToInt64(CurrentPlayItem.cid)));
                    ////await playerHelper.GetDanmaku(CurrentPlayItem.cid, 1) ;
                    //danmakuPool = danmuList.GroupBy(x=>x.time_s).ToDictionary(x => x.Key, x => x.ToList());
                    //TxtDanmuCount.Text = danmuList.Count.ToString();

                    //danmuList.Clear();
                    //danmuList = null;
                }


            }
            catch (Exception ex)
            {
                NotificationShowExtensions.ShowMessageToast("弹幕加载失败");
                _logger.Error("弹幕加载失败", ex);
            }
        }
        bool loadingDanmaku = false;

        private async Task LoadNSDanmaku(int segmentIndex)
        {
            var danmuList = await playerHelper.GetDanmaku(CurrentPlayItem.cid, segmentIndex);
            foreach (var item in danmuList.GroupBy(x => x.time_s).ToDictionary(x => x.Key, x => x.ToList()))
            {
                if (danmakuPool.ContainsKey(item.Key))
                {
                    danmakuPool[item.Key] = item.Value;
                }
                else
                {
                    danmakuPool.Add(item.Key, item.Value);
                }
            }
            m_danmakuController.LoadDanmakuPool(danmakuPool);
            TxtDanmuCount.Text = danmuList.Count.ToString();
            danmuList.Clear();
        }

        private async Task LoadFrostMasterDanmaku(int segmentIndex)
        {
            var danmuList = await playerHelper.GetDanmakuForDanmakuFrostMaster(CurrentPlayItem.cid, segmentIndex);
            danmuList = FilterFrostDanmaku(danmuList);
            m_danmakuController.Clear();
            m_danmakuController.Load(danmuList);
            TxtDanmuCount.Text = danmuList.Count.ToString();
        }

        private async Task LoadDanmaku(int segmentIndex)
        {

            try
            {
                if (loadingDanmaku) return;
                loadingDanmaku = true;
                if (segmentIndex <= 1)
                {
                    danmakuPool.Clear();
                    segmentIndex = 1;
                }

                if (m_useNsDanmaku)
                {
                    await LoadNSDanmaku(segmentIndex);
                }
                else
                {
                    await LoadFrostMasterDanmaku(segmentIndex);
                }

                if (segmentIndex == 1)
                {
                    danmakuLoadedSegment = new List<int>() { 1 };
                }
                else
                {
                    danmakuLoadedSegment.Add(segmentIndex);
                }
            }
            catch (Exception)
            {

            }
            finally
            {
                loadingDanmaku = false;
            }

        }

        private async Task<bool> CheckDownloaded()
        {
            if (CurrentPlayItem.play_mode != VideoPlayType.Download)
            {
                return false;
            }

            await PlayLocalFile();
            return true;
        }

        private async Task<BiliPlayUrlQualitesInfo> GetPlayUrlQualitesInfo()
        {
            VideoLoading.Visibility = Visibility.Visible;
            if (playUrlInfo != null && playUrlInfo.CurrentQuality != null)
            {
                playUrlInfo.CurrentQuality = null;
            }

            var qn = SettingService.GetValue<int>(SettingConstants.Player.DEFAULT_QUALITY, 80);
            var soundQualityId = SettingService.GetValue<int>(SettingConstants.Player.DEFAULT_SOUND_QUALITY, 0);
            var info = await playerHelper.GetPlayUrls(CurrentPlayItem, qn, soundQualityId);
            return info;
        }

        #region Slider

        private void InitSoundQuality()
        {
            var audioTrackInfos = m_isLocalFileMode
                ? CurrentPlayItem.LocalPlayInfo?.AudioTrackInfos
                : playUrlInfo?.AudioQualites;

            if (audioTrackInfos == null || !audioTrackInfos.Any())
            {
                return;
            }

            var currentAudioTrack = m_isLocalFileMode
                ? CurrentPlayItem.LocalPlayInfo.CurrentAudioTrack
                : playUrlInfo.CurrentAudioQuality;

            m_playerControlToolBar.InitSoundQuality(audioTrackInfos, currentAudioTrack);
        }

        private void InitQuality()
        {
            var videoTrackInfos = m_isLocalFileMode
                ? CurrentPlayItem.LocalPlayInfo?.VideoTrackInfos
                : playUrlInfo?.Qualites;

            if (videoTrackInfos == null || !videoTrackInfos.Any())
            {
                return;
            }

            var currentVideoTrack = m_isLocalFileMode
                ? CurrentPlayItem.LocalPlayInfo.CurrentVideoTrack
                : playUrlInfo.CurrentQuality;

            m_playerControlToolBar.InitQuality(videoTrackInfos, currentVideoTrack);

            if (!m_isLocalFileMode)
            {
                ChangeQuality(playUrlInfo.CurrentQuality, playUrlInfo.CurrentAudioQuality).RunWithoutAwait();
            }
        }

        private void SetQualityControls(List<BiliPlayUrlInfo> videoTrackInfos, BiliPlayUrlInfo currentVideoTrack)
        {
            m_playerControlToolBar.InitQuality(videoTrackInfos, currentVideoTrack);
        }

        private void InitPlaySpeed()
        {
            m_playerControlToolBar.InitPlaySpeed();
        }

        private async void PlayerControlToolBar_OnSoundQualityChanged(object sender, BiliDashAudioPlayUrlInfo e)
        {
            if (m_viewModel.IsMediaLoading || VideoLoading.Visibility == Visibility.Visible) return;
            _postion = GetCurrentPosition();
            _autoPlay = GetCurrentPlayState() == PlayState.Playing;
            if (m_isLocalFileMode)
            {
                CurrentPlayItem.LocalPlayInfo.Info.DashInfo.Audio = e.Audio;
                await ChangeQualityPlayLocalVideo(CurrentPlayItem.LocalPlayInfo.Info.DashInfo);
            }
            else
            {
                SettingService.SetValue<int>(SettingConstants.Player.DEFAULT_SOUND_QUALITY, e.QualityID);
                await ChangeQuality(current_quality_info, e);
            }
        }

        private async void PlayerToolBar_OnQualityChanged(object sender, BiliPlayUrlInfo e)
        {
            if (m_viewModel.IsMediaLoading || VideoLoading.Visibility == Visibility.Visible) return;
            _postion = GetCurrentPosition();
            _autoPlay = GetCurrentPlayState() == PlayState.Playing;

            if (m_isLocalFileMode)
            {
                CurrentPlayItem.LocalPlayInfo.Info.DashInfo.Video = e.DashInfo.Video;
                await ChangeQualityPlayLocalVideo(CurrentPlayItem.LocalPlayInfo.Info.DashInfo);
            }
            else
            {
                SettingService.SetValue<int>(SettingConstants.Player.DEFAULT_QUALITY, e.QualityID);
                await ChangeQuality(e, current_audio_quality_info);
            }
        }

        private void PlayerToolBar_OnPlaySpeedChanged(object sender, double e)
        {
            _ = m_playerController.SetRate(e);
            SettingService.SetValue(SettingConstants.Player.DEFAULT_VIDEO_SPEED, e);
        }

        // 快捷键减速播放
        public void SlowDown()
        {
            m_playerControlToolBar.SlowDown();
        }

        // 快捷键加速播放
        public void FastUp()
        {
            m_playerControlToolBar.FastUp();
        }

        // 快捷键获取播放速度
        public double GetPlaySpeed() => m_playerControlToolBar.GetPlaySpeed();

        // 快捷键设置播放速度
        public void SetPlaySpeed(double speed)
        {
            m_playerControlToolBar.SetPlaySpeed(speed);
        }
        #endregion

        private async Task PlayLocalFile()
        {
            VideoLoading.Visibility = Visibility.Visible;
            m_isLocalFileMode = true;
            PlayerOpenResult result = new PlayerOpenResult()
            {
                result = false
            };
            var info = CurrentPlayItem.LocalPlayInfo.Info;
            if (info.PlayUrlType == BiliPlayUrlType.DASH)
            {
                var playInfo = CurrentPlayItem.LocalPlayInfo.VideoTrackInfos.FirstOrDefault();
                CurrentPlayItem.LocalPlayInfo.CurrentAudioTrack = CurrentPlayItem.LocalPlayInfo.AudioTrackInfos.FirstOrDefault();
                CurrentPlayItem.LocalPlayInfo.CurrentVideoTrack = CurrentPlayItem.LocalPlayInfo.VideoTrackInfos.FirstOrDefault();
                CurrentPlayItem.LocalPlayInfo.Info.DashInfo = playInfo.DashInfo;
                playInfo.DashInfo.Audio = CurrentPlayItem.LocalPlayInfo.CurrentAudioTrack?.Audio;
                playInfo.DashInfo.Video = CurrentPlayItem.LocalPlayInfo.CurrentVideoTrack?.DashInfo.Video;

                result = await StartPlayByQualityWithNewArchitectureAsync(playInfo, _postion, true);
            }
            else if (CurrentPlayItem.LocalPlayInfo.Info.PlayUrlType == BiliPlayUrlType.SingleFLV)
            {
                result = await StartPlayByQualityWithNewArchitectureAsync(info, _postion, true);
            }
            else if (CurrentPlayItem.LocalPlayInfo.Info.PlayUrlType == BiliPlayUrlType.MultiFLV)
            {
                result = await StartPlayByQualityWithNewArchitectureAsync(info, _postion, true);
            }
            if (result.result)
            {
                VideoLoading.Visibility = Visibility.Collapsed;
                await Play();
            }
            else
            {
                NotificationShowExtensions.ShowVideoErrorMessageDialog(result.message + "[LocalFile]");
            }
        }

        /// <summary>
        /// 尝试应用本视频上次选择的字幕语言（仅用于切换分P时恢复），命中返回true
        /// </summary>
        private bool ApplySavedSubtitle(MenuFlyout menu)
        {
            var savedSubtitle = SettingService.GetValue<string>(SettingConstants.Player.SELECTED_SUBTITLE, "");
            if (string.IsNullOrEmpty(savedSubtitle)) return false;
            var separatorIndex = savedSubtitle.IndexOf('|');
            if (separatorIndex < 0 || CurrentPlayItem.avid != savedSubtitle.Substring(0, separatorIndex)) return false;
            var savedItem = menu.Items.OfType<ToggleMenuFlyoutItem>().FirstOrDefault(x => x.Text == savedSubtitle.Substring(separatorIndex + 1));
            if (savedItem == null) return false;
            savedItem.IsChecked = true;
            CurrentSubtitleName = savedItem.Text;
            if (savedItem.Text != "无")
            {
                SetSubTitle(savedItem.Tag.ToString());
            }
            return true;
        }

        private async Task GetPlayerInfo()
        {
            TopOnline.Text = "";
            var autoAISubtitle = SettingService.GetValue<bool>(SettingConstants.Player.AUTO_OPEN_AI_SUBTITLE, false);
            if (CurrentPlayItem.play_mode == VideoPlayType.Download)
            {
                if (CurrentPlayItem.LocalPlayInfo.Subtitles != null && CurrentPlayItem.LocalPlayInfo.Subtitles.Count > 0)
                {

                    var menu = new MenuFlyout();
                    foreach (var item in CurrentPlayItem.LocalPlayInfo.Subtitles)
                    {
                        ToggleMenuFlyoutItem menuitem = new ToggleMenuFlyoutItem() { Text = item.Key, Tag = item.Value };
                        menuitem.Click += Menuitem_Click;
                        menu.Items.Add(menuitem);
                    }
                    ToggleMenuFlyoutItem noneItem = new ToggleMenuFlyoutItem() { Text = "无" };
                    noneItem.Click += Menuitem_Click;
                    menu.Items.Add(noneItem);
                    var firstMenuItem = (menu.Items[0] as ToggleMenuFlyoutItem);
                    if (!ApplySavedSubtitle(menu))
                    {
                        if ((firstMenuItem.Text.Contains("自动") || firstMenuItem.Text.Contains("AI") || firstMenuItem.Text.Contains("ai")) && !autoAISubtitle)
                        {
                            noneItem.IsChecked = true;
                            CurrentSubtitleName = noneItem.Text;
                        }
                        else
                        {
                            firstMenuItem.IsChecked = true;
                            CurrentSubtitleName = firstMenuItem.Text;
                            SetSubTitle(firstMenuItem.Tag.ToString());
                        }
                    }
                    BottomBtnSelctSubtitle.Flyout = menu;
                    BottomBtnSelctSubtitle.Visibility = Visibility.Visible;
                    BorderSubtitle.Visibility = Visibility.Collapsed;
                }
                else
                {
                    var menu = new MenuFlyout();
                    menu.Items.Add(new ToggleMenuFlyoutItem() { Text = "无", IsChecked = true });
                    CurrentSubtitleName = "无";
                    BottomBtnSelctSubtitle.Flyout = menu;
                    BottomBtnSelctSubtitle.Visibility = Visibility.Collapsed;
                    BorderSubtitle.Visibility = Visibility.Collapsed;
                }
                return;
            }
            var player_info = await playerHelper.GetPlayInfo(CurrentPlayItem.avid, CurrentPlayItem.cid);
            if (player_info.subtitle != null && player_info.subtitle.subtitles != null && player_info.subtitle.subtitles.Count != 0)
            {
                var menu = new MenuFlyout();
                foreach (var item in player_info.subtitle.subtitles)
                {
                    ToggleMenuFlyoutItem menuitem = new ToggleMenuFlyoutItem() { Text = $"{item.lan_doc}({item.lan})", Tag = item.subtitle_url };
                    menuitem.Click += Menuitem_Click;
                    menu.Items.Add(menuitem);
                }
                ToggleMenuFlyoutItem noneItem = new ToggleMenuFlyoutItem() { Text = "无" };
                noneItem.Click += Menuitem_Click;
                menu.Items.Add(noneItem);
                var firstMenuItem = (menu.Items[0] as ToggleMenuFlyoutItem);
                if (!ApplySavedSubtitle(menu))
                {
                    if ((firstMenuItem.Text.Contains("自动") || firstMenuItem.Text.Contains("AI") || firstMenuItem.Text.Contains("ai")) && !autoAISubtitle)
                    {
                        noneItem.IsChecked = true;
                        CurrentSubtitleName = noneItem.Text;
                    }
                    else
                    {
                        firstMenuItem.IsChecked = true;
                        CurrentSubtitleName = firstMenuItem.Text;
                        SetSubTitle(firstMenuItem.Tag.ToString());
                    }
                }

                BottomBtnSelctSubtitle.Flyout = menu;
                BottomBtnSelctSubtitle.Visibility = Visibility.Visible;
                BorderSubtitle.Visibility = Visibility.Collapsed;
            }
            else
            {
                var menu = new MenuFlyout();
                menu.Items.Add(new ToggleMenuFlyoutItem() { Text = "无", IsChecked = true });
                CurrentSubtitleName = "无";
                BottomBtnSelctSubtitle.Flyout = menu;
                BottomBtnSelctSubtitle.Visibility = Visibility.Collapsed;
                BorderSubtitle.Visibility = Visibility.Collapsed;
            }

            if (player_info.interaction != null)
            {
                //设置互动视频
                if (interactionVideoVM == null)
                {
                    interactionVideoVM = new InteractionVideoVM(CurrentPlayItem.avid, player_info.interaction.graph_version);
                    NodeList.DataContext = interactionVideoVM;
                    ShowPlaylistButton = false;
                    await interactionVideoVM.GetNodes();
                    m_viewModel.Questions = interactionVideoVM.Info.edges.questions;
                    TopTitle.Text = interactionVideoVM.Select.title;
                }
            }

            if (player_info.ViewPoints != null && player_info.ViewPoints.Any())
            {
                m_viewModel.ViewPoints = player_info.ViewPoints;
                m_viewModel.ShowViewPointsBtn = true;
                UpdateViewPointPosition();
            }

            TopOnline.Text = await playerHelper.GetOnline(CurrentPlayItem.avid, CurrentPlayItem.cid);
        }

        public async Task ReportHistory(double progress = double.NaN)
        {
            if (!(SettingService.GetValue(SettingConstants.Player.REPORT_HISTORY,
                    SettingConstants.Player.DEFAULT_REPORT_HISTORY)))
                return;
            if (double.IsNaN(progress))
            {
                progress = GetCurrentPosition();
            }

            if (!m_firstMediaPlayed) return;

            await playerHelper.ReportHistory(CurrentPlayItem, progress);
            _logger.Trace($"ReportHistory: {CurrentPlayItem.avid}, {CurrentPlayItem.cid}, {progress}");
        }

        BiliPlayUrlInfo current_quality_info = null;
        BiliDashAudioPlayUrlInfo current_audio_quality_info = null;

        private async Task<(bool Success, BiliPlayUrlInfo Quality, BiliDashAudioPlayUrlInfo AudioQuality)> ChangeQualityGetPlayUrls(BiliPlayUrlInfo quality, BiliDashAudioPlayUrlInfo soundQuality = null)
        {
            if (quality == null)
            {
                return (false, null, null);
            }

            if (quality.HasPlayUrl)
            {
                return (true, quality, soundQuality);
            }
            var soundQualityId = soundQuality?.QualityID;
            if (soundQualityId == null)
            {
                soundQualityId = 0;
            }
            var info = await playerHelper.GetPlayUrls(CurrentPlayItem, quality.QualityID, soundQualityId.Value);
            if (!info.Success)
            {
                await NotificationShowExtensions.ShowMessageDialog(info.Message, "切换清晰度失败");
                return (false, quality, soundQuality);
            }
            if (!info.CurrentQuality.HasPlayUrl)
            {
                await NotificationShowExtensions.ShowMessageDialog("无法读取到播放地址，试试换个清晰度?", "播放失败");
                return (false, quality, soundQuality);
            }

            var resolvedQuality = info.CurrentQuality;
            var resolvedAudioQuality = soundQuality;
            if (resolvedQuality?.DashInfo?.Audio != null && soundQuality != null)
            {
                // Keep the user's chosen audio track after refreshing play URLs.
                var matchedAudio = info.AudioQualites?.Find(x => x?.QualityID == soundQuality.QualityID);
                resolvedAudioQuality = matchedAudio ?? info.CurrentAudioQuality ?? soundQuality;
                if (resolvedAudioQuality?.Audio != null)
                {
                    resolvedQuality.DashInfo.Audio = resolvedAudioQuality.Audio;
                }
            }

            return (true, resolvedQuality, resolvedAudioQuality);
        }

        private async Task ChangeQualityPlayLocalVideo(BiliDashPlayUrlInfo dashInfo)
        {
            Pause();
            VideoLoading.Visibility = Visibility.Visible;

            PlayerOpenResult result = new PlayerOpenResult()
            {
                result = false
            };
            var quality = new BiliPlayUrlInfo
            {
                PlayUrlType = BiliPlayUrlType.DASH,
                DashInfo = dashInfo,
                UserAgent = "",
                Referer = "",
            };
            result = await StartPlayByQualityWithNewArchitectureAsync(quality, _postion, true);

            if (result.result)
            {
                VideoLoading.Visibility = Visibility.Collapsed;
            }
            else
            {
                NotificationShowExtensions.ShowVideoErrorMessageDialog(result.message + "[LocalFile]");
            }
        }

        private async Task<PlayerOpenResult> ChangeQualityPlayVideo(BiliPlayUrlInfo quality, BiliDashAudioPlayUrlInfo audioQuality)
        {
            PlayerOpenResult result;
            result = await StartPlayByQualityWithNewArchitectureAsync(quality, _postion, false);

            await CheckPlayUrlValidity();
            return result;
        }

        private async Task CheckPlayUrlValidity()
        {
            await Task.CompletedTask;
        }

        private async Task<PlayerOpenResult> StartPlayByQualityWithNewArchitectureAsync(BiliPlayUrlInfo quality, double position, bool isLocal)
        {
            try
            {
                VideoLoading.Visibility = Visibility.Visible;
                var preferredPlayerType = (RealPlayerType)SettingService.GetValue(
                    SettingConstants.Player.USE_REAL_PLAYER_TYPE,
                    (int)SettingConstants.Player.DEFAULT_USE_REAL_PLAYER_TYPE);

                m_realPlayInfo = RealPlayInfoFactory.CreateFromPlayUrlInfo(
                    quality,
                    playInfo: CurrentPlayItem,
                    isLocal: isLocal,
                    isAutoPlay: _autoPlay,
                    preferredPlayerType: preferredPlayerType);

                // 旧版格式（在线单段 FLV）不随用户播放器设置，强制固定使用解析后的优先播放器（FFmpegInteropX），失败后再回落 SYEngine
                if (!isLocal
                    && m_realPlayInfo?.PlayMediaType == PlayMediaType.Single
                    && m_realPlayInfo.SingleIsFlv)
                {
                    m_videoPlayerConfig.PlayerType = m_realPlayInfo.PreferredPlayerType;
                    if (m_videoPlayerConfig.PlayerType != preferredPlayerType)
                    {
                        m_playerToastService?.Show(PlayerToastService.MSG_KEY, "当前视频为旧版格式，已自动切换到FFmpegInteropX播放器");
                    }
                }
                else
                {
                    m_videoPlayerConfig.PlayerType = preferredPlayerType;
                }

                UpdatePlayerHostVisibility(m_videoPlayerConfig.PlayerType);
                m_videoPlayer.SetRealPlayInfo(m_realPlayInfo);
                m_newPlayerBuffering = false;
                m_newPlayerBufferCache = 0;
                m_pendingSeekPosition = position;
                m_ignoreNextStoppedState = true;
                await m_playerController.PlayState.Stop();
                m_ignoreNextStoppedState = false;
                await m_playerController.PlayState.Load();

                return new PlayerOpenResult
                {
                    result = true,
                };
            }
            catch (Exception ex)
            {
                _logger.Error("新架构播放失败", ex);
                return new PlayerOpenResult
                {
                    result = false,
                    message = ex.Message,
                };
            }
        }

        private async Task ChangeQuality(BiliPlayUrlInfo quality, BiliDashAudioPlayUrlInfo soundQuality = null)
        {
            VideoLoading.Visibility = Visibility.Visible;
            if (quality == null)
            {
                return;
            }

            if (soundQuality != null)
            {
                quality.DashInfo.Audio = soundQuality.Audio;
            }

            var resolved = await ChangeQualityGetPlayUrls(quality, soundQuality);
            if (!resolved.Success)
            {
                return;
            }

            quality = resolved.Quality;
            soundQuality = resolved.AudioQuality;
            current_quality_info = quality;
            current_audio_quality_info = soundQuality;

            var result = await ChangeQualityPlayVideo(quality, soundQuality);
            if (result.result)
            {
                VideoLoading.Visibility = Visibility.Collapsed;
            }
            else
            {
                NotificationShowExtensions.ShowVideoErrorMessageDialog(result.message + "[ChangeQuality]");
            }
        }

        #region 全屏处理
        public void FullScreen(bool fullScreen)
        {
            ApplicationView view = ApplicationView.GetForCurrentView();
            FullScreenEvent?.Invoke(this, fullScreen);
            MessageCenter.SetFullscreen(fullScreen);
            m_danmakuController.SetFullscreen(fullScreen);
            if (fullScreen)
            {
                BottomBtnExitFull.Visibility = Visibility.Visible;
                BottomBtnFull.Visibility = Visibility.Collapsed;
                BottomBtnFullWindows.Visibility = Visibility.Collapsed;
                BottomBtnExitFullWindows.Visibility = Visibility.Collapsed;

                //全屏
                if (!view.IsFullScreenMode)
                {
                    view.TryEnterFullScreenMode();
                }
            }
            else
            {
                BottomBtnExitFull.Visibility = Visibility.Collapsed;
                BottomBtnFull.Visibility = Visibility.Visible;
                TopControlBar.Margin = new Thickness(0, 0, 0, 0);
                if (SettingService.GetValue(SettingConstants.UI.DISPLAY_MODE, 0) > 0)
                {
                    TopControlBar.Margin = new Thickness(0, 0, 0, 0);
                }
                if (IsFullWindow)
                {
                    FullWidnow(true);
                    BottomBtnFullWindows.Visibility = Visibility.Collapsed;
                    BottomBtnExitFullWindows.Visibility = Visibility.Visible;
                }
                else
                {
                    BottomBtnFullWindows.Visibility = Visibility.Visible;
                    BottomBtnExitFullWindows.Visibility = Visibility.Collapsed;
                }
                //退出全屏
                if (view.IsFullScreenMode)
                {
                    view.ExitFullScreenMode();
                }
            }
            BtnFoucs.Focus(FocusState.Programmatic);
        }
        public void FullWidnow(bool fullWindow)
        {

            if (fullWindow)
            {
                BottomBtnFullWindows.Visibility = Visibility.Collapsed;
                BottomBtnExitFullWindows.Visibility = Visibility.Visible;
            }
            else
            {
                BottomBtnFullWindows.Visibility = Visibility.Visible;
                BottomBtnExitFullWindows.Visibility = Visibility.Collapsed;
            }
            FullWindowEvent?.Invoke(this, fullWindow);
            Focus(FocusState.Programmatic);
        }
        private void BottomBtnExitFull_Click(object sender, RoutedEventArgs e)
        {
            IsFullScreen = false;
        }

        private void BottomBtnFull_Click(object sender, RoutedEventArgs e)
        {
            IsFullScreen = true;
        }

        private void BottomBtnExitFullWindows_Click(object sender, RoutedEventArgs e)
        {
            IsFullWindow = false;
        }

        private void BottomBtnFullWindows_Click(object sender, RoutedEventArgs e)
        {
            IsFullWindow = true;
        }
        public bool IsFullScreen
        {
            get { return (bool)GetValue(IsFullScreenProperty); }
            set { SetValue(IsFullScreenProperty, value); }
        }
        public static readonly DependencyProperty IsFullScreenProperty =
            DependencyProperty.Register("IsFullScreen", typeof(bool), typeof(PlayerControl), new PropertyMetadata(false, OnIsFullScreenChanged));
        private static void OnIsFullScreenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var sender = d as PlayerControl;
            sender.FullScreen((bool)e.NewValue);
        }
        public bool IsFullWindow
        {
            get { return (bool)GetValue(IsFullWindowProperty); }
            set { SetValue(IsFullWindowProperty, value); }
        }
        public static readonly DependencyProperty IsFullWindowProperty =
            DependencyProperty.Register("IsFullWindow", typeof(bool), typeof(PlayerControl), new PropertyMetadata(false, OnIsFullWidnowChanged));
        private static void OnIsFullWidnowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var sender = d as PlayerControl;
            sender.FullWidnow((bool)e.NewValue);
        }

        #endregion


        public bool ShowPlaylistButton
        {
            get { return (bool)GetValue(ShowPlaylistButtonProperty); }
            set { SetValue(ShowPlaylistButtonProperty, value); }
        }
        public static readonly DependencyProperty ShowPlaylistButtonProperty =
            DependencyProperty.Register("ShowPlaylistButton", typeof(bool), typeof(PlayerControl), new PropertyMetadata(false));


        public bool ShowPlayNodeButton
        {
            get { return (bool)GetValue(ShowPlayNodeButtonProperty); }
            set { SetValue(ShowPlayNodeButtonProperty, value); }
        }
        public static readonly DependencyProperty ShowPlayNodeButtonProperty =
            DependencyProperty.Register("ShowPlayNodeButton", typeof(bool), typeof(PlayerControl), new PropertyMetadata(false));


        private bool _buffering = false;
        public bool Buffering
        {
            get { return _buffering; }
            set { _buffering = value; DoPropertyChanged("_Buffering"); }
        }
        private double _BufferingProgress;
        public double BufferingProgress
        {
            get { return _BufferingProgress; }
            set { _BufferingProgress = value; DoPropertyChanged("BufferingProgress"); }
        }


        private void TopBtnOpenDanmaku_Click(object sender, RoutedEventArgs e)
        {
            m_danmakuController.Show();
            SettingService.SetValue<Visibility>(SettingConstants.VideoDanmaku.SHOW, Visibility.Visible);
        }

        private void TopBtnCloseDanmaku_Click(object sender, RoutedEventArgs e)
        {
            m_danmakuController.Hide();
            SettingService.SetValue<Visibility>(SettingConstants.VideoDanmaku.SHOW, Visibility.Collapsed);
        }
        #region 播放器手势
        int showControlsFlag = 0;
        bool HandlingGesture = false;
        bool HandlingHolding = false;
        bool DirectionX = false;
        bool DirectionY = false;

        bool tapFlag;
        bool ManipulatingBrightness = false;
        double _brightness = 0;
        private bool lockBrightness = true;
        PlayerHoldingAction m_playerHoldingAction;

        // 滑动调进度：目标值由“手势起点进度 + 起点到当前的绝对位移”换算，
        // 提示条与最终落地值共用 m_gestureTargetPosition，不再维护累加值。
        private double m_gestureStartX;
        private double m_gestureStartPosition;
        private double m_gestureDuration;
        private double m_gestureSecondsPerWidth;
        private double m_gestureTargetPosition;
        private bool m_gestureSeekEnabled;
        double Brightness
        {
            get => _brightness;
            set
            {
                _brightness = value;
                BrightnessShield.Opacity = value;
                if (!lockBrightness)
                    SettingService.SetValue<double>(SettingConstants.Player.PLAYER_BRIGHTNESS, _brightness);
            }
        }
        private void InitializeGesture()
        {
            m_playerHoldingAction = (PlayerHoldingAction)SettingService.GetValue(SettingConstants.Player.HOLDING_GESTURE_ACTION, (int)PlayerHoldingAction.None);
            gestureRecognizer.GestureSettings = GestureSettings.Hold | GestureSettings.HoldWithMouse | GestureSettings.ManipulationTranslateX | GestureSettings.ManipulationTranslateY;

            gestureRecognizer.Holding += OnHolding;
            gestureRecognizer.ManipulationStarted += OnManipulationStarted;
            gestureRecognizer.ManipulationUpdated += OnManipulationUpdated;
            gestureRecognizer.ManipulationCompleted += OnManipulationCompleted;
        }

        private void OnHolding(GestureRecognizer sender, HoldingEventArgs args)
        {
            if (GetCurrentPlayState() != PlayState.Playing || m_playerHoldingAction == PlayerHoldingAction.None)
                return;

            switch (args.HoldingState)
            {
                case HoldingState.Started:
                    {
                        StartHolding();
                        break;
                    }
                case HoldingState.Completed:
                    {
                        StopHolding();
                        break;
                    }
                case HoldingState.Canceled:
                    {
                        var canCancel = SettingService.GetValue(SettingConstants.Player.HOLDING_GESTURE_CAN_CANCEL, true);
                        if (!canCancel) break;
                        StopHolding();
                        break;
                    }
            }
        }

        private void StartHolding()
        {
            HandlingHolding = true;
            StartHighRateSpeedPlay();
        }

        private void StopHolding()
        {
            HandlingHolding = false;
            StopHighRateSpeedPlay();
        }

        public void StartHighRateSpeedPlay()
        {
            m_playerToastService.KeepStart(PlayerToastService.ACCELERATING_KEY, "倍速播放中");
            var highRatePlaySpeed = SettingService.GetValue(SettingConstants.Player.HIGH_RATE_PLAY_SPEED, 2.0d);
            _ = m_playerController.SetRate(highRatePlaySpeed);
        }

        public void StopHighRateSpeedPlay()
        {
            m_playerToastService.KeepClose(PlayerToastService.ACCELERATING_KEY);
            var defaultSpeed = SettingService.GetValue<double>(SettingConstants.Player.DEFAULT_VIDEO_SPEED, 1.0d);
            _ = m_playerController.SetRate(defaultSpeed);
        }

        private void OnManipulationStarted(object sender, ManipulationStartedEventArgs e)
        {
            // 手势期间的基准值只在开始时取一次：中途不再读 GetCurrentPosition()，
            // 否则视频继续播会让“起点”漂移，最终目标与提示值不一致。
            m_gestureStartX = e.Position.X;
            m_gestureDuration = GetCurrentDuration();
            m_gestureStartPosition = PlayerSeek.Normalize(GetCurrentPosition(), m_gestureDuration);
            m_gestureTargetPosition = m_gestureStartPosition;
            m_gestureSecondsPerWidth = PlayerSeek.ResolveSwipeSecondsPerWidth(
                m_gestureDuration, GetConfiguredSwipeSecondsPerWidth());

            var state = GetCurrentPlayState();
            // 只有播放中/暂停、且时长与布局尺寸都已知时才允许滑动调进度，
            // 从源头避免“时长未知 / 布局未就绪”产生的非法目标值。
            m_gestureSeekEnabled = (state == PlayState.Playing || state == PlayState.Pause)
                                   && m_gestureDuration > 0
                                   && PlayerSeek.IsFinite(ActualWidth)
                                   && ActualWidth > 0;

            if (e.Position.X < ActualWidth / 2)
                ManipulatingBrightness = true;
            else
                ManipulatingBrightness = false;

            _logger.Debug($"手势开始: 起点X={e.Position.X:F1}, 播放器宽={ActualWidth:F1}, 高={ActualHeight:F1}, " +
                          $"起点进度={m_gestureStartPosition:F3}, 时长={m_gestureDuration:F3}, 状态={state}, " +
                          $"整宽秒数={m_gestureSecondsPerWidth:F1}, 可调进度={m_gestureSeekEnabled}");
        }

        private void OnManipulationUpdated(object sender, ManipulationUpdatedEventArgs e)
        {
            var x = e.Delta.Translation.X;
            var y = e.Delta.Translation.Y;

            if (HandlingHolding)
                return;
            if (HandlingGesture == false)
            {
                if (Math.Abs(x) > Math.Abs(y))
                {
                    HandlingGesture = true;
                    DirectionX = true;

                    _logger.Debug($"手势方向: 横向(调进度) dx={x:F3}, dy={y:F3}, 左半屏={ManipulatingBrightness}, " +
                                  $"可调进度={m_gestureSeekEnabled}");
                    UpdateGestureProgress(e.Position.X);
                }
                else
                {
                    HandlingGesture = true;
                    DirectionY = true;

                    _logger.Debug($"手势方向: 纵向({(ManipulatingBrightness ? "亮度" : "音量")}) dx={x:F3}, dy={y:F3}");

                    if (ManipulatingBrightness)
                        HandleSlideBrightnessDelta(e.Delta.Translation.Y);
                    else
                        HandleSlideVolumeDelta(e.Delta.Translation.Y);
                }
            }
            else
            {
                if (DirectionX)
                {
                    UpdateGestureProgress(e.Position.X);
                }
                if (DirectionY)
                {
                    if (ManipulatingBrightness)
                        HandleSlideBrightnessDelta(y);
                    else
                        HandleSlideVolumeDelta(y);
                }
            }

        }

        private void OnManipulationCompleted(object sender, ManipulationCompletedEventArgs e)
        {
            if (HandlingHolding)
            {
                StopHolding();
            }

            var wasProgressGesture = HandlingGesture && DirectionX && m_gestureSeekEnabled;
            var targetPosition = m_gestureTargetPosition;
            var pointerTravel = e.Position.X - m_gestureStartX;

            HandlingGesture = false;
            DirectionX = false;
            DirectionY = false;
            m_gestureSeekEnabled = false;

            if (!wasProgressGesture)
            {
                return;
            }

            // 落地值与最后一次提示值相同，且已由 PlayerSeek 保证落在 [0, 时长] 内
            _logger.Debug($"手势完成(进度): 起点={m_gestureStartPosition:F3}, 指针位移={pointerTravel:F1}, " +
                          $"目标={targetPosition:F3}, 时长={m_gestureDuration:F3}");
            SetPosition(targetPosition);
        }

        /// <summary>
        /// 按“起点 → 当前指针位置”的绝对位移更新手势目标并提示。
        /// 用绝对位移而不是累加 delta：ManipulationUpdated 重复投递、指针回跳、
        /// 取点异常都不会污染结果（同一指针位置永远得到同一个目标值）。
        /// </summary>
        private void UpdateGestureProgress(double currentPointerX)
        {
            if (!m_gestureSeekEnabled)
            {
                return;
            }

            m_gestureTargetPosition = PlayerSeek.ComputeSwipeTarget(
                m_gestureStartPosition, m_gestureStartX, currentPointerX,
                ActualWidth, m_gestureSecondsPerWidth, m_gestureDuration);

            // 提示值与最终落地值是同一个变量：提示条停在 00:00:00 就代表真的停在 0，
            // 不会出现“显示 0、内部还在往下减”的情况。
            m_playerToastService.Show(PlayerToastService.PROGRESS_KEY,
                TimeSpan.FromSeconds(m_gestureTargetPosition).ToString(@"hh\:mm\:ss"));
        }

        /// <summary>
        /// 设置项“整宽秒数”：0（默认）表示按视频长度自适应，见
        /// <see cref="PlayerSeek.ResolveSwipeSecondsPerWidth"/>。
        /// </summary>
        private static double GetConfiguredSwipeSecondsPerWidth()
        {
            return SettingService.GetValue<double>(
                SettingConstants.Player.PROGRESS_SWIPE_SECONDS_PER_WIDTH,
                SettingConstants.Player.DEFAULT_PROGRESS_SWIPE_SECONDS_PER_WIDTH);
        }

        private void Grid_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            try
            {
                var par = e.GetCurrentPoint(sender as Frame).Properties.PointerUpdateKind;
                var mouseMiddleAction = SettingService.GetValue(SettingConstants.UI.MOUSE_MIDDLE_ACTION, (int)MouseMiddleActions.Back);
                if (mouseMiddleAction == (int)MouseMiddleActions.Back
                    && (par == Windows.UI.Input.PointerUpdateKind.XButton1Pressed || par == Windows.UI.Input.PointerUpdateKind.MiddleButtonPressed))
                {
                    Window.Current.CoreWindow.PointerCursor = new Windows.UI.Core.CoreCursor(Windows.UI.Core.CoreCursorType.Arrow, 0);
                    MessageCenter.GoBack(this);
                    return;
                }

                // 中键/侧键未设置为返回时，播放器内不做任何处理
                if (par == Windows.UI.Input.PointerUpdateKind.XButton1Pressed
                    || par == Windows.UI.Input.PointerUpdateKind.MiddleButtonPressed)
                {
                    return;
                }

                var ps = e.GetIntermediatePoints(null);
                if (ps != null && ps.Count > 0 && HandlingGesture != true)
                {
                    // 按下点取最早的一个，作为手势的起始参考点
                    gestureRecognizer.ProcessDownEvent(ps[0]);
                    e.Handled = true;
                }
            }
            catch (Exception ex)
            {
                // 重复获取鼠标指针导致异常
                _logger.Warn($"PointerPressed 处理失败: {DescribeException(ex)}");
            }
        }

        private void Grid_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            try
            {
                var ps = e.GetIntermediatePoints(null);
                if (ps == null || ps.Count == 0)
                {
                    _logger.Warn("PointerReleased: 未取到指针点，跳过一次手势收尾");
                    return;
                }

                // 抬起点取最新的一个，作为手势的结束参考点
                gestureRecognizer.ProcessUpEvent(ps[ps.Count - 1]);
                gestureRecognizer.CompleteGesture();
                e.Handled = true;
            }
            catch (Exception ex)
            {
                // 手势收尾失败不应该冒成未处理异常：手势状态在下一次按下时自会复位
                _logger.Warn($"PointerReleased 处理失败: {DescribeException(ex)}");
            }
        }

        /// <summary>
        /// 鼠标在播放器上滚动滚轮时调节音量
        /// </summary>
        private void Grid_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (m_videoPlayer == null) return;

            if (!SettingService.GetValue(SettingConstants.Player.ENABLE_MOUSE_WHEEL_VOLUME,
                    SettingConstants.Player.DEFAULT_ENABLE_MOUSE_WHEEL_VOLUME))
            {
                return;
            }

            var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
            if (delta == 0) return;

            UpdatePlayerVolume(m_videoPlayer.Volume + delta / (double)WHEEL_DELTA_UNIT * WHEEL_VOLUME_STEP);
            var volume = m_videoPlayer.Volume;
            m_playerToastService.Show(PlayerToastService.VOLUME_KEY,
                volume > 0 ? "音量:" + volume.ToString("P") : "静音");

            // 阻止滚轮继续冒泡到页面，避免同时滚动页面
            e.Handled = true;
        }

        private void Grid_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            //ShowControl(true);
            ////FadeIn.Begin();
            ////control.Visibility = Visibility.Visible;
            pointer_in_player = true;
            //showControlsFlag = 0;
        }

        private void Grid_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            //showControlsFlag = 3;
            pointer_in_player = false;
            Window.Current.CoreWindow.PointerCursor = new Windows.UI.Core.CoreCursor(Windows.UI.Core.CoreCursorType.Arrow, 0);
        }

        private void Grid_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            //showControlsFlag = 0;
            //ShowControl(true);
            ////control.Visibility = Visibility.Visible;
            if (Window.Current.CoreWindow.PointerCursor == null)
            {
                Window.Current.CoreWindow.PointerCursor = new Windows.UI.Core.CoreCursor(Windows.UI.Core.CoreCursorType.Arrow, 0);
            }

            try
            {
                var points = e.GetIntermediatePoints(null);
                if (points == null || points.Count == 0)
                {
                    return;
                }

                gestureRecognizer.ProcessMoveEvents(points);
                e.Handled = true;
            }
            catch (Exception ex)
            {
                // 指针点喂给 GestureRecognizer 时可能抛 E_INVALIDARG（重复/交错操作），
                // 不允许冒成未处理异常打断播放
                _logger.Warn($"PointerMoved 处理失败: {DescribeException(ex)}");
            }
        }
        private async void Grid_Tapped(object sender, TappedRoutedEventArgs e)
        {
            tapFlag = true;
            await Task.Delay(200);
            if (!tapFlag) return;
            ShowControl(control.Visibility == Visibility.Collapsed);
        }
        private async void Grid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            tapFlag = false;
            var fullScreen = SettingService.GetValue<bool>(SettingConstants.Player.DOUBLE_CLICK_FULL_SCREEN, false);
            if (!fullScreen)
            {
                var state = GetCurrentPlayState();
                if (state == PlayState.Pause || state == PlayState.End)
                {
                    await Play();
                }
                else if (state == PlayState.Playing)
                {
                    Pause();
                }
            }
            else
            {
                IsFullScreen = !IsFullScreen;
            }
        }
        private void HandleSlideVolumeDelta(double delta)
        {
            if (delta > 0)
            {
                double dd = delta / (ActualHeight * 0.8);

                //slider_V.Value -= d;
                UpdatePlayerVolume(m_videoPlayer.Volume - dd);

            }
            else
            {
                double dd = Math.Abs(delta) / (ActualHeight * 0.8);
                UpdatePlayerVolume(m_videoPlayer.Volume + dd);
                //slider_V.Value += d;
            }
            var volumeText = m_videoPlayer.Volume.ToString("P");
            m_playerToastService.Show(PlayerToastService.VOLUME_KEY, "音量:" + volumeText);
        }

        private void UpdatePlayerVolume(double volume)
        {
            m_videoPlayer.Volume = volume;

            try
            {
                m_updatingVolumeSlider = true;
                SliderVolume.Value = m_videoPlayer.Volume;
            }
            finally
            {
                m_updatingVolumeSlider = false;
            }

            PersistCurrentVolume();
        }

        private void PersistCurrentVolume()
        {
            if (m_lockPlayerVolume)
            {
                return;
            }

            SettingService.SetValue<double>(SettingConstants.Player.PLAYER_VOLUME, m_videoPlayer.Volume);
        }
        private void HandleSlideBrightnessDelta(double delta)
        {
            double dd = Math.Abs(delta) / (ActualHeight * 0.8);
            if (delta > 0)
            {
                Brightness = Math.Min(Brightness + dd, 1);
            }
            else
            {
                Brightness = Math.Max(Brightness - dd, 0);
            }
            m_playerToastService.Show(PlayerToastService.BRIGHTNESS_KEY, "亮度:" + Math.Abs(Brightness - 1).ToString("P"));
        }
        #endregion
        private void BottomBtnList_Click(object sender, RoutedEventArgs e)
        {
            NodeList.Visibility = Visibility.Collapsed;
            EpisodeList.Visibility = Visibility.Visible;
            SettingPivot.SelectedIndex = 0;
            SplitView.IsPaneOpen = true;

        }
        private void BottomBtnNode_Click(object sender, RoutedEventArgs e)
        {
            NodeList.Visibility = Visibility.Visible;
            EpisodeList.Visibility = Visibility.Collapsed;
            SettingPivot.SelectedIndex = 0;
            SplitView.IsPaneOpen = true;
        }



        private void TopBtnSettingDanmaku_Click(object sender, RoutedEventArgs e)
        {
            SettingPivot.SelectedIndex = 1;
            SplitView.IsPaneOpen = true;
        }

        private void TopBtnMore_Click(object sender, RoutedEventArgs e)
        {
            SettingPivot.SelectedIndex = 2;
            SplitView.IsPaneOpen = true;
        }

        private void BottomBtnPause_Click(object sender, RoutedEventArgs e)
        {
            Pause();
        }

        private async void BottomBtnPlay_Click(object sender, RoutedEventArgs e)
        {
            var state = GetCurrentPlayState();
            if (!IsPlaying || state == PlayState.Loading)
            {
                await Play();
                m_danmakuController.Resume();
            }
        }



        private void BottomBtnNext_Click(object sender, RoutedEventArgs e)
        {
            EpisodeList.SelectedIndex = EpisodeList.SelectedIndex + 1;
        }

        private void KeepScreenOn(bool value = true)
        {
            try
            {
                if (dispRequest != null)
                {
                    if (value)
                    {
                        dispRequest.RequestActive();
                    }
                    else
                    {
                        dispRequest.RequestRelease();
                    }
                }
            }
            catch (Exception ex)
            {
                //Debug.WriteLine(ex.Message);
                //throws an error but it works;
                //A method was called at an unexpected time
            }
        }

        private void Player_PlayStateChanged(object sender, PlayState e)
        {
            if (!Dispatcher.HasThreadAccess)
            {
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => Player_PlayStateChanged(sender, e));
                return;
            }

            PlayStateChanged?.Invoke(this, e);

            BottomImageBtnPlay.Visibility = Visibility.Collapsed;
            switch (e)
            {
                case PlayState.Loading:
                    VideoLoading.Visibility = Visibility.Visible;
                    KeepScreenOn(false);
                    if (_systemMediaTransportControls != null)
                    {
                        _systemMediaTransportControls.PlaybackStatus = MediaPlaybackStatus.Changing;
                    }
                    BottomBtnLoading.Visibility = Visibility.Visible;
                    BottomBtnPlay.Visibility = Visibility.Collapsed;
                    BottomBtnPause.Visibility = Visibility.Collapsed;
                    // 更新画面比例
                    _ = m_videoPlayer.SetRatioMode(PlayerSettingRatio.SelectedIndex);
                    break;
                case PlayState.Playing:
                    VideoLoading.Visibility = Visibility.Collapsed;
                    m_autoRefreshTimer?.Start();
                    KeepScreenOn(true);
                    if (_systemMediaTransportControls != null)
                    {
                        _systemMediaTransportControls.PlaybackStatus = MediaPlaybackStatus.Playing;
                    }
                    BottomBtnLoading.Visibility = Visibility.Collapsed;
                    BottomBtnPlay.Visibility = Visibility.Collapsed;
                    BottomBtnPause.Visibility = Visibility.Visible;
                    m_danmakuController.Resume();
                    break;
                case PlayState.Pause:
                    KeepScreenOn(false);
                    if (_systemMediaTransportControls != null)
                    {
                        _systemMediaTransportControls.PlaybackStatus = MediaPlaybackStatus.Paused;
                    }
                    BottomImageBtnPlay.Visibility = Visibility.Visible;
                    BottomBtnLoading.Visibility = Visibility.Collapsed;
                    BottomBtnPlay.Visibility = Visibility.Visible;
                    BottomBtnPause.Visibility = Visibility.Collapsed;
                    m_danmakuController.Pause();
                    break;
                case PlayState.End:
                    KeepScreenOn(false);
                    if (_systemMediaTransportControls != null)
                    {
                        _systemMediaTransportControls.PlaybackStatus = MediaPlaybackStatus.Stopped;
                    }
                    BottomBtnLoading.Visibility = Visibility.Collapsed;
                    BottomBtnPlay.Visibility = Visibility.Visible;
                    BottomBtnPause.Visibility = Visibility.Collapsed;
                    break;
                case PlayState.Error:
                    KeepScreenOn(false);
                    if (_systemMediaTransportControls != null)
                    {
                        _systemMediaTransportControls.PlaybackStatus = MediaPlaybackStatus.Closed;
                    }
                    BottomBtnLoading.Visibility = Visibility.Visible;
                    BottomBtnPlay.Visibility = Visibility.Collapsed;
                    BottomBtnPause.Visibility = Visibility.Collapsed;
                    break;
                default:
                    break;
            }
        }

        private void RefreshBufferingUi(bool force = false)
        {
            if (!Dispatcher.HasThreadAccess)
            {
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => RefreshBufferingUi(force));
                return;
            }

            var now = DateTime.UtcNow;
            if (!force && (now - m_lastBufferingUiUpdateAt) < BufferingUiUpdateInterval)
            {
                return;
            }

            m_lastBufferingUiUpdateAt = now;

            var isBuffering = m_newPlayerBuffering;
            var bufferCache = m_newPlayerBufferCache;

            if (isBuffering)
            {
                Buffering = true;
                GridBuffering.Visibility = Visibility.Visible;
                BufferingProgress = bufferCache;
                TxtBuffering.Text = $"正在缓冲{bufferCache:p}";
                m_danmakuController.Pause();
            }
            else
            {
                GridBuffering.Visibility = Visibility.Collapsed;
                Buffering = false;
                BufferingProgress = 0;
                m_danmakuController.Resume();
            }
        }

        private void HookVideoPlayerEvents()
        {
            if (m_playerController == null || m_videoPlayer == null)
            {
                return;
            }

            m_playerController.PlayStateChanged += PlayerController_PlayStateChanged;
            m_playerController.PauseStateChanged += PlayerController_PauseStateChanged;
            m_playerController.MediaInfosUpdated += PlayerController_MediaInfosUpdated;
            m_videoPlayer.ErrorOccurred += VideoPlayer_ErrorOccurred;
            m_videoPlayer.NeedReplacePlayer += VideoPlayer_NeedReplacePlayer;
            m_videoPlayer.PlayerToastRequested += VideoPlayer_PlayerToastRequested;
            m_videoPlayer.BufferingChanged += VideoPlayer_BufferingChanged;
            m_videoPlayer.BufferCacheChanged += VideoPlayer_BufferCacheChanged;
        }

        private void UnHookVideoPlayerEvents()
        {
            if (m_playerController != null)
            {
                m_playerController.PlayStateChanged -= PlayerController_PlayStateChanged;
                m_playerController.PauseStateChanged -= PlayerController_PauseStateChanged;
                m_playerController.MediaInfosUpdated -= PlayerController_MediaInfosUpdated;
            }

            if (m_videoPlayer != null)
            {
                m_videoPlayer.ErrorOccurred -= VideoPlayer_ErrorOccurred;
                m_videoPlayer.NeedReplacePlayer -= VideoPlayer_NeedReplacePlayer;
                m_videoPlayer.PlayerToastRequested -= VideoPlayer_PlayerToastRequested;
                m_videoPlayer.BufferingChanged -= VideoPlayer_BufferingChanged;
                m_videoPlayer.BufferCacheChanged -= VideoPlayer_BufferCacheChanged;
            }
        }

        private void PlayerController_PlayStateChanged(object sender, PlayStateChangedEventArgs e)
        {
            PlayStateChangedV2?.Invoke(this, e);

            if (Dispatcher.HasThreadAccess)
            {
                m_viewModel.CurrentPlayState = e.NewState;
            }
            else
            {
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    m_viewModel.CurrentPlayState = e.NewState;
                });
            }

            if (e.NewState.IsStopped && m_ignoreNextStoppedState)
            {
                m_ignoreNextStoppedState = false;
                return;
            }

            if (e.NewState.IsLoading)
            {
                Player_PlayStateChanged(this, PlayState.Loading);
                return;
            }

            if (e.OldState?.IsLoading == true && !e.NewState.IsLoading)
            {
                var duration = GetCurrentDuration();
                var safeDuration = duration > 0 ? duration : 0;
                if (Dispatcher.HasThreadAccess)
                {
                    m_viewModel.Duration = safeDuration;
                }
                else
                {
                    _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        m_viewModel.Duration = safeDuration;
                    });
                }
                // 在首次离开 Loading 时尽早恢复历史进度，避免 Native 开始播放后回到 0 秒。
                ApplyPendingSeekIfNeeded();
            }

            if (e.NewState.IsBuffering)
            {
                // 缓冲状态使用独立的 Buffering UI（GridBuffering）展示，
                // 不应回退到 Loading 状态，否则会把“视频加载中”常驻显示出来。
                Player_PlayStateChanged(this, m_playerController.PauseState.IsPaused ? PlayState.Pause : PlayState.Playing);
                return;
            }

            if (e.NewState.IsPlaying)
            {
                // 自动播放也是真播放：进入播放态即视为已播放，否则退出时不上报历史
                MarkMediaPlayed("PlayState.Playing");

                // Ensure stale buffering overlay is cleared when playback is confirmed.
                m_newPlayerBuffering = false;
                m_newPlayerBufferCache = 0;
                RefreshBufferingUi(force: true);

                ApplyPendingSeekIfNeeded();

                Player_PlayStateChanged(this, m_playerController.PauseState.IsPaused ? PlayState.Pause : PlayState.Playing);
                return;
            }

            if (e.NewState.IsStopped)
            {
                m_newPlayerBuffering = false;
                m_newPlayerBufferCache = 0;
                RefreshBufferingUi(force: true);
                Player_PlayStateChanged(this, PlayState.End);

                var shouldHandleEnded = !m_isDisposing &&
                                        (e.OldState?.IsPlaying == true || e.OldState?.IsBuffering == true);
                _logger.Debug($"Stopped事件: shouldHandleEnded={shouldHandleEnded}, disposing={m_isDisposing}, ignoreNextStop={m_ignoreNextStoppedState}, old={{loading:{e.OldState?.IsLoading},playing:{e.OldState?.IsPlaying},buffering:{e.OldState?.IsBuffering},stopped:{e.OldState?.IsStopped}}}");
                if (shouldHandleEnded)
                {
                    // 播完处理必须等当前 Stop 销毁流程(Player.Stop → StopCore)执行完后再触发：
                    // 若同步内联执行，重载(Load)会与 Stop 竞态——Load 刚创建的新播放器可能被
                    // 尚未完成的 Stop 销毁，导致重载卡在 Loading 状态(黑屏)。
                    // 这里延迟到下一拍派发，保证顺序，不再依赖 ReportHistory 的异步性。
                    _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        if (m_isDisposing)
                        {
                            return;
                        }
                        _ = HandlePlaybackEndedAsync();
                    });
                }
                return;
            }

            if (e.NewState.IsFault)
            {
                m_newPlayerBuffering = false;
                m_newPlayerBufferCache = 0;
                RefreshBufferingUi(force: true);
                Player_PlayStateChanged(this, PlayState.Error);
            }
        }

        private void ApplyPendingSeekIfNeeded()
        {
            if (m_pendingSeekPosition < 0)
            {
                return;
            }

            var seek = m_pendingSeekPosition;
            m_pendingSeekPosition = -1;

            // 统一走 SetPosition 门面：夹取 + 同步 ViewModel + 观察播放器异常。
            // 该门面会写 UI 绑定，因此必须在 UI 线程调用。
            if (Dispatcher.HasThreadAccess)
            {
                SetPosition(seek);
                return;
            }

            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => SetPosition(seek));
        }

        private void PlayerController_PauseStateChanged(object sender, BiliLite.Player.States.PauseStates.PauseStateChangedEventArgs e)
        {
            if (!m_playerController.PlayState.IsStopped && !m_playerController.PlayState.IsFault)
            {
                // 解除暂停即底层开始出画，自动播放走的就是这条路径
                if (!e.NewState.IsPaused)
                {
                    MarkMediaPlayed("PauseState.Resume");
                }

                Player_PlayStateChanged(this, e.NewState.IsPaused ? PlayState.Pause : PlayState.Playing);
            }
        }

        private void VideoPlayer_BufferingChanged(object sender, bool e)
        {
            m_newPlayerBuffering = e;
            // Buffering 状态切换（true/false）必须即时更新：
            // Shaka 在 loaded 后会很快发出 started->ended（约 50ms），
            // 若受 UI 节流影响可能丢掉 ended，导致“正在缓冲”常驻。
            RefreshBufferingUi(force: true);
        }

        private void VideoPlayer_BufferCacheChanged(object sender, double e)
        {
            m_newPlayerBufferCache = e;
            RefreshBufferingUi();
        }

        private Task RunOnUiThreadAsync(Func<Task> action)
        {
            if (Dispatcher.HasThreadAccess)
            {
                return action();
            }

            var tcs = new TaskCompletionSource<bool>();
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
            {
                try
                {
                    await action();
                    tcs.SetResult(true);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });

            return tcs.Task;
        }

        private async void VideoPlayer_NeedReplacePlayer(object sender, RealPlayerType e)
        {
            try
            {
                await RunOnUiThreadAsync(async () =>
                {
                    _logger.Warn($"VideoPlayer请求切换播放方式: from={m_videoPlayerConfig?.PlayerType}, to={e}");

                    if (m_videoPlayer != null)
                    {
                        UnHookVideoPlayerEvents();
                        await m_videoPlayer.UnLoad();
                    }

                    m_videoPlayerConfig.PlayerType = e;
                    UpdatePlayerHostVisibility(m_videoPlayerConfig.PlayerType);
                    m_videoPlayer = new VideoPlayer(m_videoPlayerConfig, PlayerHost, PlayerHostMediaPlayerElement, PlayerHostShakaPlayer, m_playerController);
                    m_videoPlayer.SetRealPlayInfo(m_realPlayInfo);
                    m_playerController.SetPlayer(m_videoPlayer);
                    HookVideoPlayerEvents();

                    m_ignoreNextStoppedState = true;
                    await m_playerController.PlayState.Stop();
                    m_ignoreNextStoppedState = false;
                    await m_playerController.PlayState.Load();

                    // 回落后重新加载播放器设置
                    var defaultVolume = SettingService.GetValue<double>(SettingConstants.Player.PLAYER_VOLUME, SettingConstants.Player.DEFAULT_PLAYER_VOLUME);
                    m_videoPlayer.Volume = defaultVolume;
                });
            }
            catch (Exception ex)
            {
                _logger.Error($"替换播放器失败: {ex.Message}", ex);
            }
        }

        private void VideoPlayer_PlayerToastRequested(object sender, PlayerToastMessage message)
        {
            if (message == null || string.IsNullOrWhiteSpace(message.Text))
            {
                return;
            }

            _logger.Info($"播放器内部Toast: {message.Text}");
            _ = RunOnUiThreadAsync(() =>
            {
                m_playerToastService?.Show(PlayerToastService.MSG_KEY, message.Text,
                    showCloseButton: message.ShowCloseButton);
                return Task.CompletedTask;
            });
        }

        private async void VideoPlayer_ErrorOccurred(object sender, PlayerException e)
        {
            _logger.Error($"播放失败:{e.Description}");
            await NotificationShowExtensions.ShowMessageDialog(e.Description, "播放失败");
        }

        private void PlayerController_MediaInfosUpdated(object sender, MediaInfo e)
        {
            var text = e?.ToString() ?? string.Empty;
            if (Dispatcher.HasThreadAccess)
            {
                txtInfo.Text = text;
                return;
            }

            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                txtInfo.Text = text;
            });
        }

        private async Task HandlePlaybackEndedAsync()
        {
            if (CurrentPlayItem.is_interaction)
            {
                if (interactionVideoVM.Info.is_leaf == 1)
                {
                    NotificationShowExtensions.ShowMessageToast("播放完毕，请点击右下角节点，重新开始");
                    return;
                }
                m_danmakuController.Pause();
                InteractionChoices.Visibility = Visibility.Visible;
                return;
            }
            _logger.Debug("视频结束，上报进度");
            Pause();

            await ReportHistory(GetCurrentDuration());
            m_hasReportedHistory = true;

            if (SettingService.GetValue(SettingConstants.Player.REPORT_HISTORY_ZERO_WHEN_VIDEO_END,
                    SettingConstants.Player.DEFAULT_REPORT_HISTORY_ZERO_WHEN_VIDEO_END))
            {
                _logger.Debug("进度归0");
                await ReportHistory(0);
            }
            // 播完停止
            if (PlayerSettingPlayMode.SelectedIndex == 3)
            {
                return;
            }
            //列表顺序播放
            if (PlayerSettingPlayMode.SelectedIndex == 0)
            {
                if (CurrentPlayIndex == PlayInfos.Count - 1)
                {
                    if (AllMediaEndEvent != null)
                    {
                        AllMediaEndEvent?.Invoke(this, EventArgs.Empty);
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast("播放完毕");
                    }

                }
                else
                {
                    if (PlayerSettingAutoNext.IsOn)
                    {
                        _autoPlay = true;
                        ChangePlayIndex(CurrentPlayIndex + 1);
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast("本P播放完成");
                    }

                }
                return;
            }
            //单P循环
            if (PlayerSettingPlayMode.SelectedIndex == 1)
            {
                ClearSubTitle();
                m_danmakuController.Clear();
                await Play();
                return;
            }
            //列表循环播放
            if (PlayerSettingPlayMode.SelectedIndex == 2)
            {
                if (!PlayerSettingAutoNext.IsOn)
                {
                    NotificationShowExtensions.ShowMessageToast("本P播放完成");
                    return;
                }
                //只有一P,重新播放
                if (PlayInfos.Count == 1)
                {
                    ClearSubTitle();
                    m_danmakuController.Clear();
                    await Play();
                    return;
                }
                _autoPlay = true;
                if (CurrentPlayIndex == PlayInfos.Count - 1)
                {
                    ChangePlayIndex(0);
                }
                else
                {
                    ChangePlayIndex(CurrentPlayIndex + 1);
                }
                return;
            }


        }
        private async void DanmuSettingUpdateDanmaku_Click(object sender, RoutedEventArgs e)
        {
            await SetDanmaku(true);
        }

        private async void TopBtnScreenshot_Click(object sender, RoutedEventArgs e)
        {
            await CaptureVideoCore();
        }

        private async Task CaptureVideoCore()
        {
            try
            {
                string fileName = DateTime.Now.ToString("yyyyMMddHHmmss") + ".jpg";
                StorageFolder folder = await ScreenshotHelper.GetScreenshotFolder();
                StorageFile saveFile = await folder.CreateFileAsync(fileName, CreationCollisionOption.OpenIfExists);

                var imageBytes = await m_videoPlayer.CaptureAsync();
                if (imageBytes == null || imageBytes.Length == 0)
                {
                    throw new Exception("截图数据为空");
                }

                await FileIO.WriteBytesAsync(saveFile, imageBytes);
                NotificationShowExtensions.ShowMessageToast("截图已经保存至图片库");
            }
            catch (Exception ex)
            {
                _logger.Error("截图失败", ex);
                NotificationShowExtensions.ShowMessageToast("截图失败");
            }
        }

        private async void BottomBtnSendDanmakuWide_Click(object sender, RoutedEventArgs e)
        {
            Pause();
            SendDanmakuDialog sendDanmakuDialog = new SendDanmakuDialog(CurrentPlayItem.avid, CurrentPlayItem.cid, GetCurrentPosition());
            sendDanmakuDialog.DanmakuSended += new EventHandler<SendDanmakuModel>((obj, arg) =>
            {
                m_danmakuController.Add(new BiliDanmakuItem()
                {
                    Color = NSDanmaku.Utils.ToColor(arg.color),
                    Text = arg.text,
                    Location = (DanmakuLocation)arg.location,
                    Size = 25,
                    Time = GetCurrentPosition()
                }, true);
            });
            await NotificationShowExtensions.ShowContentDialog(sendDanmakuDialog);
            await Play();
        }

        private async void DanmuSettingSyncWords_Click(object sender, RoutedEventArgs e)
        {
            await m_danmakuSettingsControlViewModel.SyncDanmuFilter();
        }

        private async void DanmuSettingAddWord_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(DanmuSettingTxtWord.Text))
            {
                NotificationShowExtensions.ShowMessageToast("关键词不能为空");
                return;
            }
            m_danmakuSettingsControlViewModel.ShieldWords.Add(DanmuSettingTxtWord.Text);
            SettingService.SetValue(SettingConstants.VideoDanmaku.SHIELD_WORD, m_danmakuSettingsControlViewModel.ShieldWords);
            var result = await m_danmakuSettingsControlViewModel.AddDanmuFilterItem(DanmuSettingTxtWord.Text, 0);
            DanmuSettingTxtWord.Text = "";
            if (!result)
            {
                NotificationShowExtensions.ShowMessageToast("已经添加到本地，但远程同步失败");
            }
        }

        public async Task DanmuSettingAddUser(string userHash)
        {
            m_danmakuSettingsControlViewModel.ShieldUsers.Add(userHash);
            SettingService.SetValue(SettingConstants.VideoDanmaku.SHIELD_USER, m_danmakuSettingsControlViewModel.ShieldUsers);
            var result = await m_danmakuSettingsControlViewModel.AddDanmuFilterItem(userHash, 2);
            if (!result)
            {
                NotificationShowExtensions.ShowMessageToast("已经添加到本地，但远程同步失败");
            }
        }

        /// <summary>
        /// 全应用唯一的进度落地入口。任何来源（手势、跳 OP/ED、SponsorBlock、插件、小窗、AB 循环、
        /// 进度条拖拽）都要经过这里：先把值夹取到 [0, 时长]，再同步 UI 与播放器会话。
        ///
        /// 历史教训：直接把越界值写进绑定属性，会让自绘进度条算出负的 Width，
        /// XAML 抛 E_INVALIDARG（"Value does not fall within the expected range."）。
        /// </summary>
        /// <param name="position">目标进度（秒），允许脏值，由本方法负责规整。</param>
        /// <param name="origin">调用来源，用于日志排查，自动填充。</param>
        public void SetPosition(double position, [CallerMemberName] string origin = null)
        {
            // 重构后进度条绑定到 m_viewModel.Position，暂停状态下 PositionTimer 不会刷新，
            // 因此手动拖动进度后需要立即同步 ViewModel，避免 UI 停留在旧位置。
            var duration = GetCurrentDuration();
            var normalized = PlayerSeek.Normalize(position, duration, GetCurrentPosition());

            if (PlayerSeek.IsOutOfRange(position, duration))
            {
                _logger.Warn($"SetPosition 收到越界进度已夹取: 来源={origin}, 原始={position:F3}, 夹取后={normalized:F3}, " +
                             $"时长={duration:F3}, 状态={GetCurrentPlayState()}");
            }
            else
            {
                _logger.Debug($"SetPosition: position={normalized:F3}, 时长={duration:F3}, 来源={origin}");
            }

            try
            {
                m_viewModel.Position = normalized;
            }
            catch (Exception ex)
            {
                // 夹取后仍然失败说明是 UI 层自身的问题（不应发生）：记录后继续抛出，保留原有暴露方式
                _logger.Error($"SetPosition: 写入 ViewModel.Position 抛异常 position={normalized:F3}, " +
                              $"来源={origin}, {DescribeException(ex)}", ex);
                throw;
            }

            var seekTask = m_videoPlayer.SetPosition(normalized);
            _ = LogSeekFaultAsync(seekTask, normalized, duration, origin);
        }

        /// <summary>
        /// SetPosition 是 fire-and-forget 调用的，播放器内部抛的异常原本会被静默吞掉，
        /// 这里把失败的 Task 观察一次并记录，便于区分“UI 写入失败”和“播放器 Seek 失败”。
        /// </summary>
        private async Task LogSeekFaultAsync(Task seekTask, double position, double duration, string origin)
        {
            if (seekTask == null)
            {
                return;
            }

            try
            {
                await seekTask;
            }
            catch (Exception ex)
            {
                _logger.Error($"SetPosition: 播放器 Seek 抛异常 position={position:F3}, 时长={duration:F3}, " +
                              $"来源={origin}, {DescribeException(ex)}", ex);
            }
        }

        /// <summary>
        /// 异常摘要。UWP 侧原生/XAML 异常常常没有托管堆栈，逐项打出来便于判断来源。
        /// </summary>
        private static string DescribeException(Exception ex)
        {
            if (ex == null)
            {
                return "Exception=null";
            }

            return $"HResult=0x{ex.HResult:X8}, Type={ex.GetType().FullName}, " +
                   $"HasStackTrace={!string.IsNullOrEmpty(ex.StackTrace)}, Message={ex.Message}";
        }

        public void ToggleSubtitle()
        {
            if (BottomBtnSelctSubtitle.Flyout is not MenuFlyout subtitleMenu) return;

            var targetItem = subtitleMenu.Items.OfType<ToggleMenuFlyoutItem>().FirstOrDefault(item =>
                (CurrentSubtitleName == "无" && item.Text != "无") ||
                (CurrentSubtitleName != "无" && item.Text == "无")
            );

            if (targetItem != null)
                Menuitem_Click(targetItem, null);
        }

        public void ToggleVideoEnable()
        {
            SwitchVideoEnable.IsOn = !SwitchVideoEnable.IsOn;
        }

        public async void Dispose()
        {
            if (m_isDisposed)
            {
                return;
            }
            m_isDisposed = true;
            m_isLoaded = false;
            _logger.Trace("Dispose PlayerControl");
            // 播放器销毁前关掉小窗，且不回接播放
            CloseMiniWindowIfPlaying();
            m_isDisposing = true;

            var playItemForReport = CurrentPlayItem;
            var reportHelper = playerHelper;
            double reportPosition = 0;
            var shouldReportHistory = false;
            if (playItemForReport != null)
            {
                try
                {
                    reportPosition = GetCurrentPosition();
                    SettingService.SetValue<double>(playItemForReport.season_id != 0 ? "ep" + playItemForReport.ep_id : playItemForReport.cid, reportPosition);
                    //当视频播放结束的话，Position为0
                    shouldReportHistory = m_firstMediaPlayed && GetCurrentPlayState() != PlayState.End && !m_hasReportedHistory;
                }
                catch (Exception ex)
                {
                    _logger.Warn("PlayerControl.Dispose 读取播放进度失败", ex);
                }
            }

            try
            {
                StopPlaybackTimers();
                DetachSystemMediaTransportControls();
                UnHookVideoPlayerEvents();

                if (m_playerController?.PlayState != null &&
                    (m_playerController.PlayState.IsPlaying || m_playerController.PlayState.IsBuffering || m_playerController.PlayState.IsLoading))
                {
                    try
                    {
                        await m_playerController.PlayState.Stop();
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("PlayerControl.Dispose 停止播放状态失败", ex);
                    }
                }

                if (m_videoPlayer != null)
                {
                    try
                    {
                        await m_videoPlayer.UnLoad();
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("PlayerControl.Dispose 卸载播放器失败", ex);
                    }
                    m_videoPlayer = null;
                }

                try
                {
                    m_playerController?.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.Warn("PlayerControl.Dispose 释放播放器控制器失败", ex);
                }

                try
                {
                    PlayerHostShakaPlayer?.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.Warn("PlayerControl.Dispose 释放 Shaka 播放器失败", ex);
                }

                danmakuPool = null;
                if (dispRequest != null)
                {
                    try
                    {
                        dispRequest.RequestRelease();
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("PlayerControl.Dispose 释放屏幕常亮请求失败", ex);
                    }
                    dispRequest = null;
                }
            }
            catch (Exception ex)
            {
                _logger.Error("PlayerControl.Dispose 发生未处理异常", ex);
            }
            finally
            {
                // 弹幕引擎持有渲染线程与 D3D 设备，必须随页面释放
                try
                {
                    danmuTimer?.Stop();
                    m_danmakuController?.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.Error("释放弹幕控制器失败", ex);
                }

                m_isDisposing = false;
            }

            if (shouldReportHistory && playItemForReport != null && reportHelper != null)
            {
                _ = ReportHistoryAfterDisposeAsync(reportHelper, playItemForReport, reportPosition);
            }
        }

        private static async Task ReportHistoryAfterDisposeAsync(PlayerVM helper, PlayInfo playInfo, double progress)
        {
            try
            {
                if (!SettingService.GetValue(SettingConstants.Player.REPORT_HISTORY,
                        SettingConstants.Player.DEFAULT_REPORT_HISTORY))
                {
                    return;
                }
                await helper.ReportHistory(playInfo, progress);
            }
            catch (Exception ex)
            {
                _logger.Warn("PlayerControl 释放后上报播放进度失败", ex);
            }
        }


        private void GridViewSelectColor_ItemClick(object sender, ItemClickEventArgs e)
        {
            SendDanmakuColorText.Text = e.ClickedItem.ToString();
        }

        private void SendDanmakuTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                SendDanmaku();
            }
        }

        private void SendDanmakuButton_Click(object sender, RoutedEventArgs e)
        {
            SendDanmaku();
        }
        private async void SendDanmaku()
        {
            int modeInt = 1;
            var location = DanmakuLocation.Scroll;
            if (SendDanmakuMode.SelectedIndex == 2)
            {
                modeInt = 4;
                location = DanmakuLocation.Bottom;
            }
            if (SendDanmakuMode.SelectedIndex == 1)
            {
                modeInt = 5;
                location = DanmakuLocation.Top;
            }
            var color = "16777215";
            if (SendDanmakuColorBorder.Background != null)
            {
                color = System.Convert.ToInt32((SendDanmakuColorBorder.Background as SolidColorBrush).Color.ToString().Replace("#FF", ""), 16).ToString();
            }

            var result = await playerHelper.SendDanmaku(CurrentPlayItem.avid, CurrentPlayItem.cid, SendDanmakuTextBox.Text, System.Convert.ToInt32(GetCurrentPosition()), modeInt, color);
            if (result)
            {
                m_danmakuController.Add(new BiliDanmakuItem()
                {
                    Color = NSDanmaku.Utils.ToColor(color),
                    Text = SendDanmakuTextBox.Text,
                    Location = location,
                    Size = 25,
                    Time = GetCurrentPosition()
                }, true);
                SendDanmakuTextBox.Text = "";
            }

        }

        bool miniWin = false;
        private void BottomBtnExitMiniWindows_Click(object sender, RoutedEventArgs e)
        {

            MiniWidnows(false);
        }

        private void BottomBtnMiniWindows_Click(object sender, RoutedEventArgs e)
        {
            MiniWidnows(true);
        }

        public void ToggleFullWindow()
        {
            IsFullWindow = !IsFullWindow;
        }

        public void ToggleFullscreen()
        {
            IsFullScreen = !IsFullScreen;
        }

        public async Task CaptureVideo()
        {
            await CaptureVideoCore();
        }

        public void GotoLastVideo()
        {
            if (EpisodeList.SelectedIndex == 0)
            {
                NotificationShowExtensions.ShowMessageToast("已经是第一P了");
            }
            else
            {
                EpisodeList.SelectedIndex = EpisodeList.SelectedIndex - 1;
            }
        }

        public void GotoNextVideo()
        {
            if (EpisodeList.SelectedIndex == EpisodeList.Items.Count - 1)
            {
                NotificationShowExtensions.ShowMessageToast("已经是最后一P了");
            }
            else
            {
                EpisodeList.SelectedIndex = EpisodeList.SelectedIndex + 1;
            }
        }

        public void ToggleMute()
        {
            m_videoPlayer.IsMuted = !m_videoPlayer.IsMuted;
            var muteText = m_videoPlayer.IsMuted ? "静音" : "音量:" + m_videoPlayer.Volume.ToString("P");
            m_playerToastService.Show(PlayerToastService.VOLUME_KEY, muteText);
        }

        public void OpenDevMode()
        {
            // 新架构下暂无额外 dev 模式入口
        }

        public void ToggleDanmakuDisplay()
        {
            if (!m_danmakuController.DanmakuViewModel.IsHide)
            {
                m_danmakuController.Hide();
            }
            else
            {
                m_danmakuController.Show();
            }
        }

        public async Task Play()
        {
            // Stop/Idle 时底层可能已释放媒体源，播放前需先重新 Load。
            var playState = m_playerController?.PlayState;
            var needReload = playState?.IsStopped == true || playState?.IsIdle == true;
            if (needReload)
            {
                // 仅在没有待恢复进度时才回到 0 秒，避免覆盖历史续播位置。
                if (m_pendingSeekPosition < 0)
                {
                    SetPosition(0);
                }

                await m_playerController.PlayState.Load();
            }

            MarkMediaPlayed("PlayerControl.Play");

            await m_playerController.PauseState.Resume();
        }

        public void Pause()
        {
            m_danmakuController.Pause();
            _ = m_playerController.PauseState.Pause();
        }

        /// <summary>
        /// 标记当前条目已经真正开始过播放。
        /// 重构后自动播放由状态机直接驱动底层播放器，不再经过 <see cref="Play"/>，
        /// 只认 Play() 会漏掉自动播放，导致播放结束时被判定为“从未播放”而不上报历史（#1498）。
        /// </summary>
        private void MarkMediaPlayed(string source)
        {
            if (m_firstMediaPlayed)
            {
                return;
            }

            m_firstMediaPlayed = true;
            _logger.Info(
                $"首次进入播放态，允许上报播放记录: source={source}, avid={CurrentPlayItem?.avid}, cid={CurrentPlayItem?.cid}");
        }

        public void PositionBack(double progress = 3)
        {
            var playState = GetCurrentPlayState();
            if (playState == PlayState.Playing || playState == PlayState.Pause)
            {
                var _position = GetCurrentPosition() - progress;
                if (_position < 0)
                {
                    _position = 0;
                }

                SetPosition(_position);

                m_playerToastService.Show(
                    PlayerToastService.PROGRESS_KEY,
                    "进度:" + TimeSpan.FromSeconds(GetCurrentPosition()).ToString(@"hh\:mm\:ss"));
            }
        }

        public void PositionForward(double progress = 3)
        {
            var playState = GetCurrentPlayState();
            if (playState == PlayState.Playing || playState == PlayState.Pause)
            {
                var _position = GetCurrentPosition() + progress;
                var duration = GetCurrentDuration();
                if (_position > duration)
                {
                    _position = duration;
                }
                SetPosition(_position);

                m_playerToastService.Show(
                    PlayerToastService.PROGRESS_KEY, "进度:" + TimeSpan.FromSeconds(GetCurrentPosition()).ToString(@"hh\:mm\:ss"));
            }
        }

        public void AddVolume()
        {
            UpdatePlayerVolume(m_videoPlayer.Volume + 0.1);
            m_playerToastService.Show(PlayerToastService.VOLUME_KEY, "音量:" + m_videoPlayer.Volume.ToString("P"));
        }

        public void MinusVolume()
        {
            UpdatePlayerVolume(m_videoPlayer.Volume - 0.1);
            var volume = m_videoPlayer.Volume;

            var txtToolTipText = "静音";
            if (volume > 0)
            {
                txtToolTipText = "音量:" + volume.ToString("P");
            }
            m_playerToastService.Show(PlayerToastService.VOLUME_KEY, txtToolTipText);
        }

        public void CancelFullscreenOrFullWindow()
        {
            if (IsFullScreen)
            {
                IsFullScreen = false;
            }
            else
            {
                IsFullWindow = false;
            }
        }

        public void PlayerSettingABPlaySetPointA_Click(object sender, RoutedEventArgs e)
        {
            if (m_videoPlayer.ABPlay != null)
            {
                m_videoPlayer.ABPlay = null;
                VideoPlayHistoryHelper.SetABPlayHistory(CurrentPlayItem, null);
                PlayerSettingABPlaySetPointA.Content = "设置A点";
                PlayerSettingABPlaySetPointB.Content = "设置B点";
                PlayerSettingABPlaySetPointB.Visibility = Visibility.Collapsed;
                NotificationShowExtensions.ShowMessageToast("已取消设置A点");
            }
            else
            {
                m_videoPlayer.ABPlay = new VideoPlayHistoryHelper.ABPlayHistoryEntry()
                {
                    PointA = GetCurrentPosition()
                };
                PlayerSettingABPlaySetPointA.Content = "A: " + TimeSpan.FromSeconds(m_videoPlayer.ABPlay.PointA).ToString(@"hh\:mm\:ss\.fff");
                PlayerSettingABPlaySetPointB.Visibility = Visibility.Visible;

                NotificationShowExtensions.ShowMessageToast("已设置A点, 再次点击可取消设置");
            }
        }

        public void PlayerSettingABPlaySetPointB_Click(object sender, RoutedEventArgs e)
        {
            if (m_videoPlayer.ABPlay?.PointB > 0 && m_videoPlayer.ABPlay.PointB != Double.MaxValue)
            {
                m_videoPlayer.ABPlay.PointB = double.MaxValue;
                PlayerSettingABPlaySetPointB.Content = "设置B点";
                NotificationShowExtensions.ShowMessageToast("已取消设置B点");
            }
            else
            {
                if (m_videoPlayer.ABPlay == null || GetCurrentPosition() <= m_videoPlayer.ABPlay.PointA)
                {
                    NotificationShowExtensions.ShowMessageToast("B点必须在A点之后");
                }
                else
                {
                    m_videoPlayer.ABPlay.PointB = GetCurrentPosition();
                    VideoPlayHistoryHelper.SetABPlayHistory(CurrentPlayItem, m_videoPlayer.ABPlay);
                    PlayerSettingABPlaySetPointB.Content = "B: " + TimeSpan.FromSeconds(m_videoPlayer.ABPlay.PointB).ToString(@"hh\:mm\:ss\.fff");

                    NotificationShowExtensions.ShowMessageToast("已设置B点, 再次点击可取消设置");
                }
            }
        }

        private void Player_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // 更新弹幕
            m_danmakuController.UpdateSize(SplitView.ActualWidth, SplitView.ActualHeight);
            // 更新画面比例
            _ = m_videoPlayer.SetRatioMode(PlayerSettingRatio.SelectedIndex);

            UpdateViewPointPosition();
        }

        private void UpdateViewPointPosition()
        {
            if (m_viewModel.ViewPoints == null || m_viewModel.ViewPoints.Count <= 1) return;

            BottomProgressCanvas.Children.Clear();
            var duration = CurrentPlayItem.duration;
            var accentColor = (Color)m_themeService.AccentThemeResource["SystemAccentColor"];
            var brush = new SolidColorBrush(accentColor);

            foreach (var viewPoint in m_viewModel.ViewPoints.Skip(1))
            {
                var x = (((double)viewPoint.From / duration) * BottomProgress.ActualWidth) / 2;
                var line = new Line
                {
                    X1 = x,
                    X2 = x,
                    Y1 = 5,
                    Y2 = 15,
                    Stroke = brush,
                    StrokeThickness = 1,
                };
                BottomProgressCanvas.Children.Add(line);
                Canvas.SetLeft(line, x);
            }
        }

        private void TopBtnViewPoints_OnClick(object sender, RoutedEventArgs e)
        {
            m_viewModel.ShowViewPointsView = true;
        }

        private void ViewPointsGrid_OnTapped(object sender, TappedRoutedEventArgs e)
        {
            m_viewModel.ShowViewPointsView = false;
        }

        private void ViewPoint_OnTapped(object sender, TappedRoutedEventArgs e)
        {
            if (!(sender is FrameworkElement element)) return;
            if (!(element.DataContext is PlayerInfoViewPoint viewPoint)) return;
            SetPosition(viewPoint.From);
        }

        private void EpisodeList_Loaded(object sender, RoutedEventArgs e) => ScrollToItem();

        private void SplitView_PaneOpening(SplitView sender, object args) => ScrollToItem();

        private void ScrollToItem() => EpisodeList.ScrollIntoView(EpisodeList.SelectedItem);

        private void BottomProgress_OnPositionChanged(object sender, double e)
        {
            SetPosition(e);
        }

        private void BtnOpenWebPlayerToolbar_OnClick(object sender, RoutedEventArgs e)
        {
            var webPlayer = m_videoPlayer.WebPlayer;
            WebPlayerToolbarControl.SetPlayer(webPlayer);
            m_viewModel.ShowWebPlayerToolbar = true;
        }

        private void WebPlayerToolbarControl_OnExitToolbar(object sender, EventArgs e)
        {
            m_viewModel.ShowWebPlayerToolbar = false;
        }

        private async void BtnDanmakuAddOffset1S_OnClick(object sender, RoutedEventArgs e)
        {
            m_danmakuController.SetPositionOffset(m_danmakuController.DanmakuViewModel.PositionOffset + 1);

            if (!m_useNsDanmaku)
            {
                var segIndex = System.Convert.ToInt32(Math.Ceiling(GetCurrentPosition() / (60 * 6d)));
                if (segIndex <= 0) segIndex = 1;
                await LoadDanmaku(segIndex);
            }
        }

        private async void BtnDanmakuMinOffset1S_OnClick(object sender, RoutedEventArgs e)
        {
            m_danmakuController.SetPositionOffset(m_danmakuController.DanmakuViewModel.PositionOffset - 1);

            if (!m_useNsDanmaku)
            {
                var segIndex = System.Convert.ToInt32(Math.Ceiling(GetCurrentPosition() / (60 * 6d)));
                if (segIndex <= 0) segIndex = 1;
                await LoadDanmaku(segIndex);
            }
        }
    }
}
