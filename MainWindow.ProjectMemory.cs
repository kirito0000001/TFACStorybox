using System;
using System.IO;
using System.Linq;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using Microsoft.UI.Xaml;

namespace GalExcleTools;

/// <summary>
/// 「我在做哪个项目 / 上次停在哪个分区」的记忆（状态分层的**机器级**那一层）。
///
/// 【分三层，别混】
/// <list type="number">
/// <item><b>机器级</b>（本文件）：最近打开的项目、上次的分区 —— 写 <c>AppSettings</c>。</item>
/// <item><b>项目级</b>（<see cref="ProjectViewStateService"/>）：各分区停在哪个章节/分类 ——
///       写项目里的 <c>Tools/last-view.json</c>。</item>
/// <item><b>会话内</b>：返回栈、播放状态、撤销栈 —— 不落盘。</item>
/// </list>
///
/// 【为什么最近项目是机器级】「我最近在做哪个项目」是**这台机器上的使用习惯**，
/// 不属于项目内容；而"这个项目里上次看的是第 3 章"属于项目，换机器该跟着走。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>把一个项目记为「最近打开」。</summary>
    private void RememberLastOpenedProject(ProjectInfo project)
    {
        if (string.Equals(_appSettings.LastProjectPath, project.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _appSettings.LastProjectPath = project.Path;
        SaveAppSettings();
    }

    /// <summary>
    /// 忘掉「上次打开的项目」。
    ///
    /// 【什么时候用】项目被删掉之后：不清的话，下次启动会去恢复一个已经不存在的路径
    /// （虽然有 Exists 判断兜底，但留一条死路径没有意义）。
    /// </summary>
    private void ForgetLastOpenedProject()
    {
        if (string.IsNullOrWhiteSpace(_appSettings.LastProjectPath))
        {
            return;
        }

        _appSettings.LastProjectPath = null;
        SaveAppSettings();
    }

    /// <summary>
    /// 启动时恢复上次的项目。
    ///
    /// 【静默失败】路径不存在（项目被删、工作区换了）就当没这回事，
    /// **不弹提示** —— 这是正常情况，不是错误。
    /// </summary>
    /// <returns>真的恢复了才返回 true。</returns>
    private bool TryRestoreLastOpenedProject()
    {
        var path = _appSettings.LastProjectPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                // 路径失效：清掉，免得每次启动都白查一遍。
                _appSettings.LastProjectPath = null;
                SaveAppSettings();
            }

            return false;
        }

        if (!File.Exists(Path.Combine(path, WorkspacePathUtility.ToolsFolderName, "project.meta.json")))
        {
            // 目录还在但已经不是项目了（被改过/清空）。
            _appSettings.LastProjectPath = null;
            SaveAppSettings();
            return false;
        }

        try
        {
            _currentProject = _projectWorkspaceService.ReadProjectInfo(path);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, "恢复上次打开的项目失败，已回到项目列表。", error);
            _appSettings.LastProjectPath = null;
            SaveAppSettings();
            return false;
        }

        _workbenchReturnPage = WorkbenchReturnPage.ProjectDetail;
        SetNavigationHasProject(true);
        _projectViewStateService.Invalidate();
        return true;
    }

    /// <summary>把当前分区记下来（重启后回到这里）。</summary>
    private void RememberLastModule(ToolboxModuleKey key)
    {
        var value = key.ToString();
        if (string.Equals(_appSettings.LastModuleKey, value, StringComparison.Ordinal))
        {
            return;
        }

        _appSettings.LastModuleKey = value;
        SaveAppSettings();
    }

    /// <summary>
    /// 启动时按记忆决定停在哪一页。
    ///
    /// 顺序：恢复项目 → 恢复到上次的分区（能进才进）→ 否则停项目概览。
    /// 项目没恢复成功就一律停在项目列表。
    /// </summary>
    private void RestoreStartupLocation()
    {
        if (Settings.StartupBehaviorIndex == (int)StartupBehavior.ShowProjectList)
        {
            ShowWorkbenchPage();
            return;
        }

        if (!TryRestoreLastOpenedProject())
        {
            ShowWorkbenchPage();
            return;
        }

        if (Settings.StartupBehaviorIndex == (int)StartupBehavior.OpenLastProjectOverview)
        {
            ShowProjectOverviewPage();
            return;
        }

        // 上次停在哪个分区就回哪里 —— 但必须过门禁（比如项目刚被清空）。
        var restoredModule = ParseLastModuleKey(_appSettings.LastModuleKey);
        if (restoredModule is { } moduleKey &&
            moduleKey != ToolboxModuleKey.Workbench &&
            CanEnterModule(moduleKey) &&
            TryShowModule(moduleKey))
        {
            SelectShellNavigationItemByModule(moduleKey);
            return;
        }

        // 默认：项目概览（有项目时就是它的详情页）。
        ShowProjectOverviewPage();
        RememberLastModule(ToolboxModuleKey.Workbench);
    }

    private static ToolboxModuleKey? ParseLastModuleKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Enum.TryParse<ToolboxModuleKey>(value, ignoreCase: true, out var key) ? key : null;
    }

    /// <summary>
    /// 按模块 Key 直接打开对应页面（启动恢复用）。返回 false = 这个模块当前不可进。
    ///
    /// 【为什么不直接调 <c>ShellNavigation_SelectionChanged</c>】
    /// 那是 UI 事件，会再次触发选中音、保存会话、请求竞态判断一整套；
    /// 启动恢复只需要"把页面放出来"。走 <see cref="SelectShellNavigationItemByModule"/>
    /// 设选中项即可，UI 那边有 <c>_isChangingShellSelectionInternally</c> 守卫。
    /// </summary>
    private bool TryShowModule(ToolboxModuleKey key)
    {
        switch (key)
        {
            case ToolboxModuleKey.AssetLibrary:
                if (_currentProject is null)
                {
                    return false;
                }

                ShowAssetLibraryPage();
                return true;

            case ToolboxModuleKey.StoryEditor:
                if (_currentProject is null)
                {
                    return false;
                }

                ShowChapterBrowser(ChapterBrowserMode.Story);
                return true;

            case ToolboxModuleKey.Voice:
                if (_currentProject is null)
                {
                    return false;
                }

                if (TryRestoreVoiceScriptPage())
                {
                    return true;
                }

                ShowChapterBrowser(ChapterBrowserMode.Voice);
                return true;

            case ToolboxModuleKey.Localization:
                if (_currentProject is null)
                {
                    return false;
                }

                ShowChapterBrowser(ChapterBrowserMode.Localization);
                return true;

            case ToolboxModuleKey.SourceFiles:
                if (_currentProject is null)
                {
                    return false;
                }

                ShowSourceFilesPage();
                return true;

            case ToolboxModuleKey.Text:
                if (_currentProject is null)
                {
                    return false;
                }

                ShowTextTablePage();
                return true;

            case ToolboxModuleKey.UnrealSync:
                if (_currentProject is null)
                {
                    return false;
                }

                ShowUnrealSyncPage();
                return true;

            case ToolboxModuleKey.Collaboration:
                if (_currentProject is null)
                {
                    return false;
                }

                ShowCollaborationPage();
                return true;

            default:
                return false;
        }
    }

    /// <summary>把左栏选中项拨到某个模块（不触发"用户点了它"的那套逻辑）。</summary>
    private void SelectShellNavigationItemByModule(ToolboxModuleKey key)
    {
        if (!_navigationItemsByTag.TryGetValue(GetTagForModule(key), out var item))
        {
            return;
        }

        if (!ReferenceEquals(ShellNavigation.SelectedItem, item))
        {
            SelectShellNavigationItem(item);
        }
    }

    // ================= 项目级浏览位置（<项目>/Tools/last-view.json） =================
    //
    // 用户 2026-11-30：不同分区各记各的页面。这一层跟项目走，
    // 换机器或把项目拷走，位置跟着走。

    /// <summary>读当前项目的浏览位置；没有项目时给一份空的（调用方不用判空）。</summary>
    private ProjectViewState ReadProjectViewState()
    {
        return _currentProject is null
            ? new ProjectViewState()
            : _projectViewStateService.Read(_currentProject);
    }

    /// <summary>
    /// 改一处浏览位置：内存缓存立刻生效，磁盘由 <see cref="ProjectViewStateService"/>
    /// 合并到后台写，避免磁盘写入延迟阻塞切章 / 切页。
    /// </summary>
    private void UpdateProjectViewState(Action<ProjectViewState> mutate)
    {
        if (_currentProject is null)
        {
            return;
        }

        _projectViewStateService.UpdateDeferred(_currentProject, mutate);
    }

    /// <summary>
    /// 按代号找章节。找不到（章节被删/改名）返回 null —— 调用方据此回退到章节卡。
    /// </summary>
    private ChapterInfo? FindChapterByCode(string? chapterCode)
    {
        if (_currentProject is null || string.IsNullOrWhiteSpace(chapterCode))
        {
            return null;
        }

        try
        {
            return _projectWorkspaceService.GetChapters(_currentProject)
                .FirstOrDefault(chapter =>
                    string.Equals(chapter.Code, chapterCode, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
