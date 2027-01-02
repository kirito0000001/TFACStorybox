using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 「配音台本」页的宿主接线：从语音分区的章节详情进入，返回时回到同一章详情。
/// </summary>
public sealed partial class MainWindow
{
    private ChapterInfo? _voiceScriptReturnChapter;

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
                voiceMap,
                lockedVoiceFiles);

            ShowShellPage(VoiceScriptHost, VoiceNavItem);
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
