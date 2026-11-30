using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Views;

/// <summary>
/// 打包勾选树的界面（导出 / 导入共用）。
///
/// 【为什么单独一个文件】用户 2026-11-30：「导出之前我们已经设计过了」——
/// 勾选项的**唯一清单**是 <see cref="PackageSelectionCatalog"/>，
/// 界面只负责把它铺成勾选框、把用户的选择读回去，不重新定义有哪些项。
///
/// 【为什么不用 TreeView】WinUI 的 TreeView 每层都要自己管展开/父级半选状态，
/// 而这里的层级只有两层（顶层 5 项 + 素材的 9 个细分），
/// 用「复选框列表 + 缩进」更直白，也不会出现"父选了子没选"的歧义状态。
/// </summary>
internal static class PackageSelectionView
{
    /// <summary>
    /// 造勾选面板。
    /// </summary>
    /// <param name="sizes">各项的体积统计；还没算完可以传空（只显示名字）。</param>
    /// <param name="checkedKeys">初始勾选。</param>
    /// <param name="result">读回用户选择用的容器。</param>
    public static UIElement Build(
        IReadOnlyList<PackageSelectionSize> sizes,
        IReadOnlyCollection<string> checkedKeys,
        PackageSelectionResult result)
    {
        var sizeByKey = sizes.ToDictionary(size => size.Key, StringComparer.OrdinalIgnoreCase);
        var panel = new StackPanel { Spacing = 6 };

        foreach (var entry in PackageSelectionCatalog.Entries)
        {
            // 缩进区分层级：细分项以 "assets." 打头，缩进一档。
            var isChild = entry.Key.StartsWith("assets.", StringComparison.OrdinalIgnoreCase);
            var checkBox = new CheckBox
            {
                Content = BuildRowContent(entry, sizeByKey),
                IsChecked = checkedKeys.Contains(entry.Key, StringComparer.OrdinalIgnoreCase),
                Margin = new Thickness(isChild ? 24 : 0, 0, 0, 0),
                Tag = entry.Key
            };

            ToolTipService.SetToolTip(checkBox, entry.Description);
            checkBox.Checked += (_, _) => result.Set(entry.Key, true);
            checkBox.Unchecked += (_, _) => result.Set(entry.Key, false);
            result.Set(entry.Key, checkBox.IsChecked == true);
            panel.Children.Add(checkBox);
        }

        var summary = new TextBlock
        {
            Opacity = 0.72,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };
        result.SummaryText = summary;
        panel.Children.Add(summary);
        result.Refresh(sizes);

        return new ScrollViewer
        {
            Content = panel,
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    private static UIElement BuildRowContent(
        PackageSelectionEntry entry,
        IReadOnlyDictionary<string, PackageSelectionSize> sizes)
    {
        var grid = new Grid { ColumnSpacing = 16, MinWidth = 380 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = entry.Title.Trim(),
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.Children.Add(title);

        var sizeText = new TextBlock
        {
            Opacity = 0.72,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (sizes.TryGetValue(entry.Key, out var size))
        {
            sizeText.Text = size.FileCount == 0 ? "空" : $"{size.SizeText} · {size.FileCount} 项";
        }

        Grid.SetColumn(sizeText, 1);
        grid.Children.Add(sizeText);
        return grid;
    }
}

/// <summary>
/// 勾选结果：既有"用户点了什么"，也有体积文案的刷新入口。
/// </summary>
internal sealed class PackageSelectionResult
{
    private readonly Dictionary<string, bool> _checked = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<PackageSelectionSize> _sizes = [];

    /// <summary>底部的汇总文案（「已选 6 项 · 3.52 GB」）。</summary>
    public TextBlock? SummaryText { get; set; }

    public void Set(string key, bool value)
    {
        _checked[key] = value;
    }

    public bool IsChecked(string key)
    {
        return _checked.TryGetValue(key, out var value) && value;
    }

    /// <summary>当前勾选的 key（按清单顺序返回，方便日志和持久化）。</summary>
    public IReadOnlyList<string> GetCheckedKeys()
    {
        return PackageSelectionCatalog.Entries
            .Where(entry => IsChecked(entry.Key))
            .Select(entry => entry.Key)
            .ToList();
    }

    /// <summary>更新体积数据并刷新汇总文案。</summary>
    public void Refresh(IReadOnlyList<PackageSelectionSize> sizes)
    {
        _sizes = sizes;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (SummaryText is null)
        {
            return;
        }

        var keys = GetCheckedKeys();
        if (keys.Count == 0)
        {
            SummaryText.Text = "没有勾选任何内容。";
            return;
        }

        var sizeByKey = _sizes.ToDictionary(size => size.Key, StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        var totalFiles = 0;
        foreach (var key in keys)
        {
            if (!sizeByKey.TryGetValue(key, out var size))
            {
                continue;
            }

            totalBytes += size.TotalBytes;
            totalFiles += size.FileCount;
        }

        SummaryText.Text = totalFiles == 0
            ? $"已选 {keys.Count} 项。"
            : $"已选 {keys.Count} 项 · {PackageSelectionSize.FormatBytes(totalBytes)} · {totalFiles} 个文件";
    }
}
