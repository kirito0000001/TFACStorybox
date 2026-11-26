using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;

namespace GalExcleTools;

/// <summary>
/// 素材库的「差分折叠」会话状态（用户 2026-11-26 定）。
///
/// 分组规则不在元数据里：各分类按备注里的 <c>-</c> 现算（见 <c>AssetVariantGroupingService</c>）。
/// 这里只记“哪个分类当前被用户展开成逐张显示”：
/// · 默认全折叠；
/// · 程序运行期间切分类/项目/模块都记住；
/// · 重启后恢复默认折叠；
/// · 不写素材库 meta，不触发同步 —— 它只是浏览方式。
/// </summary>
public sealed partial class MainWindow
{
    private readonly HashSet<string> _expandedVariantCategories = new(StringComparer.OrdinalIgnoreCase);
    private bool _isApplyingVariantViewMode;

    private static bool IsVariantGroupingSupported(string? categoryKey)
    {
        return categoryKey is "backgrounds" or "props" or "music" or "ambient" or "soundeffects" or "videos";
    }

    private bool IsVariantsExpanded(string? categoryKey)
    {
        return categoryKey is not null && _expandedVariantCategories.Contains(categoryKey);
    }

    private void ExpandAllVariantsToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isApplyingVariantViewMode || _currentAssetCategoryKey is null)
        {
            return;
        }

        SetVariantsExpanded(_currentAssetCategoryKey, ExpandAllVariantsToggleSwitch.IsOn);
    }

    /// <summary>
    /// 切换当前分类的“展开所有差分”。只重铺当前分类，不做规范化、不同步剧情、不碰文件。
    /// <paramref name="anchorImagePath"/> 用于从折叠卡右键展开时把那张图滚回可见处。
    /// </summary>
    private void SetVariantsExpanded(
        string categoryKey,
        bool expanded,
        string? anchorImagePath = null)
    {
        var changed = expanded
            ? _expandedVariantCategories.Add(categoryKey)
            : _expandedVariantCategories.Remove(categoryKey);
        SyncVariantToggle();

        if (!changed)
        {
            if (!string.IsNullOrWhiteSpace(anchorImagePath))
            {
                ScrollAssetBrowserCardIntoView(anchorImagePath);
            }

            return;
        }

        // 切换会整批换卡：未落地的“移动素材”必须作废。
        CancelMoveBackgroundImage();

        if (_currentAssetLibrary is null ||
            AssetBrowserHost is null ||
            _isAssetCategoryLayerOpen ||
            !string.Equals(_currentAssetCategoryKey, categoryKey, StringComparison.OrdinalIgnoreCase) ||
            IsAssetDetailLayerOnTop)
        {
            return;
        }

        RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
        if (!string.IsNullOrWhiteSpace(anchorImagePath))
        {
            ScrollAssetBrowserCardIntoView(anchorImagePath);
        }

        AppendLog(
            LogKind.User,
            expanded
                ? $"已展开分类差分：{categoryKey}（逐张显示，恢复单张右键与翻页）。"
                : $"已折叠分类差分：{categoryKey}。");
    }

    /// <summary>把会话里的展开状态同步到设置开关；设置 IsOn 会触发 Toggled，用守卫避免自激。</summary>
    private void SyncVariantToggle()
    {
        if (ExpandAllVariantsToggleSwitch is null)
        {
            return;
        }

        _isApplyingVariantViewMode = true;
        try
        {
            ExpandAllVariantsToggleSwitch.IsOn = IsVariantsExpanded(_currentAssetCategoryKey);
        }
        finally
        {
            _isApplyingVariantViewMode = false;
        }
    }

    /// <summary>
    /// 设置面板按当前位置显示：
    /// 第一层只留小预览；可差分折叠的分类网格只留「展开所有差分」；其余位置没有专属设置。
    /// </summary>
    private void UpdateAssetLibrarySettingsSectionsForCurrentLocation()
    {
        var isCategoryLanding =
            _currentAssetLibrary is not null &&
            _isAssetCategoryLayerOpen &&
            !IsAssetDetailLayerOnTop;

        var isVariantGrid =
            _currentAssetLibrary is not null &&
            !_isAssetCategoryLayerOpen &&
            IsVariantGroupingSupported(_currentAssetCategoryKey) &&
            !IsAssetDetailLayerOnTop &&
            BackgroundImageViewerPage.Visibility != Visibility.Visible;

        AssetLibraryPortraitPreviewSettingsSection.Visibility =
            isCategoryLanding ? Visibility.Visible : Visibility.Collapsed;
        AssetVariantSettingsSection.Visibility =
            isVariantGrid ? Visibility.Visible : Visibility.Collapsed;
        AssetLibraryNoContextSettingsText.Visibility =
            isCategoryLanding || isVariantGrid ? Visibility.Collapsed : Visibility.Visible;
    }
}
