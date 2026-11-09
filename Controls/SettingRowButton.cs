using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

/// <summary>
/// 「整行按钮」的统一构造器 —— 左标签、右值的可点/只读行。
///
/// 为什么是静态类而不是 <c>UserControl</c>：XAML 里这些行都是**空 Button + x:Name**，
/// 内容（两个 TextBlock + 两列 Grid）在代码里建。做成 UserControl 反而要在 XAML 里
/// 改一圈控件类型，收益只是形式上的统一；而把"怎么建"这件事收到一个地方，
/// 才是真正解决重复的部分。
///
/// 视觉由 <c>CharacterSettingButtonStyle</c>（可点）与
/// <c>SettingRowButtonDisabledStyle</c>（只读/不可点）两个样式承担，本类只换样式。
/// </summary>
internal static class SettingRowButton
{
    /// <summary>填内容：左侧 12px 次级标签，右侧 15px 半粗值。</summary>
    public static void Update(Button button, string label, string value)
    {
        if (button is null)
        {
            return;
        }

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center
        };

        var valueText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "（未设置）" : value,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(valueText, 1);

        grid.Children.Add(labelText);
        grid.Children.Add(valueText);
        button.Content = grid;
    }

    /// <summary>
    /// 切"可点 / 只读"两种外观。
    ///
    /// **不要用 IsEnabled**：行内文字是代码建的 TextBlock，各自带着 Foreground/Opacity，
    /// 系统对禁用按钮的处理改的是模板里的 Foreground，压不灰这些子元素 ——
    /// 结果是"看着能点、点下去没反应"。换到只读样式（整体 Opacity + 关掉命中测试）才有效。
    /// </summary>
    public static void SetInteractive(Button button, bool interactive)
    {
        if (button is null)
        {
            return;
        }

        if (Application.Current.Resources[interactive
                ? "CharacterSettingButtonStyle"
                : "SettingRowButtonDisabledStyle"] is Style style)
        {
            button.Style = style;
        }
    }
}
