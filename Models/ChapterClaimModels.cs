using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 一条章节认领：谁在改哪一章、什么时候开始。
///
/// 【为什么放仓库里】认领要跟着提交走：别人拉一次代码就知道这一章有人在做，
/// 不需要额外服务。代价是有延迟（要等对方推送+自己拉取），所以它只是「提醒」，不是锁。
/// </summary>
internal sealed class ChapterClaimEntry
{
    public string ChapterCode { get; set; } = string.Empty;

    public string Member { get; set; } = string.Empty;

    public DateTimeOffset StartedAt { get; set; }

    public string? Note { get; set; }
}

/// <summary><c>Tools/claims.json</c> 的内存形态。</summary>
internal sealed class ChapterClaimFile
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public DateTimeOffset UpdatedAt { get; set; }

    public List<ChapterClaimEntry> Claims { get; set; } = [];
}

/// <summary>认领结果：成功，或者被别人占着（交给界面决定要不要强制接管）。</summary>
internal sealed record ChapterClaimResult(bool Claimed, ChapterClaimEntry? Existing);
