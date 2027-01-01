using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.FileSystemUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private void LoadStoryDocument(ChapterInfo chapter)
    {
        _storyEditorViewModel.Document.ReplaceWith(_storyDocumentRepository.Load(chapter));
        _storyEditorViewModel.SaveStatusText = "已加载";
        _storyEditorViewModel.RefreshCollectionState();
        _storyEditorViewModel.RefreshCommandStates();
    }

    private int ImportStorySectionCsvFiles(
        ChapterInfo chapter,
        IReadOnlyList<string> csvPaths,
        bool deleteSourceFiles)
    {
        var result = _storyCsvImporter.Import(chapter, csvPaths, deleteSourceFiles);
        foreach (var log in result.Logs)
        {
            AppendLog(log.Kind, log.Message);
        }

        if (result.Changed &&
            _currentStoryChapter is not null &&
            PathsEqual(_currentStoryChapter.Path, chapter.Path))
        {
            LoadStoryDocument(chapter);
            SynchronizeStorySectionState();
        }

        return result.ImportedCount;
    }

    private void QueueCurrentStoryDocumentSave(
        bool showStatus = false,
        StoryChoiceNoteState? choiceNotes = null)
    {
        // 所有文档改动都经由这里入队，前缀状态缓存在这里统一作废；
        // 换句不经过这里，因此缓存可以保留。
        InvalidateStoryPersistentStateCache();

        if (_currentStoryChapter is null || _storyRows.Count == 0)
        {
            return;
        }

        if (choiceNotes is not null)
        {
            _storyEditorViewModel.Document.ChoiceNotes = choiceNotes.Clone();
        }

        // 量一下"把整份文档拍成 StoryDocumentFile"这一步（它同步跑在 UI 线程上，每次保存都走）。
        // 超过阈值才记一行 —— 用来判断值不值得改成增量存盘，别凭感觉动一条所有保存都要经过的路。
        var snapshotWatch = System.Diagnostics.Stopwatch.StartNew();
        _storySaveCoordinator.QueueSave(_currentStoryChapter, _storyEditorViewModel.Document);
        snapshotWatch.Stop();
        LogStorySaveSnapshot(snapshotWatch.Elapsed, "（入队时）");
        _storyEditorViewModel.SaveStatusText = "等待保存...";
        CommitStoryUndoState();
        if (showStatus)
        {
            ShowStoryStatus(InfoBarSeverity.Success, "剧情已保存", "StoryDocument 已加入后台保存队列。");
        }
    }

    /// <summary>
    /// 打开章节时**实测一次**存盘快照的耗时，永远记一行日志（不按阈值过滤）。
    ///
    /// 【为什么要专门量】这一步同步跑在 UI 线程上：500 行 × 35 列 ≈ 1.7 万个字典项，
    /// 而它每次 debounce 保存都会走一遍。改不改成"只重建变过的行"取决于它到底几毫秒 ——
    /// 而不是取决于它"看起来应该很慢"。
    /// </summary>
    private void MeasureStoryDocumentSnapshotCost()
    {
        if (_currentStoryChapter is null || _storyRows.Count == 0)
        {
            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        _ = _storyDocumentRepository.CreateFile(_currentStoryChapter, _storyEditorViewModel.Document);
        watch.Stop();
        AppendLog(
            LogKind.Info,
            $"[性能] 存盘快照（打开章节实测）：{watch.Elapsed.TotalMilliseconds:F1} ms，{_storyRows.Count} 行");
    }

    /// <summary>关闭窗口或退出更新前，把当前句和待保存队列一起落盘。</summary>
    private void FlushStoryBeforeExit()
    {
        _storyEditSaveTimer?.Stop();
        // 语音页的筛选与滚动位置也在项目浏览位置里，先记下再统一刷盘。
        RememberProjectTextVoiceViewState();
        // 浏览位置改成后台合并写之后，退出前给挂起的那一份最多 5 秒落盘机会。
        _projectViewStateService.FlushDeferredWrites();
        // 文本分区可能正开着行内编辑框：窗口关闭不会替它失焦提交，这里先落盘。
        TextTableHost?.CloseTransientState();
        SaveCurrentStoryRow();
        Task.Run(() => _storySaveCoordinator.FlushAsync()).GetAwaiter().GetResult();
    }

}
