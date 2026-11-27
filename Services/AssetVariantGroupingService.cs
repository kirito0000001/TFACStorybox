using System;
using System.Collections.Generic;

namespace GalExcleTools.Services;

/// <summary>
/// 一个素材的**显示分组**：同组一张卡，组内差分在详情/查看器里前后翻。
///
/// 它不是磁盘结构，也不进任何索引 —— 每次铺卡片时按当前文件名现算。
/// 这样改名、导入、删除之后，分组会自动跟着变，不需要迁移旧素材库。
/// </summary>
/// <param name="Key">组名（备注里第一个分隔符之前的部分）；单张时为空串。</param>
/// <param name="Paths">组内文件，顺序就是该分类的编号顺序。</param>
/// <param name="IsVariantGroup">true = 至少两张的差分组合；false = 普通单张。</param>
internal sealed record AssetVariantGroup(
    string Key,
    IReadOnlyList<string> Paths,
    bool IsVariantGroup)
{
    public string CoverPath => Paths[0];

    public static AssetVariantGroup Single(string path) => new(string.Empty, [path], false);
}

/// <summary>
/// 文件名差分的**唯一规则**（背景图 2026-11-26 已先做，现泛化到背景、音频、视频和立绘图层）。
///
/// 备注里用 <c>-</c> 分隔「组名 / 差分名」——
/// <c>街道-白天</c>、<c>街道-晚上</c> 自动并成「街道」组；
/// 把 <c>街道-晚上</c> 改成 <c>街边</c> 后，它自然退出「街道」组。
///
/// ⚠️ **不要**改成图像相似度或“白天/晚上”词典：那样改名不能控制分组，
/// 误判也没法解释。分组只看名字，规则一眼能看懂。
/// </summary>
internal static class AssetVariantGroupingService
{
    /// <summary>组名与差分名之间的分隔符。半角、全角都认，破折号不认（容易误拆普通标题）。</summary>
    public static bool TrySplitRemark(string? remark, out string groupKey, out string variantName)
    {
        groupKey = string.Empty;
        variantName = string.Empty;
        if (string.IsNullOrWhiteSpace(remark))
        {
            return false;
        }

        var separatorIndex = -1;
        for (var index = 0; index < remark.Length; index++)
        {
            if (remark[index] == '-' || remark[index] == '－')
            {
                separatorIndex = index;
                break;
            }
        }

        if (separatorIndex <= 0 || separatorIndex >= remark.Length - 1)
        {
            return false;
        }

        groupKey = remark[..separatorIndex].Trim();
        variantName = remark[(separatorIndex + 1)..].Trim();
        return groupKey.Length > 0 && variantName.Length > 0;
    }

    /// <summary>
    /// 按传入顺序生成卡片条目；组卡落在组内第一张的位置。组员不要求编号相邻。
    /// <paramref name="remarkSelector"/> 由各分类提供（背景/道具取图集备注，音频/视频取各自解析）。
    /// </summary>
    public static List<AssetVariantGroup> BuildGroups(
        IReadOnlyList<string> orderedPaths,
        Func<string, string> remarkSelector)
    {
        var atoms = new List<GroupAtom>();
        var atomsByKey = new Dictionary<string, GroupAtom>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in orderedPaths)
        {
            var remark = remarkSelector(path);
            if (!TrySplitRemark(remark, out var groupKey, out _))
            {
                atoms.Add(new GroupAtom(null, path));
                continue;
            }

            if (atomsByKey.TryGetValue(groupKey, out var existingAtom))
            {
                existingAtom.Paths.Add(path);
                continue;
            }

            var atom = new GroupAtom(groupKey, path);
            atomsByKey[groupKey] = atom;
            atoms.Add(atom);
        }

        var groups = new List<AssetVariantGroup>(atoms.Count);
        foreach (var atom in atoms)
        {
            // 只有一张时退回普通卡：不截断备注、不加角标。
            groups.Add(atom.Key is not null && atom.Paths.Count >= 2
                ? new AssetVariantGroup(atom.Key, atom.Paths, true)
                : AssetVariantGroup.Single(atom.Paths[0]));
        }

        return groups;
    }

    private sealed class GroupAtom
    {
        public GroupAtom(string? key, string path)
        {
            Key = key;
            Paths = [path];
        }

        public string? Key { get; }

        public List<string> Paths { get; }
    }
}
