using BiliLite.Controls;
using BiliLite.Controls.Dialogs;
using BiliLite.Converters;
using BiliLite.Extensions;
using BiliLite.Extensions.Notifications;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Comment;
using BiliLite.Models.Common.Video;
using BiliLite.Models.Download;
using BiliLite.Models.Requests.Api;
using BiliLite.Modules;
using BiliLite.Modules.User;
using BiliLite.Player.States.PlayStates;
using BiliLite.Services;
using BiliLite.Services.Interfaces;
using BiliLite.ViewModels.Video;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace BiliLite.Pages
{
    public sealed partial class VideoDetailPage : PlayPage, IRefreshablePage, ISavablePage, IUpdatePivotLayout
    {
        private static readonly ILogger logger = GlobalLogger.FromCurrentType();

        private readonly VideoDetailPageViewModel m_viewModel;
        private readonly DataTransferManager m_dataTransferManager;
        private bool m_closeRequested;
        string avid = "";
        string bvid = "";
        bool is_bvid = false;
        private bool isFirstUgcSeasonVideo = false;
        private VideoListView m_videoListView;
        private readonly WatchLaterViewModel m_watchLaterViewModel;
        private bool m_loadUgcSeasonData = false;
        private readonly Stopwatch m_openToPlayingStopwatch = new Stopwatch();
        private bool m_hasLoggedOpenToPlaying;
        private bool m_hasStartedDeferredDetailLoad;
        // 通过版本号让旧的延后任务在切页/切视频后自动失效，避免串到新视频。
        private int m_deferredDetailLoadVersion;
        // 每个视频仅自动触发一次评论加载，避免重复请求。
        private bool m_hasLoadedCommentForCurrentVideo;
        private readonly Stack<VideoHistoryEntry> m_videoHistory = new Stack<VideoHistoryEntry>();

        public bool CanGoBackInVideo => m_videoHistory.Count > 0;

        private struct VideoHistoryEntry
        {
            public string VideoId;
            public string Title;
        }

        public VideoDetailPage()
        {
            this.InitializeComponent();
            Title = "视频详情";
            this.Loaded += VideoDetailPage_Loaded;
            this.Player = this.player;
            this.player.PlayStateChangedV2 += PlayerControl_PlayStateChangedV2;
            NavigationCacheMode = NavigationCacheMode.Enabled;
            m_viewModel = new VideoDetailPageViewModel();
            m_watchLaterViewModel = App.ServiceProvider.GetRequiredService<WatchLaterViewModel>();
            this.DataContext = m_viewModel;
            m_dataTransferManager = DataTransferManager.GetForCurrentView();
            m_dataTransferManager.DataRequested += DataTransferManager_DataRequested;
            m_viewModel.DefaultRightInfoWidth = new GridLength(SettingService.GetValue<double>(SettingConstants.UI.RIGHT_DETAIL_WIDTH, 320), GridUnitType.Pixel);
            this.RightInfoGridSplitter.IsEnabled = SettingService.GetValue<bool>(SettingConstants.UI.RIGHT_WIDTH_CHANGEABLE, false);
            Unloaded += VideoDetailPage_Unloaded;
        }

        private void VideoDetailPage_Unloaded(object sender, RoutedEventArgs e)
        {
            ResetDeferredDetailLoad();
            Bindings.StopTracking();
        }

        private void VideoDetailPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (!(this.Parent is MyFrame frame)) return;
            frame.ClosedPage -= VideoDetailPage_ClosedPage;
            frame.ClosedPage += VideoDetailPage_ClosedPage;
        }

        private void VideoDetailPage_ClosedPage(object sender, EventArgs e)
        {
            ClosePage();
        }

        private void ClosePage()
        {
            if (m_closeRequested) return;
            m_closeRequested = true;
            ResetDeferredDetailLoad();
            if (m_dataTransferManager != null)
            {
                m_dataTransferManager.DataRequested -= DataTransferManager_DataRequested;
            }
            if (player != null)
            {
                player.PlayStateChangedV2 -= PlayerControl_PlayStateChangedV2;
            }
            if (m_videoListView != null)
            {
                m_videoListView.OnSelectionChanged -= VideoListView_SelectionChanged;
            }
            if (this.Parent is MyFrame frame)
            {
                frame.ClosedPage -= VideoDetailPage_ClosedPage;
            }

            Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    ResetOpenToPlayingWatch();
                    logger.Trace("VideoDetailPage: 释放并重置 ViewModel 状态");
                    if (m_viewModel != null)
                    {
                        m_viewModel.Dispose();
                        m_viewModel.Loaded = false;
                        m_viewModel.Loading = true;
                        m_viewModel.VideoInfo = null;
                    }

                    changedFlag = true;
                    player?.FullScreen(false);
                    player?.MiniWidnows(false);
                    player?.Dispose();
                    logger.Trace("VideoDetailPage: 页面已关闭，事件已注销");
                }
                catch (Exception ex)
                {
                    logger.Error("VideoDetailPage.ClosePage 释放异常", ex);
                }
            });
        }
        public async Task NavigateToVideo(string videoId, string title)
        {
            if (flag) return;
            if (m_viewModel?.VideoInfo != null && !string.IsNullOrEmpty(_id))
            {
                m_videoHistory.Push(new VideoHistoryEntry
                {
                    VideoId = _id,
                    Title = m_viewModel.VideoInfo.Title,
                });
            }
            await InitializeVideo(videoId);
            MessageCenter.ChangeTitle(this, title);
        }

        public async Task GoBackInVideo()
        {
            if (m_videoHistory.Count == 0) return;
            var entry = m_videoHistory.Pop();
            await InitializeVideo(entry.VideoId);
            MessageCenter.ChangeTitle(this, entry.Title);
        }

        public void ClearVideoHistory()
        {
            m_videoHistory.Clear();
        }

        private void DataTransferManager_DataRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            DataRequest request = args.Request;
            request.Data.Properties.Title = m_viewModel.VideoInfo.Title;
            request.Data.SetWebLink(new Uri(m_viewModel.VideoInfo.ShortLink));
        }
        bool flag = false;
        string _id = "";

        protected async override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            if (e.NavigationMode == NavigationMode.New)
            {
                StartOpenToPlayingWatch();
                if (SettingService.GetValue<bool>(SettingConstants.Player.AUTO_FULL_SCREEN, false))
                {
                    player.IsFullScreen = true;
                }
                else
                {
                    player.IsFullWindow =
                        SettingService.GetValue<bool>(SettingConstants.Player.AUTO_FULL_WINDOW, false);
                }

                pivot.SelectedIndex = SettingService.GetValue<int>(SettingConstants.UI.DETAIL_DISPLAY, 0);
                VideoPlaylist videoPlaylist = null;
                try
                {
                    if (e.Parameter is VideoPlaylist) videoPlaylist = e.Parameter as VideoPlaylist;
                    else
                    {
                        videoPlaylist =
                            JsonConvert.DeserializeObject<VideoPlaylist>(JsonConvert.SerializeObject(e.Parameter));
                    }
                }
                catch
                {
                    videoPlaylist = null;
                }

                if (videoPlaylist != null)
                {
                    var videoSections = new List<VideoListSection>();
                    videoSections.Add(new VideoListSection()
                    {
                        Selected = true,
                        Title = videoPlaylist.Title,
                        Items = new List<VideoListItem>(),
                        IsLazyOnlineList = videoPlaylist.IsOnlineMediaList,
                        OnlineListId = videoPlaylist.MediaListId,
                        OnlineListType = videoPlaylist.MediaListType,
                    });
                    foreach (var videoPlaylistItem in videoPlaylist.Playlist)
                    {
                        videoSections.First().Items.Add(new VideoListItem()
                        {
                            Id = videoPlaylistItem.Id,
                            Title = videoPlaylistItem.Title,
                            Author = videoPlaylistItem.Author,
                            Cover = videoPlaylistItem.Cover,
                            IsWatchlaterItem = videoPlaylistItem.IsWatchlaterItem,
                            Duration = videoPlaylistItem.Duration,
                        });
                    }

                    videoSections.First().SelectedItem = videoSections.First().Items.ElementAt(videoPlaylist.Index);
                    m_videoListView = App.ServiceProvider.GetRequiredService<VideoListView>();
                    m_videoListView.LoadData(videoSections);
                    var pivotItem = PlayListTpl.GetElement(new Windows.UI.Xaml.ElementFactoryGetArgs()) as PivotItem;
                    pivotItem.Content = m_videoListView;
                    m_videoListView.OnSelectionChanged += VideoListView_SelectionChanged;

                    pivot.Items.Insert(0, pivotItem);
                    pivot.SelectedIndex = 0;
                    await InitializeVideo(videoSections.First().SelectedItem.Id);
                }
                else
                {
                    var id = e.Parameter.ToString();
                    await InitializeVideo(id);
                }

            }
            else
            {
                Title = m_viewModel?.VideoInfo?.Title ?? "视频详情";
                MessageCenter.ChangeTitle(this, Title);
            }

        }

        private async Task InitializeVideo(string id)
        {
            _id = id;
            if (flag) return;
            flag = true;
            ResetDeferredDetailLoad();
            m_hasLoadedCommentForCurrentVideo = false;
            if (long.TryParse(id, out var aid))
            {
                avid = id;
                is_bvid = false;
            }
            else
            {
                bvid = id;
                is_bvid = true;
            }
            await m_viewModel.LoadVideoDetail(id, is_bvid);
            if (this.VideoCover != null)
            {
                this.VideoCover.Visibility = SettingService.GetValue<bool>(SettingConstants.UI.SHOW_DETAIL_COVER, true) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (SettingService.GetValue<bool>("一键三连提示", true))
            {
                SettingService.SetValue("一键三连提示", false);
                NotificationShowExtensions.ShowMessageToast("右键或长按点赞按钮可以一键三连哦~", 5);
            }
            if (m_viewModel.VideoInfo == null)
            {
                ResetOpenToPlayingWatch();
                flag = false;
                return;
            }

            if (this.Frame is MyFrame frame)
            {
                var pageSaveService = App.ServiceProvider.GetRequiredService<PageSaveService>();
                pageSaveService.UpdatePage(frame.PageId, m_viewModel.VideoInfo.Title, typeof(VideoDetailPage), m_viewModel.VideoInfo.Aid, Symbol.Play);
            }

            avid = m_viewModel.VideoInfo.Aid;
            var desc = m_viewModel.VideoInfo.Desc.ToRichTextBlock(null);

            contentDesc.Content = desc;
            ChangeTitle(m_viewModel.VideoInfo.Title);
            if (!string.IsNullOrEmpty(m_viewModel.VideoInfo.RedirectUrl))
            {
                var result = await MessageCenter.HandelSeasonID(m_viewModel.VideoInfo.RedirectUrl);
                if (!string.IsNullOrEmpty(result))
                {
                    ResetOpenToPlayingWatch();
                    this.Frame.Navigate(typeof(SeasonDetailPage), result);
                    //从栈中移除当前页面的历史
                    this.Frame.BackStack.Remove(this.Frame.BackStack.FirstOrDefault(x => x.SourcePageType == this.GetType()));
                    return;
                }
            }

            InitPlayInfo();
            TryLoadCommentForCurrentVideo();

            flag = false;
        }

        private void InitPlayInfo()
        {
            List<PlayInfo> playInfos = new List<PlayInfo>();
            int i = 0;
            foreach (var item in m_viewModel.VideoInfo.Pages)
            {
                var titlePage = "P" + item.Page;
                playInfos.Add(new PlayInfo()
                {
                    avid = m_viewModel.VideoInfo.Aid,
                    bvid = m_viewModel.VideoInfo.Bvid,
                    cid = item.Cid,
                    duration = item.Duration,
                    is_interaction = m_viewModel.VideoInfo.Interaction != null,
                    order = i,
                    play_mode = VideoPlayType.Video,
                    title = item.Part.StartsWith(titlePage) ? item.Part : titlePage + " " + item.Part,
                    cover = m_viewModel.VideoInfo.Pic,
                    TitlePage = titlePage,
                    TitlePart = item.Part.TrimStart(' '),
                    area = m_viewModel.VideoInfo.Title.ParseArea(m_viewModel.VideoInfo.Owner.Mid),
                });
                i++;
            }
            var index = 0;
            if (m_viewModel.VideoInfo.History != null)
            {
                var history = m_viewModel.VideoInfo.Pages.FirstOrDefault(x => x.Cid.Equals(m_viewModel.VideoInfo.History.Cid));
                if (history != null)
                {
                    SettingService.SetValue<double>(history.Cid, Convert.ToDouble(m_viewModel.VideoInfo.History.Progress));
                    index = m_viewModel.VideoInfo.Pages.IndexOf(history);
                    //player.InitializePlayInfo(playInfos, );
                }
            }
            player.InitializePlayInfo(playInfos, index);
        }

        private void InitUgcSeason(string id)
        {
            m_loadUgcSeasonData = true;
            VideoListSection currentSeasonSection = null;
            VideoListItem currentSeasonItem = null;

            var videoSections = new List<VideoListSection>();
            foreach (var section in m_viewModel.VideoInfo.UgcSeason.Sections)
            {
                var videoSection = new VideoListSection()
                {
                    Id = section.Id,
                    Title = section.Title,
                    Items = new List<VideoListItem>(),
                };
                foreach (var item in section.Episodes)
                {
                    var videoItem = new VideoListItem()
                    {
                        Title = item.Title,
                        Author = item.AuthorDesc,
                        Cover = item.Cover,
                        Id = item.Aid,
                        Duration = TimeSpan.FromSeconds(item.Page.Duration),
                    };
                    if (item.Aid == m_viewModel.VideoInfo.Aid)
                    {
                        currentSeasonSection = videoSection;
                        currentSeasonItem = videoItem;
                    }
                    videoSection.Items.Add(videoItem);
                }
                videoSections.Add(videoSection);
            }

            var firstSection = videoSections.FirstOrDefault();
            if (firstSection != null)
            {
                firstSection.Description = m_viewModel.VideoInfo.UgcSeason.Intro;
                firstSection.Info = NumberToStringConvert.Convert(m_viewModel.VideoInfo.UgcSeason.Stat.View, null) +
                                    "播放";
            }

            if (m_videoListView == null)
            {
                currentSeasonSection.Selected = true;
                currentSeasonSection.SelectedItem = currentSeasonItem;
                m_videoListView = App.ServiceProvider.GetRequiredService<VideoListView>();
                m_videoListView.LoadData(videoSections);
                m_videoListView.OnSelectionChanged += VideoListView_SelectionChanged;
                var pivotItem = PlayListTpl.GetElement(new Windows.UI.Xaml.ElementFactoryGetArgs()) as PivotItem;
                pivotItem.Content = m_videoListView;
                pivot.Items.Insert(0, pivotItem);
            }
            else
            {
                m_videoListView.LoadData(videoSections);
            }
        }

        private async Task CreateQR()
        {
            try
            {
                var qrCodeService = App.ServiceProvider.GetRequiredService<IQrCodeService>();
                var img = await qrCodeService.GenerateQrCode(m_viewModel.VideoInfo.ShortLink);
                imgQR.Source = img;
            }
            catch (Exception ex)
            {
                logger.Log("创建二维码失败avid" + avid, LogType.Error, ex);
                NotificationShowExtensions.ShowMessageToast("创建二维码失败");
            }
        }

        protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
        {
            if (e.NavigationMode == NavigationMode.Back || e.SourcePageType.Name == "BlankPage")
            {
                ClosePage();
            }

            base.OnNavigatingFrom(e);
        }
        public void ChangeTitle(string title)
        {
            if ((this.Parent as Frame)?.Parent is TabViewItem)
            {
                if (this.Parent != null)
                {
                    ((this.Parent as Frame).Parent as TabViewItem).Header = title;
                }
            }
            else
            {
                MessageCenter.ChangeTitle(this, title);
            }
        }

        private void txtDesc_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (stDesc.MaxHeight > 80)
            {
                stDesc.MaxHeight = 80;
            }
            else
            {
                stDesc.MaxHeight = 1000.0;
            }
            NotificationShowExtensions.ShowMessageToast("右键或长按可以复制内容");
        }

        private void txtDesc_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if ((sender as TextBlock).Text.SetClipboard())
            {
                NotificationShowExtensions.ShowMessageToast("已将内容复制到剪切板");
            }
            else
            {
                NotificationShowExtensions.ShowMessageToast("复制失败");
            }
        }

        private void txtDesc_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if ((sender as TextBlock).Text.SetClipboard())
            {
                NotificationShowExtensions.ShowMessageToast("已将内容复制到剪切板");
            }
            else
            {
                NotificationShowExtensions.ShowMessageToast("复制失败");
            }
        }

        private void listRelates_ItemClick(object sender, ItemClickEventArgs e)
        {
            var data = e.ClickedItem as VideoDetailRelatesViewModel;
            MessageCenter.NavigateToPage(this, new NavigationInfo()
            {
                icon = Symbol.Play,
                page = typeof(VideoDetailPage),
                parameters = data.Aid,
                title = data.Title
            });

            //this.Frame.Navigate(typeof(VideoDetailPage), data.aid);
        }

        private void AppBarButton_Holding(object sender, HoldingRoutedEventArgs e)
        {
            NotificationShowExtensions.ShowMessageToast("长按");
        }

        private void btnLike_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (m_viewModel.VideoInfo.ReqUser.Like == 0)
            {
                m_viewModel.DoTriple();
            }
        }

        private void btnTagItem_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as HyperlinkButton).DataContext as BiliVideoTag;
            MessageCenter.NavigateToPage(this, new NavigationInfo()
            {
                icon = Symbol.Find,
                page = typeof(SearchPage),
                parameters = item.TagName,
                title = "搜索:" + item.TagName
            });
        }

        private void btnShare_Click(object sender, RoutedEventArgs e)
        {
            DataTransferManager.ShowShareUI();
        }
        private void btnShareCopy_Click(object sender, RoutedEventArgs e)
        {
            $"{m_viewModel.VideoInfo.Title}\r\n{m_viewModel.VideoInfo.ShortLink}".SetClipboard();
            NotificationShowExtensions.ShowMessageToast("已复制内容到剪切板");
        }

        private void btnShareCopyUrl_Click(object sender, RoutedEventArgs e)
        {
            m_viewModel.VideoInfo.ShortLink.SetClipboard();
            NotificationShowExtensions.ShowMessageToast("已复制链接到剪切板");
        }


        private void PlayerControl_FullScreenEvent(object sender, bool e)
        {
            if (e)
            {
                if (SettingService.GetValue(SettingConstants.UI.DISPLAY_MODE, 0) <= 0)
                {
                    var marginOffset = SettingService.GetValue(SettingConstants.UI.TAB_HEIGHT,
                        SettingConstants.UI.DEFAULT_TAB_HEIGHT);
                    this.Margin = new Thickness(0, marginOffset * -1, 0, 0);
                }

                m_viewModel.DefaultRightInfoWidth = new GridLength(0, GridUnitType.Pixel);
                BottomInfo.Height = new GridLength(0, GridUnitType.Pixel);
            }
            else
            {
                this.Margin = new Thickness(0);
                m_viewModel.DefaultRightInfoWidth = new GridLength(
                    SettingService.GetValue<double>(SettingConstants.UI.RIGHT_DETAIL_WIDTH, 320), GridUnitType.Pixel);
                BottomInfo.Height = GridLength.Auto;
            }
        }

        private void PlayerControl_PlayStateChangedV2(object sender, PlayStateChangedEventArgs e)
        {
            if (!e.NewState.IsPlaying || m_hasLoggedOpenToPlaying || !m_openToPlayingStopwatch.IsRunning)
            {
                if (e.NewState.IsPlaying)
                {
                    StartDeferredDetailLoad();
                }
                return;
            }

            m_openToPlayingStopwatch.Stop();
            m_hasLoggedOpenToPlaying = true;
            logger.Info($"VideoDetailPage: 页面打开到进入播放中耗时 {m_openToPlayingStopwatch.ElapsedMilliseconds}ms, aid={avid}, bvid={bvid}, id={_id}");
            StartDeferredDetailLoad();
        }

        private void StartOpenToPlayingWatch()
        {
            m_hasLoggedOpenToPlaying = false;
            m_openToPlayingStopwatch.Restart();
        }

        private void ResetOpenToPlayingWatch()
        {
            m_openToPlayingStopwatch.Reset();
            m_hasLoggedOpenToPlaying = false;
        }

        private void StartDeferredDetailLoad()
        {
            if (m_hasStartedDeferredDetailLoad || m_viewModel?.VideoInfo == null)
            {
                return;
            }

            m_hasStartedDeferredDetailLoad = true;
            // 快照当前版本和视频 id，后续 await 返回时用于校验上下文是否仍然有效。
            var deferredVersion = m_deferredDetailLoadVersion;
            var aidSnapshot = m_viewModel.VideoInfo.Aid;
            LoadDeferredDetailDataAsync(deferredVersion, aidSnapshot).RunWithoutAwait();
        }

        private async Task LoadDeferredDetailDataAsync(int deferredVersion, string aidSnapshot)
        {
            try
            {
                await m_viewModel.LoadDeferredVideoDetailData();
                // 页面可能已切换到其他视频；上下文不一致时直接丢弃旧任务结果。
                if (deferredVersion != m_deferredDetailLoadVersion || m_viewModel?.VideoInfo == null ||
                    m_viewModel.VideoInfo.Aid != aidSnapshot)
                {
                    return;
                }

                await CreateQR();
                if (deferredVersion != m_deferredDetailLoadVersion || m_viewModel?.VideoInfo == null ||
                    m_viewModel.VideoInfo.Aid != aidSnapshot)
                {
                    return;
                }

                if (m_viewModel.VideoInfo.ShowUgcSeason)
                {
                    InitUgcSeason(_id);
                }
            }
            catch (Exception ex)
            {
                logger.Warn("VideoDetailPage: 延后加载详情附属数据失败", ex);
                m_hasStartedDeferredDetailLoad = false;
            }
        }

        private void ResetDeferredDetailLoad()
        {
            // 每次重置都推进版本，保证此前启动的异步任务不会再回写当前页面。
            m_deferredDetailLoadVersion++;
            m_hasStartedDeferredDetailLoad = false;
        }

        private void Pivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            TryLoadCommentForCurrentVideo();
        }

        private void TryLoadCommentForCurrentVideo()
        {
            if (m_hasLoadedCommentForCurrentVideo || m_viewModel?.VideoInfo == null)
            {
                return;
            }

            // 评论改为按需加载：只有真正切到评论页签才请求。
            if (pivot?.SelectedItem != CommentPivotItem)
            {
                return;
            }

            m_hasLoadedCommentForCurrentVideo = true;
            comment.LoadComment(new LoadCommentInfo()
            {
                CommentMode = (int)CommentApi.CommentType.Video,
                CommentSort = CommentApi.CommentSort.Hot,
                Oid = m_viewModel.VideoInfo.Aid
            });
        }

        private void PlayerControl_FullWindowEvent(object sender, bool e)
        {
            if (e)
            {
                m_viewModel.DefaultRightInfoWidth = new GridLength(0, GridUnitType.Pixel);
                BottomInfo.Height = new GridLength(0, GridUnitType.Pixel);
            }
            else
            {
                m_viewModel.DefaultRightInfoWidth = new GridLength(SettingService.GetValue<double>(SettingConstants.UI.RIGHT_DETAIL_WIDTH, 320), GridUnitType.Pixel);
                BottomInfo.Height = GridLength.Auto;
            }
        }
        bool changedFlag = false;
        private void PlayerControl_ChangeEpisodeEvent(object sender, int e)
        {
            changedFlag = true;
            listEpisode.SelectedIndex = e;
            changedFlag = false;
        }

        private void listEpisode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (changedFlag || listEpisode.SelectedIndex == -1)
            {
                return;
            }
            player.ChangePlayIndex(listEpisode.SelectedIndex);
        }

        private void btnOpenUser_Click(object sender, RoutedEventArgs e)
        {
            var data = (sender as HyperlinkButton).DataContext;
            if (data is VideoDetailStaffViewModel)
            {
                MessageCenter.NavigateToPage(this, new NavigationInfo()
                {
                    icon = Symbol.Contact,
                    title = (data as VideoDetailStaffViewModel).Name,
                    page = typeof(UserInfoPage),
                    parameters = (data as VideoDetailStaffViewModel).Mid
                });
            }
            else
            {
                MessageCenter.NavigateToPage(this, new NavigationInfo()
                {
                    icon = Symbol.Contact,
                    title = m_viewModel.VideoInfo.Owner.Name,
                    page = typeof(UserInfoPage),
                    parameters = m_viewModel.VideoInfo.Owner.Mid
                });
            }
        }

        private void btnLike_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (m_viewModel.VideoInfo.ReqUser.Like == 0)
            {
                m_viewModel.DoTriple();
            }
        }

        private async void btnOpenWeb_Click(object sender, RoutedEventArgs e)
        {
            await LauncherExtensions.OpenInBrowserAsync(m_viewModel.VideoInfo.ShortLink);
        }

        private void ImageEx_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (m_viewModel.VideoInfo?.Pic == null) return;
            MessageCenter.OpenImageViewer(new List<string>() {
                m_viewModel.VideoInfo.Pic
            }, 0);
        }

        private async void btnCreateFavBox_Click(object sender, RoutedEventArgs e)
        {
            if (!SettingService.Account.Logined && await NotificationShowExtensions.ShowLoginDialog())
            {
                NotificationShowExtensions.ShowMessageToast("请先登录");
                return;
            }
            CreateFavFolderDialog createFavFolderDialog = new CreateFavFolderDialog();
            await NotificationShowExtensions.ShowContentDialog(createFavFolderDialog);
            await m_viewModel.LoadFavorite(m_viewModel.VideoInfo.Aid);
        }

        private void AddToWatchLater_Click(object sender, RoutedEventArgs e)
        {
            var data = (sender as MenuFlyoutItem).DataContext as VideoDetailRelatesViewModel;
            m_watchLaterViewModel.AddToWatchlater(data.Aid);
        }

        private void BtnWatchLater_Click(object sender, RoutedEventArgs e)
        {
            if (m_viewModel == null || m_viewModel.VideoInfo == null) return;
            m_watchLaterViewModel.AddToWatchlater(avid);
        }

        private async void VideoListView_SelectionChanged(object sender, VideoListItem item)
        {
            await InitializeVideo(item.Id);
        }

        private void player_AllMediaEndEvent(object sender, EventArgs e)
        {
            if (m_viewModel.VideoInfo == null) return;
            if (m_videoListView == null || m_videoListView.IsLast(m_viewModel.VideoInfo.Aid)) return;

            // 切换到播放列表Tab使播放列表控件被渲染事件能触发
            pivot.SelectedIndex = 0;

            m_videoListView.Next(m_viewModel.VideoInfo.Aid);
        }

        private async void btnDownload_Click(object sender, RoutedEventArgs e)
        {
            if (m_viewModel.VideoInfo == null || m_viewModel.VideoInfo.Pages == null || m_viewModel.VideoInfo.Pages.Count == 0) return;

            var isUgcSeason = m_viewModel.VideoInfo.ShowUgcSeason;
            // 单P视频的分P标题通常就是视频标题，合集里直接用视频标题，避免出现「标题-P1 标题」
            var isSinglePage = m_viewModel.VideoInfo.Pages.Count == 1;

            // 合集里的视频用合集标题做分组标题；只有分P的视频仍用视频标题
            var downloadTitle = isUgcSeason && !string.IsNullOrWhiteSpace(m_viewModel.VideoInfo.UgcSeason?.Title)
                ? m_viewModel.VideoInfo.UgcSeason.Title
                : m_viewModel.VideoInfo.Title;

            var downloadItem = new DownloadItem()
            {
                Cover = m_viewModel.VideoInfo.Pic,
                ID = m_viewModel.VideoInfo.Aid,
                Episodes = new List<DownloadEpisodeItem>(),
                Subtitle = m_viewModel.VideoInfo.Bvid,
                Title = downloadTitle,
                Type = DownloadType.Video,
                UpMid = m_viewModel.VideoInfo.Owner.Mid.ToInt64(),
            };
            int i = 0;
            foreach (var item in m_viewModel.VideoInfo.Pages)
            {
                //检查正在下载及下载完成是否存在此视频
                int state = 0;
                var downloadService = App.ServiceProvider.GetRequiredService<DownloadService>();
                state = downloadService.CheckExist(item.Cid);
                //如果正在下载state=2,下载完成state=3
                var pageTitle = "P" + item.Page + " " + item.Part;
                if (isUgcSeason)
                {
                    // 合集里每集都是不同的视频，分P要带上所属视频的标题才不会混在一起
                    pageTitle = isSinglePage ? m_viewModel.VideoInfo.Title : m_viewModel.VideoInfo.Title + "-" + pageTitle;
                }
                downloadItem.Episodes.Add(new DownloadEpisodeItem()
                {
                    AVID = m_viewModel.VideoInfo.Aid,
                    BVID = m_viewModel.VideoInfo.Bvid,
                    CID = item.Cid,
                    EpisodeID = "",
                    Index = i,
                    Title = pageTitle,
                    State = state
                });
                i++;
            }


            if (isUgcSeason)
            {
                foreach (var ugcSeasonSection in m_viewModel.VideoInfo.UgcSeason.Sections)
                {
                    foreach (var episode in ugcSeasonSection.Episodes)
                    {
                        //检查正在下载及下载完成是否存在此视频
                        int state = 0;
                        var downloadService = App.ServiceProvider.GetRequiredService<DownloadService>();
                        state = downloadService.CheckExist(episode.Cid);
                        //如果正在下载state=2,下载完成state=3
                        downloadItem.Episodes.Add(new DownloadEpisodeItem()
                        {
                            AVID = episode.Aid,
                            BVID = episode.Bvid,
                            CID = episode.Cid,
                            EpisodeID = "",
                            Index = i,
                            Title = episode.Title,
                            State = state
                        });
                        i++;
                    }
                }
            }

            DownloadDialog downloadDialog = new DownloadDialog(downloadItem);
            await NotificationShowExtensions.ShowContentDialog(downloadDialog);
        }

        public async Task Refresh()
        {
            if (m_viewModel.Loading) return;
            await InitializeVideo(_id);
        }

        private async void btnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await Refresh();
        }

        private void btnOpenQR_Click(object sender, RoutedEventArgs e)
        {
            qrFlyout.ShowAt(btnMore);
        }

        private void TitleText_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            var option = new FlyoutShowOptions();
            var element = sender as UIElement;
            option.Position = e.GetPosition(element);
            TitleRightTappedMenu.ShowAt(element, option);
        }

        private void CopyTitleBtn_Click(object sender, RoutedEventArgs e)
        {
            m_viewModel.VideoInfo.Title.SetClipboard();
        }

        private void CopyAuthorBtn_Click(object sender, RoutedEventArgs e)
        {
            m_viewModel.VideoInfo.Owner.Name.SetClipboard();
        }

        private void listEpisode_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            e.Handled = true;
        }

        private void listEpisode_PreviewKeyUp(object sender, KeyRoutedEventArgs e)
        {
            e.Handled = true;
        }

        private void BottomActionBar_OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width != e.PreviousSize.Width)
            {
                m_viewModel.BottomActionBarWidth = e.NewSize.Width;
            }
            if (e.NewSize.Height != e.PreviousSize.Height)
            {
                m_viewModel.BottomActionBarHeight = e.NewSize.Height;
            }
        }

        private void VideoDetailPage_OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width != e.PreviousSize.Width)
            {
                m_viewModel.PageWidth = e.NewSize.Width;
            }
            if (e.NewSize.Height != e.PreviousSize.Height)
            {
                m_viewModel.PageHeight = e.NewSize.Height;
            }
        }

        private async void SaveFavList_OnClick(object sender, RoutedEventArgs e)
        {
            await Save();
        }

        public async Task Save()
        {
            if (BtnFav.Flyout.IsOpen)
            {
                await m_viewModel.UpdateFav(m_viewModel.VideoInfo.Aid);
                BtnFav.Flyout.Hide();
            }
            if (AccentFav.Flyout.IsOpen)
            {
                await m_viewModel.UpdateFav(m_viewModel.VideoInfo.Aid);
                AccentFav.Flyout.Hide();
            }
        }

        private async void FavList_OnPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (e.IsUseMiddleButton(sender))
            {
                await Save();
            }
        }

        private async void BtnFav_OnClick(object sender, RoutedEventArgs e)
        {
            if (SettingService.GetValue(SettingConstants.UI.QUICK_DO_FAV, SettingConstants.UI.DEFAULT_QUICK_DO_FAV) &&
                m_viewModel.VideoInfo.ReqUser.Favorite != 1)
            {
                // 快速收藏依赖收藏夹列表；列表未就绪时先补拉，再决定是否直接执行。
                if (m_viewModel.MyFavorite == null || m_viewModel.ExistFavIdList == null)
                {
                    await m_viewModel.LoadFavorite(m_viewModel.VideoInfo.Aid);
                }

                if (m_viewModel.MyFavorite == null || m_viewModel.ExistFavIdList == null)
                {
                    NotificationShowExtensions.ShowMessageToast("收藏夹加载中，请稍后再试");
                    return;
                }

                await m_viewModel.UpdateFav(m_viewModel.VideoInfo.Aid, true);
            }
        }

        private void Pivot_OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if ((e.Key == VirtualKey.Right || e.Key == VirtualKey.Left) &&
                e.OriginalSource.GetType() != typeof(TextBox))
                e.Handled = true;
        }

        private void BtnCopyAvId_OnClick(object sender, RoutedEventArgs e)
        {
            ("av" + m_viewModel.VideoInfo.Aid).SetClipboard();
        }

        public void UpdatePivotLayout()
        {
            pivot.UseLayoutRounding = !pivot.UseLayoutRounding;
            pivot.UseLayoutRounding = !pivot.UseLayoutRounding;
        }
    }
}
