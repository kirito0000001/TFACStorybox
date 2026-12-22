using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>函数改名迁移的"计划"：要改哪些章节、每章改了几个取值。落盘由 <see cref="StoryFunctionValueMigrationService.Apply"/> 做。</summary>
internal sealed record StoryFunctionRenamePlan(
    IReadOnlyList<(ChapterInfo Chapter, StoryDocument Document, int ChangedRows)> Chapters)
{
    public int ChangedChapterCount => Chapters.Count;

    public int ChangedRowCount => Chapters.Sum(item => item.ChangedRows);

    public bool Changed => Chapters.Count > 0;
}

/// <summary>
/// 函数改名 / 分支改名后，把剧情里已经写下的取值一起改掉。
///
/// 【为什么要迁移】函数取值是**字面量**写在每句的 <c>Custom</c> 里（如 <c>BGM_Start</c>）。
/// 只改 <c>functions.json</c> 里的代号，剧情里的旧字面量就变成"未登记函数"，
/// 游戏侧也会找不到实现 —— 所以改名必须一次改两处。用户 2026-11-25 定的是
/// **手动迁移、不做旧版兼容**：改完代号，旧写法立即不存在。
///
/// 【为什么分两步】先 <see cref="Plan"/> 只读收集、再 <see cref="Apply"/> 统一落盘。
/// 这样"写函数表"和"改剧情"的顺序可以自己定：函数表先写成功，再改剧情 ——
/// 万一函数表写失败，剧情一个字都不会被动到。
/// </summary>
internal static class StoryFunctionValueMigrationService
{
    /// <summary>主代号改名：把 <c>旧</c> 和 <c>旧_*</c> 全部换成新代号。</summary>
    public static StoryFunctionRenamePlan PlanIndicatorRename(
        IEnumerable<ChapterInfo> chapters,
        StoryDocumentRepository repository,
        string oldIndicator,
        string newIndicator)
    {
        return Plan(chapters, repository, value => RenameValue(value, oldIndicator, newIndicator));
    }

    /// <summary>
    /// 分支改名：只换"完全等于"旧取值的那一项（<c>代号_旧分支</c>）。
    ///
    /// <para><paramref name="includeReverseSuffix"/>：运镜的「反向播放」值是 <c>代号_分支码B</c>，
    /// B 不是分支、改分支代号时它也一起搬（<c>CM_M1c1B → CM_M1c2B</c>），
    /// 否则旧值会变成"未登记"（2026-12-15）。</para>
    ///
    /// <para><paramref name="additionalExactRenames"/>：同一分支在另一张函数卡上的副本。
    /// 例如 VFXON 的分支表被 VFXOFF 跟着同步，改 VFXON 分支时也要改剧情的 VFXOFF_旧码。</para>
    /// </summary>
    public static StoryFunctionRenamePlan PlanExactValueRename(
        IEnumerable<ChapterInfo> chapters,
        StoryDocumentRepository repository,
        string oldValue,
        string newValue,
        bool includeReverseSuffix = false,
        IReadOnlyList<(string OldValue, string NewValue)>? additionalExactRenames = null)
    {
        var oldTrimmed = oldValue.Trim();
        var newTrimmed = newValue.Trim();
        return Plan(chapters, repository, value =>
        {
            var trimmed = value.Trim();
            if (string.Equals(trimmed, oldTrimmed, StringComparison.OrdinalIgnoreCase))
            {
                return newValue;
            }

            if (includeReverseSuffix &&
                string.Equals(trimmed, $"{oldTrimmed}B", StringComparison.OrdinalIgnoreCase))
            {
                return $"{newTrimmed}B";
            }

            if (additionalExactRenames is not null)
            {
                foreach (var (oldExtra, newExtra) in additionalExactRenames)
                {
                    if (string.Equals(trimmed, oldExtra.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return newExtra;
                    }
                }
            }

            return value;
        });
    }

    public static void Apply(StoryFunctionRenamePlan plan, StoryDocumentRepository repository)
    {
        foreach (var (chapter, document, _) in plan.Chapters)
        {
            repository.Save(chapter, document);
        }
    }

    private static StoryFunctionRenamePlan Plan(
        IEnumerable<ChapterInfo> chapters,
        StoryDocumentRepository repository,
        Func<string, string> rewrite)
    {
        var changed = new List<(ChapterInfo, StoryDocument, int)>();
        foreach (var chapter in chapters)
        {
            if (!repository.Exists(chapter))
            {
                continue;
            }

            var document = repository.Load(chapter);
            var changedRows = 0;
            foreach (var row in document.Rows)
            {
                var custom = row.Get("Custom");
                if (string.IsNullOrWhiteSpace(custom))
                {
                    continue;
                }

                var values = StoryFunctionService.SplitFunctionValues(custom).ToList();
                var rowChanged = false;
                for (var index = 0; index < values.Count; index++)
                {
                    var rewritten = rewrite(values[index]);
                    if (string.Equals(rewritten, values[index], StringComparison.Ordinal))
                    {
                        continue;
                    }

                    values[index] = rewritten;
                    rowChanged = true;
                }

                if (!rowChanged)
                {
                    continue;
                }

                row.Set("Custom", string.Join("/", values));
                changedRows++;
            }

            if (changedRows > 0)
            {
                changed.Add((chapter, document, changedRows));
            }
        }

        return new StoryFunctionRenamePlan(changed);
    }

    /// <summary>
    /// 单个取值按"前缀换名"处理：<c>旧</c> → <c>新</c>；<c>旧_分支</c> → <c>新_分支</c>。
    /// 其它函数（含恰好以旧名开头的别的代号，如 <c>旧X_1</c>）不动。
    /// </summary>
    private static string RenameValue(string value, string oldIndicator, string newIndicator)
    {
        var trimmed = value.Trim();
        var oldPrefix = oldIndicator.Trim();
        if (oldPrefix.Length == 0)
        {
            return value;
        }

        if (string.Equals(trimmed, oldPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return newIndicator;
        }

        return trimmed.StartsWith($"{oldPrefix}_", StringComparison.OrdinalIgnoreCase)
            ? newIndicator + trimmed[oldPrefix.Length..]
            : value;
    }
}
