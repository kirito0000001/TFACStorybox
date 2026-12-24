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
    /// 当前该用哪份图集索引：纯图片模式给空索引，图集模式现场建。
    ///
    /// <para>现场建是**只读磁盘**的（读图层目录和分组结果），没有打包那么贵，
    /// 所以"检测差异"这条只读线路也可以放心调它。</para>
    /// </summary>
    public LustrationAtlasIndex BuildLustrationAtlasIndex(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters)
    {
        return context.LustrationMode == LustrationSyncMode.Atlas
            ? LustrationAtlasIndexBuilder.Build(characters)
            : LustrationAtlasIndex.Empty;
    }

    /// <summary>
    /// 每份图集"成员内容"的哈希：图集名 → 哈希。
    ///
    /// <para>成员排序后再包一层：同一批成员换个遍历顺序不该算变，
    /// 但少一张、多一张、改一张都必须算变。</para>
    /// </summary>
    private static Dictionary<string, string> ComputeAtlasMemberHashes(LustrationAtlasIndex atlasIndex)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in atlasIndex.Groups)
        {
            var builder = new StringBuilder();
            foreach (var path in group.SourcePaths.OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            {
                builder.Append(path).Append('|');
                builder.Append(File.Exists(path) ? ComputeFileHash(path) : "missing");
                builder.Append('\n');
            }

            result[group.AtlasName] = ComputeSha256Hex(builder.ToString());
        }

        return result;
    }

    /// <summary>
    /// 同步前把图集打到缓存里，返回"索引 + 这轮打了什么 + 成员哈希"。
    ///
    /// <para><b>为什么先打包再建计划</b>：导入组要列图集 png，只有打完才有文件；
    /// 而"哪些要打"又要看上一轮的成员哈希。所以顺序固定是：
    /// 建索引 → 比哈希 → 补打变了的 → 再建计划。</para>
    ///
    /// <para>纯图片模式直接返回空：这条分支上不该有任何 Pillow 开销。</para>
    ///
    /// <para><b>装不进一页的合集会让步</b>：图集是把多张贴图并成一张的优化，不是正确性前提。
    /// 一组立绘大到一页放不下时，把这些合集从索引里摘掉、让它们按普通贴图同步，
    /// 并把原因带回去给界面记一条警告 —— 比让整次同步失败合理得多。</para>
    /// </summary>
    public async Task<LustrationAtlasPreparation> PrepareLustrationAtlasesAsync(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        string? configuredPythonPath,
        IProgress<AtlasPackProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (context.LustrationMode != LustrationSyncMode.Atlas)
        {
            return LustrationAtlasPreparation.Empty;
        }

        var atlasIndex = LustrationAtlasIndexBuilder.Build(characters);
        if (atlasIndex.IsEmpty)
        {
            return LustrationAtlasPreparation.Empty;
        }

        var memberHashes = ComputeAtlasMemberHashes(atlasIndex);
        var state = ReadState(context);

        // 要重打的有三类：缓存产物不在了（手删、换机器）、
        // 成员内容跟上一轮同步记下来的哈希不一样、或者目标工程里的精灵缺失。
        var dirty = atlasIndex.Groups
            .Where(group =>
                LustrationAtlasPacker.NeedsRepack(group) ||
                AtlasSpritesMissing(context, group) ||
                !state.AtlasHashes.TryGetValue(group.AtlasName, out var previousHash) ||
                !string.Equals(previousHash, memberHashes[group.AtlasName], StringComparison.OrdinalIgnoreCase))
            .ToList();

        var outcome = dirty.Count == 0
            ? new LustrationAtlasPackOutcome(
                Array.Empty<LustrationAtlasPackResult>(),
                Array.Empty<LustrationAtlasSkip>())
            : await LustrationAtlasPacker.PackAsync(dirty, configuredPythonPath, progress, cancellationToken);

        if (outcome.Skipped.Count == 0)
        {
            return new LustrationAtlasPreparation(atlasIndex, outcome.Packed, memberHashes, outcome.Skipped);
        }

        // 被跳过的合集要从索引里摘掉：它们的成员要退回普通贴图，
        // 否则计划会认为"这些图属于图集"而不再单张导入 —— 结果是数组里指向不存在的精灵。
        var skippedNames = outcome.Skipped
            .Select(item => item.AtlasName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var effectiveIndex = LustrationAtlasIndexBuilder.Build(characters, skippedNames);
        var effectiveHashes = memberHashes
            .Where(pair => !skippedNames.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

        return new LustrationAtlasPreparation(effectiveIndex, outcome.Packed, effectiveHashes, outcome.Skipped);
    }

    /// <summary>
    /// 目标工程里少了这只图集的精灵时也要重打：只缓存 PNG 和成员哈希都在，
    /// 数据资产里的精灵引用就会悬空。重打后脚本会按清单里的帧重新建精灵。
    /// </summary>
    private static bool AtlasSpritesMissing(UnrealSyncContext context, LustrationAtlasGroup group)
    {
        foreach (var ordinal in group.SpriteNames.Keys)
        {
            var spriteObjectPath = group.GetSpriteObjectPath(ordinal);
            if (spriteObjectPath is null ||
                !File.Exists(AssetObjectPathToFilePath(context, spriteObjectPath)))
            {
                return true;
            }
        }

        return false;
    }
}
