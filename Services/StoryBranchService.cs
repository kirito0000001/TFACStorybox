using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

internal static class StoryBranchService
{
    public static string GetOptionKey(int optionIndex)
    {
        var value = Math.Max(0, optionIndex) + 1;
        var characters = new Stack<char>();
        while (value > 0)
        {
            value--;
            characters.Push((char)('A' + value % 26));
            value /= 26;
        }

        return new string(characters.ToArray());
    }

    public static string? GetSectionFirstRowId(StoryDocument document, int section)
    {
        for (var index = 0; index < document.Rows.Count; index++)
        {
            if (GetSectionAtRowIndex(document, index) == section)
            {
                return document.Rows[index].StableId;
            }
        }

        return null;
    }

    public static List<StoryChoiceTargetOption> GetTargetOptions(StoryDocument document)
    {
        return Enumerable.Range(0, document.Rows.Count)
            .Select(index => GetSectionAtRowIndex(document, index))
            .Distinct()
            .OrderBy(section => section)
            .Select(section =>
            {
                var firstRowIndex = Enumerable.Range(0, document.Rows.Count)
                    .First(index => GetSectionAtRowIndex(document, index) == section);
                var firstRow = document.Rows[firstRowIndex];
                return new StoryChoiceTargetOption(
                    GetSectionFirstRowId(document, section) ?? string.Empty,
                    section,
                    StorySectionDisplay.FormatName(section),
                    FirstSentencePreview: TextUtility.NormalizeSingleLineText(firstRow.Get("Tesxt")));
            })
            .Where(option => !string.IsNullOrWhiteSpace(option.TargetSectionFirstRowId))
            .ToList();
    }

    public static void ReplaceRoutesForChoice(
        StoryDocument document,
        string choiceFunction,
        IReadOnlyList<StoryChoiceEditorOption> options)
    {
        document.BranchRoutes.RemoveAll(route =>
            string.Equals(route.ChoiceFunction, choiceFunction, StringComparison.OrdinalIgnoreCase));
        for (var optionIndex = 0; optionIndex < options.Count; optionIndex++)
        {
            var targetId = options[optionIndex].TargetSectionFirstRowId?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(targetId))
            {
                continue;
            }

            document.BranchRoutes.Add(new StoryChoiceRoute(
                choiceFunction,
                optionIndex,
                GetOptionKey(optionIndex),
                targetId));
        }
    }

    /// <summary>
    /// 选项编辑器的初值：备注文字按选项顺序排，跳转目标从分支路线里按 <c>OptionIndex</c> 取；
    /// 没有目标就是空串 = 进入共通线。
    ///
    /// 【为什么要收进来】备注是 <c>List&lt;string&gt;</c>、路线是 <c>List&lt;StoryChoiceRoute&gt;</c>，
    /// 两边的对齐口径只有"按 optionIndex"这一条 —— 原来这段拼装写在窗口里，
    /// 一旦某处顺序写反，选项文字和跳转目标就静默串行（改一次选项才发现）。
    /// </summary>
    public static List<StoryChoiceEditorOption> BuildEditorInitialOptions(
        StoryDocument document,
        string choiceFunction)
    {
        var notes = document.ChoiceNotes.Choices.TryGetValue(choiceFunction, out var storedNotes)
            ? storedNotes
            : [];
        var routes = new Dictionary<int, string>();
        foreach (var route in document.BranchRoutes)
        {
            if (string.Equals(route.ChoiceFunction, choiceFunction, StringComparison.OrdinalIgnoreCase))
            {
                routes[route.OptionIndex] = route.TargetSectionFirstRowId;
            }
        }

        return notes
            .Select((text, index) => new StoryChoiceEditorOption(
                text,
                routes.TryGetValue(index, out var targetId) ? targetId : string.Empty))
            .ToList();
    }

    /// <summary>
    /// 这一句触发的所有选项（「本句」面板里「选项」那一组用）：一组一行，按行内函数顺序排。
    ///
    /// 【为什么在这儿算】选项文字在 <c>ChoiceNotes</c>、跳转目标在 <c>BranchRoutes</c>，
    /// 两边只靠 <c>optionIndex</c> 对齐 —— 和 <see cref="BuildEditorInitialOptions"/> 是同一条口径。
    /// 要是放在窗口里手拼，迟早出现"面板上显示的"和"编辑器里改的"对不上。
    ///
    /// 【口径】条数认两边多的那个：只有路线、备注还没跟上时也要如实显示出来，
    /// 缺文字就写「（未填文字）」，缺目标就写「进入共通线」。
    /// </summary>
    /// <param name="choiceFunctions">这一句触发的 Choice 函数值（按函数列顺序）。</param>
    public static List<StoryChoiceInspectorItem> GetOptionsForChoices(
        StoryDocument document,
        IReadOnlyList<string> choiceFunctions)
    {
        var groups = choiceFunctions
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var result = new List<StoryChoiceInspectorItem>();
        for (var groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            var choiceFunction = groups[groupIndex];
            var notes = document.ChoiceNotes.Choices.TryGetValue(choiceFunction, out var storedNotes)
                ? storedNotes
                : [];
            var routes = new Dictionary<int, string>();
            foreach (var route in document.BranchRoutes)
            {
                if (route.OptionIndex >= 0 &&
                    string.Equals(route.ChoiceFunction, choiceFunction, StringComparison.OrdinalIgnoreCase))
                {
                    routes[route.OptionIndex] = route.TargetSectionFirstRowId;
                }
            }

            var optionCount = notes.Count;
            foreach (var optionIndex in routes.Keys)
            {
                optionCount = Math.Max(optionCount, optionIndex + 1);
            }

            for (var optionIndex = 0; optionIndex < optionCount; optionIndex++)
            {
                var optionKey = GetOptionKey(optionIndex);
                // 一行里触发了好几组 Choice 时，光写「选项 A」分不清是哪一组 —— 前面补组号。
                var label = groups.Count > 1
                    ? $"选项{groupIndex + 1}-{optionKey}"
                    : $"选项 {optionKey}";
                var text = optionIndex < notes.Count
                    ? TextUtility.NormalizeSingleLineText(notes[optionIndex])
                    : string.Empty;
                var display = string.IsNullOrWhiteSpace(text) ? "（未填文字）" : text;
                var target = routes.TryGetValue(optionIndex, out var targetId) &&
                             !string.IsNullOrWhiteSpace(targetId)
                    ? ResolveSectionDisplayText(document, targetId)
                    : "进入共通线";
                result.Add(new StoryChoiceInspectorItem(
                    choiceFunction,
                    label,
                    display,
                    $"{label}：{display}（前往 {target}）"));
            }
        }

        return result;
    }

    /// <summary>目标小节第一行 ID → 「第 n 小节」；那一行已经被删掉时如实说，别显示成通用线。</summary>
    private static string ResolveSectionDisplayText(StoryDocument document, string targetSectionFirstRowId)
    {
        var section = FindTargetSection(document, targetSectionFirstRowId);
        return section is null
            ? "目标小节已不存在"
            : StorySectionDisplay.FormatName(section.Value);
    }

    public static List<StoryBranchInspectorItem> GetRoutesForSection(
        StoryDocument document,
        int section)
    {
        if (GetSectionFirstRowId(document, section) is null)
        {
            return [];
        }

        var result = new List<StoryBranchInspectorItem>();
        foreach (var route in document.BranchRoutes
                     .Where(route => FindTargetSection(document, route.TargetSectionFirstRowId) == section)
                     .OrderBy(route => route.ChoiceFunction, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(route => route.OptionIndex))
        {
            var content = document.ChoiceNotes.Choices.TryGetValue(route.ChoiceFunction, out var notes) &&
                          route.OptionIndex >= 0 &&
                          route.OptionIndex < notes.Count
                ? notes[route.OptionIndex]
                : string.Empty;
            var sourceSection = FindChoiceSourceSection(document, route.ChoiceFunction);
            result.Add(new StoryBranchInspectorItem(
                $"选项 {route.OptionKey}",
                content,
                sourceSection is null
                    ? $"进入{StorySectionDisplay.FormatName(section)}"
                    : $"{StorySectionDisplay.FormatName(sourceSection.Value)} → {StorySectionDisplay.FormatName(section)}"));
        }

        return result;
    }

    public static void RemoveRoutesForChoices(StoryDocument document, IEnumerable<string> choiceFunctions)
    {
        var targets = choiceFunctions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        document.BranchRoutes.RemoveAll(route => targets.Contains(route.ChoiceFunction));
    }

    /// <summary>
    /// 一次把所有 Choice 路线改到新代号。映射必须基于改名前的旧值；
    /// 不能边改名边按旧名找，否则 A→B、B→C 会把 A 的路线一路带到 C。
    /// </summary>
    public static void RemapChoiceFunctions(
        StoryDocument document,
        IReadOnlyDictionary<string, string> replacements)
    {
        if (replacements.Count == 0)
        {
            return;
        }

        for (var index = 0; index < document.BranchRoutes.Count; index++)
        {
            var route = document.BranchRoutes[index];
            if (replacements.TryGetValue(route.ChoiceFunction, out var newValue) &&
                !string.Equals(route.ChoiceFunction, newValue, StringComparison.OrdinalIgnoreCase))
            {
                document.BranchRoutes[index] = route with { ChoiceFunction = newValue };
            }
        }
    }

    public static int? FindChoiceSourceSection(StoryDocument document, string choiceFunction)
    {
        for (var index = 0; index < document.Rows.Count; index++)
        {
            if (StoryFunctionService.SplitFunctionValues(document.Rows[index].Get("Custom"))
                .Any(function => string.Equals(function, choiceFunction, StringComparison.OrdinalIgnoreCase)))
            {
                return GetSectionAtRowIndex(document, index);
            }
        }

        return null;
    }

    public static int? FindTargetSection(StoryDocument document, string targetSectionFirstRowId)
    {
        var rowIndex = document.Rows.FindIndex(row => string.Equals(
            row.StableId,
            targetSectionFirstRowId,
            StringComparison.OrdinalIgnoreCase));
        return rowIndex < 0 ? null : GetSectionAtRowIndex(document, rowIndex);
    }

    /// <summary>
    /// 删除某一句之后，把「指向这一行的小节锚点」挪到接替它的那一行。
    ///
    /// 【为什么必须有这一步】
    /// 选项目标小节和「自定义跳转逻辑」标记，存的都是**小节第一行的 StableId**。
    /// 那一行一旦被删掉，引用就成了悬空 ID —— 而且没有任何一步会报错：
    /// - 选项编辑器的目标下拉里找不到它 → 悄悄退回「进入共通线」，确认一次分支就没了；
    /// - 选项管理器把它当校验错误 → 整章选项直接保存不了；
    /// - 自定义跳转标记查不到 → 开关静默变回「自动同步」，
    ///   下次同步 AllRoad 就把手工写的那套盖掉。
    ///
    /// 【接手规则】
    /// - 选项目标：一律改指向接替行。接替行占的就是被删行的位置，
    ///   小节通常还在原地，指过去仍然落在同一节里；
    ///   被删行是「只有一句的小节」时，接替行是后面那一节的开头 ——
    ///   也比留个悬空 ID 强（悬空会让整章选项存不进去）。
    /// - 自定义跳转标记：**只有接替行还在被删行的那一小节里**才跟着挪。
    ///   那一节已经整个不存在的时候跟着挪，等于把「保留手工设置」平白罩到下一节头上，
    ///   所以这里直接丢掉。
    /// </summary>
    /// <returns>是否真的改动了引用。</returns>
    public static bool RepointSectionAnchorsAfterRowDelete(
        StoryDocument document,
        string deletedRowStableId,
        int deletedRowSection,
        string? replacementRowStableId)
    {
        var deletedId = deletedRowStableId?.Trim() ?? string.Empty;
        if (deletedId.Length == 0)
        {
            return false;
        }

        var replacementId = string.IsNullOrWhiteSpace(replacementRowStableId)
            ? null
            : replacementRowStableId.Trim();
        var changed = false;

        var repointedRoutes = new List<StoryChoiceRoute>(document.BranchRoutes.Count);
        foreach (var route in document.BranchRoutes)
        {
            if (!string.Equals(
                    route.TargetSectionFirstRowId?.Trim() ?? string.Empty,
                    deletedId,
                    StringComparison.OrdinalIgnoreCase))
            {
                repointedRoutes.Add(route);
                continue;
            }

            changed = true;
            if (replacementId is not null)
            {
                repointedRoutes.Add(route with { TargetSectionFirstRowId = replacementId });
            }
            // 接替行为空 = 这一行是整章唯一的一句（删除时被替换成空白行）：无从接手，丢掉路线，
            // 不留悬空 ID。
        }

        document.BranchRoutes.Clear();
        document.BranchRoutes.AddRange(repointedRoutes);

        if (document.CustomBranchSectionFirstRowIds.Remove(deletedId))
        {
            changed = true;
            if (replacementId is not null &&
                GetSectionOfRowStableId(document, replacementId) == deletedRowSection)
            {
                document.CustomBranchSectionFirstRowIds.Add(replacementId);
            }
        }

        return changed;
    }

    private static int? GetSectionOfRowStableId(StoryDocument document, string stableId)
    {
        var rowIndex = document.Rows.FindIndex(row => string.Equals(
            row.StableId,
            stableId,
            StringComparison.OrdinalIgnoreCase));
        return rowIndex < 0 ? null : GetSectionAtRowIndex(document, rowIndex);
    }

    public static bool IsCustomBranchSection(StoryDocument document, int section)
    {
        var firstRowId = GetSectionFirstRowId(document, section);
        return firstRowId is not null && document.CustomBranchSectionFirstRowIds.Contains(firstRowId);
    }

    public static void SetCustomBranchSection(StoryDocument document, int section, bool isCustom)
    {
        var firstRowId = GetSectionFirstRowId(document, section);
        if (firstRowId is null)
        {
            return;
        }

        document.CustomBranchSectionFirstRowIds.RemoveWhere(id =>
            FindTargetSection(document, id) == section);
        if (isCustom)
        {
            document.CustomBranchSectionFirstRowIds.Add(firstRowId);
        }
    }

    private static int GetSectionAtRowIndex(StoryDocument document, int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= document.Rows.Count)
        {
            return 1;
        }

        var rowName = document.Rows[rowIndex].Get("Name");
        return document.RowSections.TryGetValue(rowName, out var section)
            ? Math.Max(1, section)
            : 1;
    }
}
