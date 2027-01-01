using System;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>
    /// 按章节和 StableId 打开语音页并定位到目标行：等剧情保存队列刷完、只重载目标章，
    /// 清掉筛选和批量状态后用同一套行定位入口滚动并高亮。
    /// </summary>
    private async Task OpenVoiceToolForRowAsync(
        ProjectInfo project,
        ChapterInfo chapter,
        string stableRowId,
        bool fromStoryEditor)
    {
        LoadVoiceFileLocks(project);

        // 语音页从磁盘读取章节文档，先等剧情编辑器把待保存修改写完。
        await _storySaveCoordinator.FlushAsync();

        // 只重载这一章：语音页要按 StableId 找它，其余章节沿用已有行与指纹。
        await ReloadProjectTextRowsForChapterAsync(chapter);

        // 按行定位时不能恢复上次筛选和批量模式，否则目标行可能被筛掉或被当成批量选择。
        _voiceRowFilter = VoiceRowFilter.All;
        _voiceRowFilterSpeaker = null;
        ExitVoiceBatchMode();

        if (fromStoryEditor)
        {
            _textToolStoryReturnChapter = chapter;
            _textToolStoryReturnStableId = stableRowId;
            StopStoryEditorAudio();
        }
        else
        {
            _textToolStoryReturnChapter = null;
            _textToolStoryReturnStableId = null;
        }

        _pendingVoiceLocateTextRowId = null;
        OpenProjectTextTool(
            ProjectTextToolMode.Voice,
            chapter,
            fromStoryEditor,
            restoreViewState: false);

        // 目标行已铺出时立即定位；尚未铺出时先挂 pending，由语音页铺完后继续定位。
        var targetId = ProjectTextDataService.BuildStableTextRowId(chapter.Code, stableRowId);
        if (!_projectTextRows.Any(item => string.Equals(item.Id, targetId, StringComparison.OrdinalIgnoreCase)))
        {
            AppendLog(
                LogKind.Warning,
                $"打开语音：目标行没有正文，未定位（{chapter.Code} / {stableRowId}）");
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "没定位到这一句",
                "这一句没有正文或还没保存，语音页里没有对应行。");
            return;
        }

        _pendingVoiceLocateTextRowId = targetId;
        if (!_projectTextToolLoading)
        {
            TryLocatePendingVoiceRow();
            return;
        }

        AppendLog(
            LogKind.Info,
            $"打开语音：等待语音页铺出目标行（{chapter.Code} / {stableRowId}）");
    }
}
