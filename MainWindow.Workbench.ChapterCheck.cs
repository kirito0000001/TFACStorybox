using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 「检查本章」（2026-12-18）：章节卡右键打开，整屏浮层里放各种合规检查小工具。
///
/// <para>左栏是工具清单（标点符号 / BGM），右栏是当前工具的结果：
/// 点一条问题 → 关浮层、进该章剧情编辑器并定位到那一句；
/// 「一键合规」→ 把能自动修的写回并保存，再重新扫一遍。</para>
///
/// <para>数据和「选项与分支」一样走独立草稿（从磁盘读一份 <see cref="StoryDocument"/>），
/// 不依赖剧情编辑器当前加载的那一章。</para>
/// </summary>
public sealed partial class MainWindow
{
    private ChapterInfo? _chapterCheckChapter;
    private StoryDocument? _chapterCheckDocument;
    private string _chapterCheckToolKey = "punctuation";
    private List<StoryPunctuationIssue> _chapterCheckPunctuationIssues = [];
    private List<StoryBgmCheckIssue> _chapterCheckBgmIssues = [];
    private StoryFunctionSemantics _chapterCheckSemantics = StoryFunctionSemantics.Default;
    private List<StoryAssetChoice> _chapterCheckBgmChoices = [];
    private bool _isUpdatingChapterCheckTools;

    private Task ShowChapterCheckAsync(ChapterInfo chapter)
    {
        try
        {
            _chapterCheckChapter = chapter;
            _chapterCheckDocument = _storyDocumentRepository.Load(chapter);
            _chapterCheckToolKey = "punctuation";
            _chapterCheckPunctuationIssues = [];
            _chapterCheckBgmIssues = [];

            // 检查面板从章节卡页打开，_currentStoryAssetLibrary 可能还是上一章加载的 ——
            // 按本章所属项目重新解析素材库，再取函数语义和 BGM 列表。
            var project = FindProjectForChapter(chapter);
            var assetLibrary = project is null ? null : ResolveProjectAssetLibrary(project);
            if (assetLibrary is null)
            {
                _chapterCheckSemantics = StoryFunctionSemantics.Default;
                _chapterCheckBgmChoices = [];
            }
            else
            {
                var functions = StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions);
                _chapterCheckSemantics = StoryFunctionService.ResolveSemantics(functions);
                _chapterCheckBgmChoices = GetChapterCheckBgmChoices(assetLibrary);
            }

            ChapterCheckTitle.Text = $"{chapter.Name} · 检查本章";
            ChapterCheckCode.Text = chapter.Code;
            ScanChapterCheckAll();
            PopulateChapterCheckTools();
            RenderChapterCheck();
            ChapterCheckHost.Visibility = Visibility.Visible;
            ChapterCheckHost.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            ShowChapterStatus(InfoBarSeverity.Error, "无法打开检查本章", ex.Message);
            AppendLog(LogKind.Error, "打开检查本章失败。", ex);
        }

        return Task.CompletedTask;
    }

    private static List<StoryAssetChoice> GetChapterCheckBgmChoices(AssetLibraryInfo assetLibrary)
    {
        return AudioAssetService.GetFilePaths(GetMusicFolderPath(assetLibrary))
            .Select((path, index) => new StoryAssetChoice(
                index,
                GetAudioChoiceName(AudioAssetKind.Music, path),
                AudioPath: path,
                AudioStartFraction: 1d / 3d))
            .ToList();
    }

    /// <summary>两个工具一起扫（左栏计数要一起显示，不只看当前选中的那个）。</summary>
    private void ScanChapterCheckAll()
    {
        if (_chapterCheckDocument is null)
        {
            _chapterCheckPunctuationIssues = [];
            _chapterCheckBgmIssues = [];
            return;
        }

        var rows = _chapterCheckDocument.Rows;
        _chapterCheckPunctuationIssues = StoryPunctuationCheckService.Scan(
            rows.Select(row => row.Get("Tesxt")).ToList());
        _chapterCheckBgmIssues = StoryBgmCheckService.Scan(
            rows,
            _chapterCheckSemantics,
            _chapterCheckBgmChoices);
    }

    private void PopulateChapterCheckTools()
    {
        _isUpdatingChapterCheckTools = true;
        try
        {
            var items = new List<ChapterCheckToolItem>
            {
                new("punctuation", "标点符号", _chapterCheckPunctuationIssues.Count.ToString(CultureInfo.InvariantCulture)),
                new("bgm", "BGM", _chapterCheckBgmIssues.Count.ToString(CultureInfo.InvariantCulture))
            };
            ChapterCheckToolList.ItemsSource = items;
            ChapterCheckToolList.SelectedIndex = _chapterCheckToolKey == "bgm" ? 1 : 0;
        }
        finally
        {
            _isUpdatingChapterCheckTools = false;
        }
    }

    private void ChapterCheckToolList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingChapterCheckTools || ChapterCheckToolList.SelectedItem is not ChapterCheckToolItem item)
        {
            return;
        }

        if (string.Equals(_chapterCheckToolKey, item.Key, StringComparison.Ordinal))
        {
            return;
        }

        _chapterCheckToolKey = item.Key;
        RenderChapterCheck();
    }

    /// <summary>按当前选中的工具刷新右栏：统计、按钮、问题列表。</summary>
    private void RenderChapterCheck()
    {
        var rowCount = _chapterCheckDocument?.Rows.Count ?? 0;
        if (string.Equals(_chapterCheckToolKey, "bgm", StringComparison.Ordinal))
        {
            var issues = _chapterCheckBgmIssues;
            var fixableCount = issues.Count(issue => issue.CanFix);
            ChapterCheckSummaryTitle.Text = rowCount == 0
                ? "当前章节没有内容"
                : issues.Count == 0
                    ? "BGM 检查通过"
                    : $"发现 {issues.Count} 处 BGM 问题";
            ChapterCheckSummaryDetail.Text = rowCount == 0 || issues.Count == 0
                ? $"共 {rowCount} 句。"
                : fixableCount == 0
                    ? $"共 {rowCount} 句 · 都需要手动处理 · 点条目跳到该句"
                    : $"共 {rowCount} 句 · {fixableCount} 处可一键合规 · 点条目跳到该句";
            ChapterCheckFixButton.IsEnabled = fixableCount > 0;
            ChapterCheckFixButton.Content = fixableCount > 0 ? $"一键合规（{fixableCount}）" : "一键合规";
            ToolTipService.SetToolTip(
                ChapterCheckFixButton,
                "把新曲索引提前到上一句；暂停段会整段统一成恢复时要播的那首。");
            ChapterCheckIssueList.ItemsSource = issues
                .Select(issue => new ChapterCheckIssueRow(
                    issue.RowIndex,
                    $"第 {issue.RowIndex + 1} 句",
                    issue.Kind,
                    issue.Detail,
                    issue.CanFix ? "可一键合规" : "需手动",
                    issue.CanFix ? 1d : 0.5d))
                .ToList();
            return;
        }

        var punctuationIssues = _chapterCheckPunctuationIssues;
        var punctuationFixable = punctuationIssues.Count(issue => issue.CanFix);
        ChapterCheckSummaryTitle.Text = rowCount == 0
            ? "当前章节没有内容"
            : punctuationIssues.Count == 0
                ? "标点检查通过"
                : $"发现 {punctuationIssues.Count} 句标点问题";
        ChapterCheckSummaryDetail.Text = rowCount == 0 || punctuationIssues.Count == 0
            ? $"共 {rowCount} 句。"
            : punctuationFixable == 0
                ? $"共 {rowCount} 句 · 都需要手动处理 · 点条目跳到该句"
                : $"共 {rowCount} 句 · {punctuationFixable} 句可自动修正 · 点条目跳到该句";
        ChapterCheckFixButton.IsEnabled = punctuationFixable > 0;
        ChapterCheckFixButton.Content = punctuationFixable > 0 ? $"一键合规（{punctuationFixable}）" : "一键合规";
        ToolTipService.SetToolTip(
            ChapterCheckFixButton,
            "把可自动修正的标点问题一次写回并保存。");
        ChapterCheckIssueList.ItemsSource = punctuationIssues
            .Select(issue => new ChapterCheckIssueRow(
                issue.RowIndex,
                $"第 {issue.RowIndex + 1} 句",
                string.Join("、", issue.Kinds),
                $"原文：{ShortenChapterCheckText(issue.Original, 44)}",
                issue.CanFix ? "可自动修" : "需手动",
                issue.CanFix ? 1d : 0.5d))
            .ToList();
    }

    private static string ShortenChapterCheckText(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "…";

    private void ChapterCheckRescanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterCheckChapter is null)
        {
            return;
        }

        try
        {
            // 重新从磁盘读：检查面板开着时外面可能已经改过（比如刚在编辑器里改完）。
            _chapterCheckDocument = _storyDocumentRepository.Load(_chapterCheckChapter);
        }
        catch (Exception ex)
        {
            ShowChapterStatus(InfoBarSeverity.Error, "重新检查失败", ex.Message);
            AppendLog(LogKind.Error, "检查本章重新读取失败。", ex);
            return;
        }

        ScanChapterCheckAll();
        PopulateChapterCheckTools();
        RenderChapterCheck();
    }

    private void ChapterCheckFixButton_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterCheckChapter is null || _chapterCheckDocument is null)
        {
            return;
        }

        if (string.Equals(_chapterCheckToolKey, "bgm", StringComparison.Ordinal))
        {
            FixChapterCheckBgm();
        }
        else
        {
            FixChapterCheckPunctuation();
        }
    }

    private void FixChapterCheckPunctuation()
    {
        if (_chapterCheckDocument is null)
        {
            return;
        }

        var rows = _chapterCheckDocument.Rows;
        var toApply = new List<StoryPunctuationIssue>();
        foreach (var issue in _chapterCheckPunctuationIssues.Where(item => item.CanFix))
        {
            if (issue.RowIndex < 0 || issue.RowIndex >= rows.Count)
            {
                continue;
            }

            // 检查之后文本又被改过（比如刚重读过）就不能拿旧结果盖 —— 同「文本体检」那条守卫。
            if (!string.Equals(rows[issue.RowIndex].Get("Tesxt"), issue.Original, StringComparison.Ordinal))
            {
                continue;
            }

            toApply.Add(issue);
        }

        if (toApply.Count == 0)
        {
            ShowChapterStatus(
                InfoBarSeverity.Informational,
                "没有可自动修正的标点",
                "列表里的问题都需要手动处理，点条目可以跳过去。");
            return;
        }

        foreach (var issue in toApply)
        {
            rows[issue.RowIndex].Set("Tesxt", issue.Fixed);
        }

        SaveChapterCheckDocument();
        ScanChapterCheckAll();
        PopulateChapterCheckTools();
        RenderChapterCheck();

        var remaining = _chapterCheckPunctuationIssues.Count;
        ShowChapterStatus(
            InfoBarSeverity.Success,
            "标点已修正",
            remaining == 0
                ? $"已修正 {toApply.Count} 句。"
                : $"已修正 {toApply.Count} 句，还有 {remaining} 句需要手动处理。");
    }

    private void FixChapterCheckBgm()
    {
        if (_chapterCheckDocument is null)
        {
            return;
        }

        if (!_chapterCheckBgmIssues.Any(issue => issue.CanFix))
        {
            ShowChapterStatus(
                InfoBarSeverity.Informational,
                "没有可自动修正的 BGM 问题",
                "列表里的问题都需要手动处理，点条目可以跳过去。");
            return;
        }

        var changedCount = StoryBgmCheckService.ApplyFixes(
            _chapterCheckDocument.Rows,
            _chapterCheckSemantics);
        if (changedCount == 0)
        {
            ScanChapterCheckAll();
            PopulateChapterCheckTools();
            RenderChapterCheck();
            return;
        }

        SaveChapterCheckDocument();
        ScanChapterCheckAll();
        PopulateChapterCheckTools();
        RenderChapterCheck();

        var remaining = _chapterCheckBgmIssues.Count;
        ShowChapterStatus(
            InfoBarSeverity.Success,
            "BGM 已按规则修正",
            remaining == 0
                ? $"调整了 {changedCount} 句的 BGM 索引。"
                : $"调整了 {changedCount} 句的 BGM 索引，还有 {remaining} 处需要手动处理。");
    }

    private void SaveChapterCheckDocument()
    {
        if (_chapterCheckChapter is null || _chapterCheckDocument is null)
        {
            return;
        }

        _storyDocumentRepository.Save(_chapterCheckChapter, _chapterCheckDocument);
        AppendLog(LogKind.User, $"检查本章修正：{_chapterCheckChapter.Name}（{_chapterCheckChapter.Code}）");
    }

    /// <summary>点一条问题 → 关浮层、进编辑器并定位到那一句。</summary>
    private async void ChapterCheckIssueList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ChapterCheckIssueRow issue || issue.RowIndex < 0 || _chapterCheckChapter is null)
        {
            return;
        }

        var rowIndex = issue.RowIndex;
        var chapter = _chapterCheckChapter;
        HideChapterCheck();
        await ShowStoryEditorPageAsync(chapter);
        if (_storyRows.Count == 0)
        {
            return;
        }

        _currentStoryRowIndex = Math.Clamp(rowIndex, 0, _storyRows.Count - 1);
        RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
        LoadStoryRowIntoUi();
    }

    private void ChapterCheckCloseButton_Click(object sender, RoutedEventArgs e) => HideChapterCheck();

    private void ChapterCheckHost_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        HideChapterCheck();
    }

    private void ChapterCheckCard_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void ChapterCheckHost_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, ChapterCheckHost))
        {
            HideChapterCheck();
        }
    }

    private void ChapterCheckHost_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            HideChapterCheck();
            e.Handled = true;
        }
    }

    private void HideChapterCheck()
    {
        ChapterCheckHost.Visibility = Visibility.Collapsed;
        _chapterCheckChapter = null;
        _chapterCheckDocument = null;
        _chapterCheckPunctuationIssues = [];
        _chapterCheckBgmIssues = [];
        ChapterCheckIssueList.ItemsSource = null;
    }
}
