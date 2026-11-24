using System;
using System.Collections.Generic;

namespace GalExcleTools.Services;

/// <summary>
/// 一处命中：第几句、第几小节、原文、命中位置。
/// <see cref="MatchIndex"/> / <see cref="MatchLength"/> 是给列表截取片段用的（原文里的下标）。
/// </summary>
internal sealed record StoryTextSearchHit(int RowIndex, int Section, string Text, int MatchIndex, int MatchLength);

/// <summary>
/// 章节内文本查找（剧情编辑器 Ctrl+F）。
///
/// 【为什么是"按句"】编辑器的所有跳转都按句子定位（行号 / 小节 / 备注跳转），
/// 所以查找到最后自然落到"第 N 句"，复用 <c>NavigateToStoryRow</c> 就行 ——
/// 不需要另造一套"高亮到字符"的定位，那套还得处理滚动、重绘、焦点，收益却只有一个字。
///
/// 【口径】
/// - 不区分大小写（中文本来没有大小写，主要是照顾英文名、标点混排）；
/// - 一句最多算一处（同一句里同一个词出现几次都只列一次），最多列 <see cref="MaxHitCount"/> 处；
/// - 只搜**剧情文本**（Tesxt）。说话人 / 函数 / 素材号各有各的跳转和显示，混进来只会让结果变吵。
/// </summary>
internal static class StoryTextSearchService
{
    public const int MaxHitCount = 200;

    public static List<StoryTextSearchHit> Search(
        IReadOnlyList<StoryRow> rows,
        IReadOnlyDictionary<string, int> rowSections,
        string query,
        int? onlySection = null)
    {
        var results = new List<StoryTextSearchHit>();
        var keyword = query.Trim();
        if (keyword.Length == 0 || rows.Count == 0)
        {
            return results;
        }

        for (var index = 0; index < rows.Count; index++)
        {
            var section = GetSectionAtRowIndex(rows, rowSections, index);
            if (onlySection is int targetSection && section != targetSection)
            {
                continue;
            }

            var text = rows[index].Get("Tesxt");
            var matchIndex = text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
            if (matchIndex < 0)
            {
                continue;
            }

            results.Add(new StoryTextSearchHit(index, section, text, matchIndex, keyword.Length));
            if (results.Count >= MaxHitCount)
            {
                break;
            }
        }

        return results;
    }

    private static int GetSectionAtRowIndex(
        IReadOnlyList<StoryRow> rows,
        IReadOnlyDictionary<string, int> rowSections,
        int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= rows.Count)
        {
            return 1;
        }

        var rowName = rows[rowIndex].Get("Name");
        return rowSections.TryGetValue(rowName, out var section) ? Math.Max(1, section) : 1;
    }
}
