using System;

namespace BiliLite.Player
{
    /// <summary>
    /// 播放进度的纯计算集合：单位换算、边界夹取、NaN 防护。
    ///
    /// 约定（所有调用方都必须满足，Code Review 依据）：
    /// 1. 进入 UI 绑定或播放器会话（PlaybackSession.Position / TimelineController.Position /
    ///    HTMLMediaElement.currentTime）的进度值必须是有限数且落在 [0, Duration] 内，
    ///    时长未知时至少保证 &gt;= 0；
    /// 2. “像素位移 → 秒数”的换算只在这里实现，不在业务代码里硬编码秒数；
    /// 3. 手势目标用“起点 + 起点到当前的绝对位移”计算，天然幂等，
    ///    事件重复投递 / 指针回跳都不会累积误差。
    ///
    /// 背景：越界值写进 XAML（Width / RangeBase.Value）或媒体会话都会抛
    /// E_INVALIDARG，即日志里的 "Value does not fall within the expected range."。
    /// </summary>
    public static class PlayerSeek
    {
        /// <summary>整条进度条宽度对应的滑动秒数（兜底档位）。</summary>
        public const double DefaultSwipeSecondsPerWidth = 90d;

        /// <summary>按视频长度自适应时的下限（秒/整宽）。</summary>
        public const double MinSwipeSecondsPerWidth = 30d;

        /// <summary>按视频长度自适应时的上限（秒/整宽）。</summary>
        public const double MaxSwipeSecondsPerWidth = 120d;

        /// <summary>小于该像素位移视为手抖，不改变目标进度。</summary>
        public const double MinSwipePixels = 2d;

        public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        /// <summary>
        /// 把任意进度值规整为合法值：非有限数回退到 fallback；负值归 0；
        /// 时长已知时不超过时长。
        /// </summary>
        public static double Normalize(double position, double duration, double fallback = 0d)
        {
            if (!IsFinite(position))
            {
                return IsFinite(fallback) && fallback >= 0 ? fallback : 0d;
            }

            if (position < 0)
            {
                return 0d;
            }

            if (IsFinite(duration) && duration > 0 && position > duration)
            {
                return duration;
            }

            return position;
        }

        /// <summary>判断进度值是否非法（非有限数、负值、超过时长）。</summary>
        public static bool IsOutOfRange(double position, double duration)
        {
            if (!IsFinite(position) || position < 0)
            {
                return true;
            }

            return IsFinite(duration) && duration > 0 && position > duration;
        }

        /// <summary>给 RangeBase / 自绘进度条用的比例，始终落在 [0,1]。</summary>
        public static double ClampRatio(double position, double duration)
        {
            if (!IsFinite(position) || !IsFinite(duration) || duration <= 0)
            {
                return 0d;
            }

            var ratio = position / duration;
            if (!IsFinite(ratio))
            {
                return 0d;
            }

            if (ratio < 0)
            {
                return 0d;
            }

            return ratio > 1 ? 1d : ratio;
        }

        /// <summary>
        /// 解析“整宽对应秒数”：设置项 &gt; 0 时用设置值，否则按视频长度自适应
        /// （时长/4，夹在 [MinSwipeSecondsPerWidth, MaxSwipeSecondsPerWidth]）。
        /// 自适应是为了避免短视频用固定 90 秒/整宽时“一屏就滑掉半部片”、
        /// 低位进度时几十像素就归零。
        /// </summary>
        public static double ResolveSwipeSecondsPerWidth(double duration, double configuredSecondsPerWidth)
        {
            if (IsFinite(configuredSecondsPerWidth) && configuredSecondsPerWidth > 0)
            {
                return configuredSecondsPerWidth;
            }

            if (IsFinite(duration) && duration > 0)
            {
                var adaptive = duration / 4d;
                if (adaptive > MaxSwipeSecondsPerWidth)
                {
                    return MaxSwipeSecondsPerWidth;
                }

                return adaptive < MinSwipeSecondsPerWidth ? MinSwipeSecondsPerWidth : adaptive;
            }

            return DefaultSwipeSecondsPerWidth;
        }

        /// <summary>像素位移 → 秒数位移（宽高未就绪时返回 0）。</summary>
        public static double MapSwipeDelta(double pixelDelta, double width, double secondsPerWidth)
        {
            if (!IsFinite(pixelDelta) || !IsFinite(width) || width <= 0)
            {
                return 0d;
            }

            if (!IsFinite(secondsPerWidth) || secondsPerWidth <= 0)
            {
                return 0d;
            }

            var seconds = pixelDelta / width * secondsPerWidth;
            return IsFinite(seconds) ? seconds : 0d;
        }

        /// <summary>
        /// 手势目标进度：起点进度 + 起点到当前指针的绝对位移换算，结果必然合法。
        /// 位移小于 <see cref="MinSwipePixels"/> 时返回起点（过滤手抖）。
        /// </summary>
        public static double ComputeSwipeTarget(double startPosition, double startPointerX, double currentPointerX,
            double width, double secondsPerWidth, double duration)
        {
            var start = Normalize(startPosition, duration);
            var pixelDelta = currentPointerX - startPointerX;
            if (!IsFinite(pixelDelta) || Math.Abs(pixelDelta) < MinSwipePixels)
            {
                return start;
            }

            var target = start + MapSwipeDelta(pixelDelta, width, secondsPerWidth);
            return Normalize(target, duration, start);
        }
    }
}
