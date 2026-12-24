using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

internal sealed partial class TextTableService
{
    // ---------------- 检查器 ----------------

    /// <summary>超过多少字算"过长"（一行文本框装不下，UI 会溢出）。</summary>
    public const int MaxTextLength = 120;

    /// <summary>
    /// 跑一遍检查，返回 `行键 → 问题`。
    ///
    /// <para>
    /// 【为什么全项目跑】重复句只有在整个项目范围内看才有意义（同一句在 M1 和 M5 各一份，
    /// 只看当前章永远发现不了）。成本也不高：3850 行纯字符串操作，几十毫秒。
    /// </para>
    /// <para>
    /// 【为什么不做"说话人不存在"】那要解析角色表 + 说话人归一化，
    /// 依赖比这几个纯文本检查重得多；等这套用顺了再加，别一上来就牵扯三个服务。
    /// </para>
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
        var text = row.Text ?? string.Empty;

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

    /// <summary>同一句里既有全角标点又有半角标点。中文正文里半角逗号是最扎眼的排版问题。</summary>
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
