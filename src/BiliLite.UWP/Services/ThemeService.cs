using BiliLite.Extensions;
using BiliLite.Models.Attributes;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Settings;
using MicaForUWP.Media;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace BiliLite.Services
{
	[RegisterSingletonUIServiceAttribute]
	public class ThemeService
	{
		private static readonly Color DefaultLightTabUnselectedColor = Color.FromArgb(0x1A, 0x33, 0x33, 0x33);
		private static readonly Color DefaultDarkTabUnselectedColor = Color.FromArgb(0x1A, 0xCF, 0xCF, 0xCF);
		private static readonly Color DefaultLightTabUnselectedForeground = Color.FromArgb(0xCC, 0x00, 0x00, 0x00);
		private static readonly Color DefaultDarkTabUnselectedForeground = Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF);
		private static readonly Color DefaultLightHoverColor = Color.FromArgb(0x14, 0x00, 0x00, 0x00);
		private static readonly Color DefaultDarkHoverColor = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
		private static readonly Color DefaultLightPressedColor = Color.FromArgb(0x24, 0x00, 0x00, 0x00);
		private static readonly Color DefaultDarkPressedColor = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
		private static readonly Color InactiveLightBlendBase = Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3);
		private static readonly Color InactiveDarkBlendBase = Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B);

		private readonly ResourceDictionary m_defaultColorsResource = App.Current.Resources.MergedDictionaries.FirstOrDefault(x => x.Source.AbsoluteUri.Contains("Colors.xaml"));
		private readonly XamlControlsResources m_accentColorsResource = GetXamlControlsResources();
		private readonly Frame rootFrame = Window.Current.Content as Frame;
		private readonly SettingSqlService m_settingSqlService;
		private readonly UISettings m_uiSettings = new();
		private readonly CoreDispatcher m_uiDispatcher = Window.Current?.Dispatcher;
		private readonly object m_lightPageBackgroundBrush;
		private readonly object m_darkPageBackgroundBrush;
		private readonly BackdropMicaBrush m_lightTitleBarNeutralMicaBrush;
		private readonly BackdropMicaBrush m_darkTitleBarNeutralMicaBrush;
		private readonly BackdropMicaBrush m_lightTitleBarAccentMicaBrush;
		private readonly BackdropMicaBrush m_darkTitleBarAccentMicaBrush;
		private readonly SolidColorBrush m_lightTitleBarSolidBrush = new(Colors.Transparent);
		private readonly SolidColorBrush m_darkTitleBarSolidBrush = new(Colors.Transparent);
		private readonly SolidColorBrush m_lightTabStripDefaultBrush = new(DefaultLightTabUnselectedColor);
		private readonly SolidColorBrush m_darkTabStripDefaultBrush = new(DefaultDarkTabUnselectedColor);
		private readonly SolidColorBrush m_transparentBrush = new(Colors.Transparent);

		private ElementTheme m_theme;
		private Color? m_currentAccentColor;
		private Color? m_pageBackgroundColor;
		private BackgroundSource m_micaBackgroundSource;
		private bool m_enableMicaBackground;
		private bool m_enableTitleBarAccentColor;
		private bool m_transparentTitleBarOnly;
		private bool m_isWindowActive = true;

		public ResourceDictionary DefaultThemeResource => m_theme == ElementTheme.Light
			? m_defaultColorsResource.ThemeDictionaries["Light"] as ResourceDictionary
			: m_defaultColorsResource.ThemeDictionaries["Dark"] as ResourceDictionary;

		public ResourceDictionary AccentThemeResource => m_accentColorsResource?.MergedDictionaries?.FirstOrDefault();

		private static XamlControlsResources GetXamlControlsResources()
		{
			var winVersion = ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 14) ? "Win11" : "Win10";
			var appResourceDictionary = App.Current.Resources.MergedDictionaries.FirstOrDefault(x => x.Source.AbsoluteUri.Contains($"{winVersion}.xaml"));
			var xamlControlsResources = appResourceDictionary.MergedDictionaries.OfType<XamlControlsResources>().FirstOrDefault();
			return xamlControlsResources;
		}

		public ThemeService(SettingSqlService settingSqlService)
		{
			m_settingSqlService = settingSqlService;
			// 保存默认的背景笔刷，用于恢复默认背景色
			m_lightPageBackgroundBrush = GetThemeResource("Light", "PageBackgroundMicaBrush");
			m_darkPageBackgroundBrush = GetThemeResource("Dark", "PageBackgroundMicaBrush");
			m_lightTitleBarNeutralMicaBrush = CreateNeutralTitleBarMicaBrush(Colors.White);
			m_darkTitleBarNeutralMicaBrush = CreateNeutralTitleBarMicaBrush(Colors.Black);
			m_lightTitleBarAccentMicaBrush = CreateAccentTitleBarMicaBrush(Colors.White);
			m_darkTitleBarAccentMicaBrush = CreateAccentTitleBarMicaBrush(Colors.Black);

			m_micaBackgroundSource = (BackgroundSource)SettingService.GetValue<int>(
				SettingConstants.UI.MICA_BACKGROUND_SOURCE,
				SettingConstants.UI.DEFAULT_MICA_BACKGROUND_SOURCE);
			m_enableMicaBackground = SettingService.GetValue(
				SettingConstants.UI.ENABLE_MICA_BACKGROUND_SOURCE,
				SettingConstants.UI.DEFAULT_ENABLE_MICA_BACKGROUND_SOURCE);
			m_enableTitleBarAccentColor = SettingService.GetValue(
				SettingConstants.UI.ENABLE_TITLE_BAR_ACCENT_COLOR,
				SettingConstants.UI.DEFAULT_ENABLE_TITLE_BAR_ACCENT_COLOR);
			m_transparentTitleBarOnly = SettingService.GetValue(
				SettingConstants.UI.TRANSPARENT_TITLE_BAR_ONLY,
				SettingConstants.UI.DEFAULT_TRANSPARENT_TITLE_BAR_ONLY);

			if (rootFrame != null)
				rootFrame.RequestedTheme =
					m_theme = (ElementTheme)SettingService.GetValue<int>(SettingConstants.UI.THEME, 0);
			if (m_theme == ElementTheme.Default)
			{
				m_theme = (ElementTheme)(App.Current.RequestedTheme + 1);
			}

			if (Window.Current != null)
			{
				Window.Current.Activated += CurrentWindow_Activated;
			}
			m_uiSettings.ColorValuesChanged += UISettings_ColorValuesChanged;
		}

		private static BackdropMicaBrush CreateNeutralTitleBarMicaBrush(Color tintAndFallbackColor)
		{
			return new BackdropMicaBrush
			{
				BackgroundSource = BackgroundSource.WallpaperBackdrop,
				FallbackColor = tintAndFallbackColor,
				LuminosityOpacity = 0.8,
				TintColor = tintAndFallbackColor,
				TintOpacity = 0,
				AlwaysUseFallback = false
			};
		}

		private static BackdropMicaBrush CreateAccentTitleBarMicaBrush(Color fallbackColor)
		{
			return new BackdropMicaBrush
			{
				BackgroundSource = BackgroundSource.WallpaperBackdrop,
				FallbackColor = fallbackColor,
				LuminosityOpacity = 0.85,
				TintColor = fallbackColor,
				TintOpacity = 0.65,
				AlwaysUseFallback = false
			};
		}

		private void CurrentWindow_Activated(object sender, WindowActivatedEventArgs e)
		{
			var isActive = e.WindowActivationState != CoreWindowActivationState.Deactivated;
			if (m_isWindowActive == isActive) return;
			m_isWindowActive = isActive;

			// 仅原地更新已存在笔刷的属性，避免切窗时触发 RefreshTheme 导致界面闪烁
			UpdateTitleBarBrushValuesInPlace();
		}

		private async void UISettings_ColorValuesChanged(UISettings sender, object args)
		{
			if (m_uiDispatcher == null) return;
			await m_uiDispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
			{
				if (SettingService.GetValue<int>(SettingConstants.UI.THEME, 0) == 0)
				{
					m_theme = (ElementTheme)(App.Current.RequestedTheme + 1);
				}

				if (m_currentAccentColor == null && m_enableTitleBarAccentColor)
				{
					UpdateTitleBarBrushValuesInPlace();
					UpdateSystemTitleBar();
				}
			});
		}

		public Color GetEffectiveAccentColor()
		{
			return m_currentAccentColor ?? m_uiSettings.GetColorValue(UIColorType.Accent);
		}

		public void InitTitleBar()
		{
			m_enableTitleBarAccentColor = SettingService.GetValue(
				SettingConstants.UI.ENABLE_TITLE_BAR_ACCENT_COLOR,
				SettingConstants.UI.DEFAULT_ENABLE_TITLE_BAR_ACCENT_COLOR);
			m_transparentTitleBarOnly = SettingService.GetValue(
				SettingConstants.UI.TRANSPARENT_TITLE_BAR_ONLY,
				SettingConstants.UI.DEFAULT_TRANSPARENT_TITLE_BAR_ONLY);

			ApplyAllAppearanceResources(isNeedRefreshTheme: false);
			UpdateSystemTitleBar();
		}

		public void InitAccentColor()
		{
			var themeColorIndex = SettingService.GetValue<int>(SettingConstants.UI.THEME_COLOR, SettingConstants.UI.DEFAULT_THEME_COLOR);
			if (themeColorIndex < 0)
			{
				// 系统色彩
				SetColor(null, false);
			}
			else
			{
				// 根据索引选择自带色彩
				var colors = GetColorMenu();
				if (themeColorIndex >= colors.Count) themeColorIndex = SettingConstants.UI.DEFAULT_THEME_COLOR;
				var selectedItem = colors[themeColorIndex];
				SetColor(selectedItem.Color, false);
			}
		}

		public void InitMicaBrushBackgroundSource()
		{
			m_micaBackgroundSource = (BackgroundSource)SettingService.GetValue<int>(
				SettingConstants.UI.MICA_BACKGROUND_SOURCE,
				SettingConstants.UI.DEFAULT_MICA_BACKGROUND_SOURCE);
			m_enableMicaBackground = SettingService.GetValue(
				SettingConstants.UI.ENABLE_MICA_BACKGROUND_SOURCE,
				SettingConstants.UI.DEFAULT_ENABLE_MICA_BACKGROUND_SOURCE);
			m_transparentTitleBarOnly = SettingService.GetValue(
				SettingConstants.UI.TRANSPARENT_TITLE_BAR_ONLY,
				SettingConstants.UI.DEFAULT_TRANSPARENT_TITLE_BAR_ONLY);

			ApplyAllAppearanceResources(isNeedRefreshTheme: false);
		}

		public void InitStyle()
		{

		}

		/// <summary>
		/// 应用自定义界面字体
		/// 必须在页面加载前调用，已加载的控件不会重新解析字体资源，修改后需重启生效
		/// </summary>
		public void InitFontFamily()
		{
			var fontFamilyName = SettingService.GetValue<string>(SettingConstants.UI.FONT_FAMILY, "");
			if (rootFrame == null || string.IsNullOrWhiteSpace(fontFamilyName)) return;

			try
			{
				var fontFamily = new FontFamily(fontFamilyName.Trim());
				rootFrame.FontFamily = fontFamily;
				// WinUI 控件样式里写死了 {ThemeResource ContentControlThemeFontFamily}，
				// 只设置 Frame 字体覆盖不到按钮、列表项、导航等控件，这里在应用资源里覆盖同名资源
				App.Current.Resources["ContentControlThemeFontFamily"] = fontFamily;
			}
			catch (Exception)
			{
				// 字体无效时保持默认字体
			}
		}

		/// <summary>
		/// 应用自定义页面背景颜色，未设置时保持默认（跟随系统材质）
		/// </summary>
		public void InitPageBackgroundColor()
		{
			var colorText = SettingService.GetValue<string>(SettingConstants.UI.PAGE_BACKGROUND_COLOR, "");
			if (string.IsNullOrWhiteSpace(colorText)) return;

			try
			{
				SetPageBackgroundColor(Microsoft.Toolkit.Uwp.Helpers.ColorHelper.ToColor(colorText), false);
			}
			catch (Exception)
			{
				// 颜色值异常时保持默认背景
			}
		}

		/// <summary>
		/// 设置页面背景颜色，颜色为空时恢复默认的背景材质
		/// </summary>
		public void SetPageBackgroundColor(Color? color, bool isNeedRefreshTheme = true)
		{
			m_pageBackgroundColor = color;
			ApplyAllAppearanceResources(isNeedRefreshTheme);
		}

		public void SetTitleBarAccentColor(bool enable, bool isNeedRefreshTheme = true)
		{
			m_enableTitleBarAccentColor = enable;
			SettingService.SetValue(SettingConstants.UI.ENABLE_TITLE_BAR_ACCENT_COLOR, enable);
			ApplyAllAppearanceResources(isNeedRefreshTheme);
			UpdateSystemTitleBar();
		}

		public void SetTransparentTitleBarOnly(bool enable, bool isNeedRefreshTheme = true)
		{
			m_transparentTitleBarOnly = enable;
			SettingService.SetValue(SettingConstants.UI.TRANSPARENT_TITLE_BAR_ONLY, enable);
			ApplyAllAppearanceResources(isNeedRefreshTheme);
			UpdateSystemTitleBar();
		}

		private object GetThemeResource(string themeKey, string key)
		{
			if (m_defaultColorsResource?.ThemeDictionaries == null) return null;
			if (!m_defaultColorsResource.ThemeDictionaries.ContainsKey(themeKey)) return null;
			if (!(m_defaultColorsResource.ThemeDictionaries[themeKey] is ResourceDictionary themeDictionary)) return null;
			return themeDictionary.ContainsKey(key)
				? themeDictionary[key]
				: null;
		}

		private void SetThemeResource(string themeKey, string key, object value)
		{
			if (value == null) return;
			if (m_defaultColorsResource?.ThemeDictionaries == null) return;
			if (!m_defaultColorsResource.ThemeDictionaries.ContainsKey(themeKey)) return;
			if (!(m_defaultColorsResource.ThemeDictionaries[themeKey] is ResourceDictionary themeDictionary)) return;
			themeDictionary[key] = value;
		}

		private void SetThemeSolidBrushColor(string themeKey, string key, Color color)
		{
			if (GetThemeResource(themeKey, key) is SolidColorBrush brush)
			{
				brush.Color = color;
			}
			else
			{
				SetThemeResource(themeKey, key, new SolidColorBrush(color));
			}
		}

		private void ApplyAllAppearanceResources(bool isNeedRefreshTheme)
		{
			var isTitleBarOnlyTransparent = m_enableMicaBackground && m_transparentTitleBarOnly;

			ApplyAppearanceForTheme("Light", isDark: false, isTitleBarOnlyTransparent);
			ApplyAppearanceForTheme("Dark", isDark: true, isTitleBarOnlyTransparent);

			UpdateTitleBarBrushValuesInPlace();

			if (isNeedRefreshTheme)
				RefreshTheme();
		}

		private void ApplyAppearanceForTheme(string themeKey, bool isDark, bool isTitleBarOnlyTransparent)
		{
			var defaultPageBrush = isDark ? m_darkPageBackgroundBrush : m_lightPageBackgroundBrush;
			var neutralTitleMicaBrush = isDark ? m_darkTitleBarNeutralMicaBrush : m_lightTitleBarNeutralMicaBrush;
			var accentTitleMicaBrush = isDark ? m_darkTitleBarAccentMicaBrush : m_lightTitleBarAccentMicaBrush;
			var titleSolidBrush = isDark ? m_darkTitleBarSolidBrush : m_lightTitleBarSolidBrush;
			var tabStripDefaultBrush = isDark ? m_darkTabStripDefaultBrush : m_lightTabStripDefaultBrush;

			// 1. 内容区背景笔刷（PageBackgroundMicaBrush）
			if (defaultPageBrush is BackdropMicaBrush pageMicaBrush)
			{
				pageMicaBrush.BackgroundSource = m_micaBackgroundSource;
				pageMicaBrush.AlwaysUseFallback = !m_enableMicaBackground || isTitleBarOnlyTransparent;
			}

			object activePageBrush = m_pageBackgroundColor.HasValue
				? new SolidColorBrush(m_pageBackgroundColor.Value)
				: defaultPageBrush;
			SetThemeResource(themeKey, "PageBackgroundMicaBrush", activePageBrush);

			// 2. 透明顶部材质配置（标题栏、选项卡栏与首页菜单栏）
			neutralTitleMicaBrush.BackgroundSource = m_micaBackgroundSource;
			neutralTitleMicaBrush.AlwaysUseFallback = false;
			accentTitleMicaBrush.BackgroundSource = m_micaBackgroundSource;

			// 3. 首页背景笔刷（透出 NavigationView 顶部菜单栏；下方内容 Frame 由子页的 PageBackgroundMicaBrush 覆盖）
			SetThemeResource(themeKey, "HomePageBackgroundBrush",
				isTitleBarOnlyTransparent ? (object)neutralTitleMicaBrush : activePageBrush);

			// 4. 标签栏底层笔刷（选中标签透出的区域）
			SetThemeResource(themeKey, "TitleBarTabStripBackgroundBrush",
				isTitleBarOnlyTransparent ? (object)neutralTitleMicaBrush : m_transparentBrush);

			// 5. 标题栏背景 & 未选中标签/空白拖拽区背景
			if (m_enableTitleBarAccentColor && isTitleBarOnlyTransparent)
			{
				SetThemeResource(themeKey, "TitleBarBackgroundBrush", accentTitleMicaBrush);
				SetThemeResource(themeKey, "TabViewRightContentPresenterColor", accentTitleMicaBrush);
				SetThemeResource(themeKey, "TabViewLayoutRootBackground", accentTitleMicaBrush);
			}
			else if (m_enableTitleBarAccentColor)
			{
				SetThemeResource(themeKey, "TitleBarBackgroundBrush", titleSolidBrush);
				SetThemeResource(themeKey, "TabViewRightContentPresenterColor", titleSolidBrush);
				SetThemeResource(themeKey, "TabViewLayoutRootBackground", titleSolidBrush);
			}
			else if (isTitleBarOnlyTransparent)
			{
				SetThemeResource(themeKey, "TitleBarBackgroundBrush", neutralTitleMicaBrush);
				SetThemeResource(themeKey, "TabViewRightContentPresenterColor", tabStripDefaultBrush);
				SetThemeResource(themeKey, "TabViewLayoutRootBackground", tabStripDefaultBrush);
			}
			else
			{
				SetThemeResource(themeKey, "TitleBarBackgroundBrush", m_transparentBrush);
				SetThemeResource(themeKey, "TabViewRightContentPresenterColor", tabStripDefaultBrush);
				SetThemeResource(themeKey, "TabViewLayoutRootBackground", tabStripDefaultBrush);
			}
		}

		private void UpdateTitleBarBrushValuesInPlace()
		{
			var accent = GetEffectiveAccentColor();
			UpdateTitleBarBrushValuesForTheme("Light", isDark: false, accent);
			UpdateTitleBarBrushValuesForTheme("Dark", isDark: true, accent);
		}

		private void UpdateTitleBarBrushValuesForTheme(string themeKey, bool isDark, Color accent)
		{
			var inactiveBlendBase = isDark ? InactiveDarkBlendBase : InactiveLightBlendBase;
			var titleSolidBrush = isDark ? m_darkTitleBarSolidBrush : m_lightTitleBarSolidBrush;
			var accentTitleMicaBrush = isDark ? m_darkTitleBarAccentMicaBrush : m_lightTitleBarAccentMicaBrush;

			if (m_enableTitleBarAccentColor)
			{
				var effectiveBg = m_isWindowActive
					? accent
					: accent.BlendWith(inactiveBlendBase, 0.20);

				titleSolidBrush.Color = effectiveBg;

				accentTitleMicaBrush.TintColor = accent;
				accentTitleMicaBrush.FallbackColor = effectiveBg;
				accentTitleMicaBrush.AlwaysUseFallback = !m_isWindowActive;

				var contrastFg = accent.GetContrastForegroundColor();
				var effectiveFg = m_isWindowActive ? contrastFg : contrastFg.WithAlpha(0xB3);
				var isWhiteFg = contrastFg == Colors.White;

				SetThemeSolidBrushColor(themeKey, "TitleBarForegroundBrush", effectiveFg);
				SetThemeSolidBrushColor(themeKey, "TitleBarTabUnselectedForegroundBrush", effectiveFg);
				SetThemeSolidBrushColor(themeKey, "TitleBarButtonHoverBackgroundBrush",
					isWhiteFg ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
				SetThemeSolidBrushColor(themeKey, "TitleBarButtonPressedBackgroundBrush",
					isWhiteFg ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x33, 0x00, 0x00, 0x00));
			}
			else
			{
				titleSolidBrush.Color = Colors.Transparent;

				var defaultFg = isDark ? Colors.White : Colors.Black;
				var defaultTabFg = isDark ? DefaultDarkTabUnselectedForeground : DefaultLightTabUnselectedForeground;

				SetThemeSolidBrushColor(themeKey, "TitleBarForegroundBrush",
					m_isWindowActive ? defaultFg : defaultFg.WithAlpha(0x99));
				SetThemeSolidBrushColor(themeKey, "TitleBarTabUnselectedForegroundBrush",
					m_isWindowActive ? defaultTabFg : defaultTabFg.WithAlpha(0x80));
				SetThemeSolidBrushColor(themeKey, "TitleBarButtonHoverBackgroundBrush",
					isDark ? DefaultDarkHoverColor : DefaultLightHoverColor);
				SetThemeSolidBrushColor(themeKey, "TitleBarButtonPressedBackgroundBrush",
					isDark ? DefaultDarkPressedColor : DefaultLightPressedColor);
			}
		}

		private void UpdateSystemTitleBar()
		{
			Color? accentColor = m_enableTitleBarAccentColor ? GetEffectiveAccentColor() : null;
			AppExtensions.HandleTitleTheme(accentColor);
		}

		public void SetTheme(ElementTheme theme)
		{
			m_theme = theme;
			if (m_theme == ElementTheme.Default)
			{
				m_theme = (ElementTheme)(App.Current.RequestedTheme + 1);
			}
			SettingService.SetValue(SettingConstants.UI.THEME, (int)theme);
			if (rootFrame != null)
			{
				rootFrame.RequestedTheme = theme switch
				{
					ElementTheme.Light => ElementTheme.Light,
					ElementTheme.Dark => ElementTheme.Dark,
					_ => ElementTheme.Default,
				};
			}
			UpdateTitleBarBrushValuesInPlace();
			UpdateSystemTitleBar();
		}

		public void SetColor(Color? color = null, bool isNeedRefreshTheme = true)
		{
			m_currentAccentColor = color;
			if (color.HasValue)
			{
				AccentThemeResource["SystemAccentColor"] = color;
			}
			else
			{
				AccentThemeResource["SystemAccentColor"] = m_uiSettings.GetColorValue(UIColorType.Accent);
				AccentThemeResource.Remove("SystemAccentColor");
			}

			UpdateTitleBarBrushValuesInPlace();
			if (m_enableTitleBarAccentColor)
			{
				UpdateSystemTitleBar();
			}

			if (isNeedRefreshTheme)
				RefreshTheme();
		}

		public void SetMicaBrushBackgroundSource(BackgroundSource backgroundSource, bool alwaysUseFallback)
		{
			m_micaBackgroundSource = backgroundSource;
			m_enableMicaBackground = !alwaysUseFallback;
			ApplyAllAppearanceResources(isNeedRefreshTheme: true);
			UpdateSystemTitleBar();
		}

		/// <summary>
		/// 强制刷新主题
		/// </summary>
		/// <returns></returns>
		public void RefreshTheme()
		{
			if (rootFrame == null || Window.Current?.CoreWindow == null) return;
			Window.Current.CoreWindow.PointerCursor = new CoreCursor(CoreCursorType.Wait, 1);
			rootFrame.RequestedTheme = ElementTheme.Light;
			rootFrame.RequestedTheme = ElementTheme.Dark;
			rootFrame.RequestedTheme = (ElementTheme)SettingService.GetValue<int>(SettingConstants.UI.THEME, 0);
			Window.Current.CoreWindow.PointerCursor = new CoreCursor(CoreCursorType.Arrow, 1);
		}

		public List<ColorItemModel> GetDefaultThemeColorMenu()
		{
			return
			[
				new(true, "少女粉", "#D14E65", Microsoft.Toolkit.Uwp.Helpers.ColorHelper.ToColor("#D14E65")),
				new(false, "胖次蓝", "#0092D0", Microsoft.Toolkit.Uwp.Helpers.ColorHelper.ToColor("#0092D0")),
				new(false, "咸蛋黄", "#C5963C", Microsoft.Toolkit.Uwp.Helpers.ColorHelper.ToColor("#C5963C")),
				new(false, "早苗绿", "#5B8F30", Microsoft.Toolkit.Uwp.Helpers.ColorHelper.ToColor("#5B8F30")),
				new(false, "基佬紫", "#9664DB", Microsoft.Toolkit.Uwp.Helpers.ColorHelper.ToColor("#9664DB")),
				new(false, "绅士灰", "#6D8AA6", Microsoft.Toolkit.Uwp.Helpers.ColorHelper.ToColor("#6D8AA6")),
				new(false, "高能红", "#D63F41", Microsoft.Toolkit.Uwp.Helpers.ColorHelper.ToColor("#D63F41"))
			];
		}

		public List<ColorItemModel> GetColorMenu() => m_settingSqlService.GetValue(SettingConstants.UI.THEME_COLOR_MENU, GetDefaultThemeColorMenu());
	}
}
