using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Services;

public enum DialogResultKind
{
    None,
    Primary,
    Secondary,
    Cancel
}

public enum DialogSoundIntent
{
    None,
    Positive,
    Negative,
    Selection
}

public sealed record DialogRequest(
    string Title,
    string Message,
    string PrimaryButtonText = "OK",
    string CloseButtonText = "Cancel",
    string? SecondaryButtonText = null,
    DialogSoundIntent PrimarySound = DialogSoundIntent.Positive,
    DialogSoundIntent CloseSound = DialogSoundIntent.Negative,
    Style? PrimaryButtonStyle = null);

public sealed record TextInputDialogRequest(
    string Title,
    string Header,
    string InitialText = "",
    string PlaceholderText = "",
    string PrimaryButtonText = "OK",
    string CloseButtonText = "Cancel",
    string? Message = null,
    double Width = 360,
    int MaxLength = 0);

public sealed record ContentDialogRequest(
    string Title,
    UIElement Content,
    string PrimaryButtonText = "OK",
    string CloseButtonText = "Cancel",
    string? SecondaryButtonText = null,
    ContentDialogButton DefaultButton = ContentDialogButton.Primary,
    DialogSoundIntent PrimarySound = DialogSoundIntent.Positive,
    DialogSoundIntent CloseSound = DialogSoundIntent.Negative,
    Style? PrimaryButtonStyle = null,
    Action<ContentDialog>? ConfigureDialog = null);

/// <summary>
/// 素材弹窗顶部的标签筛选项：名字、文字色、当前分类里有多少素材带它。
/// 只用于显示与筛选，标签本身仍由素材库的 asset-metadata.json 维护。
/// </summary>
public sealed record SelectionDialogTag(string Name, string Color, int AssetCount);

/// <summary>
/// 选择框里的一项。<paramref name="ImagePath"/> 给了图，这个选择框就会走
/// <c>Controls/ImageStripPicker</c>（上方大图 + 下方横向缩略图条）——
/// 判据在 WinUiDialogService 里，就是"有没有图"。
/// </summary>
public sealed record SelectionDialogItem<T>(
    string Label,
    T Value,
    ToolTip? ToolTip = null,
    string? ImagePath = null,
    // 悬停试听：音频路径 + 起点比例（0 = 从头播，音乐传 1/3）。
    string? HoverAudioPath = null,
    double HoverAudioStartFraction = 0,
    // 素材弹窗用：只读标签、差分组名、搜索补充文本（文件名），以及置顶的动作行。
    IReadOnlyList<string>? Tags = null,
    string? VariantGroupKey = null,
    string? SearchText = null,
    bool IsActionRow = false,
    string? IndexText = null);

public sealed record SelectionDialogRequest<T>(
    string Title,
    string Message,
    IReadOnlyList<SelectionDialogItem<T>> Items,
    string PrimaryButtonText = "OK",
    string CloseButtonText = "Cancel",
    double Width = 420,
    double MaxHeight = 320,
    Func<T, bool>? IsSelected = null,
    Func<T, string>? DescriptionSelector = null,
    // 素材弹窗：启用搜索与标签筛选（其余选择框仍走原来的 ListView / 图片条带）。
    bool EnableSearch = false,
    IReadOnlyList<SelectionDialogTag>? AvailableTags = null);
