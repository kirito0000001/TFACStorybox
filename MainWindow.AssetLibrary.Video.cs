using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Storage;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private string? _playingVideoPath;
    private int _videoDetailRequest;
    private int _videoDetailOpenAttempt;
    private readonly object _videoProbeCacheGate = new();
    private readonly Dictionary<string, VideoProbeCacheEntry> _videoProbeCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>打开视频详情层；打开失败时保持层栈不变，晚到的旧结果由尝试号和导航版本丢弃。</summary>
    private async Task ShowVideoDetailPageAsync(string videoPath, bool fromReplay = false)
    {
        if (_currentAssetLibrary is not { } library || !File.Exists(videoPath))
        {
            return;
        }

        var openWatch = Stopwatch.StartNew();
        var prepareWatch = Stopwatch.StartNew();
        StopVideoPlayback();
        var navigationVersion = fromReplay
            ? _assetLibraryNavigationVersion
            : BeginAssetLibraryNavigation();
        var openAttempt = ++_videoDetailOpenAttempt;
        var fileName = Path.GetFileName(videoPath);
        bool IsCurrent() =>
            openAttempt == _videoDetailOpenAttempt &&
            navigationVersion == _assetLibraryNavigationVersion &&
            IsCurrentAssetLibrary(library);
        var prepareMilliseconds = prepareWatch.ElapsedMilliseconds;

        var sourceWatch = Stopwatch.StartNew();
        StorageFile file;
        try
        {
            file = await StorageFile.GetFileFromPathAsync(videoPath);
        }
        catch (Exception error)
        {
            if (IsCurrent())
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "打开视频失败",
                    fileName,
                    error,
                    $"打开视频详情失败：{fileName}");
            }

            return;
        }

        if (!IsCurrent() || !File.Exists(videoPath))
        {
            return;
        }

        _playingVideoPath = videoPath;
        // 视频自带声轨（另抽的那条是给引擎用的），素材库的 BGM 不该同时响。
        StopAssetLibraryBgmPlayback();
        _audioLevelProfile = ProfileFor(AudioAssetKind.Music);
        VideoDetailTitleText.Text = Path.GetFileNameWithoutExtension(videoPath);
        ResetVideoReferencesUi();
        RefreshAssetTagStrip(VideoTagStrip, videoPath);

        try
        {
            AttachVideoMediaHandlers();
            _videoPlayer.Source = MediaSource.CreateFromStorageFile(file);
        }
        catch (Exception error)
        {
            if (IsCurrent())
            {
                AppendLog(LogKind.Warning, $"设置视频播放源失败：{fileName}", error);
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "视频播放源加载失败",
                    fileName,
                    error,
                    $"设置视频播放源失败：{fileName}");
            }
        }

        await ConfigureVideoAudioPlaybackAsync(library, videoPath, openAttempt, navigationVersion);
        if (!IsCurrent())
        {
            return;
        }

        var sourceMilliseconds = sourceWatch.ElapsedMilliseconds;
        var navigationWatch = Stopwatch.StartNew();
        AssetBrowserHost?.SetCardsVisible(false);
        SetAssetLibraryPath(videoPath);
        if (!fromReplay)
        {
            PushAssetLayerEntry(
                new AssetLibraryLayerEntry(AssetLibraryLayerKind.VideoDetail, VideoPath: videoPath),
                replaceSameKind: true);
        }
        VideoDetailPage.Visibility = Visibility.Visible;
        UpdateAssetLibraryImportAvailability();
        if (!_suppressAssetLayerPush && !fromReplay)
        {
            PlayLayerSlide(VideoDetailPage, forward: true);
        }
        var navigationMilliseconds = navigationWatch.ElapsedMilliseconds;

        var infoWatch = Stopwatch.StartNew();
        await LoadVideoDetailAsync(library, videoPath);
        var infoMilliseconds = infoWatch.ElapsedMilliseconds;
        if (IsCurrent())
        {
            AppendLog(LogKind.User, $"打开视频详情：{fileName}");
            AppendLog(
                LogKind.Info,
                $"[性能] 打开视频详情：{fileName} {openWatch.ElapsedMilliseconds} ms（准备 {prepareMilliseconds} / 播放源 {sourceMilliseconds} / 导航 {navigationMilliseconds} / 信息 {infoMilliseconds}）");
        }
    }

    private async Task LoadVideoDetailAsync(AssetLibraryInfo library, string videoPath)
    {
        var request = ++_videoDetailRequest;
        var navigationVersion = _assetLibraryNavigationVersion;
        bool IsCurrent() => IsSameVideoDetail(library, videoPath, request, navigationVersion);

        VideoInfoDuration.Value = "读取中…";
        VideoInfoResolution.Value = "—";
        VideoInfoCodec.Value = "—";
        VideoInfoFrameRate.Value = "—";
        VideoInfoSize.Value = "—";
        VideoInfoAudio.Value = "—";
        // 动作行的值必须是状态，不能留空（规则见 Controls/SettingRowButton.cs）。
        VideoRenameButton.Value = VideoAssetService.BuildCardText(videoPath).Title;
        VideoNormalizeButton.Value = "读取中…";
        VideoReplaceButton.Value = "选择新文件…";
        VideoDeleteButton.Value = "不可撤销";
        VideoAudioCheckButton.Value = "读取中…";
        VideoAudioCheckButton.IsReadOnly = true;
        VideoAudioNormalizeButton.Value = "读取中…";
        VideoAudioNormalizeButton.IsReadOnly = true;
        VideoAudioLufs.Value = "—";
        VideoAudioPeak.Value = "—";
        VideoAudioLra.Value = "—";
        VideoAudioLufs.ValueForeground = null;
        VideoAudioPeak.ValueForeground = null;
        VideoAudioLra.ValueForeground = null;
        SetBgmText(VideoAudioStatusText, string.Empty);
        VideoAudioRestoreButton.IsReadOnly = true;
        VideoAudioRestoreButton.Value = "读取中…";

        var infoWatch = Stopwatch.StartNew();
        try
        {
            var probe = await GetVideoProbeAsync(library, videoPath);
            if (!IsCurrent())
            {
                return;
            }

            var info = probe.Info;
            VideoInfoDuration.Value = info.Duration > TimeSpan.Zero ? FormatDuration(info.Duration) : "—";
            VideoInfoResolution.Value = info.Width > 0 && info.Height > 0 ? $"{info.Width} × {info.Height}" : "—";
            VideoInfoCodec.Value = string.IsNullOrWhiteSpace(info.Codec) ? "—" : info.Codec;
            VideoInfoFrameRate.Value = info.FrameRate > 0 ? $"{info.FrameRate:0.##} fps" : "—";
            VideoInfoSize.Value = info.FileSize > 0 ? FormatFileSize(info.FileSize) : "—";

            var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(library), videoPath);
            var hasAudioStream = info.HasAudioStream;

            var isCompliant = IsMp4H264Video(videoPath, info.Codec) && !hasAudioStream;
            VideoNormalizeButton.Value = isCompliant
                ? $"已规整 {File.GetLastWriteTime(videoPath):MM-dd}"
                : "未规整";

            ResetVideoAudioCompliance(library, audioPath, hasAudioStream);
            ApplyCachedVideoAudioCompliance(library, audioPath);
            AppendLog(
                LogKind.Info,
                $"[性能] 读取视频详情信息：{Path.GetFileName(videoPath)} {infoWatch.ElapsedMilliseconds} ms（{(probe.FromCache ? "命中缓存" : $"探测 {probe.ProbeMilliseconds} ms")}）");
        }
        catch (Exception error)
        {
            if (!IsCurrent())
            {
                return;
            }

            VideoInfoDuration.Value = "读取失败";
            VideoNormalizeButton.Value = "读取失败";
            VideoAudioCheckButton.Value = "读取失败";
            VideoAudioNormalizeButton.Value = "读取失败";
            VideoAudioCheckButton.IsReadOnly = true;
            VideoAudioNormalizeButton.IsReadOnly = true;
            VideoAudioRestoreButton.Value = "读取失败";
            AppendLog(LogKind.Warning, $"读取视频详情失败：{Path.GetFileName(videoPath)}", error);
        }
    }

    /// <summary>读取视频探测信息；内存缓存、磁盘缓存都没有时才启动 ffprobe。</summary>
    private async Task<VideoProbeResult> GetVideoProbeAsync(
        AssetLibraryInfo library,
        string videoPath,
        CancellationToken cancellationToken = default)
    {
        var fileInfo = new FileInfo(videoPath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("视频文件不存在。", videoPath);
        }

        var length = fileInfo.Length;
        var ticks = fileInfo.LastWriteTimeUtc.Ticks;
        lock (_videoProbeCacheGate)
        {
            if (_videoProbeCache.TryGetValue(videoPath, out var cached) &&
                cached.Length == length &&
                cached.LastWriteUtcTicks == ticks)
            {
                return new VideoProbeResult(ToVideoProbeInfo(cached), FromCache: true, ProbeMilliseconds: 0);
            }
        }

        if (VideoProbeCacheService.Find(library, videoPath, length, ticks) is { } diskEntry)
        {
            lock (_videoProbeCacheGate)
            {
                _videoProbeCache[videoPath] = diskEntry;
            }

            AppendLog(LogKind.Info, $"[性能] 视频信息缓存命中：{Path.GetFileName(videoPath)}（磁盘）");
            return new VideoProbeResult(ToVideoProbeInfo(diskEntry), FromCache: true, ProbeMilliseconds: 0);
        }

        var probeWatch = Stopwatch.StartNew();
        var info = await ProbeVideoInfoCoreAsync(videoPath, cancellationToken);
        var probeMilliseconds = probeWatch.ElapsedMilliseconds;
        var cacheEntry = ToVideoProbeCacheEntry(info, length, ticks);
        lock (_videoProbeCacheGate)
        {
            _videoProbeCache[videoPath] = cacheEntry;
        }

        VideoProbeCacheService.Save(library, videoPath, cacheEntry);
        AppendLog(LogKind.Info, $"[性能] 视频信息探测：{Path.GetFileName(videoPath)} {probeMilliseconds} ms");
        return new VideoProbeResult(info, FromCache: false, probeMilliseconds);
    }

    private static VideoProbeInfo ToVideoProbeInfo(VideoProbeCacheEntry entry)
    {
        return new VideoProbeInfo(
            entry.Width,
            entry.Height,
            entry.Codec,
            entry.FrameRate,
            TimeSpan.FromSeconds(Math.Max(0, entry.DurationSeconds)),
            entry.FileSize,
            entry.HasAudioStream);
    }

    private static VideoProbeCacheEntry ToVideoProbeCacheEntry(
        VideoProbeInfo info,
        long length,
        long lastWriteUtcTicks)
    {
        return new VideoProbeCacheEntry
        {
            Length = length,
            LastWriteUtcTicks = lastWriteUtcTicks,
            Width = info.Width,
            Height = info.Height,
            Codec = info.Codec,
            FrameRate = info.FrameRate,
            DurationSeconds = info.Duration.TotalSeconds,
            FileSize = info.FileSize,
            HasAudioStream = info.HasAudioStream
        };
    }

    private async Task<VideoProbeInfo> ProbeVideoInfoCoreAsync(
        string videoPath,
        CancellationToken cancellationToken)
    {
        var ffprobe = ResolveFfprobePath()
            ?? throw new InvalidOperationException("找不到 ffprobe.exe（应和 ffmpeg 放在一起）。");
        var result = await RunProcessWithResultAsync(
            ffprobe,
            ["-v", "error",
             "-show_entries", "stream=codec_type,width,height,codec_name,r_frame_rate",
             "-show_entries", "format=duration,size",
             "-of", "json",
             videoPath],
            cancellationToken);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            throw new InvalidOperationException($"读取视频信息失败：{result.StandardError.Trim()}");
        }

        static string? ReadString(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
        }

        static int ReadInt(JsonElement element, string name)
            => int.TryParse(ReadString(element, name), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;

        static double ReadDouble(JsonElement element, string name)
            => double.TryParse(ReadString(element, name), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0d;

        using var document = JsonDocument.Parse(result.StandardOutput);
        var root = document.RootElement;
        var width = 0;
        var height = 0;
        string? codec = null;
        var hasAudioStream = false;
        var frameRate = 0d;
        var videoStreamFound = false;
        if (root.TryGetProperty("streams", out var streams) &&
            streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var streamType = ReadString(stream, "codec_type");
                if (string.Equals(streamType, "audio", StringComparison.OrdinalIgnoreCase))
                {
                    hasAudioStream = true;
                    continue;
                }

                if (videoStreamFound ||
                    !string.Equals(streamType, "video", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                videoStreamFound = true;
                width = ReadInt(stream, "width");
                height = ReadInt(stream, "height");
                codec = ReadString(stream, "codec_name");
                frameRate = ParseFrameRate(ReadString(stream, "r_frame_rate") ?? string.Empty);
            }
        }

        var durationSeconds = 0d;
        var fileSize = 0d;
        if (root.TryGetProperty("format", out var format) &&
            format.ValueKind == JsonValueKind.Object)
        {
            durationSeconds = ReadDouble(format, "duration");
            fileSize = ReadDouble(format, "size");
        }

        return new VideoProbeInfo(
            width,
            height,
            codec,
            frameRate,
            TimeSpan.FromSeconds(Math.Max(0, durationSeconds)),
            fileSize > 0 ? (long)fileSize : 0,
            hasAudioStream);

        static double ParseFrameRate(string rateText)
        {
            var parts = rateText.Split('/');
            if (parts.Length != 2 ||
                !double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var numerator) ||
                !double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var denominator) ||
                denominator <= 0)
            {
                return 0d;
            }

            return numerator / denominator;
        }
    }

    private bool IsSameVideoDetail(
        AssetLibraryInfo library,
        string videoPath,
        int detailRequest,
        int navigationVersion)
    {
        return detailRequest == _videoDetailRequest &&
               navigationVersion == _assetLibraryNavigationVersion &&
               IsCurrentAssetLibrary(library) &&
               _playingVideoPath is { } playing &&
               PathsEqual(playing, videoPath);
    }

    private bool IsCurrentAssetLibrary(AssetLibraryInfo library)
    {
        return _currentAssetLibrary is { } current && PathsEqual(current.Path, library.Path);
    }

    private async void VideoRenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playingVideoPath is null || _currentAssetLibrary is not { } library)
        {
            return;
        }

        var path = _playingVideoPath;
        var navigationVersion = _assetLibraryNavigationVersion;
        // 播放器占着文件时改不了名，先松手。
        StopVideoPlayback();
        var updatedPath = await RenameVideoAsync(path);
        if (!IsCurrentAssetLibrary(library) || navigationVersion != _assetLibraryNavigationVersion)
        {
            return;
        }

        if (updatedPath is not null)
        {
            await ShowVideoDetailPageAsync(updatedPath);
        }
        else if (File.Exists(path))
        {
            await ShowVideoDetailPageAsync(path);
        }
    }

    private async void VideoReplaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playingVideoPath is null || _currentAssetLibrary is not { } library)
        {
            return;
        }

        var path = _playingVideoPath;
        var navigationVersion = _assetLibraryNavigationVersion;
        await ReplaceVideoAsync(path);
        if (!IsCurrentAssetLibrary(library) || navigationVersion != _assetLibraryNavigationVersion)
        {
            return;
        }

        if (File.Exists(path))
        {
            await ShowVideoDetailPageAsync(path);
        }
    }

    private async void VideoDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playingVideoPath is null || _currentAssetLibrary is not { } library)
        {
            return;
        }

        var path = _playingVideoPath;
        var navigationVersion = _assetLibraryNavigationVersion;
        StopVideoPlayback();
        var deleted = await DeleteVideoAsync(path);
        if (!IsCurrentAssetLibrary(library) || navigationVersion != _assetLibraryNavigationVersion)
        {
            return;
        }

        if (deleted)
        {
            await GoBackOneAssetLayerAsync();
        }
        else if (File.Exists(path))
        {
            await ShowVideoDetailPageAsync(path);
        }
    }

    private async void VideoNormalizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playingVideoPath is null || _currentAssetLibrary is not { } library)
        {
            return;
        }

        var path = _playingVideoPath;
        var navigationVersion = _assetLibraryNavigationVersion;
        StopVideoPlayback();
        var finalPath = await NormalizeVideoFormatAsync(library, path);
        if (!IsCurrentAssetLibrary(library) || navigationVersion != _assetLibraryNavigationVersion)
        {
            return;
        }

        if (finalPath is not null && File.Exists(finalPath))
        {
            await ShowVideoDetailPageAsync(finalPath);
        }
        else if (File.Exists(path))
        {
            await ShowVideoDetailPageAsync(path);
        }
    }

    private sealed record VideoProbeInfo(
        int Width,
        int Height,
        string? Codec,
        double FrameRate,
        TimeSpan Duration,
        long FileSize,
        bool HasAudioStream);

    private sealed record VideoProbeResult(
        VideoProbeInfo Info,
        bool FromCache,
        long ProbeMilliseconds);
}
