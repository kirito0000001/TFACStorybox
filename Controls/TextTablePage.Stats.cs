using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    private void UpdateStats()
    {
        var chapter = CurrentChapter;
        // 统计区只显示章节代号，避免长章节名挤占搜索框。
        var chapterCode = chapter?.Code ?? "—";
        var failurePrefix = _allRowsFailedChapters.Count == 0
            ? string.Empty
            : $"⚠ {_allRowsFailedChapters.Count} 章读取失败 · ";

        if (_onlyIssues)
        {
            PageStatsText.Text = $"{failurePrefix}只看问题 · {_displayRows.Count} 行{BuildVoiceStatSuffix()}";
            SetStatsToolTip(BuildAllRowsFailureToolTip());
            return;
        }

        if (_isSearching)
        {
            var hitChapters = _displayRows
                .Select(row => row.ChapterCode)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var truncatedMark = _searchTruncated ? "+" : string.Empty;
            PageStatsText.Text =
                $"{failurePrefix}命中 {_displayRows.Count}{truncatedMark} 句 · {hitChapters} 章{BuildVoiceStatSuffix()}";
            SetStatsToolTip(
                BuildAllRowsFailureToolTip(),
                _searchTruncated
                    ? $"命中超过 {TextTableService.MaxSearchHits} 句，只列出前 {TextTableService.MaxSearchHits} 句；请缩小搜索条件"
                    : null);

            return;
        }

        var textCount = _chapterRows.Count(row => !string.IsNullOrWhiteSpace(row.Text));
        PageStatsText.Text =
            $"{failurePrefix}{chapterCode} · {_chapterRows.Count} 行 / {textCount} 行有文本{BuildVoiceStatSuffix()}";
        SetStatsToolTip(BuildAllRowsFailureToolTip());
    }

    private string? BuildAllRowsFailureToolTip()
    {
        return _allRowsFailedChapters.Count == 0
            ? null
            : $"以下章节读取失败，未参与全项目搜索 / 检查 / 替换：{string.Join("、", _allRowsFailedChapters)}（详情见 Log）";
    }

    private void SetStatsToolTip(params string?[] lines)
    {
        var text = string.Join("\n", lines.Where(line => !string.IsNullOrWhiteSpace(line)));
        ToolTipService.SetToolTip(PageStatsText, text.Length == 0 ? null : text);
    }

    /// <summary>全项目读盘遇到读不了的章：弹一次警告，统计里也会继续带提示直到缓存刷新。</summary>
    private void ShowAllRowsLoadFailureToast(IReadOnlyList<string> failedChapters, string action)
    {
        if (failedChapters.Count == 0)
        {
            return;
        }

        TipToast.Show(
            TipToastSeverity.Warning,
            "有章节读取失败",
            $"未参与{action}：{string.Join("、", failedChapters)}（详情见 Log）",
            owner: this);
    }

    /// <summary>
    /// 语音标识打开时补充「该配 / 已配 / 未配」统计。
    /// 只统计非空正文且规则判定为“该配”的行；没有该配行时不显示这一段。
    /// </summary>
    private string BuildVoiceStatSuffix()
    {
        if (_voiceIndicator is null || _voiceLanguage is not { } voiceLanguage)
        {
            return string.Empty;
        }

        var expected = 0;
        var voiced = 0;
        foreach (var row in _displayRows)
        {
            // 空正文的行不参与（语音页也不收它们）。
            if (string.IsNullOrWhiteSpace(row.Text) || !IsVoiceExpected(row))
            {
                continue;
            }

            expected++;
            if (HasVoice(row))
            {
                voiced++;
            }
        }

        if (expected == 0)
        {
            return string.Empty;
        }

        return $" · 语音[{voiceLanguage}] 该配 {expected} · 已配 {voiced} / 未配 {expected - voiced}";
    }
}
