using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// Issue 的本地配套：章节计数缓存、离线草稿。
///
/// 【为什么不把 Issue 存在本地】团队看的是平台上的 Issue（网页也能看）；
/// 本地只存两样机器相关的数据：章节角标要用的计数、断网时没发出去的草稿。
/// 两个文件都在 Tools/ 下、都进 .gitignore，不随项目走。
/// </summary>
internal sealed class IssueService
{
    public const string CacheRelativePath = "Tools/.issue-cache.json";
    public const string DraftRelativePath = "Tools/.issue-drafts.json";

    public string GetCachePath(string projectPath) =>
        Path.Combine(projectPath, "Tools", ".issue-cache.json");

    public string GetDraftPath(string projectPath) =>
        Path.Combine(projectPath, "Tools", ".issue-drafts.json");

    /// <summary>每次列完 Issue 更新一次章节计数（只算未关闭）。</summary>
    public void UpdateChapterCache(string projectPath, IReadOnlyList<IssueSummary> issues)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var issue in issues)
        {
            if (!string.Equals(issue.State, "open", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var chapterCode = issue.ChapterCode;
            if (string.IsNullOrWhiteSpace(chapterCode))
            {
                continue;
            }

            counts[chapterCode] = counts.TryGetValue(chapterCode, out var count)
                ? count + 1
                : 1;
        }

        var cache = new IssueChapterCache
        {
            UpdatedAt = DateTimeOffset.Now,
            OpenCounts = counts
        };
        AtomicFileWriter.WriteAllText(
            GetCachePath(projectPath),
            JsonSerializer.Serialize(cache));
    }

    /// <summary>章节卡角标用：这一章有多少未关闭 Issue（没有缓存就是 0）。</summary>
    public int GetOpenChapterCount(string projectPath, string chapterCode)
    {
        if (string.IsNullOrWhiteSpace(chapterCode))
        {
            return 0;
        }

        var cache = ReadCache(projectPath);
        return cache is not null && cache.OpenCounts.TryGetValue(chapterCode, out var count)
            ? count
            : 0;
    }

    /// <summary>角标文案；没有未关闭 Issue 返回 null（卡片那边就不用拼尾巴）。</summary>
    public string? GetChapterBadgeText(string projectPath, string chapterCode)
    {
        var count = GetOpenChapterCount(projectPath, chapterCode);
        return count <= 0 ? null : $"未关闭 Issue {count}";
    }

    // ============================== 离线草稿 ==============================

    public IReadOnlyList<IssueDraft> ReadDrafts(string projectPath)
    {
        var path = GetDraftPath(projectPath);
        if (!File.Exists(path))
        {
            return Array.Empty<IssueDraft>();
        }

        try
        {
            var file = JsonSerializer.Deserialize<IssueDraftFile>(File.ReadAllText(path));
            return file?.Drafts ?? Array.Empty<IssueDraft>();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return Array.Empty<IssueDraft>();
        }
    }

    /// <summary>存草稿：最多留 20 条，避免断网久了越攒越多。</summary>
    public void SaveDraft(string projectPath, IssueDraft draft)
    {
        var drafts = ReadDrafts(projectPath).ToList();
        drafts.Add(draft);
        while (drafts.Count > 20)
        {
            drafts.RemoveAt(0);
        }

        WriteDrafts(projectPath, drafts);
    }

    public void RemoveDraft(string projectPath, IssueDraft draft)
    {
        var drafts = ReadDrafts(projectPath).ToList();
        var index = drafts.FindIndex(item =>
            item.CreatedAt == draft.CreatedAt
            && string.Equals(item.Title, draft.Title, StringComparison.Ordinal));
        if (index >= 0)
        {
            drafts.RemoveAt(index);
            WriteDrafts(projectPath, drafts);
        }
    }

    private void WriteDrafts(string projectPath, List<IssueDraft> drafts)
    {
        AtomicFileWriter.WriteAllText(
            GetDraftPath(projectPath),
            JsonSerializer.Serialize(new IssueDraftFile { Drafts = drafts }));
    }

    private static IssueChapterCache? ReadCache(string projectPath)
    {
        var path = Path.Combine(projectPath, "Tools", ".issue-cache.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<IssueChapterCache>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
