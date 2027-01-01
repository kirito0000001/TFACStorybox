using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services.Atlas;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

internal sealed partial class UnrealSyncService
{

    /// <summary>
    /// 判断一个导入源文件为什么要进这一轮导入组；返回 <see cref="UnrealSyncImportReason.None"/> 表示不用导入。
    /// 判定顺序：全量同步 → 目标资产不存在 → 状态无记录 → 源哈希变化。
    /// </summary>
    private static UnrealSyncImportReason ResolveImportReason(
        UnrealSyncContext context,
        string destinationPath,
        string sourcePath,
        UnrealSyncState state,
        IReadOnlyDictionary<string, string> sourceHashes,
        bool forceFullSync)
    {
        if (forceFullSync)
        {
            return UnrealSyncImportReason.ForceFullSync;
        }

        var objectPath = BuildAssetObjectPath(destinationPath, sourcePath);
        if (!File.Exists(AssetObjectPathToFilePath(context, objectPath)))
        {
            return UnrealSyncImportReason.TargetMissing;
        }

        if (!sourceHashes.TryGetValue(objectPath, out var currentHash))
        {
            return UnrealSyncImportReason.NoPreviousRecord;
        }

        var hasPreviousHash = state.SourceHashes.TryGetValue(objectPath, out var previousHash);
        if (!hasPreviousHash)
        {
            var legacyObjectPath = BuildLegacyAssetObjectPath(destinationPath, sourcePath);
            hasPreviousHash = state.SourceHashes.TryGetValue(legacyObjectPath, out previousHash);
        }

        if (!hasPreviousHash)
        {
            return UnrealSyncImportReason.NoPreviousRecord;
        }

        return string.Equals(currentHash, previousHash, StringComparison.OrdinalIgnoreCase)
            ? UnrealSyncImportReason.None
            : UnrealSyncImportReason.SourceChanged;
    }

    private static bool SourceFileNeedsAssetUpdate(
        UnrealSyncContext context,
        string sourcePath,
        string objectPath,
        UnrealSyncState state,
        IReadOnlyDictionary<string, string> sourceHashes)
    {
        return SourceFileNeedsAnyAssetUpdate(objectPath, null, state, sourceHashes, AssetObjectPathToFilePath(context, objectPath));
    }

    private static bool SourceFileNeedsAnyAssetUpdate(
        string objectPath,
        string? legacyObjectPath,
        UnrealSyncState state,
        IReadOnlyDictionary<string, string> sourceHashes,
        string assetFilePath)
    {
        if (!File.Exists(assetFilePath))
        {
            return true;
        }

        if (!sourceHashes.TryGetValue(objectPath, out var currentHash))
        {
            return true;
        }

        var hasPreviousHash = state.SourceHashes.TryGetValue(objectPath, out var previousHash);
        if (!hasPreviousHash && !string.IsNullOrWhiteSpace(legacyObjectPath))
        {
            hasPreviousHash = state.SourceHashes.TryGetValue(legacyObjectPath, out previousHash);
        }

        return !hasPreviousHash || !string.Equals(currentHash, previousHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 收一份"目录 → 最后写入时间"的快照：源素材的祖先目录 + 源分类根整棵目录树
    /// + 目标 Content 下各分类目录。
    ///
    /// <para>文件指纹发现不了"新增 / 删除了一个文件"，那种变化只会动**目录**的写入时间。
    /// 但只看"有源文件的那一层"也不够：新加一个 **空目录** 时父目录会变，新文件落进
    /// 一个本来为空的目录时只有那一层目录会变。所以这里既记祖先、也把已知源根整棵树收进来。
    /// 两份快照合起来，才能回答"这份算好的计划还能不能直接用"。</para>
    /// </summary>
    private static Dictionary<string, string> CollectDirectoryStamps(
        UnrealSyncContext context,
        IEnumerable<string> sourceFilePaths)
    {
        var stamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 源文件所在目录 → 一路往上到卷根。只记「有源文件的那一层」不够：
        // 新加一个目录（例如 Voice/新章节/中文/）时，它自己的 mtime 还不在快照里，
        // 有变化的只有父目录。
        foreach (var sourcePath in sourceFilePaths)
        {
            var directory = Path.GetDirectoryName(sourcePath);
            while (!string.IsNullOrWhiteSpace(directory))
            {
                // 同一个祖先会被上千个文件各走到一次，已经量过就别重复 stat。
                if (!stamps.ContainsKey(directory))
                {
                    stamps[directory] = DescribeDirectoryStamp(directory);
                }

                var parent = Path.GetDirectoryName(directory);
                if (string.IsNullOrWhiteSpace(parent) ||
                    string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                directory = parent;
            }
        }

        // 已知的素材源根：整棵目录树都进快照。这样连「空目录里新增文件」也能发现
        // —— 新增文件只改那一层目录的 mtime，它的父目录不会变。
        foreach (var root in GetPlanSourceDirectoryRoots(context).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            stamps[root] = DescribeDirectoryStamp(root);
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            {
                stamps[directory] = DescribeDirectoryStamp(directory);
            }
        }

        if (Directory.Exists(context.TargetContentFolderPath))
        {
            foreach (var directory in Directory.EnumerateDirectories(
                context.TargetContentFolderPath,
                "*",
                SearchOption.AllDirectories))
            {
                stamps[directory] = DescribeDirectoryStamp(directory);
            }
        }

        return stamps;
    }

    /// <summary>
    /// 会影响同步计划、但不属于「导入素材」的源根。
    ///
    /// <para>只覆盖会进计划的目录：素材分类、立绘（含图层与预览）、章节、项目语音。
    /// 「源文件」「函数」「项目图标」这些同步脚本不读，不把它们算进来，免得白清缓存。</para>
    /// </summary>
    private static IEnumerable<string> GetPlanSourceDirectoryRoots(UnrealSyncContext context)
    {
        var assetLibrary = context.AssetLibrary;
        yield return GetBackgroundFolderPath(assetLibrary);
        yield return GetPropImageFolderPath(assetLibrary);
        yield return GetMusicFolderPath(assetLibrary);
        yield return GetAmbientSoundFolderPath(assetLibrary);
        yield return GetSoundEffectFolderPath(assetLibrary);
        yield return GetVideoFolderPath(assetLibrary);
        yield return GetCharacterFolderPath(assetLibrary);
        yield return GetChaptersFolderPath(context.Project);
        yield return GetProjectVoiceFolderPath(context.Project);
    }

    private static string DescribeDirectoryStamp(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.GetLastWriteTimeUtc(directory).Ticks.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 计划还依赖一批**不是导入素材**的 JSON：角色名 / 颜色、章节的 story.document、
    /// 语音映射、语种列表。它们改了不会动任何素材文件，
    /// 也就不会出现在 ComputeSourceHashes 里；不把它们纳进指纹，复用的计划就会漏掉这些改动。
    /// </summary>
    private static void AddPlanMetadataFingerprints(
        UnrealSyncContext context,
        Dictionary<string, string> localFingerprints)
    {
        AddJsonTreeFingerprints(localFingerprints, GetChaptersFolderPath(context.Project));
        AddJsonTreeFingerprints(localFingerprints, GetCharacterFolderPath(context.AssetLibrary));

        var projectTools = Path.Combine(context.Project.Path, ToolsFolderName);
        AddFileFingerprint(localFingerprints, Path.Combine(projectTools, "story.voice-map.json"));
        AddFileFingerprint(localFingerprints, Path.Combine(projectTools, "voice.settings.json"));
        // ⚠️ 刻意**不**收 project.meta.json / asset-library.meta.json：同步台每次点检测 /
        // 同步都会重写一次 project.meta.json（哪怕内容没变，LastEditedAt 也会变），
        // 收进来会让复用永远不成立。它里面会影响计划的那几个字段（项目代号、小预览开关）
        // 由窗口的复用钥匙 BuildReusablePlanKey 从内存里的 Project / AssetLibrary 比对。
    }

    /// <summary>把一棵目录树里的 JSON 都记进指纹（角色 / 章节里的元数据文件）。</summary>
    private static void AddJsonTreeFingerprints(Dictionary<string, string> fingerprints, string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return;
        }

        foreach (var filePath in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            fingerprints[filePath] = DescribeSourceFingerprint(filePath);
        }
    }

    /// <summary>
    /// 记一个文件指纹。**文件不存在也记一笔空串** —— 计划建立时没有、之后才出现的文件
    /// 同样会让计划过期（例如第一次配置语种）。
    /// </summary>
    private static void AddFileFingerprint(Dictionary<string, string> fingerprints, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        fingerprints[filePath] = DescribeSourceFingerprint(filePath);
    }

    /// <summary>
    /// 上一次算好的计划现在还能不能直接用。
    ///
    /// <para><b>这是唯一决定"要不要重算"的判据，必须保守</b>：任何一个源文件 / 计划依赖的
    /// 元数据文件的长度或时间戳变了、任何一个相关目录的写入时间变了，就返回 false 走完整重算。
    /// 反向的代价（多算一次计划）是一两秒，正向错了的代价是"按过期的计划去删改资产"，
    /// 两者不对等 —— 所以这里只允许"确定没变"才复用。</para>
    /// </summary>
    public static bool IsPlanReusable(UnrealSyncChangePlan plan)
    {
        foreach (var (path, fingerprint) in plan.LocalFileFingerprints)
        {
            if (!string.Equals(DescribeSourceFingerprint(path), fingerprint, StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (var (directory, stamp) in plan.DirectoryStamps)
        {
            if (!string.Equals(DescribeDirectoryStamp(directory), stamp, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return plan.LocalFileFingerprints.Count > 0;
    }

    /// <summary>
    /// 剧情表**资产本身**被人动过没有。
    ///
    /// <para>CSV 改没改归 <see cref="SourceFileNeedsAssetUpdate"/> 管，这里只管另一头：
    /// 表可能在编辑器里点过「重新导入」、手工改过几行、或者被别的版本覆盖过 ——
    /// 那种时候 CSV 一个字都没变，只看源哈希会一直跳过，而表里的索引早就不是 CSV 那份了。</para>
    ///
    /// <para>没有指纹（老状态 / 新加的表）一律当成"被动过"：宁可多写一次，
    /// 也不要让一张对不上的表冒充已经同步过。</para>
    /// </summary>
    private static bool StoryTableAssetChanged(
        UnrealSyncContext context,
        string tableAsset,
        UnrealSyncState state)
    {
        var tableFilePath = AssetObjectPathToFilePath(context, tableAsset);
        if (!File.Exists(tableFilePath))
        {
            return true;
        }

        if (!state.StoryTableAssetHashes.TryGetValue(tableAsset, out var previousHash) ||
            string.IsNullOrWhiteSpace(previousHash))
        {
            return true;
        }

        return !string.Equals(ComputeFileHash(tableFilePath), previousHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 算"目标对象路径 → 源文件内容哈希"，顺带产出轻量指纹。
    ///
    /// <para><b>增量</b>：长度和最后写入时间都与上一轮相同，就直接沿用上一轮的哈希，
    /// 文件不用打开；常态同步在这一步只剩 stat。</para>
    ///
    /// <para><b>什么时候不走缓存</b>：没有旧哈希、没有旧指纹、长度或时间戳变了、
    /// 或这是全量同步（<c>forceFullSync</c>）—— 都老老实实读文件重算。</para>
    /// </summary>
    private Dictionary<string, string> ComputeSourceHashes(
        IReadOnlyList<UnrealSyncImportGroup> importGroups,
        IReadOnlyList<UnrealStoryTableSyncEntry> storyTables,
        UnrealSyncState state,
        bool forceFullSync,
        out Dictionary<string, string> fingerprints,
        out Dictionary<string, string> localFingerprints)
    {
        // 先把"哪些源文件要算、算完记到哪个对象路径"列出来，再统一跑。
        // 顺序固定（导入组的顺序 + 剧情表顺序），最后按这个顺序回填字典 ——
        // 这样状态文件里的键顺序不会因为并行完成的先后而抖动。
        var work = new List<(string ObjectPath, string SourcePath)>();
        foreach (var group in importGroups)
        {
            foreach (var sourcePath in group.Files.Where(File.Exists))
            {
                work.Add((BuildAssetObjectPath(group.Destination, sourcePath), sourcePath));
            }
        }

        foreach (var table in storyTables.Where(table => File.Exists(table.CsvPath)))
        {
            work.Add((table.TableAsset, table.CsvPath));
        }

        fingerprints = new Dictionary<string, string>(work.Count, StringComparer.OrdinalIgnoreCase);
        localFingerprints = new Dictionary<string, string>(work.Count, StringComparer.OrdinalIgnoreCase);
        if (work.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var hashes = new Dictionary<string, string>(work.Count, StringComparer.OrdinalIgnoreCase);
        var pending = new List<(string ObjectPath, string SourcePath)>(work.Count);
        foreach (var item in work)
        {
            var fingerprint = DescribeSourceFingerprint(item.SourcePath);
            fingerprints[item.ObjectPath] = fingerprint;
            localFingerprints[item.SourcePath] = fingerprint;

            // 快速通道：指纹没变 = 文件没动过，内容哈希直接沿用。
            // forceFullSync 时整条通道关掉 ——「全部重新同步」的语义就是不信任何缓存。
            if (!forceFullSync &&
                fingerprint.Length > 0 &&
                state.SourceFingerprints.TryGetValue(item.ObjectPath, out var previousFingerprint) &&
                string.Equals(previousFingerprint, fingerprint, StringComparison.Ordinal) &&
                state.SourceHashes.TryGetValue(item.ObjectPath, out var previousHash) &&
                !string.IsNullOrWhiteSpace(previousHash))
            {
                hashes[item.ObjectPath] = previousHash;
                continue;
            }

            pending.Add(item);
        }

        if (pending.Count > 0)
        {
            // 有上限的并行：瓶颈在磁盘 I/O 与 SHA-256 的 CPU 开销之间，
            // 线程开太多会在机械盘 / 网络盘上互相争抢；上限取 8。
            var computed = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(
                pending,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8) },
                item => computed[item.ObjectPath] = ComputeFileSha256Hex(item.SourcePath));

            // 按 work 的顺序回填：JSON 里字典的键顺序跟这里一致，
            // 状态文件不会因为并行完成次序不同而每次写出不同的排列。
            foreach (var item in pending)
            {
                if (computed.TryGetValue(item.ObjectPath, out var hash))
                {
                    hashes[item.ObjectPath] = hash;
                }
            }
        }

        return hashes;
    }

    /// <summary>
    /// 源文件的轻量指纹：<c>长度|最后写入时间(UTC ticks)</c>。
    ///
    /// <para>读不到（被占用 / 刚被删）就返回空串 —— 空串永远不命中缓存，等于强制重算。</para>
    /// </summary>
    private static string DescribeSourceFingerprint(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return string.Empty;
            }

            return string.Concat(
                info.Length.ToString(CultureInfo.InvariantCulture),
                "|",
                info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static string ComputeFileSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
