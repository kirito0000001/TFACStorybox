using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

/// <summary>一处文本标点问题。</summary>
/// <param name="RowIndex">0 起的行号（界面显示 +1）。</param>
/// <param name="Kinds">问题种类（可能一条里同时有几种）。</param>
/// <param name="Original">原文。</param>
/// <param name="Fixed">修正后的文本；没有确定修法时与 <paramref name="Original"/> 相同。</param>
internal sealed record StoryPunctuationIssue(
    int RowIndex,
    IReadOnlyList<string> Kinds,
    string Original,
    string Fixed)
{
    /// <summary>
    /// 能不能自动修正。数量不配对这类问题没有唯一修法，
    /// 只报出来让人自己看 —— 否则「一键修正」会假装修好。
    /// </summary>
    public bool CanFix => !string.Equals(Fixed, Original, StringComparison.Ordinal);

    public string DisplayText =>
        $"第 {RowIndex + 1} 句 · {string.Join("、", Kinds)}"
        + (CanFix ? string.Empty : "（需手动）")
        + $" · {Shorten(Original)}";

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
/// ① 引号方向反了 —— 同类引号按出现顺序应为「开、闭、开、闭…」，位置不对就是反了。
///    不是只看首尾，所以 <c>他说：“你好“。</c> 这种句内的反引号也能查出来；
/// ② 引号数量不配对 —— 开/闭数量是奇数。没有唯一修法，只报告，不自动改；
/// ③ 英文引号 —— 中文台词里出现 ASCII 的 " 或 '（单词里的撇号除外，见 FixAsciiQuotes）；
/// ④ 单个破折号 —— 用了 — 而不是 ——；
/// ⑤ 半角省略号 —— 用了 ... 而不是 ……。
/// </summary>
internal static class StoryPunctuationCheckService
{
    private static readonly (char Open, char Close)[] QuotePairs = new[]
    {
        ('“', '”'),
        ('‘', '’'),
        ('「', '」'),
        ('『', '』')
    };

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
            // 先把 ASCII 引号换成中文引号，再统一检查方向/配对 ——
            // 否则新换出来的引号不在检查范围内。
            var fixedText = FixAsciiQuotes(original, kinds);
            fixedText = FixQuotes(fixedText, kinds);
            fixedText = FixDashes(fixedText, kinds);
            fixedText = FixEllipsis(fixedText, kinds);
            fixedText = FixChineseHalfWidth(fixedText, kinds);

            // 注意：不改文本的「不配对」也要收进来（Fixed == Original，CanFix=false），
            // 不能再用「fixedText != original」把它们过滤掉。
            if (kinds.Count > 0)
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

    /// <summary>
    /// 方向与配对。
    ///
    /// 同类引号按出现顺序应当「开、闭、开、闭……」；不看首尾，
    /// 所以句内的反引号也能查出来。数量为奇数时不动 ——
    /// 可能是漏了一个，硬翻只会更乱，交给人工。
    /// </summary>
    private static string FixQuotes(string text, List<string> kinds)
    {
        var builder = new StringBuilder(text);
        foreach (var (open, close) in QuotePairs)
        {
            var positions = new List<int>();
            for (var index = 0; index < builder.Length; index++)
            {
                if (builder[index] == open || builder[index] == close)
                {
                    positions.Add(index);
                }
            }

            if (positions.Count == 0)
            {
                continue;
            }

            if (positions.Count % 2 != 0)
            {
                AddKind(kinds, "引号数量不配对");
                continue;
            }

            for (var index = 0; index < positions.Count; index++)
            {
                var expected = index % 2 == 0 ? open : close;
                var position = positions[index];
                if (builder[position] != expected)
                {
                    builder[position] = expected;
                    AddKind(kinds, "引号方向反了");
                }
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
        var changed = false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (ch == '"')
            {
                builder.Append(doubleOpen ? '“' : '”');
                doubleOpen = !doubleOpen;
                changed = true;
                continue;
            }

            if (ch == '\'')
            {
                // don't / O'Brien 里的撇号不是引号，别改成中文单引号。
                if (index > 0 && index + 1 < text.Length &&
                    IsAsciiLetter(text[index - 1]) && IsAsciiLetter(text[index + 1]))
                {
                    builder.Append(ch);
                    continue;
                }

                builder.Append(singleOpen ? '‘' : '’');
                singleOpen = !singleOpen;
                changed = true;
                continue;
            }

            builder.Append(ch);
        }

        if (changed)
        {
            AddKind(kinds, "用了英文引号");
        }

        return builder.ToString();
    }

    private static bool IsAsciiLetter(char ch)
        => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z');

    /// <summary>单个 — → ——（已经是成对的、或三个以上的都不动，避免越修越长）。</summary>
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

            var runLength = 1;
            while (index + runLength < text.Length && text[index + runLength] == '—')
            {
                runLength++;
            }

            if (runLength == 1)
            {
                builder.Append("——");
                changed = true;
            }
            else
            {
                builder.Append('—', runLength);
            }

            index += runLength - 1;
        }

        if (changed)
        {
            AddKind(kinds, "破折号只有一个");
        }

        return builder.ToString();
    }

    /// <summary>... / .. → ……（连续三个以上的中文句号也一并收掉）。</summary>
    private static string FixEllipsis(string text, List<string> kinds)
    {
        if (!text.Contains("..") && !text.Contains("。。。"))
        {
            return text;
        }

        var replaced = Regex.Replace(text, @"\.{2,}", "……");
        replaced = Regex.Replace(replaced, @"。{3,}", "……");
        if (string.Equals(replaced, text, StringComparison.Ordinal))
        {
            return text;
        }

        AddKind(kinds, "省略号用了半角");
        return replaced;
    }

    /// <summary>
    /// 中文里的英文标点 → 中文全角（2026-12-18）。
    ///
    /// <para>现在数据里大量台词用半角 <c>?</c>、<c>!</c>（中文游戏不该这样）。
    /// 只换**中文语境**里的：紧挨着中文、全角标点或成对引号；两边是英文/数字的不动
    /// （<c>12:30</c>、<c>1,000</c>、<c>good!</c>、<c>3.14</c> 之类不会被误伤）。
    /// 整行没有中文就直接跳过。</para>
    /// </summary>
    private static string FixChineseHalfWidth(string text, List<string> kinds)
    {
        if (!ContainsChinese(text))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            var replacement = ch switch
            {
                '?' => '？',
                '!' => '！',
                ',' => '，',
                ':' => '：',
                ';' => '；',
                '~' => '～',
                '(' => '（',
                ')' => '）',
                _ => ch
            };

            if (replacement == ch)
            {
                if (ch == '.' && IsChineseSentencePeriod(text, index))
                {
                    builder.Append('。');
                    AddKind(kinds, "半角句点");
                }
                else
                {
                    builder.Append(ch);
                }

                continue;
            }

            if (IsChineseNeighbor(text, index))
            {
                builder.Append(replacement);
                AddKind(kinds, HalfWidthKind(ch));
            }
            else
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static string HalfWidthKind(char ch) => ch switch
    {
        '?' => "半角问号",
        '!' => "半角感叹号",
        ',' => "半角逗号",
        ':' => "半角冒号",
        ';' => "半角分号",
        '~' => "半角波浪号",
        '(' or ')' => "半角括号",
        _ => "半角标点"
    };

    /// <summary>单个句点：前面是中文，后面是中文/空白/行尾 → 句号。数字小数点、英文缩写不动。</summary>
    private static bool IsChineseSentencePeriod(string text, int index)
    {
        if (index <= 0)
        {
            return false;
        }

        if ((index > 0 && text[index - 1] == '.') ||
            (index + 1 < text.Length && text[index + 1] == '.'))
        {
            return false;
        }

        if (!IsChineseContext(text[index - 1]))
        {
            return false;
        }

        if (index + 1 >= text.Length)
        {
            return true;
        }

        var right = text[index + 1];
        return IsChineseContext(right) || char.IsWhiteSpace(right);
    }

    /// <summary>紧挨着的字符（跳过同字符连写，如 <c>好～～</c> 里第二个波浪号）里有没有中文语境。</summary>
    private static bool IsChineseNeighbor(string text, int index)
    {
        var ch = text[index];
        var left = index - 1;
        while (left >= 0 && text[left] == ch)
        {
            left--;
        }

        var right = index + 1;
        while (right < text.Length && text[right] == ch)
        {
            right++;
        }

        return (left >= 0 && IsChineseContext(text[left]))
            || (right < text.Length && IsChineseContext(text[right]));
    }

    private static bool ContainsChinese(string text)
    {
        foreach (var ch in text)
        {
            if (IsChineseChar(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsChineseContext(char ch)
        => IsChineseChar(ch)
           || (ch >= '\u3000' && ch <= '\u303f')
           || (ch >= '\uff01' && ch <= '\uff60')
           || ch is '“' or '”' or '‘' or '’' or '…' or '—';

    private static bool IsChineseChar(char ch)
        => (ch >= '\u4e00' && ch <= '\u9fff') || (ch >= '\u3400' && ch <= '\u4dbf');
}
