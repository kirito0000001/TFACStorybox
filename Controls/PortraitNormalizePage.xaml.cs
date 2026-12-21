using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace GalExcleTools.Controls;

internal sealed record PortraitReferenceOption(string Label, string Path);

/// <summary>
/// 立绘规整独立页：和角色详情同级的整页，而不是弹窗。
/// 左画布、右参数，后续加更多参考块/批量操作不用再挤弹窗宽度。
/// </summary>
public sealed partial class PortraitNormalizePage : UserControl
{
    private const double NudgeStep = 5;

    private enum CameraMode
    {
        Full,
        Body,
        Upper,
        Head
    }

    private int _sourceWidth = 1;
    private int _sourceHeight = 1;
    private double _baseScale = 1;
    private double _zoom = 1;
    private double _offsetX;
    private double _offsetY;
    private bool _dragging;
    private bool _updatingZoom;
    private CameraMode _cameraMode = CameraMode.Full;
    private PortraitCanvasGuidePreset _selectedPreset = PortraitCanvasGuidePresets.Default;
    private PortraitNormalizeTransform? _savedTransform;
    private Windows.Foundation.Point _dragStart;
    private double _dragOffsetX;
    private double _dragOffsetY;

    public PortraitNormalizePage()
    {
        InitializeComponent();
        var presetMenu = new MenuFlyout();
        foreach (var preset in PortraitCanvasGuidePresets.All)
        {
            var item = new MenuFlyoutItem
            {
                Text = preset.DisplayName,
                Tag = preset
            };
            item.Click += PresetMenuItem_Click;
            presetMenu.Items.Add(item);
        }

        PresetRow.Flyout = presetMenu;
        SetSelectedPreset(PortraitCanvasGuidePresets.Default);
        BuildViewRangeMenu();
        PreviewImage.PointerPressed += Image_PointerPressed;
        PreviewImage.PointerMoved += Image_PointerMoved;
        PreviewImage.PointerReleased += Image_PointerReleased;
        PreviewImage.PointerCaptureLost += (_, _) => _dragging = false;
        PreviewImage.PointerWheelChanged += Image_PointerWheelChanged;
        PreviewImage.DoubleTapped += (_, _) => ResetView();
        ZoomSlider.ValueChanged += ZoomSlider_ValueChanged;
    }

    public event EventHandler? ApplyCurrentRequested;

    /// <summary>
    /// 应用当前合集：只规整**当前这张图所在的那一组差分**。
    ///
    /// 用户 2026-12-03：「不同的服装有不同的动作，不同的表情位置也有不同的表情，所以需要这个功能」
    /// —— 同一个变换不需要套到整个角色，套到同一套动作/同一套表情就够了。
    /// 分组的判定和卡片折叠完全一致（AssetVariantGroupingService）。
    /// </summary>
    public event EventHandler? ApplyGroupRequested;

    /// <summary>
    /// 应用当前套装：合集 + 配套的那一套（表情 ↔ 适配的服装）。
    /// 适配关系来自 asset-map.json，和详情页「范围适配」是同一份数据。
    /// </summary>
    public event EventHandler? ApplyOutfitRequested;

    public event EventHandler? ApplyAllRequested;

    public event EventHandler? SaveCheckpointRequested;

    public event EventHandler? CancelRequested;

    internal string ImagePath { get; private set; } = string.Empty;

    internal CharacterLayerKind LayerKind { get; private set; }

    internal async Task LoadAsync(
        string imagePath,
        int sourceWidth,
        int sourceHeight,
        CharacterLayerKind layerKind,
        CharacterPortraitCanvasProfile? profile,
        IReadOnlyList<PortraitReferenceOption> referenceOptions,
        bool hasCheckpoint,
        DateTime? checkpointSavedAt)
    {
        ImagePath = imagePath;
        LayerKind = layerKind;
        _sourceWidth = Math.Max(1, sourceWidth);
        _sourceHeight = Math.Max(1, sourceHeight);
        _baseScale = (double)PortraitCanvasSpec.Width / _sourceWidth;
        _zoom = Math.Clamp(profile?.Scale ?? 1, 0.05, 4);
        _offsetX = profile?.OffsetX ?? 0;
        _offsetY = profile?.OffsetY ?? 0;

        // 不能走 UriSource：WinUI 按 URI 缓存解码结果，规整把文件覆盖后
        // 再打开同一路径会拿回规整前的旧图，画布上就成了“文件对了但预览错位”。
        var bitmap = new BitmapImage();
        PreviewImage.Source = bitmap;
        await ThumbnailFactory.LoadBitmapFromFileAsync(bitmap, imagePath, 1600);
        if (!ReferenceEquals(PreviewImage.Source, bitmap))
        {
            // 期间又打开了别的图层，这次的结果不要覆盖新页面。
            return;
        }

        FileNameText.Text = System.IO.Path.GetFileName(imagePath);

        SetSelectedPreset(PortraitCanvasGuidePresets.Find(profile?.ReferencePreset));
        SetReferenceOptions(referenceOptions);
        _dragging = false;
        ApplyTransform();
        DrawGuides();
        SetCameraMode(CameraMode.Full);
        _savedTransform = hasCheckpoint
            ? new PortraitNormalizeTransform(_zoom, _offsetX, _offsetY, _selectedPreset.Id)
            : null;
        SetCheckpointStatus(checkpointSavedAt);
    }

    internal void MarkCheckpointSaved(DateTime savedAt)
    {
        _savedTransform = ReadTransform();
        SetCheckpointStatus(savedAt);
    }

    private void SetCheckpointStatus(DateTime? savedAt)
    {
        SaveCheckpointRow.Value = savedAt is { } time
            ? $"已保存 {time:MM-dd HH:mm}"
            : "未保存";
    }

    internal PortraitNormalizeTransform ReadTransform()
    {
        return new PortraitNormalizeTransform(
            _zoom,
            _offsetX,
            _offsetY,
            _selectedPreset.Id);
    }

    private void PresetMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PortraitCanvasGuidePreset preset })
        {
            SetSelectedPreset(preset);
            DrawGuides();
        }
    }

    /// <summary>
    /// 体型预设被换了（参数是新体型的 **id**，如 <c>child</c> / <c>teen</c>）。
    ///
    /// <para>为什么需要这个事件（2026-12-04）：<c>ReferencePreset</c> 原来只在**执行规整**那一步
    /// 才写进 character.json —— 在页面上换了下拉但没点「规整」，选择就丢了。
    /// 而剧情编辑器的说话人卡要靠它决定「头在画布哪个高度」，
    /// 没有记录就只能退回默认体型（结果就是小学生体型看不到脸）。</para>
    ///
    /// <para>⚠️ 参数用 <c>string</c> 而不是 <c>PortraitCanvasGuidePreset</c>：
    /// 那个类型是 internal，放进 public 事件的签名会报 CS7025（可访问性不一致）。
    /// id 也正好是唯一需要落盘的东西。</para>
    /// </summary>
    public event EventHandler<string>? PresetChanged;

    private void SetSelectedPreset(PortraitCanvasGuidePreset preset)
    {
        var changed = !string.Equals(_selectedPreset.Id, preset.Id, StringComparison.Ordinal);
        _selectedPreset = preset;
        PresetRow.Value = preset.DisplayName;
        ApplyCameraMode();
        if (changed)
        {
            PresetChanged?.Invoke(this, preset.Id);
        }
    }

    private void ReferenceOpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (ReferenceImage is null || ReferenceOpacityText is null)
        {
            return;
        }

        ReferenceImage.Opacity = e.NewValue;
        ReferenceOpacityText.Text = $"{e.NewValue * 100:0}%";
    }

    private void SetReferenceOptions(IReadOnlyList<PortraitReferenceOption> options)
    {
        ReferenceImage.Source = null;
        ReferenceImage.Visibility = Visibility.Collapsed;
        var menu = new MenuFlyout();
        if (options.Count == 0)
        {
            ReferenceRow.Value = "当前角色没有其他图层";
            ReferenceRow.IsReadOnly = true;
            ReferenceRow.Flyout = null;
            return;
        }

        var clearItem = new MenuFlyoutItem { Text = "无参考图", Tag = null };
        clearItem.Click += ReferenceMenuItem_Click;
        menu.Items.Add(clearItem);
        foreach (var option in options)
        {
            var item = new MenuFlyoutItem
            {
                Text = option.Label,
                Tag = option
            };
            item.Click += ReferenceMenuItem_Click;
            menu.Items.Add(item);
        }

        ReferenceRow.IsReadOnly = false;
        ReferenceRow.Flyout = menu;
        ReferenceRow.Value = "未选择";
    }

    private async void ReferenceMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item)
        {
            return;
        }

        if (item.Tag is not PortraitReferenceOption option)
        {
            ReferenceImage.Source = null;
            ReferenceImage.Visibility = Visibility.Collapsed;
            ReferenceRow.Value = "未选择";
            return;
        }

        // 参考图同样按流解码：参考图层被规整覆盖后，URI 缓存会继续显示旧图。
        var bitmap = new BitmapImage();
        ReferenceImage.Source = bitmap;
        await ThumbnailFactory.LoadBitmapFromFileAsync(bitmap, option.Path, 1600);
        if (!ReferenceEquals(ReferenceImage.Source, bitmap))
        {
            return;
        }

        ReferenceImage.Visibility = Visibility.Visible;
        ReferenceRow.Value = option.Label;
    }

    private void ViewportHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ViewportHost.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
        };
        ApplyCameraMode();
    }

    private void BuildViewRangeMenu()
    {
        var menu = new MenuFlyout();
        var modes = new[]
        {
            (CameraMode.Full, "默认"),
            (CameraMode.Body, "全身框"),
            (CameraMode.Upper, "上半身框"),
            (CameraMode.Head, "头部框")
        };
        foreach (var (mode, label) in modes)
        {
            var item = new MenuFlyoutItem
            {
                Text = label,
                Tag = mode
            };
            item.Click += ViewRangeMenuItem_Click;
            menu.Items.Add(item);
        }

        ViewRangeRow.Flyout = menu;
        ViewRangeRow.Value = "默认";
    }

    private void ViewRangeMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: CameraMode mode })
        {
            SetCameraMode(mode);
        }
    }

    private void SetCameraMode(CameraMode mode)
    {
        _cameraMode = mode;
        ViewRangeRow.Value = mode switch
        {
            CameraMode.Body => "全身框",
            CameraMode.Upper => "上半身框",
            CameraMode.Head => "头部框",
            _ => "默认"
        };
        ApplyCameraMode();
    }

    private void ApplyCameraMode()
    {
        var viewportWidth = ViewportHost.ActualWidth;
        var viewportHeight = ViewportHost.ActualHeight;
        if (viewportWidth < 1 || viewportHeight < 1)
        {
            return;
        }

        var rect = GetCameraRect(_cameraMode);
        var margin = _cameraMode == CameraMode.Full ? 0.98 : 0.88;
        var scale = Math.Min(viewportWidth / rect.Width, viewportHeight / rect.Height) * margin;
        CameraTransform.ScaleX = scale;
        CameraTransform.ScaleY = scale;
        CameraTransform.TranslateX = (viewportWidth - rect.Width * scale) / 2 - rect.Left * scale;
        CameraTransform.TranslateY = (viewportHeight - rect.Height * scale) / 2 - rect.Top * scale;
    }

    private (double Left, double Top, double Width, double Height) GetCameraRect(CameraMode mode)
    {
        if (mode == CameraMode.Full)
        {
            return (0, 0, PortraitCanvasSpec.Width, PortraitCanvasSpec.Height);
        }

        var preset = _selectedPreset;
        var bodyHeight = preset.FootBottom - preset.HeadTop;
        var headHeight = bodyHeight / preset.HeadCount;
        var headWidth = headHeight * 0.78;
        var torsoBottom = preset.HeadTop + bodyHeight * 0.46;
        var torsoHalf = bodyHeight * 0.16;
        return mode switch
        {
            CameraMode.Head => (
                PortraitCanvasSpec.CenterX - headWidth / 2,
                preset.HeadTop,
                headWidth,
                headHeight),
            CameraMode.Upper => (
                PortraitCanvasSpec.CenterX - torsoHalf,
                preset.HeadTop,
                torsoHalf * 2,
                torsoBottom - preset.HeadTop),
            _ => (
                PortraitCanvasSpec.CenterX - torsoHalf,
                preset.HeadTop,
                torsoHalf * 2,
                preset.FootBottom - preset.HeadTop)
        };
    }

    private void ZoomSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingZoom)
        {
            return;
        }

        var oldWidth = _sourceWidth * _baseScale * _zoom;
        var oldHeight = _sourceHeight * _baseScale * _zoom;
        var centerX = _offsetX + oldWidth / 2;
        var centerY = _offsetY + oldHeight / 2;
        _zoom = Math.Clamp(e.NewValue, 0.05, 4);
        var newWidth = _sourceWidth * _baseScale * _zoom;
        var newHeight = _sourceHeight * _baseScale * _zoom;
        _offsetX = centerX - newWidth / 2;
        _offsetY = centerY - newHeight / 2;
        ApplyTransform();
    }

    private void ApplyTransform()
    {
        var displayWidth = _sourceWidth * _baseScale * _zoom;
        var displayHeight = _sourceHeight * _baseScale * _zoom;
        PreviewImage.Width = displayWidth;
        PreviewImage.Height = displayHeight;
        Canvas.SetLeft(PreviewImage, _offsetX);
        Canvas.SetTop(PreviewImage, _offsetY);
        ZoomText.Text = $"{_zoom * 100:0.##}%";
        _updatingZoom = true;
        try
        {
            ZoomSlider.Value = _zoom;
        }
        finally
        {
            _updatingZoom = false;
        }
    }

    private void Image_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(PreviewCanvas);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        ZoomAt(point.Position, delta > 0 ? 1.02 : 1d / 1.02);
        e.Handled = true;
    }

    private void ZoomAt(Windows.Foundation.Point anchor, double factor)
    {
        var oldZoom = _zoom;
        var newZoom = Math.Clamp(oldZoom * factor, 0.05, 4);
        if (Math.Abs(newZoom - oldZoom) < 0.0001)
        {
            return;
        }

        var ratio = newZoom / oldZoom;
        _offsetX = anchor.X - (anchor.X - _offsetX) * ratio;
        _offsetY = anchor.Y - (anchor.Y - _offsetY) * ratio;
        _zoom = newZoom;
        ApplyTransform();
    }

    private void ResetView()
    {
        _zoom = 1;
        _offsetX = 0;
        _offsetY = 0;
        ApplyTransform();
        SetCameraMode(CameraMode.Full);
    }

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
    {
        StepZoom(-0.0005);
    }

    private void ZoomInButton_Click(object sender, RoutedEventArgs e)
    {
        StepZoom(0.0005);
    }

    private void StepZoom(double delta)
    {
        var oldWidth = _sourceWidth * _baseScale * _zoom;
        var oldHeight = _sourceHeight * _baseScale * _zoom;
        var centerX = _offsetX + oldWidth / 2;
        var centerY = _offsetY + oldHeight / 2;
        var newZoom = Math.Clamp(_zoom + delta, 0.05, 4);
        if (Math.Abs(newZoom - _zoom) < 0.0001)
        {
            return;
        }

        _zoom = newZoom;
        var newWidth = _sourceWidth * _baseScale * _zoom;
        var newHeight = _sourceHeight * _baseScale * _zoom;
        _offsetX = centerX - newWidth / 2;
        _offsetY = centerY - newHeight / 2;
        ApplyTransform();
    }

    private void Image_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(PreviewCanvas);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _dragging = PreviewImage.CapturePointer(e.Pointer);
        _dragStart = point.Position;
        _dragOffsetX = _offsetX;
        _dragOffsetY = _offsetY;
        e.Handled = true;
    }

    private void Image_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        var point = e.GetCurrentPoint(PreviewCanvas);
        _offsetX = _dragOffsetX + (point.Position.X - _dragStart.X);
        _offsetY = _dragOffsetY + (point.Position.Y - _dragStart.Y);
        ApplyTransform();
        e.Handled = true;
    }

    private void Image_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        PreviewImage.ReleasePointerCapture(e.Pointer);
        _dragging = false;
        e.Handled = true;
    }

    private void SaveCheckpointRow_Click(object sender, RoutedEventArgs e)
    {
        SaveCheckpointRequested?.Invoke(this, EventArgs.Empty);
    }

    private void NudgeUpButton_Click(object sender, RoutedEventArgs e)
    {
        Nudge(0, -NudgeStep);
    }

    private void NudgeDownButton_Click(object sender, RoutedEventArgs e)
    {
        Nudge(0, NudgeStep);
    }

    private void NudgeLeftButton_Click(object sender, RoutedEventArgs e)
    {
        Nudge(-NudgeStep, 0);
    }

    private void NudgeRightButton_Click(object sender, RoutedEventArgs e)
    {
        Nudge(NudgeStep, 0);
    }

    private void NudgeAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // 滑条/输入框自己要用方向键时不要抢。
        if (FocusManager.GetFocusedElement(XamlRoot) is Slider or ComboBox or TextBox)
        {
            return;
        }

        switch (sender.Key)
        {
            case Windows.System.VirtualKey.Left:
                Nudge(-NudgeStep, 0);
                break;
            case Windows.System.VirtualKey.Right:
                Nudge(NudgeStep, 0);
                break;
            case Windows.System.VirtualKey.Up:
                Nudge(0, -NudgeStep);
                break;
            case Windows.System.VirtualKey.Down:
                Nudge(0, NudgeStep);
                break;
            default:
                return;
        }

        args.Handled = true;
    }

    private void Nudge(double dx, double dy)
    {
        _offsetX += dx;
        _offsetY += dy;
        ApplyTransform();
    }

    private void SaveAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SaveCheckpointRequested?.Invoke(this, EventArgs.Empty);
        args.Handled = true;
    }

    private void UndoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_savedTransform is not { } saved)
        {
            return;
        }

        _zoom = saved.Scale;
        _offsetX = saved.OffsetX;
        _offsetY = saved.OffsetY;
        SetSelectedPreset(PortraitCanvasGuidePresets.Find(saved.ReferencePreset));
        ApplyTransform();
        DrawGuides();
        args.Handled = true;
    }

    private void ApplyCurrentButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyCurrentRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyGroupButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyGroupRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyOutfitButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyOutfitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyAllButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyAllRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    private void DrawGuides()
    {
        GuideLayer.Children.Clear();
        var preset = _selectedPreset;

        var bodyHeight = preset.FootBottom - preset.HeadTop;
        // 头身比是年龄档位的核心：年龄越小头身数越少，头在整体里占比越大。
        var headHeight = bodyHeight / preset.HeadCount;
        var headWidth = headHeight * 0.78;
        var torsoTop = preset.HeadTop + headHeight;
        var torsoBottom = preset.HeadTop + bodyHeight * 0.46;
        var footMin = preset.FootBottom - bodyHeight * 0.055;
        var footMax = preset.FootBottom + 40;

        var headLeft = PortraitCanvasSpec.CenterX - headWidth / 2;
        var torsoHalf = bodyHeight * 0.16;
        var legsHalf = bodyHeight * 0.13;
        var feetHalf = bodyHeight * 0.10;

        AddBox(
            "头部",
            headLeft,
            preset.HeadTop,
            headWidth,
            headHeight,
            Windows.UI.Color.FromArgb(32, 255, 205, 90),
            Windows.UI.Color.FromArgb(210, 255, 205, 90));
        AddBox(
            "上身",
            PortraitCanvasSpec.CenterX - torsoHalf,
            torsoTop,
            torsoHalf * 2,
            Math.Max(1, torsoBottom - torsoTop),
            Windows.UI.Color.FromArgb(26, 78, 145, 215),
            Windows.UI.Color.FromArgb(180, 78, 145, 215));
        AddBox(
            "下身",
            PortraitCanvasSpec.CenterX - legsHalf,
            torsoBottom,
            legsHalf * 2,
            Math.Max(1, footMin - torsoBottom),
            Windows.UI.Color.FromArgb(24, 90, 200, 130),
            Windows.UI.Color.FromArgb(170, 90, 200, 130));
        AddBox(
            "脚部（最小/最大）",
            PortraitCanvasSpec.CenterX - feetHalf,
            footMin,
            feetHalf * 2,
            Math.Max(1, footMax - footMin),
            Windows.UI.Color.FromArgb(32, 255, 100, 100),
            Windows.UI.Color.FromArgb(200, 255, 100, 100));

        AddVerticalLine(PortraitCanvasSpec.CenterX, Windows.UI.Color.FromArgb(200, 78, 145, 215));
    }

    private void AddBox(
        string label,
        double left,
        double top,
        double width,
        double height,
        Windows.UI.Color fill,
        Windows.UI.Color stroke)
    {
        var box = new Rectangle
        {
            Width = Math.Max(1, width),
            Height = Math.Max(1, height),
            Fill = new SolidColorBrush(fill),
            Stroke = new SolidColorBrush(stroke),
            StrokeThickness = 5
        };
        Canvas.SetLeft(box, left);
        Canvas.SetTop(box, top);
        GuideLayer.Children.Add(box);

        var text = new TextBlock
        {
            Text = label,
            FontSize = 58,
            Foreground = new SolidColorBrush(stroke)
        };
        Canvas.SetLeft(text, left + 18);
        Canvas.SetTop(text, top + 18);
        GuideLayer.Children.Add(text);
    }

    private void AddVerticalLine(double x, Windows.UI.Color color)
    {
        var line = new Rectangle
        {
            Width = 6,
            Height = PortraitCanvasSpec.Height,
            Fill = new SolidColorBrush(color)
        };
        Canvas.SetLeft(line, x - 3);
        Canvas.SetTop(line, 0);
        GuideLayer.Children.Add(line);
    }
}
