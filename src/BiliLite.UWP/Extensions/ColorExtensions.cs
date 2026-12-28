using System;
using Windows.UI;

namespace BiliLite.Extensions
{
    public static class ColorExtensions
    {
        public static Color ParseColor(this uint colorValue)
        {
            colorValue = colorValue & 0xFFFFFF; // Ingore alpha
            var b = 0xFF & colorValue;
            var g = (0xFF00 & colorValue) >> 8;
            var r = (0xFF0000 & colorValue) >> 16;
            return Color.FromArgb(byte.MaxValue, (byte)r, (byte)g, (byte)b);
        }

        /// <summary>
        /// 根据背景色感知亮度返回高对比度前景色（黑或白）
        /// </summary>
        public static Color GetContrastForegroundColor(this Color color)
        {
            var brightness = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
            return brightness > 180 ? Colors.Black : Colors.White;
        }

        public static Color WithAlpha(this Color color, byte alpha)
        {
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }

        public static Color BlendWith(this Color color, Color target, double targetWeight)
        {
            var weight = Math.Max(0, Math.Min(1, targetWeight));
            var r = (byte)Math.Round(color.R * (1 - weight) + target.R * weight);
            var g = (byte)Math.Round(color.G * (1 - weight) + target.G * weight);
            var b = (byte)Math.Round(color.B * (1 - weight) + target.B * weight);
            return Color.FromArgb(byte.MaxValue, r, g, b);
        }
    }
}
