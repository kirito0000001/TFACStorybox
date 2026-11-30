using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Views;

/// <summary>
/// 导入项目的确认面板：识别结果 + 勾选项 + **替换/合并**开关。
///
/// 【用户 2026-11-30 定的流程】先识别包 → 再勾选 → 多一个「替换 / 合并」。
/// 语义差别很大，所以开关旁边必须写清楚：
///   · 替换 = 完全按包来，勾选范围内包里没有的文件**会被删掉**；
///   · 合并 = 只补目标里没有的，已存在的一律不动。
/// </summary>
internal static class ProjectImportView
{
    /// <summary>
    /// 造面板。
    /// </summary>
    /// <param name="inspection">识别结果（决定显示哪些勾选项）。</param>
    /// <param name="targetProjectName">导到哪个项目（同名就地导入）。</param>
    /// <param name="result">读回勾选与模式。</param>
    public static UIElement Build(
        ProjectPackageInspection inspection,
        string targetProjectName,
        ProjectImportResult result)
    {
        var panel = new StackPanel { Spacing = 10, MinWidth = 460 };

        // ---- 识别信息 ----
        var manifest = inspection.Manifest;
        var info = new TextBlock
        {
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap,
            Text = manifest is null
                ? "这个包没有清单，已按目录结构识别。"
                : $"包：{manifest.Name}（{manifest.Code}） · 导出于 {manifest.ExportedAt.LocalDateTime:yyyy-MM-dd HH:mm}"
                  + $"\n工具版本 {manifest.ToolVersion} · 共 {FormatBytes(inspection.TotalBytes)}"
        };
        panel.Children.Add(info);

        var target = new TextBlock
        {
            Opacity = 0.72,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = $"导入到：{targetProjectName}（同名项目就地导入，不新建）"
        };
        panel.Children.Add(target);

        // ---- 勾选项 ----
        var listPanel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        var sizeByKey = inspection.Groups.ToDictionary(group => group.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in PackageSelectionCatalog.Entries)
        {
            // 包里没有的项不列出来 —— 摆一个勾上也导不出东西的行只会让人困惑。
            if (!sizeByKey.TryGetValue(entry.Key, out var group))
            {
                continue;
            }

            var isChild = entry.Key.StartsWith("assets.", StringComparison.OrdinalIgnoreCase);
            var row = new Grid { ColumnSpacing = 16, MinWidth = 400 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var checkBox = new CheckBox
            {
                Content = entry.Title.Trim(),
                IsChecked = true,
                Tag = entry.Key,
                Margin = new Thickness(isChild ? 24 : 0, 0, 0, 0)
            };
            checkBox.Checked += (_, _) => result.Set(entry.Key, true);
            checkBox.Unchecked += (_, _) => result.Set(entry.Key, false);

            var sizeText = new TextBlock
            {
                Text = $"{FormatBytes(group.TotalBytes)} · {group.FileCount} 项",
                Opacity = 0.72,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeText, 1);
            row.Children.Add(checkBox);
            row.Children.Add(sizeText);
            listPanel.Children.Add(row);
        }

        panel.Children.Add(new ScrollViewer
        {
            Content = listPanel,
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        // ---- 替换 / 合并 ----
        var modeSwitch = new ToggleSwitch
        {
            Header = "替换",
            OnContent = "替换（按包镜像，多余的删掉）",
            OffContent = "合并（只补缺失，已存在的不动）",
            IsOn = false,
            Margin = new Thickness(0, 6, 0, 0)
        };
        // ToggleSwitch 的 OffContent/OnContent 挂在开关两侧，窄容器里会挤；
        // 这里用 Header 说明"这是什么开关"，两边短文案各一句。
        modeSwitch.Header = "导入模式";
        modeSwitch.Toggled += (_, _) => result.ReplaceMode = modeSwitch.IsOn;
        result.ReplaceMode = modeSwitch.IsOn;
        panel.Children.Add(modeSwitch);

        var warning = new TextBlock
        {
            Opacity = 0.72,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = "替换会删掉勾选范围内、包里没有的文件；要保留目标里的内容请用合并。"
        };
        panel.Children.Add(warning);

        return panel;
    }

    private static string FormatBytes(long bytes) => PackageSelectionSize.FormatBytes(bytes);
}

/// <summary>导入面板读回的结果。</summary>
internal sealed class ProjectImportResult
{
    private readonly Dictionary<string, bool> _checked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>true = 替换模式。</summary>
    public bool ReplaceMode { get; set; }

    public void Set(string key, bool value)
    {
        _checked[key] = value;
    }

    public IReadOnlyList<string> GetCheckedKeys()
    {
        return PackageSelectionCatalog.Entries
            .Where(entry => _checked.TryGetValue(entry.Key, out var value) && value)
            .Select(entry => entry.Key)
            .ToList();
    }
}
