using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Views;

/// <summary>
/// 「文本」分区表格的视觉构建：表头行、数据行与行内各格的刷新方法。
/// 列宽在这里统一定义，表头与数据行共用，保证列对齐。
/// </summary>
internal static class TextTableRowFactory
{
    /// <summary>行高。固定高度是虚拟化能工作的前提（变高会让滚动条乱跳）。</summary>
    public const double RowHeight = 34;

    /// <summary>
    /// 列宽：章节 / 小节 / 句 / 说话人 / 标记 固定，正文列占满剩余宽度。
    /// 标记列宽 72，可并排容纳「⚠/📝」和「✅」两个字符。
    /// </summary>
    public static readonly double[] FixedColumnWidths = [92, 88, 56, 104, 72];

    private const double CellPaddingX = 8;

    // 资源画刷缓存：创建一行需要多个控件画刷，缓存在每次铺表开头清空一次，
    // 避免滚动实例化行时反复查找 Application.Current.Resources。
    private static Brush? _cardStrokeBrush;
    private static Brush? _cautionBrush;
    private static Brush? _headerBackgroundBrush;

    internal static Brush? CardStrokeBrush => _cardStrokeBrush ??= ResolveBrush("CardStrokeColorDefaultBrush");

    internal static Brush? CautionBrush => _cautionBrush ??= ResolveBrush("SystemFillColorCautionBrush");

    private static Brush? HeaderBackgroundBrush =>
        _headerBackgroundBrush ??= ResolveBrush("SolidBackgroundFillColorSecondaryBrush");

    /// <summary>资源 / 主题可能变了时清一下（每次铺表开头和换主题时调）。</summary>
    internal static void ResetCachedBrushes()
    {
        _cardStrokeBrush = null;
        _cautionBrush = null;
        _headerBackgroundBrush = null;
    }

    /// <summary>一行 + 它里面那几个后面要动的元素。</summary>
    /// <param name="Root">整行。</param>
    /// <param name="TextCell">正文那个格子（行内编辑要拿它的位置和宽度）。</param>
    /// <param name="TextBlock">正文文本（搜索高亮、改完回写都动它）。</param>
    /// <param name="MarkerCell">标记格（备注 / 问题 / 语音）。</param>
    /// <param name="SpeakerCell">说话人格子（双击可编辑说话人）。</param>
    /// <param name="SpeakerBlock">说话人文本（显示名与颜色）。</param>
    internal sealed record RowVisual(
        Grid Root,
        Border TextCell,
        TextBlock TextBlock,
        TextBlock MarkerBlock,
        Border SpeakerCell,
        TextBlock SpeakerBlock);

    public static Grid CreateHeader()
    {
        var grid = CreateGrid();
        grid.Background = HeaderBackgroundBrush;

        // 列序：章节 0 / 小节 1 / 句 2 / 说话人 3 / 正文 4（星号） / 标记 5。
        // ⚠️ 标题必须按这个列序摆 —— 循环里一旦多摆一格，正文列就会和"标记"标题撞在一起
        //（列是 Grid 定义的，摆错不报错，只是文字压在别人身上）。
        var titles = new[] { "章节", "小节", "句", "说话人" };
        for (var index = 0; index < titles.Length; index++)
        {
            grid.Children.Add(CreateCell(
                new TextBlock
                {
                    Text = titles[index],
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Opacity = 0.85
                },
                index,
                withRightBorder: index is 0 or 2));
        }

        grid.Children.Add(CreateCell(
            new TextBlock
            {
                Text = "正文",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Opacity = 0.85
            },
            4,
            withRightBorder: false,
            isTextColumn: true));

        grid.Children.Add(CreateCell(
            new TextBlock
            {
                Text = "标记",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Opacity = 0.85,
                HorizontalAlignment = HorizontalAlignment.Center
            },
            5));

        return grid;
    }

    /// <summary>
    /// 建一行。
    /// </summary>
    /// <param name="row">数据。</param>
    /// <param name="speakerBrush">说话人染色（可以给 null = 不染色）。</param>
    /// <param name="hasVoice">
    /// 当前语音标识语种下这一句有没有语音。标识关掉时传 false ——
    /// 关掉就是"不显示 ✅"，不是"没有语音"，这里只负责画。
    /// </param>
    /// <param name="markMissing">
    /// 打开「标注未配 / 标注语种缺失」后，这一行要不要打 ❌。
    /// 标注只画在标记列，不改变表格行数。
    /// </param>
    public static RowVisual CreateRow(
        TextTableRow row,
        Func<string, Brush?>? speakerBrush,
        bool hasVoice = false,
        bool markMissing = false,
        string? speakerDisplayName = null)
    {
        var grid = CreateGrid();

        grid.Children.Add(CreateCell(NewText(row.ChapterCode), 0, withRightBorder: true));
        grid.Children.Add(CreateCell(NewText(Services.StorySectionDisplay.FormatName(row.Section)), 1));

        var number = NewText(row.RowName);
        number.HorizontalAlignment = HorizontalAlignment.Right;
        number.Opacity = 0.7;
        grid.Children.Add(CreateCell(number, 2, withRightBorder: true));

        var speaker = NewText(string.Empty);
        var speakerCell = CreateCell(speaker, 3, withRightBorder: true);
        grid.Children.Add(speakerCell);

        var text = NewText(string.Empty);
        var textCell = CreateCell(text, 4, withRightBorder: false, isTextColumn: true);
        grid.Children.Add(textCell);

        var marker = NewText(string.Empty);
        marker.FontSize = 12;
        marker.HorizontalAlignment = HorizontalAlignment.Center;
        var markerCell = CreateCell(marker, 5);
        grid.Children.Add(markerCell);

        var visual = new RowVisual(grid, textCell, text, marker, speakerCell, speaker);
        ApplyTextVisual(visual, row.Text);
        ApplySpeakerVisual(visual, row, speakerBrush, speakerDisplayName);
        ApplyMarkerVisual(visual, row, hasVoice, markMissing);
        return visual;
    }

    /// <summary>刷新正文格：正文文本与悬停全文。</summary>
    public static void ApplyTextVisual(RowVisual visual, string? text)
    {
        var value = text ?? string.Empty;
        visual.TextBlock.Text = value;
        ToolTipService.SetToolTip(visual.TextCell, string.IsNullOrWhiteSpace(value) ? "（空）" : value);
    }

    /// <summary>
    /// 刷新说话人格：显示名 / 旁白、角色颜色、悬停的原始写法。
    /// 能对上角色卡显示中文名，否则保留存档里的写法；空串按旁白显示。
    /// </summary>
    public static void ApplySpeakerVisual(
        RowVisual visual,
        TextTableRow row,
        Func<string, Brush?>? speakerBrush,
        string? speakerDisplayName)
    {
        var rawSpeaker = row.Speaker;
        var speakerText = string.IsNullOrWhiteSpace(speakerDisplayName)
            ? (string.IsNullOrWhiteSpace(rawSpeaker) ? "旁白" : rawSpeaker)
            : speakerDisplayName;
        visual.SpeakerBlock.Text = speakerText;
        visual.SpeakerBlock.Opacity = string.IsNullOrWhiteSpace(rawSpeaker) ? 0.45 : 1;

        if (!string.IsNullOrWhiteSpace(rawSpeaker) && speakerBrush?.Invoke(rawSpeaker) is { } brush)
        {
            visual.SpeakerBlock.Foreground = brush;
        }
        else
        {
            visual.SpeakerBlock.ClearValue(TextBlock.ForegroundProperty);
        }

        ToolTipService.SetToolTip(
            visual.SpeakerCell,
            !string.IsNullOrWhiteSpace(rawSpeaker) &&
            !string.Equals(speakerText, rawSpeaker, StringComparison.Ordinal)
                ? rawSpeaker
                : null);
    }

    /// <summary>刷新标记列：问题 / 备注 / 语音状态，问题行用告警色。</summary>
    public static void ApplyMarkerVisual(RowVisual visual, TextTableRow row, bool hasVoice, bool markMissing)
    {
        visual.MarkerBlock.Text = BuildMarkerText(row, hasVoice, markMissing);
        if (row.HasIssues && CautionBrush is { } issueBrush)
        {
            visual.MarkerBlock.Foreground = issueBrush;
        }
        else if (!row.HasIssues)
        {
            visual.MarkerBlock.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    /// <summary>
    /// 标记列的文字：问题 / 备注 / 语音状态。
    ///
    /// 一格里最多摆两个字符：问题压过备注（更要紧），语音状态追加在最后 ——
    /// ✅ = 当前语种已配；❌ = 打开「标注未配 / 标注语种缺失」后没配的行。
    /// 三者都没有就留空（不占视觉）。
    /// </summary>
    public static string BuildMarkerText(TextTableRow row, bool hasVoice, bool markMissing)
    {
        var marker = row.HasIssues ? "⚠" : row.TodoCount > 0 ? "📝" : string.Empty;

        if (hasVoice)
        {
            return marker + "✅";
        }

        return markMissing ? marker + "❌" : marker;
    }

    private static Grid CreateGrid()
    {
        var grid = new Grid
        {
            Height = RowHeight,
            // 透明背景使 Grid / Border 参与命中测试，整行点击与单元格双击才能收到事件。
            Background = RowBrush,
            BorderBrush = CardStrokeBrush,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };

        foreach (var width in FixedColumnWidths)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        }

        // 正文列：吃满剩余。最后一列（标记）在固定列里，所以这里插的是倒数第二列。
        grid.ColumnDefinitions.Insert(4, new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
            MinWidth = 160
        });

        return grid;
    }

    private static Border CreateCell(
        UIElement content,
        int column,
        bool withRightBorder = false,
        bool isTextColumn = false)
    {
        var border = new Border
        {
            Padding = new Thickness(CellPaddingX, 0, CellPaddingX, 0),
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = RowBrush,
            BorderBrush = CardStrokeBrush,
            BorderThickness = withRightBorder ? new Thickness(0, 0, 1, 0) : new Thickness(0),
            Child = content
        };

        if (isTextColumn)
        {
            // 正文格子：内容靠左、垂直居中；背景留给选中/编辑时用。
            border.HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        Grid.SetColumn(border, column);
        return border;
    }

    private static TextBlock NewText(string? text)
    {
        return new TextBlock
        {
            Text = text ?? string.Empty,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    internal static Brush? ResolveBrush(string key)
    {
        return Application.Current?.Resources is { } resources && resources.TryGetValue(key, out var value)
            ? value as Brush
            : null;
    }

    /// <summary>
    /// 行 / 格的透明底色，全表共享一个实例。
    /// 约定只读：选中底色是**整体替换** Background，不改这个画刷本身。
    /// </summary>
    public static Brush RowBrush { get; } = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    /// <summary>
    /// 选中行的底色。**不跟主题走**：主题里的 ListView 选中色是按"系统列表项"调的，
    /// 用在自绘行上偏亮/偏暗都不对；这里固定一个品牌青的低透明度，深浅两套主题都读得清。
    /// </summary>
    public static Brush SelectionBrush { get; } =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0x2A, 0x00, 0x8F, 0x8D));
}
