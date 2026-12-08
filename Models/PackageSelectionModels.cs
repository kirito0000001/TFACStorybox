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
