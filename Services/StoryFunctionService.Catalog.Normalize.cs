using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

internal static partial class StoryFunctionService
{
    private static bool RemoveLegacyBgmFunctionTemplates(List<FunctionEntry> functions)
    {
        var removed = functions.RemoveAll(function =>
            string.Equals(function.Id, "default-bgm-start", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Id, "default-bgm-stop", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, "BGM_Start", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, "BGM_Stop", StringComparison.OrdinalIgnoreCase));
        return removed > 0;
    }

    /// <summary>
    /// 同一分支码可能有多份副本（模板 + 从剧情收集来的）：挑一份保留，
    /// **角色和备注分别取有的那个** —— 角色是程序语义，不能因为"这份没备注"就被丢掉。
    /// </summary>
    private static FunctionBranch MergeBranchCopies(IGrouping<string, FunctionBranch> group)
    {
        var copies = group.ToList();
        var withRole = copies.FirstOrDefault(branch => !string.IsNullOrWhiteSpace(branch.Role));
        var withRemark = copies.FirstOrDefault(branch => !string.IsNullOrWhiteSpace(branch.Remark));
        var chosen = withRole ?? withRemark ?? copies[0];
        return new FunctionBranch(
            chosen.Code,
            string.IsNullOrWhiteSpace(chosen.Remark) ? withRemark?.Remark ?? string.Empty : chosen.Remark,
            string.IsNullOrWhiteSpace(chosen.Role) ? withRole?.Role ?? string.Empty : chosen.Role)
        {
            // 「有没有对应的关闭」跟着分支走：同名副本里只要有一份说"没有"，
            // 就按一次性处理 —— 少一条假的关闭候选，比多一条误报安全。
            HasClose = copies.All(branch => branch.HasClose)
        };
    }

    private static List<FunctionEntry> NormalizeFunctionCatalogEntries(IEnumerable<FunctionEntry> entries)
    {
        var result = new List<FunctionEntry>();
        foreach (var entry in entries)
        {
            if (string.Equals(entry.Id, "default-custom", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry.Indicator, "CustomFunction", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsChoiceFunctionTemplate(entry) || IsChapterJumpFunctionTemplate(entry) || IsSegmentJumpFunctionTemplate(entry))
            {
                result.Add(entry with
                {
                    Kind = ResolveKind(entry),
                    BranchMode = FunctionBranchMode.System,
                    Branches = []
                });
                continue;
            }

            if (IsSoundEffectFunctionTemplate(entry))
            {
                // 「播放一次性特殊音效」的取值来自**素材目录**（Scene_n），不是可编辑分支。
                // 旧数据里它可能带着一份"扫描到的下标快照"（甚至被归一成 Fixed）——
                // 留着只会让编辑器展示一堆过时分支、并挡住新导入的音效，所以统一清成 AssetIndex。
                var sceneEntry = entry with
                {
                    Indicator = string.IsNullOrWhiteSpace(entry.Indicator) ? "Scene" : entry.Indicator.Trim(),
                    Kind = FunctionKind.AssetIndex,
                    BranchMode = FunctionBranchMode.AssetIndex,
                    Branches = []
                };
                var sceneIndex = result.FindIndex(item =>
                    string.Equals(item.Indicator, sceneEntry.Indicator, StringComparison.OrdinalIgnoreCase));
                if (sceneIndex < 0)
                {
                    result.Add(sceneEntry);
                }
                else
                {
                    result[sceneIndex] = result[sceneIndex] with
                    {
                        Kind = FunctionKind.AssetIndex,
                        BranchMode = FunctionBranchMode.AssetIndex,
                        Branches = []
                    };
                }

                continue;
            }

            if (IsVideoFunctionTemplate(entry))
            {
                // 「播放视频」和特殊音效同一套思路：取值 = 代号_视频下标，列表来自素材目录，
                // 分支表不落在函数卡上（视频会增删换序，旧的下标快照只会误导）。
                var videoEntry = entry with
                {
                    Indicator = string.IsNullOrWhiteSpace(entry.Indicator) ? "MedPlay" : entry.Indicator.Trim(),
                    Kind = FunctionKind.AssetIndex,
                    BranchMode = FunctionBranchMode.AssetIndex,
                    Branches = []
                };
                var videoIndex = result.FindIndex(item =>
                    string.Equals(item.Indicator, videoEntry.Indicator, StringComparison.OrdinalIgnoreCase));
                if (videoIndex < 0)
                {
                    result.Add(videoEntry);
                }
                else
                {
                    result[videoIndex] = result[videoIndex] with
                    {
                        Kind = FunctionKind.AssetIndex,
                        BranchMode = FunctionBranchMode.AssetIndex,
                        Branches = []
                    };
                }

                continue;
            }

            var mainCode = entry.Indicator.Trim();
            var branches = (entry.Branches ?? [])
                .Where(branch => !string.IsNullOrWhiteSpace(branch.Code))
                .Select(branch => new FunctionBranch(branch.Code.Trim(), branch.Remark?.Trim() ?? string.Empty, branch.Role?.Trim() ?? string.Empty)
                {
                    // 归一化只裁空白：HasClose 是用户设的，别在这一步丢掉。
                    HasClose = branch.HasClose
                })
                .ToList();
            if (IsBgmFunctionTemplate(entry))
            {
                // 2026-11-25 起"主函数代号"对所有类型都可改：**保留用户改过的代号**
                //（比如改成 Music）。只有老数据那种 "BGM_Start/BGM_Stop" 形态才折回 "BGM"，
                // 否则每次读函数表都会把用户改的名字改回去。
                if (mainCode.Contains('/'))
                {
                    mainCode = "BGM";
                }
            }
            else if (mainCode.EndsWith('_'))
            {
                mainCode = mainCode.TrimEnd('_');
            }
            else if (mainCode.Contains('_'))
            {
                var parts = mainCode.Split('_', 2, StringSplitOptions.TrimEntries);
                mainCode = parts[0];
                if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
                {
                    branches.Add(new FunctionBranch(parts[1], string.Empty));
                }
            }

            var existingIndex = result.FindIndex(item =>
                string.Equals(item.Indicator, mainCode, StringComparison.OrdinalIgnoreCase));
            var normalizedBranches = branches
                .GroupBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .Select(MergeBranchCopies)
                // 自然排序：M1c2 排在 M1c10 前面、M2 排在 M10 前面（2026-12-15）。
                // 分支顺序只能由代号决定（归一化每次都会重排），所以排序规则本身得认数字。
                .OrderBy(branch => branch.Code, NaturalSortComparer.Instance)
                .ToList();
            if (IsBgmFunctionTemplate(entry))
            {
                // 只在缺失语义角色时补分支。以前无条件补 Start/Stop，会把用户改名后的
                // Begin 又补回一条 Start，语义解析最后读到 Start，改名等于没改。
                normalizedBranches = EnsureBgmBranchRoles(normalizedBranches)
                    .OrderBy(branch => branch.Code, NaturalSortComparer.Instance)
                    .ToList();
            }
            if (IsBackgroundTransitionFunctionTemplate(entry))
            {
                // 转场分支的备注 = 转场模式名（0 游戏入场黑屏 / 1 正常黑屏转场 / 2 背景图渐变过渡）。
                // 老数据和恢复出来的文件里这三个分支都没备注，这里静默补上，只补空的。
                normalizedBranches = FillBackgroundTransitionBranchRemarks(normalizedBranches);
            }
            var normalized = entry with
            {
                Indicator = mainCode,
                // Fixed 也原样保留（2026-12-12）：用户在函数详情里显式打开「有分支」、
                // 还没加第一条时，归一化不能把它推回「无分支」—— 那样开关看着像坏了，
                // 重新打开又变回"无"。没有分支时选它会提示"函数没有可用分支"，比悄悄改掉清楚。
                BranchMode = entry.BranchMode switch
                {
                    FunctionBranchMode.AssetIndex
                        or FunctionBranchMode.Numeric
                        or FunctionBranchMode.Text
                        or FunctionBranchMode.Toggle
                        or FunctionBranchMode.Fixed => entry.BranchMode,
                    // 老数据没存模式：按"有没有分支"推。
                    _ => normalizedBranches.Count > 0 ? FunctionBranchMode.Fixed : FunctionBranchMode.None
                },
                Branches = normalizedBranches,
                // 旧版单份暂存搬进按样式分的负载（2026-12-12）。
                StylePayloads = MigrateStashedBranches(entry),
                StashedBranches = null,
                Kind = FunctionKind.Auto
            };
            // 种类按**归一化后的形态**推断一次并写实（分支表在 → 固定分支；否则就是一个值）。
            normalized = normalized with { Kind = ResolveKind(normalized) };
            if (existingIndex < 0)
            {
                result.Add(normalized);
                continue;
            }

            var existing = result[existingIndex];
            var mergedBranches = existing.Branches.Concat(normalized.Branches)
                .GroupBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .Select(MergeBranchCopies)
                .OrderBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var merged = existing with
            {
                BranchMode = existing.BranchMode switch
                {
                    FunctionBranchMode.AssetIndex
                        or FunctionBranchMode.Numeric
                        or FunctionBranchMode.Text
                        or FunctionBranchMode.Toggle
                        or FunctionBranchMode.Fixed => existing.BranchMode,
                    _ => mergedBranches.Count > 0 ? FunctionBranchMode.Fixed : FunctionBranchMode.None
                },
                StylePayloads = MigrateStashedBranches(existing),
                StashedBranches = null,
                Branches = mergedBranches,
                Kind = FunctionKind.Auto
            };
            result[existingIndex] = merged with { Kind = ResolveKind(merged) };
        }

        // 「关闭指定特效」的分支表跟随「开启指定特效」（2026-12-06 用户口径：
        // 关闭那张只读，清单和开启同步）。两张卡各存一份必然会不同步 ——
        // 老数据里 VFXOFF 就少了 ChromaGlitch / WaterOnce，备注也全空。
        SyncVfxOffBranches(result);

        return result;
    }

    private static bool EnsureBuiltInFunctionTemplate(
        List<FunctionEntry> functions,
        FunctionEntry target,
        Func<FunctionEntry, bool> isTemplate,
        int desiredIndex)
    {
        // 先按稳定 Id 找；同一张内置卡被改过主代号后，不能再被另一张碰巧撞名的卡顶掉。
        var templateIndex = functions.FindIndex(function =>
            string.Equals(function.Id, target.Id, StringComparison.OrdinalIgnoreCase));
        if (templateIndex < 0)
        {
            templateIndex = functions.FindIndex(function =>
                string.Equals(function.Indicator, target.Indicator, StringComparison.OrdinalIgnoreCase) ||
                isTemplate(function));
        }

        if (templateIndex < 0)
        {
            functions.Insert(Math.Clamp(desiredIndex, 0, functions.Count), target);
            return true;
        }

        var template = functions[templateIndex];
        var normalizedTemplate = template with
        {
            Id = target.Id,
            Name = string.IsNullOrWhiteSpace(template.Name) ? target.Name : template.Name.Trim(),
            // 代号是让用户改的：这里只补空值，不要每次读取都把用户改的名字改回模板默认值。
            Indicator = string.IsNullOrWhiteSpace(template.Indicator)
                ? target.Indicator
                : template.Indicator.Trim(),
            Category = target.Category,
            ChoiceNotes = [],
            Description = string.IsNullOrWhiteSpace(template.Description)
                ? target.Description
                : template.Description.Trim(),
            BranchMode = target.BranchMode,
            Branches = template.Branches.Count > 0 ? template.Branches : target.Branches
        };
        var changed =
            !string.Equals(normalizedTemplate.Id, template.Id, StringComparison.Ordinal) ||
            !string.Equals(normalizedTemplate.Name, template.Name, StringComparison.Ordinal) ||
            !string.Equals(normalizedTemplate.Indicator, template.Indicator, StringComparison.Ordinal) ||
            !string.Equals(normalizedTemplate.Category, template.Category, StringComparison.Ordinal) ||
            !string.Equals(normalizedTemplate.Description, template.Description, StringComparison.Ordinal) ||
            normalizedTemplate.BranchMode != template.BranchMode ||
            !normalizedTemplate.Branches.SequenceEqual(template.Branches) ||
            (template.ChoiceNotes?.Count ?? 0) != 0;

        // 顺序由每条的 Order 字段控制；这里**不再为了 desiredIndex 挪动已有条目**。
        // 老实现每次读都把 BGM 从 Order 位置挪到索引 3、排序又挪回去，
        // changed 永远为 true，于是每次打开分类都重写 14 个 JSON（G: 盘上 1.4 秒）。
        functions[templateIndex] = normalizedTemplate;
        return changed;
    }
}
