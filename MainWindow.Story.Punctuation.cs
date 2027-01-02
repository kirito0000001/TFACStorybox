using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using GalExcleTools.Services;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private List<StoryPunctuationIssue> _storyPunctuationIssues = [];
    private string? _appliedStoryTextFontFamilyName;

    /// <summary>
    /// 把剧情正文的字体设到正文输入框上；字体解析和测量统一走
    /// <see cref="StoryTextTypography"/>，配音台本台词列表也用同一套。
    /// </summary>
    private void ApplyStoryTextFontFamily(TextBox textBox)
    {
        if (textBox is null)
        {
            return;
        }

        var resolution = StoryTextTypography.ResolveBodyFont();
        textBox.FontFamily = resolution.Family;
        textBox.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;

        // 只在来源变化时留一行，方便确认到底用的是哪套名字。
        if (!string.Equals(_appliedStoryTextFontFamilyName, resolution.Family.Source, StringComparison.Ordinal))
        {
            _appliedStoryTextFontFamilyName = resolution.Family.Source;
            AppendLog(
                LogKind.Info,
                $"正文字体：{resolution.Name} / SemiBold（宽 {resolution.Width:0.0}，默认 {resolution.DefaultWidth:0.0}）");
            if (!resolution.IsResolved)
            {
                AppendLog(LogKind.Warning, "正文字体：自定义字体没有解析成功，当前显示的是默认字体。");
            }
        }
    }

    /// <summary>扫一遍本章台词，只报问题、不改内容。</summary>
    private void StoryPunctuationCheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_storyRows.Count == 0)
        {
            _storyPunctuationIssues = [];
            StoryPunctuationList.ItemsSource = null;
            StoryPunctuationFixButton.IsEnabled = false;
            StoryPunctuationSummary.Text = "当前章节没有内容。";
            return;
        }

        // 先把正在编辑的那一句落回列表，否则刚打的字不会被检查到。
        SaveCurrentStoryRow();
        RefreshStoryPunctuationIssues();

        var fixableCount = _storyPunctuationIssues.Count(issue => issue.CanFix);
        StoryPunctuationSummary.Text = _storyPunctuationIssues.Count == 0
            ? $"检查了 {_storyRows.Count} 行，没发现问题。"
            : fixableCount == 0
                ? $"发现 {_storyPunctuationIssues.Count} 行有问题，都需要手动处理，点条目可以跳过去。"
                : $"发现 {_storyPunctuationIssues.Count} 行有问题，其中 {fixableCount} 行可以自动修正，点条目可以跳过去。";
        AppendLog(
            LogKind.User,
            $"文本体检：检查本章（{_storyRows.Count} 行，{_storyPunctuationIssues.Count} 行有问题，{fixableCount} 行可自动修正）");
    }

    /// <summary>
    /// 把能自动修正的问题一次性写回。
    ///
    /// 三条边界：
    /// ① 调试模式只读，不能借这个按钮绕过去；
    /// ② 检查之后用户可能又改过某句 —— 只改"当前内容仍等于检查时原文"的行，避免拿旧结果盖新输入；
    /// ③ 数量不配对这类没有确定修法的问题留在列表里，不假装修好。
    /// </summary>
    private void StoryPunctuationFixButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditStoryData())
        {
            return;
        }

        if (_storyPunctuationIssues.Count == 0)
        {
            StoryPunctuationSummary.Text = "先点「检查本章」。";
            return;
        }

        // 用户可能在「检查」之后又打了字：先落盘，下面的陈旧判断才有意义。
        SaveCurrentStoryRow();

        var staleCount = 0;
        var toApply = new List<StoryPunctuationIssue>();
        foreach (var issue in _storyPunctuationIssues.Where(issue => issue.CanFix))
        {
            if (issue.RowIndex < 0 || issue.RowIndex >= _storyRows.Count)
            {
                continue;
            }

            if (!string.Equals(_storyRows[issue.RowIndex].Get("Tesxt"), issue.Original, StringComparison.Ordinal))
            {
                staleCount++;
                continue;
            }

            toApply.Add(issue);
        }

        if (toApply.Count == 0)
        {
            RefreshStoryPunctuationIssues();
            StoryPunctuationSummary.Text = staleCount > 0
                ? $"{staleCount} 行在检查后又被改过，已跳过；请重新检查。"
                : "没有可以自动修正的行，请按列表手动处理。";
            return;
        }

        CaptureStoryUndoState("一键修正标点");
        foreach (var issue in toApply)
        {
            _storyRows[issue.RowIndex].Set("Tesxt", issue.Fixed);
        }

        QueueCurrentStoryDocumentSave();
        LoadStoryRowIntoUi();

        // 修完重新扫描，保留数量不配对等问题，不能清空列表假装全部修正。
        RefreshStoryPunctuationIssues();

        var remaining = _storyPunctuationIssues.Count;
        StoryPunctuationSummary.Text = remaining == 0
            ? $"已修正 {toApply.Count} 行。"
            : $"已修正 {toApply.Count} 行，还有 {remaining} 行需要手动处理。"
              + (staleCount > 0 ? $"（另有 {staleCount} 行检查后又被改过，已跳过）" : string.Empty);

        ShowFloatingTip(InfoBarSeverity.Success, "文本体检", $"已修正 {toApply.Count} 行标点。");
    }

    /// <summary>按当前行数据重扫一遍，刷新列表与「一键修正」的可用状态。</summary>
    private void RefreshStoryPunctuationIssues()
    {
        _storyPunctuationIssues = StoryPunctuationCheckService.Scan(
            _storyRows.Select(row => row.Get("Tesxt")).ToList());
        StoryPunctuationList.ItemsSource = _storyPunctuationIssues;
        StoryPunctuationFixButton.IsEnabled = _storyPunctuationIssues.Any(issue => issue.CanFix);
    }

    /// <summary>点问题条目 → 跳到那一行。</summary>
    private void StoryPunctuationListItem_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not StoryPunctuationIssue issue || _storyRows.Count == 0)
        {
            return;
        }

        NavigateToStoryRow(
            Math.Clamp(issue.RowIndex, 0, _storyRows.Count - 1),
            rebuildPersistentState: true);
    }
}
