using System;
using System.Collections.Generic;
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


    public static CharacterEditorDialogContent CreateCharacterEditorContent(
        CharacterInfo? character,
        IReadOnlyList<CharacterInfo>? linkTargets = null)
    {
        return new CharacterEditorDialogContent(character, linkTargets);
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
    private readonly ComboBox? _linkBox;

    /// <summary>
    /// <paramref name="linkTargets"/> 非 null = 这次是**创建**，给一个"绑定已有角色"的下拉；
    /// null = 这次是**重命名**，不给下拉（绑定关系建好之后不该在这里改）。
    /// </summary>
    public CharacterEditorDialogContent(
        CharacterInfo? character,
        IReadOnlyList<CharacterInfo>? linkTargets = null)
    {
        _nameBox = new TextBox
        {
            Header = character is null ? "中文名字" : "中文名字",
            Text = character?.Name ?? string.Empty,
            PlaceholderText = "例如：明绪"
        };
        _codeBox = new TextBox
        {
            Header = character is null ? "英文名字（代号）" : "英文名字（代号，创建后不可修改）",
            Text = character?.Code ?? string.Empty,
            PlaceholderText = "例如：Mio",
            IsReadOnly = character is not null
        };

        // 代表色：创建时不再让填（用户 2026-12-03：「创建新角色时的弹窗，代表色去掉」），
        // 但重命名时仍然保留 —— 那是对已有角色的调整，不是创建流程。
        _colorBox = new TextBox
        {
            Header = "代表色",
            Text = character?.ColorHex ?? string.Empty,
            PlaceholderText = character is null ? "留空则自动分配" : "#RRGGBB",
            Visibility = character is null ? Visibility.Collapsed : Visibility.Visible
        };

        var layout = new StackPanel { Spacing = 12 };
        layout.Children.Add(_nameBox);
        layout.Children.Add(_codeBox);

        if (linkTargets is not null)
        {
            _linkBox = new ComboBox
            {
                Header = "绑定已有角色（可选）",
                PlaceholderText = "不绑定：作为独立角色创建",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            _linkBox.Items.Add(new ComboBoxItem { Content = "不绑定", Tag = null });
            foreach (var target in linkTargets)
            {
                _linkBox.Items.Add(new ComboBoxItem
                {
                    Content = $"{target.Name}（{target.Code}）",
                    Tag = target.Code
                });
            }

            _linkBox.SelectedIndex = 0;
            layout.Children.Add(_linkBox);

            var hint = DialogContentFactory.CreateSubtleParagraph(
                "绑定后：新角色只读，共用被绑定角色的全部立绘/表情/装饰；");
            layout.Children.Add(hint);
            layout.Children.Add(DialogContentFactory.CreateSubtleParagraph(
                "只有名字、英文名字和代表色能改。用于同一个人有两个名字的情况。"));
        }
        else
        {
            // 重命名：没有绑定下拉，代表色照旧可改（顺序保持 名字 / 代号 / 代表色）。
            _linkBox = null;
            layout.Children.Add(_colorBox);
        }

        Content = layout;
    }

    public StackPanel Content { get; }

    /// <summary>选了要绑定到哪个角色（代号）；null = 不绑定。</summary>
    public string? ReadLinkedCode() =>
        (_linkBox?.SelectedItem as ComboBoxItem)?.Tag as string;

    public CharacterEditorInput ReadInput()
    {
        var colorText = _colorBox.Text.Trim();
        return new CharacterEditorInput(
            _nameBox.Text.Trim(),
            _codeBox.Text.Trim(),
            string.IsNullOrWhiteSpace(colorText)
                ? ColorUtility.DefaultCharacterColorHex
                : ColorUtility.NormalizeColorHex(colorText));
    }
}
