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
using Windows.Media.Core;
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

    private async Task ShowVideoDetailPageAsync(string videoPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(videoPath))
        {
            return;
        }

        _playingVideoPath = videoPath;
        // 视频自带声轨（另抽的那条是给引擎用的），素材库的 BGM 不该同时响。
        StopAssetLibraryBgmPlayback();
        VideoDetailTitleText.Text = Path.GetFileNameWithoutExtension(videoPath);

        var file = await StorageFile.GetFileFromPathAsync(videoPath);
        VideoPlayerElement.Source = MediaSource.CreateFromStorageFile(file);

        var folderPath = GetVideoFolderPath(_currentAssetLibrary);
        AssetBrowserHost?.SetCardsVisible(false);
        SetAssetLibraryPath(folderPath);
        SetAssetLibraryUpEnabled(true);
        PushAssetLayerEntry(
            new AssetLibraryLayerEntry(AssetLibraryLayerKind.VideoDetail, VideoPath: videoPath),
            replaceSameKind: true);
        VideoDetailPage.Visibility = Visibility.Visible;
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
            VideoInfoAudio.Value = audioPath is not null && File.Exists(audioPath)
                ? $"已抽取（{FormatFileSize(new FileInfo(audioPath).Length)}）"
                : "没有音轨";
        }
        catch (Exception error)
        {
            VideoInfoDuration.Value = "读取失败";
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
            VideoPlayerElement.MediaPlayer?.Pause();
            VideoPlayerElement.Source = null;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("停止视频播放失败", error);
        }

        _playingVideoPath = null;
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
        SetAssetLibraryUpEnabled(true);
        browser.SetCardsVisible(true);
        ConfigureMoveAsset(
            () => VideoAssetService.GetFilePaths(GetVideoFolderPath(assetLibrary)).Cast<object>().ToList(),
            items => ApplyVideoOrderAsync(items.Cast<string>().ToList()));

        var cardWidth = ComputeVideoCardWidth(browser);
        var cardHeight = Math.Round(cardWidth * 9 / 16);
        var titleFontSize = cardWidth < 300 ? 13 : 14;

        var cards = new List<object>();
        foreach (var path in orderedPaths)
        {
            var preview = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            _ = LoadVideoPosterAsync(path, preview);

            var (title, subtitle) = VideoAssetService.BuildCardText(path);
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

            var card = CardShell.CreateBackgroundCard(cardWidth, cardHeight, path, content);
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
                GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceVideoAsync(path)),
                GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteVideoAsync(path)));
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(card, Path.GetFileNameWithoutExtension(path));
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

            await ExtractMissingVideoAudioAsync(folderPath);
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
    private async Task ExtractMissingVideoAudioAsync(string folderPath)
    {
        var ffmpeg = ResolveFfmpegPathOrNull();
        if (ffmpeg is null)
        {
            return;
        }

        var audioFolder = VideoAssetService.GetAudioFolderPath(folderPath);
        Directory.CreateDirectory(audioFolder);
        foreach (var videoPath in VideoAssetService.GetFilePaths(folderPath))
        {
            var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
            if (File.Exists(audioPath))
            {
                continue;
            }

            try
            {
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
    }

    private async Task<string?> RenameVideoAsync(string videoPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(videoPath))
        {
            return null;
        }

        var parsed = VideoAssetService.ParseFileName(videoPath);
        var (currentChinese, currentEnglish) = AudioAssetService.SplitRemarkParts(parsed.Remark);
        var code = VideoAssetService.GetBaseCode(videoPath);

        var englishBox = new TextBox
        {
            Text = currentEnglish,
            PlaceholderText = "例如：Opening",
            MinWidth = 320
        };
        var chineseBox = new TextBox
        {
            Text = currentChinese,
            PlaceholderText = "例如：开场动画",
            MinWidth = 320
        };
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.72 };
        var extension = Path.GetExtension(videoPath);
        void UpdatePreview()
        {
            var remark = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
            preview.Text = string.IsNullOrWhiteSpace(remark)
                ? $"文件名：{code}{extension}"
                : $"文件名：{code}_{remark}{extension}";
        }

        englishBox.TextChanged += (_, _) => UpdatePreview();
        chineseBox.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        var form = Controls.ToolboxDialog.BuildForm(
            Controls.ToolboxDialog.BuildField("英文", englishBox, "拼在文件名里，建议只用英文字母 / 数字。"),
            Controls.ToolboxDialog.BuildField("中文", chineseBox, "显示为卡片标题；留空则只显示英文。"),
            preview);
        if (!await Controls.ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "重命名视频", form, "保存", "取消"))
        {
            return null;
        }

        var remarkInput = AudioAssetService.ComposeRemark(chineseBox.Text, englishBox.Text);
        if (string.IsNullOrWhiteSpace(remarkInput))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "名字不能为空", "英文或中文至少填一个。");
            return null;
        }

        var folderPath = GetVideoFolderPath(_currentAssetLibrary);
        var updatedPath = new VideoAssetService().UpdateRemark(folderPath, videoPath, remarkInput);
        if (updatedPath is null)
        {
            return null;
        }

        RenameVideoAudioTrack(folderPath, videoPath, updatedPath);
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

    private static void RenameVideoAudioTrack(string folderPath, string oldVideoPath, string newVideoPath)
    {
        var oldAudio = VideoAssetService.GetAudioPath(folderPath, oldVideoPath);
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

            File.Copy(sourcePath, videoPath, overwrite: true);
            var folderPath = GetVideoFolderPath(_currentAssetLibrary);
            var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
            if (File.Exists(audioPath))
            {
                File.Delete(audioPath);
            }

            await ExtractMissingVideoAudioAsync(folderPath);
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

        var updatedPath = await RenameVideoAsync(_playingVideoPath);
        if (updatedPath is not null)
        {
            await ShowVideoDetailPageAsync(updatedPath);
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

        if (await DeleteVideoAsync(_playingVideoPath))
        {
            await GoBackOneAssetLayerAsync();
        }
    }

    private async Task<bool> DeleteVideoAsync(string videoPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(videoPath))
        {
            return false;
        }

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "删除视频",
            $"确定删除 {Path.GetFileName(videoPath)} 吗？",
            "删除",
            "取消",
            PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
        if (!confirmed)
        {
            return false;
        }

        var folderPath = GetVideoFolderPath(_currentAssetLibrary);
        var audioPath = VideoAssetService.GetAudioPath(folderPath, videoPath);
        new VideoAssetService().DeleteAndNormalize(folderPath, videoPath);
        TryDeleteFile(audioPath);
        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        RequestDelayedRefresh();
        ShowFloatingTip(InfoBarSeverity.Success, "视频已删除", Path.GetFileName(videoPath));
        return true;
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

        // 音轨跟着视频改名；整批换名要两段式搬，避免 A→B、B→C 这种链式覆盖。
        RenameVideoAudioTracks(folderPath, beforePaths, afterPaths);

        TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        if (AssetBrowserHost is not null)
        {
            await FillAssetBrowserWithVideosAsync(AssetBrowserHost, _currentAssetLibrary);
        }

        RequestDelayedRefresh();
        ShowFloatingTip(InfoBarSeverity.Success, "视频顺序已调整", $"{afterPaths.Count} 个文件");
    }
}
