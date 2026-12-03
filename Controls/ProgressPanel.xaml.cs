using System;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace GalExcleTools.Controls;

/// <summary>
/// 窗口底部的进度浮条：标题 + 用时 + 进度条 + 环形百分比（点环取消）。
///
/// 【为什么会存在】它原来长在 MainWindow.xaml 里、绑 MainWindow 的视图模型 ——
/// 于是只有主窗口能有进度条。源文件区 2026-12-01 拆出独立窗口之后，
/// 在那边的分区里导入东西就**完全没有进度显示**（2026-12-03 用户：
/// 「素材导入源文件时的进度条丢了」）。抽成控件后谁干活谁挂一份。
///
/// 【它不持有什么】取消令牌、超时收尾这些是"操作"的属性，不归控件；
/// 控件只负责画，并在用户点环时把 <see cref="CancelRequested"/> 抛出去。
/// </summary>
public sealed partial class ProgressPanel : UserControl
{
    private readonly Stopwatch _stopwatch = new();

    private double _lastPercent;

    public ProgressPanel()
    {
        InitializeComponent();
    }

    /// <summary>当前是不是显示着。</summary>
    public bool IsActive { get; private set; }

    /// <summary>
    /// 这次操作已经跑了多久。
    /// 备份那类操作要在细节文案里算速度/剩余时间，得读这个 ——
    /// 秒表归控件，因为它就是"从显示到现在"的那个时长。
    /// </summary>
    public TimeSpan Elapsed => _stopwatch.Elapsed;

    /// <summary>用户点了环（想取消）。</summary>
    public event EventHandler? CancelRequested;

    /// <summary>开始一次操作：重置用时、归零、滑入。</summary>
    public void Start(string title, string detail)
    {
        _stopwatch.Restart();
        _lastPercent = 0;
        Bar.IsIndeterminate = true;
        Bar.Value = 0;
        TitleText.Text = title;
        DetailText.Text = detail;
        PercentText.Text = "0%";
        ElapsedText.Text = "00:00";
        SetRing(0);
        IsActive = true;
        Animate(show: true);
    }

    /// <summary>更新一次进度。没 Start 过就先按这个标题起一条。</summary>
    public void Update(string message, double percent, string? detail = null, bool isIndeterminate = false)
    {
        if (!IsActive)
        {
            Start(message, detail ?? string.Empty);
        }

        var clamped = Math.Clamp(percent, 0, 100);
        TitleText.Text = message;
        DetailText.Text = detail ?? string.Empty;
        Bar.IsIndeterminate = isIndeterminate;
        Bar.Value = isIndeterminate ? _lastPercent : clamped;
        _lastPercent = clamped;
        PercentText.Text = $"{clamped:0}%";
        SetRing(clamped);
        UpdateElapsed();
    }

    /// <summary>收尾：拉满、写完一句话（不自己消失，交给调用方延时 Hide）。</summary>
    public void Complete(string message, string? detail = null)
    {
        _stopwatch.Stop();
        Bar.IsIndeterminate = false;
        Bar.Value = 100;
        _lastPercent = 100;
        TitleText.Text = message;
        DetailText.Text = detail ?? string.Empty;
        PercentText.Text = "100%";
        SetRing(100);
        UpdateElapsed();
    }

    /// <summary>收起来（滑出）。</summary>
    public void Hide()
    {
        if (!IsActive)
        {
            return;
        }

        _stopwatch.Stop();
        IsActive = false;
        Animate(show: false);
    }

    /// <summary>刷一次"用时"文案（调用方挂个定时器，一秒一次）。</summary>
    public void UpdateElapsed()
    {
        if (!_stopwatch.IsRunning)
        {
            return;
        }

        var elapsed = _stopwatch.Elapsed;
        ElapsedText.Text = elapsed.TotalHours >= 1
            ? elapsed.ToString(@"h\:mm\:ss")
            : elapsed.ToString(@"mm\:ss");
    }

    private void Ring_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (IsActive)
        {
            CancelRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>环形进度：0 时直接不画（不然会剩一个像素的点）。</summary>
    private void SetRing(double percent)
    {
        const double size = 86;
        const double stroke = 7;
        var radius = (size - stroke) / 2;
        var center = size / 2;

        if (percent <= 0)
        {
            RingPath.Data = null;
            return;
        }

        if (percent >= 99.9)
        {
            // 整圈：用 GeometryGroup 包两个弧，否则起止点重合会被当成"没画"。
            var group = new GeometryGroup();
            group.Children.Add(CreateArc(center, radius, 359.9));
            RingPath.Data = group;
            return;
        }

        RingPath.Data = CreateArc(center, radius, percent / 100d * 360d);
    }

    private static Geometry CreateArc(double center, double radius, double angleDegrees)
    {
        var startPoint = new Point(center, center - radius);
        var radians = (angleDegrees - 90) * Math.PI / 180d;
        var endPoint = new Point(
            center + radius * Math.Cos(radians),
            center + radius * Math.Sin(radians));

        var figure = new PathFigure
        {
            StartPoint = startPoint,
            IsClosed = false
        };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPoint,
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = angleDegrees > 180
        });

        return new PathGeometry
        {
            Figures = { figure }
        };
    }

    private void Animate(bool show)
    {
        var fromY = show ? 130 : 0;
        var toY = show ? 0 : 130;
        var fromOpacity = show ? 0 : 1;
        var toOpacity = show ? 1 : 0;

        Chrome.Visibility = Visibility.Visible;
        ChromeTransform.Y = fromY;
        Chrome.Opacity = fromOpacity;

        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        var slide = new DoubleAnimation
        {
            From = fromY,
            To = toY,
            Duration = TimeSpan.FromMilliseconds(show ? 240 : 180),
            EasingFunction = easing
        };
        Storyboard.SetTarget(slide, ChromeTransform);
        Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.Y));

        var fade = new DoubleAnimation
        {
            From = fromOpacity,
            To = toOpacity,
            Duration = TimeSpan.FromMilliseconds(show ? 220 : 160),
            EasingFunction = easing
        };
        Storyboard.SetTarget(fade, Chrome);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));

        var storyboard = new Storyboard();
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Completed += (_, _) =>
        {
            ChromeTransform.Y = toY;
            Chrome.Opacity = toOpacity;
            if (!show)
            {
                Chrome.Visibility = Visibility.Collapsed;
            }
        };
        storyboard.Begin();
    }
}
