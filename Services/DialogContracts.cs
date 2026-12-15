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
    // 搜索框额外匹配的文本（文件名，例如 BGM12_街道-白天）。
    string? SearchText = null);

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
    // 素材弹窗：在说明下面加一个搜索框（其余选择框不受影响）。
    bool EnableSearch = false);

/// <summary>
/// 「选择弹窗 + 一个附加勾选项」的结果（2026-12-15 运镜反向播放用）。
/// 勾选项显示在列表**上方** —— 列表很长时也不会被滚出视野。
/// </summary>
public sealed record SelectionDialogOptionResult<T>(T Value, bool OptionChecked);
