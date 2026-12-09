using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>Issue 列表里的一条。</summary>
internal sealed record IssueSummary(
    int Number,
    string Title,
    string State,
    string Author,
    string Body,
    string WebUrl,
    DateTimeOffset? CreatedAt)
{
    public string StateText => State?.ToLowerInvariant() switch
    {
        "open" => "待处理",
        "closed" => "已关闭",
        "progressing" => "处理中",
        _ => State ?? string.Empty
    };

    /// <summary>从正文里的隐藏标记读出章节代号（不是本章的 Issue 返回空）。</summary>
    public string ChapterCode => IssueChapterMarker.TryParse(Body) ?? string.Empty;
}

/// <summary>
/// 章节标记：<c>&lt;!--tfac:chapter=WHK-M3-00--&gt;</c>。
///
/// 【为什么藏在 HTML 注释里】Gitee 网页会把它渲染成不可见内容，
/// 但接口能原样读回来；这样「这条 Issue 属于哪一章」跟着 Issue 走，
/// 不依赖本机数据库，换机器/换人看都能对得上。
/// </summary>
internal static class IssueChapterMarker
{
    private const string Prefix = "<!--tfac:chapter=";
    private const string Suffix = "-->";

    public static string Append(string? body, string? chapterCode)
    {
        var text = body ?? string.Empty;
        if (string.IsNullOrWhiteSpace(chapterCode))
        {
            return text;
        }

        return text.TrimEnd()
            + Environment.NewLine + Environment.NewLine
            + Prefix + chapterCode.Trim() + Suffix;
    }

    public static string? TryParse(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return null;
        }

        var start = body.LastIndexOf(Prefix, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return null;
        }

        var valueStart = start + Prefix.Length;
        var end = body.IndexOf(Suffix, valueStart, StringComparison.Ordinal);
        if (end <= valueStart)
        {
            return null;
        }

        return body[valueStart..end].Trim();
    }
}

internal sealed record IssueCreateResult(int Number, string WebUrl);

/// <summary>离线草稿：联网失败时先留在本机，下次重试。</summary>
internal sealed class IssueDraft
{
    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    public string ChapterCode { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class IssueDraftFile
{
    public List<IssueDraft> Drafts { get; set; } = [];
}

/// <summary>章节 → 未关闭 Issue 数的缓存（机器本地，供章节卡角标读）。</summary>
internal sealed class IssueChapterCache
{
    public DateTimeOffset UpdatedAt { get; set; }

    public Dictionary<string, int> OpenCounts { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}
