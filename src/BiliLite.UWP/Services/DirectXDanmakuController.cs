using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AutoMapper;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Danmaku;
using BiliLite.Services.Interfaces;
using BiliLite.ViewModels.Video;
using DanmakuDirectX;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DXAlignment = DanmakuDirectX.DanmakuAlignmentMode;
using DXItem = DanmakuDirectX.DanmakuItem;
using DXLayer = DanmakuDirectX.DanmakuDefaultLayerDef;
using DXMode = DanmakuDirectX.DanmakuMode;
using FrostItem = Atelier39.DanmakuItem;

namespace BiliLite.Services
{
    /// <summary>
    /// DirectX 弹幕引擎（danmaku-kernal 仓库里的 DanmakuDirectX 库）。
    /// 与另外两个引擎不同，它不在可视树里堆弹幕元素：宿主 Grid 里只会放一个
    /// SwapChainPanel，文字排版后由独立渲染线程直接 Present。
    /// </summary>
    public class DirectXDanmakuController : IDanmakuController
    {
        private static readonly ILogger _logger = GlobalLogger.FromCurrentType();

        private readonly IMapper m_mapper;

        private Grid m_host;
        private DanmakuDirectXRenderer m_renderer;

        /// <summary>
        /// 原始弹幕（来自寒霜弹幕使那套 XML 解析），供弹幕列表展示用
        /// </summary>
        private List<FrostItem> m_sourceItems = new List<FrostItem>();

        private string m_fontFamily;
        private double m_fontZoom = 1;
        private double m_area = 1;
        private double m_opacity = 1;
        private int m_speed = 10;
        private bool m_bold = true;
        private double m_outlineSize = 2;

        public DirectXDanmakuController(IMapper mapper)
        {
            m_mapper = mapper;
            DanmakuViewModel = new DanmakuViewModel()
            {
                ShowAreaControl = true,
                ShowBoldControl = true,
                ShowBoldStyleControl = false,
                IsHide = false,
                SizeZoom = 1,
                Area = 1,
                Speed = 10,
                Opacity = 1,
                Bold = true,
            };
        }

        public override void Init(FrameworkElement danmakuElement)
        {
            m_host = danmakuElement as Grid;
            if (m_host == null)
            {
                throw new ArgumentException("DirectX 弹幕引擎需要 Grid 作为宿主", nameof(danmakuElement));
            }

            var configuration = DanmakuConfiguration.CreateDefault();
            configuration.AutoControlDensity = false;
            configuration.RollingDensity = -1;
            configuration.IsTextBold = m_bold;
            configuration.FontFamilyName = m_fontFamily;
            configuration.FontSizeScale = m_fontZoom;
            configuration.RollingAreaRatio = (float)m_area;
            configuration.RollingSpeedBase = m_speed / 2.0;
            configuration.TextOpacity = m_opacity;
            configuration.OutlineSize = m_outlineSize;

            m_renderer = new DanmakuDirectXRenderer(m_host, configuration);

            if (SettingService.GetValue(SettingConstants.VideoDanmaku.DANMAKU_DEBUG_MODE, false))
            {
                m_renderer.DebugMode = true;
            }
        }

        public override void Clear()
        {
            m_sourceItems.Clear();
            m_renderer?.Clear();
        }

        public override void Hide()
        {
            base.Hide();
            if (m_host != null)
            {
                m_host.Visibility = Visibility.Collapsed;
            }

            DanmakuViewModel.IsHide = true;
        }

        public override void Show()
        {
            base.Show();
            if (m_host != null)
            {
                m_host.Visibility = Visibility.Visible;
            }

            DanmakuViewModel.IsHide = false;
        }

        public override void HideTop()
        {
            m_renderer?.SetLayerRenderState(DXLayer.TopLayerId, false);
        }

        public override void HideBottom()
        {
            m_renderer?.SetLayerRenderState(DXLayer.BottomLayerId, false);
        }

        public override void HideScroll()
        {
            m_renderer?.SetLayerRenderState(DXLayer.RollingLayerId, false);
        }

        public override void ShowTop()
        {
            m_renderer?.SetLayerRenderState(DXLayer.TopLayerId, true);
        }

        public override void ShowBottom()
        {
            m_renderer?.SetLayerRenderState(DXLayer.BottomLayerId, true);
        }

        public override void ShowScroll()
        {
            m_renderer?.SetLayerRenderState(DXLayer.RollingLayerId, true);
        }

        public override void SetFont(string fontName)
        {
            m_fontFamily = fontName;
            UpdateConfiguration();
        }

        public override void SetFontZoom(double fontZoom)
        {
            base.SetFontZoom(fontZoom);
            m_fontZoom = fontZoom <= 0 ? 1 : fontZoom;
            UpdateConfiguration();
        }

        public override void SetArea(double area)
        {
            base.SetArea(area);
            m_area = area <= 0 ? 1 : area;
            UpdateConfiguration();
        }

        public override void SetSpeed(int speed)
        {
            base.SetSpeed(speed);
            m_speed = speed;
            UpdateConfiguration();
        }

        public override void SetOpacity(double opacity)
        {
            base.SetOpacity(opacity);
            m_opacity = opacity;
            UpdateConfiguration();
        }

        public override void SetBold(bool bold)
        {
            base.SetBold(bold);
            m_bold = bold;
            UpdateConfiguration();
        }

        public override void SetBolderStyle(int bolderStyle)
        {
            base.SetBolderStyle(bolderStyle);
            // 0 = 无描边，1 = 阴影，2 = 描边；DirectX 引擎只有描边一种样式
            m_outlineSize = bolderStyle == 0 ? 0 : 2;
            UpdateConfiguration();
        }

        public override void SetTopMargin(double topMargin)
        {
            base.SetTopMargin(topMargin);
            if (m_host != null)
            {
                m_host.Margin = new Thickness(0, topMargin, 0, 0);
            }
        }

        public override void Load(IEnumerable danmakuList)
        {
            if (m_renderer == null)
            {
                return;
            }

            m_sourceItems = danmakuList == null
                ? new List<FrostItem>()
                : danmakuList.OfType<FrostItem>().ToList();

            var items = new List<DXItem>(m_sourceItems.Count);
            foreach (var source in m_sourceItems)
            {
                items.Add(ConvertItem(source));
            }

            m_renderer.SetDanmakuList(items);
        }

        public override void Add(BiliDanmakuItem danmakuItem, bool owner)
        {
            if (m_renderer == null || danmakuItem == null)
            {
                return;
            }

            var item = new DXItem
            {
                Text = danmakuItem.Text,
                BaseFontSize = (float)danmakuItem.Size,
                TextColor = danmakuItem.Color,
                Mode = ConvertLocation(danmakuItem.Location),
            };

            if (owner)
            {
                item.HasBorder = true;
            }

            m_renderer.AddRealtimeDanmaku(item, false);
        }

        public override void AddLiveDanmaku(string text, bool owner, Color color)
        {
            Add(new BiliDanmakuItem()
            {
                Color = color,
                Text = text,
                Size = 25,
            }, owner);
        }

        public override void Pause()
        {
            m_renderer?.Pause();
        }

        public override void Resume()
        {
            m_renderer?.Resume();
        }

        public override void UpdateTime(long position)
        {
            base.UpdateTime(position);
            m_renderer?.UpdateTime((uint)position * 1000);
        }

        public override List<DanmakuSimpleItem> FindDanmakus(int? progress = null)
        {
            var query = m_sourceItems.AsEnumerable();
            if (progress != null)
            {
                query = query.Where(x => x.StartMs / 1000 > progress - 10 && x.StartMs / 1000 < progress + 10);
            }

            return m_mapper.Map<List<DanmakuSimpleItem>>(query);
        }

        /// <summary>
        /// 释放渲染器。DirectX 引擎持有渲染线程、D3D11/D2D 设备与交换链，
        /// 不释放会随页面数量累积，所以必须由宿主页面显式调用；本方法幂等。
        /// </summary>
        public override void Dispose()
        {
            // 先取出并置空：置空后所有入口（SetXxx / Load / Add / UpdateTime …）都变成 no-op，
            // 页面销毁期间残留的定时器、设置项回调、快捷键调用都不会再碰到已释放的资源。
            var renderer = m_renderer;
            if (renderer == null)
            {
                return;
            }

            m_renderer = null;

            try
            {
                // 先暂停，尽量让渲染线程停在睡眠而不是 Present 里，缩短 Dispose 里的 join 等待（UI 线程不卡）
                renderer.Pause();
                renderer.Dispose();
                _logger.Info("DirectX 弹幕引擎已释放");
            }
            catch (Exception ex)
            {
                _logger.Error("释放 DirectX 弹幕引擎失败", ex);
            }
            finally
            {
                m_sourceItems.Clear();
            }
        }

        private void UpdateConfiguration()
        {
            if (m_renderer == null)
            {
                return;
            }

            m_renderer.UpdateConfiguration(new DanmakuConfiguration
            {
                FontFamilyName = string.IsNullOrWhiteSpace(m_fontFamily) ? null : m_fontFamily,
                FontSizeScale = m_fontZoom,
                IsTextBold = m_bold,
                TextOpacity = m_opacity,
                RollingAreaRatio = (float)m_area,
                RollingSpeedBase = m_speed / 2.0,
                OutlineSize = m_outlineSize,
            });
        }

        private static DXItem ConvertItem(FrostItem source)
        {
            if (source == null)
            {
                return null;
            }

            return new DXItem
            {
                Id = source.Id.ToString(),
                StartMs = source.StartMs,
                HasBorder = source.HasBorder,
                HasOutline = source.HasOutline,
                AllowDensityControl = source.AllowDensityControl,
                IsRealtime = source.IsRealtime,
                BaseFontSize = source.BaseFontSize,
                OutlineSize = source.OutlineSize,
                FontFamilyName = source.FontFamilyName,
                Text = source.Text,
                IsBold = source.IsBold,
                Mode = (DXMode)(int)source.Mode,
                TextColor = source.TextColor,
                OutlineColor = source.OutlineColor,
                StartX = source.StartX,
                StartY = source.StartY,
                EndX = source.EndX,
                EndY = source.EndY,
                MarginLeft = source.MarginLeft,
                MarginRight = source.MarginRight,
                MarginBottom = source.MarginBottom,
                AlignmentMode = (DXAlignment)(int)source.AlignmentMode,
                AnchorMode = (DXAlignment)(int)source.AnchorMode,
                StartAlpha = source.StartAlpha,
                EndAlpha = source.EndAlpha,
                DurationMs = source.DurationMs,
                TranslationDurationMs = source.TranslationDurationMs,
                TranslationDelayMs = source.TranslationDelayMs,
                AlphaDurationMs = source.AlphaDurationMs,
                AlphaDelayMs = source.AlphaDelayMs,
                RotateZ = source.RotateZ,
                RotateY = source.RotateY,
                KeepDefinedFontSize = source.KeepDefinedFontSize,
            };
        }

        private static DXMode ConvertLocation(NSDanmaku.Model.DanmakuLocation location)
        {
            switch (location)
            {
                case NSDanmaku.Model.DanmakuLocation.Top:
                    return DXMode.Top;
                case NSDanmaku.Model.DanmakuLocation.Bottom:
                    return DXMode.Bottom;
                case NSDanmaku.Model.DanmakuLocation.Scroll:
                    return DXMode.Rolling;
                default:
                    return DXMode.Unknown;
            }
        }
    }
}
