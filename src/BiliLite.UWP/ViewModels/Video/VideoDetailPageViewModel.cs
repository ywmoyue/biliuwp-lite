using AutoMapper;
using BiliLite.Extensions;
using BiliLite.Extensions.Notifications;
using BiliLite.Models;
using BiliLite.Models.Common;
using BiliLite.Models.Common.User;
using BiliLite.Models.Common.Video;
using BiliLite.Models.Common.Video.Detail;
using BiliLite.Models.Exceptions;
using BiliLite.Models.Requests.Api;
using BiliLite.Models.Requests.Api.User;
using BiliLite.Models.Responses;
using BiliLite.Services;
using BiliLite.ViewModels.Common;
using BiliLite.ViewModels.User;
using BiliLite.ViewModels.Video;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using PropertyChanged;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using BiliLite.Modules.ExtraInterface;
using Microsoft.UI;

namespace BiliLite.Modules
{
    public class VideoDetailPageViewModel : BaseViewModel
    {
        #region Fields

        private static readonly ILogger _logger = GlobalLogger.FromCurrentType();

        readonly FavoriteApi favoriteAPI;
        readonly VideoAPI videoAPI;
        readonly PlayerAPI PlayerAPI;
        readonly FollowAPI followAPI;
        private readonly IMapper m_mapper;
        private readonly ThemeService m_themeService;
        private readonly ISponsorBlockService m_sponsorBlockService;
        private string m_deferredDetailId;
        private bool m_deferredDetailIsBvid;
        private bool m_needWebDetailRefetch;
        private bool m_deferredDetailLoaded;

        #endregion

        #region Constructors

        public VideoDetailPageViewModel()
        {
            m_mapper = App.ServiceProvider.GetRequiredService<IMapper>();
            m_themeService = App.ServiceProvider.GetRequiredService<ThemeService>();
            m_sponsorBlockService = App.ServiceProvider.GetService<ISponsorBlockService>();
            videoAPI = new VideoAPI();
            favoriteAPI = new FavoriteApi();
            PlayerAPI = new PlayerAPI();
            followAPI = new FollowAPI();
            RefreshCommand = new RelayCommand(Refresh);
            LikeCommand = new RelayCommand(DoLike);
            DislikeCommand = new RelayCommand(DoDislike);
            LaunchUrlCommand = new RelayCommand<object>(LaunchUrl);
            CoinCommand = new RelayCommand<string>(DoCoin);
            SetStaffHeightCommand = new RelayCommand<string>(SetStaffHeight);
            OpenRightInfoCommand = new RelayCommand(OpenRightInfo);
        }

        #endregion

        #region Properties

        public ICommand RefreshCommand { get; private set; }

        public ICommand LikeCommand { get; private set; }

        public ICommand DislikeCommand { get; private set; }

        public ICommand CoinCommand { get; private set; }

        public ICommand LaunchUrlCommand { get; private set; }

        public ICommand SetStaffHeightCommand { get; private set; }

        public ICommand OpenRightInfoCommand { get; private set; }

        public bool Loading { get; set; } = true;

        public bool Loaded { get; set; }

        public bool ShowError { get; set; }

        public string ErrorMsg { get; set; } = "";

        public VideoDetailViewModel VideoInfo { get; set; }

        public double StaffHeight { get; set; } = 88.0;

        public bool ShowMoreStaff { get; set; }

        public ObservableCollection<FavoriteItemViewModel> MyFavorite { get; set; }

        [DoNotNotify]
        public List<string> ExistFavIdList { get; set; }

        public double BottomActionBarHeight { get; set; }

        public double BottomActionBarWidth { get; set; }

        public double VideoDetailListEpisodeDesiredWidth => SettingService.GetValue(
            SettingConstants.UI.VIDEO_DETAIL_LIST_EPISODE_DESIRED_WIDTH,
            SettingConstants.UI.DEFAULT_VIDEO_DETAIL_LIST_EPISODE_DESIRED_WIDTH);

        [DependsOn(nameof(BottomActionBarWidth))]
        public bool ShowNormalDownloadBtn => !(BottomActionBarWidth < 460);

        [DependsOn(nameof(BottomActionBarWidth))]
        public bool ShowFlyoutDownloadBtn => (BottomActionBarWidth < 460);

        [DependsOn(nameof(BottomActionBarWidth))]
        public bool ShowNormalShareBtn => !(BottomActionBarWidth < 390);

        [DependsOn(nameof(BottomActionBarWidth))]
        public bool ShowFlyoutShareBtn => (BottomActionBarWidth < 390);

        public double PageHeight { get; set; }

        public double PageWidth { get; set; }

        [DoNotNotify]
        public bool EnableResponsiveRightInfo => SettingService.GetValue(
            SettingConstants.UI.DETAIL_RIGHT_INFO_RESPONSIVE,
            SettingConstants.UI.DEFAULT_DETAIL_RIGHT_INFO_RESPONSIVE);

        [DependsOn(nameof(PageWidth))]
        public int PlayerGridColumnSpan => PageWidth < 1000 && EnableResponsiveRightInfo ? 2 : 1;

        public GridLength DefaultRightInfoWidth { get; set; } = new GridLength(320);

        public bool IsOpenRightInfo { get; set; }

        [DependsOn(nameof(PageWidth))]
        public bool ShowOpenRightInfoBtn => (PageWidth < 1000 && EnableResponsiveRightInfo);

        [DependsOn(nameof(PageWidth), nameof(IsOpenRightInfo))]
        public GridLength RightInfoWidth
        {
            get
            {
                if (PageWidth < 1000 && EnableResponsiveRightInfo && !IsOpenRightInfo)
                {
                    return new GridLength(0);
                }

                return DefaultRightInfoWidth;
            }
        }

        [DependsOn(nameof(PageHeight), nameof(PageWidth))]
        public Brush RightInfoBackground
        {
            get
            {
                if (PageWidth < 1000 && EnableResponsiveRightInfo)
                {
                    return (Brush)m_themeService.DefaultThemeResource["PlayerControlAcrylicBrush"];
                }

                return new SolidColorBrush(Colors.Transparent);
            }
        }

        [DependsOn(nameof(PageHeight), nameof(PageWidth))]
        public double RightInfoHeight
        {
            get
            {
                if (PageWidth < 1000 && EnableResponsiveRightInfo)
                {
                    return PageHeight - BottomActionBarHeight;
                }

                return PageHeight;
            }
        }

        public List<BiliVideoTag> Tags { get; set; }

        #endregion

        #region Private Methods

        private async void LaunchUrl(object paramenter)
        {
            await MessageCenter.HandelUrl(paramenter.ToString());
        }

        private void SetStaffHeight(string height)
        {
            var h = Convert.ToDouble(height);
            ShowMoreStaff = h > StaffHeight;
            StaffHeight = h;
        }

        private void OpenRightInfo()
        {
            IsOpenRightInfo = !IsOpenRightInfo;
        }

        private async Task LoadVideoTags(string avid)
        {
            try
            {
                var api = videoAPI.Tags(avid);
                var results = await api.Request();
                if (!results.status)
                {
                    _logger.Warn(results.message);
                }

                var data = await results.GetJson<ApiDataModel<List<BiliVideoTag>>>();
                if (!data.success)
                {
                    _logger.Warn(data.message);
                }

                Tags = data.data ?? new List<BiliVideoTag>();
            }
            catch (Exception ex)
            {
                _logger.Warn("load video tags error", ex);
                Tags = new List<BiliVideoTag>();
            }
        }

        #endregion

        #region Public Methods

        public async Task LoadFavorite(string avid)
        {
            try
            {
                if (!SettingService.Account.Logined)
                {
                    // 未登录也保持为空集合，避免界面绑定和收藏更新逻辑访问 null。
                    MyFavorite = new ObservableCollection<FavoriteItemViewModel>();
                    ExistFavIdList = new List<string>();
                    return;
                }
                var results = await favoriteAPI.MyCreatedFavorite(avid).Request();
                if (results.status)
                {
                    var data = await results.GetJson<ApiDataModel<JObject>>();
                    if (data.success)
                    {
                        var myFavorite = await data.data["list"].ToString().DeserializeJson<List<FavoriteItemModel>>();
                        MyFavorite = m_mapper.Map<ObservableCollection<FavoriteItemViewModel>>(myFavorite);
                        ExistFavIdList = myFavorite.Where(x => x.FavState == 1).Select(x => x.Id).ToList();
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast(data.message);
                    }
                }
                else
                {
                    NotificationShowExtensions.ShowMessageToast(results.message);
                }
            }
            catch (Exception ex)
            {
                var handel = HandelError<VideoDetailPageViewModel>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
            }
        }

        public void LoadSponsorBlock(string bvid)
        {
            if (m_sponsorBlockService == null) return;
            if (SettingService.GetValue(SettingConstants.Player.SPONSOR_BLOCK, SettingConstants.Player.DEFAULT_SPONSOR_BLOCK))
            {
                Task.Run(async () =>
                {
                    await m_sponsorBlockService?.LoadSponsorBlock(bvid);
                });
            }
        }

        public async Task LoadVideoDetail(string id, bool isbvid = false)
        {
            try
            {
                if (id.Length == 0) { throw new ArgumentException(nameof(id)); }
                m_deferredDetailId = id;
                m_deferredDetailIsBvid = isbvid;
                m_needWebDetailRefetch = false;
                m_deferredDetailLoaded = false;
                Loaded = false;
                Loading = true;
                ShowError = false;
                var needGetUserReq = false;
                // web 详情与推荐视频各自独立取：推荐属于非关键数据，任何失败都只降级
                var webResult = await videoAPI.DetailWebInterface(id, isbvid).Request();
                var webRelatesResult = await videoAPI.RelatesWebInterface(id, isbvid).Request();

                var data = await ReadWebDetail(webResult);
                if (data != null)
                {
                    // web端详情接口不返回用户点赞/投币/收藏状态，需要单独查询
                    needGetUserReq = true;
                    data.data.Relates = await ReadRelatesOrEmpty(webRelatesResult);
                }

                // 通过app获取, 作为后备使用
                if (data == null)
                {
                    var results = await videoAPI.Detail(id, isbvid).Request();
                    if (!results.status)
                    {
                        throw new CustomizedErrorException(results.message);
                    }

                    data = await results.GetJson<ApiDataModel<VideoDetailModel>>();
                }

                if (!data.success)
                {
                    throw new CustomizedErrorException(data.message);
                }

                // 后备接口不返回推荐视频，保证 UI 拿到空列表而不是 null
                data.data.Relates ??= new List<VideoDetailRelatesModel>();

                var videoInfoViewModel = m_mapper.Map<VideoDetailViewModel>(data.data);
                VideoInfo = videoInfoViewModel;
                // 标签/收藏夹/粉丝数/关注状态/用户点赞投币收藏状态不参与首播链路，详情基础信息就绪后立刻后台预取，避免页面上仍然空白。
                _ = LoadFavorite(data.data.Aid);
                _ = LoadVideoTags(data.data.Aid);
                _ = LoadOwnerFans();
                _ = GetAttentionUp();
                if (needGetUserReq)
                {
                    // Web端详情接口不返回用户的点赞/投币/收藏状态, 需要单独查询
                    _ = GetUserVideoStates();
                }
                Loaded = true;
                m_needWebDetailRefetch = needGetUserReq;
            }
            catch (Exception ex)
            {
                if (ex is CustomizedErrorException customizedErrorException)
                {
                    ShowError = true;
                    ErrorMsg = ex.Message;
                    _logger.Error("视频详情获取失败", ex);
                    return;
                }

                var handel = HandelError<VideoDetailPageViewModel>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
                ShowError = true;
                ErrorMsg = handel.message;
            }
            finally
            {
                Loading = false;
            }
        }

        /// <summary>
        /// 读取 web 详情：HTTP 失败或业务失败都返回 null，交给 app 接口兜底。
        /// </summary>
        private async Task<ApiDataModel<VideoDetailModel>> ReadWebDetail(HttpResults webResult)
        {
            if (webResult == null || !webResult.status)
            {
                return null;
            }

            var data = await webResult.GetJson<ApiDataModel<VideoDetailModel>>();
            if (data?.success != true)
            {
                return null;
            }

            data.data.ShortLink = "https://b23.tv/" + data.data.Bvid;
            return data;
        }

        /// <summary>
        /// 读取相关推荐：属于非关键数据，请求失败、业务失败、解析异常一律降级为空列表，
        /// 不允许阻塞视频详情与播放。
        /// </summary>
        private async Task<List<VideoDetailRelatesModel>> ReadRelatesOrEmpty(HttpResults relatesResult)
        {
            try
            {
                if (relatesResult == null || !relatesResult.status)
                {
                    _logger.Warn($"相关推荐请求失败，已忽略: {relatesResult?.message}");
                    return new List<VideoDetailRelatesModel>();
                }

                var relatesData =
                    await relatesResult.GetJson<ApiDataModel<List<VideoDetailRelatesModel>>>();
                if (relatesData.success)
                {
                    return relatesData.data ?? new List<VideoDetailRelatesModel>();
                }

                _logger.Warn($"相关推荐获取失败，已忽略: {relatesData.message}");
            }
            catch (Exception ex)
            {
                _logger.Warn("相关推荐解析失败，已忽略", ex);
            }

            return new List<VideoDetailRelatesModel>();
        }

        public async Task LoadDeferredVideoDetailData()
        {
            if (m_deferredDetailLoaded || VideoInfo == null)
            {
                return;
            }

            m_deferredDetailLoaded = true;

            try
            {
                if (!m_needWebDetailRefetch)
                {
                    try
                    {
                        var webResults = await videoAPI.DetailWebInterface(m_deferredDetailId, m_deferredDetailIsBvid).Request();
                        if (webResults.status)
                        {
                            var webData = await webResults.GetJson<ApiDataModel<VideoDetailModel>>();
                            if (webData.success && VideoInfo.UgcSeason == null && webData.data.UgcSeason != null)
                            {
                                VideoInfo.UgcSeason = m_mapper.Map<VideoUgcSeason>(webData.data.UgcSeason);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("load web detail error", ex);
                    }
                }

                LoadSponsorBlock(VideoInfo.Bvid);
            }
            catch (Exception ex)
            {
                m_deferredDetailLoaded = false;
                _logger.Warn("load deferred video detail data error", ex);
            }
        }

        public void Refresh()
        {

        }

        public async void DoLike()
        {
            if (!SettingService.Account.Logined && !await NotificationShowExtensions.ShowLoginDialog())
            {
                NotificationShowExtensions.ShowMessageToast("请先登录后再操作");
                return;
            }
            try
            {
                var results = await videoAPI.Like(VideoInfo.Aid, VideoInfo.ReqUser.Dislike, VideoInfo.ReqUser.Like).Request();
                if (results.status)
                {
                    var data = await results.GetJson<ApiDataModel<JObject>>();
                    if (data.success)
                    {
                        if (VideoInfo.ReqUser.Like == 1)
                        {
                            VideoInfo.ReqUser.Like = 0;
                            VideoInfo.Stat.Like -= 1;
                        }
                        else
                        {
                            VideoInfo.ReqUser.Like = 1;
                            VideoInfo.ReqUser.Dislike = 0;
                            VideoInfo.Stat.Like += 1;
                        }
                        if (!string.IsNullOrEmpty(data.data["toast"]?.ToString()))
                        {
                            NotificationShowExtensions.ShowMessageToast(data.data["toast"].ToString());
                        }
                        else
                        {
                            NotificationShowExtensions.ShowMessageToast("操作成功");
                        }
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast(data.message);
                    }
                }
                else
                {
                    NotificationShowExtensions.ShowMessageToast(results.message);
                }
            }
            catch (Exception ex)
            {
                var handel = HandelError<object>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
            }


        }
        public async void DoDislike()
        {
            if (!SettingService.Account.Logined && !await NotificationShowExtensions.ShowLoginDialog())
            {
                NotificationShowExtensions.ShowMessageToast("请先登录后再操作");
                return;
            }
            try
            {
                var results = await videoAPI.Dislike(VideoInfo.Aid, VideoInfo.ReqUser.Dislike, VideoInfo.ReqUser.Like).Request();
                if (results.status)
                {
                    var data = await results.GetJson<ApiDataModel<JObject>>();
                    if (data.success)
                    {
                        if (VideoInfo.ReqUser.Dislike == 1)
                        {
                            VideoInfo.ReqUser.Dislike = 0;
                        }
                        else
                        {
                            VideoInfo.ReqUser.Dislike = 1;
                            if (VideoInfo.ReqUser.Like == 1)
                            {
                                VideoInfo.ReqUser.Like = 0;
                                VideoInfo.Stat.Like -= 1;
                            }


                        }
                        if (data.data == null) { }
                        else if (!string.IsNullOrEmpty(data.data["toast"]?.ToString()))
                        {
                            NotificationShowExtensions.ShowMessageToast(data.data["toast"].ToString());
                        }
                        else
                        {
                            NotificationShowExtensions.ShowMessageToast("操作成功");
                        }
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast(data.message);
                    }
                }
                else
                {
                    NotificationShowExtensions.ShowMessageToast(results.message);
                }
            }
            catch (Exception ex)
            {
                var handel = HandelError<object>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
            }



        }
        public async void DoTriple()
        {
            if (!SettingService.Account.Logined && !await NotificationShowExtensions.ShowLoginDialog())
            {
                NotificationShowExtensions.ShowMessageToast("请先登录后再操作");
                return;
            }
            try
            {
                var results = await videoAPI.Triple(VideoInfo.Aid).Request();
                if (results.status)
                {
                    var data = await results.GetJson<ApiDataModel<JObject>>();
                    if (data.success)
                    {
                        VideoInfo.ReqUser.Like = 1;
                        VideoInfo.Stat.Like += 1;
                        VideoInfo.ReqUser.Coin = 1;
                        VideoInfo.Stat.Coin += 1;
                        VideoInfo.ReqUser.Favorite = 1;
                        VideoInfo.Stat.Favorite += 1;
                        if (VideoInfo.ReqUser.Dislike == 1)
                        {
                            VideoInfo.ReqUser.Dislike = 0;
                        }

                        NotificationShowExtensions.ShowMessageToast("三连完成");
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast(data.message);
                    }
                }
                else
                {
                    NotificationShowExtensions.ShowMessageToast(results.message);
                }
            }
            catch (Exception ex)
            {
                var handel = HandelError<object>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
            }



        }

        public async void DoCoin(string num)
        {
            if (!SettingService.Account.Logined && !await NotificationShowExtensions.ShowLoginDialog())
            {
                NotificationShowExtensions.ShowMessageToast("请先登录后再操作");
                return;
            }
            var coinNum = Convert.ToInt32(num);
            try
            {
                var results = await videoAPI.Coin(VideoInfo.Aid, coinNum).Request();
                if (results.status)
                {
                    var data = await results.GetJson<ApiDataModel<JObject>>();
                    if (data.success)
                    {
                        if (VideoInfo.ReqUser.Coin == 1)
                        {
                            VideoInfo.ReqUser.Coin = 0;
                            VideoInfo.Stat.Coin -= coinNum;
                        }
                        else
                        {
                            VideoInfo.ReqUser.Coin = 1;
                            VideoInfo.Stat.Coin += coinNum;
                        }
                        if (!string.IsNullOrEmpty(data.data["toast"]?.ToString()))
                        {
                            NotificationShowExtensions.ShowMessageToast(data.data["toast"].ToString());
                        }
                        else
                        {
                            NotificationShowExtensions.ShowMessageToast("操作成功");
                        }
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast(data.message);
                    }
                }
                else
                {
                    NotificationShowExtensions.ShowMessageToast(results.message);
                }
            }
            catch (Exception ex)
            {
                var handel = HandelError<object>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
            }
        }

        /// <summary>
        /// 查询UP主关注状态(与播放状态无关, 页面打开后立即预取)
        /// </summary>
        public async Task GetAttentionUp()
        {
            try
            {
                VideoInfo.ReqUser ??= new VideoDetailReqUserViewModel();
                VideoInfo.ReqUser.Attention = -999;
                if (!SettingService.Account.Logined)
                {
                    return;
                }

                var result = await followAPI.GetAttention(VideoInfo.Owner.Mid).Request();
                if (!result.status) return;
                var data = await result.GetJson<ApiDataModel<UserAttentionResponse>>();
                if (data?.data != null && (data.data.Attribute == 2 || data.data.Attribute == 6))
                {
                    VideoInfo.ReqUser.Attention = 1;
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("get attention error", ex);
            }
        }

        /// <summary>
        /// 补查UP主粉丝数(Web端详情接口不含粉丝数时使用, 与播放状态无关, 页面打开后立即预取)
        /// </summary>
        private async Task LoadOwnerFans()
        {
            try
            {
                if (VideoInfo?.Owner == null || (VideoInfo.OwnerExt?.Fans ?? 0) > 0)
                {
                    return;
                }

                var request = new UserDetailAPI().UserCard(VideoInfo.Owner.Mid);
                var userResults = await request.Request();
                if (userResults.status)
                {
                    var userData = await userResults.GetData<UserCardInfo>();
                    if (userData?.data != null)
                    {
                        // OwnerExt 是纯 Model 类，页面绑定没有监听它的 Fans 变更；
                        // 整体重赋值触发 Fody 对 VideoInfo.OwnerExt 注入的 PropertyChanged，界面才能刷新粉丝数。
                        VideoInfo.OwnerExt = new VideoDetailOwnerExtModel()
                        {
                            Fans = userData.data.Follower
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("get userCard error", ex);
            }
        }

        /// <summary>
        /// 查询用户的点赞/投币/收藏状态(Web端详情接口不含这些数据, 登录后单独补齐)
        /// </summary>
        private async Task GetUserVideoStates()
        {
            try
            {
                if (!SettingService.Account.Logined || VideoInfo == null)
                {
                    return;
                }

                VideoInfo.ReqUser ??= new VideoDetailReqUserViewModel();

                var aid = VideoInfo.Aid;
                var bvid = VideoInfo.Bvid;
                var likeTask = videoAPI.HasLike(aid, bvid).Request();
                var coinTask = videoAPI.HasCoin(aid, bvid).Request();
                var favTask = videoAPI.HasFav(aid, bvid).Request();
                await Task.WhenAll(likeTask, coinTask, favTask);

                if (likeTask.Result.status)
                {
                    var data = await likeTask.Result.GetData<int>();
                    if (data != null && data.success)
                    {
                        VideoInfo.ReqUser.Like = data.data == 1 ? 1 : 0;
                    }
                }

                if (coinTask.Result.status)
                {
                    var data = await coinTask.Result.GetData<JObject>();
                    if (data != null && data.success && data.data != null && data.data["multiply"] != null)
                    {
                        VideoInfo.ReqUser.Coin = data.data["multiply"].ToObject<int>() > 0 ? 1 : 0;
                    }
                }

                if (favTask.Result.status)
                {
                    var data = await favTask.Result.GetData<JObject>();
                    if (data != null && data.success && data.data != null && data.data["favoured"] != null)
                    {
                        VideoInfo.ReqUser.Favorite = data.data["favoured"].ToObject<bool>() ? 1 : 0;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("获取用户点赞/投币/收藏状态失败", ex);
            }
        }

        public async Task<bool> AttentionUP(string mid, int mode)
        {
            if (!SettingService.Account.Logined && !await NotificationShowExtensions.ShowLoginDialog())
            {
                NotificationShowExtensions.ShowMessageToast("请先登录后再操作");
                return false;
            }

            try
            {
                var results = await videoAPI.Attention(mid, mode.ToString()).Request();
                if (results.status)
                {
                    var data = await results.GetJson<ApiDataModel<JObject>>();

                    if (data.success)
                    {

                        NotificationShowExtensions.ShowMessageToast("操作成功");
                        return true;
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast(data.message);
                        return false;
                    }
                }
                else
                {
                    NotificationShowExtensions.ShowMessageToast(results.message);
                    return false;
                }
            }
            catch (Exception ex)
            {
                var handel = HandelError<object>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
                return false;
            }
        }

        public async Task UpdateFav(string avid, bool favDefault = false)
        {
            if (!SettingService.Account.Logined && !await NotificationShowExtensions.ShowLoginDialog())
            {
                NotificationShowExtensions.ShowMessageToast("请先登录后再操作");
                return;
            }

            try
            {
                if (MyFavorite == null || ExistFavIdList == null)
                {
                    // 收藏夹列表尚未准备好时，先补拉一次，避免空集合直接进入更新逻辑。
                    await LoadFavorite(avid);
                }

                if (MyFavorite == null || ExistFavIdList == null)
                {
                    throw new CustomizedErrorException("收藏夹数据尚未加载完成，请稍后重试");
                }

                var newIdList = new List<string>();

                var defaultUseFav = SettingService.GetValue(SettingConstants.UI.DEFAULT_USE_FAV,
                    SettingConstants.UI.DEFAULT_USE_FAV_VALUE);
                if (!favDefault)
                    newIdList = MyFavorite.Where(x => x.IsFav).Select(x => x.Id).ToList();
                else
                    newIdList.Add(MyFavorite.First(x => x.Title == defaultUseFav).Id);

                var delIdList = ExistFavIdList.Except(newIdList).ToList();
                var addIdList = newIdList.Except(ExistFavIdList).ToList();
                var results = await favoriteAPI.UpdateFavorite(addIdList, delIdList, avid).Request();
                if (!results.status)
                    throw new CustomizedErrorException(results.message);
                var data = await results.GetJson<ApiDataModel<JObject>>();
                if (!data.success)
                    throw new CustomizedErrorException(data.message);
                if (newIdList.Count != 0 && VideoInfo.ReqUser.Favorite == 0)
                {
                    VideoInfo.ReqUser.Favorite = 1;
                    VideoInfo.Stat.Favorite += 1;
                }
                else if (VideoInfo.ReqUser.Favorite == 1 && newIdList.Count == 0)
                {
                    VideoInfo.ReqUser.Favorite = 0;
                    VideoInfo.Stat.Favorite -= 1;
                }

                if (!string.IsNullOrEmpty(data.data["toast"]?.ToString()))
                    throw new CustomizedErrorException(data.data["toast"].ToString());
                NotificationShowExtensions.ShowMessageToast("操作成功");
                //立即刷新可能导致取到旧数据
                await Task.Delay(500);
                await LoadFavorite(avid);
            }
            catch (CustomizedErrorException ex)
            {
                _logger.Error(ex.Message, ex);
                NotificationShowExtensions.ShowMessageToast(ex.Message);
            }
            catch (Exception ex)
            {
                var handel = HandelError<object>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
            }
        }

        public async Task<string> GetPlayUrl()
        {
            try
            {
                var results = await PlayerAPI.VideoPlayUrl(VideoInfo.Aid, VideoInfo.Pages[0].Cid, 80, false).Request();
                if (results.status)
                {
                    var data = await results.GetJson<ApiDataModel<JObject>>();
                    if (data.success)
                    {
                        return data.data["durl"][0]["url"].ToString();
                    }
                    else
                    {
                        NotificationShowExtensions.ShowMessageToast(data.message);
                        return "";
                    }
                }
                else
                {
                    NotificationShowExtensions.ShowMessageToast(results.message);
                    return "";
                }
            }
            catch (Exception ex)
            {

                var handel = HandelError<string>(ex);
                NotificationShowExtensions.ShowMessageToast(handel.message);
                return "";
            }
        }

        public void Dispose()
        {
            if (m_sponsorBlockService == null) return;
            m_sponsorBlockService?.RemoveSponsorBlockCache(VideoInfo.Bvid);
        }

        #endregion
    }
}
