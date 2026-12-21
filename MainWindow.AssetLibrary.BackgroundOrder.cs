using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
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
        try
        {
            Dictionary<int, int> usageCounts;
            try
            {
                usageCounts = await Task.Run(
                    () => _storyAssetIndexSyncService.CountAssetReferences(library, "BGindex"));
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Error, "统计背景图使用频率失败，未调整顺序。", error);
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "无法统计背景图使用频率",
                    "这次没有调整背景图顺序，详情见 Log。",
                    error,
                    "统计背景图使用频率失败。");
                return;
            }

            if (!IsBackgroundOrderContextActive(library))
            {
                return;
            }

            if (!ImageSetService.GetFilePaths(folderPath).SequenceEqual(allPaths, StringComparer.OrdinalIgnoreCase))
            {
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
                AppendLog(LogKind.User, "[排序] 背景图顺序已规整，无需调整。");
                ShowFloatingTip(InfoBarSeverity.Informational, "背景图顺序已经规整", "同组已相邻，且按使用频率排列。");
                return;
            }

            var groupCount = orderedGroups.Count(item => item.Group.IsVariantGroup);
            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                "规整背景图顺序",
                $"将把 {visiblePaths.Count} 张背景图整理为 {groups.Count} 张卡片：同组相邻，"
                + "组与单张按剧情 BGindex 的引用次数从高到低排列。\n\n"
                + "会重新编号 BG03 起的文件并同步所有章节的 BGindex；默认三张保持原位。",
                "开始规整",
                "取消"));
            if (!confirmed || !IsBackgroundOrderContextActive(library))
            {
                return;
            }

            if (!ImageSetService.GetFilePaths(folderPath).SequenceEqual(allPaths, StringComparer.OrdinalIgnoreCase))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "背景图目录已变化", "未调整顺序，请重新打开设置再试。");
                return;
            }

            try
            {
                await ApplyBackgroundImageOrderAsync(newOrder);
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Error, "规整背景图顺序失败。", error);
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "规整背景图顺序失败",
                    "部分文件或索引可能已变化，请检查 Log 后再操作。",
                    error,
                    "规整背景图顺序失败。");
                return;
            }

            AppendLog(
                LogKind.User,
                $"[排序] 背景图按使用频率规整：{visiblePaths.Count} 张背景图 / {groups.Count} 张卡片（{groupCount} 组）");
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "背景图顺序已规整",
                $"{visiblePaths.Count} 张背景图，{groups.Count} 张卡片按使用频率排列。");
        }
        finally
        {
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
