using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 整行按钮：左边一个标签、右边一个值，整行可点（点了弹窗改）。
///
/// 【可移植】这个文件**不依赖任何 App.xaml 资源键**：
/// 布局与视觉都在控件内部搭，取的是 WinUI 自带的系统画笔
/// （CardStrokeColorDefaultBrush），因此可以直接拷到别的 WinUI 3 项目里用。
/// 之前那版依赖 App.xaml 的 CharacterSettingButtonStyle / SettingRowButtonDisabledStyle，
/// 换个项目就找不到样式 —— 这正是被要求重做的原因。
///
/// 【用法】
/// <code>
/// &lt;controls:SettingRowButton x:Name="NameRow" Label="名称" Click="..." /&gt;
/// </code>
/// 代码里改内容：<c>NameRow.Value = "神秘少女";</c>
/// 只读状态：<c>NameRow.IsReadOnly = true;</c>
/// </summary>
public sealed class SettingRowButton : Button
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label),
        typeof(string),
        typeof(SettingRowButton),
        new PropertyMetadata(string.Empty, OnContentChanged));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value),
        typeof(string),
        typeof(SettingRowButton),
        new PropertyMetadata(string.Empty, OnContentChanged));

    /// <summary>只读 = 不可点（压暗 + 关掉命中测试）。</summary>
    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly),
        typeof(bool),
        typeof(SettingRowButton),
        new PropertyMetadata(false, OnReadOnlyChanged));

    private readonly TextBlock _labelText = new()
    {
        FontSize = 12,
        Opacity = 0.72,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly TextBlock _valueText = new()
    {
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Right,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    public SettingRowButton()
    {
        // 整行铺满 + 与列表卡片一致的圆角描边。**不设 Background**：
        // 设了会把系统的悬停/按下状态色盖掉。
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Padding = new Thickness(12, 9, 12, 9);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);

        if (Application.Current?.Resources is { } resources &&
            resources.TryGetValue("CardStrokeColorDefaultBrush", out var brush) &&
            brush is Brush stroke)
        {
            BorderBrush = stroke;
        }

        BuildContent();
    }

    /// <summary>左侧标签（12px，次级色）。</summary>
    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>右侧的值（15px 半粗，右对齐）。空值显示「（未设置）」。</summary>
    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>值文本的前景色（判定染色用：绿/红/黄）。不设则跟随主题。</summary>
    public static readonly DependencyProperty ValueForegroundProperty = DependencyProperty.Register(
        nameof(ValueForeground),
        typeof(Brush),
        typeof(SettingRowButton),
        new PropertyMetadata(null, OnValueForegroundChanged));

    /// <summary>只读：压暗且不可点。用于"这条信息不能改"的行。</summary>
    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <summary>值文本的颜色。传 null 恢复主题默认。</summary>
    public Brush? ValueForeground
    {
        get => GetValue(ValueForegroundProperty) as Brush;
        set => SetValue(ValueForegroundProperty, value);
    }

    private void BuildContent()
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_valueText, 1);
        grid.Children.Add(_labelText);
        grid.Children.Add(_valueText);
        Content = grid;
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SettingRowButton button)
        {
            return;
        }

        button._labelText.Text = button.Label ?? string.Empty;
        button._valueText.Text = string.IsNullOrWhiteSpace(button.Value) ? "（未设置）" : button.Value;
    }

    private static void OnValueForegroundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SettingRowButton button)
        {
            button._valueText.Foreground = e.NewValue as Brush;
        }
    }

    private static void OnReadOnlyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SettingRowButton button)
        {
            return;
        }

        // 用 Opacity 压暗而不是 IsEnabled：内容是我们自己建的 TextBlock，
        // 各自带着 Foreground/Opacity，系统对禁用按钮的处理压不灰它们 ——
        // 结果会是"看着能点、点下去没反应"。
        var readOnly = button.IsReadOnly;
        button.Opacity = readOnly ? 0.6 : 1;
        button.IsHitTestVisible = !readOnly;
        button.IsTabStop = !readOnly;
    }
}
