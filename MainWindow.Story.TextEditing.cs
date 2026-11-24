using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>上一次弹窗里用过的候选（只用于给弹窗做默认列表，不参与焦点逻辑）。</summary>
    private List<StorySpeakerNameSuggestion> _storySpeakerNameSuggestions = [];

    private bool SaveCurrentStoryRow()
    {
        var hotPath = System.Diagnostics.Stopwatch.StartNew();
        // ⚠️ **备注和剧情行一起存。**
        //
        // 剧情行有 12 个地方会存（换句、换章、删行、导出、退出……），
        // 备注如果只在其中几个地方跟一下，剩下那些地方就是"打完字丢了"。
        // 挂在**这一个入口**上，12 个位置一次覆盖 —— 也正是用户说的
        // 「把这个备注和剧情文本做成同一种」。
        //
        // 放在最前面：后面几个 early-return（没脏、正在载入……）只说明**剧情行**
        // 没事，不代表备注没事 —— 备注可以是唯一脏的那个。
        SaveStoryTodosIfDirty();

        if (_isLoadingStoryRow || _currentStoryDocumentPath is null || _storyRows.Count == 0)
        {
            return false;
        }

        if (!_isStoryRowDirty)
        {
            return false;
        }

        var row = _storyRows[_currentStoryRowIndex];
        var changed = false;
        var speakerChanged = false;
        var speakerName = NormalizeStoryCharacterNameForCsv(_storyEditorViewModel.SpeakerText);
        if (!string.Equals(row.Get("TalkChar"), speakerName, StringComparison.Ordinal))
        {
            row.Set("TalkChar", speakerName);
            changed = true;
            speakerChanged = true;
        }

        if (!string.Equals(row.Get("Tesxt"), _storyEditorViewModel.StoryText, StringComparison.Ordinal))
        {
            row.Set("Tesxt", _storyEditorViewModel.StoryText);
            changed = true;
        }

        // 掉队的立绘分层会被顺手清掉 —— 那会改到 Chara 位，所以它也算"要重刷预览"的改动。
        var layersChanged = NormalizeStoryDetachedCharacterLayers(row);
        changed |= layersChanged;
        if (changed)
        {
            // 改动了某一句 → "到每句为止的前缀状态"表作废（下一次需要时整表重建）。
            // 这个函数是**所有编辑**的落点，而换句不经过它 ——
            // 所以缓存只在"真的改了东西"时失效，连点几百次换句也只建过一次表。
            InvalidateStoryPersistentStateCache();
            QueueCurrentStoryDocumentSave();
            SaveCurrentChapterProgress();
            // ⚠️ **只改台词就不刷预览。**
            // 预览只由背景 / 立绘 / 说话人决定，和 Tesxt 无关；而这里原来是无条件刷，
            // 于是每打一个字（debounce 一拍）都要把整条预览链走一遍：工具栏（目录枚举 +
            // 函数目录解析）、6 个立绘位的 key 比对、预加载排程 —— 全是白活。
            // 说话人换了要刷（说话人立绘吃 TalkChar）；分层被清掉也要刷（Chara 位变了）。
            if (speakerChanged || layersChanged)
            {
                _ = RefreshStoryPreviewAsync();
            }
        }

        _isStoryRowDirty = false;
        LogStoryHotPath("保存当前句", hotPath);
        return changed;
    }

    private void ScheduleStoryRowSave()
    {
        if (_isLoadingStoryRow || _isStoryDebugModeEnabled || _storyEditSaveTimer is null)
        {
            return;
        }

        _isStoryRowDirty = true;
        _storyEditSaveTimer.Stop();
        _storyEditSaveTimer.Start();
    }

    private void StoryEditSaveTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        SaveCurrentStoryRow();
        // 备注走**同一个** debounce 计时器。
        // 单独给备注起一个的话，两套计时器迟早会打架（一个刚写完另一个又读旧值）。
        SaveStoryTodosIfDirty();
    }

    private List<StorySpeakerNameSuggestion> BuildStorySpeakerNameSuggestions()
    {
        return _storyRows
            .Select((row, index) => new
            {
                RawValue = row.Get("TalkChar").Trim(),
                Index = index
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.RawValue))
            .Select(item =>
            {
                var character = ResolveStoryCharacter(item.RawValue);
                return new
                {
                    Value = character?.Code ?? item.RawValue,
                    DisplayName = character?.Name ?? item.RawValue,
                    SecondaryText = character?.Code ?? "nullptr",
                    item.Index
                };
            })
            .GroupBy(item => item.Value, StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                Item = group.First(),
                UsageCount = group.Count(),
                FirstIndex = group.Min(item => item.Index)
            })
            .OrderByDescending(item => item.UsageCount)
            .ThenBy(item => item.FirstIndex)
            .Select(item => new StorySpeakerNameSuggestion(
                item.Item.Value,
                item.Item.DisplayName,
                item.Item.SecondaryText,
                item.UsageCount))
            .ToList();
    }

    /// <summary>把当前说话人刷到按钮上（留空 = 旁白）。</summary>
    private void UpdateStorySpeakerButton()
    {
        if (StorySpeakerButton is null)
        {
            return;
        }

        var name = _storyEditorViewModel.SpeakerText?.Trim() ?? string.Empty;
        StorySpeakerButton.Label = "说话人";
        StorySpeakerButton.Value = string.IsNullOrEmpty(name) ? "（旁白）" : name;
        StorySpeakerButton.IsReadOnly = _isStoryDebugModeEnabled;
    }

    /// <summary>
    /// 点开说话人弹窗：上面输入、下面候选。
    ///
    /// 【交互口径（用户 2026-11-24）】
    /// - **点一下候选 = 直接用它**，弹窗立刻关 —— 以前是"点候选→填进输入框→列表被筛成一条→
    ///   再点一次选中→再点应用"，同一个角色要点四下，纯属自找。
    /// - **只有输入框里手写的名字才需要「应用」**：那是"这个角色素材库里没有 / 想临时写一个"的情况。
    /// - 键盘：方向键挪到某个角色后按回车，等价于点一下。
    ///
    /// 换掉原来的 AutoSuggestBox 是因为它在"程序性聚焦"时会把下拉弹出来 ——
    /// 连点「下一句」时候选列表自己蹦出来，还会卡一下（见旧代码里的长注释）。
    /// </summary>
    private async void StorySpeakerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStoryDebugModeEnabled)
        {
            return;
        }

        _storySpeakerNameSuggestions = BuildStorySpeakerNameSuggestions();

        var input = new TextBox
        {
            PlaceholderText = "输入说话人名字（留空 = 旁白）",
            Text = _storyEditorViewModel.SpeakerText ?? string.Empty
        };

        var list = new ListView
        {
            MaxHeight = 260,
            SelectionMode = ListViewSelectionMode.Single,
            // 点一下就走 ItemClick（直接应用），不是"先选中、再点按钮"。
            IsItemClickEnabled = true,
            ItemsSource = _storySpeakerNameSuggestions,
            ItemTemplate = Application.Current.Resources["StorySpeakerSuggestionTemplate"] as DataTemplate
        };

        var hint = new TextBlock
        {
            Text = "点一下角色直接使用；要写自定义名字就在上面输入，再点「应用」。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
        };

        void ApplyFilter()
        {
            var query = input.Text.Trim();
            list.ItemsSource = string.IsNullOrWhiteSpace(query)
                ? _storySpeakerNameSuggestions
                : _storySpeakerNameSuggestions
                    .Where(item => item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                                   || item.Value.Contains(query, StringComparison.OrdinalIgnoreCase)
                                   || item.SecondaryText.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .ToList();
        }

        // 只做"输入即筛选"：不再有下拉展开时机的问题 —— 列表始终在弹窗里。
        input.TextChanged += (_, _) => ApplyFilter();

        ContentDialog? speakerDialog = null;
        string? clickedName = null;

        void CommitFromList(StorySpeakerNameSuggestion suggestion)
        {
            clickedName = suggestion.DisplayName;
            speakerDialog?.Hide();
        }

        list.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is StorySpeakerNameSuggestion suggestion)
            {
                CommitFromList(suggestion);
            }
        };
        // 键盘回车和点一下等价。ListView 自己会处理回车，所以要 handledEventsToo。
        list.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler((_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Enter &&
                    list.SelectedItem is StorySpeakerNameSuggestion suggestion)
                {
                    CommitFromList(suggestion);
                    args.Handled = true;
                }
            }),
            handledEventsToo: true);

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(input);
        content.Children.Add(hint);
        content.Children.Add(list);

        var result = await ToolboxDialog.ShowWithResultAsync(
            RootGrid.XamlRoot,
            "选择说话人",
            content,
            "应用",
            "取消",
            dialog => speakerDialog = dialog);

        // 点了候选：用它。否则只有按了「应用」才用手写的名字（取消 / 关掉都不改）。
        var chosen = clickedName;
        if (chosen is null)
        {
            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            chosen = input.Text.Trim();
        }

        ApplyStorySpeakerSelection(chosen);
    }

    /// <summary>把说话人写进当前句：撤销 → 视图 → 自动保存 → 按钮显示，一处统一。</summary>
    private void ApplyStorySpeakerSelection(string chosen)
    {
        var trimmed = chosen.Trim();
        if (string.Equals(trimmed, _storyEditorViewModel.SpeakerText?.Trim(), StringComparison.Ordinal))
        {
            return;
        }

        CaptureStoryRowUndoState("编辑当前说话人");
        _storyEditorViewModel.SpeakerText = trimmed;
        ScheduleStoryRowSave();
        UpdateStorySpeakerButton();
    }


    private string GetStorySpeakerDisplayName(string characterValue)
    {
        var trimmed = characterValue.Trim();
        var character = ResolveStoryCharacter(trimmed);
        return string.IsNullOrWhiteSpace(character?.Name) ? trimmed : character.Name;
    }

    /// <summary>
    /// 说话人弹窗里的一条候选：值是写进 TalkChar 的代号，显示名优先用角色的中文名。
    /// <c>UsageCount</c> 是本章用了几次（列表按它排序：常用的排前面）。
    /// </summary>
    private sealed record StorySpeakerNameSuggestion(
        string Value,
        string DisplayName,
        string SecondaryText,
        int? UsageCount);

    private void StoryTextTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ScheduleStoryRowSave();
    }

    private void StoryTextEditor_GotFocus(object sender, RoutedEventArgs e)
    {
        if (!_isStoryRowDirty)
        {
            _storyTextEditUndoCaptured = false;
        }
    }

    private void StoryTextEditor_BeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        if (_isLoadingStoryRow || _isStoryDebugModeEnabled || _storyTextEditUndoCaptured)
        {
            return;
        }

        CaptureStoryRowUndoState("编辑当前句文本");
        _storyTextEditUndoCaptured = true;
    }

    private void StoryTextEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        SaveCurrentStoryRow();
        _storyTextEditUndoCaptured = false;
    }
}
