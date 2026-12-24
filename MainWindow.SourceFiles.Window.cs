using System;
using GalExcleTools.Services;

namespace GalExcleTools;

/// <summary>源文件独立窗口的生命周期与主窗口状态同步。</summary>
public sealed partial class MainWindow
{
    private SourceBrowserWindow? _sourceBrowserWindow;

    private void OpenSourceBrowserWindow()
    {
        if (_currentProject is null)
        {
            return;
        }

        if (_sourceBrowserWindow is { IsClosed: false })
        {
            _sourceBrowserWindow.BringToFront();
            AppendLog(LogKind.User, "[导航] 源文件独立窗口：置前");
            return;
        }

        _sourceBrowserWindow = new SourceBrowserWindow(
            _currentProject.Path,
            startRelativePath: _sourceRelativePath,
            onClosed: OnSourceBrowserWindowClosed,
            onNavigated: relativePath =>
            {
                _sourceRelativePath = relativePath;
                RememberSourceFolder(relativePath);
            },
            logAction: (kind, message) => AppendLog(kind, message),
            showArchive: IsSourceArchiveVisible);
        AppendLog(
            LogKind.User,
            $"[打开] 源文件独立窗口：{(_sourceRelativePath.Length == 0 ? "根目录" : _sourceRelativePath)}");

        if (_browsingSourceFiles)
        {
            ShowEmbeddedSourceBrowser();
        }
    }

    private void OnSourceBrowserWindowClosed()
    {
        _sourceBrowserWindow = null;
        AppendLog(LogKind.User, "[关闭] 源文件独立窗口");
        _sourceRelativePath = ReadProjectViewState().SourceFolderPath ?? string.Empty;
        if (_browsingSourceFiles)
        {
            ShowEmbeddedSourceBrowser();
        }
    }

    private void CloseSourceBrowserWindow()
    {
        _sourceBrowserWindow?.Close();
        _sourceBrowserWindow = null;
    }

    /// <summary>项目变化前关闭仍绑定旧项目目录的独立窗口。</summary>
    private void CloseSourceBrowserWindowForProjectChange(ProjectInfo nextProject)
    {
        if (_sourceBrowserWindow is null)
        {
            return;
        }

        if (_currentProject is not null &&
            string.Equals(_currentProject.Path, nextProject.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CloseSourceBrowserWindow();
    }
}
