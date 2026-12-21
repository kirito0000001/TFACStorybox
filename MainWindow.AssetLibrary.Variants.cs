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

    /// <summary>立绘图层共用一个折叠开关：进入服装/表情/装饰任一层，右上角都显示同一个「展开所有差分」。</summary>
    private const string PortraitLayerVariantCategoryKey = "portraits";

    private static bool IsVariantGroupingSupported(string? categoryKey)
    {
        return categoryKey is "backgrounds" or "props" or "music" or "ambient" or "soundeffects" or "videos" or PortraitLayerVariantCategoryKey;
    }

    /// <summary>设置开关与分组逻辑用的当前分类键；图层浏览层映射到立绘共用的 portraits。</summary>
    private string? GetActiveVariantCategoryKey()
    {
        return GetCurrentCharacterLayerBrowseKind() is not null &&
            BackgroundImageViewerPage.Visibility != Visibility.Visible
            ? PortraitLayerVariantCategoryKey
            : _currentAssetCategoryKey;
    }

    private bool IsCurrentPortraitLayerGrid()
    {
        return _currentAssetLibrary is not null &&
            !_isAssetCategoryLayerOpen &&
            GetCurrentCharacterLayerBrowseKind() is not null &&
            BackgroundImageViewerPage.Visibility != Visibility.Visible;
    }

    private bool IsVariantsExpanded(string? categoryKey)
    {
        return categoryKey is not null && _expandedVariantCategories.Contains(categoryKey);
    }

    private void ExpandAllVariantsToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        var categoryKey = GetActiveVariantCategoryKey();
        if (_isApplyingVariantViewMode || categoryKey is null)
        {
            return;
        }

        SetVariantsExpanded(categoryKey, ExpandAllVariantsToggleSwitch.IsOn);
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

        // 立绘图层不是 CategoryItems，而是 LayerBrowse；不能走 RefreshCurrentAssetCategoryAsync，
        // 否则会把底下的角色卡铺回来。直接按当前图层重铺。
        if (GetCurrentCharacterLayerBrowseKind() is { } layerKind &&
            string.Equals(categoryKey, PortraitLayerVariantCategoryKey, StringComparison.OrdinalIgnoreCase))
        {
            RefreshCharacterLayerBrowseIfActive(layerKind);
            if (!string.IsNullOrWhiteSpace(anchorImagePath))
            {
                ScrollAssetBrowserCardIntoView(anchorImagePath);
            }

            AppendLog(
                LogKind.User,
                expanded
                    ? $"已展开立绘图层差分：{GetCharacterLayerDisplayName(layerKind)}（逐张显示，恢复单张右键）。"
                    : $"已折叠立绘图层差分：{GetCharacterLayerDisplayName(layerKind)}。");
            return;
        }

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
            ExpandAllVariantsToggleSwitch.IsOn = IsVariantsExpanded(GetActiveVariantCategoryKey());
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
        var hasAssetContext =
            _currentAssetLibrary is not null &&
            !_browsingSourceFiles &&
            _chapterBrowserMode is null &&
            (AssetLibraryDetailPage.Visibility == Visibility.Visible ||
                AssetLibraryPage.Visibility == Visibility.Visible);
        var isCategoryLanding =
            hasAssetContext &&
            _isAssetCategoryLayerOpen &&
            !IsAssetDetailLayerOnTop;

        var isPortraitLayerGrid = hasAssetContext && IsCurrentPortraitLayerGrid();
        var isVariantGrid =
            hasAssetContext &&
            !_isAssetCategoryLayerOpen &&
            BackgroundImageViewerPage.Visibility != Visibility.Visible &&
            (isPortraitLayerGrid ||
                (IsVariantGroupingSupported(_currentAssetCategoryKey) &&
                    !string.Equals(_currentAssetCategoryKey, PortraitLayerVariantCategoryKey, StringComparison.OrdinalIgnoreCase) &&
                    !IsAssetDetailLayerOnTop));

        AssetLibrarySettingsTitle.Visibility =
            hasAssetContext ? Visibility.Visible : Visibility.Collapsed;
        AssetLibraryPortraitPreviewSettingsSection.Visibility =
            isCategoryLanding ? Visibility.Visible : Visibility.Collapsed;
        AssetVariantSettingsSection.Visibility =
            isVariantGrid ? Visibility.Visible : Visibility.Collapsed;
        // 批量还原只对可编辑的服装/表情/装饰图层网格显示，避免在背景图/项目图标等页面误操作。
        AssetLayerRestoreSettingsSection.Visibility =
            isPortraitLayerGrid && GetCurrentCharacterLayerBrowseKind() is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
        // 图集（背景图 / 道具图片）的清晰度规整：只在它们的网格层出现。
        UpdateImageSetNormalizeSettingsSection(hasAssetContext);
        UpdateBackgroundOrderSettingsSection(hasAssetContext);
        // 语音章节卡页（2026-12-12）：齿轮里放「一键规整全部语音」。
        var isVoiceChapterBrowser = _chapterBrowserMode == ChapterBrowserMode.Voice;
        VoiceBatchNormalizeSettingsSection.Visibility =
            isVoiceChapterBrowser ? Visibility.Visible : Visibility.Collapsed;

        AssetLibraryNoContextSettingsText.Visibility =
            isVoiceChapterBrowser
                ? Visibility.Collapsed
                : hasAssetContext && (isCategoryLanding || isVariantGrid)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
    }
}
