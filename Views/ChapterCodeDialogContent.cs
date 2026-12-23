using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Views;

internal sealed record ChapterCodeDialogResult(string Code, string? RememberedCustomCode);

/// <summary>
/// 重做后的章节代号弹窗内容（2026-12-23）：
/// 代号本身按片段拼接展示，只有中间的顺序号是输入框；
/// 项目代号前缀和自定义代号各用一个开关；关掉自定义代号后输入内容仍留着。
/// </summary>
internal sealed class ChapterCodeDialogContent
{
    private readonly ProjectInfo _project;
    private readonly IReadOnlyList<ChapterInfo> _chapters;
    private readonly ChapterInfo? _excludeChapter;
    private readonly string _chapterType;
    private readonly ToggleSwitch _prefixSwitch;
    private readonly ToggleSwitch _customSwitch;
    private readonly TextBox _sequenceBox;
    private readonly TextBox _customBox;
    private readonly TextBlock _prefixPreview;
    private readonly TextBlock _typePreview;
    private readonly TextBlock _customSuffixPreview;
    private readonly TextBlock _errorText;

    private ContentDialog? _dialog;
    private string? _error;
    private string _builtCode = string.Empty;

    public ChapterCodeDialogContent(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        ChapterInfo? excludeChapter,
        string chapterType,
        string initialSequence,
        bool useProjectCodePrefix,
        bool useCustomCode,
        string? customCodeText)
    {
        _project = project;
        _chapters = chapters;
        _excludeChapter = excludeChapter;
        _chapterType = chapterType;

        var subtleBrush = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush;
        var monoFont = new FontFamily("Consolas");
        var typeDisplayName = ChapterTypes.Options
            .FirstOrDefault(option => string.Equals(option.Kind, chapterType, StringComparison.OrdinalIgnoreCase))
            ?.DisplayName ?? chapterType;
        var typeLetter = ChapterCodeService.GetTypeLetter(chapterType);

        _prefixPreview = new TextBlock
        {
            Text = $"{project.Code}-",
            FontFamily = monoFont,
            FontSize = 22,
            VerticalAlignment = VerticalAlignment.Center
        };
        _typePreview = new TextBlock
        {
            Text = typeLetter,
            FontFamily = monoFont,
            FontSize = 22,
            VerticalAlignment = VerticalAlignment.Center
        };
        _sequenceBox = new TextBox
        {
            Text = initialSequence,
            Width = 130,
            FontFamily = monoFont,
            FontSize = 22,
            VerticalAlignment = VerticalAlignment.Center,
            PlaceholderText = "顺序号",
            Margin = new Thickness(3, 0, 3, 0)
        };
        _customSuffixPreview = new TextBlock
        {
            FontFamily = monoFont,
            FontSize = 22,
            VerticalAlignment = VerticalAlignment.Center
        };

        var codeLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        codeLine.Children.Add(_prefixPreview);
        codeLine.Children.Add(_typePreview);
        codeLine.Children.Add(_sequenceBox);
        codeLine.Children.Add(_customSuffixPreview);

        _prefixSwitch = new ToggleSwitch
        {
            Header = "使用项目代号",
            OffContent = "不加前缀",
            OnContent = "加项目前缀",
            IsOn = useProjectCodePrefix
        };
        _customSwitch = new ToggleSwitch
        {
            Header = "使用自定义代号",
            OffContent = "不用",
            OnContent = "使用",
            IsOn = useCustomCode
        };
        _customBox = new TextBox
        {
            Header = "自定义代号（英文开头，之后只能英文和数字）",
            Text = customCodeText ?? string.Empty,
            IsEnabled = useCustomCode,
            PlaceholderText = "例如：CustomTestChapter"
        };

        _errorText = new TextBlock
        {
            Foreground = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var hint = new TextBlock
        {
            Text = "主线顺序号只能是整数；非主线必须是“主线号.小数”（如 4.5），最多一个小数点，且主线号必须已有对应主线章节。",
            Foreground = subtleBrush,
            TextWrapping = TextWrapping.Wrap
        };
        var typeHint = new TextBlock
        {
            Text = $"当前类型：{typeDisplayName}（类型字母 {typeLetter}，只读）",
            Foreground = subtleBrush,
            TextWrapping = TextWrapping.Wrap
        };

        var codeLineScroll = new ScrollViewer
        {
            Content = codeLine,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var panel = new StackPanel
        {
            Width = 520,
            Spacing = 12
        };
        panel.Children.Add(new TextBlock
        {
            Text = "章节代号",
            FontWeight = FontWeights.SemiBold
        });
        panel.Children.Add(codeLineScroll);
        panel.Children.Add(typeHint);
        panel.Children.Add(hint);
        panel.Children.Add(_prefixSwitch);
        panel.Children.Add(_customSwitch);
        panel.Children.Add(_customBox);
        panel.Children.Add(_errorText);
        Content = panel;

        _prefixSwitch.Toggled += (_, _) => Refresh();
        _customSwitch.Toggled += (_, _) => Refresh();
        _sequenceBox.TextChanged += (_, _) => Refresh();
        _customBox.TextChanged += (_, _) => Refresh();
        Refresh();
    }

    public UIElement Content { get; }

    public string? Error => _error;

    public void AttachDialog(ContentDialog dialog)
    {
        _dialog = dialog;
        dialog.IsPrimaryButtonEnabled = _error is null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (_error is not null)
            {
                args.Cancel = true;
            }
        };
    }

    public ChapterCodeDialogResult ReadResult()
    {
        var customText = _customBox.Text.Trim();
        var rememberedCustomCode = ChapterCodeService.IsValidCustomCode(customText)
            ? customText
            : null;
        return new ChapterCodeDialogResult(_builtCode, rememberedCustomCode);
    }

    private void Refresh()
    {
        _prefixPreview.Visibility = _prefixSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
        _customBox.IsEnabled = _customSwitch.IsOn;
        var customText = _customBox.Text.Trim();
        _customSuffixPreview.Text = _customSwitch.IsOn && customText.Length > 0
            ? $"-{customText}"
            : string.Empty;

        string? error = null;
        string? builtCode = null;
        var sequence = _sequenceBox.Text.Trim();
        if (sequence.Length == 0)
        {
            error = "请填写顺序号。";
        }
        else if (_customSwitch.IsOn && customText.Length == 0)
        {
            error = "使用自定义代号时必须填写自定义代号。";
        }
        else
        {
            error = ChapterCodeService.ValidateDraft(
                _project,
                _chapters,
                _excludeChapter,
                _chapterType,
                sequence,
                _prefixSwitch.IsOn,
                _customSwitch.IsOn ? customText : null,
                out builtCode);
        }

        _error = error;
        _builtCode = builtCode ?? string.Empty;
        _errorText.Text = error ?? string.Empty;
        _errorText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        if (_dialog is not null)
        {
            _dialog.IsPrimaryButtonEnabled = error is null;
        }
    }
}
