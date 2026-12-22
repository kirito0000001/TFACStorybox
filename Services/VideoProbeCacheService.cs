using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 视频探测结果的磁盘缓存，落在 <see cref="AssetLibraryInfo.DerivedDataRoot"/> 的 <c>VideoProbe.json</c>。
/// 键是相对素材库根的路径；文件长度和最后写入时间一致才命中，文件变了会重新探测。
/// </summary>
internal static class VideoProbeCacheService
{
    private const string CacheFileName = "VideoProbe.json";
    private const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly object SyncRoot = new();
    private static readonly Dictionary<string, VideoProbeCacheDocument> Documents =
        new(StringComparer.OrdinalIgnoreCase);

    public static VideoProbeCacheEntry? Find(
        AssetLibraryInfo library,
        string videoPath,
        long length,
        long lastWriteUtcTicks)
    {
        var cachePath = GetCachePath(library);
        try
        {
            lock (SyncRoot)
            {
                var document = GetDocument(cachePath);
                if (document is null ||
                    !document.Entries.TryGetValue(BuildKey(library, videoPath), out var item) ||
                    item.Length != length ||
                    item.LastWriteUtcTicks != lastWriteUtcTicks)
                {
                    return null;
                }

                return item;
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"视频探测缓存读取失败：{cachePath}", error);
            return null;
        }
    }

    public static void Save(
        AssetLibraryInfo library,
        string videoPath,
        VideoProbeCacheEntry entry)
    {
        var cachePath = GetCachePath(library);
        try
        {
            lock (SyncRoot)
            {
                var document = GetDocument(cachePath);
                if (document is null)
                {
                    document = new VideoProbeCacheDocument();
                    Documents[cachePath] = document;
                }

                document.Entries[BuildKey(library, videoPath)] = entry;
                AtomicFileWriter.WriteAllText(cachePath, JsonSerializer.Serialize(document, JsonOptions));
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"视频探测缓存写入失败：{cachePath}", error);
        }
    }

    /// <summary>视频文件改名/重排后，把探测缓存按路径迁移过去。</summary>
    public static void RenameEntries(
        AssetLibraryInfo library,
        IReadOnlyDictionary<string, string> videoPathRenames)
    {
        if (videoPathRenames.Count == 0)
        {
            return;
        }

        var cachePath = GetCachePath(library);
        try
        {
            lock (SyncRoot)
            {
                var document = GetDocument(cachePath);
                if (document is null)
                {
                    return;
                }

                var moves = new List<(string OldKey, string NewKey, VideoProbeCacheEntry Entry)>();
                foreach (var pair in videoPathRenames)
                {
                    var oldKey = BuildKey(library, pair.Key);
                    var newKey = BuildKey(library, pair.Value);
                    if (string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (document.Entries.TryGetValue(oldKey, out var entry))
                    {
                        moves.Add((oldKey, newKey, entry));
                    }
                }

                if (moves.Count == 0)
                {
                    return;
                }

                // 先收集再删除，避免 A/B 互换时先写进去的条目被后一轮覆盖。
                foreach (var move in moves)
                {
                    document.Entries.Remove(move.OldKey);
                }

                foreach (var move in moves)
                {
                    document.Entries[move.NewKey] = move.Entry;
                }

                AtomicFileWriter.WriteAllText(cachePath, JsonSerializer.Serialize(document, JsonOptions));
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"视频探测缓存改名失败：{cachePath}", error);
        }
    }

    public static void Remove(AssetLibraryInfo library, string videoPath)
    {
        var cachePath = GetCachePath(library);
        try
        {
            lock (SyncRoot)
            {
                if (GetDocument(cachePath) is not { } document ||
                    !document.Entries.Remove(BuildKey(library, videoPath)))
                {
                    return;
                }

                AtomicFileWriter.WriteAllText(cachePath, JsonSerializer.Serialize(document, JsonOptions));
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"视频探测缓存删除失败：{cachePath}", error);
        }
    }

    private static string GetCachePath(AssetLibraryInfo library)
        => Path.Combine(library.DerivedDataRoot, CacheFileName);

    private static string BuildKey(AssetLibraryInfo library, string videoPath)
        => Path.GetRelativePath(library.Path, videoPath).Replace(Path.DirectorySeparatorChar, '/');

    private static VideoProbeCacheDocument? GetDocument(string cachePath)
    {
        if (Documents.TryGetValue(cachePath, out var cached))
        {
            return cached;
        }

        if (!File.Exists(cachePath))
        {
            return null;
        }

        var json = File.ReadAllText(cachePath);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var document = JsonSerializer.Deserialize<VideoProbeCacheDocument>(json, JsonOptions);
        if (document is null || document.Version != CurrentVersion || document.Entries is null)
        {
            return null;
        }

        document.Entries = new Dictionary<string, VideoProbeCacheEntry>(
            document.Entries,
            StringComparer.OrdinalIgnoreCase);
        Documents[cachePath] = document;
        return document;
    }
}

internal sealed class VideoProbeCacheDocument
{
    public int Version { get; set; } = 1;

    public Dictionary<string, VideoProbeCacheEntry> Entries { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class VideoProbeCacheEntry
{
    public long Length { get; set; }

    public long LastWriteUtcTicks { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public string? Codec { get; set; }

    public double FrameRate { get; set; }

    public double DurationSeconds { get; set; }

    public long FileSize { get; set; }

    public bool HasAudioStream { get; set; }
}
