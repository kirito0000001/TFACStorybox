using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 素材清单（P3）：把「这一版用的是哪些素材」记进 git，素材本体不进仓库。
///
/// 【为什么清单里是 sha256 + 大小】路径在 git 里已经能看出「加了/删了哪个文件」；
/// 真正需要记的是「同一路径的内容换了没有」。sha256 同时是 P4 增量包的对象名，
/// 以后接服务器也直接用它当下载 key，不用再换一套指纹。
///
/// 【为什么有哈希缓存】项目 21 GB、三千多个文件；每次扫描都重算要几分钟。
/// 缓存按「大小 + 最后写入时间」判断文件有没有变，没变就复用上次的 sha256。
/// 缓存放 Tools/.asset-hash-cache.json，已在 .gitignore 里，不进仓库。
/// </summary>
internal sealed class AssetManifestService
{
    public const string ManifestRelativePath = "Tools/asset-manifest.json";

    private const string CacheRelativePath = "Tools/.asset-hash-cache.json";

    /// <summary>不进清单的目录名（图集缓存、规整前原件、派生语音、备份）。</summary>
    private static readonly string[] SkippedFolderNames =
    [
        "tool",
        "规整前原件",
        "VoiceLoudness",
        "VoiceOriginals",
        "Backups"
    ];

    private static readonly string[] SkippedExtensions = [".bak", ".tmp"];

    public string GetManifestPath(string projectPath) =>
        Path.Combine(projectPath, "Tools", "asset-manifest.json");

    public string GetCachePath(string projectPath) =>
        Path.Combine(projectPath, "Tools", ".asset-hash-cache.json");

    /// <summary>读清单；没有或坏了都返回空清单（调用方按「还没生成」处理）。</summary>
    public AssetManifestFile ReadManifest(string projectPath)
    {
        var path = GetManifestPath(projectPath);
        if (!File.Exists(path))
        {
            return new AssetManifestFile();
        }

        try
        {
            return ParseManifest(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new AssetManifestFile();
        }
    }

    /// <summary>
    /// 解析清单 JSON。给「从 git 提交里读旧清单」复用（增量包的基准），
    /// 也避免解析逻辑写两份。
    /// </summary>
    public AssetManifestFile ParseManifest(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AssetManifestFile();
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var manifest = new AssetManifestFile();
            if (document.RootElement.TryGetProperty("Entries", out var entries)
                && entries.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in entries.EnumerateObject())
                {
                    manifest.Entries[property.Name] = new AssetManifestEntry
                    {
                        Size = property.Value.TryGetProperty("Size", out var size)
                            && size.TryGetInt64(out var parsedSize)
                                ? parsedSize
                                : 0,
                        Sha256 = property.Value.TryGetProperty("Sha256", out var sha)
                            && sha.ValueKind == JsonValueKind.String
                                ? sha.GetString() ?? string.Empty
                                : string.Empty
                    };
                }
            }

            return manifest;
        }
        catch (JsonException)
        {
            return new AssetManifestFile();
        }
    }

    /// <summary>只读清单文件本身（条数 + 最后修改时间），不扫素材。</summary>
    public AssetManifestInfo GetManifestInfo(string projectPath)
    {
        var path = GetManifestPath(projectPath);
        if (!File.Exists(path))
        {
            return new AssetManifestInfo(0, null);
        }

        var manifest = ReadManifest(projectPath);
        return new AssetManifestInfo(
            manifest.Entries.Count,
            File.GetLastWriteTimeUtc(path));
    }

    /// <summary>
    /// 扫描素材并重写清单。返回「和上一次相比」的增删改数量。
    ///
    /// 【为什么返回增量】界面上「新增 3、更新 2、移除 1」比「共 3644 条」有用：
    /// 用户要的是这次提交到底动了什么。
    /// </summary>
    public AssetManifestScanResult ScanAndWrite(string projectPath)
    {
        var previous = ReadManifest(projectPath);
        var cache = ReadCache(projectPath);
        var files = EnumerateTrackedFiles(projectPath);
        var next = new AssetManifestFile();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var added = 0;
        var updated = 0;
        foreach (var relativePath in files)
        {
            var fullPath = Path.Combine(projectPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!TryReadFileState(fullPath, out var size, out var lastWriteTicks))
            {
                continue;
            }

            var sha256 = ResolveHash(relativePath, fullPath, size, lastWriteTicks, cache);
            next.Entries[relativePath] = new AssetManifestEntry { Size = size, Sha256 = sha256 };
            seen.Add(relativePath);

            if (!previous.Entries.TryGetValue(relativePath, out var oldEntry))
            {
                added++;
            }
            else if (oldEntry.Size != size
                || !string.Equals(oldEntry.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
            {
                updated++;
            }
        }

        var removed = previous.Entries.Keys.Count(path => !seen.Contains(path));

        // 缓存里只留这次扫描仍然存在的文件，避免目录删了以后缓存越积越大。
        var staleKeys = cache.Files.Keys.Where(path => !seen.Contains(path)).ToList();
        foreach (var key in staleKeys)
        {
            cache.Files.Remove(key);
        }

        WriteManifest(projectPath, next);
        WriteCache(projectPath, cache);

        return new AssetManifestScanResult(next.Entries.Count, added, updated, removed);
    }

    /// <summary>
    /// 清单 ↔ 本地文件对账（P4 生成增量包、页面提示「还缺哪些素材」用）。
    /// 只算已跟踪范围内的文件，缓存命中就不重算 sha256。
    /// </summary>
    public AssetManifestComparison Compare(string projectPath)
    {
        var manifest = ReadManifest(projectPath);
        var cache = ReadCache(projectPath);
        var local = new Dictionary<string, AssetManifestEntry>(StringComparer.Ordinal);

        foreach (var relativePath in EnumerateTrackedFiles(projectPath))
        {
            var fullPath = Path.Combine(projectPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!TryReadFileState(fullPath, out var size, out var lastWriteTicks))
            {
                continue;
            }

            local[relativePath] = new AssetManifestEntry
            {
                Size = size,
                Sha256 = ResolveHash(relativePath, fullPath, size, lastWriteTicks, cache)
            };
        }

        var upToDate = 0;
        var localAdded = 0;
        var localChanged = 0;
        foreach (var (path, entry) in local)
        {
            if (!manifest.Entries.TryGetValue(path, out var manifestEntry))
            {
                localAdded++;
            }
            else if (manifestEntry.Size != entry.Size
                || !string.Equals(manifestEntry.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                localChanged++;
            }
            else
            {
                upToDate++;
            }
        }

        var missing = manifest.Entries.Keys
            .Where(path => !local.ContainsKey(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        return new AssetManifestComparison(
            local.Count,
            upToDate,
            localAdded,
            localChanged,
            missing.Count,
            missing);
    }

    // ============================== 文件枚举 ==============================

    private static List<string> EnumerateTrackedFiles(string projectPath)
    {
        var result = new List<string>();
        foreach (var rootName in new[] { "Assets", "Voice" })
        {
            var root = Path.Combine(projectPath, rootName);
            if (!Directory.Exists(root))
            {
                continue;
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in Directory.EnumerateFiles(root, "*", options))
            {
                var relative = Path.GetRelativePath(projectPath, file).Replace('\\', '/');
                if (ShouldTrack(relative))
                {
                    result.Add(relative);
                }
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    /// <summary>
    /// 一个文件该不该进清单：
    /// 跳过图集缓存（名字叫 <c>tool</c> 的目录）、备份、规整前原件、派生语音，
    /// 以及 .bak/.tmp；其余素材与源文件都算。
    /// </summary>
    private static bool ShouldTrack(string relativePath)
    {
        var extension = Path.GetExtension(relativePath);
        if (SkippedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = relativePath.Split('/');
        foreach (var segment in segments)
        {
            if (SkippedFolderNames.Contains(segment, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadFileState(
        string fullPath,
        out long size,
        out long lastWriteUtcTicks)
    {
        size = 0;
        lastWriteUtcTicks = 0;
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                return false;
            }

            size = info.Length;
            lastWriteUtcTicks = info.LastWriteTimeUtc.Ticks;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string ResolveHash(
        string relativePath,
        string fullPath,
        long size,
        long lastWriteUtcTicks,
        AssetHashCacheFile cache)
    {
        if (cache.Files.TryGetValue(relativePath, out var cached)
            && cached.Size == size
            && cached.LastWriteUtcTicks == lastWriteUtcTicks
            && cached.Sha256.Length == 64)
        {
            return cached.Sha256;
        }

        var hash = HashFile(fullPath);
        cache.Files[relativePath] = new AssetHashCacheEntry
        {
            Size = size,
            LastWriteUtcTicks = lastWriteUtcTicks,
            Sha256 = hash
        };
        return hash;
    }

    /// <summary>
    /// 流式算 SHA-256。
    /// FileShare.ReadWrite：素材可能正被预览/编辑器打开，独占读会让扫描在中途失败。
    /// </summary>
    private static string HashFile(string fullPath)
    {
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 1 << 20,
            FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // ============================== 读写 ==============================

    private static void WriteManifest(string projectPath, AssetManifestFile manifest)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("Version", AssetManifestFile.CurrentVersion);
            writer.WriteStartObject("Entries");
            foreach (var (path, entry) in manifest.Entries.OrderBy(
                pair => pair.Key,
                StringComparer.Ordinal))
            {
                // 一条一行：diff 只落在改动的路径上，不会整文件重排。
                writer.WritePropertyName(path);
                writer.WriteRawValue(
                    $"{{\"Size\":{entry.Size},\"Sha256\":\"{entry.Sha256}\"}}",
                    skipInputValidation: true);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        var target = Path.Combine(projectPath, "Tools", "asset-manifest.json");
        AtomicFileWriter.WriteAllBytes(target, buffer.WrittenSpan.ToArray());
    }

    private static AssetHashCacheFile ReadCache(string projectPath)
    {
        var path = Path.Combine(projectPath, "Tools", ".asset-hash-cache.json");
        if (!File.Exists(path))
        {
            return new AssetHashCacheFile();
        }

        try
        {
            return JsonSerializer.Deserialize<AssetHashCacheFile>(File.ReadAllText(path))
                ?? new AssetHashCacheFile();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AssetHashCacheFile();
        }
    }

    private static void WriteCache(string projectPath, AssetHashCacheFile cache)
    {
        var path = Path.Combine(projectPath, "Tools", ".asset-hash-cache.json");
        var json = JsonSerializer.Serialize(cache);
        AtomicFileWriter.WriteAllText(path, json);
    }
}
