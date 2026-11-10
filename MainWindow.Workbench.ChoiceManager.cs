using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private readonly ObservableCollection<ChapterChoiceManagerRow> _chapterChoiceManagerRows = [];

    /// <summary>重建列表后用来恢复选中的那一行（"O:函数#序号" 或 "S:小节号"）。</summary>
    private string _chapterChoiceManagerSelection = string.Empty;

    /// <summary>小节号 → 跳到它这里的那些选项（用于"从哪来"）。每次重建树时重算。</summary>
    private readonly Dictionary<int, List<(int SourceSection, StoryBranchFlowOption Option)>> _chapterChoiceManagerIncoming = [];
    private StoryChoiceManagerSession? _chapterChoiceManagerSession;
    private bool _isUpdatingChapterChoiceManager;

    private Task ShowChapterChoiceManagerAsync(ChapterInfo chapter)
    {
        try
        {
            _chapterChoiceManagerSession = _storyChoiceManagerService.CreateSession(chapter);
            ChapterChoiceManagerTitle.Text = $"{chapter.Name} · 选项与分支";
            ChapterChoiceManagerCode.Text = chapter.Code;
            ChapterChoiceManagerTree.ItemsSource = _chapterChoiceManagerRows;
            ChapterChoiceManagerSearchBox.Text = string.Empty;
            _chapterChoiceManagerSelection = string.Empty;
            PopulateChapterChoiceManagerTargets();
            RefreshChapterChoiceManagerTree();
            ChapterChoiceManagerHost.Visibility = Visibility.Visible;
            ChapterChoiceManagerHost.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            ShowChapterStatus(InfoBarSeverity.Error, "无法打开选项管理", ex.Message);
            AppendLog(LogKind.Error, "打开章节选项与分支管理器失败。", ex);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 重建左侧树：小节一行、它下面的选项各一行（缩进）。
    ///
    /// 搜索时：小节名或首句命中 → 保留整节的选项；否则只保留文字命中的那些选项。
    /// </summary>
    private void RefreshChapterChoiceManagerTree()
    {
        if (_chapterChoiceManagerSession is null)
        {
            return;
        }

        var query = ChapterChoiceManagerSearchBox.Text.Trim();
        var keep = _chapterChoiceManagerSelection;
        _chapterChoiceManagerRows.Clear();

        // 配色：**每个选项一个唯一色号**（不是按 A/B/C 轮流用，那样第二章的 A 会和第三章的 A 撞）。
        // 只有"选项 → 它跳过去的小节"这一层关系共用颜色，其余都不共用。
        var accentBySection = new Dictionary<int, int>();
        var accentByOption = new Dictionary<string, int>(StringComparer.Ordinal);
        _chapterChoiceManagerIncoming.Clear();
        var nextAccent = 0;
        foreach (var flow in _chapterChoiceManagerSession.Flow.Sections)
        {
            foreach (var option in flow.Options)
            {
                var accent = nextAccent++;
                accentByOption[$"{option.ChoiceFunction}#{option.OptionIndex}"] = accent;

                var target = option.ExplicitTargetSection ?? option.EffectiveTargetSection;
                if (target is not null)
                {
                    accentBySection.TryAdd(target.Value, accent);
                    if (!_chapterChoiceManagerIncoming.TryGetValue(target.Value, out var list))
                    {
                        list = [];
                        _chapterChoiceManagerIncoming[target.Value] = list;
                    }

                    list.Add((flow.Section, option));
                }
            }
        }

        foreach (var flow in _chapterChoiceManagerSession.Flow.Sections)
        {
            var sectionName = StoryChoiceManagerService.GetSectionDisplayName(_chapterChoiceManagerSession.Flow, flow);
            var sectionMatches = string.IsNullOrWhiteSpace(query)
                || sectionName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || flow.FirstSentencePreview.Contains(query, StringComparison.OrdinalIgnoreCase)
                || GetChapterChoiceManagerStructureSummary(flow).Contains(query, StringComparison.OrdinalIgnoreCase);

            var options = flow.Options
                .Where(option => sectionMatches
                    || string.IsNullOrWhiteSpace(query)
                    || option.Text.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || option.ChoiceFunction.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (!sectionMatches && options.Count == 0)
            {
                continue;
            }

            var hasAccent = accentBySection.TryGetValue(flow.Section, out var sectionAccent);
            _chapterChoiceManagerRows.Add(new ChapterChoiceManagerRow
            {
                Section = flow,
                Title = sectionName,
                Subtitle = string.IsNullOrWhiteSpace(flow.FirstSentencePreview)
                    ? GetChapterChoiceManagerStructureSummary(flow)
                    : flow.FirstSentencePreview,
                AccentBrush = hasAccent
                    ? ChapterChoiceManagerPalette.Brush(sectionAccent)
                    : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                AccentVisibility = hasAccent ? Visibility.Visible : Visibility.Collapsed
            });

            foreach (var option in options)
            {
                _chapterChoiceManagerRows.Add(new ChapterChoiceManagerRow
                {
                    Section = flow,
                    Option = option,
                    Key = option.OptionKey,
                    Title = string.IsNullOrWhiteSpace(option.Text) ? "（没写文字）" : option.Text,
                    Subtitle = $"→ {StoryChoiceManagerService.GetOptionTargetDisplayName(_chapterChoiceManagerSession.Flow, option)}",
                    AccentBrush = ChapterChoiceManagerPalette.Brush(
                        accentByOption.TryGetValue($"{option.ChoiceFunction}#{option.OptionIndex}", out var accentIndex)
                            ? accentIndex
                            : 0),
                    AccentVisibility = Visibility.Visible
                });
            }
        }

        ChapterChoiceManagerTree.SelectedItem =
            _chapterChoiceManagerRows.FirstOrDefault(row => row.IdentityKey == keep)
            ?? _chapterChoiceManagerRows.FirstOrDefault();

        var sectionCount = _chapterChoiceManagerSession.Flow.Sections.Count;
        var choiceCount = _chapterChoiceManagerSession.Draft.ChoiceNotes.Choices.Count;
        ChapterChoiceManagerSummary.Text = $"{sectionCount} 段剧情 · {choiceCount} 处选项";
        RefreshChapterChoiceManagerIssues();
    }

    private void ChapterChoiceManagerTree_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _chapterChoiceManagerSelection =
            (ChapterChoiceManagerTree.SelectedItem as ChapterChoiceManagerRow)?.IdentityKey ?? string.Empty;
        RefreshChapterChoiceManagerDetail();
    }

    /// <summary>
    /// 右栏按选中对象分三种形态：选项 / 选项组 / 分支小节。
    /// 之前是一套模板硬套三种，于是选了小节还会看到被禁用的"选项文字"输入框。
    /// </summary>
    private void RefreshChapterChoiceManagerDetail()
    {
        _isUpdatingChapterChoiceManager = true;
        try
        {
            if (ChapterChoiceManagerTree.SelectedItem is not ChapterChoiceManagerRow row)
            {
                ChapterChoiceManagerDetailTitle.Text = "未选择";
                ChapterChoiceManagerSummaryLine.Text = string.Empty;
                ChapterChoiceManagerIncomingText.Text = string.Empty;
                ChapterChoiceManagerIncomingPanel.Visibility = Visibility.Collapsed;
                ChapterChoiceManagerCodeButton.Visibility = Visibility.Collapsed;
                ChapterChoiceManagerGroupButton.Visibility = Visibility.Collapsed;
                ChapterChoiceManagerOptionEditor.Visibility = Visibility.Collapsed;
                ChapterChoiceManagerSectionRoutePanel.Visibility = Visibility.Collapsed;
                return;
            }

            ChapterChoiceManagerIncomingText.Text = BuildChapterChoiceManagerIncomingText(row.Section.Section);

            if (row.Option is { } option)
            {
                ShowChapterChoiceManagerOptionDetail(row, option);
                return;
            }

            ShowChapterChoiceManagerSectionDetail(row);
        }
        finally
        {
            _isUpdatingChapterChoiceManager = false;
        }
    }

    private void ShowChapterChoiceManagerOptionDetail(ChapterChoiceManagerRow row, StoryBranchFlowOption option)
    {
        ChapterChoiceManagerDetailTitle.Text = $"选项 {option.OptionKey}";
        ChapterChoiceManagerSummaryLine.Text = $"在 「{row.Title}」 里";
        // 选项是"起点"，没有"从哪来"；它属于哪一组上面已经写了。
        ChapterChoiceManagerIncomingPanel.Visibility = Visibility.Collapsed;

        ChapterChoiceManagerCodeButton.Visibility = Visibility.Visible;
        ChapterChoiceManagerCodeButton.Label = "代号";
        ChapterChoiceManagerCodeButton.Value =
            StoryChoiceManagerService.GetOptionFunctionName(option.ChoiceFunction, option.OptionIndex);
        ChapterChoiceManagerCodeButton.IsReadOnly = false;

        ChapterChoiceManagerGroupButton.Visibility = Visibility.Visible;
        ChapterChoiceManagerGroupButton.Label = "选择组";
        ChapterChoiceManagerGroupButton.Value = option.ChoiceFunction;
        ChapterChoiceManagerGroupButton.IsReadOnly = false;

        ChapterChoiceManagerOptionEditor.Visibility = Visibility.Visible;
        ChapterChoiceManagerSectionRoutePanel.Visibility = Visibility.Collapsed;

        ChapterChoiceManagerOptionTextBox.Text = option.Text;
        SelectChapterChoiceManagerTarget(option.ExplicitTargetSection);
        ChapterChoiceManagerLocateButton.IsEnabled = option.ExplicitTargetSection is not null;
        UpdateChapterChoiceManagerOptionRouteTexts(row.Section, option);
    }

    private void ShowChapterChoiceManagerSectionDetail(ChapterChoiceManagerRow row)
    {
        var flow = row.Section;
        ChapterChoiceManagerDetailTitle.Text = row.Title;
        ChapterChoiceManagerIncomingPanel.Visibility = Visibility.Visible;
        ChapterChoiceManagerSummaryLine.Text = flow.Options.Count > 0
            ? $"{flow.Options.Count} 个选项 · 本节 {CountChapterChoiceManagerDialogueRows(flow.Section)} 行台词"
            : $"本节 {CountChapterChoiceManagerDialogueRows(flow.Section)} 行台词";

        // 小节没有"自己的代号"，那两行只在选项上看得到。
        ChapterChoiceManagerCodeButton.Visibility = Visibility.Collapsed;
        ChapterChoiceManagerGroupButton.Visibility = Visibility.Collapsed;

        ChapterChoiceManagerOptionEditor.Visibility = Visibility.Collapsed;
        ChapterChoiceManagerSectionRoutePanel.Visibility = Visibility.Visible;

        var target = flow.DefaultTargetSection;
        ChapterChoiceManagerSectionRouteText.Text = target is null
            ? flow.Kind == StoryBranchSectionKind.Custom ? "保留 Unreal 手工设置" : "本章结束"
            : GetChapterChoiceManagerStructureWithSection(target.Value);
        ChapterChoiceManagerSectionLocateButton.IsEnabled = target is not null;

        var preview = GetChapterChoiceManagerTargetPreview(target);
        ChapterChoiceManagerSectionPreviewText.Text = string.IsNullOrWhiteSpace(preview)
            ? string.Empty
            : $"落地第一句：{preview}";
    }

    /// <summary>"从哪来"：谁跳到这一节。没人的话说清楚是章节开头还是孤立。</summary>
    private string BuildChapterChoiceManagerIncomingText(int section)
    {
        if (!_chapterChoiceManagerIncoming.TryGetValue(section, out var list) || list.Count == 0)
        {
            var isFirst = _chapterChoiceManagerSession?.Flow.Sections.FirstOrDefault()?.Section == section;
            return isFirst ? "章节开头" : "没有选项跳到这里";
        }

        var parts = list.Select(item =>
        {
            var source = _chapterChoiceManagerSession?.Flow.Sections
                .FirstOrDefault(section => section.Section == item.SourceSection);
            var sourceName = source is not null && _chapterChoiceManagerSession is not null
                ? StoryChoiceManagerService.GetSectionDisplayName(_chapterChoiceManagerSession.Flow, source)
                : StorySectionDisplay.FormatName(item.SourceSection);
            return $"选项 {item.Option.OptionKey}（{sourceName}）";
        });

        return string.Join("、", parts);
    }

    /// <summary>这一节有多少行**台词**（`Tesxt` 非空的行）。</summary>
    private int CountChapterChoiceManagerDialogueRows(int section)
    {
        if (_chapterChoiceManagerSession is null)
        {
            return 0;
        }

        var count = 0;
        foreach (var row in _chapterChoiceManagerSession.Draft.Rows)
        {
            var name = row.Get("Name");
            if (string.IsNullOrWhiteSpace(name) ||
                !_chapterChoiceManagerSession.Draft.RowSections.TryGetValue(name, out var rowSection) ||
                rowSection != section)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(row.Get("Tesxt")))
            {
                count++;
            }
        }

        return count;
    }

    private void ChapterChoiceManagerSectionLocateButton_Click(object sender, RoutedEventArgs e)
    {
        if (ChapterChoiceManagerTree.SelectedItem is not ChapterChoiceManagerRow { Option: null } row)
        {
            return;
        }

        var targetSection = row.Section.DefaultTargetSection;
        if (targetSection is null)
        {
            return;
        }

        var target = _chapterChoiceManagerRows.FirstOrDefault(item =>
            item.Option is null && item.Section.Section == targetSection.Value);
        if (target is null)
        {
            return;
        }

        ChapterChoiceManagerTree.SelectedItem = target;
        ChapterChoiceManagerTree.ScrollIntoView(target);
    }

    private void PopulateChapterChoiceManagerTargets()
    {
        ChapterChoiceManagerTargetComboBox.Items.Clear();
        ChapterChoiceManagerTargetComboBox.Items.Add(new StoryChoiceManagerTargetItem(string.Empty, null, "进入共通线"));
        if (_chapterChoiceManagerSession is null)
        {
            return;
        }
        foreach (var section in _chapterChoiceManagerSession.Flow.Sections)
        {
            ChapterChoiceManagerTargetComboBox.Items.Add(new StoryChoiceManagerTargetItem(
                section.FirstRowId,
                section.Section,
                $"{StoryChoiceManagerService.GetSectionDisplayName(_chapterChoiceManagerSession.Flow, section)}"
                + $" · {ShortenText(section.FirstSentencePreview, 20)}"));
        }
    }

    /// <summary>下拉里只留一小截台词 —— 整句铺进去会撑爆下拉宽度，也看不出区别。</summary>
    private static string ShortenText(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "…";

    private void SelectChapterChoiceManagerTarget(int? section)
    {
        ChapterChoiceManagerTargetComboBox.SelectedItem = ChapterChoiceManagerTargetComboBox.Items
            .OfType<StoryChoiceManagerTargetItem>()
            .FirstOrDefault(item => item.Section == section) ?? ChapterChoiceManagerTargetComboBox.Items[0];
    }

    private void ApplyChapterChoiceManagerOptionEdit()
    {
        if (_isUpdatingChapterChoiceManager || _chapterChoiceManagerSession is null ||
            ChapterChoiceManagerTree.SelectedItem is not ChapterChoiceManagerRow { Option: { } flowOption } row)
        {
            return;
        }

        var targetId = (ChapterChoiceManagerTargetComboBox.SelectedItem as StoryChoiceManagerTargetItem)?.FirstRowId
            ?? string.Empty;
        _storyChoiceManagerService.UpdateOption(
            _chapterChoiceManagerSession,
            flowOption.ChoiceFunction,
            flowOption.OptionIndex,
            ChapterChoiceManagerOptionTextBox.Text,
            targetId);

        // 就地改这一行：重建列表会让输入框失焦，打字打到一半光标就跳了。
        var updated = FindChapterChoiceManagerOption(
            _chapterChoiceManagerSession, flowOption.ChoiceFunction, flowOption.OptionIndex);
        row.Title = string.IsNullOrWhiteSpace(ChapterChoiceManagerOptionTextBox.Text)
            ? "（没写文字）"
            : ChapterChoiceManagerOptionTextBox.Text;
        row.Subtitle = $"→ {StoryChoiceManagerService.GetOptionTargetDisplayName(
            _chapterChoiceManagerSession.Flow, updated ?? flowOption)}";

        RefreshChapterChoiceManagerIssues();
        UpdateChapterChoiceManagerOptionRouteTexts(row.Section, updated ?? flowOption);
    }

    private static StoryBranchFlowOption? FindChapterChoiceManagerOption(
        StoryChoiceManagerSession session,
        string choiceFunction,
        int optionIndex)
        => session.Flow.Sections
            .SelectMany(section => section.Options)
            .FirstOrDefault(option => string.Equals(option.ChoiceFunction, choiceFunction, StringComparison.OrdinalIgnoreCase)
                                      && option.OptionIndex == optionIndex);

    private void RefreshChapterChoiceManagerIssues()
    {
        if (_chapterChoiceManagerSession is null)
        {
            ChapterChoiceManagerIssueText.Text = string.Empty;
            ChapterChoiceManagerIssueText.Visibility = Visibility.Collapsed;
            return;
        }
        var issues = _storyChoiceManagerService.Validate(_chapterChoiceManagerSession);
        ChapterChoiceManagerIssueText.Text = issues.Count == 0 ? string.Empty : "⚠ " + string.Join(" · ", issues);
        ChapterChoiceManagerIssueText.Visibility = issues.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ChapterChoiceManagerSaveButton.IsEnabled = issues.Count == 0;
    }

    private void ChapterChoiceManagerSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => RefreshChapterChoiceManagerTree();

    private void ChapterChoiceManagerOptionTextBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyChapterChoiceManagerOptionEdit();

    private void ChapterChoiceManagerTargetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyChapterChoiceManagerOptionEdit();

    /// <summary>点代号复制。代号要贴到剧情函数里用，手抄容易错。</summary>
    private void ChapterChoiceManagerCodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (ChapterChoiceManagerTree.SelectedItem is not ChapterChoiceManagerRow { Option: { } option })
        {
            return;
        }

        var code = StoryChoiceManagerService.GetOptionFunctionName(option.ChoiceFunction, option.OptionIndex);
        CopyTextToClipboard(code, flush: true);
        ShowFloatingTip(InfoBarSeverity.Success, "代号已复制", code);
    }

    /// <summary>复制"选择组"代号：改跳转规则或排查同步时要拿它去对。</summary>
    private void ChapterChoiceManagerGroupButton_Click(object sender, RoutedEventArgs e)
    {
        if (ChapterChoiceManagerTree.SelectedItem is not ChapterChoiceManagerRow { Option: { } option })
        {
            return;
        }

        CopyTextToClipboard(option.ChoiceFunction, flush: true);
        ShowFloatingTip(InfoBarSeverity.Success, "选择组已复制", option.ChoiceFunction);
    }

    /// <summary>把树滚到"这一节会走到的那个小节"，省得在一长串名字里找。</summary>
    private void ChapterChoiceManagerLocateButton_Click(object sender, RoutedEventArgs e)
    {
        if (ChapterChoiceManagerTree.SelectedItem is not ChapterChoiceManagerRow row)
        {
            return;
        }

        var targetSection = row.Option?.ExplicitTargetSection ?? row.Section.DefaultTargetSection;
        if (targetSection is null)
        {
            return;
        }

        var target = _chapterChoiceManagerRows.FirstOrDefault(item =>
            item.Option is null && item.Section.Section == targetSection.Value);
        if (target is null)
        {
            return;
        }

        ChapterChoiceManagerTree.SelectedItem = target;
        ChapterChoiceManagerTree.ScrollIntoView(target);
    }

    // ChapterChoiceManagerCustomToggle_Toggled 已删除（2026-10-15）：
    // 「同步方式」那个开关和「自定义跳转逻辑」是同一个标记的两个入口，一起封存了 ——
    // 现在界面上没有任何地方能改这个标记。
    // 标记本身、以及 StoryChoiceManagerService.SetCustomSection 这个服务层操作都留着
    //（Test-StoryChoiceManager 还在直接调它验证存盘），解封时只需要重新摆一个入口。
    // 只读的地方照旧：详情面板仍会显示「接着走：保留 Unreal 手工设置」。
    // 详见 Docs/2026-10-15-小节自定义跳转逻辑-封存说明.md。

    private void ChapterChoiceManagerSaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterChoiceManagerSession is null)
        {
            return;
        }
        try
        {
            _storyChoiceManagerService.Save(_chapterChoiceManagerSession);
            var chapterName = _chapterChoiceManagerSession.Chapter.Name;
            HideChapterChoiceManager();
            if (_currentProject is not null) { LoadChapters(_currentProject); }
            ShowFloatingTip(InfoBarSeverity.Success, "选项与分支已保存", chapterName);
        }
        catch (Exception ex)
        {
            ChapterChoiceManagerIssueText.Text = "⚠ " + ex.Message;
            ChapterChoiceManagerIssueText.Visibility = Visibility.Visible;
            AppendLog(LogKind.Error, "保存章节选项与分支失败。", ex);
        }
    }

    private void ChapterChoiceManagerCancelButton_Click(object sender, RoutedEventArgs e) => HideChapterChoiceManager();
    private void ChapterChoiceManagerHost_RightTapped(object sender, RightTappedRoutedEventArgs e) { e.Handled = true; HideChapterChoiceManager(); }
    private void ChapterChoiceManagerCard_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;
    private void ChapterChoiceManagerHost_Tapped(object sender, TappedRoutedEventArgs e) { if (ReferenceEquals(e.OriginalSource, ChapterChoiceManagerHost)) HideChapterChoiceManager(); }

    private void ChapterChoiceManagerHost_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { HideChapterChoiceManager(); e.Handled = true; }
        else if (e.Key == VirtualKey.Enter && FocusManager.GetFocusedElement(ChapterChoiceManagerHost.XamlRoot) is not ComboBox)
        { ChapterChoiceManagerSaveButton_Click(sender, e); e.Handled = true; }
    }

    private void HideChapterChoiceManager()
    {
        ChapterChoiceManagerHost.Visibility = Visibility.Collapsed;
        _chapterChoiceManagerSession = null;
        _chapterChoiceManagerRows.Clear();
        _chapterChoiceManagerSelection = string.Empty;
    }

    private string GetChapterChoiceManagerTargetPreview(int? section) => section is null || _chapterChoiceManagerSession is null
        ? string.Empty
        : _chapterChoiceManagerSession.Flow.Sections.FirstOrDefault(item => item.Section == section)?.FirstSentencePreview ?? string.Empty;

    /// <summary>
    /// 只补一条上面看不到的信息：**实际**会进入的地方与所选去向不同时（比如按分支推断进了共通线）。
    /// 其余（去向、落地首句）在检查器上面已经有了，不再重复一遍。
    /// </summary>
    private void UpdateChapterChoiceManagerOptionRouteTexts(
        StoryBranchSectionFlow source,
        StoryBranchFlowOption option)
    {
        var effective = option.EffectiveTargetSection;
        var explicitTarget = option.ExplicitTargetSection;
        var differs = effective is not null && effective != explicitTarget;

        ChapterChoiceManagerEffectiveHint.Text = differs
            ? $"实际会进入：{GetChapterChoiceManagerStructureWithSection(effective!.Value)}（按分支推断）"
            : string.Empty;
        ChapterChoiceManagerEffectiveHint.Visibility = differs ? Visibility.Visible : Visibility.Collapsed;

        var preview = GetChapterChoiceManagerTargetPreview(effective);
        ChapterChoiceManagerTargetPreview.Text = string.IsNullOrWhiteSpace(preview)
            ? string.Empty
            : $"落地第一句：{preview}";
    }

    private string GetChapterChoiceManagerStructureWithSection(int section)
    {
        var target = _chapterChoiceManagerSession?.Flow.Sections.FirstOrDefault(item => item.Section == section);
        return target is null
            ? StorySectionDisplay.FormatName(section)
            : $"{StoryChoiceManagerService.GetSectionDisplayName(_chapterChoiceManagerSession!.Flow, target)}（{StorySectionDisplay.FormatName(section)}）";
    }

    private static string GetChapterChoiceManagerStructureSummary(StoryBranchSectionFlow flow) => flow.Kind switch
    {
        StoryBranchSectionKind.Choice => $"{flow.Options.Count} 个选项",
        StoryBranchSectionKind.Branch => "选项之后的一段",
        StoryBranchSectionKind.Common => "各分支汇合处",
        StoryBranchSectionKind.Custom => "保留手工跳转",
        StoryBranchSectionKind.Terminal => "本章结束",
        _ => "普通剧情"
    };
}
