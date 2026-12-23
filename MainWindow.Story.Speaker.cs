using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using GalExcleTools.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>当前说话人弹窗的候选快照；弹窗关闭后即失效，每次打开重新计算。</summary>
    private List<StorySpeakerCandidate> _storySpeakerNameSuggestions = [];

    /// <summary>
    /// 收集本章用过的名字和素材库全部角色，交给
    /// <see cref="StorySpeakerService.BuildCandidates"/> 统一排序、去重并补全候选。
    /// </summary>
    private List<StorySpeakerCandidate> BuildStorySpeakerNameSuggestions()
    {
        // 没有绑定素材库时传 null：认不出角色，候选就只有本章用过的那些原始写法。
        // 显式声明成可空委托 —— 方法组不能直接进条件表达式，这里也别指望编译器猜。
        Func<string, CharacterInfo?>? resolveCharacter = null;
        if (_currentStoryAssetLibrary is not null)
        {
            resolveCharacter = ResolveStoryCharacter;
        }

        return StorySpeakerService.BuildCandidates(
            StorySpeakerService.CollectUsedNames(_storyRows),
            resolveCharacter,
            // 按文件夹顺序给"没用过的角色"，和素材库页里看到的顺序一致。
            GetStoryCharactersByFolderOrder());
    }

    /// <summary>
    /// 把当前说话人刷到按钮上（留空 = 旁白）。
    /// </summary>
    private void UpdateStorySpeakerButton()
    {
        var name = _storyEditorViewModel.SpeakerText?.Trim() ?? string.Empty;
        StorySpeakerButton.Label = "说话人";
        StorySpeakerButton.Value = string.IsNullOrEmpty(name) ? "（旁白）" : name;
        StorySpeakerButton.IsReadOnly = _isStoryDebugModeEnabled;
    }

    /// <summary>打开说话人弹窗：输入筛选，点候选直接应用，手写名字点「应用」。</summary>
    private async void StorySpeakerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStoryDebugModeEnabled)
        {
            return;
        }

        _storySpeakerNameSuggestions = BuildStorySpeakerNameSuggestions();

        var input = new TextBox
        {
            PlaceholderText = "输入以搜索或新建名称",
            // 打开时留空：这里先是搜索框，不是"当前值编辑器"。
            Text = string.Empty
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

        // 列表常驻弹窗，输入即筛选。
        input.TextChanged += (_, _) => ApplyFilter();

        ContentDialog? speakerDialog = null;
        string? clickedName = null;

        // ⚠️ 传的是 candidate.Value（写入值），不是 DisplayName ——
        // 显示名是中文，落盘要代号；虽然 ApplyStorySpeakerSelection 还会再翻一次，
        // 但这里给对了，写"只差写法"的情况才判得准。
        void CommitFromList(StorySpeakerCandidate suggestion)
        {
            clickedName = suggestion.Value;
            speakerDialog?.Hide();
        }

        list.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is StorySpeakerCandidate suggestion)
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
                    list.SelectedItem is StorySpeakerCandidate suggestion)
                {
                    CommitFromList(suggestion);
                    args.Handled = true;
                }
            }),
            handledEventsToo: true);

        // 打开时就停在当前说话人那一行：选中（高亮）+ 滚进可视区。
        // 列表会自己带出这个选中项，用户一眼看到"现在是这句在说话的人"；
        // 想换成别人时方向键也从这个位置接着走。
        var currentValue = _storyEditorViewModel.SpeakerText?.Trim() ?? string.Empty;
        var currentCandidate = string.IsNullOrEmpty(currentValue)
            ? null
            : _storySpeakerNameSuggestions.FirstOrDefault(candidate =>
                string.Equals(candidate.Value, currentValue, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.DisplayName, currentValue, StringComparison.OrdinalIgnoreCase));
        if (currentCandidate is not null)
        {
            list.SelectedItem = currentCandidate;
        }

        var content = new StackPanel
        {
            Spacing = 10
        };
        content.Children.Add(input);
        content.Children.Add(list);

        // 等弹窗显示、ListView 完成测量后再滚动到选中项。
        var result = await ToolboxDialog.ShowWithResultAsync(
            RootGrid.XamlRoot,
            "选择说话人",
            content,
            "应用",
            "取消",
            dialog =>
            {
                speakerDialog = dialog;
                dialog.Opened += (_, _) =>
                {
                    if (currentCandidate is not null)
                    {
                        list.ScrollIntoView(currentCandidate);
                    }
                };
            });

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

    /// <summary>
    /// 把选择的说话人写入当前句。是否替换角色、是否清空图层由
    /// <see cref="StorySpeakerService.CreateWritePlan"/> 统一判断；这里处理撤销、行写入、保存和刷新。
    /// </summary>
    private void ApplyStorySpeakerSelection(string chosen)
    {
        // 没有绑定素材库时认不出角色 —— 传 null，按"认不出来就保留原样"处理（和归一服务一个口径）。
        Func<string, CharacterInfo?>? resolveCharacter = null;
        if (_currentStoryAssetLibrary is not null)
        {
            resolveCharacter = ResolveStoryCharacter;
        }

        // 拿"这一行现在真正的值"做基准，不是 ViewModel 里那份显示名 ——
        // 两者可能差一次归一（中文名 ↔ 代号），用 ViewModel 判会把"没变"误判成"变了"。
        var previousValue = _currentStoryDocumentPath is not null && _storyRows.Count > 0
            ? _storyRows[_currentStoryRowIndex].Get("TalkChar")
            : _storyEditorViewModel.SpeakerText;

        var plan = StorySpeakerService.CreateWritePlan(previousValue, chosen, resolveCharacter);
        if (plan.Intent == StorySpeakerIntent.None)
        {
            // 同一个说话人（只差全角/半角或大小写）：什么都不做，
            // 连撤销快照都不拍 —— 拍进去就是一条"点了一下没变化"的空记录。
            return;
        }

        // 界面上显示的名字：能对上角色就显示中文名，否则原样（和切句 LoadStoryRowIntoUi 同一个口径）。
        // 这里刻意用 Service 算出来的 StorageValue 去反查，而不是用户传来的原始输入 ——
        // 手写「梦凪」和选候选「MengZhi」最后都要显示成同一个中文名。
        var character = resolveCharacter?.Invoke(plan.StorageValue);
        var displayName = character is null || string.IsNullOrWhiteSpace(character.Name)
            ? plan.StorageValue
            : character.Name;

        CaptureStoryRowUndoState(plan.ResetLayerColumns ? "更换当前说话人" : "编辑当前说话人");

        // 图层要清就现在清（还在同一个撤销快照里，一次 Ctrl+Z 能整个撤回）。
        if (plan.ResetLayerColumns && _currentStoryDocumentPath is not null && _storyRows.Count > 0)
        {
            StoryCharacterSlotService.ResetLayerColumns(_storyRows[_currentStoryRowIndex], 0);
        }

        _storyEditorViewModel.SpeakerText = displayName;

        // TalkChar 立即写进行里并主动入队：说话人分区读行内真值，而且直接写入后
        // SaveCurrentStoryRow 已看不到差异，不能只依赖防抖保存。
        if (_currentStoryDocumentPath is not null && _storyRows.Count > 0)
        {
            _storyRows[_currentStoryRowIndex].Set("TalkChar", plan.StorageValue);
            QueueCurrentStoryDocumentSave();
        }

        ScheduleStoryRowSave();
        UpdateStorySpeakerButton();
        UpdateStorySpeakerInspector();

        // 行内已经写入最终值，防抖保存不会再报告 speakerChanged，所以这里主动刷预览。
        _ = RefreshStoryPreviewAsync();
    }


    /// <summary>
    /// 把行里存的 <c>TalkChar</c>（英文代号）翻成界面显示用的名字。
    ///
    /// <para>查不到角色就原样返回（`？`、`店员` 这类自定义名字本来就没有中文名）。
    /// 查询口径走 <see cref="ResolveStoryCharacter"/>，和弹窗、预览、归一完全同一份。</para>
    /// </summary>
    private string GetStorySpeakerDisplayName(string characterValue)
    {
        var trimmed = characterValue.Trim();
        var character = ResolveStoryCharacter(trimmed);
        return string.IsNullOrWhiteSpace(character?.Name) ? trimmed : character.Name;
    }

}
