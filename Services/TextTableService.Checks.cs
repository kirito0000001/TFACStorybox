using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

internal sealed partial class TextTableService
{
    /// <summary>超过多少字算"过长"（单行表格装不下）。</summary>
    public const int MaxTextLength = 120;

    /// <summary>
    /// 跑一遍纯文本检查，返回 `行键 → 问题`。重复句按全项目行集合统计。
    /// </summary>
    public static Dictionary<string, IReadOnlyList<TextIssue>> CheckAll(
        IReadOnlyList<TextTableRow> rows,
        int maxLength = MaxTextLength)
    {
        var issuesByKey = new Dictionary<string, IReadOnlyList<TextIssue>>(StringComparer.OrdinalIgnoreCase);
        if (rows.Count == 0)
        {
            return issuesByKey;
        }

        // 重复句：先去空白、去空串，再按内容分组数次数。
        var duplicateCounts = rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Text))
            .GroupBy(row => row.Text.Trim(), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var issues = CheckRow(row, duplicateCounts, maxLength);
            if (issues.Count > 0)
            {
                issuesByKey[row.Key] = issues;
            }
        }

        return issuesByKey;
    }

    private static List<TextIssue> CheckRow(
        TextTableRow row,
        IReadOnlyDictionary<string, int> duplicateCounts,
        int maxLength)
    {
        var issues = new List<TextIssue>();
        var text = row.Text;

        if (string.IsNullOrWhiteSpace(text))
        {
            issues.Add(new TextIssue(TextIssueKind.Empty, "空文本"));
            return issues;
        }

        if (text.Length > maxLength)
        {
            issues.Add(new TextIssue(TextIssueKind.TooLong, $"过长（{text.Length} 字）"));
        }

        if (!string.Equals(text, text.Trim(), StringComparison.Ordinal))
        {
            issues.Add(new TextIssue(TextIssueKind.OuterWhitespace, "首尾有空格"));
        }

        if (HasMixedPunctuation(text))
        {
            issues.Add(new TextIssue(TextIssueKind.MixedPunctuation, "全半角标点混用"));
        }

        if (CountChar(text, '{') != CountChar(text, '}'))
        {
            issues.Add(new TextIssue(TextIssueKind.UnbalancedBraces, "花括号不配对"));
        }

        if (duplicateCounts.TryGetValue(text.Trim(), out var count) && count > 1)
        {
            issues.Add(new TextIssue(TextIssueKind.Duplicate, $"重复（{count} 次）"));
        }

        return issues;
    }

    /// <summary>同一句里既有全角标点又有半角标点。</summary>
    private static bool HasMixedPunctuation(string text)
    {
        var hasFullWidth = false;
        var hasHalfWidth = false;

        foreach (var ch in text)
        {
            switch (ch)
            {
                case '，' or '。' or '！' or '？' or '；' or '：':
                    hasFullWidth = true;
                    break;
                case ',' or '.' or '!' or '?' or ';' or ':':
                    hasHalfWidth = true;
                    break;
            }

            if (hasFullWidth && hasHalfWidth)
            {
                return true;
            }
        }

        return false;
    }

    private static int CountChar(string text, char target)
    {
        var count = 0;
        foreach (var ch in text)
        {
            if (ch == target)
            {
                count++;
            }
        }

        return count;
    }
}
