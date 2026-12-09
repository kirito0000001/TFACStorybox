using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools;

/// <summary>
/// 打包进度。和别处的进度模型同一套形状（Message + Percent + Detail）。
/// </summary>
internal sealed record PackageSelectionProgress(
    string Message,
    double Percent,
    string? Detail = null);

/// <summary>体积文案（导出页、导入弹窗、详情面板共用一份）。</summary>
internal static class PackageSizeFormatter
{
    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{value:0} {units[unitIndex]}"
            : $"{value:0.#} {units[unitIndex]}";
    }
}

// ====================== 勾选树（2026-12-08 起） ======================
//
// 【为什么不再用平表】用户 2026-12-08：「改为详情页一整页，勾选做详细一些」。
// 平表里父项（素材）和十个子项各自独立勾，取消父项不影响子项，汇总体积还会重复计算；
// 再加一层（源文件 / 派生按子目录展开）就没法表达了。
//
// 这一套的规则只有一条，导出打包、导入落盘与删除范围都调它：
//   全选 = 自己 + 所有子项；半选 = 只要勾中的子项（**不含**父项直属文件）；未选 = 空。

/// <summary>
/// 勾选树上的一个节点。
///
/// <para><see cref="OwnPaths"/> 是**这个节点自己覆盖的**相对项目根的路径。
/// 有子项的节点（源文件 / 派生数据）只拿它装"根层散文件"，子目录由子项负责 ——
/// 这样父项的体积不会和子项重叠，半选时也不会把父项的东西顺带带上。</para>
/// </summary>
internal sealed class PackageNode
{
    public required string Key { get; init; }

    public required string Title { get; init; }

    /// <summary>这个节点自己覆盖的相对路径（相对项目根）。纯分组节点为空。</summary>
    public IReadOnlyList<string> OwnPaths { get; init; } = [];

    /// <summary>
    /// 这个节点覆盖范围里**要刨掉**的路径（相对项目根，目录或文件都行）。
    ///
    /// <para>典型用途：素材·立绘 的 OwnPaths 是整个 <c>Assets/立绘</c>，
    /// 但 <c>&lt;角色&gt;/tool</c> 是图集缓存、另有「缓存数据」一项单独管；
    /// 立绘里认不出来的文件（zip、bak…）归「孤儿数据」。
    /// 这些刨掉的路径由分离出去的那一项自己列，勾它时才带上。</para>
    /// </summary>
    public IReadOnlyList<string> ExcludedPaths { get; init; } = [];

    public List<PackageNode> Children { get; } = [];

    public bool DefaultChecked { get; init; }

    /// <summary>一行说明（右侧详情/悬停提示用）。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>行上的小标签，例如「只读」「未知分类」。</summary>
    public string? Badge { get; init; }

    /// <summary>只读区（规整前原件）：能导出，但界面上要标清楚这里不能改。</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>父节点，由 <see cref="PackageTree"/> 连线。</summary>
    public PackageNode? Parent { get; internal set; }

    public bool HasChildren => Children.Count > 0;

    /// <summary>直属文件的个数 / 字节（有子项时**不递归**）。</summary>
    public int OwnFileCount { get; set; }

    public long OwnTotalBytes { get; set; }

    /// <summary>含子项的合计（由 <see cref="PackageTreeStats.Aggregate"/> 算）。</summary>
    public int FileCount { get; set; }

    public long TotalBytes { get; set; }

    /// <summary>扩展名 → 文件数（只给详情面板看，不参与打包）。</summary>
    public Dictionary<string, int> ExtensionCounts { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>前几个示例文件名（详情面板用）。</summary>
    public List<string> SampleFiles { get; } = [];
}

/// <summary>
/// 一棵勾选树：根 + 先序节点表 + key 索引。
/// 构造时顺便把 <see cref="PackageNode.Parent"/> 连好（三态与缩进都要用）。
/// </summary>
internal sealed class PackageTree
{
    private readonly Dictionary<string, PackageNode> _byKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PackageNode> _nodes = [];

    public PackageTree(PackageNode root)
    {
        Root = root;
        Visit(root, null);
        DisplayNodes = _nodes.Where(node => !ReferenceEquals(node, Root)).ToList();
    }

    /// <summary>根节点本身不显示（只当"全选"容器）。</summary>
    public PackageNode Root { get; }

    /// <summary>先序遍历的全部节点（含根）。</summary>
    public IReadOnlyList<PackageNode> Nodes => _nodes;

    /// <summary>界面上要显示的节点（不含根）。</summary>
    public IReadOnlyList<PackageNode> DisplayNodes { get; }

    public PackageNode? Find(string key)
    {
        return _byKey.TryGetValue(key, out var node) ? node : null;
    }

    private void Visit(PackageNode node, PackageNode? parent)
    {
        node.Parent = parent;
        _nodes.Add(node);
        _byKey[node.Key] = node;
        foreach (var child in node.Children)
        {
            Visit(child, node);
        }
    }
}

/// <summary>
/// 体积 / 文件数汇总：子项算完再合进父项。
///
/// <para>每个节点填好 <see cref="PackageNode.OwnFileCount"/>（直属）与
/// <see cref="PackageNode.OwnTotalBytes"/>，调一次 <see cref="Aggregate"/> 即可。
/// 叶子节点的 Own 是递归统计的结果；有子项的节点 Own 只算直属文件，
/// 所以父项的合计不会和子项重叠。</para>
/// </summary>
internal static class PackageTreeStats
{
    public static void Aggregate(PackageNode node)
    {
        if (node.Children.Count == 0)
        {
            node.FileCount = node.OwnFileCount;
            node.TotalBytes = node.OwnTotalBytes;
            return;
        }

        var files = node.OwnFileCount;
        var bytes = node.OwnTotalBytes;
        foreach (var child in node.Children)
        {
            Aggregate(child);
            files += child.FileCount;
            bytes += child.TotalBytes;

            foreach (var pair in child.ExtensionCounts)
            {
                node.ExtensionCounts[pair.Key] = node.ExtensionCounts.GetValueOrDefault(pair.Key) + pair.Value;
            }

            foreach (var sample in child.SampleFiles)
            {
                if (node.SampleFiles.Count >= 5)
                {
                    break;
                }

                node.SampleFiles.Add(sample);
            }
        }

        node.FileCount = files;
        node.TotalBytes = bytes;
    }
}

/// <summary>
/// 一段展开出来的打包范围：路径 + 这段范围里要刨掉的子路径。
///
/// 【为什么要带排除】「勾了素材就把缓存也带上」是错的 —— 缓存与孤儿数据有自己的勾选项。
/// 排除只在**这一段的枚举**里生效，所以勾了「缓存数据」时它自己的文件照常进包。
/// </summary>
internal sealed record PackagePathScope(string RelativePath, IReadOnlyList<string> ExcludedPaths);

/// <summary>三态里的三档。</summary>
internal enum PackageNodeState
{
    Unchecked = 0,
    Indeterminate = 1,
    Checked = 2
}

/// <summary>
/// 「导出项目」页的三种模式。
///
/// 【为什么不是一个勾选框】三者是互斥的取数口径：整包看勾选树、
/// 素材增量包看清单差异、本次修改看文件时间。给它们各一个单选按钮，
/// 用户一眼就知道自己现在打的是哪一种。
/// </summary>
internal enum PackagePageMode
{
    /// <summary>整包：按勾选树打，用于入伙。</summary>
    Project = 0,

    /// <summary>素材增量包：按清单差异打，用于日常同步素材。</summary>
    AssetPack = 1,

    /// <summary>本次修改：按修改时间打，用于短期合作「我这两天改了啥」。</summary>
    RecentChanges = 2
}

/// <summary>
/// 勾选状态 + 展开（导出打什么、导入删什么共用这一个实现）。
///
/// <para>存的是**显式勾选**的 key：勾父项时整棵子树都记成显式勾选（展开后子项才显示对），
/// 动过哪棵子树就把祖先的显式全选清掉，父项按子项重新派生。
/// 保存时 <see cref="CheckedKeys"/> 规范化成"全选的父项只存父项"，
/// 这样以后磁盘上新增的子目录也会自动跟上。</para>
/// </summary>
internal sealed class PackageSelectionState
{
    private readonly HashSet<string> _explicitlyChecked = new(StringComparer.OrdinalIgnoreCase);

    public PackageSelectionState(PackageTree tree, IEnumerable<string>? checkedKeys = null)
    {
        Tree = tree;
        if (checkedKeys is null)
        {
            return;
        }

        foreach (var key in checkedKeys)
        {
            var node = tree.Find(key);
            if (node is not null)
            {
                SetChecked(node, true);
            }
        }
    }

    public PackageTree Tree { get; }

    public PackageNodeState StateOf(PackageNode node)
    {
        if (node.Children.Count == 0)
        {
            return _explicitlyChecked.Contains(node.Key) ? PackageNodeState.Checked : PackageNodeState.Unchecked;
        }

        if (_explicitlyChecked.Contains(node.Key))
        {
            return PackageNodeState.Checked;
        }

        var anyChecked = false;
        var allChecked = true;
        foreach (var child in node.Children)
        {
            var state = StateOf(child);
            if (state != PackageNodeState.Checked)
            {
                allChecked = false;
            }

            if (state != PackageNodeState.Unchecked)
            {
                anyChecked = true;
            }
        }

        return allChecked
            ? PackageNodeState.Checked
            : anyChecked
                ? PackageNodeState.Indeterminate
                : PackageNodeState.Unchecked;
    }

    public bool IsChecked(PackageNode node) => StateOf(node) == PackageNodeState.Checked;

    public bool IsIndeterminate(PackageNode node) => StateOf(node) == PackageNodeState.Indeterminate;

    /// <summary>
    /// 勾上 = 全选这棵子树；取消 = 清空这棵子树。父项状态由子项派生。
    ///
    /// 【勾上要把整棵子树都记成"显式勾选"】只记父项的话，子项自己的
    /// <see cref="StateOf"/> 会算成未勾 —— 界面展开后满是空框，只有打包对，那更好骗人。
    /// 保存时 <see cref="CheckedKeys"/> 会再规范化回父项一条，不会把文件撑大。
    /// </summary>
    public void SetChecked(PackageNode node, bool value)
    {
        if (value)
        {
            AddSubtree(node);
        }
        else
        {
            ClearSubtree(node);
        }

        // 动过哪棵子树，祖先的"显式全选"就作废：它们要按子项重新派生，
        // 否则勾掉一个子项时父项还挂着"显式全选"，界面与实际打包内容会对不上。
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            _explicitlyChecked.Remove(parent.Key);
        }
    }

    /// <summary>点父项时：没全选就全选，已经全选就全清。</summary>
    public void Toggle(PackageNode node)
    {
        SetChecked(node, !IsChecked(node));
    }

    /// <summary>恢复默认口径（项目数据 + 素材 + 语音；源文件 / 派生不勾）。</summary>
    public void ResetToDefault()
    {
        _explicitlyChecked.Clear();
        foreach (var node in Tree.Nodes)
        {
            if (node.DefaultChecked)
            {
                AddSubtree(node);
            }
        }
    }

    /// <summary>规范化后的勾选 key（全选的父项只存父项）。持久化用这个。</summary>
    public IReadOnlyList<string> CheckedKeys()
    {
        var keys = new List<string>();
        foreach (var top in Tree.Root.Children)
        {
            CollectCheckedKeys(top, keys);
        }

        return keys;
    }

    /// <summary>展开成实际要打 / 要删的相对路径。半选**不含**父项自己的 OwnPaths。</summary>
    public IReadOnlyList<string> ExpandPaths()
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var top in Tree.Root.Children)
        {
            Expand(top, result, seen);
        }

        return result;
    }

    /// <summary>
    /// 展开成"范围 + 排除"的清单（导出打包用）。
    ///
    /// <para>和 <see cref="ExpandPaths"/> 的区别：那个只给路径（导入的删除范围用它），
    /// 这里每个路径带上自己节点的排除项，打包时按段刨掉缓存/孤儿。</para>
    /// </summary>
    public IReadOnlyList<PackagePathScope> ExpandScopes()
    {
        var scopes = new List<PackagePathScope>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var top in Tree.Root.Children)
        {
            ExpandScopes(top, scopes, seen);
        }

        return scopes;
    }

    /// <summary>处于"全选"状态的最上层节点（汇总与统计用，不会重复计）。</summary>
    public IReadOnlyList<PackageNode> CheckedTopNodes()
    {
        var nodes = new List<PackageNode>();
        foreach (var top in Tree.Root.Children)
        {
            CollectCheckedNodes(top, nodes);
        }

        return nodes;
    }

    /// <summary>已勾选内容的合计（按最上层全选节点求和，父项与子项不会重复算）。</summary>
    public (int Files, long Bytes, int TopNodes) SelectedTotals()
    {
        var files = 0;
        long bytes = 0;
        var nodes = CheckedTopNodes();
        foreach (var node in nodes)
        {
            files += node.FileCount;
            bytes += node.TotalBytes;
        }

        return (files, bytes, nodes.Count);
    }

    private void Expand(PackageNode node, List<string> result, HashSet<string> seen)
    {
        var state = StateOf(node);
        if (state == PackageNodeState.Unchecked)
        {
            return;
        }

        if (state == PackageNodeState.Checked)
        {
            AddSubtreePaths(node, result, seen);
            return;
        }

        // 半选：只要勾中的子项，父项自己的直属文件不带。
        foreach (var child in node.Children)
        {
            Expand(child, result, seen);
        }
    }

    private void ExpandScopes(PackageNode node, List<PackagePathScope> scopes, HashSet<string> seen)
    {
        var state = StateOf(node);
        if (state == PackageNodeState.Unchecked)
        {
            return;
        }

        if (state == PackageNodeState.Checked)
        {
            foreach (var path in node.OwnPaths)
            {
                if (seen.Add(path))
                {
                    scopes.Add(new PackagePathScope(path, node.ExcludedPaths));
                }
            }

            foreach (var child in node.Children)
            {
                ExpandScopes(child, scopes, seen);
            }

            return;
        }

        // 半选：只要勾中的子项（不含父项自己的路径）。
        foreach (var child in node.Children)
        {
            ExpandScopes(child, scopes, seen);
        }
    }

    private static void AddSubtreePaths(PackageNode node, List<string> result, HashSet<string> seen)
    {
        foreach (var path in node.OwnPaths)
        {
            if (seen.Add(path))
            {
                result.Add(path);
            }
        }

        foreach (var child in node.Children)
        {
            AddSubtreePaths(child, result, seen);
        }
    }

    private void CollectCheckedKeys(PackageNode node, List<string> keys)
    {
        var state = StateOf(node);
        if (state == PackageNodeState.Checked)
        {
            keys.Add(node.Key);
            return;
        }

        if (state == PackageNodeState.Unchecked)
        {
            return;
        }

        foreach (var child in node.Children)
        {
            CollectCheckedKeys(child, keys);
        }
    }

    private void CollectCheckedNodes(PackageNode node, List<PackageNode> nodes)
    {
        var state = StateOf(node);
        if (state == PackageNodeState.Checked)
        {
            nodes.Add(node);
            return;
        }

        if (state == PackageNodeState.Unchecked)
        {
            return;
        }

        foreach (var child in node.Children)
        {
            CollectCheckedNodes(child, nodes);
        }
    }

    private void ClearSubtree(PackageNode node)
    {
        _explicitlyChecked.Remove(node.Key);
        foreach (var child in node.Children)
        {
            ClearSubtree(child);
        }
    }

    private void AddSubtree(PackageNode node)
    {
        _explicitlyChecked.Add(node.Key);
        foreach (var child in node.Children)
        {
            AddSubtree(child);
        }
    }
}
