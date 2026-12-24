using System;
using System.IO;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 素材区的路径栏交互、资源管理器定位与顶部按钮显隐。
/// 层栈、回放与浏览位置记忆留在 MainWindow.AssetLibrary.Navigation.cs。
/// </summary>
public sealed partial class MainWindow
{
    private bool _assetBrowserHandlersAttached;

    /// <summary>路径栏与卡片区事件只接线一次。</summary>
    private void EnsureAssetBrowserHandlers()
    {
        if (_assetBrowserHandlersAttached || AssetBrowserHost is null)
        {
            return;
        }

        _assetBrowserHandlersAttached = true;
        AssetLibraryPathBar.RootRequested += AssetBrowser_RootRequested;
        AssetLibraryPathBar.BackRequested += AssetBrowser_BackRequested;
        AssetLibraryPathBar.OpenFolderRequested += AssetBrowser_OpenFolderRequested;
        AssetLibraryPathBar.ImportRequested += AssetLibraryPathBar_ImportRequested;
        AssetLibraryPathBar.AtlasRequested += AssetLibraryPathBar_AtlasRequested;
        AssetLibraryPathBar.FindDuplicateRequested += AssetLibraryPathBar_FindDuplicateRequested;
        AssetLibraryPathBar.NewWindowRequested += AssetLibraryPathBar_NewWindowRequested;

        var cardsHost = AssetBrowserHost.CardsHost;
        cardsHost.AllowDrop = true;
        cardsHost.DragOver += AssetBrowserCardsHost_DragOver;
        cardsHost.Drop += AssetBrowserCardsHost_Drop;
        cardsHost.RightTapped += AssetBrowserCardsHost_RightTapped;
    }

    /// <summary>路径栏当前指向的目录或文件（"在资源管理器打开/定位"用它）。</summary>
    private string _currentAssetLibraryPath = string.Empty;

    private void SetAssetLibraryPath(string path)
    {
        AssetLibraryPathBar?.SetPath(path);
        AssetLibraryPathBar?.SetOpenFolderToolTip(
            File.Exists(path)
                ? "在资源管理器中定位文件"
                : "在资源管理器中打开文件夹");
        _currentAssetLibraryPath = path;
        UpdateAssetLibraryPathBarNavigation();
    }

    /// <summary>当前分类是否支持导入素材（路径栏导入按钮与拖入）。</summary>
    private static bool IsAssetCategoryImportSupported(string? key)
    {
        return key is "backgrounds" or "props" or "music" or "ambient" or "soundeffects" or "videos";
    }

    /// <summary>按当前位置刷新路径栏的导入、图集、查重与新窗口按钮可见性。</summary>
    private void UpdateAssetLibraryImportAvailability()
    {
        // 详情/查看器盖在卡片区上时不显示导入入口。图层浏览层仍显示卡片网格，
        // 允许导入/图集；其余详情层以层栈为准。源文件查看器不压素材层栈，额外看可见性。
        var detailOpen = _currentAssetLayerStackTop is
            {
                Kind: not (AssetLibraryLayerKind.Categories
                    or AssetLibraryLayerKind.CategoryItems
                    or AssetLibraryLayerKind.LayerBrowse)
            } ||
            (_browsingSourceFiles && BackgroundImageViewerPage.Visibility == Visibility.Visible);
        var layerBrowseKind = _viewingCharacterLayer is null
            ? GetCurrentCharacterLayerBrowseKind()
            : null;
        var importVisible = !detailOpen &&
            (layerBrowseKind is not null ||
                (!_isAssetCategoryLayerOpen &&
                    IsAssetCategoryImportSupported(_currentAssetCategoryKey)));

        // 源文件分区：不在只读的「规整前原件」且内嵌视图可见时允许导入。
        var sourceViewVisible = _browsingSourceFiles &&
            EmbeddedSourceBrowser is { Visibility: Visibility.Visible };
        if (_browsingSourceFiles)
        {
            importVisible =
                !detailOpen &&
                sourceViewVisible &&
                CanAcceptSourceImport();
        }

        AssetLibraryPathBar?.SetImportVisible(importVisible);
        var atlasVisible = !detailOpen &&
            !_browsingSourceFiles &&
            _chapterBrowserMode is null &&
            layerBrowseKind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn;
        AssetLibraryPathBar?.SetAtlasVisible(atlasVisible);
        // 已分离时查重/导入都交给独立窗口自己的路径栏：主窗口这边只留提示，
        // 否则主窗口删完重复项，独立窗口那份视图还停在旧卡片上。
        AssetLibraryPathBar?.SetFindDuplicateVisible(sourceViewVisible);
        AssetLibraryPathBar?.SetNewWindowVisible(_browsingSourceFiles);
    }

    private void AssetLibraryPathBar_NewWindowRequested(object? sender, EventArgs e)
    {
        OpenSourceBrowserWindow();
    }

    private void AssetLibraryPathBar_FindDuplicateRequested(object? sender, EventArgs e)
    {
        _ = RunSourceDuplicateScanAsync();
    }

    private async void AssetLibraryPathBar_AtlasRequested(object? sender, EventArgs e)
    {
        await PackCurrentLayerCollectionsAtlasAsync();
    }

    private async void AssetLibraryPathBar_ImportRequested(object? sender, EventArgs e)
    {
        if (_browsingSourceFiles)
        {
            if (EmbeddedSourceBrowser is { Visibility: Visibility.Visible } view)
            {
                await view.PickAndImportAsync();
                return;
            }

            await PickAndImportSourceFilesAsync();
            return;
        }

        await ImportFilesIntoCurrentAssetCategoryAsync(filePaths: null);
    }

    /// <summary>
    /// 路径栏 ← / ↑ 的可用状态：当前位置有没有「上一级」可回。
    ///
    /// 根层两个按钮都置灰，离开分区由左栏导航负责：
    ///   · 素材库：分类卡首页是根；进入分类或详情层后两个按钮都可回。
    ///   · 章节卡页：剧情 / 语音 / 本地化的根层，两个都置灰。
    ///   · 源文件分区：根目录两个都置灰，其余交给内嵌的 SourceBrowserView；
    ///     拆到独立窗口后主窗口没有可导航内容，同样置灰。
    ///   · 源文件图片查看器：← 置灰，↑ 用来关闭查看器。
    /// </summary>
    private void UpdateAssetLibraryPathBarNavigation()
    {
        if (AssetLibraryPathBar is null)
        {
            return;
        }

        if (_browsingSourceFiles)
        {
            if (BackgroundImageViewerPage.Visibility == Visibility.Visible)
            {
                AssetLibraryPathBar.SetRootEnabled(false);
                AssetLibraryPathBar.SetBackEnabled(true);
                return;
            }

            var embeddedVisible = EmbeddedSourceBrowser is { Visibility: Visibility.Visible };
            AssetLibraryPathBar.SetRootEnabled(embeddedVisible && EmbeddedSourceBrowser.CanGoRoot);
            AssetLibraryPathBar.SetBackEnabled(embeddedVisible && EmbeddedSourceBrowser.CanGoUp);
            return;
        }

        var hasParentLayer =
            _chapterBrowserMode is null &&
            _assetLayerStack.Count > 0 &&
            _assetLayerStack[^1].Kind != AssetLibraryLayerKind.Categories;
        AssetLibraryPathBar.SetRootEnabled(hasParentLayer);
        AssetLibraryPathBar.SetBackEnabled(hasParentLayer);
    }

    /// <summary>
    /// 路径栏 ←：回到本分区的根。
    ///
    /// 根层按钮已经置灰；这里仍按当前层级判断，避免直接调用事件时离开分区。
    /// 素材库逐层弹栈，让每层的查看器关闭、播放停止和详情收起都走同一套回放逻辑。
    /// </summary>
    private async void AssetBrowser_RootRequested(object? sender, EventArgs e)
    {
        if (_isClosingBackgroundImageViewer)
        {
            return;
        }

        if (_browsingSourceFiles)
        {
            if (EmbeddedSourceBrowser is { Visibility: Visibility.Visible } &&
                EmbeddedSourceBrowser.CanGoRoot)
            {
                EmbeddedSourceBrowser.GoRootExternal();
            }

            return;
        }

        if (_chapterBrowserMode is not null || !CanPopAssetLayer)
        {
            return;
        }

        var fromLayer = _currentAssetLayerStackTop?.Kind;
        var poppedCount = 0;
        while (CanPopAssetLayer)
        {
            await GoBackOneAssetLayerAsync();
            poppedCount++;
        }

        AppendLog(LogKind.User, $"[导航] 顶栏 ←：{fromLayer} 返回素材分类首页（退回 {poppedCount} 层）");
    }

    /// <summary>
    /// 路径栏「在资源管理器里打开」：当前层正在展示具体文件时选中该文件
    /// （图片 / 立绘单层 / BGM / 视频 / 函数卡 JSON），否则打开路径栏指向的目录。
    /// 当前层是否正在展示以各详情页的 Visibility 为准，避免使用残留的路径字段。
    /// </summary>
    private void AssetBrowser_OpenFolderRequested(object? sender, EventArgs e)
    {
        if (ResolveExplorerRevealPath() is { } revealPath)
        {
            OpenInExplorer(revealPath, selectFile: true);
            return;
        }

        var path = _currentAssetLibraryPath;
        if (path.Length == 0)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "路径不存在", path);
            return;
        }

        if (File.Exists(path))
        {
            OpenInExplorer(path, selectFile: true);
            return;
        }

        if (Directory.Exists(path))
        {
            OpenInExplorer(path, selectFile: false);
            return;
        }

        ShowFloatingTip(InfoBarSeverity.Warning, "路径不存在", path);
    }

    /// <summary>
    /// 当前界面「具体打开的那个文件」；没有就返回 null（分类页 / 角色目录 / 还没落盘的新函数）。
    /// </summary>
    private string? ResolveExplorerRevealPath()
    {
        if (BackgroundImageViewerPage.Visibility == Visibility.Visible)
        {
            if (_viewingBackgroundImagePath is { } imagePath && File.Exists(imagePath))
            {
                return imagePath;
            }

            // 立绘单层/合成也共用这个查看器：单层时 _viewingCharacterLayer 指向那一张图。
            if (_viewingCharacterLayer is { } layer && File.Exists(layer.Path))
            {
                return layer.Path;
            }
        }

        if (BgmDetailPage.Visibility == Visibility.Visible &&
            _playingMusicPath is { } musicPath &&
            File.Exists(musicPath))
        {
            return musicPath;
        }

        if (VideoDetailPage.Visibility == Visibility.Visible &&
            _playingVideoPath is { } videoPath &&
            File.Exists(videoPath))
        {
            return videoPath;
        }

        // 函数卡：界面上看的是卡片，磁盘上是 <函数代号>__<Id前8>.json。
        if (FunctionDetailPage.Visibility == Visibility.Visible &&
            _currentAssetLibrary is not null &&
            _currentFunctionEntry is { } function &&
            !string.IsNullOrWhiteSpace(function.Id))
        {
            var functionPath = StoryFunctionService.GetFunctionFilePath(_currentAssetLibrary, function);
            if (File.Exists(functionPath))
            {
                return functionPath;
            }
        }

        return null;
    }

    /// <summary>
    /// 资源管理器打开：<paramref name="selectFile"/> 时在父目录里**选中**这个文件。
    /// 定位走 <see cref="ShellRevealService"/>（SHOpenFolderAndSelectItems），
    /// 不用 explorer.exe /select —— 后者会被 Explorer 在某些场合忽略成"只打开文件夹"。
    /// </summary>
    private void OpenInExplorer(string path, bool selectFile)
    {
        if (selectFile)
        {
            if (!ShellRevealService.TryRevealFile(path, out var revealError))
            {
                AppendLog(LogKind.Warning, $"在资源管理器中定位失败：{path}", revealError);
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "定位失败",
                    path,
                    revealError,
                    $"在资源管理器中定位失败：{path}");
            }
            else
            {
                AppendLog(LogKind.User, $"[定位] 在资源管理器中选中：{path}");
            }

            return;
        }

        if (!ShellRevealService.TryOpenFolder(path, out var openError))
        {
            AppendLog(LogKind.Warning, $"打开资源管理器失败：{path}", openError);
            ShowFloatingTip(InfoBarSeverity.Error, "打开资源管理器失败", path, openError);
        }
        else
        {
            AppendLog(LogKind.User, $"[打开] 资源管理器：{path}");
        }
    }

    /// <summary>
    /// 路径栏 ↑：返回上一层。素材库退一层层栈，源文件区退一级目录。
    /// </summary>
    private async void AssetBrowser_BackRequested(object? sender, EventArgs e)
    {
        if (_isClosingBackgroundImageViewer)
        {
            return;
        }

        // 查看器开着时，「上一层」= 关查看器并回刚才那个网格（带滚动定位）。
        // 源文件图片查看器也共用这一条，不能先走源文件目录导航。
        if (BackgroundImageViewerPage.Visibility == Visibility.Visible)
        {
            CloseBackgroundImageViewer();
            return;
        }

        // 源文件区已经交给 SourceBrowserView：层级在它里面。
        if (_browsingSourceFiles && EmbeddedSourceBrowser is { Visibility: Visibility.Visible })
        {
            if (EmbeddedSourceBrowser.CanGoUp)
            {
                EmbeddedSourceBrowser.GoUpExternal();
            }

            return;
        }

        // 源文件分区：层级自己管，不走素材层栈。
        if (_browsingSourceFiles)
        {
            if (!string.IsNullOrEmpty(_sourceRelativePath))
            {
                AppendLog(LogKind.Info, $"[导航] ↑ 上一级（移动模式={_sourceMoveSession is not null}，选中={_sourceSelection.Count}）");
                var slash = _sourceRelativePath.LastIndexOf('/');
                _sourceRelativePath = slash < 0 ? string.Empty : _sourceRelativePath[..slash];
                // 换目录：选中作废（不重铺，下面马上 Fill）。
                ClearSourceSelection(refresh: false);
                FillSourceFileFolder();
                // ↑ 也是换层：落盘，下次进分区回到这一层。
                RememberSourceFolder(_sourceRelativePath);
                // 「上一层」也是后退，方向和「返回第一层」一致。
                PlayLayerSlide(AssetBrowserHost, forward: false);
            }

            return;
        }

        if (!CanPopAssetLayer)
        {
            return;
        }

        var fromLayer = _currentAssetLayerStackTop?.Kind;
        await GoBackOneAssetLayerAsync();
        AppendLog(LogKind.User, $"[导航] 顶栏 ↑：{fromLayer} → {_currentAssetLayerStackTop?.Kind}");
    }
}
