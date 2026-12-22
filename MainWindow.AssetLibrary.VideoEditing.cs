using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>素材库改动后的统一收尾：刷新当前分类并记最后编辑时间。</summary>
    private void RefreshVideoLibraryAfterEdit(AssetLibraryInfo library)
    {
        TouchAssetLibraryLastEditedAt(library);
        if (!IsCurrentAssetLibrary(library))
        {
            return;
        }

        RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        RequestDelayedRefresh();
    }

    private async Task<string?> RenameVideoAsync(string videoPath)
    {
        var library = _currentAssetLibrary;
        if (library is null || !File.Exists(videoPath))
        {
            return null;
        }

        var parsed = VideoAssetService.ParseFileName(videoPath);
        var code = VideoAssetService.GetBaseCode(videoPath);
        var extension = Path.GetExtension(videoPath);
        var remarkInput = await TwoPartRemarkDialog.ShowAsync(
            RootGrid.XamlRoot,
            "重命名视频",
            parsed.Remark,
            remark => string.IsNullOrWhiteSpace(remark)
                ? $"{code}{extension}"
                : $"{code}_{remark}{extension}",
            "例如：Opening",
            "例如：开场动画");
        if (string.IsNullOrWhiteSpace(remarkInput) || !File.Exists(videoPath))
        {
            return null;
        }

        if (!IsCurrentAssetLibrary(library))
        {
            return null;
        }

        var folderPath = GetVideoFolderPath(library);
        var beforePaths = VideoAssetService.GetFilePaths(folderPath);
        var oldPosterPath = VideoAssetService.GetPosterCachePath(videoPath);
        string? updatedPath;
        Exception? metadataError = null;
        try
        {
            updatedPath = await Task.Run(() =>
            {
                var renamedPath = new VideoAssetService().UpdateRemark(folderPath, videoPath, remarkInput);
                if (renamedPath is null)
                {
                    return null;
                }

                var afterPaths = VideoAssetService.GetFilePaths(folderPath);
                try
                {
                    MigrateVideoMetadataByOrder(library, beforePaths, beforePaths, afterPaths, null);
                }
                catch (Exception error)
                {
                    metadataError = error;
                    ToolboxLog.Warn($"视频重命名后迁移配套数据失败：{Path.GetFileName(videoPath)}", error);
                }

                return renamedPath;
            });
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "视频重命名失败",
                Path.GetFileName(videoPath),
                error,
                $"重命名视频失败：{Path.GetFileName(videoPath)}");
            return null;
        }

        if (updatedPath is null)
        {
            return null;
        }

        if (!PathsEqual(videoPath, updatedPath))
        {
            DeleteCachedPoster(oldPosterPath);
        }

        RefreshVideoLibraryAfterEdit(library);

        if (metadataError is not null)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "视频已重命名",
                "名称已改，但部分配套数据迁移失败（详见 Log）。",
                metadataError,
                $"已重命名视频但配套数据未完全迁移：{Path.GetFileName(videoPath)} → {Path.GetFileName(updatedPath)}");
        }
        else
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "视频已重命名",
                Path.GetFileName(updatedPath),
                logMessage: $"已重命名视频：{Path.GetFileName(videoPath)} → {Path.GetFileName(updatedPath)}");
        }

        return updatedPath;
    }

    private async Task ReplaceVideoAsync(string videoPath)
    {
        var library = _currentAssetLibrary;
        if (library is null || !File.Exists(videoPath))
        {
            return;
        }

        try
        {
            var sourcePath = await PickReplacementFileAsync(VideoAssetService.Extensions, PickerLocationId.VideosLibrary);
            if (sourcePath is null || !VideoAssetService.IsSupportedPath(sourcePath))
            {
                return;
            }

            if (PathsEqual(sourcePath, videoPath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "视频未替换",
                    "选择的文件就是当前视频。",
                    logMessage: $"替换视频失败：选择的文件就是当前视频 {Path.GetFileName(videoPath)}");
                return;
            }

            if (!File.Exists(videoPath) || !IsCurrentAssetLibrary(library))
            {
                return;
            }

            var folderPath = GetVideoFolderPath(library);
            var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
            var oldPosterPath = VideoAssetService.GetPosterCachePath(videoPath);
            AppendLog(
                LogKind.User,
                $"开始替换视频：{Path.GetFileName(videoPath)} ← {Path.GetFileName(sourcePath)}");
            SetVoiceBusyOverlay(true, "正在替换视频…");
            var cleanupFailed = false;
            try
            {
                if (_playingVideoPath is not null && PathsEqual(_playingVideoPath, videoPath))
                {
                    StopVideoPlayback();
                }

                await ReplaceFileAtomicallyAsync(sourcePath, videoPath);
                try
                {
                    await Task.Run(() =>
                    {
                        DeleteVideoOriginal(library, videoPath);
                        var audioOriginal = GetVideoAudioOriginalPath(library, audioPath);
                        if (File.Exists(audioOriginal))
                        {
                            TryDeleteFileToRecycleBin(audioOriginal);
                        }

                        if (File.Exists(audioPath))
                        {
                            try
                            {
                                RecycleBinUtility.DeleteFile(audioPath);
                            }
                            catch (Exception error)
                            {
                                cleanupFailed = true;
                                ToolboxLog.Warn($"替换视频后清理旧音轨失败：{audioPath}", error);
                            }
                        }

                        new BgmLoudnessCacheService().Remove(
                            library.Path,
                            VideoAssetService.AudioTrackCacheKind,
                            Path.GetFileName(audioPath));
                        VideoProbeCacheService.Remove(library, videoPath);
                    });
                }
                catch (Exception cleanupError)
                {
                    cleanupFailed = true;
                    ToolboxLog.Warn($"替换视频后清理旧数据失败：{videoPath}", cleanupError);
                }
            }
            finally
            {
                SetVoiceBusyOverlay(false);
            }

            DeleteCachedPoster(oldPosterPath);
            RefreshVideoLibraryAfterEdit(library);

            ShowFloatingTip(
                cleanupFailed ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                "视频已替换",
                cleanupFailed ? "视频已替换，但旧音轨未能移入回收站（详见 Log）。" : Path.GetFileName(videoPath),
                logMessage: $"已替换视频素材：{Path.GetFileName(videoPath)} ← {Path.GetFileName(sourcePath)}");
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "视频替换失败",
                "错误详情已写入 Log。",
                error,
                $"替换视频失败：{Path.GetFileName(videoPath)}");
        }
    }

    private async Task<bool> DeleteVideoAsync(string videoPath)
    {
        var library = _currentAssetLibrary;
        if (library is null || !File.Exists(videoPath))
        {
            return false;
        }

        var folderPath = GetVideoFolderPath(library);
        var beforePaths = VideoAssetService.GetFilePaths(folderPath);
        var deletedIndex = FindPathIndex(beforePaths, videoPath);
        if (deletedIndex < 0)
        {
            return false;
        }

        List<StoryAssetReference> references;
        try
        {
            references = await Task.Run(() => CollectVideoReferences(library, videoPath));
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "无法统计视频引用",
                "为避免删完后剧情索引错位，这次删除已取消。错误详情已写入 Log。",
                error,
                $"删除视频前统计引用失败：{Path.GetFileName(videoPath)}");
            return false;
        }

        var referenceImpact = BuildAssetReferenceImpactText(
            references,
            "删除后这些函数里的 MedPlay 引用会被移除，不会改播 0 号视频。");
        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "删除视频",
            $"确定删除 {Path.GetFileName(videoPath)} 吗？{referenceImpact}",
            references.Count > 0 ? "删除并处理引用" : "删除",
            "取消",
            PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
        if (!confirmed)
        {
            return false;
        }

        if (!IsCurrentAssetLibrary(library))
        {
            return false;
        }

        var remainingPaths = beforePaths
            .Where(path => !PathsEqual(path, videoPath))
            .ToList();
        var indexRemap = BuildPositionalAssetIndexRemap(beforePaths, remainingPaths);
        var oldLabels = BuildPositionalLabelMaps(beforePaths, remainingPaths).OldLabels;
        LogAssetIndexRemapEvidence("视频（删除）", beforePaths, remainingPaths);

        var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
        var audioOriginal = GetVideoAudioOriginalPath(library, audioPath);
        var oldPosterPath = VideoAssetService.GetPosterCachePath(videoPath);
        List<string> afterPaths = [];
        var metadataFailed = false;
        try
        {
            await Task.Run(() =>
            {
                new VideoAssetService().DeleteAndNormalize(folderPath, videoPath);
                afterPaths = VideoAssetService.GetFilePaths(folderPath);
                DeleteVideoOriginal(library, videoPath);
                if (File.Exists(audioPath))
                {
                    TryDeleteFileToRecycleBin(audioPath);
                }

                if (File.Exists(audioOriginal))
                {
                    TryDeleteFileToRecycleBin(audioOriginal);
                }

                new BgmLoudnessCacheService().Remove(
                    library.Path,
                    VideoAssetService.AudioTrackCacheKind,
                    Path.GetFileName(audioPath));
                VideoProbeCacheService.Remove(library, videoPath);
                try
                {
                    MigrateVideoMetadataByOrder(library, remainingPaths, remainingPaths, afterPaths, null);
                }
                catch (Exception error)
                {
                    metadataFailed = true;
                    ToolboxLog.Warn($"删除视频后迁移配套数据失败：{Path.GetFileName(videoPath)}", error);
                }
            });
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "删除视频失败",
                "错误详情已写入 Log。",
                error,
                $"删除视频失败：{Path.GetFileName(videoPath)}");
            return false;
        }

        DeleteCachedPoster(oldPosterPath);
        var newLabels = afterPaths
            .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
            .ToDictionary(item => item.index, item => item.Name);
        await SyncStoryVideoIndexesWithProgressAsync(
            library,
            indexRemap,
            oldLabels,
            newLabels,
            beforePaths.Count,
            deletedAssetIndex: deletedIndex);

        RefreshVideoLibraryAfterEdit(library);

        var referenceNote = references.Count > 0
            ? $"，已处理 {references.Count} 处剧情引用"
            : string.Empty;
        if (metadataFailed)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "视频已删除",
                $"{Path.GetFileName(videoPath)}{referenceNote}；部分配套数据迁移失败（详见 Log）。",
                logMessage: $"已删除视频但配套数据未完全迁移：{Path.GetFileName(videoPath)}{referenceNote}");
            return true;
        }

        ShowFloatingTip(
            InfoBarSeverity.Success,
            "视频已删除",
            $"{Path.GetFileName(videoPath)}{referenceNote}",
            logMessage: $"已删除视频：{Path.GetFileName(videoPath)}{referenceNote}");
        return true;
    }

    private static void DeleteCachedPoster(string? posterPath)
    {
        if (posterPath is not null)
        {
            TryDeleteFile(posterPath);
        }
    }

    /// <summary>用临时文件同目录替换目标；MediaPlayer 释放句柄需要时间，因此对目标写入做重试。</summary>
    private static async Task ReplaceFileAtomicallyAsync(string sourcePath, string targetPath)
    {
        var directory = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(directory);
        var stagedPath = Path.Combine(directory, $"__mv_replace_{Guid.NewGuid():N}.tmp");
        try
        {
            await Task.Run(() => File.Copy(sourcePath, stagedPath, overwrite: true));
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(stagedPath, targetPath, overwrite: true);
                    return;
                }
                catch (Exception error) when (
                    (error is IOException or UnauthorizedAccessException) && attempt < 5)
                {
                    await Task.Delay(100);
                }
            }
        }
        finally
        {
            TryDeleteFile(stagedPath);
        }
    }
}
