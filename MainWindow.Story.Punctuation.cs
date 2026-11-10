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

    /// <summary>
    /// 正文用随包的更纱黑体（Assets/Fonts 里的 ttf）。
    ///
    /// 为什么写在代码里而不是 XAML 的 FontFamily 属性：
    /// XAML 里写 ms-appx 字体 URI 会让 **XamlCompiler 在编译期**去解析它，
    /// 那条路径一旦失败只报 MSB3073、不给行号，排查成本极高（2026-11-10 撞了一次）。
    /// 运行时设置等价，且坏字体顶多退回默认字体，不会让整个工程编译不过。
    /// </summary>
    internal static void ApplyStoryTextFontFamily(TextBox textBox)
    {
        if (textBox is null)
        {
            return;
        }

        textBox.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(
            "ms-appx:///Assets/Fonts/SarasaGothicSC-Semibold.ttf#Sarasa Gothic SC Semibold");
    }

    /// <summary>扫一遍本章台词，只报问题、不改内容。</summary>
    private void StoryPunctuationCheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_storyRows.Count == 0)
        {
            StoryPunctuationSummary.Text = "当前章节没有内容。";
            return;
        }

        // 先把正在编辑的那一句落回列表，否则刚打的字不会被检查到。
        SaveCurrentStoryRow();
        _storyPunctuationIssues = StoryPunctuationCheckService.Scan(
            _storyRows.Select(row => row.Get("Tesxt")).ToList());

        StoryPunctuationList.ItemsSource = _storyPunctuationIssues;
        StoryPunctuationFixButton.IsEnabled = _storyPunctuationIssues.Count > 0;
        StoryPunctuationSummary.Text = _storyPunctuationIssues.Count == 0
            ? $"检查了 {_storyRows.Count} 行，没发现问题。"
            : $"发现 {_storyPunctuationIssues.Count} 行有问题，点条目可以跳过去。";
    }

    /// <summary>把检查出来的问题一次性写回。</summary>
    private void StoryPunctuationFixButton_Click(object sender, RoutedEventArgs e)
    {
        if (_storyPunctuationIssues.Count == 0)
        {
            StoryPunctuationSummary.Text = "先点「检查本章」。";
            return;
        }

        var fixedCount = 0;
        foreach (var issue in _storyPunctuationIssues)
        {
            if (issue.RowIndex < 0 || issue.RowIndex >= _storyRows.Count)
            {
                continue;
            }

            _storyRows[issue.RowIndex].Set("Tesxt", issue.Fixed);
            fixedCount++;
        }

        QueueCurrentStoryDocumentSave();
        LoadStoryRowIntoUi();

        _storyPunctuationIssues = [];
        StoryPunctuationList.ItemsSource = null;
        StoryPunctuationFixButton.IsEnabled = false;
        StoryPunctuationSummary.Text = fixedCount == 0 ? "没有需要修正的行。" : $"已修正 {fixedCount} 行。";

        ShowFloatingTip(InfoBarSeverity.Success, "文本体检", $"已修正 {fixedCount} 行标点。");
    }

    /// <summary>点问题条目 → 跳到那一行。</summary>
    private void StoryPunctuationListItem_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not StoryPunctuationIssue issue || _storyRows.Count == 0)
        {
            return;
        }

        _currentStoryRowIndex = Math.Clamp(issue.RowIndex, 0, _storyRows.Count - 1);
        RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
        LoadStoryRowIntoUi();
    }
}
