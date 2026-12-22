using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

/// <summary>
/// Choice 函数名里的「章节-小节」前缀迁移。
///
/// 【它为什么存在】触发选项的函数名长这样：<c>WHK-M6-06-Choice3</c> ——
/// **小节号嵌在函数名里**。小节一旦重排（拆分、合并、删掉只有一句的小节补空洞），
/// 名里那个号就和所在小节对不上了：
///   · 选项管理器的「本小节有哪些 Choice」认不出来；
///   · 同步时 AllRoad 会按错的小节生成跳转。
/// 所以每次小节结构变化（以及打开章节时做一次兜底）都要重排一遍命名。
///
/// 【口径】
/// - 只认形如 <c>{章节基础码}-{两位小节}-Choice{n}</c> 的函数；
///   其它函数（BGM_Start、Scene_3、IntoSegment_01…）一个都不碰。
/// - 排列顺序 = **行顺序**，一组 Choice 依次重编号（Choice1、Choice2…），
///   前缀换成当前行所在小节对应的前缀。
/// - 改名同时要带走两样东西：分支路线（<c>BranchRoutes</c>）和选项备注
///   （<c>ChoiceNotes</c>，由调用方决定怎么落盘）—— 否则改完名，选项文字和跳转目标全断。
///
/// 【为什么从 MainWindow 搬出来】它一行界面代码都没有，只吃"文档 + 章节码 + 项目码"，
/// 搬进 Service 之后可以脱离窗口单独验证（开发规范 §2 / §15）。
/// </summary>
internal static class StoryChoiceFunctionService
{
    /// <param name="Changed">是否有函数被改名（调用方据此决定要不要入保存队列）。</param>
    /// <param name="MigratedChoiceNotes">需要整体替换的选项备注；<c>null</c> = 备注没变。</param>
    public sealed record ChoicePrefixMigrationResult(bool Changed, StoryChoiceNoteState? MigratedChoiceNotes);

    public static ChoicePrefixMigrationResult NormalizeChoiceFunctionPrefixes(
        StoryDocument document,
        string? chapterCode,
        string? projectCode)
    {
        if (string.IsNullOrWhiteSpace(chapterCode) || document.Rows.Count == 0)
        {
            return new ChoicePrefixMigrationResult(false, null);
        }

        var chapterBaseCode = StoryFunctionService.RemoveProjectCodePrefix(
            StoryCsvService.RemoveChapterSectionSuffix(chapterCode),
            projectCode);
        if (string.IsNullOrWhiteSpace(chapterBaseCode))
        {
            return new ChoicePrefixMigrationResult(false, null);
        }

        var changed = false;
        var nextChoiceIndex = 1;
        var choiceRemap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (var rowIndex = 0; rowIndex < document.Rows.Count; rowIndex++)
        {
            var row = document.Rows[rowIndex];
            var functions = StoryFunctionService.SplitFunctionValues(row.Get("Custom")).ToList();
            var rowChanged = false;
            var targetPrefix = StoryFunctionService.BuildChapterSectionChoicePrefix(
                chapterCode,
                GetSectionAtRowIndex(document, rowIndex),
                projectCode);
            for (var functionIndex = 0; functionIndex < functions.Count; functionIndex++)
            {
                var match = Regex.Match(
                    functions[functionIndex],
                    $"^{Regex.Escape(chapterBaseCode)}-(?<section>\\d{{2}})-Choice(?<index>\\d+)$",
                    RegexOptions.IgnoreCase);
                if (!match.Success)
                {
                    continue;
                }

                var normalized = $"{targetPrefix}{nextChoiceIndex.ToString(CultureInfo.InvariantCulture)}";
                nextChoiceIndex++;
                if (string.Equals(functions[functionIndex], normalized, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var oldChoice = functions[functionIndex];
                if (!choiceRemap.TryGetValue(oldChoice, out var targets))
                {
                    targets = [];
                    choiceRemap[oldChoice] = targets;
                }

                if (!targets.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                {
                    targets.Add(normalized);
                }

                functions[functionIndex] = normalized;
                rowChanged = true;
            }

            if (rowChanged)
            {
                row.Set("Custom", string.Join("/", functions));
                changed = true;
            }
        }

        if (!changed)
        {
            return new ChoicePrefixMigrationResult(false, null);
        }

        // 路线和备注都按“改名前的完整映射”一次性搬。不能边搬边按旧值找：
        // 当 A→B 且 B→C 时，先挂到 B 的路线/备注会被后一条映射再搬去 C。
        var routeReplacements = choiceRemap.ToDictionary(
            pair => pair.Key,
            pair => pair.Value[0],
            StringComparer.OrdinalIgnoreCase);
        StoryBranchService.RemapChoiceFunctions(document, routeReplacements);

        var noteState = document.ChoiceNotes.Clone();
        var noteKeysToReplace = new HashSet<string>(choiceRemap.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var target in choiceRemap.Values.SelectMany(targets => targets))
        {
            noteKeysToReplace.Add(target);
        }

        foreach (var key in noteKeysToReplace)
        {
            noteState.Choices.Remove(key);
        }

        foreach (var (oldChoice, targets) in choiceRemap)
        {
            if (!document.ChoiceNotes.Choices.TryGetValue(oldChoice, out var notes))
            {
                continue;
            }

            foreach (var newChoice in targets)
            {
                noteState.Choices[newChoice] = notes.ToList();
            }
        }

        var notesChanged = noteState.Choices.Count != document.ChoiceNotes.Choices.Count ||
            noteState.Choices.Any(pair =>
                !document.ChoiceNotes.Choices.TryGetValue(pair.Key, out var original) ||
                !original.SequenceEqual(pair.Value));

        return new ChoicePrefixMigrationResult(true, notesChanged ? noteState : null);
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

    /// <summary>这一句触发的那几个 Choice 函数值（按当前小节的函数名前缀认）。</summary>
    public static List<string> GetChoiceFunctionValues(string functionValue, string choicePrefix)
    {
        return StoryFunctionService.SplitFunctionValues(functionValue)
            .Where(function => StoryFunctionService.TryParseChoiceFunctionIndex(function, choicePrefix) > 0)
            .ToList();
    }

    /// <summary>
    /// 剪掉"已经没有句子再用"的选项备注，顺带摘掉它们的 AllRoad 路线。
    ///
    /// 【它是什么时候用的】删掉一句、清空某句的函数、移除某个函数之后 ——
    /// 那几个 Choice 函数值可能整章再没人引用，备注和路线留着只会变成噪音
    ///（选项管理器里出现永远点不到的分支）。
    ///
    /// 【口径】只处理"像 Choice 函数"的那几个（拿 <paramref name="choicePrefix"/> 认），
    /// 且**整章扫描**确认没人再用才删 —— 别的行还引用的，一个字都不能动。
    /// </summary>
    /// <returns>需要整体替换的选项备注；<c>null</c> = 没有要删的。</returns>
    public static StoryChoiceNoteState? RemoveUnusedChoiceNotes(
        StoryDocument document,
        IEnumerable<string> removedFunctions,
        string choicePrefix)
    {
        var removedChoices = removedFunctions
            .Where(function => StoryFunctionService.TryParseChoiceFunctionIndex(function, choicePrefix) > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (removedChoices.Count == 0)
        {
            return null;
        }

        var state = document.ChoiceNotes.Clone();
        var changed = false;
        foreach (var choice in removedChoices.Where(choice => !ChoiceExistsInRows(document.Rows, choice)))
        {
            changed |= state.Choices.Remove(choice);
            StoryBranchService.RemoveRoutesForChoices(document, [choice]);
        }

        return changed ? state : null;
    }

    private static bool ChoiceExistsInRows(IReadOnlyList<StoryRow> rows, string choice)
    {
        foreach (var row in rows)
        {
            foreach (var function in StoryFunctionService.SplitFunctionValues(row.Get("Custom")))
            {
                if (string.Equals(function, choice, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
