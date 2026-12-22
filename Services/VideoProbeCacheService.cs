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

    public static VideoProbeCacheItem? Find(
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
        long length,
        long lastWriteUtcTicks,
        VideoProbeCacheItem item)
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

                item.Length = length;
                item.LastWriteUtcTicks = lastWriteUtcTicks;
                document.Entries[BuildKey(library, videoPath)] = item;
                AtomicFileWriter.WriteAllText(cachePath, JsonSerializer.Serialize(document, JsonOptions));
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"视频探测缓存写入失败：{cachePath}", error);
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

        document.Entries = new Dictionary<string, VideoProbeCacheItem>(
            document.Entries,
            StringComparer.OrdinalIgnoreCase);
        Documents[cachePath] = document;
        return document;
    }
}

internal sealed class VideoProbeCacheDocument
{
    public int Version { get; set; } = 1;

    public Dictionary<string, VideoProbeCacheItem> Entries { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class VideoProbeCacheItem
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
