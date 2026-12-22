using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private async Task ApplyVideoOrderAsync(IReadOnlyList<string> orderedPaths)
    {
        var library = _currentAssetLibrary;
        if (library is null || orderedPaths.Count == 0)
        {
            return;
        }

        var folderPath = GetVideoFolderPath(library);
        var beforePaths = VideoAssetService.GetFilePaths(folderPath);
        var oldPosters = orderedPaths
            .Select(path => VideoAssetService.GetPosterCachePath(path))
            .ToList();
        var indexRemap = BuildPositionalAssetIndexRemap(beforePaths, orderedPaths);
        var oldLabels = BuildPositionalLabelMaps(beforePaths, orderedPaths).OldLabels;
        LogAssetIndexRemapEvidence("视频", beforePaths, orderedPaths);
        List<string> afterPaths = [];
        var metadataFailed = false;
        SetVoiceBusyOverlay(true, "正在调整视频顺序…");
        try
        {
            try
            {
                afterPaths = await Task.Run(() =>
                {
                    new VideoAssetService().NormalizeFiles(folderPath, orderedPaths);
                    return VideoAssetService.GetFilePaths(folderPath);
                });
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "视频顺序调整失败",
                    "错误详情已写入 Log。",
                    error,
                    $"调整视频顺序失败：{Path.GetFileName(folderPath)}");
                return;
            }

            try
            {
                await Task.Run(() => MigrateVideoMetadataByOrder(
                    library,
                    beforePaths,
                    orderedPaths,
                    afterPaths,
                    orderedPaths));
            }
            catch (Exception error)
            {
                metadataFailed = true;
                ToolboxLog.Warn($"调整视频顺序后迁移配套数据失败：{folderPath}", error);
            }

            for (var index = 0; index < Math.Min(orderedPaths.Count, afterPaths.Count); index++)
            {
                if (!PathsEqual(orderedPaths[index], afterPaths[index]))
                {
                    DeleteCachedPoster(oldPosters[index]);
                }
            }
        }
        finally
        {
            SetVoiceBusyOverlay(false);
        }

        var newLabels = afterPaths
            .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
            .ToDictionary(item => item.index, item => item.Name);
        var syncResult = await SyncStoryVideoIndexesWithProgressAsync(
            library,
            indexRemap,
            oldLabels,
            newLabels,
            afterPaths.Count);

        TouchAssetLibraryLastEditedAt(library);
        if (IsCurrentAssetLibrary(library) &&
            string.Equals(_currentAssetCategoryKey, "videos", StringComparison.OrdinalIgnoreCase) &&
            AssetBrowserHost is not null)
        {
            FillAssetBrowserWithVideos(AssetBrowserHost, library);
        }

        if (IsCurrentAssetLibrary(library))
        {
            RequestDelayedRefresh();
        }

        var syncNote = syncResult.ChangedCsvCount > 0
            ? $"已同步 {syncResult.ChangedCsvCount} 个章节的 MedPlay 索引。"
            : string.Empty;
        if (metadataFailed)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "视频顺序已调整",
                $"{afterPaths.Count} 个文件。{syncNote}部分配套数据迁移失败（详见 Log）。",
                logMessage: $"已调整视频顺序但配套数据未完全迁移：{afterPaths.Count} 个文件");
        }
        else
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "视频顺序已调整",
                $"{afterPaths.Count} 个文件。{syncNote}",
                logMessage: $"已调整视频顺序：{afterPaths.Count} 个文件"
                    + (syncResult.ChangedCsvCount > 0 ? $"，已同步 {syncResult.ChangedCsvCount} 个章节的 MedPlay 索引" : string.Empty));
        }
    }
}
