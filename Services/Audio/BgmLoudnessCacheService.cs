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
///
/// 【不丢数据】条目按**文件名**索引，所有改名/重排/删除后的迁移都必须跟着搬；
/// 文件写入走 <see cref="AtomicFileWriter"/> 并在旁边保一份 <c>.bak</c>，主文件读坏或丢失时
/// 从备份读回来；<see cref="ReconcileFolder"/> 再按内容指纹认领文件名缺失但指纹匹配的条目。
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

    private const string BackupSuffix = ".bak";

    /// <summary>同一份缓存 JSON 的读改写串行化：界面写入与后台对账可能同时发生。</summary>
    private static readonly object SyncRoot = new();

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

        // 兼容迁移时误落到 Loudness/Assets 的旧路径。
        // 那份数据是好的，只是路径多了一层 —— 找个备选位置读回来，
        // 免得已经量过的 BGM 全部重算（不丢数据，但白等）。
        if (File.Exists(primary))
        {
            return primary;
        }

        var misplaced = Path.Combine(root, "Assets", kindName + ".json");
        return File.Exists(misplaced) ? misplaced : primary;
    }

    /// <summary>
    /// 读原始文档，不校验目标口径。用于两件事：
    /// ① 口径变了以后仍然把旧测量展示出来（数字有效，只是判定用新口径重算）；
    /// ② 写回时不要把旧条目整份丢掉。
    ///
    /// 主文件读不出来（损坏 / 写到一半 / 被别的东西清空）或直接不存在时，再读同目录的
    /// <c>.bak</c>；备份能读回来就继续用，下一次写入会把主文件顺手补回。
    /// </summary>
    private static BgmLoudnessCacheDocument? ReadDocument(string assetLibraryPath, string kindName)
    {
        var path = ResolveCacheFile(assetLibraryPath, kindName);
        var document = TryReadDocument(path, out var primaryError);
        if (document is not null)
        {
            TryEnsureBackup(path);
            return document;
        }

        var backupPath = GetBackupPath(path);
        var backup = TryReadDocument(backupPath, out var backupError);
        if (backup is not null)
        {
            ToolboxLog.Warn(
                $"音频响度缓存主文件不可用，已从备份读取：{path}"
                + (primaryError is null ? string.Empty : $"（{primaryError.Message}）"));
            return backup;
        }

        if (primaryError is not null || backupError is not null)
        {
            ToolboxLog.Warn($"音频响度缓存读取失败：{path}", primaryError ?? backupError);
        }

        return null;
    }

    /// <summary>老缓存还没有 .bak 时补一份：第一次读到就备份，别等下一次写入才失去保护。</summary>
    private static void TryEnsureBackup(string path)
    {
        try
        {
            var backupPath = GetBackupPath(path);
            if (File.Exists(backupPath) || !File.Exists(path))
            {
                return;
            }

            AtomicFileWriter.WriteAllBytes(backupPath, File.ReadAllBytes(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"音频响度缓存初始化备份失败：{path}", error);
        }
    }

    private static BgmLoudnessCacheDocument? TryReadDocument(string path, out Exception? error)
    {
        error = null;
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<BgmLoudnessCacheDocument>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception exception) when (
            exception is IOException or JsonException or NotSupportedException or UnauthorizedAccessException)
        {
            error = exception;
            return null;
        }
    }

    /// <summary>
    /// 原子写主文件，再同步写一份备份。两次写入各自独立：
    /// 备份写失败不影响刚写好的主文件；主文件写失败时旧主文件和旧备份都还在。
    /// </summary>
    private static void WriteDocument(string path, BgmLoudnessCacheDocument document)
    {
        var json = JsonSerializer.Serialize(document, JsonOptions);
        AtomicFileWriter.WriteAllText(path, json);
        try
        {
            AtomicFileWriter.WriteAllText(GetBackupPath(path), json);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"音频响度缓存备份写入失败：{path}", error);
        }
    }

    private static string GetBackupPath(string path) => path + BackupSuffix;

    /// <summary>插入或覆盖一条（按文件名）。写失败只记日志，不影响已经显示的结果。</summary>
    public void Upsert(
        string assetLibraryPath,
        string kindName,
        double targetLufs,
        BgmLoudnessCacheEntry entry)
    {
        try
        {
            lock (SyncRoot)
            {
                var path = ResolveCacheFile(assetLibraryPath, kindName);
                var document = ReadDocument(assetLibraryPath, kindName);
                if (document is null && (File.Exists(path) || File.Exists(GetBackupPath(path))))
                {
                    // 主文件和备份都读不出来（被占用 / 损坏）：保留原文件，等可读时再写。
                    ToolboxLog.Warn($"音频响度缓存暂不可读，本次不写入以免覆盖已有数据：{path}");
                    return;
                }

                document ??= new BgmLoudnessCacheDocument
                {
                    Kind = kindName,
                    TargetLufs = targetLufs
                };
                document.Kind = string.IsNullOrWhiteSpace(document.Kind) ? kindName : document.Kind;
                document.TargetLufs = targetLufs;

                document.Entries.RemoveAll(item =>
                    string.Equals(item.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase));
                document.Entries.Add(entry);
                document.Entries = DeduplicateEntries(document.Entries)
                    .OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                document.UpdatedAt = DateTimeOffset.Now;

                WriteDocument(path, document);
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"音频响度缓存写入失败：{entry.FileName}", error);
        }
    }

    /// <summary>
    /// 只改一条的"声音种类"，不动已经量好的数值。
    /// 没有条目就什么也不做：还没检查过的文件不会凭空有测量结果。
    /// </summary>
    public void SetCategory(string assetLibraryPath, string kindName, string filePath, string category)
    {
        try
        {
            lock (SyncRoot)
            {
                var path = ResolveCacheFile(assetLibraryPath, kindName);
                var document = ReadDocument(assetLibraryPath, kindName);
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
                WriteDocument(path, document);
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"音效种类写入失败：{filePath}", error);
        }
    }

    /// <summary>按映射迁移缓存条目的文件名；目标名上原有的旧条目会被迁移来的条目替换。</summary>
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
            lock (SyncRoot)
            {
                var path = ResolveCacheFile(assetLibraryPath, kindName);
                var document = ReadDocument(assetLibraryPath, kindName);
                if (document is null)
                {
                    return;
                }

                var renamedEntries = new HashSet<BgmLoudnessCacheEntry>();
                foreach (var entry in document.Entries)
                {
                    if (renames.TryGetValue(entry.FileName, out var newFileName) &&
                        !string.Equals(entry.FileName, newFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.FileName = newFileName;
                        renamedEntries.Add(entry);
                    }
                }

                if (renamedEntries.Count == 0)
                {
                    return;
                }

                // 目标名上如果已经压着旧条目，清掉非本次迁移来的那个。
                document.Entries.RemoveAll(entry =>
                    !renamedEntries.Contains(entry) &&
                    renamedEntries.Any(renamed =>
                        string.Equals(renamed.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase)));
                document.UpdatedAt = DateTimeOffset.Now;
                WriteDocument(path, document);
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"音频响度缓存改名失败：{kindName}", error);
        }
    }

    /// <summary>删掉一条（素材被删除时调用）。</summary>
    public void Remove(string assetLibraryPath, string kindName, string fileName)
    {
        try
        {
            lock (SyncRoot)
            {
                var path = ResolveCacheFile(assetLibraryPath, kindName);
                var document = ReadDocument(assetLibraryPath, kindName);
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
                WriteDocument(path, document);
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"音频响度缓存删除失败：{fileName}", error);
        }
    }

    /// <summary>
    /// 目录级对账：缓存条目按文件名索引，改名 / 删除移位没迁移到
    /// 就会变成「名字对不上、但大小 + 最后写入时间与某个现有文件一致」的孤儿条目。
    /// 这里把这种孤儿认领回当前文件名 —— 只认**唯一**指纹匹配，歧义（同内容副本）不动，
    /// 避免把别的文件的测量抢过来。返回认领条数；无变化不写盘。
    /// </summary>
    public static int ReconcileFolder(
        string assetLibraryPath,
        string kindName,
        string folderPath,
        IReadOnlyList<string> filePaths)
    {
        if (filePaths.Count == 0)
        {
            return 0;
        }

        try
        {
            lock (SyncRoot)
            {
                var path = ResolveCacheFile(assetLibraryPath, kindName);
                if (!File.Exists(path) && !File.Exists(GetBackupPath(path)))
                {
                    return 0;
                }

                var document = ReadDocument(assetLibraryPath, kindName);
                if (document is null || document.Entries.Count == 0)
                {
                    return 0;
                }

                var files = new Dictionary<string, (long Length, long Ticks)>(StringComparer.OrdinalIgnoreCase);
                foreach (var filePath in filePaths)
                {
                    try
                    {
                        var info = new FileInfo(filePath);
                        if (info.Exists)
                        {
                            files[Path.GetFileName(filePath)] = (info.Length, info.LastWriteTimeUtc.Ticks);
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                if (files.Count == 0)
                {
                    return 0;
                }

                var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in document.Entries)
                {
                    if (files.TryGetValue(entry.FileName, out var own) &&
                        own.Length == entry.Length &&
                        own.Ticks == entry.LastWriteUtcTicks)
                    {
                        claimed.Add(entry.FileName);
                    }
                }

                var plan = new List<(BgmLoudnessCacheEntry Entry, string TargetName)>();
                foreach (var entry in document.Entries)
                {
                    if (files.TryGetValue(entry.FileName, out var own) &&
                        own.Length == entry.Length &&
                        own.Ticks == entry.LastWriteUtcTicks)
                    {
                        continue;
                    }

                    var matches = files
                        .Where(pair => !claimed.Contains(pair.Key) &&
                            pair.Value.Length == entry.Length &&
                            pair.Value.Ticks == entry.LastWriteUtcTicks)
                        .Select(pair => pair.Key)
                        .ToList();
                    if (matches.Count != 1)
                    {
                        continue;
                    }

                    claimed.Add(matches[0]);
                    plan.Add((entry, matches[0]));
                }

                if (plan.Count == 0)
                {
                    return 0;
                }

                var renamedEntries = new HashSet<BgmLoudnessCacheEntry>();
                foreach (var (entry, targetName) in plan)
                {
                    entry.FileName = targetName;
                    renamedEntries.Add(entry);
                }

                document.Entries.RemoveAll(entry =>
                    !renamedEntries.Contains(entry) &&
                    plan.Any(item => string.Equals(item.TargetName, entry.FileName, StringComparison.OrdinalIgnoreCase)));
                document.Kind = string.IsNullOrWhiteSpace(document.Kind) ? kindName : document.Kind;
                document.UpdatedAt = DateTimeOffset.Now;
                WriteDocument(path, document);
                ToolboxLog.Info($"音频响度缓存对账：{Path.GetFileName(folderPath)} 认领 {plan.Count} 条错位条目。");
                return plan.Count;
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"音频响度缓存目录对账失败：{folderPath}", error);
            return 0;
        }
    }

    /// <summary>按文件名取新鲜条目：目标口径匹配且大小、最后写入时间一致；否则返回 null。</summary>
    public BgmLoudnessCacheEntry? FindFresh(
        string assetLibraryPath,
        string kindName,
        double targetLufs,
        string filePath)
    {
        var document = ReadDocument(assetLibraryPath, kindName);
        if (document is null || !document.IsUsableFor(targetLufs))
        {
            return null;
        }

        return FindEntryInDocument(document, filePath, requireFresh: true);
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
        return FindEntryInDocument(ReadDocument(assetLibraryPath, kindName), filePath, requireFresh: true);
    }

    /// <summary>
    /// 只看文件名取一条（不校验指纹）：文件内容变过时用来展示"上次测量结果"，
    /// 调用方应将其标注为旧结果，不能当成当前文件的判定。
    /// </summary>
    public BgmLoudnessCacheEntry? FindPrevious(
        string assetLibraryPath,
        string kindName,
        string filePath)
    {
        return FindEntryInDocument(ReadDocument(assetLibraryPath, kindName), filePath, requireFresh: false);
    }

    private static BgmLoudnessCacheEntry? FindEntryInDocument(
        BgmLoudnessCacheDocument? document,
        string filePath,
        bool requireFresh)
    {
        if (document is null || !File.Exists(filePath))
        {
            return null;
        }

        var fileName = Path.GetFileName(filePath);
        var entry = document.Entries.FirstOrDefault(item =>
            string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase));
        if (entry is null || !requireFresh)
        {
            return entry;
        }

        var info = new FileInfo(filePath);
        if (entry.Length != info.Length ||
            entry.LastWriteUtcTicks != info.LastWriteTimeUtc.Ticks)
        {
            return null;
        }

        return entry;
    }

    /// <summary>同名条目只留最新测量的一条，避免改错名/并发写把列表写成同一文件的多个版本。</summary>
    private static List<BgmLoudnessCacheEntry> DeduplicateEntries(IEnumerable<BgmLoudnessCacheEntry> entries)
    {
        var byName = new Dictionary<string, BgmLoudnessCacheEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.FileName))
            {
                continue;
            }

            if (!byName.TryGetValue(entry.FileName, out var existing) ||
                entry.CheckedAt > existing.CheckedAt)
            {
                byName[entry.FileName] = entry;
            }
        }

        return byName.Values.ToList();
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
