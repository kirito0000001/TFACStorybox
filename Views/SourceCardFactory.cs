using System;
using System.IO;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Views;

/// <summary>
/// 一张源文件卡造好之后要用的几个引用。
/// <paramref name="Badge"/> 是右上角那行「• 格式」；文件夹卡它是隐藏的占位，
/// 选中时才顶掉 <paramref name="FolderIcon"/> 显示「• 已选中」。
/// </summary>
internal sealed record SourceCardVisuals(
    Button Card,
    TextBlock Badge,
    string BadgeText,
    FontIcon? FolderIcon,
    Windows.UI.Color AccentColor);

/// <summary>
/// 源文件区的卡片外观：**只负责长相，不挂任何交互**。
///
/// 【为什么单独成类】`MainWindow.SourceFiles.cs` 有 3100 行，拆窗口时
/// 第二个窗口要画一模一样的卡 —— 复制一份就是两份真相。
/// 这里只收纯函数：给定名字/路径，返回卡片和角标，点击和右键菜单由调用方挂。
///
/// 【为什么只染文字、不铺底色】用户明确：只有文字的覆盖，颜色给文字，
/// 盖一块色块反而难看。所以角标就是一个彩色 TextBlock，没有背景没有边框。
/// </summary>
internal static class SourceCardFactory
{
    /// <summary>文件夹卡副标题最多统计多少个文件（超过标 `99+项`）。</summary>
    private const int MaxFolderSummaryFiles = 99;

    /// <summary>
    /// 递归量大小时最多扫多少个文件。
    ///
    /// 换成 DirectoryInfo.EnumerateFiles 之后实测约 10ms / 1353 个文件，
    /// 两万文件也就 150ms 左右 —— 所以这个上限只是防"目录结构异常庞大"的保险丝，
    /// 正常情况下根本碰不到。
    /// </summary>
    private const int MaxFolderSummaryScanFiles = 20000;

    /// <summary>卡片标题字号（源文件区统一 14，比素材卡小一号）。</summary>
    public const double CardTitleFontSize = 14;

    /// <summary>进游戏的内容用蓝（和主窗口同一个值）。</summary>
    public static Windows.UI.Color FeedsGameColor { get; } =
        ColorUtility.ParseColor("#5B8DEF", Microsoft.UI.Colors.CornflowerBlue);

    /// <summary>资料用绿。</summary>
    public static Windows.UI.Color NoGameColor { get; } =
        ColorUtility.ParseColor("#5BC08A", Microsoft.UI.Colors.MediumSeaGreen);

    /// <summary>
    /// 第一层大类的标题刷：按它**下面二层里进游戏的比例**做硬切换渐变。
    ///
    /// 【为什么大类要渐变】用户 2026-12-01：「一层也可以染色吧」——
    /// 「影像」这种大类，四个二层里三个进游戏、`原始素材` 不进，
    /// 单给一个蓝或绿都是错的。按比例切一刀，一眼看出"这类东西大体上是资产还是资料"。
    ///
    /// 【只有第一层分段】第二层自己就是单色（它自己就是一个格子，不需要比例）。
    ///
    /// 【全同色不做渐变】gameCount 或 noGameCount 为 0 时返回 null，
    /// 交给单色路径 —— 一条只有一种颜色的渐变没有意义。
    /// </summary>
    public static Brush? CreateTitleBrush(string categoryName)
    {
        var entry = SourceFileTaxonomy.All.FirstOrDefault(item =>
            string.Equals(item.Name, categoryName, StringComparison.OrdinalIgnoreCase));
        if (entry.Name is null || entry.Children.Length == 0)
        {
            return null;
        }

        var gameCount = entry.Children.Count(child => child.FeedsGame);
        var noGameCount = entry.Children.Length - gameCount;
        if (gameCount == 0 || noGameCount == 0)
        {
            return null;
        }

        var gameRatio = (double)gameCount / entry.Children.Length;
        var brush = new LinearGradientBrush
        {
            // 从左到右（字是横排的，横向分段才符合"前几成、后几成"的直觉）。
            StartPoint = new Windows.Foundation.Point(0, 0.5),
            EndPoint = new Windows.Foundation.Point(1, 0.5)
        };

        // 硬切换：两个 Stop 落在同一个 offset 上，中间不会出现过渡色。
        // 蓝在前、绿在后，和其他地方的颜色语序一致。
        brush.GradientStops.Add(new GradientStop
        {
            Color = FeedsGameColor,
            Offset = 0
        });
        brush.GradientStops.Add(new GradientStop
        {
            Color = FeedsGameColor,
            Offset = gameRatio
        });
        brush.GradientStops.Add(new GradientStop
        {
            Color = NoGameColor,
            Offset = gameRatio
        });
        brush.GradientStops.Add(new GradientStop
        {
            Color = NoGameColor,
            Offset = 1
        });

        return brush;
    }

    /// <summary>
    /// 文件夹卡的副标题：`4项 - 56 MB`。
    ///
    /// 【项数只看这一层】`Directory.EnumerateFiles` 默认 TopDirectoryOnly ——
    /// 数进去会把父层的数字撑大，而用户关心的是"这一格里有几样东西"。
    ///
    /// 【大小要递归】用户 2026-12-01：「空只有在没有文件且底下的大小真的为 0
    /// 的时候才显示，现在全部显示空，点进去才能看到大小」——
    /// 一个分类下面全是子文件夹时，当前层文件数是 0，但它**明明有东西**。
    ///
    /// 【显示规则】
    /// · 当前层没文件、递归也没大小 → `空`（真的空）
    /// · 当前层没文件、但子目录里有东西 → 只显示大小（`56 MB`），不带项数
    /// · 当前层有文件 → `4项 - 56 MB`，项数封顶 `99+项`
    /// </summary>
    public static string BuildFolderSummary(string directoryPath)
    {
        try
        {
            var topFiles = Directory.EnumerateFiles(directoryPath)
                .Take(MaxFolderSummaryFiles + 1)
                .ToList();
            var exceeded = topFiles.Count > MaxFolderSummaryFiles;
            if (exceeded)
            {
                topFiles.RemoveAt(topFiles.Count - 1);
            }

            var totalBytes = MeasureFolderBytes(directoryPath);

            if (topFiles.Count == 0)
            {
                return totalBytes == 0 ? "空" : FileSystemUtility.FormatFileSize(totalBytes);
            }

            var countText = exceeded
                ? $"{MaxFolderSummaryFiles}+项"
                : $"{topFiles.Count}项";

            return $"{countText} - {FileSystemUtility.FormatFileSize(totalBytes)}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "—";
        }
    }

    /// <summary>
    /// 递归量一个目录的总字节数。
    ///
    /// 【为什么要递归】见 <see cref="BuildFolderSummary"/>：分类下面是子文件夹时，
    /// 只看当前层永远是 0。
    ///
    /// 【为什么要封顶】每个文件要读一次大小（一次文件系统调用）。
    /// 用户以后会有上万文件的虚幻备份，那种目录递归到底会明显卡。
    /// 到上限就停 —— 显示的大小是"至少这么多"，比卡住强。
    /// </summary>
    public static long MeasureFolderBytes(string directoryPath)
    {
        long total = 0;
        var visited = 0;

        try
        {
            // ⚠️ 必须用 DirectoryInfo.EnumerateFiles，不能用
            // Directory.EnumerateFiles + new FileInfo(file).Length。
            //
            // 前者返回的 FileInfo **已经把 Length 预填好了** —— 底层 FindFirstFile
            // 拿到的 WIN32_FIND_DATA 里本来就有大小。后者拿到的是字符串，
            // new FileInfo(path) 会**再查一次盘**，等于每个文件查两遍。
            // 实测 1353 个文件（12 GB）：77 ms → 10 ms，快 7.7 倍。
            var directory = new DirectoryInfo(directoryPath);
            foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                if (visited++ >= MaxFolderSummaryScanFiles)
                {
                    break;
                }

                try
                {
                    total += file.Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 文件刚好被删/占用：跳过，不影响其余统计。
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 枚举到一半没权限：已量的照用。
        }

        return total;
    }

    /// <summary>格式角标的颜色（认不出来给中性灰）。</summary>
    public static Windows.UI.Color GetFormatColor(string extension)
    {
        var fallback = ColorUtility.ParseColor("#8C8C8C", Microsoft.UI.Colors.Gray);

        return extension switch
        {
            // 音频
            "WAV" or "MP3" or "OGG" or "FLAC" or "M4A" or "AAC"
                => ColorUtility.ParseColor("#5BC08A", fallback),
            // 位图
            "PNG" or "JPG" or "JPEG" or "WEBP" or "BMP" or "GIF" or "TGA" or "TIF" or "TIFF"
                => ColorUtility.ParseColor("#4FB3D9", fallback),
            // 分层工程
            "PSD" or "PSB" => ColorUtility.ParseColor("#5B8DEF", fallback),
            "CLIP" => ColorUtility.ParseColor("#A97BE0", fallback),
            // 矢量
            "AI" or "SVG" or "EPS" => ColorUtility.ParseColor("#E0A25B", fallback),
            // 文档
            "PDF" or "DOC" or "DOCX" or "TXT" or "MD"
                => ColorUtility.ParseColor("#D98C8C", fallback),
            // 视频 / 压缩包
            "MP4" or "MOV" or "AVI" or "MKV"
                => ColorUtility.ParseColor("#7FC26B", fallback),
            "ZIP" or "RAR" or "7Z" => ColorUtility.ParseColor("#B0A36B", fallback),
            _ => fallback
        };
    }

    /// <summary>
    /// 文件夹卡：标题（可带渐变刷）+ 摘要 + 右上角文件夹图标 + 隐藏的选中角标位。
    /// <paramref name="nameColor"/> 可空 —— 认不出归属的目录就用默认前景色。
    /// </summary>
    public static SourceCardVisuals CreateFolderContent(
        string name,
        string summary,
        Windows.UI.Color? nameColor,
        Brush? titleBrush,
        Windows.UI.Color accentColor)
    {
        var content = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };

        var title = CardShell.CreateTitle(name, nameColor, CardTitleFontSize);
        if (titleBrush is not null)
        {
            title.Foreground = titleBrush;
        }

        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 48, 0),
            Children =
            {
                title,
                CardShell.CreateSubtitle(summary)
            }
        };
        content.Children.Add(text);

        var folderIcon = new FontIcon
        {
            Glyph = "\uE8B7", // 文件夹
            FontSize = 14,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        };
        content.Children.Add(folderIcon);

        // 选中角标：文件夹没有"格式"，平时藏着，选中时才顶掉图标显示「• 已选中」。
        var badge = new TextBlock
        {
            Text = string.Empty,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed
        };
        content.Children.Add(badge);

        var card = CardShell.CreateFlatCard(null, content);
        // 内容要撑满，右上角那块才是卡片右上角（见 CreateFileContent 的注释）。
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;

        return new SourceCardVisuals(card, badge, string.Empty, folderIcon, accentColor);
    }

    /// <summary>
    /// 文件卡：**通用扁卡** + 右上角一行「• 格式」，格式用专属颜色。
    ///
    /// 【为什么不用带图卡】原来复用了 190×220 的图卡，非图片文件没有缩略图，
    /// 只能在中间摆一个大写的扩展名 —— 格式成了主角、文件名被挤没。
    /// </summary>
    public static SourceCardVisuals CreateFileContent(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrEmpty(extension))
        {
            extension = "FILE";
        }

        long size = 0;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (IOException)
        {
            // 文件刚好被删/占用：大小留空，不为它让整张卡失败。
        }

        // 右边留出角标的位置，否则长文件名会从角标底下穿过去。
        var textStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 56, 0),
            Children =
            {
                CardShell.CreateTitle(Path.GetFileNameWithoutExtension(path), null, CardTitleFontSize),
                CardShell.CreateSubtitle(size > 0 ? FileSystemUtility.FormatFileSize(size) : "—")
            }
        };

        var accentColor = GetFormatColor(extension);
        var badge = new TextBlock
        {
            Text = $"• {extension}",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(accentColor),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        };

        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        content.Children.Add(textStack);
        content.Children.Add(badge);

        var card = CardShell.CreateFlatCard(path, content);
        // ⚠️ 卡片的样式默认 HorizontalContentAlignment=Left，内容格只会和文字一样宽，
        // 角标的 Right/Top 就变成"文字右边/内容上边"，而不是卡片右上角（2026-11-30 用户截图）。
        // 必须把内容撑满，角标才是真的贴右上角。
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;

        return new SourceCardVisuals(card, badge, badge.Text, null, accentColor);
    }
}
