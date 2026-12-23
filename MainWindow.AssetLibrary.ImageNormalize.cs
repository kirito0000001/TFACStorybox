using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 背景图 / 道具图片的「规整」（清晰度上限）与初始文件。
///
/// 只限宽度 1920：等比缩、不裁切、不放大，目的是省占用。
/// 判据在 <see cref="AssetImageSpec"/>，这里只负责事务：
/// 备份 → 缩放编码 → 原子替换 → 刷新界面。
///
/// 【备份在哪】和音频 / 视频 / 立绘同一套「初始文件」制度：
/// <c>&lt;项目&gt;/Assets/源文件/规整前原件/&lt;分类&gt;/&lt;文件名&gt;</c>
/// （新结构；老素材库退回 <c>DerivedDataRoot/&lt;分类&gt;Originals</c>）。
/// 单份、永不覆盖：第一次被工具改动前是哪一版，还原就回哪一版。
///
/// 【回退】查看器右栏「还原初始文件」+ 路径栏 ⚙ 里的「还原全部初始文件」。
/// 还原会把备份删掉（工作文件已经等于最初版，留着只会让"可还原"这个信号失真），
/// 和 BGM 还原的口径一致。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>1920 宽上限。放在服务层，界面文案要用同一个数。</summary>
    private static int ImageAssetMaxWidth => AssetImageSpec.MaxWidth;

    private readonly AssetImageNormalizationService _assetImageNormalizationService = new();

    /// <summary>状态行异步读尺寸的版本号；翻图/关页后旧结果作废。</summary>
    private int _imageAssetNormalizeStatusRequest;

    /// <summary>单张 / 批量共用一个防重入开关：规整期间不允许再起一次。</summary>
    private bool _imageAssetNormalizeRunning;

    // ---------------- 分类识别 ----------------

    /// <summary>分类 key → 中文目录名；不是图集分类返回 null。</summary>
    private static string? GetImageSetCategoryName(string? categoryKey) => categoryKey switch
    {
        "backgrounds" => "背景图",
        "props" => "道具图片",
        _ => null
    };

    /// <summary>
    /// 这张图属于哪个图集分类（按**所在目录**判断，不认文件名前缀）。
    /// 源文件分区、项目图标、立绘图层都不返回分类 —— 它们不该被规整。
    /// </summary>
    private string? GetImageAssetCategoryName(string imagePath)
    {
        if (_browsingSourceFiles || string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        return GetImageSetCategoryKey(imagePath) switch
        {
            "backgrounds" => "背景图",
            "props" => "道具图片",
            _ => null
        };
    }

    private string? GetImageSetFolderPath(string categoryName)
    {
        if (_currentAssetLibrary is null)
        {
            return null;
        }

        return categoryName switch
        {
            "背景图" => GetBackgroundFolderPath(_currentAssetLibrary),
            "道具图片" => GetPropImageFolderPath(_currentAssetLibrary),
            _ => null
        };
    }

    // ---------------- 初始文件 ----------------

    private string? GetImageAssetOriginalsRootPath(string categoryName)
    {
        if (_currentAssetLibrary is null)
        {
            return null;
        }

        // 新结构：和音频/视频/立绘同一个"规整前原件"根，删了素材库也不会丢；
        // 老结构（素材库独立）：DerivedDataRoot 下的 <分类>Originals。
        return _currentAssetLibrary.IsProjectScoped
            ? GetProjectSourceArchiveCategoryFolderPath(_currentAssetLibrary.ProjectPath!, categoryName)
            : Path.Combine(_currentAssetLibrary.DerivedDataRoot, categoryName + "Originals");
    }

    private string? GetImageAssetOriginalPath(string imagePath)
    {
        var categoryName = GetImageAssetCategoryName(imagePath);
        var root = categoryName is null ? null : GetImageAssetOriginalsRootPath(categoryName);
        return root is null ? null : Path.Combine(root, Path.GetFileName(imagePath));
    }

    private bool HasImageAssetOriginal(string imagePath)
    {
        var originalPath = GetImageAssetOriginalPath(imagePath);
        return originalPath is not null && File.Exists(originalPath);
    }

    /// <summary>存第一版；已有就不覆盖（和 BGM / 视频 / 立绘同一条口径）。失败返回 false。</summary>
    private bool BackupImageAssetOriginal(string imagePath)
    {
        var originalPath = GetImageAssetOriginalPath(imagePath);
        if (originalPath is null || !File.Exists(imagePath))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!);
            if (!File.Exists(originalPath))
            {
                File.Copy(imagePath, originalPath, overwrite: false);
            }

            return File.Exists(originalPath);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"备份图片初始文件失败：{Path.GetFileName(imagePath)}", error);
            return false;
        }
    }

    private void DeleteImageAssetOriginal(string imagePath)
    {
        var originalPath = GetImageAssetOriginalPath(imagePath);
        if (originalPath is null || !File.Exists(originalPath))
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteFile(originalPath);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"删除图片初始文件失败：{Path.GetFileName(imagePath)}", error);
        }
    }

    /// <summary>改名时初始文件跟着改名：否则一次重命名，「还原初始文件」就找不到它了。</summary>
    private void RenameImageAssetOriginal(string oldPath, string newPath)
    {
        if (PathsEqual(oldPath, newPath))
        {
            return;
        }

        var oldOriginalPath = GetImageAssetOriginalPath(oldPath);
        if (oldOriginalPath is null || !File.Exists(oldOriginalPath))
        {
            return;
        }

        var newOriginalPath = GetImageAssetOriginalPath(newPath);
        if (newOriginalPath is null)
        {
            return;
        }

        try
        {
            if (File.Exists(newOriginalPath))
            {
                RecycleBinUtility.DeleteFile(oldOriginalPath);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(newOriginalPath)!);
            File.Move(oldOriginalPath, newOriginalPath);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"迁移图片初始文件失败：{Path.GetFileName(oldPath)}", error);
        }
    }

    /// <summary>
    /// 重排 / 删除后按位置迁移初始文件（编号变了但还是同一张）。
    ///
    /// 【为什么两段式】直接一对一改名会在"编号互换"时丢备份：
    /// 把 BG05 的备份落到 BG06 时，BG06 那份备份还叫 BG06，会被当成重复项清掉；
    /// 等轮到 BG06 想迁移时，它已经没了。先把旧备份全挪到临时名，再统一落位，
    /// 这样任何一步都只是"搬走"，不会覆盖别人。
    /// </summary>
    private void MigrateImageAssetOriginalsByPosition(
        IReadOnlyList<string> beforePaths,
        IReadOnlyList<string> afterPaths)
    {
        var count = Math.Min(beforePaths.Count, afterPaths.Count);
        var staged = new List<(string Temp, string Target)>(count);
        for (var index = 0; index < count; index++)
        {
            if (PathsEqual(beforePaths[index], afterPaths[index]))
            {
                continue;
            }

            var oldOriginalPath = GetImageAssetOriginalPath(beforePaths[index]);
            var newOriginalPath = GetImageAssetOriginalPath(afterPaths[index]);
            if (oldOriginalPath is null || newOriginalPath is null || !File.Exists(oldOriginalPath))
            {
                continue;
            }

            var tempPath = oldOriginalPath + $".migrating-{Guid.NewGuid():N}";
            try
            {
                File.Move(oldOriginalPath, tempPath);
                staged.Add((tempPath, newOriginalPath));
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Warning, $"暂存图片初始文件失败：{Path.GetFileName(oldOriginalPath)}", error);
            }
        }

        foreach (var (temp, target) in staged)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    RecycleBinUtility.DeleteFile(target);
                }

                File.Move(temp, target);
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Warning, $"落位图片初始文件失败：{Path.GetFileName(temp)}", error);
            }
        }
    }

    /// <summary>用初始文件覆盖当前图。只搬字节，不碰界面；调用方负责确认与刷新。</summary>
    private bool TryRestoreImageAssetFromOriginal(string imagePath, out string error)
    {
        error = string.Empty;
        var originalPath = GetImageAssetOriginalPath(imagePath);
        if (originalPath is null || !File.Exists(originalPath))
        {
            error = "没有初始文件。";
            return false;
        }

        try
        {
            File.Copy(originalPath, imagePath, overwrite: true);
        }
        catch (Exception copyError)
        {
            error = $"覆盖文件失败：{copyError.Message}";
            return false;
        }

        DeleteImageAssetOriginal(imagePath);
        return true;
    }

    // ---------------- 右栏：规整状态行 ----------------

    /// <summary>
    /// 《编辑》卡里那行「规整图片」的总入口：立绘图层走规整页那套状态，
    /// 背景图 / 道具图走宽度上限这套。显隐归 <see cref="UpdateBackgroundImageViewerEditCard"/>。
    /// </summary>
    private async Task UpdateImageViewerNormalizeButtonAsync(
        (int Width, int Height)? knownSize = null,
        bool hasKnownSize = false)
    {
        if (_viewingCharacterLayer is not null)
        {
            await UpdatePortraitNormalizeButtonAsync();
            return;
        }

        await UpdateImageAssetNormalizeButtonAsync(knownSize, hasKnownSize);
    }

    /// <summary>
    /// 《编辑》卡里那行「规整图片」的**值**。显隐归 <see cref="UpdateBackgroundImageViewerEditCard"/>。
    ///
    /// 立绘层仍然走 <see cref="UpdatePortraitNormalizeButtonAsync"/>（开独立规整页），
    /// 背景图 / 道具图在这里判"宽度是否超过 1920"。
    /// </summary>
    private async Task UpdateImageAssetNormalizeButtonAsync(
        (int Width, int Height)? knownSize = null,
        bool hasKnownSize = false)
    {
        if (BackgroundImageViewerNormalizeButton is null)
        {
            return;
        }

        if (_viewingCharacterLayer is not null || _viewingBackgroundImagePath is not { } imagePath)
        {
            return;
        }

        var categoryName = GetImageAssetCategoryName(imagePath);
        if (categoryName is null)
        {
            return;
        }

        var request = ++_imageAssetNormalizeStatusRequest;
        BackgroundImageViewerNormalizeButton.IsReadOnly = true;
        BackgroundImageViewerNormalizeButton.Value = "检查中…";
        if (DefaultAssetService.IsProtectedDefault(imagePath))
        {
            BackgroundImageViewerNormalizeButton.Value = "默认素材";
            ToolTipService.SetToolTip(
                BackgroundImageViewerNormalizeButton,
                "黑白透明三张默认背景是随程序走的纯色图，不需要规整。");
            return;
        }

        var size = hasKnownSize
            ? knownSize
            : await AssetImageNormalizationService.TryReadSizeAsync(imagePath);
        if (request != _imageAssetNormalizeStatusRequest ||
            _viewingBackgroundImagePath is not { } currentPath ||
            !PathsEqual(currentPath, imagePath))
        {
            return;
        }

        if (size is not { } sizeValue)
        {
            BackgroundImageViewerNormalizeButton.Value = "读不出尺寸";
            ToolTipService.SetToolTip(BackgroundImageViewerNormalizeButton, "读图片头失败，这张图这次不规整。");
            return;
        }

        var needsDownscale = AssetImageNormalizationService.NeedsDownscale(sizeValue.Width);
        var targetHeight = AssetImageNormalizationService.GetTargetHeight(sizeValue.Width, sizeValue.Height);
        // 值只写结论：尺寸在右栏「文件」卡里已经有了，这里再堆一遍会被挤成省略号。
        BackgroundImageViewerNormalizeButton.Value = needsDownscale ? "需要规整" : "已合规";
        BackgroundImageViewerNormalizeButton.IsReadOnly = !needsDownscale;
        ToolTipService.SetToolTip(
            BackgroundImageViewerNormalizeButton,
            needsDownscale
                ? $"当前 {sizeValue.Width}×{sizeValue.Height}；会等比缩成 {ImageAssetMaxWidth}×{targetHeight}，不裁切；原图备份到 源文件/规整前原件/{categoryName}。"
                : $"宽度已经不超过 {ImageAssetMaxWidth}，不放大、不再动这个文件。");
    }

    /// <summary>右栏「还原初始文件」行：立绘层走原来那套，背景图/道具图看有没有备份。</summary>
    private void UpdateImageViewerRestoreButton()
    {
        if (BackgroundImageViewerRestoreButton is null)
        {
            return;
        }

        if (_viewingCharacterLayer is not null)
        {
            UpdateCharacterLayerRestoreButton();
            return;
        }

        if (_viewingBackgroundImagePath is { } imagePath &&
            GetImageAssetCategoryName(imagePath) is not null)
        {
            var hasOriginal = HasImageAssetOriginal(imagePath);
            BackgroundImageViewerRestoreButton.Visibility = Visibility.Visible;
            BackgroundImageViewerRestoreButton.Value = hasOriginal ? "可还原" : "无初始文件";
            BackgroundImageViewerRestoreButton.IsReadOnly = !hasOriginal;
            return;
        }

        BackgroundImageViewerRestoreButton.Visibility = Visibility.Collapsed;
    }

    // ---------------- 单张规整 ----------------

    /// <summary>查看器里点「规整图片」（背景图 / 道具图）。带确认框。</summary>
    private async Task<bool> NormalizeViewedImageAssetAsync(string imagePath)
    {
        var categoryName = GetImageAssetCategoryName(imagePath);
        if (categoryName is null || !File.Exists(imagePath))
        {
            return false;
        }

        if (DefaultAssetService.IsProtectedDefault(imagePath))
        {
            ShowFloatingTip(
                InfoBarSeverity.Informational,
                "默认素材不用规整",
                $"{Path.GetFileName(imagePath)} 是随程序走的纯色背景。");
            return false;
        }

        var size = await AssetImageNormalizationService.TryReadSizeAsync(imagePath);
        if (size is not { } sizeValue)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "读不出图片尺寸", Path.GetFileName(imagePath));
            return false;
        }

        if (!AssetImageNormalizationService.NeedsDownscale(sizeValue.Width))
        {
            ShowFloatingTip(
                InfoBarSeverity.Informational,
                "已经在宽度上限内",
                $"当前 {sizeValue.Width}×{sizeValue.Height}；宽度不超过 {ImageAssetMaxWidth} 的图不放大。");
            return false;
        }

        var targetHeight = AssetImageNormalizationService.GetTargetHeight(sizeValue.Width, sizeValue.Height);
        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "规整图片",
            $"{Path.GetFileName(imagePath)}\n"
            + $"{sizeValue.Width}×{sizeValue.Height} → {ImageAssetMaxWidth}×{targetHeight}"
            + "（等比缩放，不裁切、不补边）\n"
            + $"原图会存到「源文件/规整前原件/{categoryName}」，之后可以还原。",
            "规整",
            "取消"));
        if (!confirmed)
        {
            return false;
        }

        if (_imageAssetNormalizeRunning)
        {
            return false;
        }

        _imageAssetNormalizeRunning = true;
        try
        {
            if (!await ApplyImageAssetNormalizeAsync(imagePath, categoryName, sizeValue, CancellationToken.None))
            {
                return false;
            }

            TouchAssetLibraryLastEditedAtIfAvailable();
            await RefreshImageAssetAfterNormalizeAsync(imagePath);
            return true;
        }
        finally
        {
            _imageAssetNormalizeRunning = false;
        }
    }

    /// <summary>
    /// 真正动文件的那一步：备份 → 编码到临时文件 → 原子替换。
    /// 任何一步失败都**不碰原图**（备份是第一步，编码写的是临时文件）。
    ///
    /// <paramref name="interactive"/> = 单张点击。批量时不弹提示（81 张挨个弹没法看），
    /// 失败只写 Log，最后在进度条上汇总。
    /// </summary>
    private async Task<bool> ApplyImageAssetNormalizeAsync(
        string imagePath,
        string categoryName,
        (int Width, int Height) size,
        CancellationToken cancellationToken,
        bool interactive = true)
    {
        if (!BackupImageAssetOriginal(imagePath))
        {
            if (interactive)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "规整未开始",
                    "创建初始文件备份失败，原图没有改动。");
            }
            else
            {
                AppendLog(LogKind.Warning, $"规整{categoryName}跳过（初始文件备份失败）：{Path.GetFileName(imagePath)}");
            }

            return false;
        }

        var tempPath = Path.Combine(
            GetImageSetFolderOf(imagePath),
            $".normalize-{Guid.NewGuid():N}.png.tmp");
        try
        {
            var output = await _assetImageNormalizationService.WriteDownscaledPngAsync(
                imagePath,
                tempPath,
                cancellationToken);
            // 同一目录下的覆盖移动：编码已经成功，失败也只影响这一次替换，不会留半截原图。
            File.Move(tempPath, imagePath, overwrite: true);
            AppendLog(
                LogKind.User,
                $"规整{categoryName}：{Path.GetFileName(imagePath)} {size.Width}×{size.Height} → {output.Width}×{output.Height}");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            if (interactive)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "规整失败",
                    "原图没有改动。错误详情已写入 Log。",
                    error,
                    $"规整{categoryName}失败：{Path.GetFileName(imagePath)}");
            }
            else
            {
                AppendLog(LogKind.Warning, $"规整{categoryName}失败：{Path.GetFileName(imagePath)}", error);
            }

            return false;
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private void TouchAssetLibraryLastEditedAtIfAvailable()
    {
        if (_currentAssetLibrary is not null)
        {
            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
        }
    }

    /// <summary>规整/还原之后：卡片、查看器、右栏三处一起对上。</summary>
    private async Task RefreshImageAssetAfterNormalizeAsync(string imagePath)
    {
        RefreshImageSetCardsFor(imagePath);
        RequestDelayedRefresh();

        if (_viewingBackgroundImagePath is not null &&
            PathsEqual(_viewingBackgroundImagePath, imagePath))
        {
            // 文件换过了：图必须重新读，不能沿用旧 Source（尺寸/内容都变了）。
            BackgroundImageViewerImage.Source = null;
            await ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, imagePath);
            ResetBackgroundImageViewerTransform();
            UpdateImageViewerFilmstrip(imagePath, refreshThumbnails: true);
            await RefreshBackgroundImageViewerInfoAsync();
        }

        UpdateImageViewerRestoreButton();
        await UpdateImageAssetNormalizeButtonAsync();
        await UpdateImageSetNormalizeSettingsContentAsync();
    }

    // ---------------- 批量规整 / 批量还原 ----------------

    /// <summary>⚙ 里当前分类有多少张要规整。0 = 全部已在上限内。</summary>
    private async Task<(int Pending, int Total)> CountPendingImageAssetsAsync(string folderPath)
    {
        var allPaths = ImageSetService.GetFilePaths(folderPath);
        var pending = 0;
        foreach (var path in allPaths)
        {
            if (DefaultAssetService.IsProtectedDefault(path))
            {
                continue;
            }

            var size = await AssetImageNormalizationService.TryReadSizeAsync(path);
            if (size is { } sizeValue && AssetImageNormalizationService.NeedsDownscale(sizeValue.Width))
            {
                pending++;
            }
        }

        return (pending, allPaths.Count);
    }

    private async Task NormalizeAllImageAssetsAsync()
    {
        if (_currentAssetLibrary is null || _imageAssetNormalizeRunning)
        {
            return;
        }

        var library = _currentAssetLibrary;
        var categoryName = GetImageSetCategoryName(_currentAssetCategoryKey);
        var folderPath = categoryName is null ? null : GetImageSetFolderPath(categoryName);
        if (categoryName is null || folderPath is null)
        {
            return;
        }

        var (pending, total) = await CountPendingImageAssetsAsync(folderPath);
        if (_currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            !string.Equals(GetImageSetCategoryName(_currentAssetCategoryKey), categoryName, StringComparison.Ordinal))
        {
            return;
        }

        if (pending == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Informational,
                "全部已在上限内",
                $"{categoryName}：{total} 张图的宽度都不超过 {ImageAssetMaxWidth}，没有可规整的。");
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "规整全部" + categoryName,
            $"将把 {pending} 张宽度超过 {ImageAssetMaxWidth} 的图等比缩到 {ImageAssetMaxWidth} 宽"
            + "（不裁切、不补边、比上限窄的不放大）。\n"
            + $"原图会存到「源文件/规整前原件/{categoryName}」，之后可以还原。",
            "开始规整",
            "取消"));
        if (!confirmed)
        {
            return;
        }

        // 确认框期间可能换了分类/项目：位置一变，这批目标就不再是"当前分类"了，别继续。
        if (_currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            !string.Equals(GetImageSetCategoryName(_currentAssetCategoryKey), categoryName, StringComparison.Ordinal))
        {
            return;
        }

        _imageAssetNormalizeRunning = true;
        AppendLog(LogKind.User, $"开始规整{categoryName}：待处理 {pending} 张");
        var succeeded = 0;
        var failed = 0;
        var processed = 0;
        try
        {
            var paths = ImageSetService.GetFilePaths(folderPath)
                .Where(path => !DefaultAssetService.IsProtectedDefault(path))
                .ToList();
            ShowGlobalProgress($"规整{categoryName}", $"0 / {pending}");
            foreach (var path in paths)
            {
                var cancellationToken = GetGlobalProgressCancellationToken();
                cancellationToken.ThrowIfCancellationRequested();

                var size = await AssetImageNormalizationService.TryReadSizeAsync(path);
                if (size is not { } sizeValue ||
                    !AssetImageNormalizationService.NeedsDownscale(sizeValue.Width))
                {
                    continue;
                }

                processed++;
                UpdateGlobalProgress(
                    $"正在规整 {Path.GetFileName(path)}",
                    processed * 100d / pending,
                    $"{processed} / {pending}");
                try
                {
                    if (await ApplyImageAssetNormalizeAsync(
                        path,
                        categoryName,
                        sizeValue,
                        cancellationToken,
                        interactive: false))
                    {
                        succeeded++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error)
                {
                    failed++;
                    AppendLog(LogKind.Warning, $"规整{categoryName}失败：{Path.GetFileName(path)}", error);
                }
            }

            CompleteGlobalProgress(
                $"已规整{categoryName}",
                $"成功 {succeeded} 张" + (failed > 0 ? $"，失败 {failed} 张（见 Log）" : string.Empty));
            _ = HideGlobalProgressAfterDelayAsync();
            if (_currentAssetLibrary is not null && PathsEqual(_currentAssetLibrary.Path, library.Path))
            {
                TouchAssetLibraryLastEditedAt(library);
            }

            AppendLog(
                LogKind.User,
                $"完成规整{categoryName}：成功 {succeeded} 张" +
                (failed > 0 ? $"，失败 {failed} 张。" : "。"));
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("已取消规整", $"已处理 {succeeded} 张");
            _ = HideGlobalProgressAfterDelayAsync();
            AppendLog(LogKind.User, $"已取消规整{categoryName}：已处理 {succeeded} 张。");
        }
        finally
        {
            _imageAssetNormalizeRunning = false;
        }

        RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        await UpdateImageSetNormalizeSettingsContentAsync();
    }

    private async Task RestoreAllImageAssetsAsync()
    {
        if (_currentAssetLibrary is null || _imageAssetNormalizeRunning)
        {
            return;
        }

        var library = _currentAssetLibrary;
        var categoryName = GetImageSetCategoryName(_currentAssetCategoryKey);
        var folderPath = categoryName is null ? null : GetImageSetFolderPath(categoryName);
        if (categoryName is null || folderPath is null)
        {
            return;
        }

        var targets = ImageSetService.GetFilePaths(folderPath)
            .Where(HasImageAssetOriginal)
            .ToList();
        if (targets.Count == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Informational,
                "没有可还原的初始文件",
                $"{categoryName}里还没有被规整/替换过的图。");
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "还原全部初始文件",
            $"将用初始文件覆盖 {targets.Count} 张{categoryName}，当前规整后的内容会丢失。",
            "还原",
            "取消"));
        if (!confirmed)
        {
            return;
        }

        if (_currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            !string.Equals(GetImageSetCategoryName(_currentAssetCategoryKey), categoryName, StringComparison.Ordinal))
        {
            return;
        }

        _imageAssetNormalizeRunning = true;
        AppendLog(LogKind.User, $"开始还原{categoryName}初始文件：{targets.Count} 张");
        var succeeded = 0;
        var failed = 0;
        try
        {
            ShowGlobalProgress($"还原{categoryName}初始文件", $"0 / {targets.Count}");
            for (var index = 0; index < targets.Count; index++)
            {
                var cancellationToken = GetGlobalProgressCancellationToken();
                cancellationToken.ThrowIfCancellationRequested();
                var path = targets[index];
                if (TryRestoreImageAssetFromOriginal(path, out var error))
                {
                    succeeded++;
                }
                else
                {
                    failed++;
                    AppendLog(LogKind.Warning, $"还原{categoryName}初始文件失败：{Path.GetFileName(path)}（{error}）");
                }

                UpdateGlobalProgress(
                    $"已还原 {Path.GetFileName(path)}",
                    (index + 1) * 100d / targets.Count,
                    $"{index + 1} / {targets.Count}");
            }

            CompleteGlobalProgress(
                $"已还原{categoryName}",
                $"成功 {succeeded} 张" + (failed > 0 ? $"，失败 {failed} 张（见 Log）" : string.Empty));
            _ = HideGlobalProgressAfterDelayAsync();
            if (_currentAssetLibrary is not null && PathsEqual(_currentAssetLibrary.Path, library.Path))
            {
                TouchAssetLibraryLastEditedAt(library);
            }

            AppendLog(
                LogKind.User,
                $"完成还原{categoryName}初始文件：成功 {succeeded} 张" +
                (failed > 0 ? $"，失败 {failed} 张。" : "。"));
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("已取消还原", $"已处理 {succeeded} 张");
            _ = HideGlobalProgressAfterDelayAsync();
            AppendLog(LogKind.User, $"已取消还原{categoryName}初始文件：已处理 {succeeded} 张。");
        }
        finally
        {
            _imageAssetNormalizeRunning = false;
        }

        RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        await UpdateImageSetNormalizeSettingsContentAsync();
    }

    /// <summary>单张还原（查看器右栏）。确认后覆盖并删掉初始文件。</summary>
    private async Task<bool> RestoreViewedImageAssetAsync(string imagePath)
    {
        if (GetImageAssetCategoryName(imagePath) is not { } categoryName || !File.Exists(imagePath))
        {
            return false;
        }

        if (!HasImageAssetOriginal(imagePath))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没有初始文件",
                "这张图还没被规整或替换过，不需要还原。");
            return false;
        }

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            $"还原{categoryName}初始文件",
            $"用初始文件覆盖 {Path.GetFileName(imagePath)} 吗？当前规整后的内容会丢失。",
            "还原",
            "取消"));
        if (!confirmed)
        {
            return false;
        }

        if (!TryRestoreImageAssetFromOriginal(imagePath, out var error))
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "还原失败",
                error,
                logMessage: $"还原{categoryName}初始文件失败：{Path.GetFileName(imagePath)}");
            return false;
        }

        TouchAssetLibraryLastEditedAtIfAvailable();
        await RefreshImageAssetAfterNormalizeAsync(imagePath);
        ShowFloatingTip(
            InfoBarSeverity.Success,
            "已还原初始文件",
            Path.GetFileName(imagePath),
            logMessage: $"已还原{categoryName}初始文件：{Path.GetFileName(imagePath)}");
        return true;
    }

    // ---------------- ⚙ 里的专属设置 ----------------

    /// <summary>
    /// 《规整》那一段的显隐，和「整页设置按位置显示」同一处判断。
    /// 只在背景图 / 道具图片的网格层出现：详情页里是单张，批量按钮放那儿没有意义。
    /// </summary>
    private void UpdateImageSetNormalizeSettingsSection(bool hasAssetContext)
    {
        if (ImageSetNormalizeSettingsSection is null)
        {
            return;
        }

        var categoryName = GetImageSetCategoryName(_currentAssetCategoryKey);
        var isImageSetGrid =
            hasAssetContext &&
            categoryName is not null &&
            !_isAssetCategoryLayerOpen &&
            BackgroundImageViewerPage.Visibility != Visibility.Visible;
        ImageSetNormalizeSettingsSection.Visibility =
            isImageSetGrid ? Visibility.Visible : Visibility.Collapsed;
        if (isImageSetGrid)
        {
            _ = UpdateImageSetNormalizeSettingsContentAsync();
        }
    }

    /// <summary>⚙ 里那段的状态文字与按钮可用性（读尺寸是异步的，别在 Flyout 打开时卡住）。</summary>
    private async Task UpdateImageSetNormalizeSettingsContentAsync()
    {
        if (ImageSetNormalizeSettingsSection is null ||
            ImageSetNormalizeSettingsSection.Visibility != Visibility.Visible)
        {
            return;
        }

        if (_currentAssetLibrary is not { } library)
        {
            return;
        }

        var categoryName = GetImageSetCategoryName(_currentAssetCategoryKey);
        var folderPath = categoryName is null ? null : GetImageSetFolderPath(categoryName);
        if (categoryName is null || folderPath is null || ImageSetNormalizeSettingsTitle is null)
        {
            return;
        }

        ImageSetNormalizeSettingsTitle.Text = $"清晰度（宽度上限 {ImageAssetMaxWidth}）";
        NormalizeAllImageAssetsButton.Content = $"规整全部{categoryName}";
        RestoreAllImageAssetsButton.Content = "还原全部初始文件";
        ImageSetNormalizeStatusText.Text = "检查中…";
        NormalizeAllImageAssetsButton.IsEnabled = false;
        RestoreAllImageAssetsButton.IsEnabled = false;

        var (pending, total) = await CountPendingImageAssetsAsync(folderPath);
        var withOriginal = ImageSetService.GetFilePaths(folderPath).Count(HasImageAssetOriginal);

        // 检查过程中可能已经进了详情页/别的分类：位置变了就别再把旧结论写上去。
        if (ImageSetNormalizeSettingsSection.Visibility != Visibility.Visible ||
            _currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            !string.Equals(GetImageSetCategoryName(_currentAssetCategoryKey), categoryName, StringComparison.Ordinal))
        {
            return;
        }

        ImageSetNormalizeStatusText.Text = pending == 0
            ? $"{total} 张，宽度都已在 {ImageAssetMaxWidth} 以内"
            : $"{total} 张，其中 {pending} 张待规整";
        NormalizeAllImageAssetsButton.IsEnabled = pending > 0 && !_imageAssetNormalizeRunning;
        RestoreAllImageAssetsButton.IsEnabled = withOriginal > 0 && !_imageAssetNormalizeRunning;
        ToolTipService.SetToolTip(
            RestoreAllImageAssetsButton,
            withOriginal > 0
                ? $"用初始文件覆盖这 {withOriginal} 张图（规整/替换前的那一版）"
                : "这个分类里还没有被规整或替换过的图。");
    }

    private async void NormalizeAllImageAssetsButton_Click(object sender, RoutedEventArgs e)
    {
        await NormalizeAllImageAssetsAsync();
    }

    private async void RestoreAllImageAssetsButton_Click(object sender, RoutedEventArgs e)
    {
        await RestoreAllImageAssetsAsync();
    }
}
