using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

internal static class StoryBranchFlowService
{
    public static StoryChapterBranchFlow Build(StoryDocument document)
    {
        var targets = StoryBranchService.GetTargetOptions(document)
            .OrderBy(target => target.Section)
            .ToList();
        var issues = new List<string>();
        var optionsBySection = new Dictionary<int, List<StoryBranchFlowOption>>();
        var orphanOptions = new List<StoryBranchFlowOption>();
        var branchTargetToCommon = new Dictionary<int, int?>();
        var commonSections = new HashSet<int>();

        foreach (var pair in document.ChoiceNotes.Choices.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var sourceSection = StoryBranchService.FindChoiceSourceSection(document, pair.Key);
            if (sourceSection is null)
            {
                issues.Add($"选项函数 {pair.Key} 没有对应的触发行。");

                // 组还在、触发行没了（删小节 / 删行时很容易带走）。
                // 不能只留一条 issue 就 continue —— 那样这组选项在界面上彻底消失，
                // 用户既看不到也改不了，只能去翻 JSON。这里把它们单独收出来，
                // 由「选项与分支」在树末尾挂成"未找到触发行"分组（2026-12-08）。
                for (var orphanIndex = 0; orphanIndex < pair.Value.Count; orphanIndex++)
                {
                    orphanOptions.Add(new StoryBranchFlowOption(
                        pair.Key,
                        orphanIndex,
                        StoryBranchService.GetOptionKey(orphanIndex),
                        pair.Value[orphanIndex],
                        null,
                        null,
                        false));
                }

                continue;
            }

            var explicitRoutes = document.BranchRoutes
                .Where(route => route.ManagedByToolbox &&
                                string.Equals(route.ChoiceFunction, pair.Key, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(route => route.OptionIndex);
            var explicitTargets = explicitRoutes.Values
                .Select(route => StoryBranchService.FindTargetSection(document, route.TargetSectionFirstRowId))
                .Where(section => section is not null)
                .Select(section => section!.Value)
                .Distinct()
                .OrderBy(section => section)
                .ToList();
            // 共通线（选项没填去向）= 本节之后**第一个不属于本组分支的小节**
            //（2026-12-12 用户口径：「共通线也就是不属于分支小节范围内的」）。
            //
            // 第二章第一个选项是最经典的形状：第 1 节末尾三选一，A/B/C 分别进 2/3/4，
            // 2/3/4 是三条短支线，走完一起回到第 5 节 —— 共通线 = 跳过 2/3/4 后的第一节。
            //
            // 以前这里先分"有没有显式分支"，再取"最后一个分支目标之后的第一节"：
            // 第五章 M5-21-Choice8 的分支落在 26/27（和本节 22 之间隔着 23-25），
            // 那条规则会把共通线推到 28（UE 里成了 WHK-M5-27），中间的 23 永远走不到。
            var convergenceSection = targets
                .Where(target => target.Section > sourceSection.Value &&
                                 !explicitTargets.Contains(target.Section))
                .Select(target => (int?)target.Section)
                .FirstOrDefault();
            foreach (var branchSection in explicitTargets)
            {
                branchTargetToCommon[branchSection] = convergenceSection;
            }
            if (convergenceSection is not null)
            {
                commonSections.Add(convergenceSection.Value);
            }

            var options = new List<StoryBranchFlowOption>();
            for (var optionIndex = 0; optionIndex < pair.Value.Count; optionIndex++)
            {
                explicitRoutes.TryGetValue(optionIndex, out var explicitRoute);
                var explicitTarget = explicitRoute is null
                    ? null
                    : StoryBranchService.FindTargetSection(document, explicitRoute.TargetSectionFirstRowId);
                if (explicitRoute is not null && explicitTarget is null)
                {
                    issues.Add($"{pair.Key} 的选项 {StoryBranchService.GetOptionKey(optionIndex)} 目标小节已不存在。");
                }

                options.Add(new StoryBranchFlowOption(
                    pair.Key,
                    optionIndex,
                    StoryBranchService.GetOptionKey(optionIndex),
                    pair.Value[optionIndex],
                    explicitTarget,
                    explicitTarget ?? convergenceSection,
                    explicitTarget is null && convergenceSection is not null));
            }

            optionsBySection[sourceSection.Value] = options;
        }

        var customSections = document.CustomBranchSectionFirstRowIds
            .Select(id => StoryBranchService.FindTargetSection(document, id))
            .Where(section => section is not null)
            .Select(section => section!.Value)
            .ToHashSet();
        var sections = new List<StoryBranchSectionFlow>();
        for (var index = 0; index < targets.Count; index++)
        {
            var target = targets[index];
            var options = optionsBySection.GetValueOrDefault(target.Section) ?? [];
            var nextSection = index + 1 < targets.Count ? targets[index + 1].Section : (int?)null;
            var defaultTarget = options.Count > 0 || customSections.Contains(target.Section)
                ? null
                : branchTargetToCommon.GetValueOrDefault(target.Section, nextSection);
            var kind = customSections.Contains(target.Section)
                ? StoryBranchSectionKind.Custom
                : options.Count > 0
                    ? StoryBranchSectionKind.Choice
                    : branchTargetToCommon.ContainsKey(target.Section)
                        ? StoryBranchSectionKind.Branch
                        : commonSections.Contains(target.Section)
                            ? StoryBranchSectionKind.Common
                            : nextSection is null
                                ? StoryBranchSectionKind.Terminal
                                : StoryBranchSectionKind.Sequential;
            sections.Add(new StoryBranchSectionFlow(
                target.Section,
                target.TargetSectionFirstRowId,
                target.FirstSentencePreview,
                kind,
                defaultTarget,
                options));
        }

        return new StoryChapterBranchFlow(sections, issues, orphanOptions);
    }
}
