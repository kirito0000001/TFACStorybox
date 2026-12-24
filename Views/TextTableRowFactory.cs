using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Views;

/// <summary>
/// 「文本」分区表格的视觉构建：表头一行、数据行一行。
///
/// <para>
/// 【为什么单独一个文件】语音页和本地化页各有一套行构建（`MainWindow.Workbench.TextTool.cs`），
/// 那两套的列是"正文 + 语音文件/译文"，和这里的"章节/小节/句/说话人/正文/标记"不一样。
/// 硬合并会把两边都改难。所以这里只服务文本分区，但**列宽只定义一份**
/// （<see cref="ColumnWidths"/>），表头和数据行共用，永远不会错位。
/// </para>
/// </summary>
internal static class TextTableRowFactory
{
    /// <summary>行高。固定高度是虚拟化能工作的前提（变高会让滚动条乱跳）。</summary>
    public const double RowHeight = 34;

    /// <summary>
    /// 列宽：章节 / 小节 / 句 / 说话人 / 标记 固定，正文那列吃满剩余。
    ///
    /// 标记列从 56 放宽到 72：语音标识打开后，这一格要能并排放下
    /// 「⚠/📝」和「✅」两个字符（用户 2026-12-12）。
    /// </summary>
    public static readonly double[] FixedColumnWidths = [92, 88, 56, 104, 72];

    private const double CellPaddingX = 8;

    // 资源画刷缓存：以前每造一行要做 7 次 Application.Current.Resources 查找
    // （Grid 1 + 每个单元格 1 次），500 行就是 3500 次；视口虚拟化后虽然只造几十行，
    // 滚动时仍会反复造行，缓存成静态引用把查找降到每次铺表 1 次（主题可能在两次铺表间变）。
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
    /// <param name="SpeakerCell">说话人格子（双击改说话人，用户 2026-12-12）。</param>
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

        // 说话人：存的是代号（`Xia`）或临时名字（`？`、`店员`）。
        // 能对上角色卡就显示中文名（用户 2026-12-12：「不是英文代号，要显示中文名称」），
        // 悬停给原始写法 —— 写剧情时要对着代号填列。
        var rawSpeaker = row.Speaker;
        var speakerText = string.IsNullOrWhiteSpace(speakerDisplayName)
            ? (string.IsNullOrWhiteSpace(rawSpeaker) ? "旁白" : rawSpeaker)
            : speakerDisplayName;
        var speaker = NewText(speakerText);
        speaker.Opacity = string.IsNullOrWhiteSpace(rawSpeaker) ? 0.45 : 1;
        if (speakerBrush?.Invoke(rawSpeaker) is { } brush && !string.IsNullOrWhiteSpace(rawSpeaker))
        {
            speaker.Foreground = brush;
        }

        var speakerCell = CreateCell(speaker, 3, withRightBorder: true);
        if (!string.IsNullOrWhiteSpace(rawSpeaker) &&
            !string.Equals(speakerText, rawSpeaker, StringComparison.Ordinal))
        {
            ToolTipService.SetToolTip(speakerCell, rawSpeaker);
        }

        grid.Children.Add(speakerCell);

        var text = NewText(row.Text);
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var textCell = CreateCell(text, 4, withRightBorder: false, isTextColumn: true);
        grid.Children.Add(textCell);

        var marker = NewText(BuildMarkerText(row, hasVoice, markMissing));
        marker.FontSize = 12;
        marker.HorizontalAlignment = HorizontalAlignment.Center;
        if (row.HasIssues)
        {
            marker.Foreground = CautionBrush ?? marker.Foreground;
        }

        var markerCell = CreateCell(marker, 5);
        grid.Children.Add(markerCell);

        // 悬停给全文：表格里是单行省略，长句只能靠这一下看全。
        ToolTipService.SetToolTip(
            textCell,
            string.IsNullOrWhiteSpace(row.Text) ? "（空）" : row.Text);

        return new RowVisual(grid, textCell, text, marker, speakerCell, speaker);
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
            // ⚠️ 透明背景是为了**能被点到**：Grid/Border 没有背景时不参与命中测试，
            // 整行点击、正文格双击都会直接穿透过去（这个坑在别处也踩过）。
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

    private static TextBlock NewText(string text)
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
    /// 行 / 格的透明底色。**全表共享一个实例**：以前每行 7 个格子各 new 一个透明画刷，
    /// 一千行就是七千个一模一样的画笔（用户 2026-12-11 报「加载卡顿」，这笔账一并收掉）。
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
