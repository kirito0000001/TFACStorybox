using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace GalExcleTools.Services;

/// <summary>一处文本标点问题。</summary>
/// <param name="RowIndex">0 起的行号（界面显示 +1）。</param>
/// <param name="Kinds">问题种类（可能一条里同时有几种）。</param>
/// <param name="Original">原文。</param>
/// <param name="Fixed">修正后的文本。</param>
internal sealed record StoryPunctuationIssue(
    int RowIndex,
    IReadOnlyList<string> Kinds,
    string Original,
    string Fixed)
{
    public string DisplayText =>
        $"第 {RowIndex + 1} 行 · {string.Join("、", Kinds)} · {Shorten(Original)}";

    private static string Shorten(string text)
        => text.Length <= 28 ? text : text[..28] + "…";
}

/// <summary>
/// 剧情文本的标点体检。
///
/// 起因：从日文原文翻译过来的台词里，引号方向经常被写反 ——
/// 例如 <c>’…‘</c>（右单引号开头、左单引号结尾）。在编辑器里这两种引号又小又对称，
/// 肉眼几乎看不出来，直到游戏里渲染才发现是反的（2026-11-10 用户报的）。
///
/// 所以这里做**字符级检查**，不依赖字体：字体只能让它更容易看见，改不了它错。
///
/// 目前查五类：
/// ① 引号方向反了 —— 句首先是右引号，或句尾是左引号；
/// ② 引号数量不配对 —— 开/闭数量不等；
/// ③ 英文引号 —— 中文台词里出现 ASCII 的 " 或 '；
/// ④ 单个破折号 —— 用了 — 而不是 ——；
/// ⑤ 半角省略号 —— 用了 ... 而不是 ……。
/// </summary>
internal static class StoryPunctuationCheckService
{
    private const string OpeningQuotes = "“‘「『";
    private const string ClosingQuotes = "”’」』";

    public static List<StoryPunctuationIssue> Scan(IReadOnlyList<string> texts)
    {
        var issues = new List<StoryPunctuationIssue>();
        for (var index = 0; index < texts.Count; index++)
        {
            var original = texts[index] ?? string.Empty;
            if (string.IsNullOrWhiteSpace(original))
            {
                continue;
            }

            var kinds = new List<string>();
            var fixedText = FixQuotes(original, kinds);
            fixedText = FixAsciiQuotes(fixedText, kinds);
            fixedText = FixDashes(fixedText, kinds);
            fixedText = FixEllipsis(fixedText, kinds);

            if (kinds.Count > 0 && !string.Equals(fixedText, original, StringComparison.Ordinal))
            {
                issues.Add(new StoryPunctuationIssue(index, kinds, original, fixedText));
            }
        }

        return issues;
    }

    /// <summary>同类问题只记一次（一行里首尾都反，不该显示两遍）。</summary>
    private static void AddKind(List<string> kinds, string kind)
    {
        if (!kinds.Contains(kind))
        {
            kinds.Add(kind);
        }
    }

    /// <summary>方向与配对。</summary>
    private static string FixQuotes(string text, List<string> kinds)
    {
        var builder = new StringBuilder(text);

        // ① 方向：首字符是"右引号"就换成对应的"左引号"；末字符同理反过来。
        if (builder.Length > 0)
        {
            var first = builder[0];
            var firstIndex = ClosingQuotes.IndexOf(first);
            if (firstIndex >= 0)
            {
                builder[0] = OpeningQuotes[firstIndex];
                AddKind(kinds, "引号方向反了");
            }

            var last = builder[^1];
            var lastIndex = OpeningQuotes.IndexOf(last);
            if (lastIndex >= 0)
            {
                builder[^1] = ClosingQuotes[lastIndex];
                AddKind(kinds, "引号方向反了");
            }
        }

        // ② 配对：分别数双引号和单引号。
        foreach (var (open, close) in new[] { ('“', '”'), ('‘', '’'), ('「', '」'), ('『', '』') })
        {
            var openCount = builder.ToString().Count(c => c == open);
            var closeCount = builder.ToString().Count(c => c == close);
            if (openCount != closeCount)
            {
                AddKind(kinds, "引号数量不配对");
            }
        }

        return builder.ToString();
    }

    /// <summary>英文引号 → 中文引号（按出现顺序交替开/闭）。</summary>
    private static string FixAsciiQuotes(string text, List<string> kinds)
    {
        if (!text.Contains('"') && !text.Contains('\''))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var doubleOpen = true;
        var singleOpen = true;
        foreach (var ch in text)
        {
            if (ch == '"')
            {
                builder.Append(doubleOpen ? '“' : '”');
                doubleOpen = !doubleOpen;
                continue;
            }

            if (ch == '\'')
            {
                builder.Append(singleOpen ? '‘' : '’');
                singleOpen = !singleOpen;
                continue;
            }

            builder.Append(ch);
        }

        kinds.Add("用了英文引号");
        return builder.ToString();
    }

    /// <summary>单个 — → ——（连着两个的不动）。</summary>
    private static string FixDashes(string text, List<string> kinds)
    {
        if (!text.Contains('—'))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var changed = false;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '—')
            {
                builder.Append(text[index]);
                continue;
            }

            // 已经在成对里的：原样搬两个，跳过。
            if (index + 1 < text.Length && text[index + 1] == '—')
            {
                builder.Append("——");
                index++;
                continue;
            }

            builder.Append("——");
            changed = true;
        }

        if (changed)
        {
            kinds.Add("破折号只有一个");
        }

        return builder.ToString();
    }

    /// <summary>... → ……</summary>
    private static string FixEllipsis(string text, List<string> kinds)
    {
        if (!text.Contains(".."))
        {
            return text;
        }

        var replaced = text.Replace("...", "……").Replace("。。。", "……");
        if (string.Equals(replaced, text, StringComparison.Ordinal))
        {
            return text;
        }

        kinds.Add("省略号用了半角");
        return replaced;
    }
}
