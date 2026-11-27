using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 单文本组件按钮：沿用 SettingRowButton 的描边/圆角/内边距语言，
/// 但不拆左右两栏，文字居中。用于页面底部的“应用 / 取消”这类动作。
/// </summary>
public sealed class ComponentTextButton : Button
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(ComponentTextButton),
        new PropertyMetadata(string.Empty, OnTextChanged));

    private readonly TextBlock _text = new()
    {
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center
    };

    public ComponentTextButton()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        Padding = new Thickness(12, 9, 12, 9);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);

        if (Application.Current?.Resources is { } resources &&
            resources.TryGetValue("CardStrokeColorDefaultBrush", out var brush) &&
            brush is Brush stroke)
        {
            BorderBrush = stroke;
        }

        Content = _text;
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ComponentTextButton button)
        {
            button._text.Text = e.NewValue as string ?? string.Empty;
        }
    }
}
