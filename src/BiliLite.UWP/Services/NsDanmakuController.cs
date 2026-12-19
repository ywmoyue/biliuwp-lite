using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using AutoMapper;
using BiliLite.Models.Common.Danmaku;
using BiliLite.Services.Interfaces;
using BiliLite.ViewModels.Video;
using NSDanmaku.Controls;
using NSDanmaku.Model;

namespace BiliLite.Services
{
    public class NsDanmakuController : IDanmakuController
    {
        private static readonly ILogger _logger = GlobalLogger.FromCurrentType();
        private readonly IMapper m_mapper;
        private Danmaku m_danmakuControl;
        private IDictionary<int, List<NSDanmaku.Model.DanmakuModel>> m_danmakuPool;
        private bool m_disposed;

        public NsDanmakuController(IMapper mapper)
        {
            m_mapper = mapper;
            DanmakuViewModel = new DanmakuViewModel()
            {
                ShowAreaControl = true,
                ShowBoldControl = true,
                ShowBoldStyleControl = true,
                IsHide = false,
            };
        }

        public override void Init(FrameworkElement danmakuElement)
        {
            m_disposed = false;
            m_danmakuControl = danmakuElement as Danmaku;
        }

        public override void Clear()
        {
            if (m_disposed) return;
            m_danmakuControl.ClearAll();
        }

        public override void Hide()
        {
            base.Hide();
            m_danmakuControl.Visibility = Visibility.Collapsed;
        }

        public override void Show()
        {
            base.Show();
            m_danmakuControl.Visibility = Visibility.Visible;
        }

        public override void HideTop()
        {
            m_danmakuControl.HideDanmaku(DanmakuLocation.Top);
        }

        public override void HideBottom()
        {
            m_danmakuControl.HideDanmaku(DanmakuLocation.Bottom);
        }

        public override void HideScroll()
        {
            m_danmakuControl.HideDanmaku(DanmakuLocation.Scroll);
        }

        public override void ShowTop()
        {
            m_danmakuControl.ShowDanmaku(DanmakuLocation.Top);
        }

        public override void ShowBottom()
        {
            m_danmakuControl.ShowDanmaku(DanmakuLocation.Bottom);
        }

        public override void ShowScroll()
        {
            m_danmakuControl.ShowDanmaku(DanmakuLocation.Scroll);
        }

        public override void SetFont(string fontName)
        {
            if (string.IsNullOrEmpty(fontName)) return;
            m_danmakuControl.FontFamily = new FontFamily(fontName);
        }

        public override void SetFontZoom(double fontZoom)
        {
            base.SetFontZoom(fontZoom);
            m_danmakuControl.DanmakuSizeZoom = fontZoom;
        }

        public override void SetArea(double area)
        {
            base.SetArea(area);
            m_danmakuControl.DanmakuArea = area;
        }

        public override void SetSpeed(int speed)
        {
            base.SetSpeed(speed);
            m_danmakuControl.DanmakuDuration = speed;
        }

        public override void SetTopMargin(double topMargin)
        {
            base.SetTopMargin(topMargin);
            m_danmakuControl.Margin = new Thickness(0, topMargin, 0, 0);
        }

        public override void SetOpacity(double opacity)
        {
            base.SetOpacity(opacity);
            m_danmakuControl.Opacity = opacity;
        }

        public override void SetBold(bool bold)
        {
            base.SetBold(bold);
            m_danmakuControl.DanmakuBold = bold;
        }

        public override void SetBolderStyle(int bolderStyle)
        {
            base.SetBolderStyle(bolderStyle);
            m_danmakuControl.DanmakuStyle = (DanmakuBorderStyle)bolderStyle;
        }

        public override void LoadDanmakuPool(IDictionary<int, List<NSDanmaku.Model.DanmakuModel>> danmakuPool)
        {
            m_danmakuPool = danmakuPool;
        }

        public override void Load(IEnumerable danmakuList)
        {
            if (m_disposed) return;
            var realDanmakuList = (danmakuList as IEnumerable<DanmakuModel>).ToList();
            foreach (var danmakuItem in realDanmakuList)
            {
                m_danmakuControl.AddDanmu(danmakuItem, false);
            }
        }

        public override void Add(BiliDanmakuItem danmakuItem,bool owner)
        {
            if (m_disposed) return;
            var realDanmakuItem = m_mapper.Map<DanmakuModel>(danmakuItem);
            m_danmakuControl.AddDanmu(realDanmakuItem, owner);
        }

        public override void AddLiveDanmaku(string text, bool owner, Color color)
        {
            if (m_disposed) return;
            m_danmakuControl.AddLiveDanmu(text, owner, color);
        }

        public override void Pause()
        {
            if (m_disposed) return;
            m_danmakuControl.PauseDanmaku();
        }

        public override void Resume()
        {
            if (m_disposed) return;
            m_danmakuControl.ResumeDanmaku();
        }

        public override void Dispose()
        {
            if (m_disposed) return;
            m_disposed = true;
            m_danmakuPool = null;
            if (m_danmakuControl == null) return;
            try
            {
                m_danmakuControl.PauseDanmaku();
                m_danmakuControl.ClearAll();
                m_danmakuControl.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                _logger.Error("释放 NSDanmaku 失败", ex);
            }
        }

        public override void UpdateSize(double width, double height)
        {
            var rectangle = new RectangleGeometry();
            rectangle.Rect = new Rect(0, 0, width, height);
            m_danmakuControl.Clip = rectangle;
        }

        public override List<DanmakuSimpleItem> FindDanmakus(int? progress = null)
        {
            if (m_danmakuPool == null) return new List<DanmakuSimpleItem>();
            var query = m_danmakuPool.AsEnumerable();
            if (progress != null)
            {
                query = query.Where(x => x.Key > progress - 10 && x.Key < progress + 10);
            }

            return m_mapper.Map<List<DanmakuSimpleItem>>(
                query
                    .SelectMany(x => x.Value)
                    .OrderBy(x => x.time));
        }
    }
}
