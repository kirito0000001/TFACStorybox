using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 背景图顺序规整：把同一备注差分组排在一起，并按剧情 BGindex 引用次数从高到低排列。
/// 实际改名与剧情索引同步复用 ApplyBackgroundImageOrderAsync。
/// </summary>
public sealed partial class MainWindow
{
    private sealed record BackgroundOrderProgress(string Message, double Percent, string? Detail = null);

    private bool _isNormalizingBackgroundOrder;

    /// <summary>⚙ 里的「顺序」区只在背景图网格显示。</summary>
    private void UpdateBackgroundOrderSettingsSection(bool hasAssetContext)
    {
        if (BackgroundOrderSettingsSection is null)
        {
            return;
        }

        var visible =
            hasAssetContext &&
            string.Equals(_currentAssetCategoryKey, "backgrounds", StringComparison.OrdinalIgnoreCase) &&
            !_isAssetCategoryLayerOpen &&
            BackgroundImageViewerPage.Visibility != Visibility.Visible;
        BackgroundOrderSettingsSection.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void NormalizeBackgroundOrderButton_Click(object sender, RoutedEventArgs e)
    {
        await NormalizeBackgroundOrderAsync();
    }

    private async Task NormalizeBackgroundOrderAsync()
    {
        if (_isNormalizingBackgroundOrder ||
            _currentAssetLibrary is null ||
            !IsBackgroundOrderContextActive(_currentAssetLibrary))
        {
            return;
        }

        var library = _currentAssetLibrary;
        var folderPath = GetBackgroundFolderPath(library);
        var allPaths = ImageSetService.GetFilePaths(folderPath);
        var visiblePaths = allPaths
            .Where(path => !DefaultAssetService.IsDefaultBackgroundPath(path))
            .ToList();
        if (visiblePaths.Count == 0)
        {
            ShowFloatingTip(InfoBarSeverity.Informational, "没有可规整的背景图", "这个项目只有默认背景图。");
            return;
        }

        _isNormalizingBackgroundOrder = true;
        NormalizeBackgroundOrderButton.IsEnabled = false;
        ShowGlobalProgress("规整背景图顺序", "正在统计背景图使用频率…");
        try
        {
            UpdateGlobalProgress("正在统计背景图使用频率…", 5, "扫描章节 BGindex", isIndeterminate: true);
            var usageCounts = await Task.Run(
                () => _storyAssetIndexSyncService.CountAssetReferences(library, "BGindex"));
            GetGlobalProgressCancellationToken().ThrowIfCancellationRequested();

            if (!IsBackgroundOrderContextActive(library))
            {
                CompleteGlobalProgress("已取消", "页面已切换。");
                return;
            }

            if (!ImageSetService.GetFilePaths(folderPath).SequenceEqual(allPaths, StringComparer.OrdinalIgnoreCase))
            {
                CompleteGlobalProgress("未调整", "背景图目录已变化。");
                ShowFloatingTip(InfoBarSeverity.Warning, "背景图目录已变化", "未调整顺序，请重新打开设置再试。");
                return;
            }

            var groups = AssetVariantGroupingService.BuildGroups(
                visiblePaths,
                path => ImageSetService.ParseFileName(path, ImageSetPrefix.Background).Remark);
            var indexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < allPaths.Count; index++)
            {
                indexByPath[allPaths[index]] = index;
            }

            var orderedGroups = groups
                .Select((group, originalIndex) => new
                {
                    Group = group,
                    OriginalIndex = originalIndex,
                    UsageCount = group.Paths.Sum(path => usageCounts.GetValueOrDefault(indexByPath[path]))
                })
                .OrderByDescending(item => item.UsageCount)
                .ThenBy(item => item.OriginalIndex)
                .ToList();
            var newOrder = allPaths
                .Where(DefaultAssetService.IsDefaultBackgroundPath)
                .Concat(orderedGroups.SelectMany(item => item.Group.Paths))
                .ToList();

            if (newOrder.SequenceEqual(allPaths, StringComparer.OrdinalIgnoreCase))
            {
                CompleteGlobalProgress("顺序已规整", "无需调整。");
                AppendLog(LogKind.User, "[排序] 背景图顺序已规整，无需调整。");
                ShowFloatingTip(InfoBarSeverity.Informational, "背景图顺序已经规整", "同组已相邻，且按使用频率排列。");
                return;
            }

            var groupCount = orderedGroups.Count(item => item.Group.IsVariantGroup);
            GetGlobalProgressCancellationToken().ThrowIfCancellationRequested();
            var progress = new Progress<BackgroundOrderProgress>(update =>
                UpdateGlobalProgress(update.Message, update.Percent, update.Detail, update.Percent <= 0));
            await ApplyBackgroundImageOrderAsync(newOrder, progress);
            CompleteGlobalProgress(
                "背景图顺序已规整",
                $"{visiblePaths.Count} 张背景图 / {groups.Count} 张卡片");

            AppendLog(
                LogKind.User,
                $"[排序] 背景图按使用频率规整：{visiblePaths.Count} 张背景图 / {groups.Count} 张卡片（{groupCount} 组）");
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "背景图顺序已规整",
                $"{visiblePaths.Count} 张背景图，{groups.Count} 张卡片按使用频率排列。");
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("已取消", "背景图顺序未调整。");
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, "规整背景图顺序失败。", error);
            CompleteGlobalProgress("规整失败", "详情见 Log。");
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "规整背景图顺序失败",
                "详情见 Log。",
                error,
                "规整背景图顺序失败。");
        }
        finally
        {
            await HideGlobalProgressAfterDelayAsync();
            _isNormalizingBackgroundOrder = false;
            NormalizeBackgroundOrderButton.IsEnabled = true;
        }
    }

    private bool IsBackgroundOrderContextActive(AssetLibraryInfo library)
    {
        return _currentAssetLibrary is not null &&
               PathsEqual(_currentAssetLibrary.Path, library.Path) &&
               string.Equals(_currentAssetCategoryKey, "backgrounds", StringComparison.OrdinalIgnoreCase) &&
               !_isAssetCategoryLayerOpen &&
               BackgroundImageViewerPage.Visibility != Visibility.Visible;
    }
}
