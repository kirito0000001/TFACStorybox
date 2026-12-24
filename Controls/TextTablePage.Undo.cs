using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    // ---------------- 单行编辑撤销 ----------------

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

    /// <summary>换章 / 刷新 / 重进页面：单行撤销栈不跟着跨上下文。</summary>
    private void ClearRowEditUndoHistory()
    {
        if (_rowEditUndoHistory.Count == 0)
        {
            UpdateRowUndoUi();
            return;
        }

        _rowEditUndoHistory.Clear();
        UpdateRowUndoUi();
    }

    private void UpdateRowUndoUi()
    {
        if (UndoEditButton is null)
        {
            return;
        }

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
        if (_rowEditUndoHistory.Count == 0)
        {
            return;
        }

        TryUndoLastRowEdit();
    }

    /// <summary>
    /// 撤销最近一次已提交的单行编辑（正文或说话人）：
    /// 把旧值写回磁盘，同步行列表、可见视觉、选中行、检查结果 / 语音标记与宿主编辑器。
    /// </summary>
    private void TryUndoLastRowEdit()
    {
        if (_service is null || _rowEditUndoHistory.Count == 0)
        {
            return;
        }

        var entry = _rowEditUndoHistory[^1];
        var chapter = _chapters.FirstOrDefault(item =>
            string.Equals(item.Code, entry.ChapterCode, StringComparison.OrdinalIgnoreCase));
        if (chapter is null)
        {
            _rowEditUndoHistory.RemoveAt(_rowEditUndoHistory.Count - 1);
            UpdateRowUndoUi();
            ShowTip("这一章已经不在了，这次编辑撤销不了。");
            return;
        }

        int rowIndex;
        string? error;
        var succeeded = entry.Kind == RowEditUndoKind.Text
            ? _service.TryUpdateText(
                chapter,
                entry.StableRowId,
                entry.BeforeValue,
                out rowIndex,
                out error)
            : _service.TryUpdateSpeaker(
                chapter,
                entry.StableRowId,
                entry.BeforeValue,
                out rowIndex,
                out error);
        if (!succeeded)
        {
            ShowTip($"撤销失败：{error}");
            return;
        }

        _rowEditUndoHistory.RemoveAt(_rowEditUndoHistory.Count - 1);
        UpdateRowUndoUi();
        _dataGeneration++;

        var key = $"{entry.ChapterCode}:{entry.StableRowId}";
        if (entry.Kind == RowEditUndoKind.Text)
        {
            ReplaceRowByKey(_chapterRows, key, entry.BeforeValue);
            ReplaceRowByKey(_displayRows, key, entry.BeforeValue);
            if (_allRows is not null)
            {
                ReplaceRowByKey(_allRows, key, entry.BeforeValue);
                _allRowsFingerprint = BuildAllRowsFingerprint();
            }

            if (_visuals.TryGetValue(key, out var textVisual))
            {
                textVisual.TextBlock.Text = entry.BeforeValue;
                ToolTipService.SetToolTip(
                    textVisual.TextCell,
                    string.IsNullOrWhiteSpace(entry.BeforeValue) ? "（空）" : entry.BeforeValue);
            }

            if (_selectedRow is not null &&
                string.Equals(_selectedRow.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                _selectedRow = _displayRows.FirstOrDefault(item =>
                    string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
                    ?? _chapterRows.FirstOrDefault(item =>
                        string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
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
            ReplaceSpeakerRowByKey(_chapterRows, key, entry.BeforeValue);
            ReplaceSpeakerRowByKey(_displayRows, key, entry.BeforeValue);
            if (_allRows is not null)
            {
                ReplaceSpeakerRowByKey(_allRows, key, entry.BeforeValue);
                _allRowsFingerprint = BuildAllRowsFingerprint();
            }

            var updated = _displayRows.FirstOrDefault(item =>
                string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
                ?? _chapterRows.FirstOrDefault(item =>
                    string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
                ?? _allRows?.FirstOrDefault(item =>
                    string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            if (updated is not null)
            {
                if (_visuals.TryGetValue(key, out var speakerVisual))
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
