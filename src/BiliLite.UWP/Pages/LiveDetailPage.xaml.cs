using BiliLite.Controls;
using BiliLite.Converters;
using BiliLite.Extensions;
using BiliLite.Extensions.Notifications;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Live;
using BiliLite.Models.Common.Player;
using BiliLite.Models.Exceptions;
using BiliLite.Modules;
using BiliLite.Player;
using BiliLite.Player.Controllers;
using BiliLite.Player.States.ContentStates;
using BiliLite.Player.States.PauseStates;
using BiliLite.Player.States.PlayStates;
using BiliLite.Player.States.ScreenStates;
using BiliLite.Player.WebPlayer;
using BiliLite.Services;
using BiliLite.Services.Interfaces;
using BiliLite.ViewModels.Live;
using BiliLite.ViewModels.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System;
using Microsoft.UI.Dispatching;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Display;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.System.Display;
using Windows.UI.ViewManagement;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace BiliLite.Pages
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class LiveDetailPage : BasePage, IPlayPage, IUpdatePivotLayout
    {
        private static readonly ILogger logger = GlobalLogger.FromCurrentType();
        private readonly PlayerToastService m_playerToastService;

        private readonly BasePlayerController m_playerController;
        private LivePlayer m_player;
        private readonly RealPlayInfo m_realPlayInfo;
        private readonly PlayerConfig m_playerConfig;
        private readonly LiveDetailPageViewModel m_viewModel;
        private readonly bool m_useNsDanmaku = true;
        private readonly IDanmakuController m_danmakuController;
        private readonly LiveSettingsControlViewModel m_liveSettingsControlViewModel;
        private readonly LiveQualitySliderTooltipConverter m_liveQualitySliderTooltipConverter;
        private readonly LiveLineSliderTooltipConverter m_liveLineSliderTooltipConverter;

        DisplayRequest dispRequest;
        LiveRoomViewModel m_liveRoomViewModel;
        List<BasePlayUrlInfo> basePlayUrls;
        DispatcherTimer timer_focus;
        DispatcherTimer controlTimer;
        DispatcherTimer chatScrollTimer;

        private bool changePlayUrlFlag = false;
        private bool isPointerInChatList = false;
        private bool isPointerInThisPage = true;

        public LiveDetailPage()
        {
            m_viewModel = new LiveDetailPageViewModel();
            DataContext = m_viewModel;
            this.InitializeComponent();

            // 与点播 PlayerControl 一致：播放器内部提示走 PlayerToastService，挂在播放器区域上
            m_playerToastService = App.ServiceProvider.GetRequiredService<PlayerToastService>();
            m_playerToastService.Init(PlayerView, PlayerToastContainer);

            m_playerConfig = new PlayerConfig();
            m_realPlayInfo = new RealPlayInfo();
            m_realPlayInfo.IsAutoPlay = true;
            PreLoadSetting();
            m_playerController = PlayerControllerFactory.Create(PlayerType.Live);
            m_player = new LivePlayer(m_playerConfig, playerElement, m_playerController, ShakaPlayer, MpegtsPlayer);
            m_playerController.SetPlayer(m_player);
            m_player.SetRealPlayInfo(m_realPlayInfo);
            InitPlayerEvent();

            Title = "直播间";
            this.NavigationCacheMode = NavigationCacheMode.Enabled;
            dispRequest = new DisplayRequest();
            //每过2秒就设置焦点
            timer_focus = new DispatcherTimer() { Interval = TimeSpan.FromSeconds(2) };
            timer_focus.Tick += Timer_focus_Tick;
            controlTimer = new DispatcherTimer() { Interval = TimeSpan.FromSeconds(1) };
            controlTimer.Tick += ControlTimer_Tick;
            chatScrollTimer = new DispatcherTimer() { Interval = TimeSpan.FromSeconds(3) };
            chatScrollTimer.Tick += ChatScrollTimer_Tick;
            chatScrollTimer.Start();

            m_liveSettingsControlViewModel = App.ServiceProvider.GetRequiredService<LiveSettingsControlViewModel>();

            m_liveRoomViewModel = new LiveRoomViewModel();
            m_liveRoomViewModel.ChangedPlayUrl += LiveRoomViewModelChangedPlayUrl;
            m_liveRoomViewModel.AddNewDanmu += LiveRoomViewModelAddNewDanmu;
            m_liveRoomViewModel.AnchorLotteryEnd += LiveRoomViewModelAnchorLotteryEnd;
            m_liveRoomViewModel.RedPocketLotteryEnd += LiveRoomViewModelRedPocketLotteryEnd;
            m_liveRoomViewModel.AnchorLotteryStart += LiveRoomViewModelAnchorLotteryStart;
            m_liveRoomViewModel.SetManualPlayUrl += LiveRoomViewModelSetManualPlayUrl;
            m_liveRoomViewModel.AddLotteryShieldWord += (sender, word) =>
            {
                if (m_liveRoomViewModel.ShowLotteryDanmu) return;
                AddShieldWord(word);
                switch (sender)
                {
                    case LiveRoomAnchorLotteryInfoModel model:
                        m_liveRoomViewModel.LotteryDanmu["AnchorLottery"] = model.Danmu;
                        break;
                    case LiveRoomRedPocketLotteryInfoModel model:
                        m_liveRoomViewModel.LotteryDanmu["RedPocketLottery"] = model.Danmu;
                        break;
                }
            };
            m_liveRoomViewModel.DelShieldWord += (_, word) => DelShieldWord(word);
            m_liveRoomViewModel.SpecialLiveRoomHideElements += (_, _) =>
            {
                pivot.Items?.Remove(pivot_Guard);
                BottomBtnGiftRow.Visibility = Visibility.Collapsed;
                BottomGiftBar.Visibility = Visibility.Collapsed;
            };
            m_liveRoomViewModel.RefreshGuardNum += (_, _) =>
            {
                var temp = pivot.SelectedIndex;
                pivot.SelectedIndex = 3;
                pivot.SelectedIndex = temp;
            };
            m_liveRoomViewModel.StartLive += (_, _) => m_viewModel.Living = true;
            m_liveRoomViewModel.StopLive += (_, _) => m_viewModel.Living = false;
            this.Loaded += LiveDetailPage_Loaded;
            this.Unloaded += LiveDetailPage_Unloaded;

            m_liveQualitySliderTooltipConverter = new LiveQualitySliderTooltipConverter();
            m_liveLineSliderTooltipConverter = new LiveLineSliderTooltipConverter();

            m_useNsDanmaku = (DanmakuEngineType)SettingService.GetValue(SettingConstants.Live.DANMAKU_ENGINE,
                (int)SettingConstants.Live.DEFAULT_DANMAKU_ENGINE) == DanmakuEngineType.NSDanmaku;
            if (m_useNsDanmaku)
            {
                m_danmakuController = App.ServiceProvider.GetRequiredService<NsDanmakuController>();
                m_danmakuController.Init(DanmuControl);
            }
            else
            {
                m_danmakuController = App.ServiceProvider.GetRequiredService<FrostMasterDanmakuController>();
                m_danmakuController.Init(DanmakuCanvas);
            }
        }

        public bool IsPlaying => m_viewModel.PlayState.IsPlaying;

        private void LiveRoomViewModelSetManualPlayUrl(object sender, object e)
        {
            var url = e as string;
            m_liveRoomViewModel.ManualPlayUrl = url;
            m_realPlayInfo.ManualPlayUrl = url;

            LowDelayHaveStorageUrl.Text = url.Length > 0 ? "是" : "否";
            var regex = new Regex(@"live_\d+_\d+\.flv");
            if (regex.IsMatch(url)) { LowDelayHaveStorageUrl.Text = "是[原始流]"; }
        }

        private void ControlTimer_Tick(object sender, object e)
        {
            // 显示播放器控件，5秒后隐藏，如果正在输入则不隐藏
            if (showControlsFlag == -1) return;
            if (showControlsFlag >= 5)
            {
                var element = FocusManager.GetFocusedElement();
                if (element is TextBox || element is AutoSuggestBox) return;
                ShowControl(false);
                showControlsFlag = -1;
            }
            else
            {
                showControlsFlag++;
            }
        }

        private void ChatScrollTimer_Tick(object sender, object e)
        {
            ChatScrollToBottom();
            chatScrollTimer.Stop();
            chatScrollTimer.Start();
        }

        private void ChatScrollToBottom()
        {
            if (list_chat.Items.Count > 0 && !isPointerInChatList && isPointerInThisPage) list_chat.ScrollIntoView(list_chat.Items[list_chat.Items.Count - 1]);
        }

        private void Timer_focus_Tick(object sender, object e)
        {
            var element = FocusManager.GetFocusedElement();
            if (element is Button || element is AppBarButton || element is HyperlinkButton || element is MenuFlyoutItem)
            {
                BtnFoucs.Focus(FocusState.Programmatic);
            }
        }

        private void LiveRoomViewModelAnchorLotteryStart(object sender, LiveRoomAnchorLotteryInfoModel e)
        {
            AnchorLotteryWinnerList.Content = e.WinnerList;
            m_liveRoomViewModel.ShowAnchorLotteryWinnerList = e.AwardUsers != null && e.AwardUsers.Count > 0;
        }

        private void LiveRoomViewModelAnchorLotteryEnd(object sender, LiveRoomEndAnchorLotteryInfoModel e)
        {
            var str = e.AwardUsers.Aggregate("", (current, item) => current + (item.Uname + "、"));
            str = str.TrimEnd('、');
            var msg = $"天选时刻 开奖信息:\r\n奖品: {e.AwardName} \r\n中奖用户:{str}";
            msg += e.AwardUsers.Any(user => user.Uid == SettingService.Account.UserID) ? $"\r\n你已抽中奖品: {e.AwardName}, 恭喜欧皇~" : "";

            NotificationShowExtensions.ShowMessageToast(msg, new List<MyUICommand>(), 10);
            AnchorLotteryWinnerList.Content = e.WinnerList;
            m_liveRoomViewModel.ShowAnchorLotteryWinnerList = true;
            m_liveRoomViewModel.LoadBag().RunWithoutAwait();
        }

        private void LiveRoomViewModelRedPocketLotteryEnd(object sender, LiveRoomEndRedPocketLotteryInfoModel e)
        {
            var winners = e.Winners;
            var awards = e.Awards;
            redPocketWinnerList.Content = e.WinnersList;
            m_liveRoomViewModel.ShowRedPocketLotteryWinnerList = true;
            foreach (var winner in winners)
            {
                if (winner[0] == (SettingService.Account.UserID).ToString())
                {
                    NotificationShowExtensions.ShowMessageToast($"你已在人气红包抽奖中抽中 {awards[winner[3]].AwardName} , 赶快到背包中查看吧~", 5);
                    break;
                }
            }
            m_liveRoomViewModel.LoadBag().RunWithoutAwait();
        }

        private void LiveRoomViewModelAddNewDanmu(object sender, DanmuMsgModel e)
        {
            if (m_danmakuController.DanmakuViewModel.IsHide) return;

            if (m_liveSettingsControlViewModel.LiveShieldWords != null && m_liveSettingsControlViewModel.LiveShieldWords.Count > 0)
            {
                if (m_liveSettingsControlViewModel.LiveShieldWords.FirstOrDefault(x => e.Text.Contains(x)) != null) return;
            }
            try
            {
                m_danmakuController.AddLiveDanmaku(e.Text, (SettingService.Account.Logined && e.Uid.ToInt64() == SettingService.Account.UserID), e.DanmuColor.StrToColor());
            }
            catch (Exception ex)
            {
                //记录错误，不弹出通知
                logger.Log(ex.Message, LogType.Error, ex);
            }
        }

        #region 页面生命周期

        private void LiveDetailPage_Unloaded(object sender, RoutedEventArgs e)
        {
            timer_focus.Stop();
            controlTimer.Stop();

            if (this.Parent is MyFrame frame)
            {
                frame.ClosedPage -= LiveDetailPage_ClosedPage;
            }

            UnInitPlayerEvent();
        }

        private void LiveDetailPage_Loaded(object sender, RoutedEventArgs e)
        {
            BtnFoucs.Focus(FocusState.Programmatic);
            m_danmakuController.Clear();
            if (this.Parent is MyFrame frame)
            {
                frame.ClosedPage -= LiveDetailPage_ClosedPage;
                frame.ClosedPage += LiveDetailPage_ClosedPage;
            }
            timer_focus.Start();
            controlTimer.Start();
        }

        private async void LiveDetailPage_ClosedPage(object sender, EventArgs e)
        {
            await StopPlay();
            ShakaPlayer.Dispose();
            MpegtsPlayer.Dispose();
            DisposeDanmakuController();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.NavigationMode == NavigationMode.New)
            {
                LoadSetting();
                roomid = e.Parameter.ToString();
                await m_liveRoomViewModel.LoadLiveRoomDetail(roomid);
                Title = m_liveRoomViewModel.LiveInfo.AnchorInfo.BaseInfo.Uname + "的直播间";
                ChangeTitle(m_liveRoomViewModel.LiveInfo.AnchorInfo.BaseInfo.Uname + "的直播间");
            }
            else
            {
                Title = (m_liveRoomViewModel.LiveInfo?.AnchorInfo?.BaseInfo?.Uname ?? "") + "直播间";
                MessageCenter.ChangeTitle(this, Title);
            }
        }

        protected override async void OnNavigatingFrom(NavigatingCancelEventArgs e)
        {
            if (e.NavigationMode == NavigationMode.Back)
            {
                await StopPlay();
                ShakaPlayer.Dispose();
                MpegtsPlayer.Dispose();
                DisposeDanmakuController();
            }
            base.OnNavigatingFrom(e);
        }

        /// <summary>
        /// 释放弹幕控制器（DirectX 引擎持有渲染线程与 D3D 设备，必须显式释放）。
        /// 两个清理入口（ClosedPage / OnNavigatingFrom）都会调用，控制器自身的 Dispose 是幂等的。
        /// </summary>
        private void DisposeDanmakuController()
        {
            try
            {
                m_danmakuController?.Dispose();
            }
            catch (Exception ex)
            {
                logger.Error("释放弹幕控制器失败", ex);
            }
        }

        #endregion

        #region 播放器事件

        private void InitPlayerEvent()
        {
            m_playerController.PlayStateChanged += PlayerController_PlayStateChanged;
            m_playerController.PauseStateChanged += PlayerController_PauseStateChanged;
            m_playerController.ContentStateChanged += PlayerController_ContentStateChanged;
            m_playerController.ScreenStateChanged += PlayerController_ScreenStateChanged;
            m_player.ErrorOccurred += Player_ErrorOccurred;
            m_player.NeedReplacePlayer += Player_NeedReplacePlayer;
            m_player.PlayerToastRequested += Player_PlayerToastRequested;
            m_playerController.MediaInfosUpdated += PlayerController_MediaInfosUpdated;
        }

        private void UnInitPlayerEvent()
        {
            m_playerController.PlayStateChanged -= PlayerController_PlayStateChanged;
            m_playerController.PauseStateChanged -= PlayerController_PauseStateChanged;
            m_playerController.ContentStateChanged -= PlayerController_ContentStateChanged;
            m_playerController.ScreenStateChanged -= PlayerController_ScreenStateChanged;
            m_playerController.MediaInfosUpdated -= PlayerController_MediaInfosUpdated;

            if (m_player != null)
            {
                m_player.ErrorOccurred -= Player_ErrorOccurred;
                m_player.NeedReplacePlayer -= Player_NeedReplacePlayer;
                m_player.PlayerToastRequested -= Player_PlayerToastRequested;
            }
        }

        private async void Player_NeedReplacePlayer(object sender, RealPlayerType e)
        {
            await m_player.UnLoad();
            m_player.ErrorOccurred -= Player_ErrorOccurred;
            m_player.NeedReplacePlayer -= Player_NeedReplacePlayer;
            m_player.PlayerToastRequested -= Player_PlayerToastRequested;
            m_playerConfig.PlayerType = e;
            m_realPlayInfo.PreferredPlayerType = e;
            m_realPlayInfo.FallbackPlayerTypes = BuildLiveFallbackChain(e);
            m_viewModel.RealPlayerType = e;
            m_player = new LivePlayer(m_playerConfig, playerElement, m_playerController, ShakaPlayer, MpegtsPlayer);
            m_playerController.SetPlayer(m_player);
            m_player.SetRealPlayInfo(m_realPlayInfo);
            m_player.ErrorOccurred += Player_ErrorOccurred;
            m_player.NeedReplacePlayer += Player_NeedReplacePlayer;
            m_player.PlayerToastRequested += Player_PlayerToastRequested;

            // 与点播侧 PlayerControl.VideoPlayer_NeedReplacePlayer 一致：重建播放器后重新走 Stop -> Load，
            // 否则新播放器不会起播（页面能打开但一直没有画面）
            await m_playerController.PlayState.Stop();
            await m_playerController.PlayState.Load();
        }

        /// <summary>
        /// 播放器内部提示（回落切换、缓冲提示等），与点播侧 PlayerControl.VideoPlayer_PlayerToastRequested 一致
        /// </summary>
        private void Player_PlayerToastRequested(object sender, string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            logger.Info($"播放器内部Toast: {message}");
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal,
                () => m_playerToastService?.Show(PlayerToastService.MSG_KEY, message));
        }

        private async void PlayerController_MediaInfosUpdated(object sender, Player.MediaInfos.MediaInfo e)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal,
                () => { txtInfo.Text = e.ToString(); });
        }

        private async void PlayerController_ScreenStateChanged(object sender, ScreenStateChangedEventArgs e)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                m_viewModel.ScreenState = e.NewState;
                var window = this.GetCurrentWindow();
                if (e.NewState.IsFullscreen && window.Presenter.Kind != AppWindowPresenterKind.FullScreen)
                {
                    window.AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);

                    if (SettingService.GetValue(SettingConstants.UI.DISPLAY_MODE, 0) <= 0)
                    {
                        var marginOffset = SettingService.GetValue(SettingConstants.UI.TAB_HEIGHT,
                            SettingConstants.UI.DEFAULT_TAB_HEIGHT);
                        this.Margin = new Thickness(0, marginOffset * -1, 0, 0);
                    }
                    else
                    {
                        this.Margin = new Thickness(0, -40, 0, 0);
                    }
                }
                else if (window.Presenter.Kind == AppWindowPresenterKind.FullScreen)
                {
                    window.AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);

                    this.Margin = new Thickness(0);
                }
            });
        }

        private async void PlayerController_ContentStateChanged(object sender, ContentStateChangedEventArgs e)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                m_viewModel.ContentState = e.NewState;
            });
        }

        private async void PlayerController_PauseStateChanged(object sender, PauseStateChangedEventArgs e)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                m_viewModel.IsPaused = e.NewState.IsPaused;
            });
        }

        private async void Player_ErrorOccurred(object sender, PlayerException e)
        {
            await MediaFailed(e);
        }

        private async void PlayerController_PlayStateChanged(object sender, PlayStateChangedEventArgs e)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                m_viewModel.PlayState = e.NewState;
            });
            if (e.NewState.IsPlaying)
            {
                await MediaOpened();
            }
            if (e.NewState.IsStopped)
            {
                MediaStopped();
            }
        }

        private void MediaStopped()
        {
        }

        private async Task MediaFailed(PlayerException exception)
        {
            await DispatcherQueue.RunAsync(DispatcherQueuePriority.Normal, async () =>
            {
                logger.Log("直播加载失败", LogType.Error, new Exception(exception.Description));
                await NotificationShowExtensions.ShowMessageDialog($"啊，直播加载失败了\r\n错误信息:{exception.Description}\r\n请尝试在直播设置中打开/关闭硬解试试", "播放失败");
            });
        }

        private async Task MediaOpened()
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                //保持屏幕常亮
                dispRequest.RequestActive();
                SetMediaInfo();
                // 重新下发仅音频状态：播放器页面重载后页面内状态会重置
                _ = m_player.SetVideoEnable(!LiveSettingAudioOnly.IsOn);
            });
        }

        private void SetMediaInfo()
        {
            try
            {
                //var str = $"Url: {url}\r\n";
                //str += $"Quality: {m_liveRoomViewModel.CurrentQn.Desc}({m_liveRoomViewModel.CurrentQn.Qn})\r\n";
                //str += $"Video Codec: {interopMSS.CurrentVideoStream.CodecName}\r\nAudio Codec:{interopMSS.AudioStreams[0].CodecName}\r\n";
                //str += $"Resolution: {interopMSS.CurrentVideoStream.PixelWidth} x {interopMSS.CurrentVideoStream.PixelHeight}\r\n";
                //str += $"Video Bitrate: {interopMSS.CurrentVideoStream.Bitrate / 1024} Kbps\r\n";
                //str += $"Audio Bitrate: {interopMSS.AudioStreams[0].Bitrate / 1024} Kbps\r\n";
                //str += $"Decoder Engine: {interopMSS.CurrentVideoStream.DecoderEngine.ToString()}";
                //txtInfo.Text = str;
            }
            catch (Exception)
            {
                txtInfo.Text = "Url";
            }
        }

        #endregion

        #region Slider
        private void LiveRoomViewModelChangedPlayUrl(object sender, EventArgs e)
        {
            changePlayUrlFlag = true;
            InitSliderQuality();
            InitSliderLine();
            changePlayUrlFlag = false;
        }

        private void InitSliderQuality()
        {
            if (m_liveRoomViewModel.Qualites.IndexOf(m_liveRoomViewModel.CurrentQn) == -1)
            {
                return; // 空值检查
            }

            MinQuality.Text = m_liveRoomViewModel.Qualites[0].Desc;
            MaxQuality.Text = m_liveRoomViewModel.Qualites[m_liveRoomViewModel.Qualites.Count - 1].Desc;

            BottomBtnQuality.IsEnabled = m_liveRoomViewModel.Qualites.Count > 1;
            BottomBtnQuality.Content = m_liveRoomViewModel.CurrentQn.Desc;
            SliderQuality.Maximum = m_liveRoomViewModel.Qualites.Count - 1;
            SliderQuality.Value = m_liveRoomViewModel.Qualites.IndexOf(m_liveRoomViewModel.CurrentQn);
            m_liveQualitySliderTooltipConverter.Qualites = m_liveRoomViewModel.Qualites;
            SliderQuality.ThumbToolTipValueConverter = m_liveQualitySliderTooltipConverter;
        }

        private async void SliderQuality_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (changePlayUrlFlag)
            {
                return;
            }

            var item = m_liveRoomViewModel.Qualites[(int)SliderQuality.Value];
            SettingService.SetValue(SettingConstants.Live.DEFAULT_QUALITY, item.Qn);
            await m_liveRoomViewModel.GetPlayUrls(m_liveRoomViewModel.RoomID, item.Qn);
            BottomBtnQuality.Content = item.Desc;
        }

        private void InitSliderLine()
        {
            m_realPlayInfo.PlayUrls.HlsUrls = m_liveRoomViewModel.HlsUrls;
            m_realPlayInfo.PlayUrls.FlvUrls = m_liveRoomViewModel.FlvUrls;
            basePlayUrls = m_liveRoomViewModel.HlsUrls ?? m_liveRoomViewModel.FlvUrls;

            BottomBtnLine.IsEnabled = basePlayUrls.Count > 1;

            MinLine.Text = basePlayUrls[0].Name;
            MaxLine.Text = basePlayUrls[basePlayUrls.Count - 1].Name;
            SliderLine.Maximum = basePlayUrls.Count - 1;
            m_liveLineSliderTooltipConverter.Lines = basePlayUrls;
            SliderLine.ThumbToolTipValueConverter = m_liveLineSliderTooltipConverter;

            var flag = false;
            for (var i = 0; i < basePlayUrls.Count; i++)
            {
                var domain = new Uri(basePlayUrls[i].Url).Host;

                if (domain.Contains(m_viewModel.LivePlayUrlSource) && !flag)
                {
                    BottomBtnLine.Content = basePlayUrls[i].Name;
                    SliderLine.Value = i + 1; // 强制触发 SliderLine_ValueChanged 事件
                    SliderLine.Value = i;

                    flag = true;
                }
            }
            if (!flag)
            {
                BottomBtnLine.Content = basePlayUrls[0].Name;
                SliderLine.Value = 0 + 1;
                SliderLine.Value = 0;
            }
        }

        private async void SliderLine_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            BottomBtnLine.Content = basePlayUrls[(int)SliderLine.Value].Name;

            m_playerConfig.SelectedRouteLine = (int)SliderLine.Value;
            await LoadPlayer();
        }

        private async Task StopPlay()
        {
            await m_playerController.PlayState.Stop();
            m_liveRoomViewModel?.Dispose();
            //取消屏幕常亮
            if (dispRequest != null)
            {
                dispRequest = null;
            }
            m_liveRoomViewModel = null;
            SetFullScreen(false);
            MiniWidnows(false);
        }
        #endregion

        string roomid;

        private void PreLoadSetting()
        {
            //硬解视频
            LiveSettingHardwareDecode.IsOn =
                SettingService.GetValue<bool>(SettingConstants.Live.HARDWARE_DECODING, true);
            m_playerConfig.EnableHw = LiveSettingHardwareDecode.IsOn;
            LiveSettingHardwareDecode.Toggled += async (e, args) =>
            {
                SettingService.SetValue<bool>(SettingConstants.Live.HARDWARE_DECODING,
                    LiveSettingHardwareDecode.IsOn);
                m_playerConfig.EnableHw = LiveSettingHardwareDecode.IsOn;
                await LoadPlayer();
            };
            // 播放器优先模式
            m_viewModel.LivePlayerMode = (LivePlayerMode)SettingService.GetValue(
                        SettingConstants.Player.DEFAULT_LIVE_PLAYER_MODE,
                        (int)DefaultPlayerModeOptions.DEFAULT_LIVE_PLAYER_MODE);
            m_playerConfig.PlayMode = m_viewModel.LivePlayerMode;

            // 播放前是否预拉取完整音频（会增加加载时间）
            m_playerConfig.PreloadFullAudioBeforePlay = SettingService.GetValue<bool>(SettingConstants.Player.PRELOAD_FULL_AUDIO_BEFORE_PLAY, SettingConstants.Player.DEFAULT_PRELOAD_FULL_AUDIO_BEFORE_PLAY);

            // 播放器类型
            m_playerConfig.PlayerType = (RealPlayerType)SettingService.GetValue(
                SettingConstants.Player.LIVE_PLAYER_TYPE,
                (int)LivePlayerTypeOptions.DEFAULT_LIVE_PLAYER_MODE);
            m_viewModel.RealPlayerType = m_playerConfig.PlayerType;
            m_realPlayInfo.PreferredPlayerType = m_playerConfig.PlayerType;
            m_realPlayInfo.FallbackPlayerTypes = BuildLiveFallbackChain(m_playerConfig.PlayerType);

            // 直播流默认源
            m_viewModel.LivePlayUrlSource = SettingService.GetValue(
                SettingConstants.Live.DEFAULT_LIVE_PLAY_URL_SOURCE,
                DefaultPlayUrlSourceOptions.DEFAULT_PLAY_URL_SOURCE);

            // 低延迟模式
            LowDelayMode.IsOn = SettingService.GetValue<bool>(SettingConstants.Live.LOW_DELAY_MODE, SettingConstants.Live.DEFAULT_LOW_DELAY_MODE);

            // 仅播放音频（直播为复用流，仅隐藏画面）
            LiveSettingAudioOnly.IsOn = SettingService.GetValue<bool>(
                SettingConstants.Live.LIVE_AUDIO_ONLY, SettingConstants.Live.DEFAULT_LIVE_AUDIO_ONLY);
            m_realPlayInfo.AudioOnly = LiveSettingAudioOnly.IsOn;
            LiveSettingAudioOnly.Toggled += async (e, args) =>
            {
                SettingService.SetValue<bool>(SettingConstants.Live.LIVE_AUDIO_ONLY, LiveSettingAudioOnly.IsOn);
                m_realPlayInfo.AudioOnly = LiveSettingAudioOnly.IsOn;
                await m_player.SetVideoEnable(!LiveSettingAudioOnly.IsOn);
            };
        }

        private static List<RealPlayerType> BuildLiveFallbackChain(RealPlayerType preferred)
        {
            var defaultChain = new List<RealPlayerType>
            {
                RealPlayerType.ShakaPlayer,
                RealPlayerType.Mpegts,
                RealPlayerType.FFmpegInterop,
            };

            var chain = new List<RealPlayerType> { preferred };
            chain.AddRange(defaultChain.Where(x => x != preferred));
            return chain.Distinct().ToList();
        }

        private void LoadSetting()
        {
            //音量
            var volume = SettingService.GetValue(SettingConstants.Player.PLAYER_VOLUME, SettingConstants.Player.DEFAULT_PLAYER_VOLUME);
            m_player.Volume = volume;
            SliderVolume.Value = volume;
            var lockPlayerVolume = SettingService.GetValue(SettingConstants.Player.LOCK_PLAYER_VOLUME, SettingConstants.Player.DEFAULT_LOCK_PLAYER_VOLUME);
            SliderVolume.ValueChanged += (e, args) =>
            {
                m_player.Volume = SliderVolume.Value;
                if (!lockPlayerVolume)
                    SettingService.SetValue(SettingConstants.Player.PLAYER_VOLUME, SliderVolume.Value);
            };
            //亮度
            lockBrightness = SettingService.GetValue(SettingConstants.Player.LOCK_PLAYER_BRIGHTNESS, SettingConstants.Player.DEFAULT_LOCK_PLAYER_BRIGHTNESS);
            _brightness = SettingService.GetValue<double>(SettingConstants.Player.PLAYER_BRIGHTNESS, SettingConstants.Player.DEFAULT_PLAYER_BRIGHTNESS);
            BrightnessShield.Opacity = _brightness;

            //弹幕顶部距离
            var marginTop = SettingService.GetValue<double>(SettingConstants.VideoDanmaku.TOP_MARGIN, 0);
            m_danmakuController.SetTopMargin(marginTop);
            DanmuTopMargin.Value = marginTop;
            DanmuTopMargin.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<double>(SettingConstants.VideoDanmaku.TOP_MARGIN, DanmuTopMargin.Value);
                m_danmakuController.SetTopMargin(DanmuTopMargin.Value);
            });
            //弹幕大小
            m_danmakuController.SetFontZoom(SettingService.GetValue<double>(SettingConstants.Live.FONT_ZOOM, 1));
            DanmuSettingFontZoom.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                if (isMini) return;
                SettingService.SetValue<double>(SettingConstants.Live.FONT_ZOOM, DanmuSettingFontZoom.Value);
                m_danmakuController.SetFontZoom(DanmuSettingFontZoom.Value);
            });
            //弹幕速度
            m_danmakuController.SetSpeed(SettingService.GetValue<int>(SettingConstants.Live.SPEED, 10));
            DanmuSettingSpeed.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                if (isMini) return;
                SettingService.SetValue<int>(SettingConstants.Live.SPEED, (int)DanmuSettingSpeed.Value);
                m_danmakuController.SetSpeed((int)DanmuSettingSpeed.Value);
            });
            //弹幕透明度
            m_danmakuController.SetOpacity(SettingService.GetValue<double>(SettingConstants.Live.OPACITY, 1.0));
            DanmuSettingOpacity.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<double>(SettingConstants.Live.OPACITY, DanmuSettingOpacity.Value);
                m_danmakuController.SetOpacity(DanmuSettingOpacity.Value);
            });
            //弹幕加粗
            m_danmakuController.SetBold(SettingService.GetValue<bool>(SettingConstants.Live.BOLD, false));
            DanmuSettingBold.Toggled += new RoutedEventHandler((e, args) =>
            {
                SettingService.SetValue<bool>(SettingConstants.Live.BOLD, DanmuSettingBold.IsOn);
                m_danmakuController.SetBold(DanmuSettingBold.IsOn);
            });
            //弹幕样式
            m_danmakuController.SetBolderStyle(SettingService.GetValue<int>(SettingConstants.Live.BORDER_STYLE, 2));
            DanmuSettingStyle.SelectionChanged += new SelectionChangedEventHandler((e, args) =>
            {
                if (DanmuSettingStyle.SelectedIndex != -1)
                {
                    SettingService.SetValue<int>(SettingConstants.Live.BORDER_STYLE, DanmuSettingStyle.SelectedIndex);
                }
            });

            //弹幕显示区域
            m_danmakuController.SetArea(SettingService.GetValue<double>(SettingConstants.Live.AREA, 1));
            DanmuSettingArea.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                SettingService.SetValue<double>(SettingConstants.Live.AREA, DanmuSettingArea.Value);
                m_danmakuController.SetArea(DanmuSettingArea.Value);
            });

            //弹幕开关
            if (SettingService.GetValue<Visibility>(SettingConstants.Live.SHOW, Visibility.Visible) == Visibility.Visible)
            {
                m_danmakuController.Show();
            }
            else
            {
                m_danmakuController.Hide();
            }
            //弹幕延迟
            //LiveSettingDelay.Value = SettingService.GetValue<int>(SettingConstants.Live.DELAY, 20);
            //liveRoomVM.SetDelay(LiveSettingDelay.Value.ToInt32());
            //LiveSettingDelay.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            //{
            //    SettingService.SetValue(SettingConstants.Live.DELAY, LiveSettingDelay.Value);
            //    liveRoomVM.SetDelay(LiveSettingDelay.Value.ToInt32());
            //});

            //弹幕字体
            var fontFamily =
                SettingService.GetValue<string>(SettingConstants.Live.DANMAKU_FONT_FAMILY, string.Empty);
            m_danmakuController.SetFont(fontFamily);
            DanmuSettingFont.Text = fontFamily;
            DanmuSettingFont.QuerySubmitted += (e, args) =>
            {
                m_danmakuController.SetFont(DanmuSettingFont.Text);
                SettingService.SetValue(SettingConstants.Live.DANMAKU_FONT_FAMILY, DanmuSettingFont.Text);
            };

            //互动清理数量
            LiveSettingCount.Value = SettingService.GetValue<int>(SettingConstants.Live.DANMU_CLEAN_COUNT, 200);
            m_liveRoomViewModel.CleanCount = LiveSettingCount.Value.ToInt32();
            LiveSettingCount.ValueChanged += new RangeBaseValueChangedEventHandler((e, args) =>
            {
                SettingService.SetValue(SettingConstants.Live.DANMU_CLEAN_COUNT, LiveSettingCount.Value);
                m_liveRoomViewModel.CleanCount = LiveSettingCount.Value.ToInt32();
            });

            //自动打开宝箱
            LiveSettingAutoOpenBox.IsOn = SettingService.GetValue<bool>(SettingConstants.Live.AUTO_OPEN_BOX, true);
            m_liveRoomViewModel.AutoReceiveFreeSilver = LiveSettingAutoOpenBox.IsOn;
            LiveSettingAutoOpenBox.Toggled += new RoutedEventHandler((e, args) =>
            {
                m_liveRoomViewModel.AutoReceiveFreeSilver = LiveSettingAutoOpenBox.IsOn;
                SettingService.SetValue<bool>(SettingConstants.Live.AUTO_OPEN_BOX, LiveSettingAutoOpenBox.IsOn);
            });

            //屏蔽礼物信息
            LiveSettingDotReceiveGiftMsg.IsOn = SettingService.GetValue<bool>(SettingConstants.Live.HIDE_GIFT, false);
            m_liveRoomViewModel.ReceiveGiftMsg = !LiveSettingDotReceiveGiftMsg.IsOn;
            LiveSettingDotReceiveGiftMsg.Toggled += new RoutedEventHandler((e, args) =>
            {
                m_liveRoomViewModel.ReceiveGiftMsg = !LiveSettingDotReceiveGiftMsg.IsOn;
                if (LiveSettingAutoOpenBox.IsOn)
                {
                    m_liveRoomViewModel.ShowGiftMessage = false;
                }
                SettingService.SetValue<bool>(SettingConstants.Live.HIDE_GIFT, LiveSettingDotReceiveGiftMsg.IsOn);
            });

            //屏蔽进场信息
            LiveSettingDotReceiveWelcomeMsg.IsOn = SettingService.GetValue<bool>(SettingConstants.Live.HIDE_WELCOME, false);
            m_liveRoomViewModel.ReceiveWelcomeMsg = !LiveSettingDotReceiveWelcomeMsg.IsOn;
            LiveSettingDotReceiveWelcomeMsg.Toggled += new RoutedEventHandler((e, args) =>
            {
                m_liveRoomViewModel.ReceiveWelcomeMsg = !LiveSettingDotReceiveWelcomeMsg.IsOn;
                SettingService.SetValue<bool>(SettingConstants.Live.HIDE_WELCOME, LiveSettingDotReceiveWelcomeMsg.IsOn);
            });

            //屏蔽抽奖信息
            LiveSettingDotReceiveLotteryMsg.IsOn = SettingService.GetValue<bool>(SettingConstants.Live.HIDE_LOTTERY, false);
            m_liveRoomViewModel.ReceiveLotteryMsg = !LiveSettingDotReceiveLotteryMsg.IsOn;
            LiveSettingDotReceiveLotteryMsg.Toggled += new RoutedEventHandler((e, args) =>
            {
                m_liveRoomViewModel.ReceiveLotteryMsg = !LiveSettingDotReceiveLotteryMsg.IsOn;
                SettingService.SetValue<bool>(SettingConstants.Live.HIDE_LOTTERY, LiveSettingDotReceiveLotteryMsg.IsOn);
            });

            //屏蔽抽奖弹幕关键字
            LiveSettingDotShowLotteryDanmu.IsOn = SettingService.GetValue<bool>(SettingConstants.Live.HIDE_LOTTERY_DANMU, false);
            m_liveRoomViewModel.ShowLotteryDanmu = !LiveSettingDotShowLotteryDanmu.IsOn;
            LiveSettingDotShowLotteryDanmu.Toggled += new RoutedEventHandler((e, args) =>
            {
                m_liveRoomViewModel.ShowLotteryDanmu = !LiveSettingDotShowLotteryDanmu.IsOn;
                SettingService.SetValue<bool>(SettingConstants.Live.HIDE_LOTTERY_DANMU, LiveSettingDotShowLotteryDanmu.IsOn);
            });

            // 显示底部礼物栏
            m_viewModel.ShowBottomGiftBar = SettingService.GetValue(SettingConstants.Live.SHOW_BOTTOM_GIFT_BAR,
                SettingConstants.Live.DEFAULT_SHOW_BOTTOM_GIFT_BAR);
        }

        public void ChangeTitle(string title)
        {
            if (this.Parent is Frame frame)
            {
                if (frame.Parent is TabViewItem tabViewItem)
                {
                    tabViewItem.Header = title;
                }
            }
            else
            {
                MessageCenter.ChangeTitle(this, title);
            }
        }

        private async Task LoadPlayer()
        {
            try
            {
                await m_playerController.PlayState.Stop();
                await m_playerController.PlayState.Load();
            }
            catch (Exception ex)
            {
                logger.Log("播放失败", LogType.Error, ex);
                NotificationShowExtensions.ShowMessageToast("播放失败" + ex.Message);
                await m_playerController.PlayState.Stop();
            }
        }

        private async void BottomBtnPause_Click(object sender, RoutedEventArgs e)
        {
            await m_playerController.PauseState.Pause();
        }

        private async void BottomBtnPlay_Click(object sender, RoutedEventArgs e)
        {
            await m_playerController.PauseState.Resume();
        }

        private void BottomBtnFullWindows_Click(object sender, RoutedEventArgs e)
        {
            SetFullWindow(true);
        }

        private void BottomBtnExitFullWindows_Click(object sender, RoutedEventArgs e)
        {
            SetFullWindow(false);
        }

        private void BottomBtnFull_Click(object sender, RoutedEventArgs e)
        {
            SetFullScreen(true);
        }

        private void BottomBtnExitFull_Click(object sender, RoutedEventArgs e)
        {
            SetFullScreen(false);
        }

        private async void SetFullWindow(bool e)
        {
            if (e)
            {
                await m_playerController.ContentState.FullWindow();
                BottomBtnSendDanmakuWide.Visibility = Visibility.Visible;
                BottomBtnGiftRow.Visibility = Visibility.Collapsed;
            }
            else
            {
                await m_playerController.ContentState.CancelFullWindow();
                BottomBtnGiftRow.Visibility = Visibility.Visible;
                BottomBtnSendDanmakuWide.Visibility = Visibility.Collapsed;
            }
        }

        private async void SetFullScreen(bool e)
        {
            m_danmakuController.SetFullscreen(e);
            if (e)
            {
                await m_playerController.ScreenState.Fullscreen();
                BottomBtnSendDanmakuWide.Visibility = Visibility.Visible;
                BottomBtnGiftRow.Visibility = Visibility.Collapsed;
            }
            else
            {
                await m_playerController.ScreenState.CancelFullscreen();
                BottomBtnGiftRow.Visibility = Visibility.Visible;
                BottomBtnSendDanmakuWide.Visibility = Visibility.Collapsed;
            }
        }

        private async void BottomBtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            LiveRoomViewModelSetManualPlayUrl(this, "");
            await m_liveRoomViewModel.LoadLiveRoomDetail(roomid);
        }

        private async void btnSendGift_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: LiveGiftItem giftInfo })
            {
                await m_liveRoomViewModel.SendGift(giftInfo);
                await m_liveRoomViewModel.GetEmoticons(); // 送礼物有可能解锁权限,刷新表情包
            }
        }

        private async void btnSendBagGift_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: LiveGiftItem giftInfo })
            {
                await m_liveRoomViewModel.SendBagGift(giftInfo);
                await m_liveRoomViewModel.GetEmoticons(); // 送礼物有可能解锁权限,刷新表情包
            }
        }

        private async void TopBtnScreenshot_Click(object sender, RoutedEventArgs e)
        {
            await CaptureVideo();
        }

        public async void Pause()
        {
            await m_playerController.PauseState.Pause();
        }

        public async void Play()
        {
            await m_playerController.PauseState.Resume();
        }

        public async void AddVolume()
        {
            if (SliderVolume.Value + 0.1 > 1)
            {
                SliderVolume.Value = 1;
            }
            else
            {
                SliderVolume.Value += 0.1;
            }

            TxtToolTip.Text = "音量:" + SliderVolume.Value.ToString("P");
            ToolTip.Visibility = Visibility.Visible;
            await Task.Delay(2000);
            ToolTip.Visibility = Visibility.Collapsed;
        }

        public async void MinusVolume()
        {
            if (SliderVolume.Value - 0.1 < 0)
            {
                SliderVolume.Value = 0;
            }
            else
            {
                SliderVolume.Value -= 0.1;
            }
            if (SliderVolume.Value == 0)
            {
                TxtToolTip.Text = "静音";
            }
            else
            {
                TxtToolTip.Text = "音量:" + SliderVolume.Value.ToString("P");
            }
            ToolTip.Visibility = Visibility.Visible;
            await Task.Delay(2000);
            ToolTip.Visibility = Visibility.Collapsed;
        }

        public void CancelFullscreenOrFullWindow()
        {
            if (m_playerController.ScreenState.IsFullscreen)
            {
                SetFullScreen(false);
            }
            else if (m_playerController.ContentState.IsFullWindow)
            {
                SetFullWindow(false);
            }
        }

        Task IPlayPage.CaptureVideo()
        {
            return CaptureVideo();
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

        public void ToggleFullscreen()
        {
            SetFullScreen(!m_playerController.ScreenState.IsFullscreen);
        }

        public void ToggleFullWindow()
        {
            SetFullWindow(!m_playerController.ContentState.IsFullWindow);
        }

        public void ToggleMiniWindows()
        {
            MiniWidnows(BottomBtnMiniWindows.Visibility == Visibility.Visible);
        }

        public void ToggleSubtitle()
        {

        }

        /// <summary>
        /// 隐藏光标.
        /// </summary>
        public void HideCursor()
        {
            ProtectedCursor?.Dispose();
        }

        /// <summary>
        /// 显示光标.
        /// </summary>
        public void ShowCursor()
            => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);

        private async Task CaptureVideo()
        {
            try
            {
                if (!m_viewModel.ShowWebPlayer)
                {
                    // RenderTargetBitmap 在 WinUI3 下不可用（原有实现即如此），保持未实现
                    throw new NotImplementedException();
                }

                // 先截图再落盘：目录不可用时也能保证拿到图像，保存交给 ScreenshotHelper 兜底
                var imageData = await m_player.WebPlayer.CaptureVideo();
                if (imageData == null || imageData.Length == 0)
                {
                    throw new Exception("截图数据为空");
                }

                var fileName = DateTime.Now.ToString("yyyyMMddHHmmss") + ".jpg";
                var savedPath = await ScreenshotHelper.SaveScreenshotAsync(fileName, imageData);
                logger.Info($"直播截图已保存: {savedPath}");
                NotificationShowExtensions.ShowMessageToast($"截图已保存: {savedPath}");
            }
            catch (Exception ex)
            {
                logger.Error("截图失败", ex);
                NotificationShowExtensions.ShowMessageToast($"截图失败: {ex.Message}");
            }
        }

        private void TopBtnCloseDanmaku_Click(object sender, RoutedEventArgs e)
        {
            m_danmakuController.Hide();
            SettingService.SetValue<Visibility>(SettingConstants.Live.SHOW, Visibility.Collapsed);
        }

        private void TopBtnOpenDanmaku_Click(object sender, RoutedEventArgs e)
        {
            m_danmakuController.Show();
            SettingService.SetValue<Visibility>(SettingConstants.Live.SHOW, Visibility.Visible);
        }

        private async void BtnOpenBox_Click(object sender, RoutedEventArgs e)
        {
            await m_liveRoomViewModel.GetFreeSilver();
        }

        private void BtnOpenUser_Click(object sender, RoutedEventArgs e)
        {
            if (m_liveRoomViewModel.LiveInfo == null)
            {
                return;
            }
            MessageCenter.NavigateToPage(this, new NavigationInfo()
            {
                icon = Symbol.Account,
                title = "用户信息",
                page = typeof(UserInfoPage),
                parameters = m_liveRoomViewModel.LiveInfo.RoomInfo.Uid
            });
        }

        private void BtnOpenDanmuSpace_Click(object sender, RoutedEventArgs e)
        {
            var uid = ((sender as HyperlinkButton).DataContext as DanmuMsgModel).Uid;
            if (uid == null || uid.Length == 0)
            {
                return;
            }
            MessageCenter.NavigateToPage(this, new NavigationInfo()
            {
                icon = Symbol.Account,
                title = "用户信息",
                page = typeof(UserInfoPage),
                parameters = uid
            });
        }

        private async void DanmuText_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            if (string.IsNullOrEmpty(m_viewModel.DanmakuInput))
            {
                NotificationShowExtensions.ShowMessageToast("弹幕内容不能为空");
                return;
            }
            var result = await m_liveRoomViewModel.SendDanmu(m_viewModel.DanmakuInput);
            if (result) m_viewModel.DanmakuInput = "";

            await m_liveRoomViewModel.GetEmoticons(); // 长期不看的观众即使在粉丝团也无法发表情, 此时发弹幕即可解锁
        }

        private async void BtnAttention_Click(object sender, RoutedEventArgs e)
        {
            if (m_liveRoomViewModel.LiveInfo != null)
            {
                var result = await new VideoDetailPageViewModel().AttentionUP(m_liveRoomViewModel.LiveInfo.RoomInfo.Uid.ToString(), 1);
                if (result)
                {
                    m_liveRoomViewModel.Attention = true;
                }
            }

        }

        private async void BtnCacnelAttention_Click(object sender, RoutedEventArgs e)
        {
            if (m_liveRoomViewModel.LiveInfo != null)
            {
                var result = await new VideoDetailPageViewModel().AttentionUP(m_liveRoomViewModel.LiveInfo.RoomInfo.Uid.ToString(), 2);
                if (result)
                {
                    m_liveRoomViewModel.Attention = false;
                }
            }
        }

        private async void pivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (pivot.SelectedIndex == 3 && m_liveRoomViewModel.Guards.Count == 0)
            {
                await m_liveRoomViewModel.GetGuardList();
            }
        }

        private void list_Guard_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as LiveGuardRankItem;
            MessageCenter.NavigateToPage(this, new NavigationInfo()
            {
                icon = Symbol.Account,
                title = item.Username,
                page = typeof(UserInfoPage),
                parameters = item.Uid
            });
        }

        private async void cb_Rank_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cb_Rank.SelectedItem == null)
            {
                return;
            }
            m_liveRoomViewModel.EmitSelectRankUpdate();
            var data = cb_Rank.SelectedItem as LiveRoomRankViewModel;
            if (!data.Loading && data.Items.Count == 0)
            {

                await data.LoadData();
            }
        }

        private void ListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as LiveRoomRankItemModel;
            MessageCenter.NavigateToPage(this, new NavigationInfo()
            {
                icon = Symbol.Account,
                title = item.Uname,
                page = typeof(UserInfoPage),
                parameters = item.Uid
            });
        }

        private async void BtnSendAnchorLotteryDanmu_Click(object sender, RoutedEventArgs e)
        {
            if (!await m_liveRoomViewModel.JoinAnchorLottery()) return;
            FlyoutLottery.Hide();

            var msg = "";
            msg += "弹幕发送成功";

            if (m_liveRoomViewModel.LotteryViewModel.AnchorLotteryInfo.RequireText.Contains("关注主播") && !m_liveRoomViewModel.Attention)
            {
                // 参与天选会自动关注, 无须手动关注
                m_liveRoomViewModel.Attention = true;
                msg += ", 关注主播成功";
            }

            NotificationShowExtensions.ShowMessageToast(msg);
        }

        private async void BtnSendRedPocketLotteryDanmu_Click(object sender, RoutedEventArgs e)
        {
            if (!await m_liveRoomViewModel.JoinRedPocketLottery()) return;
            FlyoutRedPocketLottery.Hide();

            var msg = "";
            msg += "弹幕发送成功";
            if (!m_liveRoomViewModel.Attention)
            {
                // 参与红包会自动关注, 无须手动关注
                m_liveRoomViewModel.Attention = true;
                msg += ", 关注主播成功";
            }

            NotificationShowExtensions.ShowMessageToast(msg);
        }

        private void BottomBtnMiniWindows_Click(object sender, RoutedEventArgs e)
        {
            MiniWidnows(true);

        }

        private void BottomBtnExitMiniWindows_Click(object sender, RoutedEventArgs e)
        {
            MiniWidnows(false);
        }
        bool isMini = false;
        private async void MiniWidnows(bool mini)
        {
            if (mini)
            {
                throw new NotImplementedException();
            }
            // isMini = mini;
            // ApplicationView view = ApplicationView.GetForCurrentView();
            // if (mini)
            // {
            //     BottomBtnFullWindows_Click(this, null);
            //     StandardControl.Visibility = Visibility.Collapsed;
            //     MiniControl.Visibility = Visibility.Visible;

            //     if (ApplicationView.GetForCurrentView().IsViewModeSupported(ApplicationViewMode.CompactOverlay))
            //     {
            //         //隐藏标题栏
            //         this.Margin = new Thickness(0, -40, 0, 0);
            //         await ApplicationView.GetForCurrentView().TryEnterViewModeAsync(ApplicationViewMode.CompactOverlay);

            //         m_danmakuController.SetFontZoom(0.5);
            //         m_danmakuController.SetSpeed(6);
            //         m_danmakuController.Clear();
            //     }
            // }
            // else
            // {
            //     BottomBtnExitFullWindows_Click(this, null);
            //     this.Margin = new Thickness(0, 0, 0, 0);
            //     StandardControl.Visibility = Visibility.Visible;
            //     MiniControl.Visibility = Visibility.Collapsed;
            //     await ApplicationView.GetForCurrentView().TryEnterViewModeAsync(ApplicationViewMode.Default);
            //     m_danmakuController.SetFontZoom(SettingService.GetValue<double>(SettingConstants.VideoDanmaku.FONT_ZOOM, 1));
            //     m_danmakuController.SetSpeed(SettingService.GetValue<int>(SettingConstants.VideoDanmaku.SPEED, 10));
            //     m_danmakuController.Clear();
            //     if (SettingService.GetValue<Visibility>(SettingConstants.VideoDanmaku.SHOW, Visibility.Visible) == Visibility.Visible)
            //     {
            //         m_danmakuController.Show();
            //     }
            //     else
            //     {
            //         m_danmakuController.Hide();
            //     }
            // }
            // MessageCenter.SetMiniWindow(mini);
        }

        private void btnRemoveShieldWord_Click(object sender, RoutedEventArgs e)
        {
            var word = (sender as HyperlinkButton).DataContext as string;
            DelShieldWord(word);
        }

        private void btnAddShieldWord_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(DanmuSettingTxtWord.Text))
            {
                NotificationShowExtensions.ShowMessageToast("关键字不能为空");
                return;
            }
            AddShieldWord(DanmuSettingTxtWord.Text);

            DanmuSettingTxtWord.Text = "";
        }

        private void AddShieldWord(string word)
        {
            if (!m_liveSettingsControlViewModel.LiveShieldWords.Contains(word))
            {
                m_liveSettingsControlViewModel.LiveShieldWords.Add(word);
                SettingService.SetValue(SettingConstants.Live.SHIELD_WORD, m_liveSettingsControlViewModel.LiveShieldWords);
            }
        }

        private void DelShieldWord(string word)
        {
            m_liveSettingsControlViewModel.LiveShieldWords.Remove(word);
            SettingService.SetValue(SettingConstants.Live.SHIELD_WORD, m_liveSettingsControlViewModel.LiveShieldWords);
        }

        #region 播放器手势
        int showControlsFlag = 0;
        bool pointer_in_player = false;

        private void Grid_Tapped(object sender, TappedRoutedEventArgs e)
        {
            ShowControl(control.Visibility == Visibility.Collapsed);

        }
        bool runing = false;
        private async void ShowControl(bool show)
        {
            if (runing) return;
            runing = true;
            if (show)
            {
                showControlsFlag = 0;
                control.Visibility = Visibility.Visible;
                await control.FadeInAsync(280);

            }
            else
            {
                if (pointer_in_player)
                {
                    HideCursor();
                }
                await control.FadeOutAsync(280);
                control.Visibility = Visibility.Collapsed;
            }
            runing = false;
        }
        private void Grid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (!m_playerController.ScreenState.IsFullscreen)
            {
                BottomBtnFull_Click(sender, null);
            }
            else
            {
                BottomBtnExitFull_Click(sender, null);
            }
        }
        private void Grid_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            pointer_in_player = true;
        }

        private void Grid_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            pointer_in_player = false;
            ShowCursor();
        }

        private void Grid_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            ShowCursor();

        }

        bool ManipulatingBrightness = false;
        private void Grid_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            e.Handled = true;
            //progress.Visibility = Visibility.Visible;
            if (ManipulatingBrightness)
                HandleSlideBrightnessDelta(e.Delta.Translation.Y);
            else
                HandleSlideVolumeDelta(e.Delta.Translation.Y);
        }

        private void HandleSlideVolumeDelta(double delta)
        {
            var volume = 1d;
            if (delta > 0)
            {
                var dd = delta / (this.ActualHeight * 0.8);
                volume = m_player.Volume;
                volume = volume - dd;
                if (volume < 0) volume = 0;
                SliderVolume.Value = volume;
            }
            else
            {
                var dd = Math.Abs(delta) / (this.ActualHeight * 0.8);
                volume = m_player.Volume;
                volume = volume + dd;
                if (volume > 1) volume = 1;
                SliderVolume.Value = volume;
            }
            TxtToolTip.Text = "音量:" + volume.ToString("P");
        }

        private void HandleSlideBrightnessDelta(double delta)
        {
            double dd = Math.Abs(delta) / (this.ActualHeight * 0.8);
            if (delta > 0)
            {
                Brightness = Math.Min(Brightness + dd, 1);
            }
            else
            {
                Brightness = Math.Max(Brightness - dd, 0);
            }
            TxtToolTip.Text = "亮度:" + Math.Abs(Brightness - 1).ToString("P");
        }

        private void Grid_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            e.Handled = true;
            TxtToolTip.Text = "";
            ToolTip.Visibility = Visibility.Visible;

            if (e.Position.X < this.ActualWidth / 2)
                ManipulatingBrightness = true;
            else
                ManipulatingBrightness = false;

        }

        private bool lockBrightness = true;
        double _brightness;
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

        private void Grid_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            e.Handled = true;
            ToolTip.Visibility = Visibility.Collapsed;
        }
        #endregion

        private void DataTransferManager_DataRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            DataRequest request = args.Request;
            request.Data.Properties.Title = m_liveRoomViewModel.LiveInfo.RoomInfo.Title;
            request.Data.SetWebLink(new Uri("https://live.bilibili.com/" + m_liveRoomViewModel.RoomID));
        }

        private void btnShare_Click(object sender, RoutedEventArgs e)
        {
            this.ShowShareUI(DataTransferManager_DataRequested);
        }

        private void btnShareCopy_Click(object sender, RoutedEventArgs e)
        {
            $"{m_liveRoomViewModel.LiveInfo.RoomInfo.Title} - {m_liveRoomViewModel.LiveInfo.AnchorInfo.BaseInfo.Uname}的直播间\r\nhttps://live.bilibili.com/{m_liveRoomViewModel.RoomID}".SetClipboard();
            NotificationShowExtensions.ShowMessageToast("已复制内容到剪切板");
        }

        private void btnShareCopyUrl_Click(object sender, RoutedEventArgs e)
        {
            ("https://live.bilibili.com/" + m_liveRoomViewModel.RoomID).SetClipboard();
            NotificationShowExtensions.ShowMessageToast("已复制链接到剪切板");
        }

        private void Player_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            m_danmakuController.UpdateSize(PlayerView.ActualWidth, PlayerView.ActualHeight);
        }

        private async void PlayerModeComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SettingService.SetValue(SettingConstants.Player.DEFAULT_LIVE_PLAYER_MODE, m_viewModel.LivePlayerMode);
            m_playerConfig.PlayMode = m_viewModel.LivePlayerMode;
            await LoadPlayer();
        }

        private async void PlayUrlSourceComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SettingService.SetValue(SettingConstants.Live.DEFAULT_LIVE_PLAY_URL_SOURCE, m_viewModel.LivePlayUrlSource);
            LiveRoomViewModelChangedPlayUrl(null, null);
            await LoadPlayer();
        }

        private async void btnRefreshPlayUrl_Click(object sender, RoutedEventArgs e)
        {
            var text = LowDelayManualPlayUrlTextBox.Text;
            if (text.Length > 0)
            {
                if (!text.IsUrl())
                {
                    LowDelayManualPlayUrlTextBox.Text = "";
                    NotificationShowExtensions.ShowMessageToast("不是正确格式的链接... 🤔 检查一下吧~");
                    return;
                }
                LiveRoomViewModelSetManualPlayUrl(this, text);
            }
            await LoadPlayer();
        }

        private void btnManualPlayUrlCopy_Click(object sender, RoutedEventArgs e)
        {
            if (m_liveRoomViewModel.ManualPlayUrl != null && m_liveRoomViewModel.ManualPlayUrl.Length > 0)
            {
                m_liveRoomViewModel.ManualPlayUrl.SetClipboard();
                NotificationShowExtensions.ShowMessageToast("已复制链接到剪切板");
            }
            else
            {
                NotificationShowExtensions.ShowMessageToast("没存储链接怎么复制... (｀-_ゝ-)");
            }
        }

        private bool IsPlayForward { get; set; } = false;
        private async void btnPlayForward_Click(object sender, RoutedEventArgs e)
        {
            if (IsPlayForward) { return; }
            IsPlayForward = true;
            try
            {
                await m_playerController.SetRate(2.0);
                await Task.Delay(1000);
            }
            finally
            {
                await m_playerController.SetRate(1.0);
                IsPlayForward = false;
            }
        }

        private void BottomBtnSwitchGiftBar_Click(object sender, RoutedEventArgs e)
        {
            m_viewModel.ShowBottomGiftBar = !m_viewModel.ShowBottomGiftBar;
            SettingService.SetValue(SettingConstants.Live.SHOW_BOTTOM_GIFT_BAR, m_viewModel.ShowBottomGiftBar);
        }

        private void LowDelaySwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (!(sender is ToggleSwitch ts)) return;
            if (ts.IsOn)
            {
                LowDelayModeBlock.Visibility = Visibility.Visible;
                SettingService.SetValue(SettingConstants.Live.LOW_DELAY_MODE, true);
            }
            else
            {
                LowDelayModeBlock.Visibility = Visibility.Collapsed;
                SettingService.SetValue(SettingConstants.Live.LOW_DELAY_MODE, false);
            }
            // 这里可以做个重启播放器的功能...就不需要用户手动重启了
        }

        private void ChatList_PointerEntered(object sender, PointerRoutedEventArgs e) => isPointerInChatList = true;

        private void ChatList_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            isPointerInChatList = false;
            chatScrollTimer.Stop();
            chatScrollTimer.Start();
        }

        private void RootGrid_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            isPointerInThisPage = true;
            ChatScrollToBottom();
        }

        private void RootGrid_PointerExited(object sender, PointerRoutedEventArgs e) => isPointerInThisPage = false;

        private async void EmojiButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button) return;
            EmojiFlyout.ShowAt(button);
            if (m_liveRoomViewModel.EmoticonsPackages.Count == 0)
            {
                await m_liveRoomViewModel.GetEmoticons();
            }
        }

        private void Danmu_TextChanged(object sender, AutoSuggestBoxTextChangedEventArgs e)
        {
            if (sender is not AutoSuggestBox obj) return;
            switch (obj.Name)
            {
                case "DanmuText":
                    DanmuTextWide.Text = obj.Text;
                    break;
                case "DanmuTextWide":
                    DanmuText.Text = obj.Text;
                    break;
            }
        }

        private async void EmojiItem_Click(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not LiveRoomEmoticon emoji) return;
            if (!emoji.IsBigSticker)
            {
                DanmuText.Text += emoji.Text;
            }
            else
            {
                await m_liveRoomViewModel.SendDanmu(emoji);
                EmojiFlyout.Hide();
            }
        }

        public void UpdatePivotLayout()
        {
            pivot.UseLayoutRounding = !pivot.UseLayoutRounding;
            pivot.UseLayoutRounding = !pivot.UseLayoutRounding;
        }

        private void WebPlayerToolbarControl_OnExitToolbar(object sender, EventArgs e)
        {
            m_viewModel.ShowWebPlayerToolbar = false;
        }

        private void BtnOpenWebPlayerToolbar_OnClick(object sender, RoutedEventArgs e)
        {
            WebPlayerToolbarControl.SetPlayer(m_player.WebPlayer);
            m_viewModel.ShowWebPlayerToolbar = true;
        }

        private void HyperlinkButtonOpenFlyout_OnClick(object sender, RoutedEventArgs e)
        {
            FlyoutBase.ShowAttachedFlyout((FrameworkElement)sender);
        }
    }
}
