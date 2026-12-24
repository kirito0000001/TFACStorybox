using System;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    /// <summary>记一步可撤销的单行编辑（只保留最近 100 步）。</summary>
    private void RememberRowEdit(RowEditUndoEntry entry)
    {
        _rowEditUndoHistory.Add(entry);
        if (_rowEditUndoHistory.Count > MaxRowEditUndoSteps)
        {
            _rowEditUndoHistory.RemoveAt(0);
        }

        UpdateRowUndoUi();
    }

    /// <summary>换章 / 刷新 / 重进页面时清空单行撤销栈。</summary>
    private void ClearRowEditUndoHistory()
    {
        _rowEditUndoHistory.Clear();
        UpdateRowUndoUi();
    }

    private void UpdateRowUndoUi()
    {
        UndoEditButton.Visibility = _rowEditUndoHistory.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        ToolTipService.SetToolTip(
            UndoEditButton,
            _rowEditUndoHistory.Count > 0
                ? $"撤销上一次正文 / 说话人修改（Ctrl+Z），还可撤销 {_rowEditUndoHistory.Count} 步"
                : "撤销上一次正文 / 说话人修改（Ctrl+Z）");
    }

    private void UndoEditButton_Click(object sender, RoutedEventArgs e) => TryUndoLastRowEdit();

    private void UndoEditAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // 输入框 / 搜索框里 Ctrl+Z 是它们自己的文字撤销，不能拿去动已提交的表格内容。
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox)
        {
            return;
        }

        args.Handled = true;
        TryUndoLastRowEdit();
    }

    /// <summary>
    /// 撤销最近一次已提交的单行编辑（正文或说话人）：
    /// 把旧值写回磁盘，同步行列表、可视视觉、选中行、检查结果 / 语音标记与宿主编辑器。
    /// </summary>
    private void TryUndoLastRowEdit()
    {
        if (_service is not { } service || _rowEditUndoHistory.Count == 0)
        {
            return;
        }

        var entry = _rowEditUndoHistory[^1];
        if (FindChapter(entry.ChapterCode) is not { } chapter)
        {
            _rowEditUndoHistory.RemoveAt(_rowEditUndoHistory.Count - 1);
            UpdateRowUndoUi();
            ToolboxLog.Warn($"[文本] 撤销编辑失败：章节已不存在（{entry.ChapterCode}）");
            ShowTip("这一章已经不在了，这次编辑撤销不了。");
            return;
        }

        int rowIndex;
        string? error;
        var key = TextTableRow.BuildKey(entry.ChapterCode, entry.StableRowId);
        var succeeded = entry.Kind == RowEditUndoKind.Text
            ? service.TryUpdateText(chapter, entry.StableRowId, entry.BeforeValue, out rowIndex, out error)
            : service.TryUpdateSpeaker(chapter, entry.StableRowId, entry.BeforeValue, out rowIndex, out error);
        if (!succeeded)
        {
            ToolboxLog.Warn($"[文本] 撤销编辑失败：{key}：{error}");
            ShowTip($"撤销失败：{error}");
            return;
        }

        _rowEditUndoHistory.RemoveAt(_rowEditUndoHistory.Count - 1);
        UpdateRowUndoUi();
        _dataGeneration++;

        var isText = entry.Kind == RowEditUndoKind.Text;
        if (isText)
        {
            UpdateCachedRows(key, item => item with { Text = entry.BeforeValue });
            if (_rowVisuals.TryGetValue(key, out var textVisual))
            {
                TextTableRowFactory.ApplyTextVisual(textVisual, entry.BeforeValue);
            }

            if (_selectedRow is not null &&
                string.Equals(_selectedRow.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                _selectedRow = FindRow(_displayRows, key) ?? FindRow(_chapterRows, key);
            }

            ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));

            var wasOnlyIssues = _onlyIssues;
            RefreshCheckResultsAfterTextEdit();
            if (wasOnlyIssues)
            {
                RenderRows();
            }
            else
            {
                RefreshVoiceMarkers();
            }
        }
        else
        {
            UpdateCachedRows(key, item => item with { Speaker = entry.BeforeValue });
            var updated = FindRow(_displayRows, key) ?? FindRow(_chapterRows, key) ?? FindRow(_allRows, key);
            if (updated is not null)
            {
                if (_rowVisuals.TryGetValue(key, out var speakerVisual))
                {
                    UpdateSpeakerVisual(speakerVisual, updated);
                }

                if (_selectedRow is not null &&
                    string.Equals(_selectedRow.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    _selectedRow = updated;
                }
            }

            ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));
            RefreshVoiceMarkers();
        }

        ToolboxLog.Info(
            $"[文本] 撤销编辑：{key}（第 {entry.RowName} 句，{(isText ? "正文" : "说话人")}）");
        TextSaved?.Invoke(this, chapter.Code);
        TipToast.Show(
            TipToastSeverity.Success,
            "已撤销编辑",
            $"{entry.ChapterCode} 第 {entry.RowName} 句",
            owner: this);
    }

    private void ShowTip(string message)
    {
        TipToast.Show(TipToastSeverity.Warning, "文本", message, owner: this);
    }
}
