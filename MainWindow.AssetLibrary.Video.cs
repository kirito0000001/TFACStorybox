using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Dispatching;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private const int VideoCardColumns = 4;
    private const double VideoCardMinWidth = 240;
    private const double VideoCardMaxWidth = 420;
    private const double VideoCardWrapSlack = 32;
    private const int VideoThumbnailDecodePixelWidth = 854;

    private static readonly SemaphoreSlim VideoPosterGate = new(2);

    private string? _playingVideoPath;
    private int _videoDetailRequest;
    private readonly MediaPlayer _videoAudioPlayer = new();
    private readonly MediaPlayer _videoPlayer = new();
    private bool _videoMediaHandlersAttached;
    private DispatcherQueueTimer? _videoAudioSyncTimer;
    private double _videoAudioLufs = double.NaN;
    private double _videoAudioPeak = double.NaN;
    private double _videoAudioLra = double.NaN;

    private async Task ShowVideoDetailPageAsync(string videoPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(videoPath))
        {
            return;
        }

        var navigationVersion = _assetLibraryNavigationVersion;
        _playingVideoPath = videoPath;
        // 视频自带声轨（另抽的那条是给引擎用的），素材库的 BGM 不该同时响。
        StopAssetLibraryBgmPlayback();
        _audioLevelProfile = ProfileFor(AudioAssetKind.Music);
        VideoDetailTitleText.Text = Path.GetFileNameWithoutExtension(videoPath);
        ResetVideoReferencesUi();
        RefreshAssetTagStrip(VideoTagStrip, videoPath);

        var file = await StorageFile.GetFileFromPathAsync(videoPath);
        // 自己持有 MediaPlayer 再 SetMediaPlayer：MediaPlayerElement 自动创建的那个
        // 在 Source 设好前可能还是 null，事件会挂空（视频有声、WAV 不播的根因）。
        AttachVideoMediaHandlers();
        _videoPlayer.Source = MediaSource.CreateFromStorageFile(file);
        await ConfigureVideoAudioPlaybackAsync(videoPath);
        if (navigationVersion != _assetLibraryNavigationVersion)
        {
            return;
        }

        AssetBrowserHost?.SetCardsVisible(false);
        SetAssetLibraryPath(videoPath);
        SetAssetLibraryBackEnabled(true);
        PushAssetLayerEntry(
            new AssetLibraryLayerEntry(AssetLibraryLayerKind.VideoDetail, VideoPath: videoPath),
            replaceSameKind: true);
        VideoDetailPage.Visibility = Visibility.Visible;
        UpdateAssetLibraryImportAvailability();
        if (!_suppressAssetLayerPush)
        {
            PlayLayerSlide(VideoDetailPage, forward: true);
        }

        await LoadVideoDetailAsync(videoPath);
        AppendLog(LogKind.User, $"打开视频详情：{Path.GetFileName(videoPath)}");
    }

    private async Task LoadVideoDetailAsync(string videoPath)
    {
        var request = ++_videoDetailRequest;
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
        VideoAudioNormalizeButton.Value = "读取中…";

        try
        {
            var info = await ProbeVideoInfoAsync(videoPath);
            if (request != _videoDetailRequest)
            {
                return;
            }

            VideoInfoDuration.Value = info.Duration > TimeSpan.Zero ? FormatDuration(info.Duration) : "—";
            VideoInfoResolution.Value = info.Width > 0 && info.Height > 0 ? $"{info.Width} × {info.Height}" : "—";
            VideoInfoCodec.Value = string.IsNullOrWhiteSpace(info.Codec) ? "—" : info.Codec;
            VideoInfoFrameRate.Value = info.FrameRate > 0 ? $"{info.FrameRate:0.##} fps" : "—";
            VideoInfoSize.Value = info.FileSize > 0 ? FormatFileSize(info.FileSize) : "—";

            var audioPath = _currentAssetLibrary is null
                ? null
                : VideoAssetService.GetAudioPath(GetVideoFolderPath(_currentAssetLibrary), videoPath);
            var hasAudioStream = await HasVideoAudioStreamAsync(videoPath);
            if (request != _videoDetailRequest)
            {
                return;
            }

            VideoInfoAudio.Value = audioPath is not null && File.Exists(audioPath)
                ? $"已抽取（{FormatFileSize(new FileInfo(audioPath).Length)}）"
                : hasAudioStream ? "未抽取（点「规整格式」）" : "没有音轨";

            var isCompliant = string.Equals(Path.GetExtension(videoPath), ".mp4", StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(info.Codec, "h264", StringComparison.OrdinalIgnoreCase) &&
                              !hasAudioStream;
            VideoNormalizeButton.Value = isCompliant
                ? $"已规整 {File.GetLastWriteTime(videoPath):MM-dd}"
                : "未规整";

            ResetVideoAudioCompliance(audioPath, hasAudioStream);
            ApplyCachedVideoAudioCompliance(audioPath);
        }
        catch (Exception error)
        {
            VideoInfoDuration.Value = "读取失败";
            VideoNormalizeButton.Value = "读取失败";
            VideoAudioCheckButton.Value = "读取失败";
            VideoAudioNormalizeButton.Value = "读取失败";
            AppendLog(LogKind.Warning, $"读取视频详情失败：{Path.GetFileName(videoPath)}", error);
        }
    }

    private async Task<VideoProbeInfo> ProbeVideoInfoAsync(string videoPath)
    {
        var ffprobe = ResolveFfprobePath()
            ?? throw new InvalidOperationException("找不到 ffprobe.exe（应和 ffmpeg 放在一起）。");
        var output = await RunProcessAsync(
            ffprobe,
            ["-v", "error",
             "-select_streams", "v:0",
             "-show_entries", "stream=width,height,codec_name,r_frame_rate",
             "-show_entries", "format=duration,size",
             "-of", "default=noprint_wrappers=1",
             videoPath],
            CancellationToken.None);

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('=');
            if (separator > 0)
            {
                map[line[..separator].Trim()] = line[(separator + 1)..].Trim();
            }
        }

        static int ParseInt(Dictionary<string, string> source, string key)
            => source.TryGetValue(key, out var raw) &&
               int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                   System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? value
                : 0;

        static double ParseDouble(Dictionary<string, string> source, string key)
            => source.TryGetValue(key, out var raw) &&
               double.TryParse(raw, System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? value
                : 0d;

        var frameRate = 0d;
        if (map.TryGetValue("r_frame_rate", out var rateText))
        {
            var parts = rateText.Split('/');
            if (parts.Length == 2 &&
                double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var numerator) &&
                double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var denominator) &&
                denominator > 0)
            {
                frameRate = numerator / denominator;
            }
        }

        return new VideoProbeInfo(
            ParseInt(map, "width"),
            ParseInt(map, "height"),
            map.TryGetValue("codec_name", out var codec) ? codec : null,
            frameRate,
            TimeSpan.FromSeconds(Math.Max(0, ParseDouble(map, "duration"))),
            ParseDouble(map, "size") > 0 ? (long)ParseDouble(map, "size") : 0);
    }

    private void StopVideoPlayback()
    {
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

    private async Task ConfigureVideoAudioPlaybackAsync(string videoPath)
    {
        StopVideoAudioPlayback();
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(_currentAssetLibrary), videoPath);
        if (!File.Exists(audioPath))
        {
            AppendLog(LogKind.Info, $"视频没有可同步的音轨：{Path.GetFileName(videoPath)}");
            return;
        }

        // 视频还没规整（自己还带声音）时不要叠一条 WAV，否则会双声。
        if (await HasVideoAudioStreamAsync(videoPath))
        {
            AppendLog(LogKind.Info, $"视频仍自带声音，跳过 WAV 同步：{Path.GetFileName(videoPath)}");
            return;
        }

        var file = await StorageFile.GetFileFromPathAsync(audioPath);
        _videoAudioPlayer.Source = MediaSource.CreateFromStorageFile(file);
        ApplyMixerVolumes();
        AppendLog(LogKind.Info, $"视频音轨已挂载：{file.Name}");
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

    private static async Task CopyFileWithRetryAsync(string sourcePath, string targetPath)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Copy(sourcePath, targetPath, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                // MediaPlayer 释放文件句柄不一定是瞬时的；等一会儿再覆盖。
                await Task.Delay(100);
            }
        }
    }

    /// <summary>
    /// WAV 被覆盖后（音轨规整/还原）必须重新挂 Source：
    /// MediaPlayer 抓着旧文件，覆盖后它不会自己重读，表现为视频继续播但没声音。
    /// 先 Stop 再写文件，写完这里重新挂，并按原播放状态决定是否续播。
    /// </summary>
    private async Task ReattachVideoAudioAfterFileChangeAsync(bool wasPlaying)
    {
        if (_playingVideoPath is null)
        {
            return;
        }

        await ConfigureVideoAudioPlaybackAsync(_playingVideoPath);
        if (!wasPlaying || _videoAudioPlayer.Source is null)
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

    private sealed record VideoProbeInfo(
        int Width,
        int Height,
        string? Codec,
        double FrameRate,
        TimeSpan Duration,
        long FileSize);

    private static double ComputeVideoCardWidth(Controls.AssetBrowser browser)
    {
        var available = browser.CardsHost.ActualWidth;
        if (double.IsNaN(available) || available <= 0)
        {
            available = 1120;
        }

        var usable = available - 18 - VideoCardWrapSlack;
        var width = Math.Floor(usable / VideoCardColumns) - CardShell.CardGap;
        return Math.Clamp(width, VideoCardMinWidth, VideoCardMaxWidth);
    }

    private async Task FillAssetBrowserWithVideosAsync(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetVideoFolderPath(assetLibrary);
        var orderedPaths = VideoAssetService.GetFilePaths(folderPath);
        AppendLog(LogKind.Info, $"已加载视频：{orderedPaths.Count} 个文件。");
        SetAssetLibraryPath(folderPath);
        SetAssetLibraryBackEnabled(true);
        ConfigureMoveAsset(
            () => VideoAssetService.GetFilePaths(GetVideoFolderPath(assetLibrary)).Cast<object>().ToList(),
            items => ApplyVideoOrderAsync(items.Cast<string>().ToList()));

        var cardWidth = ComputeVideoCardWidth(browser);
        var cardHeight = Math.Round(cardWidth * 9 / 16);
        var titleFontSize = cardWidth < 300 ? 13 : 14;

        var groups = IsVariantsExpanded("videos")
            ? orderedPaths.Select(path => AssetVariantGroup.Single(path)).ToList()
            : AssetVariantGroupingService.BuildGroups(
                orderedPaths,
                path => VideoAssetService.ParseFileName(path).Remark);

        var cards = new List<object>();
        foreach (var group in groups)
        {
            var path = group.CoverPath;
            var preview = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            _ = LoadVideoPosterAsync(path, preview);

            var (title, subtitle) = VideoAssetService.BuildCardText(path);
            if (group.IsVariantGroup)
            {
                title = group.Key;
                subtitle = $"{group.Paths.Count} 个版本";
            }

            var titleStack = new StackPanel
            {
                Spacing = 0,
                Children =
                {
                    CardShell.CreateTitle(title, null, titleFontSize),
                    CardShell.CreateSubtitle(subtitle)
                }
            };
            var content = new Grid();
            content.Children.Add(preview);
            content.Children.Add(new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB0, 0, 0, 0)),
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(8, 3, 8, 3),
                Child = titleStack
            });

            var card = CardShell.CreateBackgroundCard(cardWidth, cardHeight, group, content);
            if (IsVariantsExpanded("videos") || !group.IsVariantGroup)
            {
                card.Click += async (_, _) =>
                {
                    if (await TryCompleteMoveBackgroundImageAsync(path))
                    {
                        return;
                    }

                    PlaySelectionSound();
                    await ShowVideoDetailPageAsync(path);
                };
                card.PointerMoved += Card_PointerMoved;
                card.ContextRequested += Card_ContextRequested;
                card.RightTapped += Card_RightTapped;
                card.ContextFlyout = GridViewItemFactory.CreateMenu(
                    GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameVideoAsync(path)),
                    GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveBackgroundImage(path, card)),
                    GridViewItemFactory.CreateMenuItem("规整格式", async (_, _) => await NormalizeVideoFormatAsync(path)),
                    GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceVideoAsync(path)),
                    GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteVideoAsync(path)));
                Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(card, Path.GetFileNameWithoutExtension(path));
            }
            else
            {
                AttachVariantCardInteractions(
                    card,
                    group,
                    coverPath => _ = ShowVideoDetailPageAsync(coverPath),
                    "videos");
            }

            cards.Add(card);
        }

        browser.SetCards(cards);
    }

    private async Task LoadVideoPosterAsync(string videoPath, Image preview)
    {
        var posterPath = VideoAssetService.GetPosterCachePath(videoPath);
        if (posterPath is null)
        {
            return;
        }

        if (!File.Exists(posterPath))
        {
            await EnsureVideoPosterAsync(videoPath, posterPath);
        }

        if (File.Exists(posterPath))
        {
            await ThumbnailFactory.LoadThumbnailFromFileAsync(preview, posterPath, VideoThumbnailDecodePixelWidth);
        }
    }

    /// <summary>海报从**时长的一半**抽：很多视频开头是黑屏，抽第一帧会得到一张全黑卡。</summary>
    private async Task EnsureVideoPosterAsync(string videoPath, string posterPath)
    {
        await VideoPosterGate.WaitAsync();
        try
        {
            if (File.Exists(posterPath))
            {
                return;
            }

            var ffmpeg = ResolveFfmpegPathOrNull();
            if (ffmpeg is null)
            {
                return;
            }

            var duration = await ProbeVideoDurationAsync(videoPath);
            var seekSeconds = duration > TimeSpan.Zero ? duration.TotalSeconds / 2d : 0d;
            Directory.CreateDirectory(Path.GetDirectoryName(posterPath)!);
            await RunProcessAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                 "-ss", seekSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                 "-i", videoPath,
                 "-frames:v", "1",
                 "-vf", "scale=640:-2",
                 "-q:v", "3",
                 posterPath],
                CancellationToken.None);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"抽视频海报失败：{videoPath}", error);
        }
        finally
        {
            VideoPosterGate.Release();
        }
    }

    private async Task<TimeSpan> ProbeVideoDurationAsync(string videoPath)
    {
        var ffprobe = ResolveFfprobePath();
        if (ffprobe is null)
        {
            return TimeSpan.Zero;
        }

        try
        {
            var output = await RunProcessAsync(
                ffprobe,
                ["-v", "error", "-show_entries", "format=duration",
                 "-of", "default=noprint_wrappers=1:nokey=1", videoPath],
                CancellationToken.None);
            return double.TryParse(output.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                ? TimeSpan.FromSeconds(seconds)
                : TimeSpan.Zero;
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }

    private void OpenVideoExternally(string videoPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = videoPath, UseShellExecute = true });
            AppendLog(LogKind.User, $"打开视频：{Path.GetFileName(videoPath)}");
        }
        catch (Exception error)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "打开视频失败", videoPath, error);
        }
    }

    private async Task ImportVideosFromPickerAsync()
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.VideosLibrary
        };
        foreach (var extension in VideoAssetService.Extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var selectedFiles = await picker.PickMultipleFilesAsync();
        if (selectedFiles.Count == 0)
        {
            return;
        }

        var count = await ImportVideosAsync(selectedFiles.Select(file => file.Path));
        ShowFloatingTip(
            count > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
            count > 0 ? "视频已导入" : "没有导入视频",
            count > 0 ? $"已导入 {count} 个文件。" : "选择的文件没有可导入内容。",
            logMessage: $"导入视频：{count} 个文件。");
    }

    private async Task<int> ImportVideosAsync(IEnumerable<string> sourcePaths)
    {
        if (_currentAssetLibrary is null)
        {
            return 0;
        }

        var validPaths = sourcePaths
            .Where(VideoAssetService.IsSupportedPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (validPaths.Count == 0)
        {
            return 0;
        }

        SetVoiceBusyOverlay(true, "正在导入视频…");
        try
        {
            var folderPath = GetVideoFolderPath(_currentAssetLibrary);
            var count = new VideoAssetService().ImportFiles(folderPath, validPaths);
            if (count == 0)
            {
                return 0;
            }

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            return count;
        }
        finally
        {
            SetVoiceBusyOverlay(false);
        }
    }

    /// <summary>每条视频额外抽一条 WAV 音轨到「视频/音轨」：PC 端视频只有画面，声音要单独播。</summary>
    private async Task<bool> HasVideoAudioStreamAsync(string videoPath)
    {
        var ffprobe = ResolveFfprobePath();
        if (ffprobe is null)
        {
            return false;
        }

        try
        {
            var output = await RunProcessAsync(
                ffprobe,
                ["-v", "error", "-select_streams", "a:0",
                 "-show_entries", "stream=index", "-of", "csv=p=0", videoPath],
                CancellationToken.None);
            return !string.IsNullOrWhiteSpace(output);
        }
        catch
        {
            return false;
        }
    }

    private async Task EnsureVideoAudioExtractedAsync(string videoPath)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var folderPath = GetVideoFolderPath(_currentAssetLibrary);
        var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
        if (File.Exists(audioPath))
        {
            return;
        }

        var ffmpeg = ResolveFfmpegPathOrNull();
        if (ffmpeg is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(audioPath)!);
            await RunProcessAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                 "-i", videoPath,
                 "-vn", "-c:a", "pcm_s16le", "-ar", "48000",
                 audioPath],
                CancellationToken.None);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"抽视频音轨失败：{videoPath}", error);
        }
    }

    /// <summary>视频本身必须静音：`-c:v copy -an` 只去音轨，不重编码画面。</summary>
    private async Task<bool> StripVideoAudioAsync(string videoPath)
    {
        if (!await HasVideoAudioStreamAsync(videoPath))
        {
            return false;
        }

        var ffmpeg = ResolveFfmpegPathOrNull();
        if (ffmpeg is null)
        {
            return false;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "GalExcleTools", "VideoSilence", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var tempPath = Path.Combine(tempDir, "silent" + Path.GetExtension(videoPath));
            await RunProcessAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                 "-i", videoPath,
                 "-map", "0:v:0", "-c:v", "copy", "-an",
                 tempPath],
                CancellationToken.None);
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length <= 0)
            {
                return false;
            }

            File.Copy(tempPath, videoPath, overwrite: true);
            return true;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"视频静音失败：{videoPath}", error);
            return false;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (Exception cleanupError)
            {
                ToolboxLog.Warn($"清理视频静音临时目录失败：{tempDir}", cleanupError);
            }
        }
    }

    private async Task<string?> RenameVideoAsync(string videoPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(videoPath))
        {
            return null;
        }

        var parsed = VideoAssetService.ParseFileName(videoPath);
        var code = VideoAssetService.GetBaseCode(videoPath);
        var extension = Path.GetExtension(videoPath);

        // 走共用的双字段弹窗，不再自己手搓两个 TextBox。
        //
        // 【为什么】这里原来是手工造 TextBox + 预览、自己调 SplitRemarkParts /
        // ComposeRemark（2026-11-30 复核时删掉）。立绘当年就是"按 (English, Chinese)
        // 顺序调这两个方法"导致保存一次就把中英文写反了（TwoPartRemarkDialog.cs:15 的注释），
        // 手搓的副本越多，同类风险越大。
        var remarkInput = await TwoPartRemarkDialog.ShowAsync(
            RootGrid.XamlRoot,
            "重命名视频",
            parsed.Remark,
            remark => string.IsNullOrWhiteSpace(remark)
                ? $"{code}{extension}"
                : $"{code}_{remark}{extension}",
            "例如：Opening",
            "例如：开场动画");
        if (string.IsNullOrWhiteSpace(remarkInput))
        {
            return null;
        }

        var folderPath = GetVideoFolderPath(_currentAssetLibrary);
        var updatedPath = new VideoAssetService().UpdateRemark(folderPath, videoPath, remarkInput);
        if (updatedPath is null)
        {
            return null;
        }

        MigrateAssetTagPath(videoPath, updatedPath);
        RenameVideoAudioTrack(folderPath, videoPath, updatedPath);
        RenameFileIfExists(GetVideoOriginalPath(videoPath), GetVideoOriginalPath(updatedPath));
        RenameFileIfExists(
            GetVideoAudioOriginalPath(VideoAssetService.GetAudioPath(folderPath, videoPath)),
            GetVideoAudioOriginalPath(VideoAssetService.GetAudioPath(folderPath, updatedPath)));
        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        RequestDelayedRefresh();
        ShowFloatingTip(
            InfoBarSeverity.Success,
            "视频已重命名",
            Path.GetFileName(updatedPath),
            logMessage: $"已重命名视频：{Path.GetFileName(videoPath)} → {Path.GetFileName(updatedPath)}");
        return updatedPath;
    }

    private static void RenameFileIfExists(string? sourcePath, string? targetPath)
    {
        if (sourcePath is null || targetPath is null ||
            !File.Exists(sourcePath) || File.Exists(targetPath))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.Move(sourcePath, targetPath);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"重命名视频备份失败：{sourcePath}", error);
        }
    }

    private static void RenameVideoAudioTrack(string folderPath, string oldVideoPath, string newVideoPath)
    {        var oldAudio = VideoAssetService.GetAudioPath(folderPath, oldVideoPath);
        var newAudio = VideoAssetService.GetAudioPath(folderPath, newVideoPath);
        if (File.Exists(oldAudio) && !File.Exists(newAudio))
        {
            try
            {
                File.Move(oldAudio, newAudio);
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"重命名视频音轨失败：{oldAudio}", error);
            }
        }
    }

    private static void RenameVideoAudioTracks(
        string folderPath,
        IReadOnlyList<string> beforePaths,
        IReadOnlyList<string> afterPaths)
    {
        var count = Math.Min(beforePaths.Count, afterPaths.Count);
        var moves = new List<(string OldAudio, string NewAudio)>();
        for (var index = 0; index < count; index++)
        {
            var oldAudio = VideoAssetService.GetAudioPath(folderPath, beforePaths[index]);
            var newAudio = VideoAssetService.GetAudioPath(folderPath, afterPaths[index]);
            if (!string.Equals(oldAudio, newAudio, StringComparison.OrdinalIgnoreCase) && File.Exists(oldAudio))
            {
                moves.Add((oldAudio, newAudio));
            }
        }

        if (moves.Count == 0)
        {
            return;
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "GalExcleTools", "VideoAudioMigrate", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            var staged = new List<(string Temp, string Target)>();
            foreach (var move in moves)
            {
                var temp = Path.Combine(tempRoot, $"{Guid.NewGuid():N}.wav");
                File.Move(move.OldAudio, temp);
                staged.Add((temp, move.NewAudio));
            }

            foreach (var (temp, target) in staged)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    File.Delete(temp);
                    continue;
                }

                File.Move(temp, target);
            }
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("批量重命名视频音轨失败", error);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch (Exception cleanupError)
            {
                ToolboxLog.Warn($"清理视频音轨迁移临时目录失败：{tempRoot}", cleanupError);
            }
        }
    }

    private async Task ReplaceVideoAsync(string videoPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(videoPath))
        {
            return;
        }

        try
        {
            var sourcePath = await PickReplacementFileAsync(VideoAssetService.Extensions, Windows.Storage.Pickers.PickerLocationId.VideosLibrary);
            if (sourcePath is null || !VideoAssetService.IsSupportedPath(sourcePath))
            {
                return;
            }

            var folderPath = GetVideoFolderPath(_currentAssetLibrary);
            var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
            _videoPlayer.Source = null;
            StopVideoAudioPlayback();
            File.Copy(sourcePath, videoPath, overwrite: true);
            // 内容换了：上一版的原文件/原始音轨已经没意义。
            DeleteVideoOriginal(videoPath);
            var oldAudioOriginal = GetVideoAudioOriginalPath(audioPath);
            if (oldAudioOriginal is not null)
            {
                TryDeleteFileToRecycleBin(oldAudioOriginal);
            }

            if (File.Exists(audioPath))
            {
                RecycleBinUtility.DeleteFile(audioPath);
            }

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            ShowFloatingTip(InfoBarSeverity.Success, "视频已替换", Path.GetFileName(videoPath));
        }
        catch (Exception error)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "视频替换失败", Path.GetFileName(videoPath), error);
        }
    }

    private async void VideoRenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playingVideoPath is null)
        {
            return;
        }

        var path = _playingVideoPath;
        // 播放器占着文件时改不了名，先松手。
        StopVideoPlayback();
        var updatedPath = await RenameVideoAsync(path);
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
        if (_playingVideoPath is null)
        {
            return;
        }

        var path = _playingVideoPath;
        await ReplaceVideoAsync(path);
        if (File.Exists(path))
        {
            await ShowVideoDetailPageAsync(path);
        }
    }

    private async void VideoDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playingVideoPath is null)
        {
            return;
        }

        var path = _playingVideoPath;
        StopVideoPlayback();
        if (await DeleteVideoAsync(path))
        {
            await GoBackOneAssetLayerAsync();
        }
        else if (File.Exists(path))
        {
            await ShowVideoDetailPageAsync(path);
        }
    }

    private async Task<bool> DeleteVideoAsync(string videoPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(videoPath))
        {
            return false;
        }

        var library = _currentAssetLibrary!;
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

        if (_currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path))
        {
            return false;
        }

        var remainingPaths = beforePaths
            .Where(path => !PathsEqual(path, videoPath))
            .ToList();
        var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
        new VideoAssetService().DeleteAndNormalize(folderPath, videoPath);
        var afterPaths = VideoAssetService.GetFilePaths(folderPath);
        MigrateAssetTagPaths(remainingPaths, afterPaths);
        TryDeleteFileToRecycleBin(audioPath);
        DeleteVideoOriginal(videoPath);
        var audioOriginal = GetVideoAudioOriginalPath(audioPath);
        if (audioOriginal is not null)
        {
            TryDeleteFileToRecycleBin(audioOriginal);
        }

        // 视频顺序也是位置（MedPlay_n）。以前删除只挪文件、不碰剧情，
        // 被删号的引用会留在原地，补位上来的视频就顶了它的位置。
        // 删除不能像 BGM 那样回到 0（0 也是合法视频），所以由同步服务把整条函数摘掉。
        var indexRemap = BuildPositionalAssetIndexRemap(beforePaths, afterPaths);
        var oldLabels = BuildPositionalLabelMaps(beforePaths, afterPaths).OldLabels;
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
        RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        RequestDelayedRefresh();
        var referenceNote = references.Count > 0
            ? $"，已处理 {references.Count} 处剧情引用"
            : string.Empty;
        ShowFloatingTip(
            InfoBarSeverity.Success,
            "视频已删除",
            $"{Path.GetFileName(videoPath)}{referenceNote}");
        return true;
    }

    private void ResetVideoAudioCompliance(string? audioPath, bool hasAudioStream)
    {
        _videoAudioLufs = double.NaN;
        _videoAudioPeak = double.NaN;
        _videoAudioLra = double.NaN;
        VideoAudioLufs.Value = "—";
        VideoAudioPeak.Value = "—";
        VideoAudioLra.Value = "—";
        SetBgmText(VideoAudioStatusText, string.Empty);
        var hasAudio = audioPath is not null && File.Exists(audioPath);
        VideoAudioCheckButton.IsReadOnly = !hasAudio;
        VideoAudioNormalizeButton.IsReadOnly = true;
        // 合规操作看的是**抽出来的 WAV**，不是视频里还有没有音轨：
        // 规整之后视频本来就是静音的，但 WAV 还在，这时检查/规整必须可用。
        if (hasAudio)
        {
            VideoAudioCheckButton.Value = "未检查";
            VideoAudioNormalizeButton.Value = "待检查";
        }
        else if (!hasAudioStream)
        {
            VideoAudioCheckButton.Value = "没有音轨";
            VideoAudioNormalizeButton.Value = "没有音轨";
        }
        else
        {
            VideoAudioCheckButton.Value = "未抽取";
            VideoAudioNormalizeButton.Value = "未抽取";
        }

        RefreshVideoAudioRestoreRow(audioPath);
    }

    private string? GetCurrentVideoAudioPath()
    {
        return _playingVideoPath is null || _currentAssetLibrary is null
            ? null
            : VideoAssetService.GetAudioPath(GetVideoFolderPath(_currentAssetLibrary), _playingVideoPath);
    }

    private string? GetVideoOriginalPath(string videoPath)
    {
        if (_currentAssetLibrary is null)
        {
            return null;
        }

        // 原始版：项目自包含 = 项目/Assets/源文件/视频；老素材库 = 素材库/../Tools/VideoOriginals。
        //
        // 【2026-11-30 改】原来放 Derived/Originals —— 那是可丢弃区，
        // 而初始文件丢了就回不到上一版，属于"再也做不出来"，所以搬进源文件分区。
        var root = _currentAssetLibrary.IsProjectScoped
            ? WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(
                _currentAssetLibrary.ProjectPath!,
                "视频")
            : Path.Combine(_currentAssetLibrary.DerivedDataRoot, "VideoOriginals");
        return Path.Combine(root, Path.GetFileName(videoPath));
    }

    private bool BackupVideoOriginal(string videoPath)
    {
        var target = GetVideoOriginalPath(videoPath);
        if (target is null)
        {
            return false;
        }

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

    private void DeleteVideoOriginal(string videoPath)
    {
        var target = GetVideoOriginalPath(videoPath);
        if (target is not null)
        {
            TryDeleteFileToRecycleBin(target);
        }
    }

    private string? GetVideoAudioOriginalPath(string audioPath)
    {
        if (_currentAssetLibrary is null)
        {
            return null;
        }

        // 音轨原始版：项目自包含 = 项目/Assets/源文件/视频/VideoAudio（跟着视频走）；
        // 老素材库 = 素材库/../Tools/VideoAudioOriginals。
        var root = _currentAssetLibrary.IsProjectScoped
            ? Path.Combine(
                WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(
                    _currentAssetLibrary.ProjectPath!,
                    "视频"),
                "VideoAudio")
            : Path.Combine(_currentAssetLibrary.DerivedDataRoot, "VideoAudioOriginals");
        return Path.Combine(root, Path.GetFileName(audioPath));
    }

    private bool BackupVideoAudioOriginal(string audioPath)
    {
        var target = GetVideoAudioOriginalPath(audioPath);
        if (target is null)
        {
            return false;
        }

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

    private void RefreshVideoAudioRestoreRow(string? audioPath)
    {
        var backup = audioPath is null ? null : GetVideoAudioOriginalPath(audioPath);
        var canRestore = backup is not null && File.Exists(backup);
        VideoAudioRestoreButton.IsReadOnly = !canRestore;
        VideoAudioRestoreButton.Value = canRestore ? "可还原" : "无原始音轨";
    }

    /// <summary>
    /// 视频音轨的响度三件套，染色规则和 BGM 的「响度」卡完全一致：
    /// · 综合响度：容差内＝绿；比目标响＝红；比目标轻＝黄；
    /// · 真峰值：超过天花板＝红；只剩量化余量＝黄；其余不染色；
    /// · 响度范围：> 上限＝红；> 警告线＝黄。
    /// 底部状态栏写的是**响度规范推荐**（和 BGM 的 verdict 同一句）。
    /// </summary>
    private void FillVideoAudioLoudness(double lufs, double peak, double lra)
    {
        VideoAudioLufs.Value = double.IsNaN(lufs) ? "—" : $"{lufs:0.0} LUFS";
        VideoAudioPeak.Value = double.IsNaN(peak) ? "—" : $"{peak:0.0} dBTP";
        VideoAudioLra.Value = double.IsNaN(lra) ? "—" : $"{lra:0.0} LU";
        SetBgmText(VideoAudioStatusText, BuildBgmVerdict(lufs, peak, 0d));

        var success = Application.Current.Resources["SystemFillColorSuccessBrush"] as Brush;
        var critical = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush;
        var caution = Application.Current.Resources["SystemFillColorCautionBrush"] as Brush;
        var normal = Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush;
        var profile = _audioLevelProfile;

        var delta = lufs - profile.TargetLufs;
        VideoAudioLufs.ValueForeground = !profile.ByLoudness
            ? normal
            : Math.Abs(delta) <= profile.LufsTolerance
                ? success
                : delta > 0
                    ? critical
                    : caution;

        VideoAudioPeak.ValueForeground = profile.ByLoudness
            ? peak > profile.PeakMaxDbtp
                ? critical
                : peak > profile.PeakWarnDbtp
                    ? caution
                    : normal
            : peak > profile.PeakMaxDbtp
                ? critical
                : Math.Abs(peak - profile.TargetPeakDbtp) > profile.PeakBandDbtp
                    ? caution
                    : success;

        VideoAudioLra.ValueForeground = double.IsNaN(profile.LraMaxLu)
            ? normal
            : lra > profile.LraMaxLu
                ? critical
                : lra > profile.LraWarnLu
                    ? caution
                    : normal;
    }

    private BgmLoudnessCacheEntry? FindCachedVideoAudioLoudness(string? audioPath)
    {
        return audioPath is null || _currentAssetLibrary is null
            ? null
            : new BgmLoudnessCacheService().FindFresh(
                _currentAssetLibrary.Path, "视频音轨", -12d, audioPath);
    }

    private void ApplyCachedVideoAudioCompliance(string? audioPath)
    {
        var cached = FindCachedVideoAudioLoudness(audioPath);
        if (cached is null)
        {
            return;
        }

        _videoAudioLufs = cached.IntegratedLufs;
        _videoAudioPeak = cached.TruePeakDb;
        _videoAudioLra = cached.LoudnessRangeLu;
        FillVideoAudioLoudness(_videoAudioLufs, _videoAudioPeak, _videoAudioLra);
        VideoAudioCheckButton.Value = $"已检查 {cached.CheckedAt:MM-dd}";
        VideoAudioNormalizeButton.Value = cached.NormalizedAt is { } normalizedAt
            ? $"已规整 {normalizedAt:MM-dd}"
            : "目标 −12 LUFS";
        VideoAudioNormalizeButton.IsReadOnly = false;
        RefreshVideoAudioRestoreRow(audioPath);
    }

    private async Task SaveVideoAudioLoudnessCacheAsync(string audioPath, DateTimeOffset? normalizedAt)
    {
        if (_currentAssetLibrary is null || !File.Exists(audioPath))
        {
            return;
        }

        try
        {
            var info = await ProbeAudioInfoAsync(audioPath, CancellationToken.None);
            var file = new FileInfo(audioPath);
            new BgmLoudnessCacheService().Upsert(
                _currentAssetLibrary.Path,
                "视频音轨",
                -12d,
                new BgmLoudnessCacheEntry
                {
                    FileName = Path.GetFileName(audioPath),
                    Length = file.Length,
                    LastWriteUtcTicks = file.LastWriteTimeUtc.Ticks,
                    Codec = info.Codec,
                    SampleRate = info.SampleRate,
                    BitDepth = info.BitDepth,
                    Channels = info.Channels,
                    DurationSeconds = info.Duration.TotalSeconds,
                    BitRate = info.BitRate,
                    IntegratedLufs = _videoAudioLufs,
                    TruePeakDb = _videoAudioPeak,
                    LoudnessRangeLu = _videoAudioLra,
                    CheckedAt = DateTimeOffset.Now,
                    NormalizedAt = normalizedAt
                });
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"保存视频音轨响度缓存失败：{audioPath}", error);
        }
    }

    private async void VideoAudioCheckButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckVideoAudioAsync();
    }

    private async Task CheckVideoAudioAsync()
    {
        var audioPath = GetCurrentVideoAudioPath();
        if (audioPath is null || !File.Exists(audioPath))
        {
            SetBgmText(VideoAudioStatusText, "这条视频没有抽出的音轨。");
            return;
        }

        SetVoiceBusyOverlay(true, "正在检查视频音轨…");
        VideoAudioCheckButton.Value = "检查中…";
        VideoAudioNormalizeButton.Value = "检查中…";
        try
        {
            var info = await ProbeAudioInfoAsync(audioPath, CancellationToken.None);
            var measurement = await MeasureBgmLoudnessAsync(audioPath, CancellationToken.None, info.Duration);
            if (measurement is not { IsUsable: true })
            {
                VideoAudioLufs.Value = "—";
                VideoAudioPeak.Value = "—";
                VideoAudioLra.Value = "—";
                VideoAudioLufs.ValueForeground = null;
                VideoAudioPeak.ValueForeground = null;
                VideoAudioLra.ValueForeground = null;
                VideoAudioCheckButton.Value = "测不出";
                VideoAudioNormalizeButton.Value = "无法规整";
                SetBgmText(VideoAudioStatusText, "测不出电平（可能是纯静音或文件损坏）。");
                return;
            }

            _videoAudioLufs = measurement.IntegratedLufs;
            _videoAudioPeak = measurement.TruePeakDb;
            _videoAudioLra = measurement.LoudnessRangeLu;
            FillVideoAudioLoudness(_videoAudioLufs, _videoAudioPeak, _videoAudioLra);
            VideoAudioCheckButton.Value = $"已检查 {DateTime.Now:MM-dd}";
            VideoAudioNormalizeButton.Value = "目标 −12 LUFS";
            VideoAudioNormalizeButton.IsReadOnly = false;
            RefreshVideoAudioRestoreRow(audioPath);
            await SaveVideoAudioLoudnessCacheAsync(
                audioPath, FindCachedVideoAudioLoudness(audioPath)?.NormalizedAt);
        }
        catch (Exception error)
        {
            VideoAudioCheckButton.Value = "检查失败";
            VideoAudioNormalizeButton.Value = "无法规整";
            SetBgmText(VideoAudioStatusText, $"检查失败：{error.Message}");
            AppendLog(LogKind.Warning, $"检查视频音轨失败：{Path.GetFileName(audioPath)}", error);
        }
        finally
        {
            SetVoiceBusyOverlay(false);
        }
    }

    private async void VideoAudioNormalizeButton_Click(object sender, RoutedEventArgs e)
    {
        var audioPath = GetCurrentVideoAudioPath();
        if (audioPath is null || !File.Exists(audioPath) || double.IsNaN(_videoAudioLufs))
        {
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "GalExcleTools", "VideoAudioNormalize", Guid.NewGuid().ToString("N"));
        SetVoiceBusyOverlay(true, "正在规整视频音轨…");
        SetBgmText(VideoAudioStatusText, string.Empty);
        VideoAudioNormalizeButton.Value = "规整中…";
        try
        {
            Directory.CreateDirectory(tempDir);
            var tempWav = Path.Combine(tempDir, Path.GetFileName(audioPath));
            var ffmpeg = ResolveFfmpegPathOrNull()
                ?? throw new InvalidOperationException("找不到 ffmpeg.exe。");
            var gain = -12d - _videoAudioLufs;
            await RunProcessAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                 "-i", audioPath,
                 "-af", "volume=" + gain.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                     + "dB,alimiter=limit=0.89:attack=12:release=50:level=false",
                 "-ar", "48000", "-c:a", "pcm_s16le", tempWav],
                CancellationToken.None);
            if (!File.Exists(tempWav) || new FileInfo(tempWav).Length <= 44)
            {
                VideoAudioNormalizeButton.Value = "目标 −12 LUFS";
                SetBgmText(VideoAudioStatusText, "规整失败：没有产出有效文件（原音轨未改动）。");
                return;
            }

            if (!BackupVideoAudioOriginal(audioPath))
            {
                VideoAudioNormalizeButton.Value = "目标 −12 LUFS";
                SetBgmText(VideoAudioStatusText, "备份原始音轨失败，已中止（原音轨未改动）。");
                return;
            }

            // 覆盖 WAV 前先松开 MediaPlayer，否则它抓着旧文件：写完后视频继续播、声音没了。
            var wasPlaying = _videoPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            StopVideoAudioPlayback();
            await Task.Delay(80);
            await CopyFileWithRetryAsync(tempWav, audioPath);
            await ReattachVideoAudioAfterFileChangeAsync(wasPlaying);
            await CheckVideoAudioAsync();
            await SaveVideoAudioLoudnessCacheAsync(audioPath, DateTimeOffset.Now);
            VideoAudioNormalizeButton.Value = $"已规整 {DateTime.Now:MM-dd}";
            RefreshVideoAudioRestoreRow(audioPath);
        }
        catch (Exception error)
        {
            VideoAudioNormalizeButton.Value = "规整失败";
            SetBgmText(VideoAudioStatusText, $"规整失败：{error.Message}");
            AppendLog(LogKind.Warning, $"规整视频音轨失败：{Path.GetFileName(audioPath)}", error);
        }
        finally
        {
            SetVoiceBusyOverlay(false);
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (Exception cleanupError)
            {
                ToolboxLog.Warn($"清理视频音轨规整临时目录失败：{tempDir}", cleanupError);
            }
        }
    }

    private async void VideoAudioRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        var audioPath = GetCurrentVideoAudioPath();
        var backup = audioPath is null ? null : GetVideoAudioOriginalPath(audioPath);
        if (audioPath is null || backup is null || !File.Exists(backup))
        {
            return;
        }

        var confirmed = await Controls.ToolboxDialog.ConfirmAsync(
            RootGrid.XamlRoot,
            "还原视频音轨",
            $"将用规整前的原始音轨覆盖「{Path.GetFileName(audioPath)}」。",
            "还原",
            "取消");
        if (!confirmed)
        {
            return;
        }

        try
        {
            var wasPlaying = _videoPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            StopVideoAudioPlayback();
            await Task.Delay(80);
            await CopyFileWithRetryAsync(backup, audioPath);
            File.Delete(backup);
            await ReattachVideoAudioAfterFileChangeAsync(wasPlaying);
            if (_currentAssetLibrary is not null)
            {
                new BgmLoudnessCacheService().Remove(
                    _currentAssetLibrary.Path, "视频音轨", Path.GetFileName(audioPath));
            }

            ResetVideoAudioCompliance(audioPath, hasAudioStream: true);
            SetBgmText(VideoAudioStatusText, "已还原为原始音轨。");
            RefreshVideoAudioRestoreRow(audioPath);
        }
        catch (Exception error)
        {
            SetBgmText(VideoAudioStatusText, $"还原失败：{error.Message}");
            AppendLog(LogKind.Warning, $"还原视频音轨失败：{Path.GetFileName(audioPath)}", error);
        }
    }

    private async void VideoNormalizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playingVideoPath is null)
        {
            return;
        }

        var path = _playingVideoPath;
        StopVideoPlayback();
        var finalPath = await NormalizeVideoFormatAsync(path);
        if (finalPath is not null && File.Exists(finalPath))
        {
            await ShowVideoDetailPageAsync(finalPath);
        }
        else if (File.Exists(path))
        {
            await ShowVideoDetailPageAsync(path);
        }
    }

    /// <summary>
    /// 一条按钮做完整规整：
    ///   ① 抽出音轨到「视频/音轨」；
    ///   ② 不是 H.264 的 MP4 就转成 MP4（H.264，无音轨）；
    ///   ③ 视频本身去掉声音（虚幻只放画面）。
    /// 原视频先备份到 Tools/VideoOriginals。
    /// </summary>
    private async Task<string?> NormalizeVideoFormatAsync(string videoPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(videoPath))
        {
            return null;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "GalExcleTools", "VideoNormalize", Guid.NewGuid().ToString("N"));
        var tagSourcePath = videoPath;
        SetVoiceBusyOverlay(true, "正在规整视频…");
        try
        {
            var folderPath = GetVideoFolderPath(_currentAssetLibrary);
            var hasAudio = await HasVideoAudioStreamAsync(videoPath);
            if (hasAudio)
            {
                await EnsureVideoAudioExtractedAsync(videoPath);
            }

            var info = await ProbeVideoInfoAsync(videoPath);
            var extension = Path.GetExtension(videoPath);
            var isMp4H264 = string.Equals(extension, ".mp4", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(info.Codec, "h264", StringComparison.OrdinalIgnoreCase);

            if (!isMp4H264)
            {
                if (!BackupVideoOriginal(videoPath))
                {
                    SetBgmText(VideoAudioStatusText, "备份原视频失败，已中止。");
                    return null;
                }

                Directory.CreateDirectory(tempDir);
                var tempMp4 = Path.Combine(tempDir, "normalized.mp4");
                var ffmpeg = ResolveFfmpegPathOrNull()
                    ?? throw new InvalidOperationException("找不到 ffmpeg.exe。");
                await RunProcessAsync(
                    ffmpeg,
                    ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                     "-i", videoPath,
                     "-map", "0:v:0",
                     "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p",
                     "-an",
                     "-movflags", "+faststart",
                     tempMp4],
                    CancellationToken.None);
                if (!File.Exists(tempMp4) || new FileInfo(tempMp4).Length <= 1024)
                {
                    SetBgmText(VideoAudioStatusText, "规整失败：没有产出有效文件（原视频未改动）。");
                    return null;
                }

                var targetPath = Path.ChangeExtension(videoPath, ".mp4");
                _videoPlayer.Source = null;
                StopVideoAudioPlayback();
                File.Copy(tempMp4, targetPath, overwrite: true);
                if (!PathsEqual(targetPath, videoPath))
                {
                    RecycleBinUtility.DeleteFile(videoPath);
                }

                videoPath = targetPath;
            }
            else if (hasAudio)
            {
                // 容器/编码已经合规：只去掉视频音轨（画面不重编码）。
                if (!BackupVideoOriginal(videoPath))
                {
                    SetBgmText(VideoAudioStatusText, "备份原视频失败，已中止。");
                    return null;
                }

                await StripVideoAudioAsync(videoPath);
            }

            if (!PathsEqual(tagSourcePath, videoPath))
            {
                MigrateAssetTagPath(tagSourcePath, videoPath);
            }

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            ShowFloatingTip(InfoBarSeverity.Success, "视频已规整", Path.GetFileName(videoPath));
            return videoPath;
        }
        catch (Exception error)
        {
            SetBgmText(VideoAudioStatusText, $"规整失败：{error.Message}");
            AppendLog(LogKind.Warning, $"规整视频失败：{Path.GetFileName(videoPath)}", error);
            return null;
        }
        finally
        {
            SetVoiceBusyOverlay(false);
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (Exception cleanupError)
            {
                ToolboxLog.Warn($"清理视频规整临时目录失败：{tempDir}", cleanupError);
            }
        }
    }

    private async Task ApplyVideoOrderAsync(IReadOnlyList<string> orderedPaths)
    {
        if (_currentAssetLibrary is null || orderedPaths.Count == 0)
        {
            return;
        }

        var folderPath = GetVideoFolderPath(_currentAssetLibrary);
        var beforePaths = VideoAssetService.GetFilePaths(folderPath);
        new VideoAssetService().NormalizeFiles(folderPath, orderedPaths);
        var afterPaths = VideoAssetService.GetFilePaths(folderPath);
        MigrateAssetTagPaths(beforePaths, afterPaths, orderedPaths);

        // 音轨跟着视频改名；整批换名要两段式搬，避免 A→B、B→C 这种链式覆盖。
        RenameVideoAudioTracks(folderPath, beforePaths, afterPaths);

        // 视频取值存的是**位置下标**（MedPlay_n）：换序必须同步剧情，否则全部静默指错。
        var indexRemap = BuildPositionalAssetIndexRemap(beforePaths, afterPaths);
        var oldLabels = BuildPositionalLabelMaps(beforePaths, afterPaths).OldLabels;
        var newLabels = afterPaths
            .Select((path, index) => (index, Name: Path.GetFileNameWithoutExtension(path)))
            .ToDictionary(item => item.index, item => item.Name);
        var syncResult = await SyncStoryVideoIndexesWithProgressAsync(
            _currentAssetLibrary,
            indexRemap,
            oldLabels,
            newLabels,
            afterPaths.Count);

        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        if (AssetBrowserHost is not null)
        {
            await FillAssetBrowserWithVideosAsync(AssetBrowserHost, _currentAssetLibrary);
        }

        RequestDelayedRefresh();
        ShowFloatingTip(
            InfoBarSeverity.Success,
            "视频顺序已调整",
            $"{afterPaths.Count} 个文件。{(syncResult.ChangedCsvCount > 0 ? $"已同步 {syncResult.ChangedCsvCount} 个章节的 MedPlay 索引。" : string.Empty)}");
    }
}
