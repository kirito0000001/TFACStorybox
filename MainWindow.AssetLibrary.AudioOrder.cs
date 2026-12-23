using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 音频三类的"顺序落地"：音乐 → <c>BGM</c> 列、环境音 → <c>Scene</c> 列、
/// 特殊音效 → 函数串里的 <c>Scene_n</c>（它不在剧情列里，见 SyncSoundEffectIndexes）。
/// 三类共用同一套动作，只差"列名 + 用哪个同步方法"：
/// 位置映射 → 记证据日志 → 按新顺序重命名 → 同步所有相关章节 → 重铺界面。
/// </summary>
public sealed partial class MainWindow
{
    private async Task ApplyAudioOrderAsync(
        AudioAssetKind kind,
        IReadOnlyList<string> orderedPaths,
        IReadOnlyList<string>? beforeOrderedPathsOverride = null)
    {
        if (_currentAssetLibrary is null || orderedPaths.Count == 0)
        {
            return;
        }

        var library = _currentAssetLibrary;
        // 最后一道保险：BGM / 环境音的「无声音」必须留在最前面。
        orderedPaths = DefaultAssetService.NormalizeDefaultOrder(orderedPaths);

        var folderPath = GetAudioFolderPath(library, kind);
        var assetLabel = AudioAssetService.GetDisplayName(kind);

        // 映射按**位置**算（剧情里的 BGM / Scene / Scene_n 都是位置），
        // 旧位置 = 改名之前 GetFilePaths 的下标，新位置 = 这次顺序里的下标。
        // 「创建副本」时副本是刚复制的，必须传入**复制前**的列表，否则映射会把副本
        // 当成本来就存在，后面所有 Scene_n 都不会后移。
        var beforeOrderedPaths = beforeOrderedPathsOverride ?? AudioAssetService.GetFilePaths(folderPath);
        var indexRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, orderedPaths);
        var oldLabels = BuildPositionalLabelMaps(beforeOrderedPaths, orderedPaths).OldLabels;
        LogAssetIndexRemapEvidence(assetLabel, beforeOrderedPaths, orderedPaths);

        // 播放中的文件会被占用，而且重命名后路径也变了：先停掉，避免改名/同步失败。
        if (_playingMusicPath is not null &&
            beforeOrderedPaths.Any(path => PathsEqual(path, _playingMusicPath)))
        {
            ReleaseBgmPlayerSource();
            _playingMusicPath = null;
        }

        SetAudioNormalizing(kind, true);
        try
        {
            await Task.Run(() => _audioAssetService.NormalizeFiles(kind, folderPath, orderedPaths));
        }
        finally
        {
            SetAudioNormalizing(kind, false);
        }

        // 身份指纹/缓存/原始版都要用**重命名之后**的名字；传进去的 orderedPaths 还是旧名。
        var finalOrderedPaths = AudioAssetService.GetFilePaths(folderPath);
        var newLabels = finalOrderedPaths
            .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
            .ToDictionary(item => item.index, item => item.Name);
        MigrateAudioMetadataForOrder(library, kind, beforeOrderedPaths, finalOrderedPaths, orderedPaths);

        AssetIndexSyncResult syncResult;
        if (kind == AudioAssetKind.SoundEffect)
        {
            syncResult = await SyncStorySoundEffectIndexesWithProgressAsync(
                library,
                indexRemap,
                oldLabels,
                newLabels,
                finalOrderedPaths.Count);
        }
        else
        {
            var isMusic = kind == AudioAssetKind.Music;
            syncResult = await SyncStoryGlobalAssetIndexesWithProgressAsync(
                library,
                assetLabel,
                isMusic ? "BGM" : "Scene",
                indexRemap,
                oldLabels,
                newLabels,
                finalOrderedPaths.Count);
        }

        TouchAssetLibraryLastEditedAt(library);
            var shouldRefreshBrowser =
                AssetBrowserHost is not null &&
                IsCurrentAssetLibrary(library) &&
                IsCurrentAudioCategory(kind) &&
                !IsAssetDetailLayerOnTop;
        if (shouldRefreshBrowser)
        {
            FillAssetBrowserWithAudio(AssetBrowserHost!, kind, library);
        }

        RequestDelayedRefresh();
        if (syncResult.ChangedCsvCount > 0)
        {
            AppendLog(LogKind.Info, $"已同步 {syncResult.ChangedCsvCount} 个章节 CSV 的{assetLabel}索引。");
        }

        AppendLog(LogKind.User, $"已调整{assetLabel}顺序并触发自动命名。");
    }

    /// <summary>
    /// 音频三类规范化：建目录并按 <see cref="AudioAssetService.GetFilePaths"/> 的顺序重命名。
    /// 不含界面填充，也不触发索引同步（重命名不改变位置）。
    /// </summary>
    private async Task NormalizeAudioKindAsync(AssetLibraryInfo assetLibrary, AudioAssetKind kind)
    {
        var folderPath = GetAudioFolderPath(assetLibrary, kind);
        Directory.CreateDirectory(folderPath);

        if (IsAudioNormalizing(kind))
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        var beforeTagPaths = AudioAssetService.GetFilePaths(folderPath);
        SetAudioNormalizing(kind, true);
        try
        {
            await Task.Run(() => _audioAssetService.NormalizeFiles(kind, folderPath));
        }
        finally
        {
            SetAudioNormalizing(kind, false);
        }

        var normalizeMilliseconds = watch.ElapsedMilliseconds;
        var migrateWatch = Stopwatch.StartNew();
        var afterTagPaths = AudioAssetService.GetFilePaths(folderPath);
        // 规范化也会改名，标签、响度缓存和原始版按新旧顺序一起迁移。
        MigrateAudioMetadataForOrder(assetLibrary, kind, beforeTagPaths, afterTagPaths, beforeTagPaths);
        AppendLog(
            LogKind.Info,
            $"[性能] 音频规整 {AudioAssetService.GetDisplayName(kind)}：规范化 {normalizeMilliseconds} ms / 元数据迁移 {migrateWatch.ElapsedMilliseconds} ms（{beforeTagPaths.Count} → {afterTagPaths.Count} 个文件）");
    }
}
