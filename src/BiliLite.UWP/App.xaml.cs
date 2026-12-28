using BiliLite.Extensions;
using BiliLite.Extensions.Notifications;
using BiliLite.Models.Common;
using BiliLite.Models.Events;
using BiliLite.Pages;
using BiliLite.Services;
using FFmpegInteropX;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Toolkit.Uwp.Helpers;
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Graphics.Display;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace BiliLite
{
    /// <summary>
    /// 提供特定于应用程序的行为，以补充默认的应用程序类。
    /// </summary>
    sealed partial class App : Application, ILogProvider
    {
        private static readonly ILogger logger = GlobalLogger.FromCurrentType();
        private static IHost _host;

        public static IServiceProvider ServiceProvider { get => _host.Services; }

        /// <summary>
        /// 初始化单一实例应用程序对象。这是执行的创作代码的第一行，
        /// 已执行，逻辑上等同于 main() 或 WinMain()。
        /// </summary>
        public App()
        {
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            AppDomain.CurrentDomain.FirstChanceException += CurrentDomain_FirstChanceException; ;
            App.Current.UnhandledException += App_UnhandledException;
            // RegisterExceptionHandlingSynchronizationContext();
            FFmpegInteropLogging.SetLogLevel(LogLevel.Info);
            FFmpegInteropLogging.SetLogProvider(this);
            // SqlHelper.InitDB();
            LogService.Init();
            RegisterDanmakuEngineLog();
            RegisterService();
            OpenCCNET.ZhConverter.Initialize();
            // 注册Markdown自定义协议，需早于任何Markdown文本渲染
            MarkdownLinkExtensions.RegisterCustomSchemes();
            this.Suspending += OnSuspending;
            this.InitializeComponent();
        }

        private void CurrentDomain_FirstChanceException(object sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            logger.Log("错误发生", LogType.Trace, e.Exception);
        }

        /// <summary>
        /// 把 DirectX 弹幕引擎内部日志接到 NLog。
        /// 引擎自身在 Release 构建里不写 Debug 输出，只能靠这个回调把
        /// "初始化卡在哪一步 / SetSwapChain 是否成功 / 有没有真正出图" 记进日志。
        /// </summary>
        private static void RegisterDanmakuEngineLog()
        {
            DanmakuDirectX.DanmakuDiagnostics.LogSink = message =>
            {
                if (string.IsNullOrEmpty(message))
                {
                    return;
                }

                // 引擎会在错误行里带 [ERROR] 标记
                var type = message.IndexOf("[ERROR]", StringComparison.Ordinal) >= 0
                    ? LogType.Error
                    : LogType.Info;

                logger.Log(message, type, null, null, "DanmakuDirectX");
            };
        }

        private void CurrentDomain_UnhandledException(object sender, System.UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex)
            {
                logger.Log("程序运行出现错误", LogType.Error, ex);
            }
            else
            {
                logger.Log("程序运行出现错误:" + e.ExceptionObject, LogType.Error);
            }
        }

        private void RegisterExceptionHandlingSynchronizationContext()
        {
            ExceptionHandlingSynchronizationContext
                .Register()
                .UnhandledException += SynchronizationContext_UnhandledException;
        }

        private void SynchronizationContext_UnhandledException(object sender, AysncUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            try
            {
                if (e.Exception is NotImplementedException)
                {
                    logger.Log("功能未实现", LogType.Error, e.Exception);
                    NotificationShowExtensions.ShowMessageToast("功能未实现");
                }
                else
                {
                    logger.Log("程序运行出现错误", LogType.Error, e.Exception);
                    NotificationShowExtensions.ShowMessageToast("程序出现一个错误，已记录");
                }
            }
            catch (Exception)
            {
            }
        }
        private void App_UnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            try
            {
                if (e.Exception is NotImplementedException)
                {
                    logger.Log("功能未实现", LogType.Error, e.Exception);
                    NotificationShowExtensions.ShowMessageToast("功能未实现");
                }
                else
                {
                    LogUnhandledExceptionDetail(e.Exception, e.Message);
                    logger.Log("程序运行出现错误", LogType.Error, e.Exception);
                    NotificationShowExtensions.ShowMessageToast("程序出现一个错误，已记录");
                }
            }
            catch (Exception)
            {
            }

        }

        /// <summary>
        /// 未处理异常定位用：UWP 会把原生/XAML 侧返回的错误（如 E_INVALIDARG 对应的
        /// “Value does not fall within the expected range.”）投成没有托管堆栈的异常，
        /// 原来只记 Message 无法判断是哪一层抛的，这里补上 HResult、异常类型和堆栈有无。
        /// </summary>
        private static void LogUnhandledExceptionDetail(Exception ex, string eventMessage = null)
        {
            if (ex == null)
            {
                logger.Error($"未处理异常详情: Exception 为 null, EventMessage={eventMessage}");
                return;
            }

            try
            {
                logger.Error(
                    $"未处理异常详情: HResult=0x{ex.HResult:X8}({ex.HResult}), Type={ex.GetType().FullName}, " +
                    $"HasStackTrace={!string.IsNullOrEmpty(ex.StackTrace)}, Source={ex.Source}, TargetSite={ex.TargetSite?.Name}, " +
                    $"Inner={ex.InnerException?.GetType().Name}:{ex.InnerException?.Message}, EventMessage={eventMessage}");
            }
            catch (Exception logEx)
            {
                logger.Error("未处理异常详情记录失败:" + logEx.Message);
            }
        }

        public void Log(LogLevel level, string message)
        {
            logger.Trace($"FFmpeg ({level}): {message}");
        }
        /// <summary>
        /// 在应用程序由最终用户正常启动时进行调用。
        /// 将在启动应用程序以打开特定文件等情况下使用。
        /// </summary>
        /// <param name="e">有关启动请求和过程的详细信息。</param>
        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {

            Navigation(e.Arguments, e.PrelaunchActivated);
            await LogService.DeleteExpiredLogFile();
        }


        private async void Navigation(object arguments, bool prelaunch = false)
        {
            // We don't have ARM64 support of SYEngine.
            if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            {
                SYEngine.Core.Initialize();
            }

            await WebView2UserAgentProvider.InitializeAsync();

            try
            {
                var systemId = Windows.System.Profile.SystemIdentification.GetSystemIdForPublisher();
                var deviceId = Windows.Security.Cryptography.CryptographicBuffer.EncodeToHexString(systemId.Id).ToUpper();
                ApiHelper.deviceId = deviceId ?? "";
            }
            catch (Exception)
            {
            }

            await InitBili();

            // 恢复上次保存的窗口尺寸(需在窗口激活前调用),修复"重启应用"后窗口恢复默认大小的问题
            var windowSizeProvider = ServiceProvider.GetRequiredService<IWindowSizeProvider>();
            windowSizeProvider.Initialize();
            var windowSizeService = ServiceProvider.GetRequiredService<WindowSizeService>();
            windowSizeService.RestoreWindowSize();

            Frame rootFrame = Window.Current.Content as Frame;

            // 不要在窗口已包含内容时重复应用程序初始化，
            // 只需确保窗口处于活动状态
            if (rootFrame == null)
            {
                // 创建要充当导航上下文的框架，并导航到第一页
                rootFrame = new Frame();

                rootFrame.NavigationFailed += OnNavigationFailed;

                // 将框架放在当前窗口中
                Window.Current.Content = rootFrame;
            }

            var themeService = ServiceProvider.GetRequiredService<ThemeService>();

            // 界面字体必须在页面加载前应用，否则已加载的控件不会重新解析字体资源
            themeService.InitFontFamily();

            if (prelaunch == false)
            {
                if (rootFrame.Content == null)
                {
                    var mainPage = ServiceProvider.GetRequiredService<IMainPage>();
                    rootFrame.Content = mainPage;
                }

                var pageSaveService = ServiceProvider.GetRequiredService<PageSaveService>();
                await pageSaveService.HandleStartApp();

                if (arguments != null && !string.IsNullOrEmpty(arguments.ToString()))
                {
                    var url = arguments.ToString();

                    // 快捷方式冷启动标记：桌面快捷方式的 URL 必须带上该 query 参数，冷启动时才等待外壳布局完成再导航。
                    // 否则目标页面会在外壳尚未完成首帧布局时按 0 尺寸布局，之后不再触发重排，表现为内容区空白。
                    if (IsShortcutLaunch(url))
                    {
                        Window.Current.Activate();
                        await Task.Delay(500);
                        url = RemoveShortcutLaunchMark(url);
                    }

                    await MessageCenter.HandelUrl(url);
                }
                // 确保当前窗口处于活动状态
                Window.Current.Activate();

                // 窗口激活后按保存的应用视图尺寸精确校正一次,避免启动偏好与窗口边界语义不一致导致高度偏差
                windowSizeService.ApplySavedWindowSize();

                themeService.InitAccentColor();
                themeService.InitPageBackgroundColor();
                themeService.InitMicaBrushBackgroundSource();
                themeService.InitTitleBar();
                themeService.RefreshTheme();
                //themeService.InitStyle();

#if !DEBUG
                await BiliExtensions.CheckVersion(isSilentUpdateCheck:true);
#endif

                var tempFileService = ServiceProvider.GetRequiredService<TempFileService>();
                tempFileService.ClearTempFiles();

                // 启动时刷新动态磁贴
                _ = NotificationShowExtensions.ShowTile();
            }
        }

        /// <summary>
        /// 桌面快捷方式冷启动标记参数，快捷方式 URL 必须带上它，例如
        /// bilibili://space.bilibili.com/266765166?shortcut=1
        /// </summary>
        private const string ShortcutLaunchQueryKey = "shortcut";

        /// <summary>
        /// 是否为带冷启动标记的快捷方式链接
        /// </summary>
        private static bool IsShortcutLaunch(string url)
        {
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return false;
            }

            var query = uri.Query;
            if (string.IsNullOrEmpty(query))
            {
                return false;
            }

            return GetQueryValue(uri, ShortcutLaunchQueryKey) != null;
        }

        /// <summary>
        /// 去掉冷启动标记参数，避免影响后续链接解析
        /// </summary>
        private static string RemoveShortcutLaunchMark(string url)
        {
            var queryIndex = url.IndexOf('?');
            if (queryIndex < 0)
            {
                return url;
            }

            var baseUrl = url.Substring(0, queryIndex);
            var parameters = url.Substring(queryIndex + 1).Split('&');
            var remain = "";
            foreach (var parameter in parameters)
            {
                var key = parameter.Split('=')[0];
                if (string.Equals(key, ShortcutLaunchQueryKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (parameter.Length == 0)
                {
                    continue;
                }

                remain = remain.Length == 0 ? parameter : remain + "&" + parameter;
            }

            return remain.Length == 0 ? baseUrl : baseUrl + "?" + remain;
        }

        private static string GetQueryValue(Uri uri, string key)
        {
            var query = uri.Query;
            if (string.IsNullOrEmpty(query))
            {
                return null;
            }

            foreach (var parameter in query.TrimStart('?').Split('&'))
            {
                var pair = parameter.Split('=');
                if (pair.Length > 0 && string.Equals(pair[0], key, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Length > 1 ? pair[1] : "";
                }
            }

            return null;
        }

        private async Task InitBili()
        {
            //首次运行设置首页的显示样式
            if (SystemInformation.IsFirstRun)
            {
                var display = DisplayInformation.GetForCurrentView();
                if (display.ScreenWidthInRawPixels >= 1920 && (display.ScreenWidthInRawPixels / display.ScreenHeightInRawPixels > 16 / 9))
                {
                    //如果屏幕分辨率大于16：9,设置为List
                    SettingService.SetValue<int>(SettingConstants.UI.RECMEND_DISPLAY_MODE, 1);
                    // // 当导航堆栈尚未还原时，导航到第一页，
                    // // 并通过将所需信息作为导航参数传入来配置参数
                    // bool loadState = args.PreviousExecutionState == ApplicationExecutionState.Terminated;
                    // ExtendedSplash extendedSplash = new(args.SplashScreen, loadState);
                    // rootFrame.Content = extendedSplash;
                    // Window.Current.Content = rootFrame;
                    // await Task.Delay(200); // 防止初始屏幕闪烁
                }
            }
            await AppHelper.SetRegions();
            await InitDb();

            try
            {
                var downloadService = ServiceProvider.GetRequiredService<DownloadService>();
                downloadService.LoadDownloading();
                downloadService.LoadDownloaded();
            }
            catch (Exception ex)
            {
                logger.Error("初始化加载下载视频错误", ex);
            }
            VideoPlayHistoryHelper.LoadABPlayHistories(true);

            //var pluginService = ServiceProvider.GetRequiredService<PluginService>();
            //await pluginService.Start();
        }

        private async Task InitDb()
        {
            var sqlMigrateService = ServiceProvider.GetRequiredService<SqlMigrateService>();
            await sqlMigrateService.MigrateDatabase();
        }

        /// <summary>
        /// 导航到特定页失败时调用
        /// </summary>
        ///<param name="sender">导航失败的框架</param>
        ///<param name="e">有关导航失败的详细信息</param>
        void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        /// <summary>
        /// 在将要挂起应用程序执行时调用。  在不知道应用程序
        /// 无需知道应用程序会被终止还是会恢复，
        /// 并让内存内容保持不变。
        /// </summary>
        /// <param name="sender">挂起的请求的源。</param>
        /// <param name="e">有关挂起请求的详细信息。</param>
        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            deferral.Complete();
        }

        protected override void OnActivated(IActivatedEventArgs args)
        {
            base.OnActivated(args);

            if (args.Kind == ActivationKind.Protocol)
            {
                ProtocolActivatedEventArgs eventArgs = args as ProtocolActivatedEventArgs;
                Navigation(eventArgs.Uri.AbsoluteUri, false);
            }

        }

        private void RegisterService()
        {
            try
            {
                var startup = new Startup();

                var hostBuilder = new HostBuilder()
                    .ConfigureServices(startup.ConfigureServices);
                _host = hostBuilder.Build();
            }
            catch (Exception ex)
            {
                logger.Error("Start Host Error", ex);
            }
        }

        protected override async void OnBackgroundActivated(BackgroundActivatedEventArgs args)
        {
            //base.OnBackgroundActivated(args);
            //IBackgroundTaskInstance taskInstance = args.TaskInstance;
            await NotificationShowExtensions.ShowTile();
        }
    }
}