using System;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    private void BeginEdit(TextTableRow row, TextTableRowFactory.RowVisual visual, EditTarget target)
    {
        CancelEdit(commit: true);

        var cell = target == EditTarget.Text ? visual.TextCell : visual.SpeakerCell;
        var block = target == EditTarget.Text ? visual.TextBlock : visual.SpeakerBlock;

        // 说话人编辑的是界面上显示的中文名（提交时再翻回代号）；旁白显示为空串，
        // 这样直接回车不会把“旁白”两个字当成说话人存进去。
        var originalValue = target == EditTarget.Text
            ? row.Text
            : string.IsNullOrWhiteSpace(row.Speaker) ? string.Empty : SpeakerDisplayName(row);

        _editingRow = row;
        _editingRowVisual = visual;
        _editingTarget = target;
        _editingBlock = block;
        _editingOriginalValue = originalValue;

        // 编辑框盖在同一个格子上，先隐藏单元格里的文字，避免两层文字重叠。
        block.Visibility = Visibility.Collapsed;

        // 浮层坐标每次按当前格子的排版位置计算，滚动后重新使用也不会过期。
        var position = cell
            .TransformToVisual(EditLayer)
            .TransformPoint(new Windows.Foundation.Point(0, 0));

        CellEditor.Width = Math.Max(120, cell.ActualWidth - 4);
        CellEditor.Height = Math.Max(28, cell.ActualHeight - 4);
        Canvas.SetLeft(CellEditor, position.X + 2);
        Canvas.SetTop(CellEditor, position.Y + 2);
        CellEditor.PlaceholderText = target == EditTarget.Speaker ? "留空 = 旁白" : string.Empty;
        CellEditor.Text = originalValue;
        CellEditor.Visibility = Visibility.Visible;
        CellEditor.Focus(FocusState.Programmatic);
        CellEditor.Select(CellEditor.Text.Length, 0);
        ToolboxLog.Info(
            $"[文本] 开始编辑：{row.Key}（第 {row.RowName} 句，{(target == EditTarget.Text ? "正文" : "说话人")}）");
    }

    private void CellEditor_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Escape:
                e.Handled = true;
                CancelEdit(commit: false);
                break;

            case Windows.System.VirtualKey.Enter:
                e.Handled = true;
                CancelEdit(commit: true);
                break;
        }
    }

    private void CellEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        // 点别处 = 提交；程序主动收起编辑框时由 _suppressLostFocusCommit 挡掉这次失焦。
        if (_suppressLostFocusCommit || CellEditor.Visibility != Visibility.Visible)
        {
            return;
        }

        CancelEdit(commit: true);
    }

    /// <summary>结束行内编辑；<paramref name="commit"/> 为 false 时丢弃本次输入。</summary>
    private void CancelEdit(bool commit)
    {
        if (CellEditor.Visibility != Visibility.Visible)
        {
            return;
        }

        var row = _editingRow!;
        var visual = _editingRowVisual!;
        var block = _editingBlock!;
        var target = _editingTarget;
        var newValue = CellEditor.Text;
        var originalValue = _editingOriginalValue;

        _suppressLostFocusCommit = true;
        try
        {
            CellEditor.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _suppressLostFocusCommit = false;
        }

        // 恢复被隐藏的单元格文字；提交成功时由 SaveText / SaveSpeaker 再写入新值。
        block.Visibility = Visibility.Visible;

        _editingRow = null;
        _editingRowVisual = null;
        _editingBlock = null;
        _editingTarget = EditTarget.Text;

        if (!commit)
        {
            ToolboxLog.Info($"[文本] 取消编辑：{row.Key}");
            return;
        }

        if (string.Equals(newValue, originalValue, StringComparison.Ordinal))
        {
            return;
        }

        if (target == EditTarget.Speaker)
        {
            SaveSpeaker(row, visual, newValue);
            return;
        }

        SaveText(row, visual, newValue);
    }

    private void SaveText(TextTableRow row, TextTableRowFactory.RowVisual visual, string newText)
    {
        if (_service is not { } service || FindChapter(row.ChapterCode) is not { } chapter)
        {
            ToolboxLog.Warn($"[文本] 保存正文失败：找不到章节或服务（{row.Key}）");
            return;
        }

        if (!service.TryUpdateText(chapter, row.StableRowId, newText, out var rowIndex, out var error))
        {
            ToolboxLog.Warn($"[文本] 保存正文失败：{row.Key}：{error}");
            ShowTip($"没保存成功：{error}");
            return;
        }

        // 磁盘内容已变，正在后台读取全项目行的搜索 / 检查结果不能套回新表。
        _dataGeneration++;

        RememberRowEdit(new RowEditUndoEntry(
            chapter.Code,
            row.StableRowId,
            row.RowName,
            RowEditUndoKind.Text,
            row.Text));

        TextTableRowFactory.ApplyTextVisual(visual, newText);
        UpdateCachedRows(row.Key, item => item with { Text = newText });

        if (_selectedRow is not null &&
            string.Equals(_selectedRow.Key, row.Key, StringComparison.OrdinalIgnoreCase))
        {
            _selectedRow = FindRow(_displayRows, row.Key);
        }

        // 章节“最后编辑到哪一行”随修改更新。
        ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));

        var wasOnlyIssues = _onlyIssues;
        RefreshCheckResultsAfterTextEdit();
        if (wasOnlyIssues)
        {
            RenderRows();
        }
        else
        {
            // 正文变空 / 变有字都会影响“该配 / 已配”的标记和统计。
            RefreshVoiceMarkers();
        }

        ToolboxLog.Info(
            $"[文本] 保存正文：{row.Key}（第 {row.RowName} 句，{row.Text.Length}→{newText.Length} 字）");
        TextSaved?.Invoke(this, chapter.Code);
    }

    /// <summary>工作区服务：正文修改后更新章节的进度时间。</summary>
    internal ProjectWorkspaceService? ProjectWorkspaceService { get; set; }

    /// <summary>
    /// 保存一行的说话人。
    ///
    /// 输入可以是显示名或原始代号；能对上角色卡就存代号，对不上则原样保存。
    /// 留空表示旁白。
    /// </summary>
    private void SaveSpeaker(TextTableRow row, TextTableRowFactory.RowVisual visual, string newSpeakerInput)
    {
        if (_service is not { } service || FindChapter(row.ChapterCode) is not { } chapter)
        {
            ToolboxLog.Warn($"[文本] 保存说话人失败：找不到章节或服务（{row.Key}）");
            return;
        }

        var trimmed = newSpeakerInput.Trim();
        var storageValue = trimmed.Length == 0
            ? string.Empty
            : _resolveSpeakerStorage?.Invoke(trimmed) ?? trimmed;

        if (string.Equals(storageValue, row.Speaker, StringComparison.Ordinal))
        {
            // 输入的是同一个已存说话人的显示名，只需恢复显示，不需要写盘。
            UpdateSpeakerVisual(visual, row);
            return;
        }

        if (!service.TryUpdateSpeaker(chapter, row.StableRowId, storageValue, out var rowIndex, out var error))
        {
            ToolboxLog.Warn($"[文本] 保存说话人失败：{row.Key}：{error}");
            ShowTip($"没保存成功：{error}");
            return;
        }

        _dataGeneration++;

        RememberRowEdit(new RowEditUndoEntry(
            chapter.Code,
            row.StableRowId,
            row.RowName,
            RowEditUndoKind.Speaker,
            row.Speaker));

        UpdateCachedRows(row.Key, item => item with { Speaker = storageValue });

        var updated = FindRow(_displayRows, row.Key) ?? (row with { Speaker = storageValue });
        UpdateSpeakerVisual(visual, updated);
        if (_selectedRow is not null &&
            string.Equals(_selectedRow.Key, row.Key, StringComparison.OrdinalIgnoreCase))
        {
            _selectedRow = updated;
        }

        ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));

        // 说话人变了，“该配 / 未配”的统计和语音标记都可能跟着变。
        RefreshVoiceMarkers();
        ToolboxLog.Info(
            $"[文本] 保存说话人：{row.Key}（第 {row.RowName} 句，{SpeakerLogName(row.Speaker)} → {SpeakerLogName(storageValue)}）");
        TextSaved?.Invoke(this, chapter.Code);
    }

    private static string SpeakerLogName(string speaker) =>
        string.IsNullOrWhiteSpace(speaker) ? "旁白" : speaker;

    /// <summary>重新绘制说话人格：显示名、角色颜色、悬停的原始代号。</summary>
    private void UpdateSpeakerVisual(TextTableRowFactory.RowVisual visual, TextTableRow row) =>
        TextTableRowFactory.ApplySpeakerVisual(visual, row, _resolveSpeakerBrush, SpeakerDisplayName(row));
}
