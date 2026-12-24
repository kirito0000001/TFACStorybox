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
    /// <summary>
    /// 搜索。命中范围：**正文 + 说话人**。
    ///
    /// <para>
    /// 【为什么带上说话人】用户 2026-12-12：「搜索框也可以搜名字」——
    /// 想找"夏疏影都说了什么"时，只搜正文是搜不到这个人的。
    /// 说话人列显示中文名、表里存的是代号（`Xia`），所以两种写法都要认。
    /// </para>
    /// <para>
    /// 【命中位置】正文命中给正文里的下标（高亮用）；说话人命中给 <c>-1</c>，
    /// 表示"这一行是因为说话人对上的"——页面据此只列出来，不去加粗正文。
    /// 一句最多一条：正文命中了就不再拿说话人重复占一条。
    /// </para>
    /// </summary>
    /// <param name="speakerDisplayName">行 → 说话人显示名（中文名 / 旁白）；null = 只认原始值。</param>
    public static List<TextSearchHit> Search(
        IReadOnlyList<TextTableRow> rows,
        string query,
        TextSearchOptions options,
        Func<TextTableRow, string?>? speakerDisplayName = null)
    {
        return Search(rows, query, options, speakerDisplayName, out _);
    }

    /// <param name="truncated">
    /// 命中超过 <see cref="MaxSearchHits"/> 条时只返回前 2000 条，这个标志表示还有没列出来的
    ///（页面必须提示，不能把截断后的数量当全量）。
    /// </param>
    public static List<TextSearchHit> Search(
        IReadOnlyList<TextTableRow> rows,
        string query,
        TextSearchOptions options,
        Func<TextTableRow, string?>? speakerDisplayName,
        out bool truncated)
    {
        truncated = false;
        var hits = new List<TextSearchHit>();
        var keyword = query ?? string.Empty;
        if (keyword.Length == 0 || rows.Count == 0)
        {
            return hits;
        }

        Regex? regex = null;
        if (options.UseRegex)
        {
            try
            {
                regex = new Regex(
                    keyword,
                    options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase,
                    TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException)
            {
                // 正则写坏了当普通文本搜 —— 比"什么都不返回"更不容易让人以为表坏了。
                regex = null;
            }
        }

        var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        // 正文和说话人共用这一份口径：正则 / 整句 / 包含，三选一。
        bool TryMatch(string? candidate, out int matchIndex, out int matchLength)
        {
            matchIndex = -1;
            matchLength = 0;
            if (string.IsNullOrEmpty(candidate))
            {
                return false;
            }

            if (regex is not null)
            {
                // 匹配超时不在这里吞掉：逐行各等 200ms 会把界面晾在那里好几分钟，
                // 让 RegexMatchTimeoutException 抛给调用方，整次搜索立刻失败并提示。
                var match = regex.Match(candidate);

                if (!match.Success)
                {
                    return false;
                }

                matchIndex = match.Index;
                matchLength = Math.Max(1, match.Length);
                return true;
            }

            if (options.WholeCell)
            {
                if (!string.Equals(candidate, keyword, comparison))
                {
                    return false;
                }

                matchIndex = 0;
                matchLength = candidate.Length;
                return true;
            }

            matchIndex = candidate.IndexOf(keyword, comparison);
            if (matchIndex < 0)
            {
                return false;
            }

            matchLength = keyword.Length;
            return true;
        }

        foreach (var row in rows)
        {
            if (TryMatch(row.Text, out var matchIndex, out var matchLength))
            {
                if (hits.Count >= MaxSearchHits)
                {
                    truncated = true;
                    break;
                }

                hits.Add(new TextSearchHit(row, matchIndex, matchLength));
            }
            else if (TryMatch(row.Speaker, out _, out _) ||
                TryMatch(speakerDisplayName?.Invoke(row), out _, out _))
            {
                if (hits.Count >= MaxSearchHits)
                {
                    truncated = true;
                    break;
                }

                // 说话人命中：不在正文里，下标给 -1（页面不高亮正文）。
                hits.Add(new TextSearchHit(row, -1, 0));
            }
        }

        return hits;
    }
}
