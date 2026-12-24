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
    // ---------------- 章节 ----------------

    private string? ResolveChapterCode(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) &&
            _chapters.Any(chapter => string.Equals(chapter.Code, preferred, StringComparison.OrdinalIgnoreCase)))
        {
            return _chapters.First(chapter =>
                string.Equals(chapter.Code, preferred, StringComparison.OrdinalIgnoreCase)).Code;
        }

        return _chapters.Count > 0 ? _chapters[0].Code : null;
    }

    private ChapterInfo? CurrentChapter => _chapters.FirstOrDefault(chapter =>
        string.Equals(chapter.Code, _chapterCode, StringComparison.OrdinalIgnoreCase));

    private void BuildChapterMenu()
    {
        ChapterMenu.Items.Clear();
        foreach (var chapter in _chapters)
        {
            var item = new MenuFlyoutItem
            {
                Text = $"{chapter.Code}　{chapter.Name}",
                Tag = chapter.Code
            };
            item.Click += (_, _) => SwitchChapter((string)item.Tag);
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

        // 右侧这个按钮只放中文名（用户 2026-12-12）；没有名字才退回英文代号。
        // 代号放在 tooltip 里 —— 写代码 / 对照 CSV 时还要用。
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
        // 无论后面走"清空搜索"还是"直接重铺"，上一轮的命中高亮都不该跟到新章。
        _highlightKeys = null;
        _chapterCode = chapterCode;
        _selectedRow = null;
        _chapterRows = [];
        UpdateChapterButtonText();
        LoadChapterRows();

        // 换章等于清空搜索：留着搜索会让表格停在"别的章的命中"上，和刚选的章节对不上。
        // ⚠️ 不能只靠 SetSearchText("") → ApplySearchAsync 的 wasSearching 分支重铺：
        // 搜索还在读盘 / 刚失败时 _isSearching 已经是 false，那一拍不会重铺，表格就会留在
        // 旧章的行上（章节标题已经是新章），双击编辑还会按旧行写回旧章。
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

        ChapterChanged?.Invoke(this, chapterCode);
    }

    /// <summary>
    /// 右键「定位到这句」：打开这一句所在的章、退出搜索 / 只看问题，然后滚到它并选中。
    ///
    /// <para>
    /// 【为什么不再叫「跳到这一章」、也不再对当前章置灰】原来那一项只在命中来自**别的章**
    /// 时可用，本意是"从命中跳到那一章"。可是想在同一章的命中列表里点一条、
    /// 回到章节视图看它前后文时，这一项是灰的 —— 用户 2026-12-12：
    /// 「想看看这附近的句子做不到」。现在不管命中在不在当前章，
    /// 点一下都是"打开这一章 + 定位到这一句"。
    /// </para>
    /// </summary>
    private void LocateRowInItsChapter(TextTableRow row)
    {
        CancelEdit(commit: true);

        // 入口气味：日志里能看到"点了定位"以及当时在哪个视图，
        // 下次不滚时能直接区分「没进定位」和「进了但没滚成」。
        ToolboxLog.Info(
            $"[文本] 定位请求：{row.Key}（当前章 {_chapterCode}，搜索「{ShortenQuery(SearchBox.Text?.Trim() ?? string.Empty)}」，" +
            $"只看问题 {_onlyIssues}）");

        if (!_chapters.Any(chapter =>
                string.Equals(chapter.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase)))
        {
            ShowTip("章节已经不在了");
            return;
        }

        // 两种"收窄视角"都要先退掉：定位之后要看的是这一章里的前后文，
        // 搜索列表 / 只看问题都会把目标行藏起来（或在后文里看不见附近的行）。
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

        // 清掉搜索：SetSearchText 会同步重铺成"当前章"视角。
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
        // 换了选中目标：上一次还没执行完的"滚过去"作废。
        _pendingScrollKey = null;

        _selectedRow = _displayRows.FirstOrDefault(candidate =>
            string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase))
            ?? _chapterRows.FirstOrDefault(candidate =>
                string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase));

        UpdateSelectionVisual();
        OpenInEditorButton.Visibility = _selectedRow is null ? Visibility.Collapsed : Visibility.Visible;

        if (_selectedRow is null)
        {
            ToolboxLog.Warn($"[文本] 定位：目标行不在当前表里（{key}）");
            return;
        }

        // 行现在由 ItemsRepeater 按视口实例化：目标行可能还没有视觉，
        // 滚动时用 GetOrCreateElement 先把它造出来再定位。
        _pendingScrollKey = _selectedRow.Key;
        ScrollPendingRowIntoView();
    }

    /// <summary>
    /// 把 <see cref="_pendingScrollKey"/> 那一行滚到视口中间。
    ///
    /// <para>
    /// 【为什么用 GetOrCreateElement + StartBringIntoView】ItemsRepeater 只造视口附近的
    /// 元素，目标行可能还没实体化；先 GetOrCreateElement + UpdateLayout，再
    /// StartBringIntoView(AnimationDesired=false, VerticalAlignmentRatio=0.5)。
    /// 2026-12-24 实测手动按「行号 × 34」算 ChangeView 会越往下越偏下：日志里
    /// 366 行可滚 11982 + 视口 616 ⇒ 实际每行约 34.4（不是配置的 34），
    /// 第 252 行误差约 100px；StartBringIntoView 按真实布局算，不累积误差。
    /// ⚠️ 它的滚动请求是异步处理的：调用返回时 VerticalOffset 还是旧值（首版日志
    /// 0→0 / 550→550 就是这么来的，视觉上其实居中），结果要看后续 LayoutUpdated 那一行。
    /// </para>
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
            // 滚动请求异步落地（紧邻的 LayoutUpdated 可能还拿不到新偏移）：
            // 过一小拍再记真实偏移，方便核对是否真居中。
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
        _visuals.Clear();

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

        // 「只看问题」退出 / 换章后重新读进来的行本身不带检查结果；
        // 但检查结果是全项目的，_issues 里还有就接着标上，不能让 ⚠ 和「只看问题」对不上。
        if (_chapterRows.Count > 0 && _issues.Count > 0)
        {
            _chapterRows = _chapterRows
                .Select(row => _issues.TryGetValue(row.Key, out var issues)
                    ? row with { Issues = issues }
                    : row)
                .ToList();
        }

        // 读章 JSON 以前完全没量过，卡的时候分不清是"读盘"还是"造行"。
        ToolboxLog.Info(
            $"[性能] 文本分区：读章节 {chapter.Code} {_chapterRows.Count} 行 {watch.ElapsedMilliseconds} ms");
    }
}
