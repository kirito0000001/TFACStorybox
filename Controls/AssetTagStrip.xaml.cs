using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 详情页的标签条：只显示**彩色文字**，不铺彩色背景（用户 2026-11-26）。
/// 颜色按当前主题把文字调亮/调暗，存储的标签色不变。
/// </summary>
public sealed partial class AssetTagStrip : UserControl
{
    private IReadOnlyList<AssetTagDisplay> _tags = [];

    public AssetTagStrip()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => Render();
    }

    public event EventHandler? EditRequested;

    public void SetTags(IReadOnlyList<AssetTagDisplay> tags)
    {
        _tags = tags.ToList();
        Render();
    }

    public void SetEditable(bool editable)
    {
        EditButton.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Render()
    {
        TagsText.Inlines.Clear();
        TagsText.Text = string.Empty;
        if (_tags.Count == 0)
        {
            TagsText.Text = "未打标签";
            TagsText.Opacity = 0.68;
            return;
        }

        TagsText.Opacity = 1;
        for (var index = 0; index < _tags.Count; index++)
        {
            if (index > 0)
            {
                TagsText.Inlines.Add(new Run { Text = "  ·  " });
            }

            var tag = _tags[index];
            TagsText.Inlines.Add(new Run
            {
                Text = tag.Name,
                Foreground = new SolidColorBrush(
                    TagColorUtility.GetReadableTextColor(tag.Color, ActualTheme))
            });
        }
    }

    private void EditButton_Click(object sender, RoutedEventArgs e)
        => EditRequested?.Invoke(this, EventArgs.Empty);
}

/// <summary>标签条的一项：名字 + 颜色（#RRGGBB）。必须是 public，供 XAML 控件使用。</summary>
public sealed record AssetTagDisplay(string Name, string Color);
