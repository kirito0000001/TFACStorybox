using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools;

/// <summary>
/// 打包时可以选择的一项（勾选树上的一个节点）。
///
/// 【为什么要有这个东西】用户 2026-11-30 定：「导出的时候可以自定义勾选导出什么」，
/// 灵感来自 PCL 的打包界面。合并成项目自包含之后，一个项目里装着
/// 项目数据 / 素材 / 语音 / 源文件 / 派生数据五类东西，体积与用途完全不同 ——
/// 「整包导出」这一个开关已经不够用了：
///   · 发给协作者，不该带上几百 M 的 PSD；
///   · 做备份，应该尽量全；
///   · 只想拿走素材，那就别带章节。
/// </summary>
/// <param name="Key">稳定标识，用来记「上次勾了什么」。</param>
/// <param name="Title">界面上显示的名字。</param>
/// <param name="RelativePaths">这一项覆盖的**相对项目根**的路径；目录和文件都可以。</param>
/// <param name="DefaultChecked">导出时的默认勾选状态。备份默认全勾，导出按这里的值。</param>
/// <param name="Description">一行说明，告诉用户勾了会带上什么。</param>
internal sealed record PackageSelectionEntry(
    string Key,
    string Title,
    IReadOnlyList<string> RelativePaths,
    bool DefaultChecked,
    string Description);

/// <summary>
/// 打包进度。和别处的进度模型同一套形状（Message + Percent + Detail）。
/// </summary>
internal sealed record PackageSelectionProgress(
    string Message,
    double Percent,
    string? Detail = null);

/// <summary>
/// 某一项的实际体积统计（界面上要让用户看见"我正在漏掉多少东西"）。
/// </summary>
internal sealed record PackageSelectionSize(
    string Key,
    int FileCount,
    long TotalBytes)
{
    /// <summary>界面上的体积文案。</summary>
    public string SizeText => FormatBytes(TotalBytes);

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

/// <summary>
/// 打包选择的**唯一清单**（设计 §8.3）。
///
/// 加一个新分类时只改这里：界面上的勾选树、体积统计、实际打包都读同一份，
/// 不会出现「界面勾了但没打进去」这种错位。
/// </summary>
internal static class PackageSelectionCatalog
{
    public const string ProjectDataKey = "project";
    public const string AssetsKey = "assets";
    public const string VoiceKey = "voice";
    public const string SourceFilesKey = "sources";
    public const string DerivedKey = "derived";

    /// <summary>
    /// 素材分类在勾选树上的细分项（每个分类一行）。
    ///
    /// 【从唯一清单推导，不手写】分类名只有一份真源
    /// （<see cref="Services.WorkspacePathUtility.AssetLibraryCategoryFolderNames"/>）。
    /// 这里原来手抄了九个中文名，加分类时会漂 ——
    /// 那就正好是 2026-10-14「道具图片只加在读的那边」那类事故的重演。
    /// </summary>
    private static readonly (string Key, string Title, string FolderName)[] AssetSubCategories =
        Services.WorkspacePathUtility.AssetLibraryCategoryFolderNames
            .Select(folderName => ($"assets.{folderName}", folderName, folderName))
            .ToArray();

    /// <summary>
    /// 「素材」整项覆盖的相对路径：逐个**分类目录**。
    ///
    /// 【为什么不直接写 "Assets"】`Assets/源文件` 也在 `Assets/` 底下，但它是另一个
    /// 勾选项（默认不勾）。整项写成 "Assets" 的话，勾着「素材」就会把源文件一起带走 ——
    /// 2026-12-08 实测：那个项目 Assets 21 GB，其中源文件 19 GB，
    /// 正好是「发给协作者不该带 PSD」那条设计的反面。
    ///
    /// 这条路径同时被**导出、体积统计、替换模式的删除范围**读（见
    /// <see cref="Services.ProjectPackageImportService"/>），所以必须精确到分类：
    /// 写宽了，导入时会把源文件当"包里没有的多余文件"删掉。
    /// </summary>
    private static IReadOnlyList<string> BuildAssetCategoryRelativePaths()
    {
        return AssetSubCategories
            .Select(category => $"Assets/{category.FolderName}")
            .ToArray();
    }

    /// <summary>
    /// 全部可勾选项。
    ///
    /// 默认勾选口径（设计 §8.3）：项目数据 ✅ 素材 ✅ 语音 ✅ 源文件 ❌ 派生 ❌。
    /// 理由：前三类是「别人拿到就能接着做」的最小集合；
    /// 源文件和派生数据要么是原始存档、要么是可再生的，不该默认塞进包里。
    /// </summary>
    public static IReadOnlyList<PackageSelectionEntry> Entries { get; } = BuildEntries();

    private static List<PackageSelectionEntry> BuildEntries()
    {
        var entries = new List<PackageSelectionEntry>
        {
            new(
                ProjectDataKey,
                "项目数据",
                ["Chapters", "Tools"],
                DefaultChecked: true,
                "章节正文、项目元数据、函数、标签、语音映射。最少要带的就这一项。"),
            new(
                AssetsKey,
                "素材",
                BuildAssetCategoryRelativePaths(),
                DefaultChecked: true,
                "背景图、道具图片、音乐、环境音、特殊音效、视频、立绘、函数、角色滤镜、项目图标。源文件单独一项。"),
            new(
                VoiceKey,
                "语音",
                ["Voice"],
                DefaultChecked: true,
                "按章节存放的配音 wav。")
        };

        // 素材的每个分类单独成项 —— 只想要背景图和音乐时不用把整个 Assets 拖走。
        foreach (var (key, title, folderName) in AssetSubCategories)
        {
            entries.Add(new PackageSelectionEntry(
                // key 已经是 "assets.{分类名}"（见 AssetSubCategories 的投影），别再拼一次前缀
                // —— 2026-11-30 拼成 "assets.assets.背景图"，导致勾了分类却打不进包。
                key,
                $"  素材 · {title}",
                [$"Assets/{folderName}"],
                DefaultChecked: true,
                $"只带{title}。"));
        }

        entries.Add(new PackageSelectionEntry(
            SourceFilesKey,
            "源文件",
            ["Assets/源文件"],
            DefaultChecked: false,
            "PSD、CLIP 等工程文件与只有一份的原件。勾上会让包大很多。"));
        entries.Add(new PackageSelectionEntry(
            DerivedKey,
            "派生数据",
            ["Derived"],
            DefaultChecked: false,
            "响度缓存、原始版副本、时间戳快照、图集产物。删了不损失内容，但还原与重算会变慢。"));

        return entries;
    }

    /// <summary>备份的默认勾选：全勾（备份要的是完整快照）。</summary>
    public static IReadOnlyList<string> AllKeys { get; } = Entries.Select(entry => entry.Key).ToList();

    /// <summary>导出的默认勾选：按每一项的 <see cref="PackageSelectionEntry.DefaultChecked"/>。</summary>
    public static IReadOnlyList<string> DefaultExportKeys { get; } =
        Entries.Where(entry => entry.DefaultChecked).Select(entry => entry.Key).ToList();

    public static PackageSelectionEntry? Find(string key)
    {
        return Entries.FirstOrDefault(entry => string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 把界面上勾中的 key 展开成实际要打包的相对路径。
    ///
    /// 一个路径被多项覆盖时（比如同时勾了「素材」和「素材·背景图」）只保留一份 ——
    /// 不然后面写得靠 zip 自己判重，那就成了隐式约定。
    /// </summary>
    public static IReadOnlyList<string> ResolveRelativePaths(IEnumerable<string> checkedKeys)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var checkedSet = checkedKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in Entries)
        {
            if (!checkedSet.Contains(entry.Key))
            {
                continue;
            }

            // 「素材」整项已经覆盖了各分类时，跳过细分项，避免重复。
            if (string.Equals(entry.Key, AssetsKey, StringComparison.OrdinalIgnoreCase))
            {
                if (seen.Add(AssetsKey))
                {
                    result.AddRange(entry.RelativePaths);
                }

                continue;
            }

            // 细分项：整项「素材」已勾中时它自然被覆盖，不必再列一次。
            if (entry.Key.StartsWith("assets.", StringComparison.OrdinalIgnoreCase) &&
                checkedSet.Contains(AssetsKey))
            {
                continue;
            }

            foreach (var relativePath in entry.RelativePaths)
            {
                if (seen.Add(relativePath))
                {
                    result.Add(relativePath);
                }
            }
        }

        return result;
    }
}

// ====================== 勾选树（2026-12-08 起） ======================
//
// 【为什么不再用上面那张平表】用户 2026-12-08：「改为详情页一整页，勾选做详细一些」。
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

/// <summary>三态里的三档。</summary>
internal enum PackageNodeState
{
    Unchecked = 0,
    Indeterminate = 1,
    Checked = 2
}

/// <summary>
/// 勾选状态 + 展开（导出打什么、导入删什么共用这一个实现）。
///
/// <para>存的是**显式勾选**的 key：勾父项只存父项，子项由它派生；
/// 逐个勾满子项时父项派生为全选，保存时会被规范化成父项一条
/// （<see cref="CheckedKeys"/>），这样以后磁盘上新增的子目录也会自动跟上。</para>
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
