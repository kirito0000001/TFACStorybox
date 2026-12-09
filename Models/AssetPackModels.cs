using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools;

/// <summary>增量包里的一条：项目相对路径 + 大小 + sha256。</summary>
internal sealed record AssetPackItem(string Path, long Size, string Sha256);

/// <summary>
/// 这次要发的内容：和「上次导出的提交」相比新增/变化的素材。
///
/// 【为什么基准是提交而不是时间】清单跟着提交走；用提交当基准，
/// 对方只要拿到对应的增量包，就能和清单严格对上，不会出现「时间对了内容不对」。
/// </summary>
internal sealed record AssetPackPlan(
    string BaselineCommit,
    IReadOnlyList<AssetPackItem> Items)
{
    public long TotalBytes => Items.Sum(item => item.Size);

    public bool IsEmpty => Items.Count == 0;
}

/// <summary>导出结果：实际落盘的文件（已加密的会是 .tfacasset）。</summary>
internal sealed record AssetPackExportResult(
    IReadOnlyList<string> Files,
    int ItemCount,
    long TotalBytes);

/// <summary>导入预览里一条的处置方式。</summary>
internal enum AssetPackImportAction
{
    Added,
    Overwritten,
    Skipped
}

internal sealed record AssetPackPreviewEntry(
    string Path,
    long Size,
    AssetPackImportAction Action);

internal sealed record AssetPackPreview(
    string ProjectCode,
    string FromCommit,
    string ToCommit,
    int Part,
    int Parts,
    IReadOnlyList<AssetPackPreviewEntry> Entries)
{
    public int AddedCount => Entries.Count(entry => entry.Action == AssetPackImportAction.Added);

    public int OverwrittenCount => Entries.Count(entry => entry.Action == AssetPackImportAction.Overwritten);

    public int SkippedCount => Entries.Count(entry => entry.Action == AssetPackImportAction.Skipped);
}

internal sealed record AssetPackImportResult(
    int Added,
    int Overwritten,
    int Skipped,
    bool DeletedPack);

/// <summary>
/// 机器本地的「上次导出到哪个提交」。
///
/// 放 Tools/.asset-sync-state.json，已在 .gitignore 里：它描述的是本机的发送记录，
/// 不是项目内容，换机器不该带过去。
/// </summary>
internal sealed class AssetSyncState
{
    public string? LastExportedCommit { get; set; }

    public DateTimeOffset LastExportedAt { get; set; }
}
