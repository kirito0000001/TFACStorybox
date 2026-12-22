using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private const int VideoCardColumns = 4;
    private const double VideoCardMinWidth = 240;
    private const double VideoCardMaxWidth = 420;
    private const double VideoCardWrapSlack = 32;
    private const int VideoThumbnailDecodePixelWidth = 854;

    private static readonly SemaphoreSlim VideoPosterGate = new(2);
    private static readonly ConcurrentDictionary<string, byte> FailedVideoPosters = new(StringComparer.OrdinalIgnoreCase);
    private double _lastVideoCardWidth = double.NaN;
    private bool _isResizingVideoCards;
    private bool _isVideoCardWidthRefreshQueued;

    private static double ComputeVideoCardWidth(Controls.AssetBrowser browser)
    {
        var available = browser.CardsHost.ActualWidth;
        if (double.IsNaN(available) || available <= 0)
        {
            available = browser.ActualWidth;
        }

        if (double.IsNaN(available) || available <= 0)
        {
            available = 1120;
        }

        var usable = available - AssetBrowserGridHorizontalPadding - VideoCardWrapSlack;
        var width = Math.Floor(usable / VideoCardColumns) - CardShell.CardGap;
        return Math.Clamp(width, VideoCardMinWidth, VideoCardMaxWidth);
    }

    private void QueueVideoCardWidthRefresh(Controls.AssetBrowser browser)
    {
        if (_isVideoCardWidthRefreshQueued)
        {
            return;
        }

        _isVideoCardWidthRefreshQueued = true;
        browser.CardsHost.DispatcherQueue.TryEnqueue(() =>
        {
            _isVideoCardWidthRefreshQueued = false;
            browser.CardsHost.UpdateLayout();
            ResizeVideoCardsIfNeeded(browser);
        });
    }

    private void ResizeVideoCardsIfNeeded(Controls.AssetBrowser browser)
    {
        if (_isResizingVideoCards ||
            _isAssetCategoryLayerOpen ||
            !string.Equals(_currentAssetCategoryKey, "videos", StringComparison.OrdinalIgnoreCase) ||
            browser.TotalCardCount == 0)
        {
            return;
        }

        var width = ComputeVideoCardWidth(browser);
        if (!double.IsNaN(_lastVideoCardWidth) && Math.Abs(width - _lastVideoCardWidth) < 0.5)
        {
            return;
        }

        _lastVideoCardWidth = width;
        _isResizingVideoCards = true;
        try
        {
            browser.ResizeCards(width, Math.Round(width * 9 / 16));
        }
        finally
        {
            _isResizingVideoCards = false;
        }
    }

    private void FillAssetBrowserWithVideos(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
    {
        var folderPath = GetVideoFolderPath(assetLibrary);
        var readWatch = Stopwatch.StartNew();
        var orderedPaths = VideoAssetService.GetFilePaths(folderPath);
        var readMilliseconds = readWatch.ElapsedMilliseconds;
        AppendLog(LogKind.Info, $"已加载视频：{orderedPaths.Count} 个文件。");
        SetAssetLibraryPath(folderPath);
        ConfigureMoveAsset(
            () => VideoAssetService.GetFilePaths(GetVideoFolderPath(assetLibrary)).Cast<object>().ToList(),
            items => ApplyVideoOrderAsync(items.Cast<string>().ToList()));

        var cardWidth = ComputeVideoCardWidth(browser);
        _lastVideoCardWidth = cardWidth;
        var cardHeight = Math.Round(cardWidth * 9 / 16);
        var titleFontSize = cardWidth < 300 ? 13 : 14;

        var groupWatch = Stopwatch.StartNew();
        var variantsExpanded = IsVariantsExpanded("videos");
        var groups = variantsExpanded
            ? orderedPaths.Select(path => AssetVariantGroup.Single(path)).ToList()
            : AssetVariantGroupingService.BuildGroups(
                orderedPaths,
                path => VideoAssetService.ParseFileName(path).Remark);
        var groupMilliseconds = groupWatch.ElapsedMilliseconds;

        var buildWatch = Stopwatch.StartNew();
        var cards = new List<object>();
        var variantGroupCount = 0;
        foreach (var group in groups)
        {
            if (group.IsVariantGroup)
            {
                variantGroupCount++;
            }

            var path = group.CoverPath;
            var preview = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            _ = LoadVideoPosterAsync(assetLibrary, path, preview);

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
            if (variantsExpanded || !group.IsVariantGroup)
            {
                AttachVideoCardInteractions(card, path);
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
        var buildMilliseconds = buildWatch.ElapsedMilliseconds;

        var setCardsWatch = Stopwatch.StartNew();
        browser.SetCards(cards);
        var setCardsMilliseconds = setCardsWatch.ElapsedMilliseconds;
        _ = ReconcileVideoAudioCacheAsync(assetLibrary);
        AppendLog(
            LogKind.Info,
            $"[性能] 视频分类：读目录 {readMilliseconds} ms / 分组 {groupMilliseconds} ms / 建卡 {buildMilliseconds} ms / SetCards {setCardsMilliseconds} ms（{orderedPaths.Count} 个文件，{cards.Count} 张卡，{variantGroupCount} 个差分组合）");
    }

    private void AttachVideoCardInteractions(Button card, string path)
    {
        card.Click += async (_, _) =>
        {
            if (await TryCompleteMoveAssetAsync(path))
            {
                return;
            }

            PlaySelectionSound();
            await ShowVideoDetailPageAsync(path);
        };
        card.PointerMoved += Card_PointerMoved;
        card.ContextRequested += Card_ContextRequested;
        card.RightTapped += Card_RightTapped;

        void EnsureContextMenu()
        {
            if (IsMovingAsset || card.ContextFlyout is not null)
            {
                return;
            }

            card.ContextFlyout = CreateVideoCardMenu(card, path);
        }

        card.PointerEntered += (_, _) => EnsureContextMenu();
        card.GotFocus += (_, _) => EnsureContextMenu();
        card.ContextRequested += (_, _) => EnsureContextMenu();
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(card, Path.GetFileNameWithoutExtension(path));
    }

    private MenuFlyout CreateVideoCardMenu(Button card, string path)
    {
        return GridViewItemFactory.CreateMenu(
            GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameVideoAsync(path)),
            GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveAsset(path, card)),
            GridViewItemFactory.CreateMenuItem("规整格式", async (_, _) => await NormalizeVideoFromCardAsync(path)),
            GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceVideoAsync(path)),
            GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteVideoAsync(path)));
    }

    private async Task NormalizeVideoFromCardAsync(string videoPath)
    {
        if (_currentAssetLibrary is not { } library)
        {
            return;
        }

        await NormalizeVideoFormatAsync(library, videoPath);
    }

    private async Task ReconcileVideoAudioCacheAsync(AssetLibraryInfo library)
    {
        var watch = Stopwatch.StartNew();
        var audioFolder = VideoAssetService.GetAudioFolderPath(GetVideoFolderPath(library));
        try
        {
            var recovered = await Task.Run(() =>
            {
                if (!Directory.Exists(audioFolder))
                {
                    return 0;
                }

                var wavPaths = Directory.EnumerateFiles(audioFolder, "*.wav").ToList();
                return BgmLoudnessCacheService.ReconcileFolder(
                    library.Path,
                    "视频音轨",
                    audioFolder,
                    wavPaths);
            });
            if (recovered > 0)
            {
                AppendLog(LogKind.Info, $"响度缓存按指纹找回 {recovered} 条（视频音轨）。");
            }

            AppendLog(
                LogKind.Info,
                $"[性能] 视频音轨缓存对账：{watch.ElapsedMilliseconds} ms（{recovered} 条）");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"视频音轨缓存对账失败：{audioFolder}", error);
        }
    }

    private async Task LoadVideoPosterAsync(AssetLibraryInfo library, string videoPath, Image preview)
    {
        var posterPath = VideoAssetService.GetPosterCachePath(videoPath);
        if (posterPath is null || FailedVideoPosters.ContainsKey(posterPath))
        {
            return;
        }

        try
        {
            if (!File.Exists(posterPath) && !await EnsureVideoPosterAsync(library, videoPath, posterPath))
            {
                return;
            }

            if (File.Exists(posterPath))
            {
                await ThumbnailFactory.LoadThumbnailFromFileAsync(preview, posterPath, VideoThumbnailDecodePixelWidth);
            }
        }
        catch (Exception error)
        {
            FailedVideoPosters[posterPath] = 0;
            ToolboxLog.Warn($"加载视频海报失败：{videoPath}", error);
        }
    }

    /// <summary>海报从**时长的一半**抽：很多视频开头是黑屏，抽第一帧会得到一张全黑卡。</summary>
    private async Task<bool> EnsureVideoPosterAsync(AssetLibraryInfo library, string videoPath, string posterPath)
    {
        await VideoPosterGate.WaitAsync();
        try
        {
            if (File.Exists(posterPath) && new FileInfo(posterPath).Length > 0)
            {
                return true;
            }

            var ffmpeg = ResolveFfmpegPathOrNull();
            if (ffmpeg is null)
            {
                return false;
            }

            var duration = (await GetVideoProbeAsync(library, videoPath)).Info.Duration;
            var seekSeconds = duration > TimeSpan.Zero ? duration.TotalSeconds / 2d : 0d;
            Directory.CreateDirectory(Path.GetDirectoryName(posterPath)!);
            var result = await RunProcessWithResultAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                 "-ss", seekSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                 "-i", videoPath,
                 "-frames:v", "1",
                 "-vf", "scale=640:-2",
                 "-q:v", "3",
                 posterPath],
                CancellationToken.None);
            if (result.ExitCode == 0 && File.Exists(posterPath) && new FileInfo(posterPath).Length > 0)
            {
                FailedVideoPosters.TryRemove(posterPath, out _);
                return true;
            }

            TryDeleteFile(posterPath);
            FailedVideoPosters[posterPath] = 0;
            ToolboxLog.Warn($"抽视频海报失败：{videoPath}（{result.StandardError.Trim()}）");
            return false;
        }
        catch (Exception error)
        {
            FailedVideoPosters[posterPath] = 0;
            ToolboxLog.Warn($"抽视频海报失败：{videoPath}", error);
            return false;
        }
        finally
        {
            VideoPosterGate.Release();
        }
    }

    private async Task ImportVideosFromPickerAsync()
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary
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
        if (count < 0)
        {
            return;
        }

        ShowFloatingTip(
            count > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
            count > 0 ? "视频已导入" : "没有导入视频",
            count > 0 ? $"已导入 {count} 个文件。" : "选择的文件没有可导入内容。",
            logMessage: $"导入视频：{count} 个文件。");
    }

    private async Task<int> ImportVideosAsync(IEnumerable<string> sourcePaths)
    {
        if (_currentAssetLibrary is not { } library)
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

        var folderPath = GetVideoFolderPath(library);
        SetVoiceBusyOverlay(true, "正在导入视频…");
        try
        {
            var count = await Task.Run(() => new VideoAssetService().ImportFiles(folderPath, validPaths));
            if (count == 0)
            {
                return 0;
            }

            TouchAssetLibraryLastEditedAt(library);
            if (IsCurrentAssetLibrary(library))
            {
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
            }

            return count;
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "视频导入失败",
                "错误详情已写入 Log。",
                error,
                $"导入视频失败：{validPaths.Count} 个文件");
            return -1;
        }
        finally
        {
            SetVoiceBusyOverlay(false);
        }
    }
}
