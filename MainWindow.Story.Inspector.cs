using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    /// <summary>
    /// 刷新右栏「本句 → 说话人」分区：显示当前角色及服装 / 表情 / 滤镜状态。
    /// 数据源是行内存的真实值，不使用可能尚未归一化的 ViewModel 编辑态。
    /// </summary>
    private void UpdateStorySpeakerInspector()
    {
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
    /// 生成「角色 / 服装 / 表情 / 滤镜」四行；没配的显示“—”，旁白时给出原因。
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
    /// 单个图层行：读下标并翻成显示名。装饰层不在这里展示，其下标从 1 起，与其他层语义不同。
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

        // 滤镜来自全库滤镜表，不是角色目录，所以单独按滤镜表解析。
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
        var paths = GetStoryCharacterLayerPaths(character, layerKind);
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

    // 持续中函数指开了直到被关掉的前缀效果：特效（VFXON→VFXOFF）和道具图（ItemShow→ItemOFF）。
    // 它们的状态由 StoryPersistentStateService 统计到当前句为止。

    /// <summary>刷新「持续中函数」检查器；传入本轮已算好的候选 / 函数表时直接复用。</summary>
    private void UpdateStoryPersistingFunctionsInspector(
        IReadOnlyList<StoryAssetChoice> itemChoices,
        IReadOnlyList<FunctionEntry> functions)
    {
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
            var itemName = itemChoices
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
        var vfxOn = functions.FirstOrDefault(StoryFunctionService.IsVfxOnFunctionTemplate);
        var vfxOff = functions.FirstOrDefault(StoryFunctionService.IsVfxOffFunctionTemplate);
        foreach (var code in _storyPersistentState.GetActiveVfxCodes(_storyRows, _currentStoryRowIndex))
        {
            var branch = vfxOn?.Branches
                .FirstOrDefault(item => string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase));
            // 一次性特效没有对应的关闭分支，不算持续中。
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

}
