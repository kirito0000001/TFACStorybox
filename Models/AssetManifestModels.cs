using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 素材清单里的一条：文件多大、内容指纹是什么。
///
/// 只有这两个字段：路径已经是字典的 key；mtime 是机器相关的，不进清单
/// （换机器/拷贝都会变，写进去只会让 diff 全是噪音）。
/// </summary>
internal sealed class AssetManifestEntry
{
    public long Size { get; set; }

    public string Sha256 { get; set; } = string.Empty;
}

/// <summary>
/// <c>Tools/asset-manifest.json</c> 的内存形态。
/// </summary>
internal sealed class AssetManifestFile
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>项目相对路径（<c>/</c> 分隔）→ 指纹。</summary>
    public Dictionary<string, AssetManifestEntry> Entries { get; set; } =
        new(StringComparer.Ordinal);
}

/// <summary>一次「扫描并更新清单」的结果。</summary>
internal sealed record AssetManifestScanResult(
    int Total,
    int Added,
    int Updated,
    int Removed)
{
    public bool Changed => Added > 0 || Updated > 0 || Removed > 0;
}

/// <summary>清单文件本身的状态（不扫素材，只看文件在不在）。</summary>
internal sealed record AssetManifestInfo(int Count, DateTimeOffset? UpdatedAt)
{
    public bool Exists => UpdatedAt is not null;
}

/// <summary>清单和本地文件的对账结果（P4 生成增量包时用）。</summary>
internal sealed record AssetManifestComparison(
    int Total,
    int UpToDate,
    int LocalAdded,
    int LocalChanged,
    int Missing,
    IReadOnlyList<string> MissingPaths)
{
    public bool HasLocalChanges => LocalAdded > 0 || LocalChanged > 0;
}

/// <summary>哈希缓存：路径 → 大小/最后写入时间/指纹，避免每次重算 21 GB。</summary>
internal sealed class AssetHashCacheFile
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public Dictionary<string, AssetHashCacheEntry> Files { get; set; } =
        new(StringComparer.Ordinal);
}

internal sealed class AssetHashCacheEntry
{
    public long Size { get; set; }

    public long LastWriteUtcTicks { get; set; }

    public string Sha256 { get; set; } = string.Empty;
}
