using System;
using System.Collections.Generic;
using System.Linq;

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
/// 组名本身也可以当**默认张**：<c>教室</c> + <c>教室-黄昏</c> 并成「教室」组，
/// 无后缀的那张放封面（第一张通常就是默认状态，不需要额外说明）。
/// 但只有同组里存在带后缀的差分时才折叠；普通单张仍然是一张卡。
///
/// ⚠️ **不要**改成图像相似度或“白天/晚上”词典：那样改名不能控制分组，
/// 误判也没法解释。分组只看名字，规则一眼能看懂。
/// </summary>
internal static class AssetVariantGroupingService
{
    /// <summary>
    /// 组名与差分名之间的分隔符。
    ///
    /// 【认哪些】<c>-</c> / <c>－</c> / <c>( )</c> / <c>（ ）</c>。
    /// 2026-12-03 用户要求：「统一一下，用英文括号。」——
    /// 素材备注的规范写法是 <c>English(中文)</c>（见 AudioAssetService.ComposeRemark），
    /// 括号里放中文翻译，<c>-</c> 放差分名。两者都是"同一张素材的不同状态"，
    /// 分组时按同一个语义处理，才不会出现"按规范命名反而折叠不了"。
    ///
    /// 【优先级】先找括号（它在备注里更靠前、语义更强），找不到再找连字符。
    /// 破折号 <c>—</c> 仍然不认 —— 那个容易出现在普通标题里，拆了就错。
    /// </summary>
    public static bool TrySplitRemark(string? remark, out string groupKey, out string variantName)
    {
        groupKey = string.Empty;
        variantName = string.Empty;
        if (string.IsNullOrWhiteSpace(remark))
        {
            return false;
        }

        // 先试括号：English(中文) → 组名 English、差分名 中文。
        var openIndex = remark.IndexOf('(');
        if (openIndex > 0)
        {
            var closeIndex = remark.IndexOf(')', openIndex + 1);
            if (closeIndex > openIndex)
            {
                var outside = remark[..openIndex].Trim();
                var inside = remark[(openIndex + 1)..closeIndex].Trim();
                if (outside.Length > 0 && inside.Length > 0)
                {
                    groupKey = outside;
                    variantName = inside;
                    return true;
                }
            }
        }

        // 兼容老文件里的全角括号：拆分口径同上，只是括号写法不同。
        openIndex = remark.IndexOf('（');
        if (openIndex > 0)
        {
            var closeIndex = remark.IndexOf('）', openIndex + 1);
            if (closeIndex > openIndex)
            {
                var outside = remark[..openIndex].Trim();
                var inside = remark[(openIndex + 1)..closeIndex].Trim();
                if (outside.Length > 0 && inside.Length > 0)
                {
                    groupKey = outside;
                    variantName = inside;
                    return true;
                }
            }
        }

        // 再试连字符（半角 / 全角）。
        for (var index = 0; index < remark.Length; index++)
        {
            if (remark[index] == '-' || remark[index] == '－')
            {
                if (index <= 0 || index >= remark.Length - 1)
                {
                    return false;
                }

                var key = remark[..index].Trim();
                var variant = remark[(index + 1)..].Trim();
                if (key.Length == 0 || variant.Length == 0)
                {
                    return false;
                }

                groupKey = key;
                variantName = variant;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 按传入顺序生成卡片条目；组卡落在组内第一张的位置。组员不要求编号相邻。
    /// <paramref name="remarkSelector"/> 由各分类提供（背景/道具取图集备注，音频/视频取各自解析）。
    /// </summary>
    public static List<AssetVariantGroup> BuildGroups(
        IReadOnlyList<string> orderedPaths,
        Func<string, string> remarkSelector)
    {
        // 先拆一遍名字：单独的无后缀项是“默认张”候选，带后缀的是差分。
        var parsed = new List<(string Path, string? Key, bool IsBase)>();
        foreach (var path in orderedPaths)
        {
            var remark = remarkSelector(path);
            if (TrySplitRemark(remark, out var groupKey, out _))
            {
                parsed.Add((path, groupKey, false));
                continue;
            }

            var baseKey = (remark ?? string.Empty).Trim();
            parsed.Add((path, baseKey.Length == 0 ? null : baseKey, true));
        }

        // 只有真的出现过带后缀差分的组名才允许折叠。
        // 这样普通无后缀素材（以及同名的重复单张）不会被误收进组里。
        var variantKeys = parsed
            .Where(item => !item.IsBase && item.Key is not null)
            .Select(item => item.Key!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var atoms = new List<GroupAtom>();
        var atomsByKey = new Dictionary<string, GroupAtom>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in parsed)
        {
            if (item.Key is not null && variantKeys.Contains(item.Key))
            {
                if (!atomsByKey.TryGetValue(item.Key, out var atom))
                {
                    atom = new GroupAtom(item.Key);
                    atomsByKey[item.Key] = atom;
                    atoms.Add(atom);
                }

                // 无后缀的默认张放在组内最前面，作为封面；后出现的默认张也插到前面。
                if (item.IsBase)
                {
                    atom.Paths.Insert(0, item.Path);
                }
                else
                {
                    atom.Paths.Add(item.Path);
                }

                continue;
            }

            // 没有差分的单张 / 同名重复单张 / 空备注：逐张保留。
            atoms.Add(new GroupAtom(null, item.Path));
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
        public GroupAtom(string? key, string? path = null)
        {
            Key = key;
            if (path is not null)
            {
                Paths.Add(path);
            }
        }

        public string? Key { get; }

        public List<string> Paths { get; } = [];
    }
}
