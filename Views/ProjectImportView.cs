using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Views;

/// <summary>
/// 导入项目的确认面板：识别结果 + 按包建的勾选树 + **替换/合并**开关。
///
/// 【用户 2026-12-08 定的流程】先识别包 → 再勾选 → 多一个「替换 / 合并」。
/// 树和导出页共用 <see cref="PackageTreeRowFactory"/>；勾选状态是
/// <see cref="PackageSelectionState"/>，展开结果直接就是导入的写入/删除范围 ——
/// 界面勾了什么和实际动什么只有一份解释。
/// </summary>
internal static class ProjectImportView
{
    public static ProjectImportContent Build(ProjectPackageInspection inspection, string targetProjectName)
    {
        return new ProjectImportContent(inspection, targetProjectName);
    }
}

/// <summary>导入面板本体（可读回勾选、展开状态与替换开关）。</summary>
internal sealed class ProjectImportContent
{
    private readonly PackageSelectionState _selection;
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel _treePanel = new() { Spacing = 2 };
    private readonly TextBlock _summary = new() { FontSize = 12, Opacity = 0.72, TextWrapping = TextWrapping.Wrap };
    private readonly ToggleSwitch _modeSwitch;
    private readonly UIElement _root;

    public ProjectImportContent(ProjectPackageInspection inspection, string targetProjectName)
    {
        var tree = inspection.Tree;
        _selection = new PackageSelectionState(tree);
        _selection.SetChecked(tree.Root, true);
        foreach (var node in tree.Nodes.Where(node => node.HasChildren))
        {
            _expanded.Add(node.Key);
        }

        var panel = new StackPanel { Spacing = 10, MinWidth = 460 };

        // ---- 识别信息 ----
        var manifest = inspection.Manifest;
        panel.Children.Add(new TextBlock
        {
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap,
            Text = manifest is null
                ? "这个包没有清单，已按目录结构识别。"
                : $"包：{manifest.Name}（{manifest.Code}） · 导出于 {manifest.ExportedAt.LocalDateTime:yyyy-MM-dd HH:mm}"
                  + $"\n工具版本 {manifest.ToolVersion} · 共 {PackageSizeFormatter.FormatBytes(inspection.TotalBytes)}"
        });

        panel.Children.Add(new TextBlock
        {
            Opacity = 0.72,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = $"导入到：{targetProjectName}（同名项目就地导入，不新建）"
        });

        if (inspection.SkippedFileCount > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Opacity = 0.72,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Text = $"包里有 {inspection.SkippedFileCount} 个根级/位置不认识的文件不会导入。"
            });
        }

        // ---- 勾选树 ----
        panel.Children.Add(_treePanel);
        panel.Children.Add(_summary);

        // ---- 替换 / 合并 ----
        _modeSwitch = new ToggleSwitch
        {
            Header = "导入模式",
            OnContent = "替换（覆盖同名，并删掉勾选范围内包里没有的）",
            OffContent = "合并（覆盖同名，不删除任何东西）",
            IsOn = false,
            Margin = new Thickness(0, 6, 0, 0)
        };
        panel.Children.Add(_modeSwitch);

        panel.Children.Add(new TextBlock
        {
            Opacity = 0.72,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = "两种模式都会用包里的同名文件覆盖目标里的。"
                + "差别只在结尾：替换会删掉勾选范围内、包里没有的文件；合并什么都不删。"
                + "语音文件锁按并集合并，两种模式都不会删除本地已有的锁。"
        });

        _root = panel;
        RebuildRows();
        RefreshSummary();
    }

    public UIElement Content => _root;

    public PackageSelectionState Selection => _selection;

    public bool ReplaceMode => _modeSwitch.IsOn;

    private void RebuildRows()
    {
        var rootTotalBytes = _selection.Tree.Root.TotalBytes;
        _treePanel.Children.Clear();

        void AddVisible(PackageNode node, int depth)
        {
            _treePanel.Children.Add(PackageTreeRowFactory.BuildRow(new PackageTreeRowModel
            {
                Node = node,
                Depth = depth,
                State = _selection,
                IsExpanded = _expanded.Contains(node.Key),
                IsSelected = false,
                RootTotalBytes = rootTotalBytes,
                ToggleExpand = ToggleExpand,
                ToggleChecked = ToggleChecked,
                Select = static _ => { }
            }));

            if (!node.HasChildren || !_expanded.Contains(node.Key))
            {
                return;
            }

            foreach (var child in node.Children)
            {
                AddVisible(child, depth + 1);
            }
        }

        foreach (var top in _selection.Tree.Root.Children)
        {
            AddVisible(top, 0);
        }
    }

    private void ToggleExpand(PackageNode node)
    {
        if (!_expanded.Remove(node.Key))
        {
            _expanded.Add(node.Key);
        }

        RebuildRows();
    }

    private void ToggleChecked(PackageNode node)
    {
        _selection.Toggle(node);
        RebuildRows();
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        var (files, bytes, topNodes) = _selection.SelectedTotals();
        _summary.Text = topNodes == 0
            ? "没有勾选任何内容。"
            : $"将导入 {topNodes} 项 · {PackageSizeFormatter.FormatBytes(bytes)} · {files} 个文件";
    }
}
