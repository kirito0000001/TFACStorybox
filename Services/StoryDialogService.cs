using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using GalExcleTools.Views;

namespace GalExcleTools.Services;

internal sealed class StoryDialogService
{
    private readonly IDialogService _dialogService;

    public StoryDialogService(IDialogService dialogService)
    {
        _dialogService = dialogService;
    }

    public async Task<object?> SelectSimpleChoiceAsync(string title, IReadOnlyList<StoryObjectChoice> choices)
    {
        var selected = await _dialogService.SelectAsync(
            StoryDialogContentFactory.CreateStorySimpleChoiceRequest(title, choices));
        return selected?.Value;
    }

    public async Task<object?> SelectPreviewChoiceAsync(string title, IReadOnlyList<StoryObjectChoice> choices)
    {
        var selected = await _dialogService.SelectAsync(
            await StoryDialogContentFactory.CreateStoryPreviewChoiceRequestAsync(title, choices));
        return selected?.Value;
    }

    /// <summary>
    /// 素材索引弹窗（背景图 / BGM / 环境音）。
    ///
    /// <paramref name="actionRow"/> 是"置顶的那一行动作"——目前只有 BGM 的「停止BGM」。
    /// 它**不带号**显示（素材行是「3: 曲名」，动作行就是「停止BGM」），选它返回
    /// <see cref="StoryAssetChoice.IsAction"/> 为真的条目，调用方据此走"加函数"而不是"写素材号"。
    ///
    /// <paramref name="availableTagUsages"/> 是当前分类里实际用到的标签（调用方从
    /// <c>AssetMetadataService.GetTagsInFolder</c> 取）。弹窗只读标签，打标仍在素材库详情页。
    /// </summary>
    public Task<StoryAssetChoice?> SelectAssetChoiceAsync(
        string title,
        IReadOnlyList<StoryAssetChoice> choices,
        int currentIndex,
        StoryAssetChoice? actionRow = null,
        IReadOnlyList<AssetTagUsage>? availableTagUsages = null)
    {
        var items = new List<SelectionDialogItem<StoryAssetChoice>>();
        if (actionRow is not null)
        {
            // 动作行不加号，排在素材行前面；说明放 ToolTip，别塞进弹窗说明文字
            //（那句话一长，ContentDialog 会按内容把整个弹窗撑宽 —— 用户 2026-11-25 报的）。
            items.Add(new SelectionDialogItem<StoryAssetChoice>(
                actionRow.Name,
                actionRow,
                new ToolTip
                {
                    Content = "给这一句加一次停止函数（不写素材号）；之后换曲子会自动补开始函数。"
                },
                IsActionRow: true));
        }

        items.AddRange(choices
            .Select(choice => new SelectionDialogItem<StoryAssetChoice>(
                $"{choice.Index}: {choice.Name}",
                choice,
                string.IsNullOrWhiteSpace(choice.PreviewPath)
                    ? null
                    // 悬停 0.25 秒出预览（延迟在 WinUiDialogService 里设），尺寸按用户口径 640×360；
                    // 解码按 960 宽（150% 缩放下仍清晰），别直接解 4K 原图。
                    : StoryDialogContentFactory.CreateLazyImagePreviewToolTip(
                        choice.PreviewPath,
                        640,
                        360,
                        960),
                // 音频类（BGM / 环境音）悬停试听：音乐从 1/3 处，环境音从头。
                HoverAudioPath: choice.AudioPath,
                HoverAudioStartFraction: choice.AudioStartFraction,
                Tags: choice.Tags,
                VariantGroupKey: choice.VariantGroupKey,
                SearchText: GetAssetSearchText(choice),
                IndexText: choice.Index.ToString(CultureInfo.InvariantCulture))));

        var tagUsages = availableTagUsages;
        List<SelectionDialogTag>? availableTags = null;
        if (tagUsages is { Count: > 0 })
        {
            // 常用标签排前面；同数量按名字排，弹窗里的顺序才稳定。
            availableTags = tagUsages
                .OrderByDescending(usage => usage.AssetCount)
                .ThenBy(usage => usage.Tag, StringComparer.OrdinalIgnoreCase)
                .Select(usage => new SelectionDialogTag(usage.Tag, usage.Color, usage.AssetCount))
                .ToList();
        }

        return _dialogService.SelectAsync(new SelectionDialogRequest<StoryAssetChoice>(
            title,
            "选择要写入当前剧情行的素材索引。",
            items,
            "确定",
            "取消",
            420,
            380,
            choice => !choice.IsAction && choice.Index == currentIndex,
            EnableSearch: true,
            AvailableTags: availableTags));
    }

    /// <summary>
    /// 搜索框额外匹配的文本：文件名去掉扩展名（例如 BGM12_街道-白天）。
    /// 行文字只显示「12: 街道-白天」，不带代号；想按 BGM12 找就靠这一项。
    /// </summary>
    private static string GetAssetSearchText(StoryAssetChoice choice)
    {
        var path = choice.PreviewPath ?? choice.AudioPath;
        return string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(path);
    }

    public Task ShowCurrentChoicesAsync(
        IReadOnlyList<string> choices,
        IReadOnlyDictionary<string, List<string>> noteMap)
    {
        return _dialogService.ShowContentAsync(new ContentDialogRequest(
            "查看选项",
            StoryDialogContentFactory.CreateCurrentStoryChoicesContent(choices, noteMap),
            string.Empty,
            "关闭",
            DefaultButton: ContentDialogButton.Close,
            PrimarySound: DialogSoundIntent.None));
    }
}
