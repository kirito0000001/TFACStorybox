using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

/// <summary>解析后的章节代号。</summary>
internal readonly record struct ChapterCodeParts(
    bool HasProjectCodePrefix,
    string TypeLetter,
    string Sequence,
    int Major,
    int? Minor,
    string? CustomCode);

/// <summary>
/// 章节代号规则（用户 2026-12-23）：
/// <list type="bullet">
/// <item>项目代号前缀可开关，默认加；</item>
/// <item>类型字母：主线 M、间章 I、养成 S、活动关 A、世界对话 W、Minecraft MC；</item>
/// <item>主线顺序号只能是整数，非主线只能是 <c>主线号.序号</c> 的小数（最多一个点），
///       并且非主线的小数前半必须是已有主线章节的顺序号；</item>
/// <item>顺序号全局不重复；</item>
/// <item>自定义代号可选：英文开头，后面只能英文和数字。</item>
/// </list>
/// </summary>
internal static class ChapterCodeService
{
    public const string DefaultNewChapterName = "《在此处更改章节名》";

    private static readonly Regex IntegerPattern = new(@"^[0-9]+$", RegexOptions.CultureInvariant);
    private static readonly Regex DecimalPattern = new(@"^(?<major>[0-9]+)\.(?<minor>[0-9]+)$", RegexOptions.CultureInvariant);
    private static readonly Regex CustomCodePattern = new(@"^[A-Za-z][A-Za-z0-9]*$", RegexOptions.CultureInvariant);
    private static readonly (string Letter, string ChapterType)[] TypeLetterBindings =
    [
        ("MC", ChapterKind.Minecraft),
        ("M", ChapterKind.MainThread),
        ("I", ChapterKind.Interlude),
        ("S", ChapterKind.Simulation),
        ("A", ChapterKind.EventActivity),
        ("W", ChapterKind.WorldDialog)
    ];

    public static bool IsMainlineType(string chapterType)
    {
        return string.Equals(chapterType, ChapterKind.MainThread, StringComparison.OrdinalIgnoreCase);
    }

    public static string GetTypeLetter(string chapterType)
    {
        if (string.Equals(chapterType, ChapterKind.Interlude, StringComparison.OrdinalIgnoreCase))
        {
            return "I";
        }

        if (string.Equals(chapterType, ChapterKind.Simulation, StringComparison.OrdinalIgnoreCase))
        {
            return "S";
        }

        if (string.Equals(chapterType, ChapterKind.EventActivity, StringComparison.OrdinalIgnoreCase))
        {
            return "A";
        }

        if (string.Equals(chapterType, ChapterKind.WorldDialog, StringComparison.OrdinalIgnoreCase))
        {
            return "W";
        }

        if (string.Equals(chapterType, ChapterKind.Minecraft, StringComparison.OrdinalIgnoreCase))
        {
            return "MC";
        }

        return "M";
    }

    public static bool IsValidCustomCode(string? customCode)
    {
        return !string.IsNullOrEmpty(customCode) && CustomCodePattern.IsMatch(customCode);
    }

    public static bool TryParseSequence(
        string chapterType,
        string? sequence,
        out int major,
        out int? minor)
    {
        major = 0;
        minor = null;
        if (string.IsNullOrEmpty(sequence))
        {
            return false;
        }

        if (IsMainlineType(chapterType))
        {
            return IntegerPattern.IsMatch(sequence)
                && int.TryParse(sequence, NumberStyles.None, CultureInfo.InvariantCulture, out major);
        }

        var match = DecimalPattern.Match(sequence);
        if (!match.Success ||
            !int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out major) ||
            !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedMinor))
        {
            major = 0;
            return false;
        }

        minor = parsedMinor;
        return true;
    }

    public static string FormatSequence(int major, int? minor)
    {
        return minor.HasValue
            ? $"{major.ToString(CultureInfo.InvariantCulture)}.{minor.Value.ToString(CultureInfo.InvariantCulture)}"
            : major.ToString(CultureInfo.InvariantCulture);
    }

    public static bool TryParse(ChapterInfo chapter, string? projectCode, out ChapterCodeParts parts)
    {
        return TryParse(chapter.Code, chapter.Type, projectCode, out parts);
    }

    public static bool TryParse(
        string? code,
        string chapterType,
        string? projectCode,
        out ChapterCodeParts parts)
    {
        parts = default;
        var trimmedCode = code?.Trim();
        if (string.IsNullOrEmpty(trimmedCode))
        {
            return false;
        }

        var typeLetter = GetTypeLetter(chapterType);
        var trimmedProjectCode = projectCode?.Trim();
        if (!string.IsNullOrEmpty(trimmedProjectCode) &&
            trimmedCode.StartsWith($"{trimmedProjectCode}-", StringComparison.OrdinalIgnoreCase))
        {
            var withoutPrefix = trimmedCode[(trimmedProjectCode.Length + 1)..];
            if (TryParseBody(withoutPrefix, chapterType, typeLetter, out parts))
            {
                parts = parts with { HasProjectCodePrefix = true };
                return true;
            }
        }

        return TryParseBody(trimmedCode, chapterType, typeLetter, out parts);
    }

    private static bool TryParseBody(
        string body,
        string chapterType,
        string typeLetter,
        out ChapterCodeParts parts)
    {
        parts = default;
        if (!body.StartsWith(typeLetter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remainder = body[typeLetter.Length..];
        var separatorIndex = remainder.IndexOf('-');
        string sequenceText;
        string? customCode = null;
        if (separatorIndex >= 0)
        {
            sequenceText = remainder[..separatorIndex];
            customCode = remainder[(separatorIndex + 1)..];
            if (!IsValidCustomCode(customCode))
            {
                return false;
            }
        }
        else
        {
            sequenceText = remainder;
        }

        if (!TryParseSequence(chapterType, sequenceText, out var major, out var minor))
        {
            return false;
        }

        parts = new ChapterCodeParts(
            HasProjectCodePrefix: false,
            TypeLetter: typeLetter,
            Sequence: sequenceText,
            Major: major,
            Minor: minor,
            CustomCode: customCode);
        return true;
    }

    /// <summary>拼代号并校验格式（不查已有章节的唯一性/主线锚点）。</summary>
    public static bool TryBuildCode(
        string? projectCode,
        string chapterType,
        string? sequence,
        bool useProjectCodePrefix,
        string? customCode,
        out string code,
        out string? error)
    {
        code = string.Empty;
        error = null;
        var sequenceText = sequence?.Trim() ?? string.Empty;
        if (!TryParseSequence(chapterType, sequenceText, out _, out _))
        {
            error = IsMainlineType(chapterType)
                ? "主线章节的顺序号只能是整数。"
                : "非主线章节的顺序号必须写成“主线号.序号”的小数（如 4.5），最多一个小数点。";
            return false;
        }

        var customText = string.IsNullOrWhiteSpace(customCode) ? null : customCode.Trim();
        if (customText is not null && !IsValidCustomCode(customText))
        {
            error = "自定义代号必须以英文字母开头，后面只能包含英文字母或数字。";
            return false;
        }

        var prefix = string.Empty;
        if (useProjectCodePrefix)
        {
            var projectCodeText = projectCode?.Trim() ?? string.Empty;
            if (projectCodeText.Length == 0)
            {
                error = "当前项目没有英文代号，不能加项目代号前缀。";
                return false;
            }

            prefix = $"{projectCodeText}-";
        }

        code = $"{prefix}{GetTypeLetter(chapterType)}{sequenceText}{(customText is null ? string.Empty : $"-{customText}")}";
        return true;
    }

    /// <summary>
    /// 校验代号格式、顺序号唯一性、代号唯一性和非主线的主线锚点。
    /// 返回 null 表示通过；<paramref name="excludeChapter"/> 是正在编辑的旧章节。
    /// </summary>
    public static string? ValidateFinalCode(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        ChapterInfo? excludeChapter,
        string chapterType,
        string code)
    {
        if (!TryParse(code, chapterType, project.Code, out var parts))
        {
            return IsMainlineType(chapterType)
                ? "主线代号格式不对：应为 [项目代号-]M+整数[-自定义代号]。"
                : "非主线代号格式不对：应为 [项目代号-]类型字母+主线号.序号[-自定义代号]。";
        }

        var mainlineMajors = new HashSet<int>();
        var nonMainOthers = new List<(ChapterInfo Chapter, ChapterCodeParts Parts)>();
        foreach (var other in chapters)
        {
            if (excludeChapter is not null && IsSameChapter(other, excludeChapter))
            {
                continue;
            }

            if (TryParse(other, project.Code, out var otherParts))
            {
                if (string.Equals(other.Code, code, StringComparison.OrdinalIgnoreCase))
                {
                    return $"章节代号已存在：{code}";
                }

                if (otherParts.Major == parts.Major && otherParts.Minor == parts.Minor)
                {
                    return $"顺序号 {parts.Sequence} 已被章节「{other.Name}」占用。";
                }

                if (IsMainlineType(other.Type) && otherParts.Minor is null)
                {
                    mainlineMajors.Add(otherParts.Major);
                }
                else if (otherParts.Minor.HasValue)
                {
                    nonMainOthers.Add((other, otherParts));
                }
            }
        }

        if (parts.Minor.HasValue)
        {
            if (!mainlineMajors.Contains(parts.Major))
            {
                return $"非主线顺序号必须挂在已有主线章节之后：当前没有顺序号为 {parts.Major} 的主线章节。";
            }
        }
        else
        {
            mainlineMajors.Add(parts.Major);
        }

        // 改主线章节的类型 / 顺序号时，不能让已有非主线章节失去它的主线锚点。
        foreach (var (chapter, otherParts) in nonMainOthers)
        {
            if (!mainlineMajors.Contains(otherParts.Major))
            {
                return $"修改后非主线章节「{chapter.Name}」的顺序号 {otherParts.Sequence} 将没有对应的主线章节，不能这样改。";
            }
        }

        return null;
    }

    public static string? ValidateDraft(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        ChapterInfo? excludeChapter,
        string chapterType,
        string? sequence,
        bool useProjectCodePrefix,
        string? customCode,
        out string? code)
    {
        code = null;
        if (!TryBuildCode(project.Code, chapterType, sequence, useProjectCodePrefix, customCode, out var builtCode, out var error))
        {
            return error;
        }

        var finalError = ValidateFinalCode(project, chapters, excludeChapter, chapterType, builtCode);
        if (finalError is not null)
        {
            return finalError;
        }

        code = builtCode;
        return null;
    }

    /// <summary>
    /// 自动顺序号：主线取最大主线整数 +1；非主线有同类型时取该类型最大顺序号的
    /// 小数末位 +1（4.5 → 4.6、5.15 → 5.16、4.9 → 4.10），没有同类型时取最新主线号 + .5；
    /// 撞到已被占用的顺序号就继续往后找空号。没有可用主线时返回 null。
    /// </summary>
    public static string? GetNextAutoSequence(
        ProjectInfo project,
        string chapterType,
        IReadOnlyList<ChapterInfo> chapters,
        ChapterInfo? excludeChapter)
    {
        var others = new List<(ChapterInfo Chapter, ChapterCodeParts Parts)>();
        var usedSequences = new HashSet<(int Major, int? Minor)>();
        var mainlineMajors = new HashSet<int>();
        foreach (var chapter in chapters)
        {
            if (excludeChapter is not null && IsSameChapter(chapter, excludeChapter))
            {
                continue;
            }

            if (!TryParse(chapter, project.Code, out var parts))
            {
                continue;
            }

            others.Add((chapter, parts));
            usedSequences.Add((parts.Major, parts.Minor));
            if (IsMainlineType(chapter.Type) && parts.Minor is null)
            {
                mainlineMajors.Add(parts.Major);
            }
        }

        if (IsMainlineType(chapterType))
        {
            var maxMajor = others
                .Where(item => IsMainlineType(item.Chapter.Type) && item.Parts.Minor is null)
                .Select(item => item.Parts.Major)
                .DefaultIfEmpty(0)
                .Max();
            var nextMajor = maxMajor + 1;
            while (usedSequences.Contains((nextMajor, null)))
            {
                nextMajor++;
            }

            return FormatSequence(nextMajor, null);
        }

        if (mainlineMajors.Count == 0)
        {
            return null;
        }

        var sameType = others
            .Where(item => string.Equals(item.Chapter.Type, chapterType, StringComparison.OrdinalIgnoreCase) &&
                item.Parts.Minor.HasValue)
            .OrderBy(item => item.Parts.Major)
            .ThenBy(item => item.Parts.Minor)
            .ToList();
        var latestMainlineMajor = mainlineMajors.Max();
        int major;
        int minor;
        if (sameType.Count > 0)
        {
            var sameTypeMax = sameType[^1];
            if (mainlineMajors.Contains(sameTypeMax.Parts.Major))
            {
                major = sameTypeMax.Parts.Major;
                minor = sameTypeMax.Parts.Minor!.Value + 1;
            }
            else
            {
                major = latestMainlineMajor;
                minor = 5;
            }
        }
        else
        {
            major = latestMainlineMajor;
            minor = 5;
        }

        while (usedSequences.Contains((major, minor)))
        {
            minor++;
        }

        return FormatSequence(major, minor);
    }

    /// <summary>
    /// 版本号式排序：主线整数 [4]，非主线 [4,5]/[4,10] 按段比较，
    /// 所以 4 &lt; 4.5 &lt; 4.9 &lt; 4.10 &lt; 5。
    /// </summary>
    public static int Compare(ChapterInfo left, ChapterInfo right, string? projectCode)
    {
        if (TryParse(left, projectCode, out var leftParts) &&
            TryParse(right, projectCode, out var rightParts))
        {
            var majorCompare = leftParts.Major.CompareTo(rightParts.Major);
            if (majorCompare != 0)
            {
                return majorCompare;
            }

            var leftMinor = leftParts.Minor ?? -1;
            var rightMinor = rightParts.Minor ?? -1;
            var minorCompare = leftMinor.CompareTo(rightMinor);
            if (minorCompare != 0)
            {
                return minorCompare;
            }
        }

        return string.Compare(left.Code, right.Code, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>章节短码：去掉项目代号前缀后的完整章节代号；无前缀时原样返回。</summary>
    public static string GetShortCode(ChapterInfo chapter, string? projectCode)
    {
        return GetShortCode(chapter.Code, projectCode);
    }

    public static string GetShortCode(string chapterCode, string? projectCode)
    {
        var projectCodeText = projectCode?.Trim();
        if (!string.IsNullOrEmpty(projectCodeText) &&
            chapterCode.StartsWith($"{projectCodeText}-", StringComparison.OrdinalIgnoreCase))
        {
            return chapterCode[(projectCodeText.Length + 1)..];
        }

        return chapterCode;
    }

    /// <summary>
    /// 函数名里用的章节短码：在 <see cref="GetShortCode(ChapterInfo,string?)"/> 基础上把
    /// 小数点和自定义分隔符换成下划线，避免函数名里出现点 / 连字符。
    /// 例：<c>WHK-I4.5-CustomTest → I4_5_CustomTest</c>。
    /// </summary>
    public static string GetFunctionShortCode(ChapterInfo chapter, string? projectCode)
    {
        return GetFunctionShortCode(chapter.Code, projectCode);
    }

    public static string GetFunctionShortCode(string chapterCode, string? projectCode)
    {
        var shortCode = GetShortCode(chapterCode, projectCode);
        return new string(shortCode
            .Select(character => character is >= 'A' and <= 'Z' ||
                                 character is >= 'a' and <= 'z' ||
                                 character is >= '0' and <= '9' ||
                                 character == '_'
                ? character
                : '_')
            .ToArray());
    }

    /// <summary>按新顺序号比较两个章节代号字符串（没有类型上下文时按代号开头推断类型）。</summary>
    public static int CompareCodes(string left, string right, string? projectCode)
    {
        if (TryParseCode(left, projectCode, out var leftParts) &&
            TryParseCode(right, projectCode, out var rightParts))
        {
            var majorCompare = leftParts.Major.CompareTo(rightParts.Major);
            if (majorCompare != 0)
            {
                return majorCompare;
            }

            var minorCompare = (leftParts.Minor ?? -1).CompareTo(rightParts.Minor ?? -1);
            if (minorCompare != 0)
            {
                return minorCompare;
            }
        }

        return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 单值排序键：主序号、次序号、代号。可直接给 LINQ <c>ThenBy</c> 用 ——
    /// 每行的项目代号不同时，不需要把项目代号硬塞进比较器构造参数。
    /// </summary>
    public static (int Major, int Minor, string Code) GetSortKey(string chapterCode, string? projectCode)
    {
        if (TryParseCode(chapterCode, projectCode, out var parts))
        {
            return (parts.Major, parts.Minor ?? -1, chapterCode);
        }

        return (int.MaxValue, int.MaxValue, chapterCode);
    }

    public static (int Major, int Minor, string Code) GetSortKey(ChapterInfo chapter, string? projectCode)
    {
        return GetSortKey(chapter.Code, projectCode);
    }

    private static bool TryParseCode(string? code, string? projectCode, out ChapterCodeParts parts)
    {
        parts = default;
        var text = code?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return false;
        }

        var projectCodeText = projectCode?.Trim();
        if (!string.IsNullOrEmpty(projectCodeText) &&
            text.StartsWith($"{projectCodeText}-", StringComparison.OrdinalIgnoreCase))
        {
            var withoutPrefix = text[(projectCodeText.Length + 1)..];
            if (TryParseCodeByType(withoutPrefix, out parts))
            {
                return true;
            }
        }

        return TryParseCodeByType(text, out parts);
    }

    private static bool TryParseCodeByType(string code, out ChapterCodeParts parts)
    {
        parts = default;
        foreach (var (letter, chapterType) in TypeLetterBindings)
        {
            if (TryParseBody(code, chapterType, letter, out parts))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>项目英文代号变更时，只替换原本带旧前缀的代号；不带前缀的不动。</summary>
    public static string ReplaceProjectPrefix(string chapterCode, string? oldProjectCode, string? newProjectCode)
    {
        var oldCode = oldProjectCode?.Trim();
        if (string.IsNullOrEmpty(oldCode) ||
            !chapterCode.StartsWith($"{oldCode}-", StringComparison.OrdinalIgnoreCase))
        {
            return chapterCode;
        }

        var newCode = newProjectCode?.Trim() ?? string.Empty;
        return $"{newCode}-{chapterCode[(oldCode.Length + 1)..]}";
    }

    private static bool IsSameChapter(ChapterInfo left, ChapterInfo right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(left.Path) &&
            !string.IsNullOrWhiteSpace(right.Path) &&
            FileSystemUtility.PathsEqual(left.Path, right.Path))
        {
            return true;
        }

        return string.Equals(left.Code, right.Code, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>章节列表统一排序器：按新代号里的顺序号（版本号式分段）升序。</summary>
internal sealed class ChapterCodeComparer : IComparer<ChapterInfo>
{
    private readonly string? _projectCode;

    public ChapterCodeComparer(string? projectCode)
    {
        _projectCode = projectCode;
    }

    public int Compare(ChapterInfo? x, ChapterInfo? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        return ChapterCodeService.Compare(x, y, _projectCode);
    }
}

/// <summary>只有章节代号字符串时的顺序比较器（TODO 落盘、认领列表/报告排序用）。</summary>
internal sealed class ChapterCodeTextComparer : IComparer<string>
{
    private readonly string? _projectCode;

    public ChapterCodeTextComparer(string? projectCode)
    {
        _projectCode = projectCode;
    }

    public int Compare(string? x, string? y)
    {
        return ChapterCodeService.CompareCodes(x ?? string.Empty, y ?? string.Empty, _projectCode);
    }
}
