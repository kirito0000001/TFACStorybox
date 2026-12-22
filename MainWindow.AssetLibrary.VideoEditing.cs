using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private static readonly ConcurrentDictionary<string, string> VideoEncoderCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>每条视频额外抽一条 WAV 音轨到「视频/音轨」：PC 端视频只有画面，声音要单独播。</summary>
    private async Task<bool> EnsureVideoAudioExtractedAsync(
        AssetLibraryInfo library,
        string videoPath,
        TimeSpan duration,
        double progressStart,
        double progressSpan,
        CancellationToken cancellationToken)
    {
        var folderPath = GetVideoFolderPath(library);
        var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
        if (File.Exists(audioPath))
        {
            if (new FileInfo(audioPath).Length > 44)
            {
                return true;
            }

            TryDeleteFile(audioPath);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var ffmpeg = ResolveFfmpegPathOrNull();
        if (ffmpeg is null)
        {
            AppendLog(LogKind.Warning, $"抽取视频音轨失败：找不到 ffmpeg.exe（{Path.GetFileName(videoPath)}）");
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(audioPath)!);
            var fileName = Path.GetFileName(videoPath);
            var result = await RunProcessWithProgressResultAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1",
                 "-i", videoPath,
                 "-vn", "-c:a", "pcm_s16le", "-ar", "48000",
                 audioPath],
                duration,
                ratio => UpdateGlobalProgress(
                    $"抽取音轨 {ratio * 100:0}%",
                    progressStart + Math.Clamp(ratio * progressSpan, 0d, progressSpan),
                    fileName),
                cancellationToken);
            if (result.ExitCode != 0 ||
                !File.Exists(audioPath) ||
                new FileInfo(audioPath).Length <= 44)
            {
                TryDeleteFile(audioPath);
                AppendLog(
                    LogKind.Warning,
                    $"抽取视频音轨失败：{Path.GetFileName(videoPath)}（{result.StandardError.Trim()}）");
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(audioPath);
            throw;
        }
        catch (Exception error)
        {
            TryDeleteFile(audioPath);
            AppendLog(LogKind.Warning, $"抽取视频音轨失败：{Path.GetFileName(videoPath)}", error);
            return false;
        }
    }

    /// <summary>视频本身必须静音：`-c:v copy -an` 只去音轨，不重编码画面。</summary>
    private async Task<bool> StripVideoAudioAsync(
        string videoPath,
        TimeSpan duration,
        double progressStart,
        double progressSpan,
        CancellationToken cancellationToken)
    {
        var ffmpeg = ResolveFfmpegPathOrNull();
        if (ffmpeg is null)
        {
            AppendLog(LogKind.Warning, $"视频静音失败：找不到 ffmpeg.exe（{Path.GetFileName(videoPath)}）");
            return false;
        }

        var tempDir = CreateOperationTempFolder("VideoSilence");
        try
        {
            Directory.CreateDirectory(tempDir);
            var tempPath = Path.Combine(tempDir, "silent" + Path.GetExtension(videoPath));
            var fileName = Path.GetFileName(videoPath);
            var result = await RunProcessWithProgressResultAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1",
                 "-i", videoPath,
                 "-map", "0:v:0", "-c:v", "copy", "-an",
                 tempPath],
                duration,
                ratio => UpdateGlobalProgress(
                    $"去除音轨 {ratio * 100:0}%",
                    progressStart + Math.Clamp(ratio * progressSpan, 0d, progressSpan),
                    fileName),
                cancellationToken);
            if (result.ExitCode != 0 ||
                !File.Exists(tempPath) ||
                new FileInfo(tempPath).Length <= 0)
            {
                AppendLog(
                    LogKind.Warning,
                    $"视频静音失败：{Path.GetFileName(videoPath)}（{result.StandardError.Trim()}）");
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            UpdateGlobalProgress("写入视频文件", progressStart + progressSpan, fileName);
            await ReplaceFileAtomicallyAsync(tempPath, videoPath);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"视频静音失败：{Path.GetFileName(videoPath)}", error);
            return false;
        }
        finally
        {
            DeleteOperationTempFolder(tempDir, "视频静音");
        }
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

        TouchAssetLibraryLastEditedAt(library);
        if (IsCurrentAssetLibrary(library))
        {
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
        }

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
                    _videoPlayer.Pause();
                    _videoPlayer.Source = null;
                    StopVideoAudioPlayback();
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
                            "视频音轨",
                            Path.GetFileName(audioPath));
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
            TouchAssetLibraryLastEditedAt(library);
            if (IsCurrentAssetLibrary(library))
            {
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
            }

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
                    "视频音轨",
                    Path.GetFileName(audioPath));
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

        TouchAssetLibraryLastEditedAt(library);
        if (IsCurrentAssetLibrary(library))
        {
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
        }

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

    private async Task<string?> NormalizeVideoFormatAsync(AssetLibraryInfo library, string videoPath)
    {
        if (!File.Exists(videoPath))
        {
            return null;
        }

        var tempDir = CreateOperationTempFolder("VideoNormalize");
        var tagSourcePath = videoPath;
        var fileName = Path.GetFileName(videoPath);
        var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(library), videoPath);
        var audioExistedBefore = File.Exists(audioPath);
        var oldPosterPath = VideoAssetService.GetPosterCachePath(videoPath);
        var contentChanged = false;
        var metadataFailed = false;
        AppendLog(LogKind.User, $"开始规整视频：{fileName}");
        SetVoiceBusyOverlay(true, "正在规整视频…");
        ShowGlobalProgress("规整视频", fileName);
        UpdateGlobalProgress("读取文件信息", 0, fileName);
        var progressToken = GetGlobalProgressCancellationToken();
        var completed = false;
        try
        {
            var probe = await GetVideoProbeAsync(library, videoPath, progressToken);
            var info = probe.Info;
            UpdateGlobalProgress("读取文件信息", 5, fileName);
            progressToken.ThrowIfCancellationRequested();
            var hasAudio = info.HasAudioStream;
            if (hasAudio &&
                !await EnsureVideoAudioExtractedAsync(
                    library,
                    videoPath,
                    info.Duration,
                    5,
                    15,
                    progressToken))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "视频未规整",
                    "抽取音轨失败，已中止（原视频未改动）。",
                    logMessage: $"规整视频中止：抽取音轨失败 {fileName}");
                return null;
            }
            progressToken.ThrowIfCancellationRequested();

            var extension = Path.GetExtension(videoPath);
            var isMp4H264 = string.Equals(extension, ".mp4", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(info.Codec, "h264", StringComparison.OrdinalIgnoreCase);

            if (!isMp4H264)
            {
                var targetPath = Path.ChangeExtension(videoPath, ".mp4");
                if (!PathsEqual(targetPath, videoPath) && File.Exists(targetPath))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "视频未规整",
                        $"目标文件已存在：{Path.GetFileName(targetPath)}",
                        logMessage: $"规整视频中止：目标文件已存在 {Path.GetFileName(targetPath)}");
                    return null;
                }

                var ffmpeg = ResolveFfmpegPathOrNull()
                    ?? throw new InvalidOperationException("找不到 ffmpeg.exe。");
                var h264Encoder = await ResolveVideoH264EncoderAsync(ffmpeg);
                if (h264Encoder is null)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "视频未规整",
                        "当前 ffmpeg 缺少 H.264 编码器（libx264 / libopenh264）。",
                        logMessage: $"规整视频中止：ffmpeg 缺少 H.264 编码器 {fileName}");
                    return null;
                }

                progressToken.ThrowIfCancellationRequested();
                UpdateGlobalProgress("备份原视频", 22, fileName);
                if (!await Task.Run(() => BackupVideoOriginal(library, videoPath)))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "视频未规整",
                        "备份原视频失败，已中止（原视频未改动）。",
                        logMessage: $"规整视频中止：备份原视频失败 {fileName}");
                    return null;
                }
                progressToken.ThrowIfCancellationRequested();

                Directory.CreateDirectory(tempDir);
                var tempMp4 = Path.Combine(tempDir, "normalized.mp4");
                UpdateGlobalProgress("转码为 H.264 MP4", 25, fileName);
                var result = await RunProcessWithProgressResultAsync(
                    ffmpeg,
                    ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1",
                     "-i", videoPath,
                     "-map", "0:v:0",
                     "-c:v", h264Encoder, "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p",
                     "-an",
                     "-movflags", "+faststart",
                     tempMp4],
                    info.Duration,
                    ratio => UpdateGlobalProgress(
                        $"转码为 H.264 MP4 {ratio * 100:0}%",
                        25 + Math.Clamp(ratio * 60d, 0d, 60d),
                        fileName),
                    progressToken);
                if (result.ExitCode != 0 ||
                    !File.Exists(tempMp4) ||
                    new FileInfo(tempMp4).Length <= 1024)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "视频未规整",
                        "转码失败，没有产出有效文件（原视频未改动）。",
                        logMessage: $"规整视频转码失败：{fileName}（{result.StandardError.Trim()}）");
                    return null;
                }
                progressToken.ThrowIfCancellationRequested();
                UpdateGlobalProgress("写入视频文件", 88, fileName);

                if (_playingVideoPath is not null && PathsEqual(_playingVideoPath, videoPath))
                {
                    _videoPlayer.Pause();
                    _videoPlayer.Source = null;
                    StopVideoAudioPlayback();
                }

                await ReplaceFileAtomicallyAsync(tempMp4, targetPath);
                if (!PathsEqual(targetPath, videoPath))
                {
                    var sourcePathToClean = videoPath;
                    await Task.Run(() =>
                    {
                        try
                        {
                            RecycleBinUtility.DeleteFile(sourcePathToClean);
                        }
                        catch (Exception cleanupError)
                        {
                            ToolboxLog.Warn($"规整后清理旧格式视频失败：{sourcePathToClean}", cleanupError);
                            try
                            {
                                File.Move(
                                    sourcePathToClean,
                                    Path.Combine(tempDir, "source" + Path.GetExtension(sourcePathToClean)),
                                    overwrite: true);
                            }
                            catch (Exception moveError)
                            {
                                ToolboxLog.Warn($"规整后移走旧格式视频失败：{sourcePathToClean}", moveError);
                            }
                        }
                    });
                }

                videoPath = targetPath;
                contentChanged = true;
            }
            else if (hasAudio)
            {
                progressToken.ThrowIfCancellationRequested();
                UpdateGlobalProgress("备份原视频", 22, fileName);
                if (!await Task.Run(() => BackupVideoOriginal(library, videoPath)))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "视频未规整",
                        "备份原视频失败，已中止（原视频未改动）。",
                        logMessage: $"规整视频中止：备份原视频失败 {fileName}");
                    return null;
                }
                progressToken.ThrowIfCancellationRequested();

                if (!await StripVideoAudioAsync(videoPath, info.Duration, 25, 60, progressToken))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "视频未规整",
                        "去除音轨失败，已中止（原视频未改动）。",
                        logMessage: $"规整视频中止：去除音轨失败 {fileName}");
                    return null;
                }

                contentChanged = true;
            }

            UpdateGlobalProgress("更新记录", 95, fileName);
            if (!PathsEqual(tagSourcePath, videoPath))
            {
                try
                {
                    await Task.Run(() => MigrateVideoMetadataByOrder(
                        library,
                        [tagSourcePath],
                        [tagSourcePath],
                        [videoPath],
                        null));
                }
                catch (Exception error)
                {
                    metadataFailed = true;
                    ToolboxLog.Warn($"规整视频后迁移配套数据失败：{tagSourcePath} → {videoPath}", error);
                }
            }

            if (contentChanged || !PathsEqual(tagSourcePath, videoPath))
            {
                DeleteCachedPoster(oldPosterPath);
            }

            TouchAssetLibraryLastEditedAt(library);
            if (IsCurrentAssetLibrary(library))
            {
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
            }

            if (metadataFailed)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "视频已规整",
                    "视频已规整，但部分配套数据迁移失败（详见 Log）。",
                    logMessage: $"已规整视频但配套数据未完全迁移：{Path.GetFileName(tagSourcePath)} → {Path.GetFileName(videoPath)}");
            }
            else
            {
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "视频已规整",
                    Path.GetFileName(videoPath),
                    logMessage: $"已规整视频：{Path.GetFileName(tagSourcePath)} → {Path.GetFileName(videoPath)}");
            }

            CompleteGlobalProgress("规整完成", Path.GetFileName(videoPath));
            completed = true;
            await HideGlobalProgressAfterDelayAsync();
            return videoPath;
        }
        catch (OperationCanceledException)
        {
            if (!audioExistedBefore)
            {
                TryDeleteFile(audioPath);
            }

            AppendLog(LogKind.User, $"已取消规整视频：{fileName}");
            ShowFloatingTip(InfoBarSeverity.Warning, "已取消规整视频", "原视频未改动。");
            return null;
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "视频规整失败",
                "错误详情已写入 Log。",
                error,
                $"规整视频失败：{Path.GetFileName(videoPath)}");
            return null;
        }
        finally
        {
            SetVoiceBusyOverlay(false);
            if (!completed)
            {
                HideGlobalProgress();
            }
            DeleteOperationTempFolder(tempDir, "视频规整");
        }
    }

    private async Task ApplyVideoOrderAsync(IReadOnlyList<string> orderedPaths)
    {
        var library = _currentAssetLibrary;
        if (library is null || orderedPaths.Count == 0)
        {
            return;
        }

        var folderPath = GetVideoFolderPath(library);
        var beforePaths = VideoAssetService.GetFilePaths(folderPath);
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

    private static async Task<string?> ResolveVideoH264EncoderAsync(string ffmpegPath)
    {
        if (VideoEncoderCache.TryGetValue(ffmpegPath, out var cached))
        {
            return cached.Length == 0 ? null : cached;
        }

        var result = await RunProcessWithResultAsync(
            ffmpegPath,
            ["-hide_banner", "-encoders"],
            CancellationToken.None);
        var listing = result.StandardOutput + "\n" + result.StandardError;
        string? encoder = null;
        if (result.ExitCode == 0)
        {
            foreach (var candidate in new[] { "libx264", "libopenh264" })
            {
                var found = false;
                foreach (var line in listing.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 &&
                        parts[0].StartsWith("V", StringComparison.Ordinal) &&
                        string.Equals(parts[1], candidate, StringComparison.Ordinal))
                    {
                        found = true;
                        break;
                    }
                }

                if (found)
                {
                    encoder = candidate;
                    break;
                }
            }
        }

        VideoEncoderCache[ffmpegPath] = encoder ?? string.Empty;
        return encoder;
    }

    /// <summary>
    /// 按“旧路径顺序 → 最终视频路径”统一迁移视频的配套数据：标签、音轨 WAV、视频/音轨原始版和音轨响度缓存。
    /// 位置下标都按同一链一一对应，任何一批移动失败都会由事务搬迁回滚。
    /// </summary>
    private void MigrateVideoMetadataByOrder(
        AssetLibraryInfo library,
        IReadOnlyList<string> beforePathsForTags,
        IReadOnlyList<string> orderedOldVideoPaths,
        IReadOnlyList<string> newVideoPaths,
        IReadOnlyList<string>? tagPreNormalizeOrder)
    {
        MigrateAssetTagPaths(library, beforePathsForTags, newVideoPaths, tagPreNormalizeOrder);

        var folderPath = GetVideoFolderPath(library);
        var fileMoves = new List<(string Source, string Target)>();
        var cacheRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var count = Math.Min(orderedOldVideoPaths.Count, newVideoPaths.Count);
        for (var index = 0; index < count; index++)
        {
            var oldVideoPath = orderedOldVideoPaths[index];
            var newVideoPath = newVideoPaths[index];
            if (string.Equals(Path.GetFileName(oldVideoPath), Path.GetFileName(newVideoPath), StringComparison.Ordinal))
            {
                continue;
            }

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
                "视频音轨",
                cacheRenames);
        }
    }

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

    private static string GetCurrentVideoOriginalPath(AssetLibraryInfo library, string videoPath)
    {
        var root = library.IsProjectScoped
            ? WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(
                library.ProjectPath!,
                "视频")
            : Path.Combine(library.DerivedDataRoot, "VideoOriginals");
        return Path.Combine(root, Path.GetFileName(videoPath));
    }

    private static void DeleteCachedPoster(string? posterPath)
    {
        if (posterPath is not null)
        {
            TryDeleteFile(posterPath);
        }
    }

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
