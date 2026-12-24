using System;
using System.IO;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 源文件分区的页面接线：进入/离开分区、内嵌视图的生命周期、共用路径栏、
/// 浏览位置记忆以及页面级 Esc 转发。浏览与文件操作本身在 SourceBrowserView。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>当前是否停在源文件分区。</summary>
    private bool _browsingSourceFiles;

    /// <summary>当前目录，相对 <c>Assets/源文件</c>；空串表示根。</summary>
    private string _sourceRelativePath = string.Empty;

    private bool IsSourceArchiveVisible => _appSettings.ShowSourceArchive;

    private void LeaveSourceFilesPartition()
    {
        if (_browsingSourceFiles)
        {
            RememberSourceFolder(EmbeddedSourceBrowser is { Visibility: Visibility.Visible } view
                ? view.RelativePath
                : _sourceRelativePath);
        }

        _browsingSourceFiles = false;
        HideEmbeddedSourceBrowser();
    }

    // ---------------- 内嵌视图 ----------------

    private void ShowEmbeddedSourceBrowser()
    {
        if (EmbeddedSourceBrowser is null || _currentProject is null)
        {
            return;
        }

        AssetBrowserHost.Visibility = Visibility.Collapsed;
        var separated = _sourceBrowserWindow is { IsClosed: false };
        SeparatedNotice.Visibility = separated ? Visibility.Visible : Visibility.Collapsed;
        EmbeddedSourceBrowser.Visibility = separated ? Visibility.Collapsed : Visibility.Visible;
        if (separated)
        {
            // 独立窗口接管后，隐藏的内嵌视图不能再回写路径。
            EmbeddedSourceBrowser.NavigationChanged -= EmbeddedSourceBrowser_NavigationChanged;
            UpdateSourceBrowserPathBar();
            UpdateAssetLibraryImportAvailability();
            return;
        }

        EmbeddedSourceBrowser.ShowArchive = IsSourceArchiveVisible;
        EmbeddedSourceBrowser.SetPathBarVisible(false);
        EmbeddedSourceBrowser.NavigationChanged -= EmbeddedSourceBrowser_NavigationChanged;
        EmbeddedSourceBrowser.NavigationChanged += EmbeddedSourceBrowser_NavigationChanged;
        EmbeddedSourceBrowser.Load(_currentProject.Path, _sourceRelativePath);
        _sourceRelativePath = EmbeddedSourceBrowser.RelativePath;
        RememberSourceFolder(_sourceRelativePath);
    }

    private void HideEmbeddedSourceBrowser()
    {
        if (EmbeddedSourceBrowser is null)
        {
            return;
        }

        EmbeddedSourceBrowser.ResetTransientState();
        EmbeddedSourceBrowser.NavigationChanged -= EmbeddedSourceBrowser_NavigationChanged;
        EmbeddedSourceBrowser.Visibility = Visibility.Collapsed;
        SeparatedNotice.Visibility = Visibility.Collapsed;
        AssetBrowserHost.Visibility = Visibility.Visible;
    }

    private void SeparatedNoticeBringToFront_Click(object sender, RoutedEventArgs e)
        => _sourceBrowserWindow?.BringToFront();

    private void EmbeddedSourceBrowser_NavigationChanged(object? sender, EventArgs e)
    {
        _sourceRelativePath = EmbeddedSourceBrowser?.RelativePath ?? string.Empty;
        RememberSourceFolder(_sourceRelativePath);
        UpdateSourceBrowserPathBar();
        UpdateAssetLibraryImportAvailability();
    }

    /// <summary>把源文件区的相对目录写入项目浏览状态。</summary>
    private void RememberSourceFolder(string? relativePath)
    {
        if (_currentProject is null)
        {
            return;
        }

        var normalized = string.IsNullOrWhiteSpace(relativePath)
            ? null
            : relativePath.Trim().Replace('\\', '/').Trim('/');
        UpdateProjectViewState(state => state.SourceFolderPath = normalized);
    }

    private void RefreshSourceArchiveVisibility()
    {
        EmbeddedSourceBrowser?.SetShowArchive(IsSourceArchiveVisible);
        _sourceBrowserWindow?.SetShowArchive(IsSourceArchiveVisible);
    }

    private void UpdateSourceBrowserPathBar()
    {
        if (EmbeddedSourceBrowser is null ||
            AssetLibraryPathBar is null ||
            !_browsingSourceFiles)
        {
            return;
        }

        if (EmbeddedSourceBrowser.Visibility != Visibility.Visible)
        {
            AssetLibraryPathBar.SetPath("源文件（已在独立窗口打开）");
            AssetLibraryPathBar.SetOpenFolderToolTip("在资源管理器中打开文件夹");
            _currentAssetLibraryPath = _currentProject is null
                ? string.Empty
                : GetProjectSourceFileFolderPath(_currentProject);
            UpdateAssetLibraryPathBarNavigation();
            return;
        }

        AssetLibraryPathBar.SetPath(EmbeddedSourceBrowser.Breadcrumb);
        AssetLibraryPathBar.SetOpenFolderToolTip("在资源管理器中打开文件夹");
        _currentAssetLibraryPath = EmbeddedSourceBrowser.CurrentPath;
        UpdateAssetLibraryPathBarNavigation();
    }

    private static AssetLibraryInfo BuildSourceFileLibrary(ProjectInfo project)
    {
        return new AssetLibraryInfo(
            Name: $"{project.Name} · 源文件",
            FolderName: Path.GetFileName(project.Path),
            Path: GetProjectSourceFileFolderPath(project),
            ThumbnailPath: null,
            IsPortraitPreviewEnabled: false,
            LastEditedAt: project.LastEditedAt);
    }

    private void ShowSourceFilesPage()
    {
        if (_currentProject is null || AssetBrowserHost is null)
        {
            return;
        }

        _chapterBrowserMode = null;
        _browsingSourceFiles = true;
        _workbenchReturnPage = WorkbenchReturnPage.ChapterBrowser;
        _sourceRelativePath = ReadProjectViewState().SourceFolderPath ?? string.Empty;

        ResetAssetLayerStack();
        _currentAssetCategoryKey = null;
        _isAssetCategoryLayerOpen = true;
        _currentAssetLibrary = BuildSourceFileLibrary(_currentProject);
        EnterAssetDetailShell(SourceFilesNavItem);
        ShowAssetBrowserLayer();
        EnsureAssetBrowserHandlers();
        ShowEmbeddedSourceBrowser();
        UpdateAssetLibraryImportAvailability();
        PlayPageEntrance(AssetLibraryDetailPage);
    }

    // ---------------- 页面级 Esc ----------------

    private void AssetLibraryDetailPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && HandleSourceEscape())
        {
            e.Handled = true;
        }
    }

    private void AssetLibraryDetailPage_EscapeInvoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        if (HandleSourceEscape())
        {
            args.Handled = true;
        }
    }

    /// <summary>焦点不在视图内时，把页面级 Esc 转给内嵌视图。</summary>
    private bool HandleSourceEscape()
    {
        if (!_browsingSourceFiles)
        {
            return false;
        }

        return EmbeddedSourceBrowser is { Visibility: Visibility.Visible } view &&
               view.HandleEscapeExternal();
    }
}
