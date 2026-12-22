using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private static readonly ConcurrentDictionary<string, string> VideoEncoderCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static bool IsMp4H264Video(string videoPath, string? codec)
    {
        return string.Equals(Path.GetExtension(videoPath), ".mp4", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(codec, "h264", StringComparison.OrdinalIgnoreCase);
    }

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

            var isMp4H264 = IsMp4H264Video(videoPath, info.Codec);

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
                    StopVideoPlayback();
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

            RefreshVideoLibraryAfterEdit(library);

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
}
