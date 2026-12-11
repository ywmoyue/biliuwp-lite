using System;
using Windows.Foundation;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using BiliLite.Extensions;
using Microsoft.UI;
using BiliLite.Player;

//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了“用户控件”项模板

namespace BiliLite.Controls;

public sealed partial class PlayerProgressBar : UserControl
{
    public static readonly DependencyProperty PositionProperty =
        DependencyProperty.Register("Position", typeof(double), typeof(PlayerProgressBar), new PropertyMetadata(0.0, OnPositionChanged));

    public static readonly DependencyProperty DurationProperty =
        DependencyProperty.Register("Duration", typeof(double), typeof(PlayerProgressBar), new PropertyMetadata(0.0));

    public static readonly DependencyProperty PlayedColorProperty =
        DependencyProperty.Register("PlayedColor", typeof(Brush), typeof(PlayerProgressBar), new PropertyMetadata(new SolidColorBrush(Colors.Blue)));

    public static readonly DependencyProperty ThumbIconProperty =
        DependencyProperty.Register("ThumbIcon", typeof(ImageSource), typeof(PlayerProgressBar), new PropertyMetadata(null));

    private bool _isDragging; // 标记是否正在拖拽

    public double Position
    {
        get => (double)GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public double Duration
    {
        get => (double)GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public Brush PlayedColor
    {
        get => (Brush)GetValue(PlayedColorProperty);
        set => SetValue(PlayedColorProperty, value);
    }

    public ImageSource ThumbIcon
    {
        get => (ImageSource)GetValue(ThumbIconProperty);
        set => SetValue(ThumbIconProperty, value);
    }

    public event EventHandler<double> PositionChanged;

    public PlayerProgressBar()
    {
        this.InitializeComponent();
        Loaded += PlayerProgressBar_Loaded;
    }

    private void PlayerProgressBar_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateProgress();
    }

    private static void OnPositionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = d as PlayerProgressBar;
        if (!control._isDragging) // 只有在非拖拽状态下才更新进度
        {
            control?.UpdateProgress();
        }
    }

    private void UpdateProgress()
    {
        var progress = UpdateProgressRectangle(Position);
        var thumbTrackWidth = GetThumbTrackWidth();
        Canvas.SetLeft(ProgressThumb, progress * thumbTrackWidth);
    }

    /// <summary>
    /// 更新进度条显示。
    /// 注意：FrameworkElement.Width 不接受负数/NaN，否则 XAML 会抛 E_INVALIDARG
    /// （"Value does not fall within the expected range."），所以这里必须先把比例夹到 [0,1]。
    /// </summary>
    private double UpdateProgressRectangle(double position)
    {
        var ratio = PlayerSeek.ClampRatio(position, Duration);
        ProgressRectangle.Width = ratio * Math.Max(0, TrackGrid.ActualWidth);
        return ratio;
    }

    /// <summary>Thumb 可移动范围（不为负）。</summary>
    private double GetThumbTrackWidth()
    {
        var width = TrackGrid.ActualWidth - ProgressThumb.ActualWidth;
        return PlayerSeek.IsFinite(width) && width > 0 ? width : 0;
    }

    /// <summary>把 Thumb 的左边距换算成合法进度（秒）。</summary>
    private double ComputePositionFromThumb(double thumbLeft)
    {
        // 复用比例夹取：Thumb 越界或读数异常（NaN/Inf）时都能得到 [0,1] 的合法比例
        var ratio = PlayerSeek.ClampRatio(thumbLeft, GetThumbTrackWidth());
        return PlayerSeek.Normalize(ratio * Duration, Duration);
    }

    private void ProgressThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        _isDragging = true; // 标记正在拖拽
        var thumbLeft = Canvas.GetLeft(ProgressThumb);
        if (!PlayerSeek.IsFinite(thumbLeft))
        {
            thumbLeft = 0;
        }

        var newX = Math.Clamp(thumbLeft + e.HorizontalChange, 0, GetThumbTrackWidth());
        Canvas.SetLeft(ProgressThumb, newX);

        var position = ComputePositionFromThumb(newX);
        PositionChanged?.Invoke(this, position);
        UpdateProgressRectangle(position);
    }

    private void ProgressThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isDragging = false; // 拖拽结束
        PositionChanged?.Invoke(this, ComputePositionFromThumb(Canvas.GetLeft(ProgressThumb)));
    }

    private void TrackGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(TrackGrid);
        var trackWidth = Math.Max(0, TrackGrid.ActualWidth);
        var ratio = trackWidth > 0 ? Math.Clamp(point.Position.X / trackWidth, 0, 1) : 0;
        var displayTime = ((long)(ratio * Math.Max(0, Duration))).ProgressToTime();
        ProgressToolTip.Content = displayTime;
        // 动态更新 ToolTip 的位置
        var transform = TrackGrid.TransformToVisual(this.GetCurrentWindow().Content);
        var position = transform.TransformPoint(new Point(point.Position.X, 0));
        ProgressToolTip.HorizontalOffset = position.X;
    }

    private void TrackGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(TrackGrid);
        var newX = Math.Clamp(point.Position.X - ProgressThumb.ActualWidth / 2, 0, GetThumbTrackWidth());
        Canvas.SetLeft(ProgressThumb, newX);

        PositionChanged?.Invoke(this, ComputePositionFromThumb(newX));
    }
}
