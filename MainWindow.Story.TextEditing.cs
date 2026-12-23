using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>
    /// 上一次弹窗里用过的候选。
    ///
    /// <para>只用来给<b>同一个弹窗</b>做"输入即筛选"的原始列表 —— 弹窗关掉就没用了。
    /// 每次点开都会重算（<see cref="BuildStorySpeakerNameSuggestions"/>），所以角色改名、
    /// 本章又用了新角色之后，下一次点开就是新的。</para>
    /// </summary>
    private List<StorySpeakerCandidate> _storySpeakerNameSuggestions = [];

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

    /// <summary>
    /// 弹窗的候选列表。
    ///
    /// <para>规则（排序、去重、素材库补全）全在
    /// <see cref="StorySpeakerService.BuildCandidates"/>，这里只负责把"当前项目的数据"
    /// 取出来递进去 —— 这样它才测得了、也才有唯一一份。</para>
    ///
    /// <para><b>2026-12-03 改</b>：以前只扫本章出现过的 <c>TalkChar</c>，素材库里还没出场的
    /// 角色搜不到，只能凭记忆手打名字。现在整份角色表都并进来（没用过的排后面、计数记 0）。</para>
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
    /// 刷新右栏「本句 → 说话人」分区（2026-12-04）。
    ///
    /// <para>显示的是这一位的**整套状态**，不只是名字 —— 用户原话：
    /// 「说话人状态指的是当前角色，服装，表情，滤镜」。所以四行：
    /// 角色 / 服装 / 表情 / 滤镜，和 1~5 号位那五列（含装饰）是同一套数据。</para>
    ///
    /// <para>数据源是**这一行真正存进 CSV 的值**，不是 ViewModel 的编辑态 ——
    /// 分区要回答"这句到底是怎么配的"，而编辑态可能还是没归一的中文名。</para>
    /// </summary>
    private void UpdateStorySpeakerInspector()
    {
        if (_storyEditorViewModel is null)
        {
            return;
        }

        var hasRow = _currentStoryDocumentPath is not null && _storyRows.Count > 0;
        var row = hasRow ? _storyRows[_currentStoryRowIndex] : null;
        var storedValue = row?.Get("TalkChar") ?? _storyEditorViewModel.SpeakerText ?? string.Empty;

        Func<string, CharacterInfo?>? resolveCharacter = null;
        if (_currentStoryAssetLibrary is not null)
        {
            resolveCharacter = ResolveStoryCharacter;
        }

        var display = StorySpeakerService.Describe(
            storedValue,
            resolveCharacter,
            DescribeStoryCharacterBrokenLink);

        // 旁白（TalkChar 为空）时整块分区收起 —— 四行全是「—」，没必要占版面。
        _storyEditorViewModel.HasCurrentSpeaker = !string.IsNullOrWhiteSpace(storedValue);
        _storyEditorViewModel.CurrentSpeakerCountText = display.Badge;
        _storyEditorViewModel.SetCurrentSpeakerItems(
            BuildStorySpeakerInspectorItems(row, storedValue, resolveCharacter, display));
    }

    /// <summary>
    /// 「角色 / 服装 / 表情 / 滤镜」四行。
    ///
    /// <para>值写成「编号 · 名称」那种直观形式（和本句检查器里素材行的口径一致）；
    /// 没配的写「—」，角色为空时整组都写旁白/无角色，免得看起来像"配置丢了"。</para>
    /// </summary>
    private List<StorySpeakerInspectorItem> BuildStorySpeakerInspectorItems(
        StoryRow? row,
        string storedValue,
        Func<string, CharacterInfo?>? resolveCharacter,
        StorySpeakerDisplay display)
    {
        var items = new List<StorySpeakerInspectorItem>
        {
            new("角色", display.Value, display.Tip)
        };

        var character = resolveCharacter?.Invoke(storedValue);

        // 角色为空 = 旁白：后面四列本来就不该有值，直接说清楚，不给"—"让人猜。
        if (character is null)
        {
            var reason = string.IsNullOrWhiteSpace(storedValue)
                ? "旁白没有说话人，所以没有立绘图层。"
                : "这个说话人在素材库里找不到，读不到图层。";
            items.Add(new("服装", "—", reason));
            items.Add(new("表情", "—", reason));
            items.Add(new("滤镜", "—", reason));
            return items;
        }

        // 1~5 号位和这一位共用同一套列名规则（GetLayerColumn(0, prefix) → TalkBody / TalkFace / ...）。
        items.Add(BuildLayerItem(row, character, CharacterLayerKind.Cloth, "服装"));
        items.Add(BuildLayerItem(row, character, CharacterLayerKind.Face, "表情"));
        items.Add(BuildLayerItem(row, character, CharacterLayerKind.Vfx, "滤镜"));
        return items;
    }

    /// <summary>
    /// 单个图层行：读这一列的下标 → 翻成「编号 · 名称」。
    ///
    /// <para>装饰（Adorn）不在这里：用户明确要的是"角色、服装、表情、滤镜"四样。
    /// 而且装饰在剧情里是 1 起（0 = 无装饰），和别的层下标语义不同，
    /// 混进这个小分区只会让人误读。</para>
    /// </summary>
    private StorySpeakerInspectorItem BuildLayerItem(
        StoryRow? row,
        CharacterInfo character,
        CharacterLayerKind layerKind,
        string label)
    {
        var spec = GetStoryCharacterLayerSpec(layerKind);
        var column = StoryCharacterSlotService.GetLayerColumn(0, spec.FieldPrefix);
        var index = row is null ? 0 : ParseInt(row.Get(column));

        // 滤镜**不是角色自己的素材**：它是一张全库共用的滤镜表（VFX00、VFX04_Night…），
        // TalkVfx 存的是那张表的下标。走 GetLayerPaths(character, Vfx) 会去角色目录下找，
        // 那里没有 VFX 文件夹，于是永远判越界、右栏显示「—」——
        // 而立绘标签用的是 ResolveStoryCharacterFilterName（滤镜表），所以那边是对的
        //（2026-12-13 用户报的「说话人的滤镜没正确显示」）。
        if (layerKind == CharacterLayerKind.Vfx)
        {
            var filterName = ResolveStoryCharacterFilterName(index);
            return filterName is null
                ? new StorySpeakerInspectorItem(
                    label,
                    "—",
                    index <= 0 ? "这一句没有设置滤镜。" : $"滤镜索引 {index} 在滤镜表里没有对应项。")
                : new StorySpeakerInspectorItem(label, filterName, filterName);
        }

        // 其余三层用文件名去备注。
        var paths = CharacterLayerAssetService.GetLayerPaths(character, layerKind);
        if (index < 0 || index >= paths.Count)
        {
            var tip = paths.Count == 0
                ? $"{character.Name} 还没有{label}素材。"
                : $"{label}索引 {index} 超出范围（共 {paths.Count} 张）。";
            return new StorySpeakerInspectorItem(label, "—", tip);
        }

        var name = StoryCharacterLayerChoiceFactory.GetDisplayName(spec, paths, index);
        return new StorySpeakerInspectorItem(label, name, paths[index]);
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
    /// 【2026-12-03 改】
    /// - 打开时把**当前说话人**选中并滚到可见处：长章节里不用再自己往下找。
    /// - 候选里包含"素材库里还没出场"的角色（排序和来源见
    ///   <see cref="StorySpeakerService.BuildCandidates"/>）。
    ///
    /// 换掉原来的 AutoSuggestBox 是因为它在"程序性聚焦"时会把下拉弹出来 ——
    /// 连点「下一句」时候选列表自己蹦出来，还会卡一下（见旧代码里的长注释）。
    /// </summary>
    // ── 持续中函数（2026-12-13）────────────────────────────────────────────
    //
    // 「开了就一直生效、直到被关掉」的东西：特效（VFXON→VFXOFF）、道具图（ItemShow→ItemOFF）。
    // 两种都是**前缀状态**，所以从 StoryPersistentStateService 查"到这一句为止还挂着哪些"，
    // 而不是只看本句的 Custom —— 第 5 句开的特效，第 50 句仍然算持续中。

    /// <summary>刷新「持续中函数」检查器；传入本轮已算好的候选 / 函数表时直接复用。</summary>
    /// <param name="itemChoices">当前句检查器刚算好的道具候选；没有时再取一次。</param>
    /// <param name="functions">当前句检查器刚读好的函数表；没有时再读一次。</param>
    private void UpdateStoryPersistingFunctionsInspector(
        IReadOnlyList<StoryAssetChoice>? itemChoices = null,
        IReadOnlyList<FunctionEntry>? functions = null)
    {
        if (_storyEditorViewModel is null)
        {
            return;
        }

        if (_currentStoryDocumentPath is null || _storyRows.Count == 0)
        {
            _storyEditorViewModel.SetCurrentPersistingFunctionItems([]);
            return;
        }

        var items = new List<StoryPersistingFunctionItem>();

        // 道具图：现在显示的是第几张。
        var visibleItem = _storyPersistentState.GetVisibleItemIndex(_storyRows, _currentStoryRowIndex);
        if (visibleItem >= 0)
        {
            var itemName = (itemChoices ?? GetStoryItemChoices())
                .FirstOrDefault(choice => choice.Index == visibleItem)?.Name
                ?? $"道具 #{visibleItem}";
            items.Add(new StoryPersistingFunctionItem(
                "道具图",
                itemName,
                "显示中",
                "点一下在本句加上「关闭道具图显示」——从这一句起不再显示。",
                _storyPersistentState.Semantics.ItemOffValue));
        }

        // 特效：现在还有哪几个开着。
        var vfxFunctions = functions ?? GetStoryFunctions();
        var vfxOn = vfxFunctions.FirstOrDefault(StoryFunctionService.IsVfxOnFunctionTemplate);
        var vfxOff = vfxFunctions.FirstOrDefault(StoryFunctionService.IsVfxOffFunctionTemplate);
        foreach (var code in _storyPersistentState.GetActiveVfxCodes(_storyRows, _currentStoryRowIndex))
        {
            var branch = vfxOn?.Branches
                .FirstOrDefault(item => string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase));
            // 一次性特效（分支上勾掉了「有对应的关闭」）不算持续中：
            // WaterOnce 开了就播完，没有 VFXOFF 可写，列出来只会让人以为还挂着、等着去关
            //（用户 2026-12-13 指出的就是这个）。
            if (branch is { HasClose: false })
            {
                continue;
            }

            var remark = branch?.Remark;
            items.Add(new StoryPersistingFunctionItem(
                "特效",
                string.IsNullOrWhiteSpace(remark) ? code : $"{remark}（{code}）",
                "持续中",
                "点一下在本句加上对应的关闭函数，从这一句起关掉。",
                vfxOff is null ? string.Empty : $"{vfxOff.Indicator.Trim()}_{code}"));
        }

        _storyEditorViewModel.SetCurrentPersistingFunctionItems(
            items.Where(item => !string.IsNullOrWhiteSpace(item.CloseValue)).ToList());
    }

    /// <summary>
    /// 点「持续中函数」里的一行 = 在本句挂上它的关闭函数。
    ///
    /// <para>道具图走 <see cref="ApplyStoryItemToggleExclusion"/>（和手动选「关闭道具图显示」同一条路，
    /// 会把同一句里的「显示道具」摘掉）；特效是普通追加，已经有就不重复加。</para>
    /// </summary>
    private void StoryPersistingFunctionRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: StoryPersistingFunctionItem item } ||
            string.IsNullOrWhiteSpace(item.CloseValue) ||
            !CanEditStoryData() ||
            _currentStoryDocumentPath is null ||
            _storyRows.Count == 0)
        {
            return;
        }

        var row = _storyRows[_currentStoryRowIndex];
        var current = row.Get("Custom").Trim();
        var isItem = string.Equals(item.Kind, "道具图", StringComparison.Ordinal);
        if (!isItem && StoryFunctionService.ContainsExactFunction(current, item.CloseValue))
        {
            ShowStoryStatus(InfoBarSeverity.Informational, "已经关闭", $"本句已经写着 {item.CloseValue}。");
            return;
        }

        var updated = isItem
            ? ApplyStoryItemToggleExclusion(current, item.CloseValue, GetStoryFunctions())
            : string.IsNullOrWhiteSpace(current) ? item.CloseValue : $"{current}/{item.CloseValue}";
        if (string.Equals(updated, current, StringComparison.Ordinal))
        {
            return;
        }

        CaptureStoryUndoState($"关闭{item.Kind}");
        row.Set("Custom", updated);
        QueueCurrentStoryDocumentSave();
        RefreshCurrentStoryFunctionStateAfterEdit();
        ShowStoryStatus(
            InfoBarSeverity.Success,
            $"{item.Kind}已关闭",
            $"{item.Label}：本句加上了 {item.CloseValue}。");
    }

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

        // 只做"输入即筛选"：不再有下拉展开时机的问题 —— 列表始终在弹窗里。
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

        // 滚到选中项必须在**弹窗已经显示之后**做 —— 那时候 ListView 才量过尺寸，
        // 提前调 ScrollIntoView 是空转（容器还没生成）。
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
    /// 把说话人写进当前句：判定 → 撤销 → 视图 → 自动保存 → 按钮显示，一处统一。
    ///
    /// <para><b>为什么"要不要清图层"也得走这里</b>：说话人在数据上只是 <c>TalkChar</c> 一列，
    /// 但换成另一个角色之后，<c>TalkBody / TalkFace / TalkAdorn / TalkVfx</c> 里存的
    /// 还是<b>上一个角色</b>的号 —— 新角色的身体号多半越界（立绘直接不显示），
    /// 表情 / 装饰则会被兼容性检查滤掉，表现就是"换个说话人，立绘少了半截"。
    /// 预览区 Ctrl+←/→ 和右键「角色 → 连续更换」两条路径一直是清的，
    /// 只有这个弹窗不清，于是同一个动作三种结果。</para>
    ///
    /// <para>现在判定只有一份：<see cref="StorySpeakerService.CreateWritePlan"/>。
    /// 它同时回答"写成什么值"和"要不要清图层"，这里照着执行，不再自己判一遍。</para>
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

        // ⚠️ 立刻把 TalkChar 写进行里，**并且自己入队保存**（2026-12-05 修回归）。
        //
        // 「说话人」分区读的是**行里的真值**，不是 ViewModel 的编辑态。
        // 如果不在这里同步落一行，换完说话人分区会停在上一个角色上，
        // 要等到计时器触发 SaveCurrentStoryRow 才更新 —— 观感就是"右栏没反应"。
        //
        // ⚠️⚠️ **写进行里就必须在这里自己入队保存**（用户报的
        // 「设置什么都不会触发保存了，退出再进就变回旁白」）。
        //
        // 原来这后面只调了 ScheduleStoryRowSave()，指望 350ms 后 SaveCurrentStoryRow
        // 发现差异然后 QueueCurrentStoryDocumentSave。但差异**已经被这行吃掉了**：
        // 计时器跑到时 row.Get("TalkChar") 早等于新值，speakerChanged 恒 false；
        // 换说话人又不改台词，changed 也整个是 false → 那个 if (changed) 从不进去
        // → 文档从没入过保存队列。行只活在内存里，读出来一切正常，
        // 一退出章节重新 Load 就回到磁盘上那份旧数据（第 112 句的 TalkChar 直接变空）。
        //
        // 正确关系：**谁改了行的内容，谁负责让文档进保存队列。**
        // 保存队列自己带 900ms debounce（StorySaveCoordinator），这里不必再加一层计时器。
        //
        // ScheduleStoryRowSave 保留：它顺带管着备注（SaveStoryTodosIfDirty）和
        // _isStoryRowDirty 的复位。只是它**不再负责**这次的落盘了。
        if (_currentStoryDocumentPath is not null && _storyRows.Count > 0)
        {
            _storyRows[_currentStoryRowIndex].Set("TalkChar", plan.StorageValue);
            QueueCurrentStoryDocumentSave();
        }

        ScheduleStoryRowSave();
        UpdateStorySpeakerButton();
        UpdateStorySpeakerInspector();

        // 预览在这条路径上自己刷（2026-12-05：「换完说话人立绘不刷新」）。
        // 同样是因为上面把 TalkChar 写进了行里，debounce 那一拍的 speakerChanged
        // 已经是 false，指望它刷预览等于指望不上。
        // 另外两条换角色的路径（预览区 Ctrl+←/→、右键「角色 → 连续更换」）
        // 都是改完直接刷，这条补齐后三条一致。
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
