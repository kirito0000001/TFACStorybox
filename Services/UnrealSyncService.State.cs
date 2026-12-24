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

    public UnrealSyncState ReadState(UnrealSyncContext context)
    {
        var path = GetUnrealSyncStatePath(context);
        var projectPath = NormalizeTargetProjectPath(context.UnrealProjectPath);
        if (!File.Exists(path))
        {
            return new UnrealSyncState { UnrealProjectPath = projectPath };
        }

        try
        {
            var state = JsonSerializer.Deserialize<UnrealSyncState>(File.ReadAllText(path)) ?? new UnrealSyncState();
            // JSON 反序列化出来的字典用的是默认比较器（区分大小写），
            // 与模型里声明的 OrdinalIgnoreCase 不一致；对象路径、图集名都要求大小写不敏感。
            // 老状态里缺少的字段在这里一并补成空表：读取方不再各自判空。
            state.SourceHashes = EnsureCaseInsensitiveMap(state.SourceHashes);
            state.SourceFingerprints = EnsureCaseInsensitiveMap(state.SourceFingerprints);
            state.StoryTableAssetHashes = EnsureCaseInsensitiveMap(state.StoryTableAssetHashes);
            state.AtlasHashes = EnsureCaseInsensitiveMap(state.AtlasHashes);
            if (string.IsNullOrWhiteSpace(state.UnrealProjectPath) ||
                !string.Equals(
                    NormalizeTargetProjectPath(state.UnrealProjectPath),
                    projectPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                // 这些哈希只对写出它们的那个工程有效。换工程项目（或旧状态根本没记录）
                // 时全部清空，让下一轮按当前工程重新导入/覆盖，而不是沿用旧工程的账。
                state.UnrealProjectPath = projectPath;
                state.LustrationHash = null;
                state.PortraitsHash = null;
                state.VoiceMapsHash = null;
                state.StoryBranchesHash = null;
                state.StoryBranchesAssetHash = null;
                state.SourceHashes = EnsureCaseInsensitiveMap(null);
                state.SourceFingerprints = EnsureCaseInsensitiveMap(null);
                state.StoryTableAssetHashes = EnsureCaseInsensitiveMap(null);
                state.AtlasHashes = EnsureCaseInsensitiveMap(null);
            }
            return state;
        }
        catch (IOException error)
        {
            throw new IOException($"读取同步状态失败：{path}", error);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"同步状态文件内容损坏：{path}", error);
        }
    }

    private static Dictionary<string, string> EnsureCaseInsensitiveMap(Dictionary<string, string>? source)
    {
        if (source is not null && ReferenceEquals(source.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            return source;
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source is not null)
        {
            foreach (var (key, value) in source)
            {
                map[key] = value;
            }
        }

        return map;
    }

    private static string NormalizeTargetProjectPath(string unrealProjectPath) =>
        Path.GetFullPath(unrealProjectPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// 记下"同步到哪了"。
    ///
    /// ⚠️ **部分成功也要记** —— 这是这份状态最要紧的一条语义。
    ///
    /// 以前只有整次全部成功才写（看调用点那个 if），而那意味着：只要有一项没过，
    /// 下次就把**全部**重新导一遍。用户 2026-10-13 的原话是「每次都要全量导入」——
    /// 368 个素材每次重导几分钟，而其中绝大多数上一次就已经导好了。
    ///
    /// 所以现在按「这次确实成功了的」来记：
    /// - **导入**：只记复扫里 Ok 的那些，failedImportObjectPaths 里的排除掉；
    /// - **数据表**：只有本次表数量对得上时才记（tablesComplete），否则保留旧值下次重来；
    /// - **那几个整段哈希**（立绘 / 预览 / 索引表 / 语音映射 / 剧情分支）：
    ///   只有整次成功才更新 —— 它们对应的是"改一处、整段重写"的操作，
    ///   做一半就记下来会让失败的那段**永远补不上**。
    /// - **旧键**：失败 / 取消时全部保留（失败的导入本身除外，下一轮必须重试）；
    ///   整次成功时也只清掉已经不在本轮待清理名单里的旧键 —— 被引用而跳过清理的
    ///   资产还要留在 "清理白名单" 里，直到真正删掉。
    ///
    /// 一句话：**成功的别重做，失败的别漏掉。**
    /// </summary>
    public void WriteState(
        UnrealSyncContext context,
        UnrealSyncChangePlan changePlan,
        IReadOnlyCollection<string>? failedImportObjectPaths = null,
        bool tablesComplete = true,
        bool wholeRunSucceeded = true)
    {
        var statePath = GetUnrealSyncStatePath(context);
        var state = ReadState(context);
        state.StateVersion = CurrentUnrealSyncStateVersion;
        state.LastSyncedAt = DateTimeOffset.Now;
        state.UnrealProjectPath = NormalizeTargetProjectPath(context.UnrealProjectPath);

        if (wholeRunSucceeded)
        {
            state.LustrationHash = changePlan.LustrationHash;
            // 图集成员哈希跟着立绘那一段一起写：它们描述的是同一件事
            // （"这一轮的立绘素材长什么样"），分开更新会出现
            // "内容哈希是新的、图集哈希还是旧的"，下一轮就白白重打一次。
            state.AtlasHashes = changePlan.AtlasHashes.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.OrdinalIgnoreCase);
            state.PortraitsHash = changePlan.PortraitsHash;
            state.VoiceMapsHash = changePlan.VoiceMapsHash;
            state.StoryBranchesHash = changePlan.StoryBranchesHash;
            var storyBranchAssetPath = UnrealObjectPathToContentFilePath(context, StoryBranchDataTableAssetPath);
            state.StoryBranchesAssetHash = File.Exists(storyBranchAssetPath)
                ? ComputeFileHash(storyBranchAssetPath)
                : string.Empty;
        }
        // 整段哈希不更新时**保持旧值**（ReadState 已经把旧状态读回来了）——
        // 下次检测会发现它们还是"变了"，于是那几段会重来一遍。这正是我们要的。

        // 哪些不记：这次复扫明确失败了的导入。
        var failed = failedImportObjectPaths is null || failedImportObjectPaths.Count == 0
            ? null
            : new HashSet<string>(failedImportObjectPaths, StringComparer.OrdinalIgnoreCase);
        // ⚠️ 这些项在第一轮里被跳过之后，**绝不能再从 changePlan.SourceHashes 里补回来**。
        // 旧实现有一段对所有非表键的 TryAdd，把刚判失败的导入又签成了"已同步"；
        // 下一轮看到目标存在、哈希又相等，就永久漏导了（2026-12-24 审计确认）。

        // 数据表没全过时，把表那几条也排除掉（它们的键就是表的资产路径）。
        HashSet<string>? incompleteTables = null;
        if (!tablesComplete && changePlan.StoryTables.Count > 0)
        {
            incompleteTables = new HashSet<string>(
                changePlan.StoryTables.Select(table => table.TableAsset),
                StringComparer.OrdinalIgnoreCase);
        }

        var writtenSourceHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var allStoryTableKeys = new HashSet<string>(changePlan.AllStoryTableAssets, StringComparer.OrdinalIgnoreCase);
        var writtenStoryTableKeys = new HashSet<string>(changePlan.StoryTableWriteAssets, StringComparer.OrdinalIgnoreCase);
        foreach (var (objectPath, hash) in changePlan.SourceHashes)
        {
            if (failed?.Contains(objectPath) == true || incompleteTables?.Contains(objectPath) == true)
            {
                continue;
            }

            // 剧情表：**只有这一轮真写过才记账**。
            //
            // 以前这里不分写没写，把计划时算好的源哈希整体覆盖进状态 —— 于是"没写的表"
            // 也被签成了已同步。下一轮 SourceFileNeedsAssetUpdate 拿状态里的哈希和
            // 当前 CSV 一比，永远相等，那张表从此再也不会被写。
            // 2026-12-04 那张 WHK-M1-00：367 行里 208 行的背景索引对不上，起因就是这个。
            //
            // ⚠️ 但"这轮跳过的表"**不能删掉旧记录** —— 只能不更新。
            // 删掉等于把它降级成"从来没同步过"，下一轮必然全量重写；
            // 而它一旦写了，刚才写过的那批又因为被跳过被删账……
            // 两边对调，每同步一次就无谓重写一半的表（2026-12-05 实测：73 张里
            // 36 写、37 跳过，下一轮正好翻个个儿）。
            // 正确语义就一条：**这一轮没写的，一切都保持原样。**
            if (allStoryTableKeys.Contains(objectPath) && !writtenStoryTableKeys.Contains(objectPath))
            {
                continue;
            }

            writtenSourceHashes[objectPath] = hash;
        }

        foreach (var tableAsset in changePlan.AllStoryTableAssets)
        {
            if (writtenStoryTableKeys.Contains(tableAsset))
            {
                continue;
            }

            if (state.SourceHashes.TryGetValue(tableAsset, out var keptHash) && !string.IsNullOrWhiteSpace(keptHash))
            {
                writtenSourceHashes[tableAsset] = keptHash;
            }
        }

        // 失败 / 取消时保留所有旧键（失败的那个导入本身除外，下一轮必须重试）；
        // 成功时只保留仍在待清理名单里的旧键 —— 被引用而跳过清理的资产还要靠它
        // 继续留在 Scene_Effect 的清理白名单里，直到某轮真删掉、下一轮计划不再包含它。
        var pendingDeleteObjectPaths = changePlan.DeleteGroups
            .SelectMany(group => group.Assets)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var preserveAllOldKeys = !wholeRunSucceeded || !tablesComplete;
        foreach (var (objectPath, hash) in state.SourceHashes)
        {
            if (failed?.Contains(objectPath) == true)
            {
                continue;
            }

            if (preserveAllOldKeys || pendingDeleteObjectPaths.Contains(objectPath))
            {
                writtenSourceHashes.TryAdd(objectPath, hash);
            }
        }

        state.SourceHashes = writtenSourceHashes;

        // 指纹跟着哈希走：只有当记账的哈希就是本轮计划算出来的那份时，
        // 才能用当前计划的指纹；否则（保留的旧键 / 未写入的表）必须沿用旧指纹。
        // 用新指纹配旧哈希会让下一轮指纹命中、直接沿用旧哈希，失败项永远补不上。
        var writtenFingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (objectPath, hash) in writtenSourceHashes)
        {
            if (changePlan.SourceHashes.TryGetValue(objectPath, out var planHash) &&
                string.Equals(planHash, hash, StringComparison.OrdinalIgnoreCase) &&
                changePlan.SourceFingerprints.TryGetValue(objectPath, out var planFingerprint) &&
                !string.IsNullOrWhiteSpace(planFingerprint))
            {
                writtenFingerprints[objectPath] = planFingerprint;
                continue;
            }

            if (state.SourceFingerprints.TryGetValue(objectPath, out var previousFingerprint) &&
                !string.IsNullOrWhiteSpace(previousFingerprint))
            {
                writtenFingerprints[objectPath] = previousFingerprint;
            }
        }

        state.SourceFingerprints = writtenFingerprints;

        // 表资产的指纹：只在这一轮真把表写完时更新。
        // 没写完就记账，下次比对会以为"表是新的"，等于又给自己签了一张空头支票。
        if (wholeRunSucceeded && tablesComplete)
        {
            foreach (var tableAsset in changePlan.StoryTableWriteAssets)
            {
                var tableFilePath = AssetObjectPathToFilePath(context, tableAsset);
                if (File.Exists(tableFilePath))
                {
                    state.StoryTableAssetHashes[tableAsset] = ComputeFileHash(tableFilePath);
                }
            }
        }
        // 状态是下一轮「哪些已同步」的唯一依据：写一半崩溃会让整个素材库回落成全量重导。
        AtomicFileWriter.WriteAllText(statePath, JsonSerializer.Serialize(state, _jsonOptions));
    }

    /// <summary>
    /// 同步**没走完**（崩溃 / 取消）时，按磁盘证据把「这一轮确实写进去了的」记进状态。
    ///
    /// 为什么需要它：正常路径靠结果文件里的复扫报告判定成功项；可编辑器一崩，
    /// 结果文件根本没有，WriteState 那段就执行不到 —— 这一轮已经导好的东西全部作废，
    /// 下次检测又原样重来一遍（2026-11-03 实测：状态停在 10/16，之后每次失败都从零开始）。
    ///
    /// 判据只有一条：**目标 .uasset 的修改时间不早于这次运行开始**。
    /// 不用「文件存在」—— 存在只能说明历史上导过，不能说明这一轮导成功。
    /// 留 3 秒余量，避开时间戳精度与启动耗时。
    ///
    /// 返回记下的条数，供日志说明。
    /// </summary>
    public int RecordImportsWrittenSince(
        UnrealSyncContext context,
        UnrealSyncChangePlan changePlan,
        DateTime startedAtUtc)
    {
        var threshold = startedAtUtc.AddSeconds(-1);
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in changePlan.ImportGroups)
        {
            foreach (var file in group.Files)
            {
                planned.Add(BuildAssetObjectPath(group.Destination, file));
            }
        }

        foreach (var table in changePlan.StoryTables)
        {
            if (!string.IsNullOrWhiteSpace(table.TableAsset))
            {
                planned.Add(table.TableAsset);
            }
        }

        if (planned.Count == 0)
        {
            return 0;
        }

        var written = new List<string>();
        var notWritten = new List<string>();
        foreach (var objectPath in planned)
        {
            var filePath = AssetObjectPathToFilePath(context, objectPath);
            var wasWrittenThisRun =
                File.Exists(filePath) && File.GetLastWriteTimeUtc(filePath) >= threshold;
            (wasWrittenThisRun ? written : notWritten).Add(objectPath);
        }

        if (written.Count == 0)
        {
            return 0;
        }

        // tablesComplete 传 true：表的成败已经逐张体现在 notWritten 里，
        // 别再让 WriteState 用「整段作废」那条粗规则把它们一次性全丢掉。
        WriteState(context, changePlan, notWritten, tablesComplete: true, wholeRunSucceeded: false);
        return written.Count;
    }
}
