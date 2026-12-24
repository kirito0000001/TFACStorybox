using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
        if (_project is not { } project || _service is not { } service)
        {
            return;
        }

        ToolboxLog.Info("[文本] 检查：开始");
        var generation = _dataGeneration;
        if (_allRows is null)
        {
            (List<TextTableRow> Rows, List<string> FailedChapters) loaded;
            try
            {
                loaded = await LoadAllRowsAsync(project, service, _chapters.ToList());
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
                ToolboxLog.Warn("[文本] 检查取消：读取期间文本有改动。");
                ShowTip("读盘期间文本有改动，请再点一次检查。");
                return;
            }

            AdoptAllRows(loaded.Rows, loaded.FailedChapters);
        }

        RecomputeIssues(_allRows!);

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
        ToolboxLog.Info(
            $"[文本] 检查完成：{_issues.Count} 行有问题" +
            (_allRowsFailedChapters.Count > 0 ? $"，{string.Join("、", _allRowsFailedChapters)} 读取失败" : string.Empty));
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

        RecomputeIssues(_allRows);

        PatchIssues();
        if (_issues.Count == 0)
        {
            ResetOnlyIssues();
        }

        OnlyIssuesToggle.IsEnabled = _issues.Count > 0;
    }

    private void RecomputeIssues(IReadOnlyList<TextTableRow> rows)
    {
        _issues.Clear();
        foreach (var pair in TextTableService.CheckAll(rows))
        {
            _issues[pair.Key] = pair.Value;
        }
    }

    private void OnlyIssuesToggle_Click(object sender, RoutedEventArgs e)
    {
        _onlyIssues = OnlyIssuesToggle.IsChecked == true;
        _selectedRow = null;
        RenderRows();
        ToolboxLog.Info($"[文本] 只看问题：{(_onlyIssues ? "开" : "关")}（{_displayRows.Count} 行）");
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
        // ⚠️ 原地换元素，别换 List 本身：ItemsRepeater.ItemsSource 拿着 _displayRows 的引用，
        // 重新赋一个新 List 会让之后滚动新造出来的行读到旧记录（新 ⚠ / 语音标记丢失）。
        void PatchList(List<TextTableRow> rows)
        {
            for (var index = 0; index < rows.Count; index++)
            {
                rows[index] = rows[index] with
                {
                    Issues = _issues.TryGetValue(rows[index].Key, out var list) ? list : null
                };
            }
        }

        PatchList(_chapterRows);
        PatchList(_displayRows);
        if (_allRows is not null)
        {
            PatchList(_allRows);
        }
    }
}
