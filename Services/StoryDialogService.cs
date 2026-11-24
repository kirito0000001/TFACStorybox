using System.Collections.Generic;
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

    public Task<StoryAssetChoice?> SelectAssetChoiceAsync(
        string title,
        IReadOnlyList<StoryAssetChoice> choices,
        int currentIndex)
    {
        return _dialogService.SelectAsync(new SelectionDialogRequest<StoryAssetChoice>(
            title,
            "选择要写入当前剧情行的素材索引。",
            choices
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
                            960)))
                .ToList(),
            "确定",
            "取消",
            420,
            420,
            choice => choice.Index == currentIndex,
            // 弹窗靠右：左边整块空出来给 640×360 的悬停预览（居中时预览会压住列表）。
            AlignRight: true));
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
