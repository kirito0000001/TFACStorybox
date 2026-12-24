using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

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
            // 已经是章节视图时不要重铺：清空搜索会触发 TextChanged / 防抖，
            // 迟到的一次空查询若再次 RenderRows，会清掉「定位到这句」刚设好的待滚行。
            var wasSearching = _isSearching;
            _isSearching = false;
            _searchTruncated = false;
            _highlightKeys = null;
            if (wasSearching)
            {
                ToolboxLog.Info("[文本] 清空搜索");
                RenderRows();
            }

            return;
        }

        var generation = _dataGeneration;
        try
        {
            // 全项目首次搜索要读所有章节 JSON，放后台执行。
            if (_allRows is null)
            {
                if (_project is not { } project || _service is not { } service)
                {
                    return;
                }

                var loadWatch = Stopwatch.StartNew();
                var loaded = await LoadAllRowsAsync(project, service, _chapters.ToList());
                var loadMilliseconds = loadWatch.ElapsedMilliseconds;

                // 读盘期间关键字、页面可见性、项目或数据代次都可能已变：
                // 过期结果不能套到当前表上。
                if (!IsCurrentSearchRequest(searchVersion, query))
                {
                    return;
                }

                if (generation != _dataGeneration || !ReferenceEquals(_project, project))
                {
                    _ = ApplySearchAsync();
                    return;
                }

                AdoptAllRows(loaded.Rows, loaded.FailedChapters);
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

            if (!IsCurrentSearchRequest(searchVersion, query))
            {
                return;
            }

            if (generation != _dataGeneration)
            {
                _ = ApplySearchAsync();
                return;
            }

            var rowsSnapshot = _allRows!;
            var options = BuildSearchOptions();
            var matchWatch = Stopwatch.StartNew();
            // 匹配放后台；正则超时直接失败提示，不逐行静默跳过。
            var outcome = await Task.Run(() =>
            {
                var found = TextTableService.Search(
                    rowsSnapshot, query, options, SpeakerDisplayName, out var wasTruncated);
                return (Hits: found, Truncated: wasTruncated);
            });
            var hits = outcome.Hits;
            var truncated = outcome.Truncated;

            if (!IsCurrentSearchRequest(searchVersion, query))
            {
                return;
            }

            if (generation != _dataGeneration)
            {
                _ = ApplySearchAsync();
                return;
            }

            ToolboxLog.Info(
                $"[性能] 文本分区：匹配「{ShortenQuery(query)}」{matchWatch.ElapsedMilliseconds} ms，命中 {hits.Count} 行" +
                $"{(truncated ? "（已截断）" : string.Empty)}（{DescribeSearchOptions(options)}）");

            ResetOnlyIssues();
            _isSearching = true;
            _searchTruncated = truncated;
            // 高亮跟着这一批命中走，铺表时按它给正文加粗。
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

    private bool IsCurrentSearchRequest(int searchVersion, string query) =>
        searchVersion == _searchRequestVersion &&
        Visibility == Visibility.Visible &&
        string.Equals(SearchBox.Text?.Trim(), query, StringComparison.Ordinal);

    private static string DescribeSearchOptions(TextSearchOptions options)
    {
        var labels = new List<string>(3);
        if (options.MatchCase)
        {
            labels.Add("区分大小写");
        }

        if (options.WholeCell)
        {
            labels.Add("整句匹配");
        }

        if (options.UseRegex)
        {
            labels.Add("正则");
        }

        return labels.Count == 0 ? "默认匹配" : string.Join(" / ", labels);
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

        var display = _resolveSpeakerDisplayName?.Invoke(row.Speaker);
        return string.IsNullOrWhiteSpace(display) ? row.Speaker : display;
    }

    /// <summary>日志里只放一小段关键字：搜索框里可能粘了一整段正文。</summary>
    private static string ShortenQuery(string query) =>
        query.Length <= 24 ? query : query[..24] + "…";
}
