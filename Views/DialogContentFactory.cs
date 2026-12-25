using System;
using System.Linq;
using System.Text;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AxTools.UpdateKit;

namespace GalExcleTools.Views;

internal static class DialogContentFactory
{
    public static ScrollViewer CreateProjectRootHelpContent()
    {
        var panel = CreateHelpPanel();
        panel.Children.Add(CreateHelpHeading("工作区是什么"));
        panel.Children.Add(CreateHelpParagraph("工作区是所有 GalExcleTools 项目的总存放目录。项目文件都保存在这里；程序启动时会先检查它，目录不存在会自动创建。"));
        panel.Children.Add(CreateHelpHeading("怎么更改"));
        panel.Children.Add(CreateHelpParagraph("左键点击「工作区路径」这一行，选择新的父目录。程序会在所选目录下使用 GalExcelProject 文件夹，路径显示在这一行右侧。"));
        panel.Children.Add(CreateHelpCodeBlock("""
            示例：
            选择父目录：E:\VNWork
            实际工作区：E:\VNWork\GalExcelProject
            """));
        panel.Children.Add(CreateHelpParagraph("右侧路径为绿色表示已就绪，为红色表示路径不可用、需要重新选择；悬停可查看完整路径和状态说明。右键点击这一行可再次打开本说明。"));
        panel.Children.Add(CreateHelpHeading("迁移规则"));
        panel.Children.Add(CreateHelpParagraph("更换工作区时，程序会先把旧目录里的项目文件复制到新目录并逐个校验，确认无误后才保存新路径并删除旧目录。中途失败或取消会保留原目录和原设置。"));
        panel.Children.Add(CreateHelpParagraph("工作区里的 .GalExcleTools 是工具箱私有缓存、临时处理和更新工作目录，不会跟着搬迁；到新位置后按需重建，不占搬迁时间。"));
        panel.Children.Add(CreateHelpHeading("注意事项"));
        panel.Children.Add(CreateHelpParagraph("新工作区不能放在旧工作区里面；迁移大量文件期间请不要关机、拔盘或强行结束程序。"));

        return CreateHelpScrollViewer(panel);
    }

    public static ScrollViewer CreateToolLinkInfoContent(
        ToolLinkDefinition definition,
        ToolLinkState state,
        bool canClearOverride = false)
    {
        var panel = CreateHelpPanel();
        panel.Children.Add(CreateHelpHeading("这个工具做什么"));
        panel.Children.Add(CreateHelpParagraph(definition.Description));
        panel.Children.Add(CreateHelpHeading("当前状态"));
        panel.Children.Add(CreateHelpParagraph(state.Detail));
        panel.Children.Add(CreateHelpParagraph(
            "左键点击设置里的这一行：选择安装文件夹，程序会在其中寻找对应的可执行文件。"));
        if (canClearOverride)
        {
            panel.Children.Add(CreateHelpParagraph(
                "当前是手动连结。点下方「清除连结（恢复自动）」会删除手动路径，回到随包优先或自动探测。"));
        }
        panel.Children.Add(CreateHelpHeading("获取与下载"));
        foreach (var download in definition.Downloads)
        {
            var linkPanel = new StackPanel { Spacing = 2 };
            linkPanel.Children.Add(new HyperlinkButton
            {
                Content = download.Label,
                NavigateUri = new Uri(download.Url),
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left
            });
            linkPanel.Children.Add(new TextBlock
            {
                Text = download.Url,
                FontSize = 11,
                Opacity = 0.62,
                TextWrapping = TextWrapping.Wrap,
                Width = 420
            });
            panel.Children.Add(linkPanel);
        }

        return CreateHelpScrollViewer(panel);
    }

    public static UIElement CreateAssetIndexSyncResultContent(AssetIndexSyncResult result)
    {
        var panel = CreateResultPanel();
        var chapterCount = result.Changes
            .Select(change => (change.ProjectName, change.ChapterCode))
            .Distinct()
            .Count();
        panel.Children.Add(new TextBlock
        {
            Text = $"已扫描 {result.ScannedCsvCount} 个 CSV，更新 {result.ChangedCsvCount} 个 CSV，变更 {result.ChangeCount} 处，异常 {result.WarningCount} 处。",
            TextWrapping = TextWrapping.Wrap
        });

        if (result.ChangeCount > 0)
        {
            panel.Children.Add(CreateSubtleParagraph(
                $"涉及 {chapterCount} 个章节。改动已经写进章节文件，不需要再保存。"));
            panel.Children.Add(CreateResultHeading("变更明细（按章节摘要）"));
            panel.Children.Add(CreateScrollableTextBlock(BuildAssetIndexChangeGroups(result)));
            panel.Children.Add(CreateSubtleParagraph(
                "每章最多列 8 条；完整清单可以点下方“复制变更清单”。"));
        }

        if (result.Warnings.Count > 0)
        {
            panel.Children.Add(CreateResultHeading("需要注意的数据"));
            panel.Children.Add(CreateScrollableTextBlock(string.Join("\n", result.Warnings.Take(80).Select(warning =>
                $"{warning.ChapterName}（{warning.ChapterCode}）第 {warning.RowNumber} 句「{FormatRowName(warning.RowName)}」 {warning.ColumnName}: {warning.Message}"))));
            panel.Children.Add(CreateSubtleParagraph(
                "这些行没有被强行改动。可以打开对应章节逐句确认，或在章节卡右键「修复」做单章检查。"));
        }

        panel.Children.Add(CreateResultHeading("接下来可以做什么"));
        panel.Children.Add(CreateSubtleParagraph(
            result.WarningCount > 0
                ? "先处理上面的异常，再打开章节复核；需要换素材的句子可以在剧情编辑器里手动改。索引同步不会覆盖剧情文本。"
                : "可以打开受影响章节复核；如果这次改动不符合预期，到章节卡右键「修复」检查，或按变更清单手工改回。"));

        return panel;
    }

    /// <summary>
    /// 同步结果里只给“按章节摘要”，不再把 1700 多行完整路径平铺出来。
    /// 每章先给列分布，再列前 8 条；完整清单走“复制变更清单”。
    /// </summary>
    private static string BuildAssetIndexChangeGroups(AssetIndexSyncResult result)
    {
        var builder = new StringBuilder();
        foreach (var group in result.Changes
            .GroupBy(change => new { change.ProjectName, change.ProjectCode, change.ChapterName, change.ChapterCode })
            .OrderBy(group => group.Key.ProjectName)
            .ThenBy(group => ChapterCodeService.GetSortKey(group.Key.ChapterCode, group.Key.ProjectCode)))
        {
            builder.AppendLine($"{group.Key.ChapterName}（{group.Key.ChapterCode}） · {group.Count()} 处");
            var columns = group
                .GroupBy(change => change.ColumnName)
                .OrderBy(column => column.Key)
                .Select(column => $"{column.Key} {column.Count()} 处");
            builder.AppendLine($"  列：{string.Join("、", columns)}");
            foreach (var change in group.Take(8))
            {
                builder.AppendLine(
                    $"  第 {change.RowNumber} 句「{FormatRowName(change.RowName)}」 {change.ColumnName}: {change.OldValueLabel} → {change.NewValueLabel}");
            }

            if (group.Count() > 8)
            {
                builder.AppendLine($"  ……还有 {group.Count() - 8} 处");
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static string FormatRowName(string? rowName)
    {
        return string.IsNullOrWhiteSpace(rowName) ? "未命名" : rowName;
    }

    public static UIElement CreateChapterRepairResultContent(ChapterRepairResult result)
    {
        var panel = CreateResultPanel();
        panel.Children.Add(new TextBlock
        {
            Text = $"已扫描 {result.ScannedCsvCount} 个 CSV，发现 {result.IssueCount} 处异常。其中 {result.AutoFixableCount} 处可以自动归零修复。",
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(CreateScrollableTextBlock(string.Join("\n", result.Issues.Take(100).Select(issue =>
            $"{issue.ProjectName}/{issue.ChapterName}/{issue.CsvName} 行{issue.RowName} {issue.ColumnName}: {issue.Message}{(issue.CanAutoFix ? " [可自动修复]" : " [需手动确认]")}"))));

        return panel;
    }

    /// <summary>
    /// 「发现新版本」确认对话框的正文：版本对照 + 包信息 + 更新公告。
    /// 公告为空时给一句兜底文案，不留空白区（空白会被误读成「公告没加载出来」）。
    /// </summary>
    public static UIElement CreateUpdatePromptBody(
        string currentVersion,
        string newVersion,
        string channelText,
        string packageName,
        long packageSize,
        string? releaseNotes)
    {
        var panel = CreateResultPanel();
        panel.Width = 520;

        var summary = new StackPanel { Spacing = 4 };
        summary.Children.Add(new TextBlock { Text = $"当前版本：{currentVersion}" });
        summary.Children.Add(new TextBlock { Text = $"新版本：{newVersion}" });
        summary.Children.Add(new TextBlock { Text = $"更新包：{packageName}" });
        summary.Children.Add(new TextBlock
        {
            Text = $"包大小：{UpdateDownloadProgress.FormatSize(packageSize)}"
        });
        panel.Children.Add(summary);

        panel.Children.Add(CreateResultHeading("更新公告"));
        panel.Children.Add(new Border
        {
            MaxHeight = 200,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(6),
            Background = Application.Current.Resources["LayerFillColorAltBrush"] as Brush,
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(releaseNotes) ? "本次 Release 没有填写更新公告。" : releaseNotes,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        });

        panel.Children.Add(CreateSubtleParagraph(
            "更新包会先完成大小、SHA-256 与包结构校验；校验通过后工具箱退出，由外部的热更新程序覆盖安装目录并自动重新打开。"));

        return panel;
    }

    private static ScrollViewer CreateHelpScrollViewer(UIElement content)
    {
        return new ScrollViewer
        {
            Width = 440,
            MaxHeight = 420,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Auto,
            Content = content
        };
    }

    private static StackPanel CreateHelpPanel()
    {
        return new StackPanel
        {
            Spacing = 12,
            Width = 420,
            HorizontalAlignment = HorizontalAlignment.Left
        };
    }

    private static StackPanel CreateResultPanel()
    {
        return new StackPanel
        {
            Spacing = 10,
            Width = 720
        };
    }

    private static TextBlock CreateHelpHeading(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
    }

    internal static TextBlock CreateResultHeading(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
    }

    private static TextBlock CreateHelpParagraph(string text)
    {
        return new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Width = 420,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
        };
    }

    internal static TextBlock CreateSubtleParagraph(string text)
    {
        return new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
        };
    }

    private static Border CreateHelpCodeBlock(string text)
    {
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Background = Application.Current.Resources["LayerFillColorAltBrush"] as Brush,
            Child = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Consolas"),
                Width = 396,
                TextWrapping = TextWrapping.Wrap
            }
        };
    }

    private static UIElement CreateScrollableTextBlock(string text)
    {
        return new ScrollViewer
        {
            MaxHeight = 260,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Consolas"),
                Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            }
        };
    }
}
