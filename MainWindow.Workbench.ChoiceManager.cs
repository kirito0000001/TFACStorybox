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

            // 一节里有多组选项时，行首标出组号 —— 否则两组都从 A 开始，分不清是谁的选项。
            var multipleGroups = flow.Options
                .Select(item => item.ChoiceFunction)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() > 1;
            foreach (var option in options)
            {
                var optionText = string.IsNullOrWhiteSpace(option.Text) ? "（没写文字）" : option.Text;
                _chapterChoiceManagerRows.Add(new ChapterChoiceManagerRow
                {
                    Section = flow,
                    Option = option,
                    Key = option.OptionKey,
                    Title = multipleGroups
                        ? $"[选项组{StoryChoiceManagerService.GetChoiceNumber(option.ChoiceFunction)}] {optionText}"
                        : optionText,
                    Subtitle = $"→ {StoryChoiceManagerService.GetOptionTargetDisplayName(_chapterChoiceManagerSession.Flow, option)}",
                    AccentBrush = ChapterChoiceManagerPalette.Brush(
                        accentByOption.TryGetValue($"{option.ChoiceFunction}#{option.OptionIndex}", out var accentIndex)
                            ? accentIndex
                            : 0),
                    AccentVisibility = Visibility.Visible
                });
            }
        }

        // 找不到触发行的选项组：正文里已经没有哪一句写着它们的 Choice 函数了
        //（删小节 / 删行把触发行一起带走最常见）。以前它们只出现在底部那行警告里，
        // 树上完全看不到 —— 用户既改不了也删不掉，只能去翻 JSON（2026-12-08 用户报的）。
        // 这里按组挂在树末尾，标题直说"未找到触发行"。
        foreach (var orphanGroup in _chapterChoiceManagerSession.Flow.OrphanOptions
                     .GroupBy(option => option.ChoiceFunction, StringComparer.OrdinalIgnoreCase))
        {
            var orphanList = orphanGroup.ToList();
            // 用一个 Section = 0 的合成节承载：模板照常渲染（节一行 + 选项缩进），
            // 右栏在 ShowChapterChoiceManagerSectionDetail 里按 Section == 0 走专门文案。
            var orphanFlow = new StoryBranchSectionFlow(
                0,
                string.Empty,
                string.Empty,
                StoryBranchSectionKind.Choice,
                null,
                orphanList);
            _chapterChoiceManagerRows.Add(new ChapterChoiceManagerRow
            {
                Section = orphanFlow,
                Title = $"未找到触发行 · {orphanGroup.Key}",
                Subtitle = $"{orphanList.Count} 个选项，正文里没有任何一句触发这组",
                AccentBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                AccentVisibility = Visibility.Collapsed
            });

            foreach (var orphan in orphanList)
            {
                _chapterChoiceManagerRows.Add(new ChapterChoiceManagerRow
                {
                    Section = orphanFlow,
                    Option = orphan,
                    Key = orphan.OptionKey,
                    Title = string.IsNullOrWhiteSpace(orphan.Text) ? "（没写文字）" : orphan.Text,
                    Subtitle = "→ 无去向（没有触发行就没有分支）",
                    AccentBrush = ChapterChoiceManagerPalette.Brush(nextAccent++),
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
    /// 右栏三套视图：选项 / 选项组 / 分支小节。
    /// 之前是一套模板硬套三种，于是选了小节还会看到被禁用的"选项文字"输入框。
    /// 共同点：都要给出"这段在说什么"的上文，否则只看选项文字根本判断不了它在选什么。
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
                ChapterChoiceManagerContextTitle.Text = "上文";
                RenderChapterChoiceManagerContext();
                ChapterChoiceManagerCodeButton.Visibility = Visibility.Collapsed;
                ChapterChoiceManagerGroupButton.Visibility = Visibility.Collapsed;
                ChapterChoiceManagerOptionEditor.Visibility = Visibility.Collapsed;
                ChapterChoiceManagerLocateInEditorButton.Visibility = Visibility.Collapsed;
                return;
            }

            ChapterChoiceManagerLocateInEditorButton.Visibility = Visibility.Visible;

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
        // 这里要的是小节名。row.Title 在选项行上存的是**选项文字**，
        // 直接拼会变成「在『同意』里」（2026-11-10 修）。
        var sectionName = _chapterChoiceManagerSession is { } session
            ? StoryChoiceManagerService.GetSectionDisplayName(session.Flow, row.Section)
            : StorySectionDisplay.FormatName(row.Section.Section);
        ChapterChoiceManagerSummaryLine.Text = $"在 「{sectionName}」 里";

        ChapterChoiceManagerCodeButton.Visibility = Visibility.Visible;
        ChapterChoiceManagerCodeButton.Label = "代号";
        ChapterChoiceManagerCodeButton.Value =
            StoryChoiceManagerService.GetOptionFunctionName(option.ChoiceFunction, option.OptionIndex);
        ChapterChoiceManagerCodeButton.IsReadOnly = false;

        ChapterChoiceManagerGroupButton.Visibility = Visibility.Visible;
        ChapterChoiceManagerGroupButton.Label = "选择组";
        ChapterChoiceManagerGroupButton.Value = option.ChoiceFunction;
        ChapterChoiceManagerGroupButton.IsReadOnly = false;

        // 选项是在"本节的最后两句"之后弹出来的 —— 这两句决定玩家此刻在选什么。
        ChapterChoiceManagerContextTitle.Text = "选项出现在这两句之后";
        var tail = GetChapterChoiceManagerTailLines(row.Section.Section);
        // 标题已经说了"这两句"，正文再加一个标签是重复。
        RenderChapterChoiceManagerContext(
            new ChapterChoiceManagerContextBlock(null,
                tail.Count == 0 ? "（这一节没有台词）" : string.Join(Environment.NewLine, tail)));

        ChapterChoiceManagerOptionEditor.Visibility = Visibility.Visible;
        ChapterChoiceManagerOptionTextBox.Text = option.Text;
        SelectChapterChoiceManagerTarget(option.ExplicitTargetSection);
        // 显式去向和「按分支推断的实际去向」都应该能定位；
        // 只认 ExplicitTargetSection 会让右栏明明写着"实际会进入"却点不动。
        ChapterChoiceManagerLocateButton.IsEnabled =
            option.ExplicitTargetSection is not null || option.EffectiveTargetSection is not null;
        UpdateChapterChoiceManagerOptionRouteTexts(row.Section, option);

        UpdateChapterChoiceManagerLocateInEditorButton(row);
    }

    private void ShowChapterChoiceManagerSectionDetail(ChapterChoiceManagerRow row)
    {
        var flow = row.Section;

        // Section = 0 是"未找到触发行"的合成分组 —— 它不对应任何真实小节，
        // 所以不能走下面那套"本节 N 行台词 / 上文 / 下文"（查小节 0 只会得到空）。
        if (flow.Section == 0)
        {
            ChapterChoiceManagerDetailTitle.Text = row.Title;
            ChapterChoiceManagerSummaryLine.Text =
                $"{flow.Options.Count} 个选项 · 正文里没有任何一句触发这组";
            ChapterChoiceManagerCodeButton.Visibility = Visibility.Collapsed;
            ChapterChoiceManagerGroupButton.Visibility = Visibility.Visible;
            ChapterChoiceManagerGroupButton.Label = "选择组";
            ChapterChoiceManagerGroupButton.Value = flow.Options.FirstOrDefault()?.ChoiceFunction ?? string.Empty;
            ChapterChoiceManagerGroupButton.IsReadOnly = false;
            ChapterChoiceManagerContextTitle.Text = "怎么修";
            ChapterChoiceManagerOptionEditor.Visibility = Visibility.Collapsed;
            // 没有触发行就没有可以定位的地方。
            ChapterChoiceManagerLocateInEditorButton.Visibility = Visibility.Collapsed;
            RenderChapterChoiceManagerContext(
                new ChapterChoiceManagerContextBlock(
                    "原因",
                    "正文里已经没有哪一句写着这组选项的 Choice 函数了 —— 多半是删小节 / 删行时，把唯一触发它的那一句一起删掉了。"),
                new ChapterChoiceManagerContextBlock(
                    "修法",
                    "在剧情编辑器里找一句合适的位置，用「添加函数」重新选这组选项；如果这组本来就不需要了，把它从函数列里彻底清掉，这里会自动消失。"));
            return;
        }

        var dialogueCount = GetChapterChoiceManagerDialogueLines(flow.Section).Count;

        ChapterChoiceManagerDetailTitle.Text = row.Title;
        ChapterChoiceManagerSummaryLine.Text = flow.Options.Count > 0
            ? $"{flow.Options.Count} 个选项 · 本节 {dialogueCount} 行台词"
            : $"本节 {dialogueCount} 行台词";

        // 选项组有"选择组"代号可复制（几个选项共用）；分支小节没有自己的代号。
        var choiceFunction = flow.Options.FirstOrDefault()?.ChoiceFunction;
        ChapterChoiceManagerCodeButton.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(choiceFunction))
        {
            ChapterChoiceManagerGroupButton.Visibility = Visibility.Visible;
            ChapterChoiceManagerGroupButton.Label = "选择组";
            ChapterChoiceManagerGroupButton.Value = choiceFunction;
            ChapterChoiceManagerGroupButton.IsReadOnly = false;
        }
        else
        {
            ChapterChoiceManagerGroupButton.Visibility = Visibility.Collapsed;
        }

        if (flow.Options.Count > 0)
        {
            // 选项组：选项是在**自己这一节**的最后两句之后弹出的，所以"开头"也取本节。
            // （之前取"上一节"，显示的是完全不相干的另一段，2026-11-10 用户报的。）
            ChapterChoiceManagerContextTitle.Text = "上文";
            RenderChapterChoiceManagerContext(BuildChapterChoiceManagerSectionContextBlocks(flow.Section, "本节开头"));
        }
        else
        {
            // 分支：上文在左侧树里就能看到（行上写着本节首句），这里只报"接下来去哪"。
            ChapterChoiceManagerContextTitle.Text = "下文";
            RenderChapterChoiceManagerContext(BuildChapterChoiceManagerNextSectionBlocks(flow));
        }

        ChapterChoiceManagerOptionEditor.Visibility = Visibility.Collapsed;
        UpdateChapterChoiceManagerLocateInEditorButton(row);
    }

    /// <summary>上文的一段：可选的标签 + 正文。</summary>
    private sealed record ChapterChoiceManagerContextBlock(string? Label, string Text);

    private void RenderChapterChoiceManagerContext(params ChapterChoiceManagerContextBlock[] blocks)
    {
        ChapterChoiceManagerContextBody.Children.Clear();
        if (blocks.Length == 0)
        {
            return;
        }

        var success = Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush;
        var muted = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush;

        foreach (var block in blocks)
        {
            if (!string.IsNullOrWhiteSpace(block.Label))
            {
                ChapterChoiceManagerContextBody.Children.Add(new TextBlock
                {
                    Text = block.Label,
                    // 标签比正文粗一号：这两句的"身份"（开头 / 选项前）比内容更需要先被看到。
                    FontSize = 15,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = muted,
                    Margin = new Thickness(0, block == blocks[0] ? 0 : 8, 0, 0)
                });
            }

            ChapterChoiceManagerContextBody.Children.Add(new TextBlock
            {
                Text = block.Text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                LineHeight = 24,
                Foreground = success
            });
        }
    }

    /// <summary>分支的"下文"：去哪个小节，以及那个小节的第一句台词。</summary>
    private ChapterChoiceManagerContextBlock[] BuildChapterChoiceManagerNextSectionBlocks(StoryBranchSectionFlow flow)
    {
        var target = flow.DefaultTargetSection;
        if (target is null)
        {
            return [new ChapterChoiceManagerContextBlock(
                null,
                flow.Kind == StoryBranchSectionKind.Custom ? "保留 Unreal 手工设置" : "本章结束，没有下文")];
        }

        var targetFlow = _chapterChoiceManagerSession?.Flow.Sections
            .FirstOrDefault(item => item.Section == target.Value);
        var targetName = targetFlow is null || _chapterChoiceManagerSession is null
            ? StorySectionDisplay.FormatName(target.Value)
            : StoryChoiceManagerService.GetSectionDisplayName(_chapterChoiceManagerSession.Flow, targetFlow);

        var firstLine = GetChapterChoiceManagerDialogueLines(target.Value).FirstOrDefault();
        return [new ChapterChoiceManagerContextBlock(
            targetName,
            string.IsNullOrWhiteSpace(firstLine) ? "（这一段没有台词）" : firstLine)];
    }

    /// <summary>
    /// 一组上文：开头一句 + 最后两句（中间用「……」表示省略）。
    /// <paramref name="firstLabel"/> 区分"本节开头"与"上一小节开头"。
    /// </summary>
    private ChapterChoiceManagerContextBlock[] BuildChapterChoiceManagerSectionContextBlocks(
        int? section,
        string firstLabel)
    {
        if (section is null)
        {
            return [new ChapterChoiceManagerContextBlock(null, "章节开头，没有上一节")];
        }

        var lines = GetChapterChoiceManagerDialogueLines(section.Value);
        if (lines.Count == 0)
        {
            return [new ChapterChoiceManagerContextBlock(null, "（这一节没有台词）")];
        }

        var tail = GetChapterChoiceManagerTailLines(section.Value);
        var blocks = new List<ChapterChoiceManagerContextBlock>();
        // 只有真的省掉了中间内容才补「开头」。用行数判断而不是 Contains：
        // 首句和末句文字相同（比如两个「……」）时，Contains 会误以为已经包含。
        if (lines.Count > 2)
        {
            blocks.Add(new ChapterChoiceManagerContextBlock(firstLabel, lines[0]));
        }

        blocks.Add(new ChapterChoiceManagerContextBlock(
            "选项前台词",
            tail.Count == 0 ? "（没有台词）" : string.Join(Environment.NewLine, tail)));
        return [.. blocks];
    }

    /// <summary>某一节的最后两句台词。</summary>
    private List<string> GetChapterChoiceManagerTailLines(int section)
    {
        var lines = GetChapterChoiceManagerDialogueLines(section);
        return lines.Skip(Math.Max(0, lines.Count - 2)).ToList();
    }

    /// <summary>某一节里所有非空台词，按行序。</summary>
    private List<string> GetChapterChoiceManagerDialogueLines(int section)
    {
        var lines = new List<string>();
        if (_chapterChoiceManagerSession is null)
        {
            return lines;
        }

        foreach (var row in _chapterChoiceManagerSession.Draft.Rows)
        {
            var name = row.Get("Name");
            if (string.IsNullOrWhiteSpace(name) ||
                !_chapterChoiceManagerSession.Draft.RowSections.TryGetValue(name, out var rowSection) ||
                rowSection != section)
            {
                continue;
            }

            var text = row.Get("Tesxt");
            if (!string.IsNullOrWhiteSpace(text))
            {
                lines.Add(text.Trim());
            }
        }

        return lines;
    }

    /// <summary>
    /// 找出这一行在编辑器里的位置：第几小节、第几句。
    ///
    /// 注意用的是 <see cref="StoryRow.StableId"/>，不是 "Name" ——
    /// Name 是显示用的序号（1、2、3…），而小节记的 FirstRowId 是 StableId。
    /// 两者混用会导致定位永远落在第 1 行（2026-11-10 修）。
    /// </summary>
    private (int RowIndex, int SectionOrder, int LineNumber)? LocateChapterChoiceManagerPosition(
        ChapterChoiceManagerRow row)
    {
        if (_chapterChoiceManagerSession is null)
        {
            return null;
        }

        var document = _chapterChoiceManagerSession.Draft;
        var rowIndex = -1;

        if (row.Option is { } option)
        {
            rowIndex = document.Rows.FindIndex(item =>
                StoryFunctionService.SplitFunctionValues(item.Get("Custom"))
                    .Any(function => string.Equals(function, option.ChoiceFunction, StringComparison.OrdinalIgnoreCase)));
        }
        else if (row.Section.Options.Count > 0)
        {
            // 选项组：定位到**真正写着这组 Choice 函数**的那一句，而不是小节第一句。
            //
            // 选项函数一般挂在小节的**最后一句**（前面是这段剧情，选完才分叉），
            // 跳到小节开头会看到「函数 0 项」，看着像选项丢了（2026-12-12 用户报的）。
            var groupFunctions = row.Section.Options
                .Select(item => item.ChoiceFunction)
                .Where(function => !string.IsNullOrWhiteSpace(function))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (groupFunctions.Count > 0)
            {
                rowIndex = document.Rows.FindIndex(item =>
                    StoryFunctionService.SplitFunctionValues(item.Get("Custom"))
                        .Any(function => groupFunctions.Contains(function)));
            }
        }

        if (rowIndex < 0)
        {
            rowIndex = document.Rows.FindIndex(item =>
                string.Equals(item.StableId, row.Section.FirstRowId, StringComparison.OrdinalIgnoreCase));
        }

        if (rowIndex < 0)
        {
            return null;
        }

        var sectionOrder = _chapterChoiceManagerSession.Flow.Sections
            .FindIndex(item => item.Section == row.Section.Section) + 1;
        if (sectionOrder <= 0)
        {
            sectionOrder = 1;
        }

        var lineNumber = 0;
        for (var index = 0; index <= rowIndex && index < document.Rows.Count; index++)
        {
            var name = document.Rows[index].Get("Name");
            if (document.RowSections.TryGetValue(name, out var rowSection) && rowSection == row.Section.Section)
            {
                lineNumber++;
            }
        }

        return (rowIndex, sectionOrder, Math.Max(1, lineNumber));
    }

    private void UpdateChapterChoiceManagerLocateInEditorButton(ChapterChoiceManagerRow row)
    {
        var position = LocateChapterChoiceManagerPosition(row);
        ChapterChoiceManagerLocateInEditorButton.Label = "编辑器中定位";
        // 小节编号**只能**走 StorySectionDisplay（0 基显示）—— 和左上角下拉、
        // Choice 代号（M5-21-Choice8 里的 21）是同一口径。这里以前用 FindIndex+1 的
        // 内部序号，于是同一个第 22 节，按钮说"第 22 小节"、下拉说"第 21 小节"（2026-12-12 用户报的）。
        ChapterChoiceManagerLocateInEditorButton.Value = position is { } value
            ? $"{StorySectionDisplay.FormatName(row.Section.Section)} · 第 {value.LineNumber} 句"
            : "找不到位置";
        ChapterChoiceManagerLocateInEditorButton.IsReadOnly = position is null;
    }

    /// <summary>关掉面板，跳到编辑器里这一句。</summary>
    private async void ChapterChoiceManagerLocateInEditorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_chapterChoiceManagerSession is null ||
            ChapterChoiceManagerTree.SelectedItem is not ChapterChoiceManagerRow row ||
            LocateChapterChoiceManagerPosition(row) is not { } position)
        {
            return;
        }

        var chapter = _chapterChoiceManagerSession.Chapter;
        HideChapterChoiceManager();
        await ShowStoryEditorPageAsync(chapter);
        _currentStoryRowIndex = Math.Clamp(position.RowIndex, 0, Math.Max(0, _storyRows.Count - 1));
        RebuildStoryPersistentFunctionState(_currentStoryRowIndex);
        LoadStoryRowIntoUi();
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
            // 开头必须是**小节号**（2026-12-13 用户）：原来只写「选项组N / 章节结尾」，
            // 想跳到"第 5 小节"根本认不出来是哪个。现在：第 N 小节 · 用途 · 首句。
            var sectionNumber = StorySectionDisplay.FormatName(section.Section);
            var sectionRole = StoryChoiceManagerService.GetSectionDisplayName(
                _chapterChoiceManagerSession.Flow,
                section);
            var label = string.IsNullOrWhiteSpace(sectionRole)
                ? $"{sectionNumber} · {ShortenText(section.FirstSentencePreview, 20)}"
                : $"{sectionNumber} · {sectionRole} · {ShortenText(section.FirstSentencePreview, 20)}";
            ChapterChoiceManagerTargetComboBox.Items.Add(new StoryChoiceManagerTargetItem(
                section.FirstRowId,
                section.Section,
                label));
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

    /// <summary>
    /// 复制"选择组"代号：改跳转规则或排查同步时要拿它去对。
    ///
    /// 两种选中形态都要能复制：选中选项时取它自己的组；
    /// 选中**选项组**（小节行）时取该组第一个选项的组名 ——
    /// 之前这里只认选项行，于是选项组上点了没反应（2026-11-10 用户报的）。
    /// </summary>
    private void ChapterChoiceManagerGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var code = ChapterChoiceManagerTree.SelectedItem switch
        {
            ChapterChoiceManagerRow { Option: { } option } => option.ChoiceFunction,
            ChapterChoiceManagerRow { Section.Options.Count: > 0 } row => row.Section.Options[0].ChoiceFunction,
            _ => null
        };

        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        CopyTextToClipboard(code, flush: true);
        ShowFloatingTip(InfoBarSeverity.Success, "选择组已复制", code);
    }

    /// <summary>把树滚到"这一节会走到的那个小节"，省得在一长串名字里找。</summary>
    private void ChapterChoiceManagerLocateButton_Click(object sender, RoutedEventArgs e)
    {
        if (ChapterChoiceManagerTree.SelectedItem is not ChapterChoiceManagerRow row)
        {
            return;
        }

        // 选项优先用它自己的显式/推断去向；小节行才退回小节的默认去向。
        var targetSection = row.Option is { } option
            ? option.ExplicitTargetSection ?? option.EffectiveTargetSection
            : row.Section.DefaultTargetSection;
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
