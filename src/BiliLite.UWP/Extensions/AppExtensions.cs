using BiliLite.Models.Common;
using BiliLite.Services;
using System;
using System.Collections.Generic;
using Windows.ApplicationModel.Core;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace BiliLite.Extensions
{
    public static class AppExtensions
    {
        private static readonly UISettings uISettings = new();
        private static bool _isEventsSubscribed;
        private static Color? _activeTitleBarAccentColor;
        private static CoreDispatcher _uiDispatcher;

        private static readonly Dictionary<ElementTheme, Action<ApplicationViewTitleBar>> _handleTitleThemeActions
            = new()
            {
                {
                    ElementTheme.Default, (titleBar) =>
                    {
                        titleBar.ButtonForegroundColor = uISettings.GetColorValue(UIColorType.Foreground);
                    }
                },
                { ElementTheme.Light, HandleTitleLightTheme },
                { ElementTheme.Dark, HandleTitleDarkTheme },
            };

        private static void HandleTitleLightTheme(ApplicationViewTitleBar titleBar) => titleBar.ButtonForegroundColor = Colors.Black;
        private static void HandleTitleDarkTheme(ApplicationViewTitleBar titleBar) => titleBar.ButtonForegroundColor = Colors.White;

        public static void HandleTitleTheme(Color? titleBarAccentColor = null)
        {
            _activeTitleBarAccentColor = titleBarAccentColor;

            var coreTitleBar = CoreApplication.GetCurrentView().TitleBar;
            coreTitleBar.ExtendViewIntoTitleBar = true;

            var appView = ApplicationView.GetForCurrentView();
            var titleBar = appView.TitleBar;
            titleBar.ButtonBackgroundColor = appView.IsFullScreenMode
                ? (titleBarAccentColor ?? uISettings.GetColorValue(UIColorType.Accent))
                : Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

            var rootFrame = Window.Current?.Content as Frame;
            if (rootFrame != null)
            {
                var theme = rootFrame.RequestedTheme = (ElementTheme)SettingService.GetValue<int>(SettingConstants.UI.THEME, 0);
                ApplyTitleBarButtonColors(titleBar, theme, titleBarAccentColor);
            }
            else
            {
                var theme = (ElementTheme)SettingService.GetValue<int>(SettingConstants.UI.THEME, 0);
                ApplyTitleBarButtonColors(titleBar, theme, titleBarAccentColor);
            }

            if (!_isEventsSubscribed)
            {
                _isEventsSubscribed = true;
                _uiDispatcher = Window.Current?.Dispatcher;
                appView.VisibleBoundsChanged += AppExtensions_VisibleBoundsChanged;
                uISettings.ColorValuesChanged += UISettings_ColorValuesChanged;
            }
        }

        private static void ApplyTitleBarButtonColors(ApplicationViewTitleBar titleBar, ElementTheme theme, Color? titleBarAccentColor)
        {
            if (titleBarAccentColor.HasValue)
            {
                var foreground = titleBarAccentColor.Value.GetContrastForegroundColor();
                var isLightForeground = foreground == Colors.White;

                titleBar.ButtonForegroundColor = foreground;
                titleBar.ButtonHoverForegroundColor = foreground;
                titleBar.ButtonPressedForegroundColor = foreground;
                titleBar.ButtonInactiveForegroundColor = foreground.WithAlpha(0x99);
                titleBar.ButtonHoverBackgroundColor = isLightForeground
                    ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)
                    : Color.FromArgb(0x1A, 0x00, 0x00, 0x00);
                titleBar.ButtonPressedBackgroundColor = isLightForeground
                    ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)
                    : Color.FromArgb(0x33, 0x00, 0x00, 0x00);
                return;
            }

            titleBar.ButtonHoverForegroundColor = null;
            titleBar.ButtonPressedForegroundColor = null;
            titleBar.ButtonInactiveForegroundColor = null;
            titleBar.ButtonHoverBackgroundColor = null;
            titleBar.ButtonPressedBackgroundColor = null;

            if (_handleTitleThemeActions.TryGetValue(theme, out var action))
            {
                action(titleBar);
            }
        }

        private static async void UISettings_ColorValuesChanged(UISettings sender, object args)
        {
            if (_uiDispatcher == null) return;
            await _uiDispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_activeTitleBarAccentColor.HasValue) return;
                var settingTheme = SettingService.GetValue<int>(SettingConstants.UI.THEME, 0);
                if (settingTheme == 0)
                {
                    var titleBar = ApplicationView.GetForCurrentView().TitleBar;
                    titleBar.ButtonForegroundColor = sender.GetColorValue(UIColorType.Foreground);
                }
            });
        }

        private static void AppExtensions_VisibleBoundsChanged(ApplicationView sender, object args)
        {
            var titleBar = ApplicationView.GetForCurrentView().TitleBar;
            if (sender.IsFullScreenMode)
            {
                titleBar.ButtonBackgroundColor = _activeTitleBarAccentColor ?? uISettings.GetColorValue(UIColorType.Accent);
            }
            else
            {
                titleBar.ButtonBackgroundColor = Colors.Transparent;
            }
        }
    }
}
