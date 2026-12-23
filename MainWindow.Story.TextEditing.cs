using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private bool SaveCurrentStoryRow()
    {
        var hotPath = System.Diagnostics.Stopwatch.StartNew();
        // 备注与正文共用保存入口，且要在早退前处理——备注可能是唯一脏的数据。
        SaveStoryTodosIfDirty();

        if (_isLoadingStoryRow || _currentStoryDocumentPath is null || _storyRows.Count == 0)
        {
            return false;
        }

        if (!_isStoryRowDirty)
        {
            return false;
        }

        var hadTextEdit = _storyTextEditUndoCaptured;
        var row = _storyRows[_currentStoryRowIndex];
        var changed = false;
        var speakerChanged = false;
        var speakerName = NormalizeStoryCharacterNameForCsv(_storyEditorViewModel.SpeakerText);
        if (!string.Equals(row.Get("TalkChar"), speakerName, StringComparison.Ordinal))
        {
            row.Set("TalkChar", speakerName);
            changed = true;
            speakerChanged = true;
        }

        if (!string.Equals(row.Get("Tesxt"), _storyEditorViewModel.StoryText, StringComparison.Ordinal))
        {
            row.Set("Tesxt", _storyEditorViewModel.StoryText);
            changed = true;
        }

        // 掉队的立绘分层会被顺手清掉 —— 那会改到 Chara 位，所以它也算"要重刷预览"的改动。
        var layersChanged = NormalizeStoryDetachedCharacterLayers(row);
        changed |= layersChanged;
        if (changed)
        {
            // 行内容变化后作废前缀状态缓存；换句不经过这里，所以缓存只在真正改动时失效。
            InvalidateStoryPersistentStateCache();
            QueueCurrentStoryDocumentSave();
            SaveCurrentChapterProgress();
            // 只有说话人或掉队分层变化才影响预览；改台词不重刷。
            if (speakerChanged || layersChanged)
            {
                _ = RefreshStoryPreviewAsync();
            }
        }
        else if (hadTextEdit)
        {
            _storyEditorViewModel.UndoService.CancelPending();
        }

        _isStoryRowDirty = false;
        _storyTextEditUndoCaptured = false;
        LogStoryHotPath("保存当前句", hotPath);
        return changed;
    }

    private void ScheduleStoryRowSave()
    {
        if (_isLoadingStoryRow || _isStoryDebugModeEnabled || _storyEditSaveTimer is null)
        {
            return;
        }

        _isStoryRowDirty = true;
        _storyEditSaveTimer.Stop();
        _storyEditSaveTimer.Start();
    }

    private void StoryEditSaveTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        SaveCurrentStoryRow();
    }

    private void StoryTextTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ScheduleStoryRowSave();
    }

    private void StoryTextEditor_GotFocus(object sender, RoutedEventArgs e)
    {
        if (!_isStoryRowDirty)
        {
            _storyTextEditUndoCaptured = false;
        }
    }

    private void StoryTextEditor_BeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        if (_isLoadingStoryRow || _isStoryDebugModeEnabled || _storyTextEditUndoCaptured)
        {
            return;
        }

        CaptureStoryTextUndoState();
        _storyTextEditUndoCaptured = true;
    }

    private void StoryTextEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        SaveCurrentStoryRow();
        _storyTextEditUndoCaptured = false;
    }
}
