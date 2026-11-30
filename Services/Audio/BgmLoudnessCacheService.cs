using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalExcleTools.Services;

/// <summary>
/// BGM / 环境音 / 音效的响度缓存。
///
/// 为什么不像语音那样按"章节"分：音频素材是**素材库级**的，一个库一类音频一份文件；
/// 而语音是项目里按章节走的。所以路径落在 <c>{素材库}\..\Tools\BgmLoudness\{类别}.json</c>，
/// 和 <c>Tools/BgmOriginals</c> 放在一起 —— 都不在素材库目录内，不会被枚举成素材。
///
/// 口味（目标）变了就整份作废：数字还在但判定会变，留着只会显示错的红绿。
/// </summary>
internal sealed class BgmLoudnessCacheService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,

        // 短音效的积分响度/ LRA 量不出来，存的是 NaN —— 默认序列化会直接抛异常，
        // 这里允许把它写成字符串 "NaN"，读回来仍是 NaN。
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public string GetCachePath(string assetLibraryPath, string kindName)
    {
        // 未迁移：老的 素材库/../Tools/BgmLoudness（保持原样）。
        // 已迁移走 AssetLibraryInfo.DerivedDataRoot，见下面那个重载。
        var tools = Path.GetFullPath(Path.Combine(assetLibraryPath, "..", "Tools", "BgmLoudness"));
        return Path.Combine(tools, kindName + ".json");
    }

    /// <summary>
    /// 把「素材库或项目路径」翻译成「缓存文件路径」的**唯一出口**。
    ///
    /// 内部所有读写都从这里出去。因为公开方法收到的仍是
    /// <c>string assetLibraryPath</c>（调用点十几处），
    /// 所以在解析这一层判断该不该换到新结构：
    /// 目录旁存在 <c>Assets/</c> 说明它就是项目自包含布局下的 <c>&lt;项目&gt;</c>，
    /// 走 <c>&lt;项目&gt;/Derived/Loudness</c>；
    /// 否则按老规则找上一级的 <c>Tools/BgmLoudness</c>（与改造前逐字一致）。
    /// </summary>
    private static string ResolveCacheFile(string assetLibraryOrProjectPath, string kindName)
    {
        var assetsFolderPath = Path.Combine(assetLibraryOrProjectPath, WorkspacePathUtility.AssetsFolderNamePublic);
        if (!Directory.Exists(assetsFolderPath))
        {
            // 老结构：素材库上一级的 Tools/BgmLoudness（与改造前逐字一致）。
            var legacyRoot = Path.GetFullPath(
                Path.Combine(assetLibraryOrProjectPath, "..", "Tools", "BgmLoudness"));
            return Path.Combine(legacyRoot, kindName + ".json");
        }

        // 新结构：<项目>/Derived/Loudness/{类别}.json
        var root = Path.Combine(
            assetLibraryOrProjectPath,
            WorkspacePathUtility.DerivedFolderNamePublic,
            "Loudness");
        var primary = Path.Combine(root, kindName + ".json");

        // 兼容：2026-11-30 第一版迁移把它错落到 Loudness/Assets/ 下。
        // 那份数据是好的，只是路径多了一层 —— 找个备选位置读回来，
        // 免得已经量过的 BGM 全部重算（不丢数据，但白等）。
        if (File.Exists(primary))
        {
            return primary;
        }

        var misplaced = Path.Combine(root, "Assets", kindName + ".json");
        return File.Exists(misplaced) ? misplaced : primary;
    }

    public BgmLoudnessCacheDocument? Read(string assetLibraryPath, string kindName, double targetLufs)
    {
        var document = ReadDocument(assetLibraryPath, kindName);
        return document is null || !document.IsUsableFor(targetLufs) ? null : document;
    }

    /// <summary>
    /// 读原始文档，不校验目标口径。用于两件事：
    /// ① 口径变了以后仍然把旧测量展示出来（数字有效，只是判定用新口径重算）；
    /// ② 写回时不要把旧条目整份丢掉。
    /// </summary>
    private BgmLoudnessCacheDocument? ReadDocument(string assetLibraryPath, string kindName)
    {
        var path = ResolveCacheFile(assetLibraryPath, kindName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<BgmLoudnessCacheDocument>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception error) when (error is IOException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"音频响度缓存读取失败，本次重新检查：{path}", error);
            return null;
        }
    }

    /// <summary>插入或覆盖一条（按文件名）。写失败只记日志，不影响已经显示的结果。</summary>
    public void Upsert(
        string assetLibraryPath,
        string kindName,
        double targetLufs,
        BgmLoudnessCacheEntry entry)
    {
        try
        {
            var path = ResolveCacheFile(assetLibraryPath, kindName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var document = ReadDocument(assetLibraryPath, kindName) ?? new BgmLoudnessCacheDocument
            {
                Kind = kindName,
                TargetLufs = targetLufs
            };
            document.TargetLufs = targetLufs;

            document.Entries.RemoveAll(item =>
                string.Equals(item.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase));
            document.Entries.Add(entry);
            document.Entries = document.Entries.OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase).ToList();
            document.UpdatedAt = DateTimeOffset.Now;

            File.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn($"音频响度缓存写入失败：{entry.FileName}", error);
        }
    }

    /// <summary>
    /// 只改一条的"声音种类"，不动已经量好的数值。
    /// 没有条目就什么也不做 —— 用户还没检查过的条目，改种类也不会凭空造出测量结果。
    /// </summary>
    public void SetCategory(string assetLibraryPath, string kindName, string filePath, string category)
    {
        try
        {
            var path = ResolveCacheFile(assetLibraryPath, kindName);
            if (!File.Exists(path))
            {
                return;
            }

            var document = JsonSerializer.Deserialize<BgmLoudnessCacheDocument>(File.ReadAllText(path), JsonOptions);
            if (document is null)
            {
                return;
            }

            var fileName = Path.GetFileName(filePath);
            var entry = document.Entries.FirstOrDefault(item =>
                string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                return;
            }

            entry.SoundCategory = category;
            document.UpdatedAt = DateTimeOffset.Now;
            File.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn($"音效种类写入失败：{filePath}", error);
        }
    }

    /// <summary>按"文件名 + 大小 + 最后写入时间"取一条新鲜的；文件被替换过就不算数。</summary>
    public void RenameEntries(
        string assetLibraryPath,
        string kindName,
        IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0)
        {
            return;
        }

        try
        {
            var path = ResolveCacheFile(assetLibraryPath, kindName);
            if (!File.Exists(path))
            {
                return;
            }

            var document = JsonSerializer.Deserialize<BgmLoudnessCacheDocument>(File.ReadAllText(path), JsonOptions);
            if (document is null)
            {
                return;
            }

            var changed = false;
            foreach (var entry in document.Entries)
            {
                if (renames.TryGetValue(entry.FileName, out var newFileName) &&
                    !string.Equals(entry.FileName, newFileName, StringComparison.OrdinalIgnoreCase))
                {
                    entry.FileName = newFileName;
                    changed = true;
                }
            }

            if (!changed)
            {
                return;
            }

            document.UpdatedAt = DateTimeOffset.Now;
            File.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn($"音频响度缓存改名失败：{kindName}", error);
        }
    }

    /// <summary>删掉一条（素材被删除时调用）。</summary>
    public void Remove(string assetLibraryPath, string kindName, string fileName)
    {
        try
        {
            var path = ResolveCacheFile(assetLibraryPath, kindName);
            if (!File.Exists(path))
            {
                return;
            }

            var document = JsonSerializer.Deserialize<BgmLoudnessCacheDocument>(File.ReadAllText(path), JsonOptions);
            if (document is null)
            {
                return;
            }

            var removed = document.Entries.RemoveAll(item =>
                string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
            {
                return;
            }

            document.UpdatedAt = DateTimeOffset.Now;
            File.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn($"音频响度缓存删除失败：{fileName}", error);
        }
    }

    public BgmLoudnessCacheEntry? FindFresh(
        string assetLibraryPath,
        string kindName,
        double targetLufs,
        string filePath)
    {
        var document = Read(assetLibraryPath, kindName, targetLufs);
        return FindEntryInDocument(document, filePath);
    }

    /// <summary>
    /// 口径不匹配时的兜底：数字本身有效，只是当时的判定目标不同。
    /// 文件指纹仍要一致，换过文件就不认。
    /// </summary>
    public BgmLoudnessCacheEntry? FindFreshIgnoringTarget(
        string assetLibraryPath,
        string kindName,
        string filePath)
    {
        return FindEntryInDocument(ReadDocument(assetLibraryPath, kindName), filePath);
    }

    private static BgmLoudnessCacheEntry? FindEntryInDocument(
        BgmLoudnessCacheDocument? document,
        string filePath)
    {
        if (document is null || !File.Exists(filePath))
        {
            return null;
        }

        var info = new FileInfo(filePath);
        var fileName = Path.GetFileName(filePath);
        var entry = document.Entries.FirstOrDefault(item =>
            string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase));

        if (entry is null ||
            entry.Length != info.Length ||
            entry.LastWriteUtcTicks != info.LastWriteTimeUtc.Ticks)
        {
            return null;
        }

        return entry;
    }
}

/// <summary>一条音频的"技术参数 + 响度"。技术参数也存，是为了列表以后能直接读缓存不用再起进程。</summary>
internal sealed class BgmLoudnessCacheEntry
{
    public string FileName { get; set; } = string.Empty;

    public long Length { get; set; }

    public long LastWriteUtcTicks { get; set; }

    public string? Codec { get; set; }

    public int SampleRate { get; set; }

    public int BitDepth { get; set; }

    public int Channels { get; set; }

    public double DurationSeconds { get; set; }

    public long BitRate { get; set; }

    public double IntegratedLufs { get; set; }

    public double TruePeakDb { get; set; }

    public double LoudnessRangeLu { get; set; }

    /// <summary>音效的声音种类（打击/人群/移动/普通）。BGM 与环境音留空。</summary>
    public string? SoundCategory { get; set; }

    /// <summary>最近一次规整写回的时间；null = 只检查过、没规整。</summary>
    public DateTimeOffset? NormalizedAt { get; set; }

    public DateTimeOffset CheckedAt { get; set; }
}

internal sealed class BgmLoudnessCacheDocument
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public string? Kind { get; set; }

    public double TargetLufs { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<BgmLoudnessCacheEntry> Entries { get; set; } = [];

    public bool IsUsableFor(double targetLufs) =>
        Version == CurrentVersion && Math.Abs(TargetLufs - targetLufs) < 0.001d;
}
