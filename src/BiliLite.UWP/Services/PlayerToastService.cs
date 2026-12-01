using BiliLite.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Timers;
using BiliLite.Models.Common.Player;
using Microsoft.UI.Dispatching;

namespace BiliLite.Services
{
    public class PlayerToastService
    {
        /// <summary>
        /// 仅点播播放器有跳转能力（SponsorBlock 的跳过按钮用），直播页没有
        /// </summary>
        private PlayerControl m_playerControl;
        private FrameworkElement m_playerHost;
        private Canvas m_toastContainer;
        private int[] m_bottomList = new[] { 170, 240, 310, 380, 450, 520 };
        private readonly Dictionary<string, PlayerToast> m_showPlayerToasts = new Dictionary<string, PlayerToast>();
        private readonly Dictionary<string, Timer> m_showPlayerToastTimers = new Dictionary<string, Timer>();
        public const string VOLUME_KEY = "Volume";
        public const string BRIGHTNESS_KEY = "Brightness";
        public const string PROGRESS_KEY = "Progress";
        public const string MSG_KEY = "Msg";
        public const string ACCELERATING_KEY = "Accelerating";
        public const string SPEED_KEY = "Speed";
        private readonly IServiceProvider m_serviceProvider;

        public PlayerToastService(IServiceProvider serviceProvider)
        {
            m_serviceProvider = serviceProvider;
        }

        public void Init(PlayerControl control)
        {
            m_playerControl = control;
            m_playerHost = control;
            m_toastContainer = null;
        }

        /// <summary>
        /// 非 PlayerControl 宿主（例如直播页）：只需要一个高度参照元素和一个 Canvas 容器
        /// </summary>
        public void Init(FrameworkElement host, Canvas container)
        {
            m_playerHost = host;
            m_toastContainer = container;
        }

        private Canvas ToastContainer => m_toastContainer ?? m_playerControl?.PlayerToastContainer;

        public async void KeepStart(string key, string msg)
        {
            if (m_showPlayerToasts.TryGetValue(key, out var toast))
            {
                return;
            }

            var newToast = m_serviceProvider.GetRequiredService<PlayerToast>();
            newToast.MinHeight = 80;
            newToast.Height = double.NaN;
            newToast.Width = IsLongMessageToast(key, msg) ? 360 : 200;
            newToast.Text = msg;
            Canvas.SetLeft(newToast, 0);
            double distanceFromBottom = m_bottomList[m_showPlayerToasts.Count];
            while (m_playerHost.ActualHeight == 0)
            {
                await Task.Delay(500);
            }

            Canvas.SetTop(newToast, m_playerHost.ActualHeight - distanceFromBottom);

            m_showPlayerToasts.Add(key, newToast);
            ToastContainer.Children.Add(newToast);
            newToast.Show();
        }

        public async void KeepClose(string key)
        {
            if (!m_showPlayerToasts.TryGetValue(key, out var toast)) return;
            ToastContainer.Children.Remove(toast);
            m_showPlayerToasts.Remove(key);
        }

        /// <summary>
        /// 显示Toast信息
        /// </summary>
        /// <param name="key">ToastId</param>
        /// <param name="msg">显示信息</param>
        /// <param name="showTime">显示时间(毫秒) 默认2000</param>
        /// <param name="seg">用于SponsorBlock功能，可选</param>
        /// <param name="showSkipButton">是否显示「跳过」按钮</param>
        /// <param name="showCloseButton">是否显示「关闭」按钮（仅关闭当前这次提示）</param>
        public async void Show(string key, string msg, long showTime = 2000, PlayerSkipItem seg = null, bool showSkipButton = false,
            bool showCloseButton = false)
        {
            var safeShowTime = NormalizeShowTime(showTime);
            if (m_showPlayerToasts.TryGetValue(key, out var toast))
            {
                toast.Text = msg;
                toast.ShowCloseButton = showCloseButton;
                if (m_showPlayerToastTimers.TryGetValue(key, out var timer))
                {
                    timer.Stop();
                    timer.Interval = safeShowTime;
                    timer.Start();
                }
                else
                {
                    var recoverTimer = new Timer();
                    recoverTimer.Interval = safeShowTime;
                    recoverTimer.Elapsed += async (_, _) => await Hide(key, toast, recoverTimer);
                    toast.HideToast += async (_, _) => await Hide(key, toast, recoverTimer);
                    m_showPlayerToastTimers[key] = recoverTimer;
                    recoverTimer.Start();
                }
                return;
            }

            var newToast = m_serviceProvider.GetRequiredService<PlayerToast>();
            newToast.MinHeight = 80;
            newToast.Height = double.NaN;
            newToast.Width = IsLongMessageToast(key, msg) ? 360 : 200;
            newToast.Text = msg;
            if (showCloseButton) newToast.ShowCloseButton = true;
            if (seg != null)
            {
                newToast.Width = 300;
                if (showSkipButton) newToast.ShowSkipButton = true;
                newToast.IconBrush = seg.Brush;
                newToast.SkipButtonClick += (_, _) =>
                {
                    if (m_playerHost is PlayerControl playerControl)
                    {
                        playerControl.SetPosition(seg.End);
                    }
                };
            }

            Canvas.SetLeft(newToast, 0);
            double distanceFromBottom = m_bottomList[m_showPlayerToasts.Count];
            while (m_playerHost.ActualHeight == 0)
            {
                await Task.Delay(500);
            }
            Canvas.SetTop(newToast, m_playerHost.ActualHeight - distanceFromBottom);

            m_showPlayerToasts.Add(key, newToast);
            ToastContainer.Children.Add(newToast);
            newToast.Show();

            var newTimer = new Timer();
            newTimer.Interval = safeShowTime;
            newTimer.Elapsed += async (_, _) => await Hide(key, newToast, newTimer);
            newToast.HideToast += async (_, _) => await Hide(key, newToast, newTimer);
            m_showPlayerToastTimers.Add(key, newTimer);
            newTimer.Start();
        }

        private static bool IsLongMessageToast(string key, string msg)
        {
            if (key == MSG_KEY)
            {
                return true;
            }

            return !string.IsNullOrEmpty(msg) && msg.Length > 20;
        }

        private static double NormalizeShowTime(long showTime)
        {
            return showTime > 0 ? showTime : 200;
        }

        public async Task Hide(string key, PlayerToast toast, Timer timer)
        {
            m_playerHost.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                timer.Stop();
                ToastContainer.Children.Remove(toast);
                m_showPlayerToasts.Remove(key);
                m_showPlayerToastTimers.Remove(key);
            });
        }
    }
}
