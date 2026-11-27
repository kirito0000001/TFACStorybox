using System;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Views;

internal static class EditorDialogContentFactory
{
    public static ChapterEditorDialogContent CreateChapterEditorContent(
        ProjectInfo project,
        ChapterInfo? chapter,
        UIElement? introContent,
        Func<string, string, string> buildChapterCodeSegment,
        Func<string, string, string> getChapterCodeSegment)
    {
        return new ChapterEditorDialogContent(project, chapter, introContent, buildChapterCodeSegment, getChapterCodeSegment);
    }


    public static CharacterEditorDialogContent CreateCharacterEditorContent(CharacterInfo? character)    {
        return new CharacterEditorDialogContent(character);
    }
}

internal sealed class ChapterEditorDialogContent
{
    private readonly ProjectInfo _project;
    private readonly TextBox _nameBox;
    private readonly ComboBox _typeBox;
    private readonly TextBox _customCodeBox;
    private readonly TextBlock _previewText;
    private readonly Func<string, string, string> _buildChapterCodeSegment;

    public ChapterEditorDialogContent(
        ProjectInfo project,
        ChapterInfo? chapter,
        UIElement? introContent,
        Func<string, string, string> buildChapterCodeSegment,
        Func<string, string, string> getChapterCodeSegment)
    {
        _project = project;
        _buildChapterCodeSegment = buildChapterCodeSegment;
        _nameBox = new TextBox
        {
            Header = "中文显示名称",
            Text = chapter?.Name ?? string.Empty,
            PlaceholderText = "例如：第一章 雨夜"
        };

        _typeBox = new ComboBox
        {
            Header = "章节类型",
            Width = 360
        };
        ComboBoxItem? selectedTypeItem = null;
        foreach (var chapterType in ChapterTypes.Options)
        {
            var item = new ComboBoxItem
            {
                Content = chapterType.DisplayName,
                Tag = chapterType
            };
            _typeBox.Items.Add(item);
            if (string.Equals(chapter?.Type, chapterType.Kind, StringComparison.OrdinalIgnoreCase))
            {
                selectedTypeItem = item;
            }
        }

        _typeBox.SelectedItem = selectedTypeItem ?? _typeBox.Items.FirstOrDefault();

        _customCodeBox = new TextBox
        {
            Header = "自定义代号 / 编号",
            Text = chapter is null ? string.Empty : getChapterCodeSegment(chapter.Code, project.Code),
            PlaceholderText = "主线/间章可留空；养成如 Kirito-3，活动如 AF，世界对话如 World1"
        };

        _previewText = DialogContentFactory.CreateSubtleParagraph(string.Empty);
        Content = new StackPanel
        {
            Spacing = 12
        };
        if (introContent is not null)
        {
            Content.Children.Add(introContent);
        }

        Content.Children.Add(_nameBox);
        Content.Children.Add(_typeBox);
        Content.Children.Add(_customCodeBox);
        Content.Children.Add(_previewText);

        _typeBox.SelectionChanged += (_, _) => UpdatePreview();
        _customCodeBox.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    public StackPanel Content { get; }

    public ChapterEditorInput ReadInput()
    {
        var name = _nameBox.Text.Trim();
        var selectedOption = (_typeBox.SelectedItem as ComboBoxItem)?.Tag as ChapterTypeOption ?? ChapterTypes.Options[0];
        var segmentCode = _buildChapterCodeSegment(selectedOption.Kind, _customCodeBox.Text.Trim());
        return new ChapterEditorInput(name, $"{_project.Code}-{segmentCode}", selectedOption.Kind);
    }

    public string ReadSegmentCode()
    {
        var selectedOption = (_typeBox.SelectedItem as ComboBoxItem)?.Tag as ChapterTypeOption ?? ChapterTypes.Options[0];
        return _buildChapterCodeSegment(selectedOption.Kind, _customCodeBox.Text.Trim());
    }

    private void UpdatePreview()
    {
        var selectedOption = (_typeBox.SelectedItem as ComboBoxItem)?.Tag as ChapterTypeOption ?? ChapterTypes.Options[0];
        var segment = _buildChapterCodeSegment(selectedOption.Kind, _customCodeBox.Text.Trim());
        _previewText.Text = $"生成代码：{_project.Code}-{segment}";
    }
}

internal sealed class CharacterEditorDialogContent
{
    private readonly TextBox _nameBox;
    private readonly TextBox _codeBox;
    private readonly TextBox _colorBox;

    public CharacterEditorDialogContent(CharacterInfo? character)
    {
        _nameBox = new TextBox
        {
            Header = "角色名字",
            Text = character?.Name ?? string.Empty,
            PlaceholderText = "例如：明绪"
        };
        _codeBox = new TextBox
        {
            Header = character is null ? "英文代号" : "英文代号（创建后不可修改）",
            Text = character?.Code ?? string.Empty,
            PlaceholderText = "例如：Mio",
            IsReadOnly = character is not null
        };
        _colorBox = new TextBox
        {
            Header = "代表色",
            Text = character?.ColorHex ?? ColorUtility.DefaultCharacterColorHex,
            PlaceholderText = "#RRGGBB"
        };
        Content = new StackPanel
        {
            Spacing = 12,
            Children = { _nameBox, _codeBox, _colorBox }
        };
    }

    public StackPanel Content { get; }

    public CharacterEditorInput ReadInput()
    {
        return new CharacterEditorInput(
            _nameBox.Text.Trim(),
            _codeBox.Text.Trim(),
            ColorUtility.NormalizeColorHex(_colorBox.Text.Trim()));
    }
}
