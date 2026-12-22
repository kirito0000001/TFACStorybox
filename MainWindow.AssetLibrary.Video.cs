using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private string? _playingVideoPath;
    private int _videoDetailRequest;
    private int _videoDetailOpenAttempt;
    private readonly MediaPlayer _videoAudioPlayer = new();
    private readonly MediaPlayer _videoPlayer = new();
    private bool _videoMediaHandlersAttached;
    private DispatcherQueueTimer? _videoAudioSyncTimer;
    private readonly object _videoProbeCacheGate = new();
    private readonly Dictionary<string, VideoProbeCacheEntry> _videoProbeCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>视频详情打开失败时保留原界面，晚到的旧打开结果由尝试号和导航版本丢弃。</summary>
    private async Task ShowVideoDetailPageAsync(string videoPath)
    {
        if (_currentAssetLibrary is not { } library || !File.Exists(videoPath))
        {
            return;
        }

        var openWatch = Stopwatch.StartNew();
        var prepareWatch = Stopwatch.StartNew();
        StopVideoPlayback();
        var navigationVersion = _assetLibraryNavigationVersion;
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
        PushAssetLayerEntry(
            new AssetLibraryLayerEntry(AssetLibraryLayerKind.VideoDetail, VideoPath: videoPath),
            replaceSameKind: true);
        VideoDetailPage.Visibility = Visibility.Visible;
        UpdateAssetLibraryImportAvailability();
        if (!_suppressAssetLayerPush)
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

            var isCompliant = string.Equals(Path.GetExtension(videoPath), ".mp4", StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(info.Codec, "h264", StringComparison.OrdinalIgnoreCase) &&
                              !hasAudioStream;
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
                return new VideoProbeResult(cached.Info, FromCache: true, ProbeMilliseconds: 0);
            }
        }

        if (VideoProbeCacheService.Find(library, videoPath, length, ticks) is { } diskItem)
        {
            var cachedInfo = ToVideoProbeInfo(diskItem);
            lock (_videoProbeCacheGate)
            {
                _videoProbeCache[videoPath] = new VideoProbeCacheEntry(length, ticks, cachedInfo);
            }

            AppendLog(LogKind.Info, $"[性能] 视频信息缓存命中：{Path.GetFileName(videoPath)}（磁盘）");
            return new VideoProbeResult(cachedInfo, FromCache: true, ProbeMilliseconds: 0);
        }

        var probeWatch = Stopwatch.StartNew();
        var info = await ProbeVideoInfoCoreAsync(videoPath, cancellationToken);
        var probeMilliseconds = probeWatch.ElapsedMilliseconds;
        lock (_videoProbeCacheGate)
        {
            _videoProbeCache[videoPath] = new VideoProbeCacheEntry(length, ticks, info);
        }

        VideoProbeCacheService.Save(library, videoPath, length, ticks, ToVideoProbeCacheItem(info));
        AppendLog(LogKind.Info, $"[性能] 视频信息探测：{Path.GetFileName(videoPath)} {probeMilliseconds} ms");
        return new VideoProbeResult(info, FromCache: false, probeMilliseconds);
    }

    private static VideoProbeInfo ToVideoProbeInfo(VideoProbeCacheItem item)
    {
        return new VideoProbeInfo(
            item.Width,
            item.Height,
            item.Codec,
            item.FrameRate,
            TimeSpan.FromSeconds(Math.Max(0, item.DurationSeconds)),
            item.FileSize,
            item.HasAudioStream);
    }

    private static VideoProbeCacheItem ToVideoProbeCacheItem(VideoProbeInfo info)
    {
        return new VideoProbeCacheItem
        {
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

    private void StopVideoPlayback()
    {
        _videoDetailOpenAttempt++;
        _videoDetailRequest++;
        try
        {
            _videoPlayer.Pause();
            _videoPlayer.Source = null;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("停止视频播放失败", error);
        }

        StopVideoAudioPlayback();
        _playingVideoPath = null;
    }

    /// <summary>视频画面走 MediaPlayerElement，声音走独立 MediaPlayer；两边按播放/暂停/拖动对齐。</summary>
    private void AttachVideoMediaHandlers()
    {
        if (_videoMediaHandlersAttached)
        {
            return;
        }

        _videoMediaHandlersAttached = true;
        VideoPlayerElement.SetMediaPlayer(_videoPlayer);
        _videoPlayer.PlaybackSession.PlaybackStateChanged += (_, _) => OnVideoPlaybackStateChanged();
        _videoPlayer.SeekCompleted += (_, _) => SyncVideoAudioPosition();
        _videoPlayer.MediaEnded += (_, _) =>
        {
            _videoAudioPlayer.Pause();
            _videoAudioSyncTimer?.Stop();
        };

        _videoAudioSyncTimer = DispatcherQueue.CreateTimer();
        _videoAudioSyncTimer.Interval = TimeSpan.FromMilliseconds(500);
        _videoAudioSyncTimer.Tick += (_, _) => SyncVideoAudioPosition();
    }

    private async Task ConfigureVideoAudioPlaybackAsync(
        AssetLibraryInfo library,
        string videoPath,
        int openAttempt,
        int navigationVersion)
    {
        StopVideoAudioPlayback();
        if (!File.Exists(videoPath))
        {
            return;
        }

        var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(library), videoPath);
        if (!File.Exists(audioPath))
        {
            AppendLog(LogKind.Info, $"视频没有可同步的音轨：{Path.GetFileName(videoPath)}");
            return;
        }

        VideoProbeResult probe;
        try
        {
            probe = await GetVideoProbeAsync(library, videoPath);
        }
        catch (Exception error)
        {
            if (IsVideoLoadedFor(openAttempt, navigationVersion, library, videoPath))
            {
                AppendLog(LogKind.Warning, $"探测视频音轨失败：{Path.GetFileName(videoPath)}", error);
            }

            return;
        }

        var hasAudioStream = probe.Info.HasAudioStream;
        if (!IsVideoLoadedFor(openAttempt, navigationVersion, library, videoPath))
        {
            return;
        }

        // 视频还没规整（自己还带声音）时不要叠一条 WAV，否则会双声。
        if (hasAudioStream)
        {
            AppendLog(LogKind.Info, $"视频仍自带声音，跳过 WAV 同步：{Path.GetFileName(videoPath)}");
            return;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(audioPath);
            if (!IsVideoLoadedFor(openAttempt, navigationVersion, library, videoPath))
            {
                return;
            }

            _videoAudioPlayer.Source = MediaSource.CreateFromStorageFile(file);
            ApplyMixerVolumes();
            AppendLog(LogKind.Info, $"视频音轨已挂载：{file.Name}");
        }
        catch (Exception error)
        {
            if (IsVideoLoadedFor(openAttempt, navigationVersion, library, videoPath))
            {
                AppendLog(LogKind.Warning, $"挂载视频音轨失败：{Path.GetFileName(audioPath)}", error);
            }
        }
    }

    private void OnVideoPlaybackStateChanged()
    {
        var state = _videoPlayer.PlaybackSession.PlaybackState;
        if (state == MediaPlaybackState.Playing)
        {
            SyncVideoAudioPosition();
            if (_videoAudioPlayer.Source is not null)
            {
                try
                {
                    _videoAudioPlayer.Play();
                    _videoAudioSyncTimer?.Start();
                }
                catch (Exception error)
                {
                    ToolboxLog.Warn("同步播放视频音轨失败", error);
                }
            }
        }
        else if (state is MediaPlaybackState.Paused or MediaPlaybackState.None)
        {
            try
            {
                _videoAudioPlayer.Pause();
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("暂停视频音轨失败", error);
            }

            _videoAudioSyncTimer?.Stop();
        }
    }

    private void SyncVideoAudioPosition()
    {
        if (_videoAudioPlayer.Source is null)
        {
            return;
        }

        var videoPosition = _videoPlayer.PlaybackSession.Position;
        var audioPosition = _videoAudioPlayer.PlaybackSession.Position;
        if (Math.Abs((audioPosition - videoPosition).TotalMilliseconds) <= 80)
        {
            return;
        }

        try
        {
            _videoAudioPlayer.PlaybackSession.Position = videoPosition;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("对齐视频音轨进度失败", error);
        }
    }

    private void StopVideoAudioPlayback()
    {
        try
        {
            _videoAudioPlayer.Pause();
            _videoAudioPlayer.Source = null;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("停止视频音轨失败", error);
        }

        _videoAudioSyncTimer?.Stop();
    }

    /// <summary>
    /// WAV 被覆盖后（音轨规整/还原）必须重新挂 Source：
    /// MediaPlayer 抓着旧文件，覆盖后它不会自己重读，表现为视频继续播但没声音。
    /// 先 Stop 再写文件，写完这里重新挂，并按原播放状态决定是否续播。
    /// </summary>
    private async Task ReattachVideoAudioAfterFileChangeAsync(
        AssetLibraryInfo library,
        string videoPath,
        bool wasPlaying)
    {
        if (!IsSameVideoDetail(
                library,
                videoPath,
                _videoDetailRequest,
                _assetLibraryNavigationVersion))
        {
            return;
        }

        await ConfigureVideoAudioPlaybackAsync(
            library,
            videoPath,
            _videoDetailOpenAttempt,
            _assetLibraryNavigationVersion);
        if (!wasPlaying ||
            _videoAudioPlayer.Source is null ||
            !IsSameVideoDetail(library, videoPath, _videoDetailRequest, _assetLibraryNavigationVersion))
        {
            return;
        }

        try
        {
            SyncVideoAudioPosition();
            _videoAudioPlayer.Play();
            _videoAudioSyncTimer?.Start();
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("重新挂载视频音轨后续播失败", error);
        }
    }

    private void RegisterVideoPlaybackLeaveHandlers()
    {
        VideoDetailPage.RegisterPropertyChangedCallback(
            UIElement.VisibilityProperty,
            (_, _) =>
            {
                if (VideoDetailPage.Visibility == Visibility.Collapsed)
                {
                    StopVideoPlayback();
                }
            });
        AssetLibraryDetailPage.RegisterPropertyChangedCallback(
            UIElement.VisibilityProperty,
            (_, _) =>
            {
                if (AssetLibraryDetailPage.Visibility == Visibility.Collapsed)
                {
                    StopVideoPlayback();
                }
            });
    }

    private bool IsVideoLoadedFor(
        int openAttempt,
        int navigationVersion,
        AssetLibraryInfo library,
        string videoPath)
    {
        return openAttempt == _videoDetailOpenAttempt &&
               navigationVersion == _assetLibraryNavigationVersion &&
               IsCurrentAssetLibrary(library) &&
               _playingVideoPath is { } playing &&
               PathsEqual(playing, videoPath);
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

    private sealed record VideoProbeCacheEntry(
        long Length,
        long LastWriteUtcTicks,
        VideoProbeInfo Info);
}
