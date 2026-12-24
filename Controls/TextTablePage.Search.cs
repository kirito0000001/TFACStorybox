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
    // ---------------- 搜索 ----------------

    /// <summary>Ctrl+F：把焦点交给搜索框并全选已有词（占位提示里写了这个快捷键）。</summary>
    private void FocusSearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchTimer?.Stop();
        _searchTimer?.Start();
        ClearSearchButton.Visibility = string.IsNullOrWhiteSpace(SearchBox.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            SetSearchText(string.Empty);
        }
        else if (e.Key == Windows.System.VirtualKey.Enter)
        {
            // 回车立刻搜，不等防抖。
            e.Handled = true;
            _searchTimer?.Stop();
            _ = ApplySearchAsync();
        }
    }

    private void SearchOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            _ = ApplySearchAsync();
        }
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e) => SetSearchText(string.Empty);

    private void SetSearchText(string text)
    {
        SearchBox.Text = text;
        _searchTimer?.Stop();
        _ = ApplySearchAsync();
    }

    private TextSearchOptions BuildSearchOptions()
    {
        return new TextSearchOptions(
            MatchCase: MatchCaseToggle.IsChecked == true,
            WholeCell: WholeCellToggle.IsChecked == true,
            UseRegex: RegexToggle.IsChecked == true);
    }

    private async Task ApplySearchAsync()
    {
        var searchVersion = ++_searchRequestVersion;
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            // ⚠️ 已经是章节视图时**不要重铺**（用户 2026-12-12 定位不滚的根因）。
            //
            // SetSearchText("") 会改 SearchBox.Text，有些情况下 TextChanged 会晚一拍才到，
            // 把 150ms 的防抖计时器又启动一次；那一拍跑回来时查询已经是空串，
            // 于是这里再 RenderRows() 一遍 —— 刚好在「定位到这句」设好待滚行之后，
            // 把待滚行清掉、表格重铺回顶部。表现就是"只选中、没滚过去"。
            var wasSearching = _isSearching;
            _isSearching = false;
            _searchTruncated = false;
            _highlightKeys = null;
            if (wasSearching)
            {
                RenderRows();
            }

            return;
        }

        var generation = _dataGeneration;
        try
        {
            // 全项目第一次搜要读 7 个 json（≈5.7MB），放后台，别卡界面。
            if (_allRows is null)
            {
                if (_project is null || _service is null)
                {
                    return;
                }

                var project = _project;
                var chapters = _chapters.ToList();
                var todoCounts = TextTableService.LoadTodoCounts(project);
                var service = _service;
                var loadWatch = Stopwatch.StartNew();
                var loaded = await Task.Run(() =>
                {
                    var rows = service.LoadAllRows(chapters, todoCounts, out var failedChapters);
                    return (Rows: rows, FailedChapters: failedChapters);
                });
                var loadMilliseconds = loadWatch.ElapsedMilliseconds;

                // 读盘期间用户可能又改了关键字 / 换项目 / 重进页面 / 离开页面：
                // 这一批已经过时，不能把旧项目或旧会话的行套到当前表上。
                if (searchVersion != _searchRequestVersion)
                {
                    return;
                }

                if (Visibility != Visibility.Visible ||
                    !string.Equals(SearchBox.Text?.Trim(), query, StringComparison.Ordinal))
                {
                    return;
                }

                if (generation != _dataGeneration || !ReferenceEquals(_project, project))
                {
                    // 读盘期间文本被改过 / 页面重进：按新数据重搜一次，
                    // 别让搜索框里明明有词、表格却还是旧视图。
                    _ = ApplySearchAsync();
                    return;
                }

                _allRows = loaded.Rows;
                _allRowsFailedChapters = loaded.FailedChapters;
                _allRowsFingerprint = BuildAllRowsFingerprint();
                _allRowsReuseLogged = false;
                UpdateStats();
                ToolboxLog.Info(
                    $"[性能] 文本分区：搜索「{ShortenQuery(query)}」读全项目 {loadMilliseconds} ms（{loaded.Rows.Count} 行" +
                    $"{(loaded.FailedChapters.Count > 0 ? $"，{loaded.FailedChapters.Count} 章读取失败" : string.Empty)}）");
                if (loaded.FailedChapters.Count > 0)
                {
                    ShowAllRowsLoadFailureToast(loaded.FailedChapters, "搜索");
                }
            }
            else if (!_allRowsReuseLogged)
            {
                _allRowsReuseLogged = true;
                ToolboxLog.Info(
                    $"[性能] 文本分区：搜索「{ShortenQuery(query)}」复用全项目缓存（{_allRows.Count} 行）");
            }

            if (searchVersion != _searchRequestVersion)
            {
                return;
            }

            if (Visibility != Visibility.Visible ||
                !string.Equals(SearchBox.Text?.Trim(), query, StringComparison.Ordinal))
            {
                return;
            }

            if (generation != _dataGeneration)
            {
                _ = ApplySearchAsync();
                return;
            }

            var rowsSnapshot = _allRows;
            if (rowsSnapshot is null)
            {
                return;
            }

            var options = BuildSearchOptions();
            var matchWatch = Stopwatch.StartNew();
            // 说话人也算命中范围：中文名和代号都认（用户 2026-12-12）。
            // 匹配放后台：正则再慢也不把界面按死；超时直接失败提示，不逐行静默跳过。
            var outcome = await Task.Run(() =>
            {
                var found = TextTableService.Search(
                    rowsSnapshot, query, options, SpeakerDisplayName, out var wasTruncated);
                return (Hits: found, Truncated: wasTruncated);
            });
            var hits = outcome.Hits;
            var truncated = outcome.Truncated;

            // 兜底：正则写坏了当普通文本搜，用户至少能看到"按文本搜的结果"而不是空表。
            if (hits.Count == 0 && options.UseRegex && searchVersion == _searchRequestVersion)
            {
                outcome = await Task.Run(() =>
                {
                    var found = TextTableService.Search(
                        rowsSnapshot, query, options with { UseRegex = false }, SpeakerDisplayName, out var wasTruncated);
                    return (Hits: found, Truncated: wasTruncated);
                });
                hits = outcome.Hits;
                truncated = outcome.Truncated;
            }

            if (searchVersion != _searchRequestVersion)
            {
                return;
            }

            if (Visibility != Visibility.Visible ||
                !string.Equals(SearchBox.Text?.Trim(), query, StringComparison.Ordinal))
            {
                return;
            }

            if (generation != _dataGeneration)
            {
                _ = ApplySearchAsync();
                return;
            }

            ToolboxLog.Info(
                $"[性能] 文本分区：匹配「{ShortenQuery(query)}」{matchWatch.ElapsedMilliseconds} ms，命中 {hits.Count} 行{(truncated ? "（已截断）" : string.Empty)}");

            ResetOnlyIssues();
            _isSearching = true;
            _searchTruncated = truncated;
            // 高亮跟着这一批命中走：铺表时按它标粗（以前是铺完整表再全表扫一遍视觉）。
            // MatchIndex < 0 = 命中在说话人上，正文不该加粗（不然看到"哪里都没对上"的粗体）。
            _highlightKeys = hits
                .Where(hit => hit.MatchIndex >= 0)
                .Select(hit => hit.Row.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _displayRows = hits.Select(hit => hit.Row).ToList();
            RenderRows();
        }
        catch (RegexMatchTimeoutException error)
        {
            if (searchVersion == _searchRequestVersion)
            {
                ToolboxLog.Warn($"[文本] 正则搜索超时：{ShortenQuery(query)}", error);
                ShowTip("正则匹配超时：表达式太复杂，已经停止搜索；请简化后再试。");
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException
                or FormatException or JsonException)
        {
            if (searchVersion == _searchRequestVersion)
            {
                ToolboxLog.Warn($"[文本] 搜索失败：{ShortenQuery(query)}", error);
                ShowTip("搜索失败，详情已写入 Log。");
            }
        }
    }

    private string BuildAllRowsFingerprint()
    {
        return _project is null || _service is null
            ? string.Empty
            : _service.BuildCacheFingerprint(_project, _chapters);
    }

    /// <summary>
    /// 说话人列显示的文字：能对上角色卡就是中文名（`Xia` → 夏疏影），
    /// 否则原样显示（`？`、`店员` 这类不是角色）；空 = 旁白。
    ///
    /// 搜索用的是同一份文字，所以搜"夏疏影"和搜"Xia"都能命中。
    /// </summary>
    private string SpeakerDisplayName(TextTableRow row)
    {
        if (string.IsNullOrWhiteSpace(row.Speaker))
        {
            return "旁白";
        }

        var display = _speakerDisplayName?.Invoke(row.Speaker);
        return string.IsNullOrWhiteSpace(display) ? row.Speaker : display;
    }

    /// <summary>日志里只放一小段关键字：搜索框里可能粘了一整段正文。</summary>
    private static string ShortenQuery(string query) =>
        query.Length <= 24 ? query : query[..24] + "…";
}
