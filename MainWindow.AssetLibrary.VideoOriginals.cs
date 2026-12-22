using System;
using System.Collections.Generic;
using System.IO;
using GalExcleTools.Services;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>
    /// 按“旧路径顺序 → 最终视频路径”统一迁移视频的配套数据：标签、音轨 WAV、视频/音轨原始版、音轨响度缓存和探测缓存。
    /// 位置下标都按同一链一一对应；先搬文件（失败会回滚），再迁标签，避免移动失败时标签先指到不存在的名字。
    /// </summary>
    private void MigrateVideoMetadataByOrder(
        AssetLibraryInfo library,
        IReadOnlyList<string> beforePathsForTags,
        IReadOnlyList<string> orderedOldVideoPaths,
        IReadOnlyList<string> newVideoPaths,
        IReadOnlyList<string>? tagPreNormalizeOrder)
    {
        var folderPath = GetVideoFolderPath(library);
        var fileMoves = new List<(string Source, string Target)>();
        var cacheRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var probeRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var count = Math.Min(orderedOldVideoPaths.Count, newVideoPaths.Count);
        for (var index = 0; index < count; index++)
        {
            var oldVideoPath = orderedOldVideoPaths[index];
            var newVideoPath = newVideoPaths[index];
            if (string.Equals(Path.GetFileName(oldVideoPath), Path.GetFileName(newVideoPath), StringComparison.Ordinal))
            {
                continue;
            }

            probeRenames[oldVideoPath] = newVideoPath;
            var oldAudioPath = VideoAssetService.GetAudioPath(folderPath, oldVideoPath);
            var newAudioPath = VideoAssetService.GetAudioPath(folderPath, newVideoPath);
            if (File.Exists(oldAudioPath))
            {
                fileMoves.Add((oldAudioPath, newAudioPath));
            }

            var oldAudioName = Path.GetFileName(oldAudioPath);
            var newAudioName = Path.GetFileName(newAudioPath);
            if (!string.Equals(oldAudioName, newAudioName, StringComparison.OrdinalIgnoreCase))
            {
                cacheRenames[oldAudioName] = newAudioName;
            }

            var oldVideoOriginal = GetVideoOriginalPath(library, oldVideoPath);
            var newVideoOriginal = GetCurrentVideoOriginalPath(library, newVideoPath);
            if (File.Exists(oldVideoOriginal))
            {
                fileMoves.Add((oldVideoOriginal, newVideoOriginal));
            }

            var oldAudioOriginal = GetVideoAudioOriginalPath(library, oldAudioPath);
            var newAudioOriginal = GetCurrentVideoAudioOriginalPath(library, newAudioPath);
            if (File.Exists(oldAudioOriginal))
            {
                fileMoves.Add((oldAudioOriginal, newAudioOriginal));
            }
        }

        VideoAssetService.MoveFilesTransactional(fileMoves);
        if (cacheRenames.Count > 0)
        {
            new BgmLoudnessCacheService().RenameEntries(
                library.Path,
                VideoAssetService.AudioTrackCacheKind,
                cacheRenames);
        }

        MigrateAssetTagPaths(library, beforePathsForTags, newVideoPaths, tagPreNormalizeOrder);
        VideoProbeCacheService.RenameEntries(library, probeRenames);
    }

    /// <summary>取视频原始版路径：当前结构没有时兼容读取旧的 Derived/Originals/Video。</summary>
    private static string GetVideoOriginalPath(AssetLibraryInfo library, string videoPath)
    {
        var fileName = Path.GetFileName(videoPath);
        var current = GetCurrentVideoOriginalPath(library, videoPath);
        if (library.IsProjectScoped && !File.Exists(current))
        {
            var legacy = Path.Combine(
                WorkspacePathUtility.GetProjectDerivedOriginalsFolderPath(library.ProjectPath!),
                "Video",
                fileName);
            if (File.Exists(legacy))
            {
                return legacy;
            }
        }

        return current;
    }

    /// <summary>视频原始版在当前结构里的固定路径。</summary>
    private static string GetCurrentVideoOriginalPath(AssetLibraryInfo library, string videoPath)
    {
        var root = library.IsProjectScoped
            ? WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(
                library.ProjectPath!,
                "视频")
            : Path.Combine(library.DerivedDataRoot, "VideoOriginals");
        return Path.Combine(root, Path.GetFileName(videoPath));
    }

    /// <summary>取视频音轨原始版路径：当前结构没有时兼容读取旧的 Derived/Originals/VideoAudio。</summary>
    private static string GetVideoAudioOriginalPath(AssetLibraryInfo library, string audioPath)
    {
        var fileName = Path.GetFileName(audioPath);
        var current = GetCurrentVideoAudioOriginalPath(library, audioPath);
        if (library.IsProjectScoped && !File.Exists(current))
        {
            var legacy = Path.Combine(
                WorkspacePathUtility.GetProjectDerivedOriginalsFolderPath(library.ProjectPath!),
                "VideoAudio",
                fileName);
            if (File.Exists(legacy))
            {
                return legacy;
            }
        }

        return current;
    }

    /// <summary>视频音轨原始版在当前结构里的固定路径。</summary>
    private static string GetCurrentVideoAudioOriginalPath(AssetLibraryInfo library, string audioPath)
    {
        var root = library.IsProjectScoped
            ? Path.Combine(
                WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(
                    library.ProjectPath!,
                    "视频"),
                "VideoAudio")
            : Path.Combine(library.DerivedDataRoot, "VideoAudioOriginals");
        return Path.Combine(root, Path.GetFileName(audioPath));
    }

    private static bool BackupVideoOriginal(AssetLibraryInfo library, string videoPath)
    {
        var target = GetVideoOriginalPath(library, videoPath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target))
            {
                File.Copy(videoPath, target);
            }

            return File.Exists(target);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"备份视频原文件失败：{videoPath}", error);
            return false;
        }
    }

    private static void DeleteVideoOriginal(AssetLibraryInfo library, string videoPath)
    {
        TryDeleteFileToRecycleBin(GetVideoOriginalPath(library, videoPath));
    }

    private static bool BackupVideoAudioOriginal(AssetLibraryInfo library, string audioPath)
    {
        var target = GetVideoAudioOriginalPath(library, audioPath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target))
            {
                File.Copy(audioPath, target);
            }

            return File.Exists(target);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"备份视频音轨失败：{audioPath}", error);
            return false;
        }
    }
}
