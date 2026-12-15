using BiliLite.Extensions;
using BiliLite.Extensions.Notifications;
using BiliLite.Models.Common;
using BiliLite.Models.Events;
using BiliLite.Pages;
using BiliLite.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using CommunityToolkit.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Globalization;
using Windows.Graphics.Display;
using System.IO;

namespace BiliLite
{
    /// <summary>
    /// 提供特定于应用程序的行为，以补充默认的应用程序类。
    /// </summary>
    public sealed partial class App : Application
    {
        private static readonly ILogger logger = GlobalLogger.FromCurrentType();
        private static IHost _host;
        private static MainWindow? _window;

        public static IServiceProvider ServiceProvider { get => _host.Services; }

        public static MainWindow MainWindow { get => _window; }

        /// <summary>
        /// 初始化单一实例应用程序对象。这是执行的创作代码的第一行，
        /// 已执行，逻辑上等同于 main() 或 WinMain()。
        /// </summary>
        public App()
        {
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            AppDomain.CurrentDomain.FirstChanceException += CurrentDomain_FirstChanceException;
            this.UnhandledException += App_UnhandledException;
            // RegisterExceptionHandlingSynchronizationContext();

            LogService.Init();
            // 放在 InitializeComponent() 之前：App.xaml 里的资源一旦加载就按当时的语言解析了
            SetPrimaryLanguage();
            RegisterDanmakuEngineLog();
            RegisterService();

            var dir = AppContext.BaseDirectory;

            var dictDir = Path.Combine(dir, "Dictionary");
            var resDir = Path.Combine(dir, "JiebaResource");

            OpenCCNET.ZhConverter.Initialize(dictDir, resDir);

            this.InitializeComponent();
        }

        /// <summary>
        /// 强制把应用语言(以及由此决定的 XAML 文本语言/字体回退)钉在 zh-CN。
        /// 应用只有中文界面，但安装包同时声明了 en 语言(见 Package.appxmanifest 的 x-generate
        /// 与 Strings/en)，英文系统下应用语言会解析成 en-US，汉字在字体回退时会落到
        /// 日文(Yu Gothic UI)/繁中(Microsoft JhengHei)等非中文字体上，表现为大量文本字体异常。
        /// 必须在 InitializeComponent 之前调用，否则 App.xaml 里的资源已按旧语言加载。
        /// </summary>
        private static void SetPrimaryLanguage()
        {
            try
            {
                if (ApplicationLanguages.PrimaryLanguageOverride != "zh-CN")
                {
                    ApplicationLanguages.PrimaryLanguageOverride = "zh-CN";
                }
            }
            catch (Exception ex)
            {
                // 无包标识(unpackaged)等情况下该属性不可用，忽略即可，不影响启动
                logger.Log("设置应用语言为 zh-CN 失败", LogType.Error, ex);
            }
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

        private void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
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
                    LogUnhandledExceptionDetail(e.Exception);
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
        private static void LogUnhandledExceptionDetail(Exception ex)
        {
            if (ex == null)
            {
                logger.Error("未处理异常详情: Exception 为 null");
                return;
            }

            try
            {
                logger.Error(
                    $"未处理异常详情: HResult=0x{ex.HResult:X8}({ex.HResult}), Type={ex.GetType().FullName}, " +
                    $"HasStackTrace={!string.IsNullOrEmpty(ex.StackTrace)}, Source={ex.Source}, TargetSite={ex.TargetSite?.Name}, " +
                    $"Inner={ex.InnerException?.GetType().Name}:{ex.InnerException?.Message}");
            }
            catch (Exception logEx)
            {
                logger.Error("未处理异常详情记录失败:" + logEx.Message);
            }
        }

        /// <summary>
        /// 在应用程序由最终用户正常启动时进行调用。
        /// 将在启动应用程序以打开特定文件等情况下使用。
        /// </summary>
        /// <param name="args">有关启动请求和过程的详细信息。</param>
        protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            var splashWindow = new SplashWindow();
            splashWindow.Activate();

            _window = new MainWindow();
            await Navigation(args.Arguments, false);
            _window.Activate();
            splashWindow.Close();

            // 窗口激活后按保存的客户区尺寸精确校正一次,避免重启后高度偏差
            var windowSizeService = ServiceProvider.GetRequiredService<WindowSizeService>();
            windowSizeService.ApplySavedWindowSize();

            await LogService.DeleteExpiredLogFile();

#if !DEBUG
            await BiliExtensions.CheckVersion(null, isSilentUpdateCheck: true);
#endif
        }

        private async Task Navigation(object arguments, bool prelaunch = false)
        {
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

            WindowFrame rootFrame = _window.Content as WindowFrame;

            // 不要在窗口已包含内容时重复应用程序初始化，
            // 只需确保窗口处于活动状态
            if (rootFrame == null)
            {
                // 创建要充当导航上下文的框架，并导航到第一页
                rootFrame = new WindowFrame();
                rootFrame.CurrentWindow = _window;
                rootFrame.NavigationFailed += OnNavigationFailed;

                // 将框架放在当前窗口中
                _window.Content = rootFrame;
            }

            if (prelaunch == false)
            {
                // 窗口背景材质、自定义背景色和页面背景笔刷必须在页面加载前确定，
                // 否则已加载的页面不会重新解析 PageBackgroundMicaBrush
                var themeService = ServiceProvider.GetRequiredService<ThemeService>();
                themeService.InitSystemBackdrop();
                themeService.InitPageBackgroundColor();
                // 界面字体同样必须在页面加载前应用，否则已加载的控件不会重新解析字体资源
                themeService.InitFontFamily();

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

                //themeService.InitTitleBar();
                themeService.InitAccentColor();
                //themeService.InitStyle();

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
            ////首次运行设置首页的显示样式
            //if (SystemInformation.IsFirstRun)
            //{
            //   // WinUI 3 中获取显示信息的方式可能需要调整
            //   var display = DisplayInformation.GetForCurrentView();
            //   if (display.ScreenWidthInRawPixels >= 1920 && (display.ScreenWidthInRawPixels / display.ScreenHeightInRawPixels > 16 / 9))
            //   {
            //       SettingService.SetValue<int>(SettingConstants.UI.RECMEND_DISPLAY_MODE, 1);
            //       // // 当导航堆栈尚未还原时，导航到第一页，
            //       // // 并通过将所需信息作为导航参数传入来配置参数
            //       // bool loadState = args.PreviousExecutionState == ApplicationExecutionState.Terminated;
            //       // ExtendedSplash extendedSplash = new(args.SplashScreen, loadState);
            //       // rootFrame.Content = extendedSplash;
            //       // Window.Current.Content = rootFrame;
            //       // await Task.Delay(200); // 防止初始屏幕闪烁
            //   }
            //}

            await AppHelper.SetRegions();
            await InitDb();

            try
            {
                var downloadService = ServiceProvider.GetRequiredService<DownloadService>();
                //downloadService.LoadDownloading();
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

        // WinUI 3 中移除了 Suspending 事件，需要调整应用生命周期管理
        // 可以考虑使用其他方式处理应用状态保存


        //protected override void OnActivated(IActivatedEventArgs args)
        //{
        //    base.OnActivated(args);

        //    if (args.Kind == ActivationKind.Protocol)
        //    {
        //        ProtocolActivatedEventArgs eventArgs = args as ProtocolActivatedEventArgs;
        //        Navigation(eventArgs.Uri.AbsoluteUri, false);
        //    }
        //}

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

        // WinUI 3 中背景激活的处理方式不同
        // protected override async void OnBackgroundActivated(BackgroundActivatedEventArgs args)
        // {
        //     await NotificationShowExtensions.ShowTile();
        // }
    }
}
