using System;
using System.Collections.Generic;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace GalExcleTools.Views;

/// <summary>
/// 立绘「规整图片」编辑器内容。
/// </summary>
internal sealed record PortraitNormalizeTransform(
    double Scale,
    double OffsetX,
    double OffsetY,
    string ReferencePreset,
    bool ApplyAll);

internal sealed class PortraitNormalizeDialogContent
{
    private readonly Canvas _canvas;
    private readonly Image _image;
    private readonly Canvas _guideLayer;
    private readonly Slider _zoomSlider;
    private readonly TextBlock _zoomText;
    private readonly ComboBox _presetBox;
    private readonly CheckBox _applyAllBox;
    private readonly int _sourceWidth;
    private readonly int _sourceHeight;
    private readonly double _baseScale;
    private double _zoom;
    private double _offsetX;
    private double _offsetY;
    private bool _updatingZoom;
    private bool _dragging;
    private Windows.Foundation.Point _dragStart;
    private double _dragOffsetX;
    private double _dragOffsetY;

    public PortraitNormalizeDialogContent(
        string imagePath,
        int sourceWidth,
        int sourceHeight,
        CharacterPortraitCanvasProfile? profile)
    {
        _sourceWidth = Math.Max(1, sourceWidth);
        _sourceHeight = Math.Max(1, sourceHeight);
        _baseScale = (double)PortraitCanvasSpec.Width / _sourceWidth;
        _zoom = Math.Clamp(profile?.Scale ?? 1, 0.05, 4);
        _offsetX = profile?.OffsetX ?? 0;
        _offsetY = profile?.OffsetY ?? 0;

        _canvas = new Canvas
        {
            Width = PortraitCanvasSpec.Width,
            Height = PortraitCanvasSpec.Height
        };
        _image = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var bitmap = new BitmapImage
        {
            DecodePixelWidth = Math.Min(1024, _sourceWidth)
        };
        bitmap.UriSource = new Uri(imagePath);
        _image.Source = bitmap;
        _canvas.Children.Add(_image);

        _guideLayer = new Canvas
        {
            Width = PortraitCanvasSpec.Width,
            Height = PortraitCanvasSpec.Height,
            IsHitTestVisible = false
        };
        _canvas.Children.Add(_guideLayer);

        var previewFrame = new Border
        {
            Width = PortraitCanvasSpec.Width,
            Height = PortraitCanvasSpec.Height,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 32, 33, 36)),
            Child = _canvas
        };
        var preview = new Viewbox
        {
            MaxWidth = 560,
            MaxHeight = 580,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = previewFrame
        };

        _zoomSlider = new Slider
        {
            Minimum = 0.05,
            Maximum = 4,
            StepFrequency = 0.01,
            Width = 250,
            Value = _zoom
        };
        _zoomText = new TextBlock
        {
            Text = $"{_zoom * 100:0}%",
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 54
        };

        _presetBox = new ComboBox { Width = 250 };
        foreach (var preset in PortraitCanvasGuidePresets.All)
        {
            _presetBox.Items.Add(new ComboBoxItem
            {
                Content = preset.DisplayName,
                Tag = preset
            });
        }

        _presetBox.SelectedItem = FindPresetItem(PortraitCanvasGuidePresets.Find(profile?.ReferencePreset));
        _applyAllBox = new CheckBox
        {
            Content = "同时规整这个角色的表情、装饰",
            IsChecked = true
        };

        var zoomPanel = new Grid { ColumnSpacing = 8 };
        zoomPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        zoomPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        zoomPanel.Children.Add(_zoomSlider);
        Grid.SetColumn(_zoomText, 1);
        zoomPanel.Children.Add(_zoomText);

        var controls = new StackPanel
        {
            Spacing = 12,
            Width = 290,
            Children =
            {
                new TextBlock
                {
                    Text = "目标画布 5282 × 4500",
                    FontSize = 16,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                },
                new TextBlock
                {
                    Text = "拖动图片定位，滑条缩放。参考线按游戏构图换算。",
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.75
                },
                new TextBlock { Text = "参考身高", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                _presetBox,
                new TextBlock { Text = "缩放", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                zoomPanel,
                new Border
                {
                    Padding = new Thickness(8),
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 255, 255, 255)),
                    Child = new TextBlock
                    {
                        Text = "中线 X=2641\n脚线 Y=4340（容差带 4237–4425）",
                        FontSize = 12,
                        Opacity = 0.78,
                        TextWrapping = TextWrapping.Wrap
                    }
                },
                _applyAllBox
            }
        };

        var root = new Grid
        {
            ColumnSpacing = 18,
            MinWidth = 940
        };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.Children.Add(preview);
        Grid.SetColumn(controls, 1);
        root.Children.Add(controls);
        Content = root;

        _image.PointerPressed += Image_PointerPressed;
        _image.PointerMoved += Image_PointerMoved;
        _image.PointerReleased += Image_PointerReleased;
        _image.PointerCaptureLost += (_, _) => _dragging = false;
        _zoomSlider.ValueChanged += ZoomSlider_ValueChanged;
        _presetBox.SelectionChanged += (_, _) =>
        {
            ApplyTransform();
            DrawGuides();
        };

        ApplyTransform();
        DrawGuides();
    }

    public FrameworkElement Content { get; }

    public PortraitNormalizeTransform ReadTransform()
    {
        var preset = (_presetBox.SelectedItem as ComboBoxItem)?.Tag as PortraitCanvasGuidePreset
            ?? PortraitCanvasGuidePresets.Default;
        return new PortraitNormalizeTransform(
            _zoom,
            _offsetX,
            _offsetY,
            preset.Id,
            _applyAllBox.IsChecked == true);
    }

    private ComboBoxItem? FindPresetItem(PortraitCanvasGuidePreset preset)
    {
        foreach (var item in _presetBox.Items)
        {
            if (item is ComboBoxItem comboItem &&
                comboItem.Tag is PortraitCanvasGuidePreset candidate &&
                string.Equals(candidate.Id, preset.Id, StringComparison.OrdinalIgnoreCase))
            {
                return comboItem;
            }
        }

        return null;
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
        _image.Width = displayWidth;
        _image.Height = displayHeight;
        Canvas.SetLeft(_image, _offsetX);
        Canvas.SetTop(_image, _offsetY);
        _zoomText.Text = $"{_zoom * 100:0}%";
        _updatingZoom = true;
        try
        {
            _zoomSlider.Value = _zoom;
        }
        finally
        {
            _updatingZoom = false;
        }
    }

    private void Image_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _dragging = _image.CapturePointer(e.Pointer);
        var point = e.GetCurrentPoint(_canvas);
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

        var point = e.GetCurrentPoint(_canvas);
        _offsetX = _dragOffsetX + (point.Position.X - _dragStart.X);
        _offsetY = _dragOffsetY + (point.Position.Y - _dragStart.Y);
        ApplyTransform();
        e.Handled = true;
    }

    private void Image_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging)
        {
            _image.ReleasePointerCapture(e.Pointer);
            _dragging = false;
            e.Handled = true;
        }
    }

    private void DrawGuides()
    {
        _guideLayer.Children.Clear();
        var preset = (_presetBox.SelectedItem as ComboBoxItem)?.Tag as PortraitCanvasGuidePreset
            ?? PortraitCanvasGuidePresets.Default;

        AddVerticalLine(PortraitCanvasSpec.CenterX, Windows.UI.Color.FromArgb(180, 78, 145, 215));
        AddHorizontalBand(PortraitCanvasSpec.FootBandTop, PortraitCanvasSpec.FootBandBottom, Windows.UI.Color.FromArgb(42, 255, 90, 90));
        AddHorizontalLine(PortraitCanvasSpec.FootLine, Windows.UI.Color.FromArgb(230, 255, 100, 100));
        AddHorizontalLine(preset.FootY, Windows.UI.Color.FromArgb(200, 255, 145, 100));
        AddHorizontalLine(preset.HeadY, Windows.UI.Color.FromArgb(220, 255, 205, 90));

        AddLabel(80, Math.Max(10, preset.HeadY - 80), $"头顶 {preset.HeadY:0}", Windows.UI.Color.FromArgb(255, 255, 215, 120));
        AddLabel(80, preset.FootY + 20, $"脚底 {preset.FootY:0}", Windows.UI.Color.FromArgb(255, 255, 150, 130));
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
        _guideLayer.Children.Add(line);
    }

    private void AddHorizontalLine(double y, Windows.UI.Color color)
    {
        var line = new Rectangle
        {
            Width = PortraitCanvasSpec.Width,
            Height = 4,
            Fill = new SolidColorBrush(color)
        };
        Canvas.SetLeft(line, 0);
        Canvas.SetTop(line, y - 2);
        _guideLayer.Children.Add(line);
    }

    private void AddHorizontalBand(double top, double bottom, Windows.UI.Color color)
    {
        var band = new Rectangle
        {
            Width = PortraitCanvasSpec.Width,
            Height = Math.Max(1, bottom - top),
            Fill = new SolidColorBrush(color)
        };
        Canvas.SetLeft(band, 0);
        Canvas.SetTop(band, top);
        _guideLayer.Children.Add(band);
    }

    private void AddLabel(double x, double y, string text, Windows.UI.Color color)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 64,
            Foreground = new SolidColorBrush(color)
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, Math.Clamp(y, 0, PortraitCanvasSpec.Height - 80));
        _guideLayer.Children.Add(label);
    }
}
