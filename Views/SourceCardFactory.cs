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
/// 源文件卡片控件与角标引用；文件夹卡额外返回副标题，便于异步更新目录摘要。
/// </summary>
internal sealed record SourceCardVisuals(
    Button Card,
    TextBlock Badge,
    string BadgeText,
    FontIcon? FolderIcon,
    Windows.UI.Color AccentColor,
    TextBlock? Subtitle = null);

/// <summary>源文件卡片外观工厂：只创建控件与颜色，交互由调用方绑定。</summary>
internal static class SourceCardFactory
{
    /// <summary>文件夹卡副标题最多统计多少个文件（超过标 `99+项`）。</summary>
    private const int MaxFolderSummaryFiles = 99;

    /// <summary>递归统计目录大小时最多扫描的文件数。</summary>
    private const int MaxFolderSummaryScanFiles = 20000;

    /// <summary>卡片标题字号（源文件区统一 14，比素材卡小一号）。</summary>
    public const double CardTitleFontSize = 14;

    /// <summary>进入游戏的内容使用的颜色。</summary>
    public static Windows.UI.Color FeedsGameColor { get; } =
        ColorUtility.ParseColor("#5B8DEF", Microsoft.UI.Colors.CornflowerBlue);

    /// <summary>不进入游戏的内容使用的颜色。</summary>
    public static Windows.UI.Color NoGameColor { get; } =
        ColorUtility.ParseColor("#5BC08A", Microsoft.UI.Colors.MediumSeaGreen);

    /// <summary>按大类下进入游戏的二层比例生成硬切渐变刷；全部同色时返回 null。</summary>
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

    /// <summary>文件夹标题颜色：第一/二层按是否进游戏染色，自定义层返回 null。</summary>
    public static Windows.UI.Color? GetFolderNameColor(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return null;
        }

        var parts = relativePath.Split('/');
        if (parts.Length == 1)
        {
            foreach (var entry in SourceFileTaxonomy.All)
            {
                if (string.Equals(entry.Name, parts[0], StringComparison.OrdinalIgnoreCase))
                {
                    return entry.FeedsGame ? FeedsGameColor : NoGameColor;
                }
            }

            return null;
        }

        if (parts.Length != 2)
        {
            return null;
        }

        foreach (var (categoryName, _, children) in SourceFileTaxonomy.All)
        {
            if (!string.Equals(categoryName, parts[0], StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var (childName, feedsGame) in children)
            {
                if (string.Equals(childName, parts[1], StringComparison.OrdinalIgnoreCase))
                {
                    return feedsGame ? FeedsGameColor : NoGameColor;
                }
            }

            return null;
        }

        return null;
    }

    /// <summary>
    /// 文件夹卡副标题：当前层文件数只统计直属文件，大小递归统计。
    /// 无直属文件时只显示大小或「空」；超过 99 个文件显示「99+项」。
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

    /// <summary>递归统计目录总字节数，最多扫描 <see cref="MaxFolderSummaryScanFiles"/> 个文件。</summary>
    public static long MeasureFolderBytes(string directoryPath)
    {
        long total = 0;
        var visited = 0;

        try
        {
            // DirectoryInfo.EnumerateFiles 返回的 FileInfo 已包含 Length，无需再次查询。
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

        var subtitle = CardShell.CreateSubtitle(summary);
        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 48, 0),
            Children =
            {
                title,
                subtitle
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
        // 内容撑满卡片，右上角角标才会贴在卡片右上角。
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;

        return new SourceCardVisuals(card, badge, string.Empty, folderIcon, accentColor, subtitle);
    }

    /// <summary>文件卡：显示文件名、大小与格式角标。</summary>
    public static SourceCardVisuals CreateFileContent(string path, long size)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrEmpty(extension))
        {
            extension = "FILE";
        }

        // 右侧留出角标位置，避免长文件名与角标重叠。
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
        // 内容必须撑满卡片，否则右上角角标会贴在文字右边而不是卡片右上角。
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;

        return new SourceCardVisuals(card, badge, badge.Text, null, accentColor);
    }
}
