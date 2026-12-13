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
            // 这里有**两个**不同的"共通"，别再合成一个（2026-12-13）：
            //
            // ① 选项留空（进入共通线）→ 本节之后第一个**不属于本组分支**的小节。
            //    第二章 Choice1 就是经典形状：本节 1，分支 2/3/4，共通 = 5。
            // ② 支线**走完**之后的归处 → 分支块结束后的那一节。
            //    第五章 Choice8 能看出两者不是一回事：本节 22，分支落在 25/26，
            //    选项的共通线是 22（跳过分支），但支线走完该去 27 ——
            //    合成一个值时，25/26 被指回 22，第 27 节就成了没有任何入边的孤岛
            //   （同步报「WHK-M5-27 不可达」）。
            var optionCommonSection = targets
                .Where(target => target.Section > sourceSection.Value &&
                                 !explicitTargets.Contains(target.Section))
                .Select(target => (int?)target.Section)
                .FirstOrDefault();
            var branchConvergenceSection = explicitTargets.Count == 0
                ? optionCommonSection
                : targets
                    .Where(target => target.Section > explicitTargets[^1])
                    .Select(target => (int?)target.Section)
                    .FirstOrDefault();

            foreach (var branchSection in explicitTargets)
            {
                branchTargetToCommon[branchSection] = branchConvergenceSection;
            }
            if (optionCommonSection is not null)
            {
                commonSections.Add(optionCommonSection.Value);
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
                    explicitTarget ?? optionCommonSection,
                    explicitTarget is null && optionCommonSection is not null));
            }

            // ⚠️ 一个小节里可以放**多组**选项（2026-12-13：M7 的 Choice2/Choice3 同在第 3 节）。
            // 以前这里是 `optionsBySection[section] = options`，后处理的那组会把前一组覆盖掉 ——
            // 前一组整组从结构树里消失，看起来像"选项没了"。
            if (!optionsBySection.TryGetValue(sourceSection.Value, out var sectionOptions))
            {
                sectionOptions = [];
                optionsBySection[sourceSection.Value] = sectionOptions;
            }

            sectionOptions.AddRange(options);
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
