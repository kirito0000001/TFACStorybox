using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static GalExcleTools.Services.FileSystemUtility;

namespace GalExcleTools.Views;

internal sealed record CharacterRangePartOption(
    CharacterLayerKind Kind,
    string Path,
    string DisplayName);

internal sealed record CharacterRangeOutfitOption(
    string Id,
    string Path,
    string DisplayName);

internal sealed record CharacterRangeSelection(
    CharacterLayerKind Kind,
    string PartPath,
    bool AppliesToAllOutfits,
    IReadOnlyList<string> OutfitIds);

/// <summary>
/// 表情/装饰详情页的「范围适配」弹窗内容。
///
/// 单张详情页只配置当前这一张；服装关系只写稳定 ID，和文件名无关。
/// 参数 <c>singlePart</c> 为 true 时隐藏左侧素材列表，只保留服装勾选。
/// </summary>
internal sealed class CharacterRangeMappingDialogContent
{
    private readonly List<CharacterRangePartOption> _parts;
    private readonly IReadOnlyList<CharacterRangeOutfitOption> _outfits;
    private readonly Func<CharacterRangePartOption, CharacterPartRange> _readRange;
    private readonly Action _playSelectionSound;
    private readonly Dictionary<string, CharacterRangeSelection> _selections =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ListView _partList;
    private readonly ToggleSwitch _allOutfitsSwitch;
    private readonly StackPanel _outfitPanel;
    private readonly TextBlock _emptyText;
    private readonly List<(CheckBox CheckBox, string OutfitId)> _outfitChecks = [];
    private CharacterRangePartOption? _currentPart;
    private bool _loading;

    public CharacterRangeMappingDialogContent(
        IReadOnlyList<CharacterRangePartOption> parts,
        IReadOnlyList<CharacterRangeOutfitOption> outfits,
        Func<CharacterRangePartOption, CharacterPartRange> readRange,
        Func<string, UIElement> createThumbnail,
        Action playSelectionSound,
        bool singlePart = false)
    {
        _parts = parts.ToList();
        _outfits = outfits;
        _readRange = readRange;
        _playSelectionSound = playSelectionSound;

        _partList = new ListView
        {
            Width = 250,
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true
        };
        foreach (var part in _parts)
        {
            _partList.Items.Add(new ListViewItem
            {
                Content = new TextBlock
                {
                    Text = $"{GetKindLabel(part.Kind)} · {part.DisplayName}",
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                Tag = part
            });
        }

        _partList.SelectionChanged += PartList_SelectionChanged;

        _allOutfitsSwitch = new ToggleSwitch
        {
            Header = "全部服装",
            IsOn = true
        };
        _allOutfitsSwitch.Toggled += AllOutfitsSwitch_Toggled;

        _outfitPanel = new StackPanel
        {
            Spacing = 8
        };
        _emptyText = new TextBlock
        {
            Text = "还没有服装。",
            Visibility = Visibility.Collapsed
        };
        BuildOutfitRows(createThumbnail);

        var rightPanel = new StackPanel
        {
            Spacing = 12
        };
        rightPanel.Children.Add(new TextBlock
        {
            Text = "适用服装",
            Style = (Style)Application.Current.Resources["SectionTitleStyle"]
        });
        rightPanel.Children.Add(_allOutfitsSwitch);
        rightPanel.Children.Add(_emptyText);
        rightPanel.Children.Add(new ScrollViewer
        {
            MaxHeight = 430,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _outfitPanel
        });

        var grid = new Grid
        {
            Width = singlePart ? 560 : 760,
            Height = 500,
            ColumnSpacing = 18
        };
        if (singlePart)
        {
            _partList.Visibility = Visibility.Collapsed;
            grid.Children.Add(rightPanel);
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(_partList);
            Grid.SetColumn(rightPanel, 1);
            grid.Children.Add(rightPanel);
        }

        Content = grid;

        if (_parts.Count > 0)
        {
            _currentPart = _parts[0];
            _partList.SelectedIndex = 0;
            LoadSelection(_parts[0]);
        }
        else
        {
            _emptyText.Text = "当前角色没有表情或装饰。";
            _emptyText.Visibility = Visibility.Visible;
            _allOutfitsSwitch.IsEnabled = false;
        }
    }

    public Grid Content { get; }

    public IReadOnlyList<CharacterRangeSelection> ReadSelections()
    {
        CommitCurrent();
        return _selections.Values.ToList();
    }

    private void BuildOutfitRows(Func<string, UIElement> createThumbnail)
    {
        if (_outfits.Count == 0)
        {
            _emptyText.Visibility = Visibility.Visible;
        }

        foreach (var outfit in _outfits)
        {
            var checkBox = new CheckBox
            {
                Tag = outfit.Id,
                VerticalAlignment = VerticalAlignment.Center
            };
            checkBox.Checked += (_, _) => NotifySelectionChanged();
            checkBox.Unchecked += (_, _) => NotifySelectionChanged();
            _outfitChecks.Add((checkBox, outfit.Id));

            var row = new Grid
            {
                ColumnSpacing = 10
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var thumbnail = createThumbnail(outfit.Path);
            if (thumbnail is FrameworkElement thumbnailElement)
            {
                thumbnailElement.Width = 86;
                thumbnailElement.Height = 108;
            }

            row.Children.Add(thumbnail);
            var text = new TextBlock
            {
                Text = outfit.DisplayName,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var outer = new Grid
            {
                ColumnSpacing = 8
            };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.Children.Add(checkBox);
            Grid.SetColumn(row, 1);
            outer.Children.Add(row);
            _outfitPanel.Children.Add(outer);
        }
    }

    private void PartList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _partList.SelectedItem is not ListViewItem item ||
            item.Tag is not CharacterRangePartOption part)
        {
            return;
        }

        if (_currentPart is not null && !PathsEqual(_currentPart.Path, part.Path))
        {
            CommitCurrent();
        }

        _currentPart = part;
        NotifySelectionChanged();
        LoadSelection(part);
    }

    private void LoadSelection(CharacterRangePartOption part)
    {
        _loading = true;
        try
        {
            var range = _selections.TryGetValue(part.Path, out var pending)
                ? new CharacterPartRange(part.Path, pending.AppliesToAllOutfits, pending.OutfitIds)
                : _readRange(part);
            _allOutfitsSwitch.IsOn = range.AppliesToAllOutfits;
            var selectedIds = range.OutfitIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (checkBox, outfitId) in _outfitChecks)
            {
                checkBox.IsChecked = range.AppliesToAllOutfits || selectedIds.Contains(outfitId);
                checkBox.IsEnabled = !range.AppliesToAllOutfits;
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private void AllOutfitsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var all = _allOutfitsSwitch.IsOn;
        foreach (var (checkBox, _) in _outfitChecks)
        {
            checkBox.IsChecked = all;
            checkBox.IsEnabled = !all;
        }

        NotifySelectionChanged();
    }

    private void NotifySelectionChanged()
    {
        if (!_loading)
        {
            _playSelectionSound();
        }
    }

    private void CommitCurrent()
    {
        if (_currentPart is not { } part)
        {
            return;
        }

        var all = _allOutfitsSwitch.IsOn;
        var ids = all
            ? []
            : _outfitChecks
                .Where(pair => pair.CheckBox.IsChecked == true)
                .Select(pair => pair.OutfitId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        _selections[part.Path] = new CharacterRangeSelection(part.Kind, part.Path, all, ids);
    }

    private static string GetKindLabel(CharacterLayerKind kind) => kind switch
    {
        CharacterLayerKind.Face => "表情",
        CharacterLayerKind.Adorn => "装饰",
        _ => "部件"
    };
}
