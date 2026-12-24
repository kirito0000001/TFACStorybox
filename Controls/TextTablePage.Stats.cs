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
    private void UpdateStats()
    {
        var chapter = CurrentChapter;
        // 左侧统计只放英文代号（用户 2026-12-12）：右边按钮放中文名，各占一头。
        // 两处都写"代号 + 中文名"会把工具带撑满，M5 那种长章节名直接把搜索框挤没了。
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
        var meaningful = lines
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line!)
            .ToArray();
        ToolTipService.SetToolTip(PageStatsText, meaningful.Length == 0 ? null : string.Join("\n", meaningful));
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
    /// 语音标识打开时给统计补一句「该配 / 已配 / 未配」。
    ///
    /// ⚠️ 只算**该配的**行（本章勾了『有语音』的角色），旁白不算 ——
    /// 否则一章 366 行会写出「未配 337」，全是旁白，数字本身就吓人
    ///（用户 2026-12-12 截图）。一章没勾任何角色时就不显示这一段。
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
