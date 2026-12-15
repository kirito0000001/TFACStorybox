using System;
using System.Collections.Generic;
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

    /// <summary>
    /// 和 <see cref="SelectSimpleChoiceAsync"/> 同一个弹窗样式，另带一个**勾选项**（显示在列表上方）。
    /// 2026-12-15 运镜「反向播放」用：列表可能很长，勾选项放首位才不会被滚出视野。
    /// 取消返回 null。
    /// </summary>
    public async Task<(object? Value, bool OptionChecked)?> SelectSimpleChoiceWithOptionAsync(
        string title,
        IReadOnlyList<StoryObjectChoice> choices,
        string optionLabel,
        bool optionChecked = false)
    {
        var result = await _dialogService.SelectWithOptionAsync(
            StoryDialogContentFactory.CreateStorySimpleChoiceRequest(title, choices),
            optionLabel,
            optionChecked);
        return result is null ? null : (result.Value.Value, result.OptionChecked);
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
    /// 搜索框只按行文字 / 文件名过滤，不碰素材库的标签与差分。
    /// </summary>
    public Task<StoryAssetChoice?> SelectAssetChoiceAsync(
        string title,
        IReadOnlyList<StoryAssetChoice> choices,
        int currentIndex,
        StoryAssetChoice? actionRow = null)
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
                    // 动作行是「暂停BGM / 播放BGM」二选一（2026-12-13），提示跟着变 ——
                    // 写死"停止"会让恢复播放那一行读起来像反的。
                    Content = actionRow.Name.Contains("播放", StringComparison.Ordinal)
                        ? "恢复播放：给这一句补一次开始函数（不写素材号），曲子沿用本节正在用的那首。"
                        : "暂停：给这一句补一次停止函数（不写素材号）；之后换曲子会自动补开始函数。"
                }));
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
                SearchText: GetAssetSearchText(choice))));

        return _dialogService.SelectAsync(new SelectionDialogRequest<StoryAssetChoice>(
            title,
            "选择要写入当前剧情行的素材索引。",
            items,
            "确定",
            "取消",
            420,
            420,
            choice => !choice.IsAction && choice.Index == currentIndex,
            EnableSearch: true));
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
