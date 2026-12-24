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
    // ---------------- 检查器 ----------------

    /// <summary>行键 → 问题列表（检查跑一次，跟着表格一起用）。</summary>
    private readonly Dictionary<string, IReadOnlyList<TextIssue>> _issues =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _onlyIssues;

    private async void CheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || _project is null)
        {
            return;
        }

        var generation = _dataGeneration;
        if (_allRows is null)
        {
            var project = _project;
            var chapters = _chapters.ToList();
            var service = _service;
            var todoCounts = TextTableService.LoadTodoCounts(project);
            (List<TextTableRow> Rows, List<string> FailedChapters) loaded;
            try
            {
                loaded = await Task.Run(() =>
                {
                    var rows = service.LoadAllRows(chapters, todoCounts, out var failedChapters);
                    return (Rows: rows, FailedChapters: failedChapters);
                });
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException
                    or FormatException or JsonException)
            {
                ToolboxLog.Warn("[文本] 检查前读取全项目失败。", error);
                ShowTip("检查失败：读取文本时出错，详情已写入 Log。");
                return;
            }

            // 读盘期间换了项目 / 重进页面 / 离开页面：这批结果不能拿来检查当前表。
            if (Visibility != Visibility.Visible)
            {
                return;
            }

            if (generation != _dataGeneration)
            {
                // 读盘期间行内编辑改过文本：检查结果会基于旧内容，让用户再点一次。
                ShowTip("读盘期间文本有改动，请再点一次检查。");
                return;
            }

            _allRows = loaded.Rows;
            _allRowsFailedChapters = loaded.FailedChapters;
            _allRowsFingerprint = BuildAllRowsFingerprint();
            _allRowsReuseLogged = false;
        }

        _issues.Clear();
        foreach (var pair in TextTableService.CheckAll(_allRows))
        {
            _issues[pair.Key] = pair.Value;
        }

        // 问题全部修完后再点检查：不能把「只看问题」留成禁用但勾选的空表。
        if (_issues.Count == 0)
        {
            ResetOnlyIssues();
        }

        PatchIssues();
        OnlyIssuesToggle.IsEnabled = _issues.Count > 0;
        RenderRows();

        var checkMessage = _issues.Count == 0
            ? "空文本 / 过长 / 首尾空格 / 标点 / 花括号 / 重复句 都没命中。"
            : "点「只看问题」把它们筛出来。";
        if (_allRowsFailedChapters.Count > 0)
        {
            checkMessage +=
                $"\n注意：{string.Join("、", _allRowsFailedChapters)} 读取失败，未参与本次检查（详情见 Log）。";
        }

        TipToast.Show(
            _issues.Count == 0 && _allRowsFailedChapters.Count == 0
                ? TipToastSeverity.Success
                : TipToastSeverity.Warning,
            _issues.Count == 0
                ? _allRowsFailedChapters.Count == 0 ? "没发现问题" : "检查完成，但有章节未参与"
                : $"发现 {_issues.Count} 行有问题",
            checkMessage,
            owner: this);
    }

    /// <summary>
    /// 行内改完正文后，把已经跑过的检查结果重算一遍。
    /// 检查是全项目的（重复句要算次数），只能整批重算，不能只改一行。
    /// </summary>
    private void RefreshCheckResultsAfterTextEdit()
    {
        if (_issues.Count == 0 || _allRows is null)
        {
            return;
        }

        _issues.Clear();
        foreach (var pair in TextTableService.CheckAll(_allRows))
        {
            _issues[pair.Key] = pair.Value;
        }

        PatchIssues();
        if (_issues.Count == 0)
        {
            ResetOnlyIssues();
        }

        OnlyIssuesToggle.IsEnabled = _issues.Count > 0;
    }

    private void OnlyIssuesToggle_Click(object sender, RoutedEventArgs e)
    {
        _onlyIssues = OnlyIssuesToggle.IsChecked == true;
        _selectedRow = null;
        RenderRows();
    }

    /// <summary>丢掉旧的检查结果（重新读盘之后调）。</summary>
    private void ClearIssues()
    {
        _issues.Clear();
        _onlyIssues = false;
        OnlyIssuesToggle.IsChecked = false;
        OnlyIssuesToggle.IsEnabled = false;
    }

    /// <summary>退出"只看问题"视角（换章、开始搜索时调 —— 两种跨章视角不该叠着）。</summary>
    private void ResetOnlyIssues()
    {
        if (!_onlyIssues)
        {
            return;
        }

        _onlyIssues = false;
        OnlyIssuesToggle.IsChecked = false;
    }

    /// <summary>
    /// 把检查结果贴到行上（行是 record，只能换新实例）。
    /// 三份列表都要贴：当前章、搜索结果、全项目缓存 —— 否则换个视角问题标记就没了。
    /// </summary>
    private void PatchIssues()
    {
        TextTableRow Patch(TextTableRow row) =>
            row with { Issues = _issues.TryGetValue(row.Key, out var list) ? list : null };

        // ⚠️ 原地换元素，别换 List 本身：ItemsRepeater.ItemsSource 拿着 _displayRows 的引用，
        // 重新赋一个新 List 会让之后滚动新造出来的行读到旧记录（新 ⚠ / 语音标记丢失）。
        for (var index = 0; index < _chapterRows.Count; index++)
        {
            _chapterRows[index] = Patch(_chapterRows[index]);
        }

        for (var index = 0; index < _displayRows.Count; index++)
        {
            _displayRows[index] = Patch(_displayRows[index]);
        }

        if (_allRows is not null)
        {
            for (var index = 0; index < _allRows.Count; index++)
            {
                _allRows[index] = Patch(_allRows[index]);
            }
        }
    }
}
