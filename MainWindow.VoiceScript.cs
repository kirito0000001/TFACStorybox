using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 「配音台本」页的宿主接线：从语音分区的章节详情进入，返回时回到同一章详情；
/// 停在这一页会写进项目浏览位置，供重启和从别的分区切回语音时恢复。
/// </summary>
public sealed partial class MainWindow
{
    private ChapterInfo? _voiceScriptReturnChapter;

    /// <summary>
    /// 启动恢复：上次停在配音台本页时，回到那一章继续打开台本。
    /// 找不到章节就返回 false，交给语音分区原本的入口落到章节卡页。
    /// </summary>
    private bool TryRestoreVoiceScriptPage()
    {
        if (_currentProject is null)
        {
            return false;
        }

        var state = ReadProjectViewState();
        if (!state.VoiceScriptOpen ||
            FindChapterByCode(state.VoiceScriptChapterCode) is not { } chapter)
        {
            return false;
        }

        _ = OpenVoiceScriptPageAsync(chapter);
        return true;
    }

    private async void ChapterDetailVoiceScriptRow_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterDetailChapter is { } chapter)
        {
            await OpenVoiceScriptPageAsync(chapter);
        }
    }

    private async Task OpenVoiceScriptPageAsync(ChapterInfo chapter)
    {
        if (_currentProject is not { } project)
        {
            return;
        }

        var pageGeneration = _shellPageGeneration;
        var navigationRequestId = _shellNavigationRequestId;
        try
        {
            await _storySaveCoordinator.FlushAsync();
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "没能打开配音台本",
                "当前剧情有修改没能保存成功，先看 Log 处理后再试。",
                error,
                "打开配音台本前保存当前剧情失败");
            return;
        }

        if (pageGeneration != _shellPageGeneration ||
            navigationRequestId != _shellNavigationRequestId ||
            _currentProject is not { } currentProject ||
            !string.Equals(currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var chapters = _projectWorkspaceService.GetChapters(project);
            var rows = _projectTextDataService.LoadTextRows(project, chapters);
            var localization = _projectTextDataService.ReadLocalization(project);
            var settings = _voiceTrackSettingsStore.Read(project);
            var voiceMap = _projectTextDataService.ReadVoiceMap(project);
            var lockedVoiceFiles = _voiceFileLockStore.Read(project);

            // 台本要发给对应的人：复用文本分区的角色目录把剧情里的代号显示成角色名。
            // 每次进入都重建一次，角色刚改名或换色时这边不会沿用旧目录。
            _speakerDirectoryCache = null;
            _speakerDirectoryCacheProjectPath = null;
            _speakerBrushCache.Clear();
            _textTableSpeakerBrushCache.Clear();
            _speakerDirectory = BuildSpeakerDirectory();

            _voiceScriptReturnChapter = chapter;
            VoiceScriptHost.HostWindow = this;
            VoiceScriptHost.Initialize(
                project,
                chapters,
                rows,
                localization,
                settings,
                chapter.Code,
                ResolveTextTableSpeakerName,
                ResolveTextTableSpeakerStorageValue,
                ResolveTextTableSpeakerBrush,
                voiceMap,
                lockedVoiceFiles);

            ShowShellPage(VoiceScriptHost, VoiceNavItem);
            // 和文本工具页一样：进了整页就不算停在章节卡页。
            _chapterBrowserMode = null;
            UpdateProjectViewState(state =>
            {
                state.VoiceScriptOpen = true;
                state.VoiceScriptChapterCode = chapter.Code;
                state.VoiceInDetail = false;
            });
            PlayPageEntrance(VoiceScriptHost);
            AppendLog(LogKind.User, $"打开配音台本：{chapter.Code}");
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "打开配音台本失败",
                "读取剧情或台本数据时出错，详情已写入 Log。",
                error,
                "打开配音台本失败");
        }
    }

    private void VoiceScriptHost_BackRequested(object? sender, EventArgs e)
    {
        if (_voiceScriptReturnChapter is { } chapter && _currentProject is not null)
        {
            ShowChapterDetail(chapter, ChapterBrowserMode.Voice);
        }
    }
}
