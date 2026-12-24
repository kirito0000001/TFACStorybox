using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using GalExcleTools.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    private string? ResolveChapterCode(string? preferred)
    {
        return FindChapter(preferred)?.Code ?? (_chapters.Count > 0 ? _chapters[0].Code : null);
    }

    private ChapterInfo? FindChapter(string? code) =>
        string.IsNullOrWhiteSpace(code)
            ? null
            : _chapters.FirstOrDefault(chapter =>
                string.Equals(chapter.Code, code, StringComparison.OrdinalIgnoreCase));

    private ChapterInfo? CurrentChapter => FindChapter(_chapterCode);

    private void BuildChapterMenu()
    {
        ChapterMenu.Items.Clear();
        foreach (var chapter in _chapters)
        {
            var code = chapter.Code;
            var item = new MenuFlyoutItem
            {
                Text = $"{chapter.Code}　{chapter.Name}",
                Tag = code
            };
            item.Click += (_, _) => SwitchChapter(code);
            ChapterMenu.Items.Add(item);
        }

        UpdateChapterButtonText();
    }

    private void UpdateChapterButtonText()
    {
        var chapter = CurrentChapter;
        if (chapter is null)
        {
            ChapterButtonText.Text = "没有章节";
            return;
        }

        // 按钮显示章节中文名；没有名字时退回代号。ToolTip 始终带代号，方便对照 CSV。
        ChapterButtonText.Text = string.IsNullOrWhiteSpace(chapter.Name) ? chapter.Code : chapter.Name;
        ToolTipService.SetToolTip(
            ChapterButton,
            string.IsNullOrWhiteSpace(chapter.Name)
                ? $"切换章节（{chapter.Code}，和剧情编辑器共用记忆）"
                : $"切换章节：{chapter.Name}（{chapter.Code}）\n和剧情编辑器共用同一份记忆");
    }

    private void SwitchChapter(string chapterCode)
    {
        if (string.Equals(_chapterCode, chapterCode, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CancelEdit(commit: true);
        ClearRowEditUndoHistory();
        ResetOnlyIssues();
        var previousCode = _chapterCode;
        _highlightKeys = null;
        _chapterCode = chapterCode;
        _selectedRow = null;
        _chapterRows = [];
        UpdateChapterButtonText();
        LoadChapterRows();

        // 换章时同步清空搜索并直接重铺：不能只依赖 SearchBox 的防抖重搜，
        // 否则搜索未读完或失败时表格会停留在旧章的行上。
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            _isSearching = false;
            _highlightKeys = null;
            ClearSearchButton.Visibility = Visibility.Collapsed;
        }
        _searchTimer?.Stop();
        _searchTruncated = false;
        RenderRows();
        ToolboxLog.Info($"[文本] 切换章节：{previousCode ?? "无"} → {chapterCode}");

        ChapterChanged?.Invoke(this, chapterCode);
    }

    /// <summary>
    /// 右键「定位到这句」：打开该行所在的章节，退出搜索 / 只看问题，滚动到该行并选中。
    /// </summary>
    private void LocateRowInItsChapter(TextTableRow row)
    {
        CancelEdit(commit: true);

        ToolboxLog.Info(
            $"[文本] 定位请求：{row.Key}（当前章 {_chapterCode}，搜索「{ShortenQuery(SearchBox.Text?.Trim() ?? string.Empty)}」，" +
            $"只看问题 {_onlyIssues}）");

        if (FindChapter(row.ChapterCode) is null)
        {
            ToolboxLog.Warn($"[文本] 定位失败：章节已不存在（{row.ChapterCode} / {row.Key}）");
            ShowTip("章节已经不在了");
            return;
        }

        // 搜索列表 / 只看问题都会藏起目标行或周边行，定位前退出这两种视角。
        ResetOnlyIssues();

        if (!string.Equals(row.ChapterCode, _chapterCode, StringComparison.OrdinalIgnoreCase))
        {
            ClearRowEditUndoHistory();
            _chapterCode = row.ChapterCode;
            _selectedRow = null;
            _chapterRows = [];
            UpdateChapterButtonText();
            LoadChapterRows();
            ChapterChanged?.Invoke(this, row.ChapterCode);
        }

        // SetSearchText 会同步重铺为当前章视角。
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            SetSearchText(string.Empty);
        }

        RenderRows();
        SelectRow(row.Key);
    }

    /// <summary>选中某一行并滚到可视区（按行键，跨视角都能用）。</summary>
    private void SelectRow(string key)
    {
        // 换了选中目标：上一次还没执行的滚动作废。
        _pendingScrollKey = null;
        SetSelectedRow(FindRow(_displayRows, key) ?? FindRow(_chapterRows, key));

        if (_selectedRow is null)
        {
            ToolboxLog.Warn($"[文本] 定位：目标行不在当前表里（{key}）");
            return;
        }

        // 目标行可能还没有视觉，滚动时用 GetOrCreateElement 先实体化再定位。
        _pendingScrollKey = _selectedRow.Key;
        ScrollPendingRowIntoView();
    }

    /// <summary>
    /// 把 <see cref="_pendingScrollKey"/> 那一行滚到视口中间。
    ///
    /// ItemsRepeater 只实例化视口附近的元素，先用 GetOrCreateElement 把目标行造出来，
    /// 再交给 StartBringIntoView 按真实布局滚动并垂直居中。
    /// 滚动请求异步落地，落地日志延后一小拍读取实际偏移，避免打印调用前的旧值。
    /// </summary>
    private void ScrollPendingRowIntoView()
    {
        if (_pendingScrollKey is not { } key)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            // 这一拍里已经换了目标 / 重新铺了表：这一下作废。
            if (!string.Equals(_pendingScrollKey, key, StringComparison.Ordinal))
            {
                return;
            }

            var index = _displayRows.FindIndex(row =>
                string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                ToolboxLog.Warn($"[文本] 定位：目标行不在当前表里（{key}）");
                _pendingScrollKey = null;
                return;
            }

            RowsScrollViewer.UpdateLayout();
            var target = RowsRepeater.GetOrCreateElement(index);
            target.UpdateLayout();
            var before = RowsScrollViewer.VerticalOffset;

            ToolboxLog.Info(
                $"[文本] 定位请求滚动：{key} → 第 {index + 1} 行，StartBringIntoView(0.5)（当前偏移 {before:F0}，" +
                $"可滚 {RowsScrollViewer.ScrollableHeight:F0} / 视口 {RowsScrollViewer.ViewportHeight:F0}）");

            target.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = false,
                VerticalAlignmentRatio = 0.5
            });
            // 滚动请求异步落地：延迟一小拍再记录最终偏移。
            var locateLogTimer = DispatcherQueue.CreateTimer();
            locateLogTimer.Interval = TimeSpan.FromMilliseconds(150);
            locateLogTimer.IsRepeating = false;
            locateLogTimer.Tick += (_, _) =>
            {
                locateLogTimer.Stop();
                ToolboxLog.Info(
                    $"[文本] 定位落地：{key} → 第 {index + 1} 行，偏移 {before:F0} → {RowsScrollViewer.VerticalOffset:F0}");
            };
            locateLogTimer.Start();
            _pendingScrollKey = null;
        });
    }

    private void LoadChapterRows()
    {
        _chapterRows = [];
        _chapterLoadError = null;
        _rowVisuals.Clear();

        if (_service is null || _project is null || CurrentChapter is not { } chapter)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        try
        {
            _chapterRows = _service.LoadRows(chapter, TextTableService.LoadTodoCounts(_project));
        }
        catch (Exception error) when (
            error is IOException or InvalidDataException or FormatException
                or UnauthorizedAccessException or JsonException)
        {
            _chapterRows = [];
            _chapterLoadError = error.Message;
            ToolboxLog.Warn($"[文本] 读取章节失败：{chapter.Code}", error);
        }

        // 检查结果属于全项目：重新读入章节行后把已有的问题标记重新贴回，保证
        // “⚠ / 只看问题”与当前检查结果一致。
        if (_chapterRows.Count > 0 && _issues.Count > 0)
        {
            for (var index = 0; index < _chapterRows.Count; index++)
            {
                if (_issues.TryGetValue(_chapterRows[index].Key, out var issues))
                {
                    _chapterRows[index] = _chapterRows[index] with { Issues = issues };
                }
            }
        }

        ToolboxLog.Info(
            $"[性能] 文本分区：读章节 {chapter.Code} {_chapterRows.Count} 行 {watch.ElapsedMilliseconds} ms");
    }
}
