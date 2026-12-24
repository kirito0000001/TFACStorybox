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
    // ---------------- 行内编辑 ----------------

    private void BeginEdit(TextTableRow row, TextTableRowFactory.RowVisual visual, EditTarget target)
    {
        if (_service is null || CurrentChapter is null)
        {
            return;
        }

        CancelEdit(commit: true);

        var cell = target == EditTarget.Text ? visual.TextCell : visual.SpeakerCell;
        var block = target == EditTarget.Text ? visual.TextBlock : visual.SpeakerBlock;

        // 说话人编辑的是**看到的中文名**（提交时再翻回代号）；旁白编辑空串，
        // 这样直接回车不会把「旁白」两个字当成说话人存进去。
        var originalText = target == EditTarget.Text
            ? row.Text
            : string.IsNullOrWhiteSpace(row.Speaker) ? string.Empty : SpeakerDisplayName(row);

        _editingRow = row;
        _editingVisual = visual;
        _editingTarget = target;
        _editingTextBlock = block;
        _editingOriginalText = originalText;
        _cancelEdit = false;

        // ⚠️ 必须把行里那层字藏起来：编辑框就盖在同一个格子上，
        // 两行字会透在一起（用户 2026-12-08 截图："字重叠了"）。
        // 编辑框自己的底色在半透明主题下盖不全，藏底层是最干脆的。
        block.Visibility = Visibility.Collapsed;

        // 浮层坐标：拿正文档格子在 EditLayer 里的位置和大小。
        // ⚠️ TransformToVisual 要放在**已经排版**的元素上；刚铺完行就点的情况
        // 位置是对的（ListView 已经量过），但滚动后再点要重新算 —— 每次点都算，不用缓存。
        var position = cell
            .TransformToVisual(EditLayer)
            .TransformPoint(new Windows.Foundation.Point(0, 0));

        CellEditor.Width = Math.Max(120, cell.ActualWidth - 4);
        CellEditor.Height = Math.Max(28, cell.ActualHeight - 4);
        Canvas.SetLeft(CellEditor, position.X + 2);
        Canvas.SetTop(CellEditor, position.Y + 2);
        CellEditor.PlaceholderText = target == EditTarget.Speaker ? "留空 = 旁白" : string.Empty;
        CellEditor.Text = originalText;
        CellEditor.Visibility = Visibility.Visible;
        CellEditor.Focus(FocusState.Programmatic);
        CellEditor.Select(CellEditor.Text.Length, 0);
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
        // 点了别处 = 确认（数据表格的常规行为）。Esc 那条路已经把 _cancelEdit 立起来了。
        if (_suppressLostFocusCommit || CellEditor.Visibility != Visibility.Visible)
        {
            return;
        }

        CancelEdit(commit: true);
    }

    /// <summary>结束行内编辑。<paramref name="commit"/> = false 时丢掉这次输入。</summary>
    private void CancelEdit(bool commit)
    {
        if (CellEditor.Visibility != Visibility.Visible ||
            _editingRow is null ||
            _editingVisual is null ||
            _editingTextBlock is null)
        {
            // 编辑状态被别处清掉了（比如重铺）：别让那一格的文字永远空着。
            if (_editingTextBlock is not null)
            {
                _editingTextBlock.Visibility = Visibility.Visible;
            }

            CellEditor.Visibility = Visibility.Collapsed;
            _editingRow = null;
            _editingVisual = null;
            _editingTextBlock = null;
            _editingTarget = EditTarget.Text;
            return;
        }

        var row = _editingRow;
        var visual = _editingVisual;
        var target = _editingTarget;
        var newText = CellEditor.Text;
        var originalText = _editingOriginalText;
        var shouldCommit = commit && !_cancelEdit;

        _suppressLostFocusCommit = true;
        try
        {
            CellEditor.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _suppressLostFocusCommit = false;
        }

        // 恢复被藏起来的那层字（提交的话 SaveText / SaveSpeaker 会顺手把新值写进去）。
        _editingTextBlock.Visibility = Visibility.Visible;

        _editingRow = null;
        _editingVisual = null;
        _editingTextBlock = null;
        _editingTarget = EditTarget.Text;
        _cancelEdit = false;

        if (!shouldCommit || string.Equals(newText, originalText, StringComparison.Ordinal))
        {
            return;
        }

        if (target == EditTarget.Speaker)
        {
            SaveSpeaker(row, visual, newText);
            return;
        }

        SaveText(row, visual, newText);
    }

    private void SaveText(TextTableRow row, TextTableRowFactory.RowVisual visual, string newText)
    {
        var chapter = _chapters.FirstOrDefault(item =>
            string.Equals(item.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase));
        if (chapter is null || _service is null)
        {
            return;
        }

        if (!_service.TryUpdateText(chapter, row.StableRowId, newText, out var rowIndex, out var error))
        {
            ShowTip($"没保存成功：{error}");
            return;
        }

        // 这次改盘让还在后台读全项目行的搜索 / 检查作废，别把旧内容套回新表。
        _dataGeneration++;

        RememberRowEdit(new RowEditUndoEntry(
            chapter.Code,
            row.StableRowId,
            row.RowName,
            RowEditUndoKind.Text,
            row.Text));

        visual.TextBlock.Text = newText;
        ToolTipService.SetToolTip(visual.TextCell, string.IsNullOrWhiteSpace(newText) ? "（空）" : newText);

        // 行是 record：改文本要换一个新实例，两份列表都跟着换，否则再搜一次会拿到旧文本。
        ReplaceRow(_chapterRows, row, newText);
        ReplaceRow(_displayRows, row, newText);
        if (_allRows is not null)
        {
            ReplaceRow(_allRows, row, newText);
            _allRowsFingerprint = BuildAllRowsFingerprint();
        }

        if (_selectedRow is not null &&
            string.Equals(_selectedRow.Key, row.Key, StringComparison.OrdinalIgnoreCase))
        {
            _selectedRow = _displayRows.FirstOrDefault(item =>
                string.Equals(item.Key, row.Key, StringComparison.OrdinalIgnoreCase));
        }

        // 章节"最后编辑到哪一行"要跟着更新：章节卡上那个时间戳靠它。
        ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));

        // 正文变了，已经跑过的检查结果也要跟着更新（⚠ / 只看问题不能继续停留在旧结论上）。
        var wasOnlyIssues = _onlyIssues;
        RefreshCheckResultsAfterTextEdit();
        if (wasOnlyIssues)
        {
            RenderRows();
        }
        else
        {
            // 正文变空 / 变有字会影响「该配 / 已配」和标记列的 ✅/❌，统计和标记一起刷。
            RefreshVoiceMarkers();
        }

        TextSaved?.Invoke(this, chapter.Code);
    }

    /// <summary>宿主（MainWindow）塞进来的工作区服务：改完正文要更新章节 meta 的时间戳。</summary>
    internal ProjectWorkspaceService? ProjectWorkspaceService { get; set; }

    private static void ReplaceRow(List<TextTableRow> rows, TextTableRow row, string newText) =>
        ReplaceRowByKey(rows, row.Key, newText);

    private static void ReplaceRowByKey(List<TextTableRow> rows, string key, string newText)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            if (string.Equals(rows[index].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                rows[index] = rows[index] with { Text = newText };
                return;
            }
        }
    }

    private static void ReplaceSpeakerRow(List<TextTableRow> rows, TextTableRow row, string newSpeaker) =>
        ReplaceSpeakerRowByKey(rows, row.Key, newSpeaker);

    private static void ReplaceSpeakerRowByKey(List<TextTableRow> rows, string key, string newSpeaker)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            if (string.Equals(rows[index].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                rows[index] = rows[index] with { Speaker = newSpeaker };
                return;
            }
        }
    }

    /// <summary>
    /// 保存一行的说话人（双击说话人格触发）。
    ///
    /// 【存什么】用户输入的是**看到的显示名**（`夏疏影`）或代号（`Xia`）都行：
    /// 能对上角色卡就存代号（和剧情编辑器同一口径，引擎侧才认得出立绘 / 语音），
    /// 对不上就原样存（`？`、`店员`、`梦凪` 这类临时名字）。
    /// 留空 = 旁白。
    /// </summary>
    private void SaveSpeaker(TextTableRow row, TextTableRowFactory.RowVisual visual, string newSpeakerInput)
    {
        var chapter = _chapters.FirstOrDefault(item =>
            string.Equals(item.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase));
        if (chapter is null || _service is null)
        {
            return;
        }

        var trimmed = newSpeakerInput?.Trim() ?? string.Empty;
        var storageValue = trimmed.Length == 0
            ? string.Empty
            : _speakerStorageValue?.Invoke(trimmed) ?? trimmed;

        if (string.Equals(storageValue, row.Speaker, StringComparison.Ordinal))
        {
            // 只是把显示名换成了同一个代号（比如输入「夏疏影」）：不用写盘，恢复显示即可。
            UpdateSpeakerVisual(visual, row);
            return;
        }

        if (!_service.TryUpdateSpeaker(chapter, row.StableRowId, storageValue, out var rowIndex, out var error))
        {
            ShowTip($"没保存成功：{error}");
            return;
        }

        // 同上：说话人变了，后台还在读的全项目行不能再套回来。
        _dataGeneration++;

        RememberRowEdit(new RowEditUndoEntry(
            chapter.Code,
            row.StableRowId,
            row.RowName,
            RowEditUndoKind.Speaker,
            row.Speaker));

        // 行是 record：改说话人要换新实例，三份列表都跟着换（否则再搜一次会拿到旧名字）。
        ReplaceSpeakerRow(_chapterRows, row, storageValue);
        ReplaceSpeakerRow(_displayRows, row, storageValue);
        if (_allRows is not null)
        {
            ReplaceSpeakerRow(_allRows, row, storageValue);
            _allRowsFingerprint = BuildAllRowsFingerprint();
        }

        var updated = _displayRows.FirstOrDefault(item =>
            string.Equals(item.Key, row.Key, StringComparison.OrdinalIgnoreCase)) ?? (row with { Speaker = storageValue });
        UpdateSpeakerVisual(visual, updated);

        if (_selectedRow is not null &&
            string.Equals(_selectedRow.Key, row.Key, StringComparison.OrdinalIgnoreCase))
        {
            _selectedRow = updated;
        }

        // 章节"最后编辑到哪一行"跟着更新（和改正文一致）。
        ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));

        // 说话人变了：「该配 / 未配」的统计、语音 ✅/❌ 都可能跟着变，一起刷。
        RefreshVoiceMarkers();
        TextSaved?.Invoke(this, chapter.Code);
    }

    /// <summary>
    /// 说话人改完之后把那一格画正确：显示名 / 旁白、角色颜色、悬停代号。
    /// </summary>
    private void UpdateSpeakerVisual(TextTableRowFactory.RowVisual visual, TextTableRow row)
    {
        var display = SpeakerDisplayName(row);
        visual.SpeakerBlock.Text = display;
        visual.SpeakerBlock.Opacity = string.IsNullOrWhiteSpace(row.Speaker) ? 0.45 : 1;

        if (!string.IsNullOrWhiteSpace(row.Speaker) &&
            _speakerBrush?.Invoke(row.Speaker) is { } brush)
        {
            visual.SpeakerBlock.Foreground = brush;
        }
        else
        {
            // 改回旁白：把角色色清掉，回到主题默认前景。
            visual.SpeakerBlock.ClearValue(TextBlock.ForegroundProperty);
        }

        ToolTipService.SetToolTip(
            visual.SpeakerCell,
            !string.IsNullOrWhiteSpace(row.Speaker) &&
            !string.Equals(display, row.Speaker, StringComparison.Ordinal)
                ? row.Speaker
                : null);
    }
}
