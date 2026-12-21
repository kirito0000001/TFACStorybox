using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using static GalExcleTools.Services.FileSystemUtility;

namespace GalExcleTools;

/// <summary>图片查看器右栏的文件信息与背景图使用频率。</summary>
public sealed partial class MainWindow
{
    // 右栏信息请求的版本号：翻图很快时，旧请求回来不能盖掉新的。
    private int _backgroundImageViewerInfoRequest;

    private string? _backgroundUsageCacheLibraryPath;
    private Dictionary<int, int>? _backgroundUsageCacheCounts;
    private DateTime _backgroundUsageCacheAtUtc;
    private Task<Dictionary<int, int>>? _backgroundUsageLoadTask;
    private string? _backgroundUsageLoadLibraryPath;

    private void InvalidateBackgroundUsageCache()
    {
        _backgroundUsageCacheLibraryPath = null;
        _backgroundUsageCacheCounts = null;
        _backgroundUsageCacheAtUtc = DateTime.MinValue;
    }

    /// <summary>
    /// 统计当前项目里每个 BGindex 的引用次数，供右栏「使用频率」显示。
    /// 扫描一次后短时缓存，连续翻图不会重复读所有章节；故事数据变化后最多延迟 15 秒刷新。
    /// </summary>
    private async Task<Dictionary<int, int>?> GetBackgroundUsageCountsAsync(AssetLibraryInfo library)
    {
        if (string.Equals(_backgroundUsageCacheLibraryPath, library.Path, StringComparison.OrdinalIgnoreCase) &&
            _backgroundUsageCacheCounts is { } cached &&
            DateTime.UtcNow - _backgroundUsageCacheAtUtc < TimeSpan.FromSeconds(15))
        {
            return cached;
        }

        var task = _backgroundUsageLoadTask;
        if (task is null ||
            !string.Equals(_backgroundUsageLoadLibraryPath, library.Path, StringComparison.OrdinalIgnoreCase))
        {
            task = Task.Run(() => _storyAssetIndexSyncService.CountAssetReferences(library, "BGindex"));
            _backgroundUsageLoadTask = task;
            _backgroundUsageLoadLibraryPath = library.Path;
        }

        Dictionary<int, int> counts = [];
        try
        {
            counts = await task;
        }
        finally
        {
            if (ReferenceEquals(_backgroundUsageLoadTask, task))
            {
                _backgroundUsageLoadTask = null;
                _backgroundUsageLoadLibraryPath = null;
            }
        }

        if (_currentAssetLibrary is null ||
            !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
            BackgroundImageViewerPage.Visibility != Visibility.Visible)
        {
            return null;
        }

        _backgroundUsageCacheLibraryPath = library.Path;
        _backgroundUsageCacheCounts = counts;
        _backgroundUsageCacheAtUtc = DateTime.UtcNow;
        return counts;
    }

    /// <summary>
    /// 右栏「文件」信息：位置、尺寸、格式、大小、修改时间、备注。
    /// 尺寸要读图片头部，异步做；读完再核对一次版本号（翻图快时会连开几次）。
    /// </summary>
    private async Task RefreshBackgroundImageViewerInfoAsync()
    {
        // 右栏那些"按当前查看对象决定在不在"的行，统一在这里重算。
        // 《编辑》卡片（规整 + 三个打开）跟着走，替换/改名/翻图之后都能自动对上。
        UpdateBackgroundImageViewerEditCard();
        UpdateImageViewerRestoreButton();
        UpdateCharacterRangeMappingButton();
        if (_viewingCharacterLayer is null && _viewingBackgroundImagePath is not null)
        {
            BackgroundImageViewerNormalizeButton.IsReadOnly = true;
            BackgroundImageViewerNormalizeButton.Value = "检查中…";
        }

        var imagePath = _viewingBackgroundImagePath ?? _viewingCharacterLayer?.Path;
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return;
        }

        var request = ++_backgroundImageViewerInfoRequest;

        if (_browsingSourceFiles)
        {
            // 源文件区没有"第几张/共几张"的语境，也没有素材编号可解析 ——
            // 位置行留空，改名按钮走自己的文案（点它调的是源文件的重命名）。
            BackgroundImageViewerIndexRow.Value = "—";
        }
        else
        {
            var (paths, index, groupLabel) = GetBackgroundImageViewerNavigationState();
            BackgroundImageViewerIndexRow.Value = groupLabel ??
                (index >= 0 ? $"第 {index + 1} / {paths.Count} 张" : "—");
        }

        var isBackgroundCategory = IsViewingBackgroundImageFromBackgroundCategory();
        Task<Dictionary<int, int>?>? usageTask = null;
        if (isBackgroundCategory && _currentAssetLibrary is { } usageLibrary)
        {
            BackgroundImageViewerUsageRow.Value = "统计中…";
            usageTask = GetBackgroundUsageCountsAsync(usageLibrary);
        }
        else
        {
            BackgroundImageViewerUsageRow.Value = "—";
        }

        BackgroundImageViewerFormatRow.Value = Path.GetExtension(imagePath).TrimStart('.').ToUpperInvariant();
        BackgroundImageViewerFileSizeRow.Value = "读取中…";
        BackgroundImageViewerModifiedRow.Value = "读取中…";
        BackgroundImageViewerSizeRow.Value = "读取中…";

        if (_browsingSourceFiles)
        {
            // 源文件名是画师给的原名，没有"备注"这个概念，别去解析素材命名规则
            //（解析出来也是空的，还会把按钮写成「（无备注）」）。
            BackgroundImageViewerRenameButton.Value = "点击重命名";
        }
        else
        {
            // 备注从**文件名**里解析：背景图用图集那条规则，立绘图层用图层那条（前缀不同）。
            var remark = _viewingCharacterLayer is { } layer
                ? CharacterLayerAssetService.ParseFileName(imagePath, layer.Kind, "ALL").Remark
                : ImageSetService.ParseFileName(imagePath).Remark;
            BackgroundImageViewerRenameButton.Value = string.IsNullOrWhiteSpace(remark) ? "（无备注）" : remark;
        }

        // 文件元数据和图片头都放到后台读，避免慢盘时在 UI 线程同步卡住。
        var metadataTask = Task.Run(() =>
        {
            try
            {
                var info = new FileInfo(imagePath);
                return info.Exists
                    ? (info.Length, (DateTime?)info.LastWriteTime)
                    : (0L, (DateTime?)null);
            }
            catch
            {
                return (0L, (DateTime?)null);
            }
        });
        var pixelSizeTask = AssetImageNormalizationService.TryReadSizeAsync(imagePath);
        var (fileLength, lastWriteTime) = await metadataTask;
        var pixelSize = await pixelSizeTask;
        if (request != _backgroundImageViewerInfoRequest)
        {
            return;
        }

        BackgroundImageViewerFileSizeRow.Value = fileLength > 0 ? FormatFileSize(fileLength) : "—";
        BackgroundImageViewerModifiedRow.Value = lastWriteTime is { } modified
            ? modified.ToString("yyyy-MM-dd HH:mm")
            : "—";
        BackgroundImageViewerSizeRow.Value = pixelSize is { } size ? $"{size.Width} × {size.Height}" : "—";

        // 规整状态只依赖刚读到的尺寸，先更新；使用频率要扫全部章节，不能拖着它一起等。
        await UpdateImageViewerNormalizeButtonAsync(pixelSize, hasKnownSize: true);
        if (usageTask is not null)
        {
            Dictionary<int, int>? usageCounts = null;
            try
            {
                usageCounts = await usageTask;
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Warning, $"统计背景图使用频率失败：{Path.GetFileName(imagePath)}", error);
            }

            if (request != _backgroundImageViewerInfoRequest)
            {
                return;
            }

            if (usageCounts is not null &&
                ImageSetService.GetAssetIndex(imagePath) is { } assetIndex)
            {
                var count = usageCounts.GetValueOrDefault(assetIndex);
                BackgroundImageViewerUsageRow.Value = count > 0 ? $"{count} 处" : "未使用";
            }
            else
            {
                BackgroundImageViewerUsageRow.Value = "—";
            }
        }
    }
}
