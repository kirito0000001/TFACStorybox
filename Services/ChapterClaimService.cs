using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 章节认领（P7）：谁在改哪一章。
///
/// 【设计口径】这是「软锁」：记录写进 <c>Tools/claims.json</c>，随提交走。
/// 它拦不住离线的人，只负责把撞车提前暴露；真正兜底的是语义合并和 PR。
/// 服务器接入后，同一个接口换成实时查询，本地文件仍是离线兜底。
/// </summary>
internal sealed class ChapterClaimService
{
    public const string RelativePath = "Tools/claims.json";

    /// <summary>超过这个时间的认领视为过期（人可能已经忘了关）。</summary>
    public static readonly TimeSpan ClaimTtl = TimeSpan.FromHours(24);

    public string GetClaimsPath(string projectPath) =>
        Path.Combine(projectPath, "Tools", "claims.json");

    public IReadOnlyList<ChapterClaimEntry> ReadActive(string projectPath)
    {
        var file = ReadFile(projectPath);
        if (file is null)
        {
            return Array.Empty<ChapterClaimEntry>();
        }

        var threshold = DateTimeOffset.Now - ClaimTtl;
        var projectCode = TryReadProjectCode(projectPath);
        return file.Claims
            .Where(claim => claim.StartedAt >= threshold)
            .OrderBy(claim => claim.ChapterCode, new ChapterCodeTextComparer(projectCode))
            .ToList();
    }

    private static string? TryReadProjectCode(string projectPath)
    {
        try
        {
            return new ProjectWorkspaceService().ReadProjectInfo(projectPath).Code;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 认领一章。已被别人占着且没过期时返回 <see cref="ChapterClaimResult.Existing"/>；
    /// <paramref name="force"/> = true 时直接接管（界面会先让用户确认）。
    /// </summary>
    public ChapterClaimResult Claim(
        string projectPath,
        string chapterCode,
        string member,
        string? note,
        bool force)
    {
        chapterCode = chapterCode.Trim();
        member = member.Trim();
        if (chapterCode.Length == 0 || member.Length == 0)
        {
            throw new InvalidOperationException("章节代号和名字都要填。");
        }

        var file = ReadFile(projectPath) ?? new ChapterClaimFile();
        Prune(file);
        var existing = file.Claims.FirstOrDefault(claim =>
            string.Equals(claim.ChapterCode, chapterCode, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(claim.Member, member, StringComparison.OrdinalIgnoreCase));

        if (existing is not null && !force)
        {
            return new ChapterClaimResult(false, existing);
        }

        file.Claims.RemoveAll(claim =>
            string.Equals(claim.ChapterCode, chapterCode, StringComparison.OrdinalIgnoreCase));
        file.Claims.Add(new ChapterClaimEntry
        {
            ChapterCode = chapterCode,
            Member = member,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            StartedAt = DateTimeOffset.Now
        });
        WriteFile(projectPath, file);
        return new ChapterClaimResult(true, null);
    }

    /// <summary>项目英文代号改动后，把认领记录里的章节代号一起换成新代号（不新建文件）。</summary>
    public void RemapChapterCodes(string projectPath, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        if (chapterCodeMap.Count == 0)
        {
            return;
        }

        var file = ReadFile(projectPath);
        if (file is null)
        {
            return;
        }

        var changed = false;
        foreach (var claim in file.Claims)
        {
            if (!string.IsNullOrWhiteSpace(claim.ChapterCode) &&
                chapterCodeMap.TryGetValue(claim.ChapterCode, out var newCode) &&
                !string.Equals(claim.ChapterCode, newCode, StringComparison.Ordinal))
            {
                claim.ChapterCode = newCode;
                changed = true;
            }
        }

        if (changed)
        {
            WriteFile(projectPath, file);
        }
    }

    /// <summary>释放认领：只有本人能放，别人的认领不动。</summary>
    public bool Release(string projectPath, string chapterCode, string member)
    {
        var file = ReadFile(projectPath);
        if (file is null)
        {
            return false;
        }

        var removed = file.Claims.RemoveAll(claim =>
            string.Equals(claim.ChapterCode, chapterCode.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(claim.Member, member.Trim(), StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return false;
        }

        WriteFile(projectPath, file);
        return true;
    }

    private static void Prune(ChapterClaimFile file)
    {
        var threshold = DateTimeOffset.Now - ClaimTtl;
        file.Claims.RemoveAll(claim => claim.StartedAt < threshold);
    }

    private static ChapterClaimFile? ReadFile(string projectPath)
    {
        var path = Path.Combine(projectPath, "Tools", "claims.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ChapterClaimFile>(File.ReadAllText(path))
                ?? new ChapterClaimFile();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteFile(string projectPath, ChapterClaimFile file)
    {
        file.Version = ChapterClaimFile.CurrentVersion;
        file.UpdatedAt = DateTimeOffset.Now;
        AtomicFileWriter.WriteAllText(
            Path.Combine(projectPath, "Tools", "claims.json"),
            JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
    }
}
