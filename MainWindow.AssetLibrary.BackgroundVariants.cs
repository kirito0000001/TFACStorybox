using System;
using Microsoft.UI.Xaml;

namespace GalExcleTools;

/// <summary>
/// 背景图折叠模式的**会话内状态**（用户 2026-11-26 定）。
///
/// 只在程序运行期间记住：切分类、切项目、切模块再回来都保持；
/// 重启后回到默认的“折叠”状态。不要写进素材库 meta —— 它只是浏览方式，
/// 写了会把素材库标成“已修改”，还可能牵动同步。
/// </summary>
public sealed partial class MainWindow
{
    private bool _isBackgroundVariantsExpanded;

    private bool _isApplyingBackgroundVariantViewMode;

    private void ExpandAllBackgroundsToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isApplyingBackgroundVariantViewMode)
        {
            return;
        }

        SetBackgroundVariantsExpanded(ExpandAllBackgroundsToggleSwitch.IsOn);
    }

    /// <summary>
    /// 切换“展开所有背景”。只重铺当前背景网格，不做规范化、不同步剧情、不碰文件。
    /// <paramref name="anchorImagePath"/> 用于从折叠卡右键展开时把那张图滚回可见处。
    /// </summary>
    private void SetBackgroundVariantsExpanded(bool expanded, string? anchorImagePath = null)
    {
        var changed = _isBackgroundVariantsExpanded != expanded;
        _isBackgroundVariantsExpanded = expanded;
        SyncBackgroundVariantToggle();

        if (!changed)
        {
            if (!string.IsNullOrWhiteSpace(anchorImagePath))
            {
                ScrollAssetBrowserCardIntoView(anchorImagePath);
            }

            return;
        }

        // 切换会整批换卡：未落地的“移动素材”必须作废，否则会拿着旧卡片身份去移动。
        CancelMoveBackgroundImage();

        if (_currentAssetLibrary is null ||
            AssetBrowserHost is null ||
            _isAssetCategoryLayerOpen ||
            !string.Equals(_currentAssetCategoryKey, "backgrounds", StringComparison.OrdinalIgnoreCase) ||
            IsAssetDetailLayerOnTop)
        {
            return;
        }

        RunAssetLibraryLoad(FillAssetBrowserWithBackgroundsAsync(AssetBrowserHost, _currentAssetLibrary));
        if (!string.IsNullOrWhiteSpace(anchorImagePath))
        {
            ScrollAssetBrowserCardIntoView(anchorImagePath);
        }

        AppendLog(
            LogKind.User,
            expanded
                ? "背景图已展开：按文件逐张显示，右键与上一张/下一张恢复单张语义。"
                : "背景图已折叠：同组差分合并成一张卡。");
    }

    /// <summary>把会话里的模式同步到设置开关；设置 IsOn 会触发 Toggled，用守卫避免自激。</summary>
    private void SyncBackgroundVariantToggle()
    {
        if (ExpandAllBackgroundsToggleSwitch is null)
        {
            return;
        }

        _isApplyingBackgroundVariantViewMode = true;
        try
        {
            ExpandAllBackgroundsToggleSwitch.IsOn = _isBackgroundVariantsExpanded;
        }
        finally
        {
            _isApplyingBackgroundVariantViewMode = false;
        }
    }

    /// <summary>
    /// 设置面板按当前位置显示（用户 2026-11-26）：
    /// 第一层只留小预览；背景图网格只留「展开所有背景」；其余位置没有专属设置。
    /// </summary>
    private void UpdateAssetLibrarySettingsSectionsForCurrentLocation()
    {
        var isCategoryLanding =
            _currentAssetLibrary is not null &&
            _isAssetCategoryLayerOpen &&
            !IsAssetDetailLayerOnTop;

        var isBackgroundGrid =
            _currentAssetLibrary is not null &&
            !_isAssetCategoryLayerOpen &&
            string.Equals(_currentAssetCategoryKey, "backgrounds", StringComparison.OrdinalIgnoreCase) &&
            !IsAssetDetailLayerOnTop &&
            BackgroundImageViewerPage.Visibility != Visibility.Visible;

        AssetLibraryPortraitPreviewSettingsSection.Visibility =
            isCategoryLanding ? Visibility.Visible : Visibility.Collapsed;
        BackgroundVariantSettingsSection.Visibility =
            isBackgroundGrid ? Visibility.Visible : Visibility.Collapsed;
        AssetLibraryNoContextSettingsText.Visibility =
            isCategoryLanding || isBackgroundGrid ? Visibility.Collapsed : Visibility.Visible;
    }
}
