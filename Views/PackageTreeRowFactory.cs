using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Views;

/// <summary>一行树节点需要的全部上下文（页面每次重铺时现造）。</summary>
internal sealed class PackageTreeRowModel
{
    public required PackageNode Node { get; init; }

    public required int Depth { get; init; }

    public required PackageSelectionState State { get; init; }

    public required bool IsExpanded { get; init; }

    public required bool IsSelected { get; init; }

    /// <summary>根节点的总字节，用来算行尾那根占比条。</summary>
    public required long RootTotalBytes { get; init; }

    public required Action<PackageNode> ToggleExpand { get; init; }

    public required Action<PackageNode> ToggleChecked { get; init; }

    public required Action<PackageNode> Select { get; init; }
}

/// <summary>
/// 勾选树的行 + 右侧详情（导出页用；下一步导入弹窗也复用）。
///
/// 【三个热区分开】箭头 = 展开/收起；复选框 = 勾选；点行 = 选中看详情。
/// 不把"点行 = 勾选"，否则想看详情就会误勾。
/// </summary>
internal static class PackageTreeRowFactory
{
    private const int RowHeight = 32;
    private const int IndentPerLevel = 24;
    private const int BarWidth = 56;

    public static UIElement BuildRow(PackageTreeRowModel model)
    {
        var node = model.Node;
        var state = model.State;

        var grid = new Grid
        {
            Height = RowHeight,
            ColumnSpacing = 8,
            Padding = new Thickness(model.Depth * IndentPerLevel, 0, 8, 0),
            // 透明背景是"整行可点"的关键：Grid 背景为 null 时，点空白处根本不会命中这一行。
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };

        if (model.IsSelected)
        {
            // 不去查主题资源键（WinUI 3 的 ResourceDictionary 不保证有公开的 TryGetValue），
            // 半透明灰在明暗两套主题下都看得见。
            grid.Background = new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.18 };
        }

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // ---- 展开箭头（没有子项就留一块同宽的空位，标题才对得齐）----
        if (node.HasChildren)
        {
            var chevron = new Button
            {
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Content = new FontIcon
                {
                    Glyph = model.IsExpanded ? "\uE70D" : "\uE76C",
                    FontSize = 10
                }
            };
            ToolTipService.SetToolTip(chevron, model.IsExpanded ? "收起这一项" : "展开这一项");
            chevron.Click += (_, _) => model.ToggleExpand(node);
            chevron.Tapped += (_, args) => args.Handled = true;
            grid.Children.Add(chevron);
        }
        else
        {
            var spacer = new Border { Width = 24, Height = 24 };
            grid.Children.Add(spacer);
        }

        // ---- 三态复选框 ----
        var check = new CheckBox
        {
            IsThreeState = true,
            MinWidth = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        check.IsChecked = state.IsChecked(node)
            ? true
            : state.IsIndeterminate(node)
                ? null
                : false;
        check.Click += (_, _) => model.ToggleChecked(node);
        Grid.SetColumn(check, 1);
        grid.Children.Add(check);

        // ---- 标题 + 标签 ----
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(new TextBlock
        {
            Text = node.Title,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        if (!string.IsNullOrWhiteSpace(node.Badge))
        {
            titleRow.Children.Add(new TextBlock
            {
                Text = node.Badge,
                FontSize = 11,
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        Grid.SetColumn(titleRow, 2);
        grid.Children.Add(titleRow);

        // ---- 文件数 ----
        var countText = new TextBlock
        {
            Text = BuildCountText(model),
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(countText, 3);
        grid.Children.Add(countText);

        // ---- 体积 ----
        var sizeText = new TextBlock
        {
            Text = PackageSizeFormatter.FormatBytes(node.TotalBytes),
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 68,
            TextAlignment = TextAlignment.Right
        };
        Grid.SetColumn(sizeText, 4);
        grid.Children.Add(sizeText);

        // ---- 占整棵树的占比条 ----
        var bar = new Grid
        {
            Width = BarWidth,
            Height = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.25 }
        };
        var ratio = model.RootTotalBytes > 0
            ? Math.Clamp(node.TotalBytes / (double)model.RootTotalBytes, 0d, 1d)
            : 0d;
        if (ratio > 0)
        {
            bar.Children.Add(new Border
            {
                Width = BarWidth * ratio,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue)
            });
        }

        Grid.SetColumn(bar, 5);
        grid.Children.Add(bar);

        if (!string.IsNullOrWhiteSpace(node.Description))
        {
            ToolTipService.SetToolTip(grid, node.Description);
        }

        grid.Tapped += (_, _) => model.Select(node);
        return grid;
    }

    /// <summary>行尾的文件数：半选的父项显示"已选 x/y 个子项"。</summary>
    private static string BuildCountText(PackageTreeRowModel model)
    {
        var node = model.Node;
        if (node.HasChildren && model.State.IsIndeterminate(node))
        {
            var selected = node.Children.Count(child =>
                model.State.IsChecked(child) || model.State.IsIndeterminate(child));
            return $"{selected}/{node.Children.Count} 子项";
        }

        return $"{node.FileCount} 项";
    }

    /// <summary>
    /// 右侧详情：选中这一项包含什么。
    /// 体积 / 文件数 / 直属于它自己的文件 / 路径 / 扩展名分布 / 示例文件 / 说明。
    /// </summary>
    public static UIElement BuildDetail(
        PackageNode? node,
        long rootTotalBytes,
        PackageSelectionState? state,
        Action<string>? revealPath = null)
    {
        var panel = new StackPanel { Spacing = 10 };

        if (node is null)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "在左边点一行，这里显示它包含什么。",
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap
            });
            return panel;
        }

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new TextBlock
        {
            Text = node.Title,
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        if (!string.IsNullOrWhiteSpace(node.Badge))
        {
            titleRow.Children.Add(new TextBlock
            {
                Text = node.Badge,
                FontSize = 11,
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        panel.Children.Add(titleRow);

        var share = rootTotalBytes > 0 ? node.TotalBytes * 100d / rootTotalBytes : 0d;
        panel.Children.Add(BuildItem(
            "体积",
            $"{PackageSizeFormatter.FormatBytes(node.TotalBytes)} · {node.FileCount} 个文件"
            + (share >= 0.1 ? $"（占整包 {share:0.#}%）" : string.Empty)));

        if (node.HasChildren)
        {
            var selected = state is null
                ? 0
                : node.Children.Count(child => state.IsChecked(child) || state.IsIndeterminate(child));
            panel.Children.Add(BuildItem("子项", $"{node.Children.Count} 项，已选 {selected} 项"));
        }

        if (node.OwnFileCount > 0)
        {
            panel.Children.Add(BuildItem(
                "直属文件",
                $"{PackageSizeFormatter.FormatBytes(node.OwnTotalBytes)} · {node.OwnFileCount} 个（不含子项）"));
        }

        panel.Children.Add(BuildItem(
            "路径",
            node.OwnPaths.Count == 0
                ? "纯分组项，没有直属文件"
                : string.Join(Environment.NewLine, node.OwnPaths)));

        if (revealPath is not null)
        {
            var reveal = revealPath;
            var locations = BuildLocationPaths(node);
            var openPanel = new StackPanel { Spacing = 4 };
            openPanel.Children.Add(new TextBlock
            {
                Text = "位置",
                FontSize = 12,
                Opacity = 0.6
            });

            foreach (var location in locations)
            {
                var target = location;
                var openButton = new Button
                {
                    Content = locations.Count == 1 ? "打开到位置" : $"打开：{location}",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                ToolTipService.SetToolTip(openButton, "在资源管理器里打开所在文件夹；是文件会直接选中它。");
                openButton.Click += (_, _) => reveal(target);
                openPanel.Children.Add(openButton);
            }

            panel.Children.Add(openPanel);
        }

        if (node.ExtensionCounts.Count > 0)
        {
            var extensionLines = node.ExtensionCounts
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .Select(pair => $"{pair.Key} · {pair.Value} 个");
            panel.Children.Add(BuildItem("扩展名分布", string.Join(Environment.NewLine, extensionLines)));
        }

        if (node.SampleFiles.Count > 0)
        {
            panel.Children.Add(BuildItem("示例文件", string.Join(Environment.NewLine, node.SampleFiles)));
        }

        if (!string.IsNullOrWhiteSpace(node.Description))
        {
            panel.Children.Add(new TextBlock
            {
                Text = node.Description,
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap
            });
        }

        return panel;
    }

    /// <summary>
    /// 这一行"打开到位置"应该去哪儿。
    ///
    /// 每一行都有：有直属路径的直接用它（多路径就每条一个按钮）；
    /// 纯分组行（素材 / 缓存数据 / 孤儿数据…）取所有子项路径的**共同上级目录**，
    /// 一个都没有就退到项目根（"."）。
    /// </summary>
    private static List<string> BuildLocationPaths(PackageNode node)
    {
        if (node.OwnPaths.Count > 0)
        {
            return node.OwnPaths.Take(6).ToList();
        }

        var descendantPaths = new List<string>();
        CollectOwnPaths(node, descendantPaths);
        if (descendantPaths.Count == 0)
        {
            return ["."];
        }

        var common = GetCommonDirectory(descendantPaths);
        return [common.Length == 0 ? "." : common];
    }

    private static void CollectOwnPaths(PackageNode node, List<string> paths)
    {
        foreach (var path in node.OwnPaths)
        {
            paths.Add(path);
        }

        foreach (var child in node.Children)
        {
            CollectOwnPaths(child, paths);
        }
    }

    /// <summary>一组相对路径的共同上级目录（按路径段比，不按字符）。</summary>
    private static string GetCommonDirectory(IReadOnlyList<string> paths)
    {
        var split = paths.Select(path => path.Split('/')).ToList();
        var common = split[0].ToList();

        foreach (var segments in split.Skip(1))
        {
            var length = Math.Min(common.Count, segments.Length);
            var index = 0;
            while (index < length &&
                   string.Equals(common[index], segments[index], StringComparison.OrdinalIgnoreCase))
            {
                index++;
            }

            common = common.Take(index).ToList();
            if (common.Count == 0)
            {
                return string.Empty;
            }
        }

        return string.Join('/', common);
    }

    private static UIElement BuildItem(string label, string value)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Opacity = 0.6
        });
        panel.Children.Add(new TextBlock
        {
            Text = value,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });
        return panel;
    }
}
