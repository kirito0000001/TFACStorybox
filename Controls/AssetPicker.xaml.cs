using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GalExcleTools.Controls;

/// <summary>
/// 素材弹窗里的一项（背景图 / BGM / 环境音）。
///
/// <paramref name="Tags"/> 只读，来自素材库的 asset-metadata.json；
/// <paramref name="VariantGroupKey"/> 是备注里 '-' 之前的组名（单张为空）；
/// <paramref name="IsActionRow"/> 的动作行永远置顶、不参与搜索和标签筛选。
/// </summary>
public sealed record AssetPickerItem(
    string Label,
    object? Value,
    IReadOnlyList<string>? Tags = null,
    string? VariantGroupKey = null,
    string? SearchText = null,
    string? HoverAudioPath = null,
    double HoverAudioStartFraction = 0,
    ToolTip? ToolTip = null,
    bool IsActionRow = false,
    string? IndexText = null);

/// <summary>标签 chip 的一项：名字、文字色（#RRGGBB）、当前分类里的素材数。</summary>
public sealed record AssetPickerTag(string Name, string Color, int AssetCount);

/// <summary>
/// 素材选择弹窗（用户 2026-11-26 定）：
/// · 顶部搜索框 + 标签 chips，输入即筛；
/// · 动作行（停止BGM）永远置顶，不参与筛选；
/// · 素材行显示「号: 备注」和第二行标签；
/// · 悬停 0.25 秒试听 / 出图片预览，单击选中、双击或回车确定。
///
/// 这个控件只管交互与显示：标签、差分、文件都不在这里读，调用方把现成的数据喂进来。
/// </summary>
public sealed partial class AssetPicker : UserControl
{
    /// <summary>悬停多久才试听 / 出预览。和旧弹窗同一个口径（用户 2026-11-24：0.25 秒）。</summary>
    private const int HoverDelayMs = 250;

    private readonly List<AssetPickerRow> _rows = [];
    private readonly List<AssetPickerRow> _visibleSelectableRows = [];
    private readonly List<AssetPickerGroup> _groups = [];
    private readonly Dictionary<AssetPickerItem, AssetPickerRow> _rowByItem = new();
    private readonly HashSet<string> _selectedTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedGroups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Brush _transparentBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    private IReadOnlyList<AssetPickerItem> _items = [];
    private IReadOnlyList<AssetPickerTag> _tags = [];
    private AssetPickerRow? _selectedRow;
    private AudioPreviewPlayer? _audioPreview;
    private Action<bool>? _previewAudioDuckingChanged;
    private Brush? _selectedBackgroundBrush;
    private Brush? _accentBrush;
    private bool _isApplyingFilter;
    private bool _isRebuilding;
    private bool _wasFilterActive;

    public AssetPicker()
    {
        InitializeComponent();

        // ListView 自己会吃掉方向键，挂 handledEventsToo 才收得到。
        // 双击走 XAML 事件（ListView 不处理它），键盘走这里。
        RowList.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(RowList_KeyDown), handledEventsToo: true);

        ActualThemeChanged += (_, _) =>
        {
            // 主题换了，缓存的主题画刷要重新取；标签色也要按新主题再调一遍。
            _selectedBackgroundBrush = null;
            _accentBrush = null;
            BuildTagChips(_tags);
            UpdateSelectionVisuals();
        };
        Loaded += (_, _) => FocusSearch();
        Unloaded += (_, _) => DisposeAudioPreview();
    }

    /// <summary>双击素材行 / 在列表里按回车时通知宿主关窗并取选中值。</summary>
    public event EventHandler? ConfirmRequested;

    /// <summary>选中行变了（宿主用它播选择音）。</summary>
    public event EventHandler? SelectionChanged;

    public object? SelectedValue => _selectedRow?.Item?.Value;

    /// <summary>试听期间让编辑器把 BGM 压到 40%；由 WinUiDialogService 注入。</summary>
    public void SetAudioDuckingCallback(Action<bool>? callback) => _previewAudioDuckingChanged = callback;

    /// <summary>
    /// 填条目。<paramref name="selectedValue"/> 是打开时预选哪一项
    ///（一般传当前素材号对应的值；没有就选第一张素材，绝不预选动作行）。
    /// </summary>
    public void SetItems(
        IReadOnlyList<AssetPickerItem> items,
        IReadOnlyList<AssetPickerTag> tags,
        object? selectedValue)
    {
        _items = items.ToList();
        _tags = tags.ToList();
        _selectedTags.Clear();
        _expandedGroups.Clear();
        _rows.Clear();
        _groups.Clear();
        _rowByItem.Clear();
        _visibleSelectableRows.Clear();
        _selectedRow = null;
        _wasFilterActive = false;

        BuildRows();
        BuildTagChips(_tags);
        SelectInitialRow(selectedValue);
        ApplyView();

        var selectedContainer = _selectedRow?.Container;
        if (selectedContainer is not null)
        {
            DispatcherQueue.TryEnqueue(() => RowList.ScrollIntoView(selectedContainer));
        }
    }

    public void FocusSearch() => SearchBox.Focus(FocusState.Programmatic);

    public void DisposeAudioPreview()
    {
        _audioPreview?.Dispose();
        _audioPreview = null;
    }

    // ---------------- 建行 ----------------

    private void BuildRows()
    {
        // 动作行（停止BGM）置顶：它不依赖素材，也永远不该被筛掉。
        foreach (var item in _items)
        {
            if (item.IsActionRow)
            {
                _rows.Add(CreateAssetRow(item, indent: 0));
            }
        }

        var groups = new List<AssetPickerGroup>();
        var groupsByKey = new Dictionary<string, AssetPickerGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _items)
        {
            if (item.IsActionRow)
            {
                continue;
            }

            var groupKey = item.VariantGroupKey;
            // 没有组名 = 普通单张，各自成一组（组里只有一张，不折叠）。
            if (string.IsNullOrWhiteSpace(groupKey))
            {
                var single = new AssetPickerGroup(string.Empty);
                single.Items.Add(item);
                groups.Add(single);
                continue;
            }

            if (!groupsByKey.TryGetValue(groupKey, out var group))
            {
                group = new AssetPickerGroup(groupKey);
                groupsByKey[groupKey] = group;
                groups.Add(group);
            }

            group.Items.Add(item);
        }

        foreach (var group in groups)
        {
            // 只有一张时不折叠：不截断备注、不铺组头。
            if (group.Items.Count < 2)
            {
                var singleRow = CreateAssetRow(group.Items[0], indent: 0);
                _rowByItem[group.Items[0]] = singleRow;
                _rows.Add(singleRow);
                _groups.Add(group);
                continue;
            }

            var header = CreateGroupHeaderRow(group);
            group.Header = header;
            _rows.Add(header);
            foreach (var item in group.Items)
            {
                var row = CreateAssetRow(item, indent: 20);
                _rowByItem[item] = row;
                _rows.Add(row);
            }

            _groups.Add(group);
        }
    }

    private AssetPickerRow CreateGroupHeaderRow(AssetPickerGroup group)
    {
        var chevron = new FontIcon
        {
            FontSize = 12,
            Glyph = "\uE76C",
            VerticalAlignment = VerticalAlignment.Center
        };
        var name = new TextBlock
        {
            Text = group.Key,
            FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var count = new TextBlock
        {
            Text = $"({group.Items.Count})",
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center
        };
        // 当前选中项在组里时给个勾：折叠起来也看得出"选的是这一组里的哪一张"。
        var selectedMark = new FontIcon
        {
            FontSize = 12,
            Glyph = "\uE73E",
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(chevron);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        Grid.SetColumn(count, 2);
        grid.Children.Add(count);
        Grid.SetColumn(selectedMark, 3);
        grid.Children.Add(selectedMark);

        var highlight = new Border
        {
            Padding = new Thickness(10, 6, 8, 6),
            BorderThickness = new Thickness(3, 0, 0, 0),
            BorderBrush = _transparentBrush,
            Background = _transparentBrush,
            CornerRadius = new CornerRadius(4),
            Child = grid
        };
        var container = new ListViewItem
        {
            Content = highlight,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 2),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };

        var row = new AssetPickerRow
        {
            Kind = AssetPickerRowKind.GroupHeader,
            GroupKey = group.Key,
            Container = container,
            Highlight = highlight,
            Chevron = chevron,
            SelectedMark = selectedMark
        };
        container.Tag = row;
        AttachRowTap(container, row);
        return row;
    }

    private AssetPickerRow CreateAssetRow(AssetPickerItem item, double indent)
    {
        var content = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(indent, 0, 0, 0)
        };
        content.Children.Add(new TextBlock
        {
            Text = item.Label,
            FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        if (item.Tags is { Count: > 0 })
        {
            // 第二行标签：不用点开、不用试听就能判断"是不是这一类"。
            content.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", item.Tags),
                FontSize = 12,
                Opacity = 0.7,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        var highlight = new Border
        {
            Padding = new Thickness(10, 6, 8, 6),
            BorderThickness = new Thickness(3, 0, 0, 0),
            BorderBrush = _transparentBrush,
            Background = _transparentBrush,
            CornerRadius = new CornerRadius(4),
            Child = content
        };

        var container = new ListViewItem
        {
            Content = highlight,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 2),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };

        var row = new AssetPickerRow
        {
            Kind = AssetPickerRowKind.Asset,
            Item = item,
            GroupKey = item.VariantGroupKey,
            Container = container,
            Highlight = highlight
        };
        container.Tag = row;

        AttachHover(container, item);
        AttachRowTap(container, row);
        return row;
    }

    /// <summary>
    /// 行自己的点击入口。
    ///
    /// 【为什么不用 ListView.ItemClick】这条链路在弹窗里没生效（SelectionMode=None +
    /// 直接塞 ListViewItem 的组合），表现就是"点素材没反应"。Tapped 是更底层的路由事件，
    /// 挂在每一行自己身上，不依赖 ListView 那层中转；handledEventsToo 保证即使
    /// ListViewItem 自己处理了点击也能收到。
    /// </summary>
    private void AttachRowTap(ListViewItem container, AssetPickerRow row)
    {
        container.AddHandler(
            UIElement.TappedEvent,
            new TappedEventHandler((_, _) =>
            {
                // 组头只负责展开 / 收起，不能被当成素材选中。
                if (row.Kind == AssetPickerRowKind.GroupHeader)
                {
                    // 切换会重铺 Items，别在 Tapped 的路由中途改集合。
                    DispatcherQueue.TryEnqueue(() => ToggleGroup(row.GroupKey));
                    return;
                }

                SelectRow(row, scroll: false);
            }),
            handledEventsToo: true);
    }

    // ---------------- 标签 chips ----------------

    private void BuildTagChips(IReadOnlyList<AssetPickerTag> tags)
    {
        _isRebuilding = true;
        try
        {
            TagPanel.Children.Clear();
            TagScroll.Visibility = tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var tag in tags)
            {
                var chip = new ToggleButton
                {
                    Content = new TextBlock
                    {
                        Text = tag.AssetCount > 0 ? $"{tag.Name} · {tag.AssetCount}" : tag.Name,
                        FontSize = 12,
                        Foreground = new SolidColorBrush(
                            TagColorUtility.GetReadableTextColor(tag.Color, ActualTheme))
                    },
                    Tag = tag.Name,
                    IsChecked = _selectedTags.Contains(tag.Name),
                    Padding = new Thickness(10, 3, 10, 3),
                    MinHeight = 26,
                    CornerRadius = new CornerRadius(13),
                    Background = _transparentBrush,
                    BorderBrush = _transparentBrush,
                    BorderThickness = new Thickness(1)
                };
                chip.Checked += (_, _) => SetTagFilter(tag.Name, selected: true);
                chip.Unchecked += (_, _) => SetTagFilter(tag.Name, selected: false);
                TagPanel.Children.Add(chip);
            }
        }
        finally
        {
            _isRebuilding = false;
        }
    }

    private void SetTagFilter(string tag, bool selected)
    {
        if (_isRebuilding)
        {
            return;
        }

        if (selected)
        {
            _selectedTags.Add(tag);
        }
        else
        {
            _selectedTags.Remove(tag);
        }

        ApplyView();
    }

    // ---------------- 筛选与选中 ----------------

    private void ApplyView()
    {
        if (_isRebuilding)
        {
            return;
        }

        var tokens = ParseSearchTokens(SearchBox.Text);
        var filterActive = tokens.Count > 0 || _selectedTags.Count > 0;
        var filterJustCleared = _wasFilterActive && !filterActive;
        _wasFilterActive = filterActive;

        // 从筛选回到浏览：把选中项所在组展开，别让它藏在折叠组里。
        if (filterJustCleared && _selectedRow?.GroupKey is { Length: > 0 } selectedGroupKey)
        {
            _expandedGroups.Add(selectedGroupKey);
        }

        var visible = new List<AssetPickerRow>();
        foreach (var row in _rows)
        {
            if (row.Item is { IsActionRow: true })
            {
                // 动作行永远可见。
                visible.Add(row);
            }
        }

        if (filterActive)
        {
            // 筛选时平铺：组头只会挡住结果，直接按索引顺序给命中的素材。
            foreach (var item in _items)
            {
                if (!item.IsActionRow && Matches(item, tokens))
                {
                    visible.Add(_rowByItem[item]);
                }
            }
        }
        else
        {
            foreach (var group in _groups)
            {
                var header = group.Header;
                if (header is not null)
                {
                    visible.Add(header);
                    if (_expandedGroups.Contains(group.Key))
                    {
                        foreach (var item in group.Items)
                        {
                            visible.Add(_rowByItem[item]);
                        }
                    }
                }
                else
                {
                    visible.Add(_rowByItem[group.Items[0]]);
                }
            }
        }

        _isRebuilding = true;
        try
        {
            RowList.Items.Clear();
            foreach (var row in visible)
            {
                RowList.Items.Add(row.Container);
            }
        }
        finally
        {
            _isRebuilding = false;
        }

        _visibleSelectableRows.Clear();
        _visibleSelectableRows.AddRange(
            visible.Where(row => row.Kind == AssetPickerRowKind.Asset));

        var visibleAssets = visible.Count(row => row.Item is { IsActionRow: false });
        UpdateFooter(filterActive, visibleAssets);
        UpdateEmpty(filterActive);

        // 筛选把当前选中项筛掉了才改选第一条素材；折叠组把它藏起来时保持选中（组头有勾）。
        if (filterActive && _selectedRow is not null && !visible.Contains(_selectedRow))
        {
            SelectRow(visible.FirstOrDefault(row => row.Item is { IsActionRow: false }), scroll: false);
        }
        else if (_selectedRow is null)
        {
            SelectRow(
                visible.FirstOrDefault(row => row.Item is { IsActionRow: false }) ?? visible.FirstOrDefault(),
                scroll: false);
        }

        UpdateSelectionVisuals();
    }

    private void UpdateFooter(bool filterActive, int visibleAssets)
    {
        var totalAssets = _items.Count(item => !item.IsActionRow);
        CountText.Text = filterActive
            ? $"筛出 {visibleAssets} / {totalAssets} 条"
            : $"共 {totalAssets} 条";
        ClearButton.Visibility = filterActive ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateEmpty(bool filterActive)
    {
        var isEmpty = RowList.Items.Count == 0;
        EmptyText.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = filterActive ? "没有匹配的素材" : "没有可用素材";
    }

    private static List<string> ParseSearchTokens(string? text)
    {
        return (text ?? string.Empty)
            .Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            // 素材库漏斗里也认 #标签 的写法，这里保持一致。
            .Select(token => token.TrimStart('#'))
            .Where(token => token.Length > 0)
            .ToList();
    }

    private bool Matches(AssetPickerItem item, IReadOnlyList<string> tokens)
    {
        foreach (var token in tokens)
        {
            if (!MatchesToken(item, token))
            {
                return false;
            }
        }

        // 标签是 AND：多选 = 同时满足（和素材库顶栏漏斗一致）。
        foreach (var tag in _selectedTags)
        {
            if (item.Tags is null || !item.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesToken(AssetPickerItem item, string token)
    {
        if (item.Label.Contains(token, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(item.SearchText) &&
            item.SearchText.Contains(token, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (item.Tags is not null &&
            item.Tags.Any(tag => tag.Contains(token, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(item.VariantGroupKey) &&
            item.VariantGroupKey.Contains(token, StringComparison.OrdinalIgnoreCase);
    }

    private void SelectInitialRow(object? selectedValue)
    {
        AssetPickerRow? match = null;
        if (selectedValue is not null)
        {
            match = _rows.FirstOrDefault(
                row => row.Item is not null && Equals(row.Item.Value, selectedValue));
        }

        // 没找到当前项时选第一张素材，不选动作行 —— 否则回车就直接"停止BGM"了。
        match ??= _rows.FirstOrDefault(row => row.Item is { IsActionRow: false });
        match ??= _rows.FirstOrDefault();
        _selectedRow = match;
        SelectedText.Text = BuildSelectedText(match);

        // 打开时把当前选中项所在组展开：否则一进来只看见一排折叠组，找不到现在用的是哪首。
        if (match?.GroupKey is { Length: > 0 } groupKey)
        {
            _expandedGroups.Add(groupKey);
        }
    }

    private void SelectRow(AssetPickerRow? row, bool scroll)
    {
        if (!ReferenceEquals(_selectedRow, row))
        {
            _selectedRow = row;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        SelectedText.Text = BuildSelectedText(row);
        UpdateSelectionVisuals();

        if (scroll && row is not null)
        {
            RowList.ScrollIntoView(row.Container);
        }
    }

    private void ToggleGroup(string? groupKey)
    {
        if (string.IsNullOrWhiteSpace(groupKey))
        {
            return;
        }

        if (!_expandedGroups.Remove(groupKey))
        {
            _expandedGroups.Add(groupKey);
        }

        ApplyView();

        // 收起 / 展开后把组头留在视野里，别因为重排跳走。
        var header = _groups
            .FirstOrDefault(group => string.Equals(group.Key, groupKey, StringComparison.OrdinalIgnoreCase))
            ?.Header;
        if (header is not null)
        {
            RowList.ScrollIntoView(header.Container);
        }
    }

    private void UpdateSelectionVisuals()
    {
        foreach (var row in _rows)
        {
            if (row.Kind == AssetPickerRowKind.Asset)
            {
                var selected = ReferenceEquals(row, _selectedRow);
                row.Highlight.Background = selected ? SelectedBackgroundBrush : _transparentBrush;
                row.Highlight.BorderBrush = selected ? AccentBrush : _transparentBrush;
                continue;
            }

            var chevron = row.Chevron;
            if (chevron is not null)
            {
                chevron.Glyph = _expandedGroups.Contains(row.GroupKey ?? string.Empty)
                    ? "\uE70D"
                    : "\uE76C";
            }

            var selectedMark = row.SelectedMark;
            if (selectedMark is not null)
            {
                var containsSelection = _selectedRow?.GroupKey is { Length: > 0 } key &&
                    string.Equals(key, row.GroupKey, StringComparison.OrdinalIgnoreCase);
                selectedMark.Visibility = containsSelection
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }
    }

    private static string BuildSelectedText(AssetPickerRow? row)
    {
        if (row?.Item is not { } item)
        {
            return string.Empty;
        }

        if (item.IsActionRow)
        {
            return $"已选：{item.Label}";
        }

        return string.IsNullOrWhiteSpace(item.IndexText) ? string.Empty : $"已选：{item.IndexText}";
    }

    private void MoveSelection(int delta)
    {
        if (_visibleSelectableRows.Count == 0)
        {
            return;
        }

        var currentIndex = _selectedRow is null ? -1 : _visibleSelectableRows.IndexOf(_selectedRow);
        var nextIndex = currentIndex < 0
            ? (delta > 0 ? 0 : _visibleSelectableRows.Count - 1)
            : Math.Clamp(currentIndex + delta, 0, _visibleSelectableRows.Count - 1);
        SelectRow(_visibleSelectableRows[nextIndex], scroll: true);
    }

    // ---------------- 事件 ----------------

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isApplyingFilter)
        {
            return;
        }

        ApplyView();
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Down)
        {
            e.Handled = true;
            MoveSelection(1);
            RowList.Focus(FocusState.Programmatic);
        }
    }

    private void RowList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Up:
                e.Handled = true;
                MoveSelection(-1);
                break;

            case VirtualKey.Down:
                e.Handled = true;
                MoveSelection(1);
                break;

            case VirtualKey.Enter:
                e.Handled = true;
                if (_selectedRow is not null)
                {
                    ConfirmRequested?.Invoke(this, EventArgs.Empty);
                }

                break;
        }
    }

    private void RowList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var row = FindRowFromSource(e.OriginalSource as DependencyObject);
        if (row?.Item is null)
        {
            return;
        }

        SelectRow(row, scroll: false);
        ConfirmRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _isApplyingFilter = true;
        _isRebuilding = true;
        try
        {
            SearchBox.Text = string.Empty;
            _selectedTags.Clear();
            foreach (var chip in TagPanel.Children.OfType<ToggleButton>())
            {
                chip.IsChecked = false;
            }
        }
        finally
        {
            _isRebuilding = false;
            _isApplyingFilter = false;
        }

        ApplyView();
    }

    private static AssetPickerRow? FindRowFromSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ListViewItem { Tag: AssetPickerRow row })
            {
                return row;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    // ---------------- 悬停试听 / 预览 ----------------

    private void AttachHover(ListViewItem container, AssetPickerItem item)
    {
        if (item.ToolTip is not null)
        {
            var toolTip = item.ToolTip;
            ToolTipService.SetToolTip(container, toolTip);
            // 服务自己弹的那条路（400 ms 兜底）也要靠左；右侧是剧情编辑器右栏，放左边不挡列表。
            ToolTipService.SetPlacement(container, PlacementMode.Left);

            // 默认悬停延迟（约 400 ms）在 WinUI 3 里改不了，所以自己计时提前打开。
            var hoverTimer = container.DispatcherQueue?.CreateTimer();
            if (hoverTimer is not null)
            {
                var isPointerOver = false;
                hoverTimer.Interval = TimeSpan.FromMilliseconds(HoverDelayMs);
                hoverTimer.IsRepeating = false;
                hoverTimer.Tick += (_, _) =>
                {
                    hoverTimer.Stop();
                    if (!isPointerOver)
                    {
                        return;
                    }

                    toolTip.PlacementTarget = container;
                    toolTip.Placement = PlacementMode.Left;
                    toolTip.IsOpen = true;
                };
                container.PointerEntered += (_, _) =>
                {
                    isPointerOver = true;
                    hoverTimer.Stop();
                    hoverTimer.Start();
                };
                container.PointerExited += (_, _) =>
                {
                    isPointerOver = false;
                    hoverTimer.Stop();
                    toolTip.IsOpen = false;
                };
            }
        }

        if (string.IsNullOrWhiteSpace(item.HoverAudioPath))
        {
            return;
        }

        var audioPath = item.HoverAudioPath!;
        var startFraction = item.HoverAudioStartFraction;
        var audioTimer = container.DispatcherQueue?.CreateTimer();
        if (audioTimer is null)
        {
            return;
        }

        var isPointerOverRow = false;
        audioTimer.Interval = TimeSpan.FromMilliseconds(HoverDelayMs);
        audioTimer.IsRepeating = false;
        audioTimer.Tick += (_, _) =>
        {
            audioTimer.Stop();
            if (isPointerOverRow)
            {
                // 第一次悬停时才建播放器：媒体栈初始化慢也不该拖住弹窗显示。
                _ = EnsureAudioPreview()?.PlayAsync(audioPath, startFraction);
            }
        };
        container.PointerEntered += (_, _) =>
        {
            isPointerOverRow = true;
            audioTimer.Stop();
            audioTimer.Start();
        };
        container.PointerExited += (_, _) =>
        {
            isPointerOverRow = false;
            audioTimer.Stop();
            _audioPreview?.Stop();
        };
    }

    private AudioPreviewPlayer? EnsureAudioPreview()
    {
        if (_audioPreview is not null)
        {
            return _audioPreview;
        }

        try
        {
            _audioPreview = new AudioPreviewPlayer();
            if (_previewAudioDuckingChanged is not null)
            {
                _audioPreview.PlaybackStateChanged += _previewAudioDuckingChanged;
            }
        }
        catch
        {
            // 没有音频设备 / 媒体栈异常也不该让"选素材"打不开。
            _audioPreview = null;
        }

        return _audioPreview;
    }

    private Brush SelectedBackgroundBrush =>
        _selectedBackgroundBrush ??= GetThemeBrush("SubtleFillColorSecondaryBrush");

    private Brush AccentBrush =>
        _accentBrush ??= GetThemeBrush("AccentFillColorDefaultBrush");

    /// <summary>
    /// 取主题画刷；键不存在时退回透明，不让"选素材"因为一个资源名崩掉。
    /// </summary>
    private Brush GetThemeBrush(string key)
    {
        try
        {
            return Application.Current.Resources[key] as Brush ?? _transparentBrush;
        }
        catch
        {
            return _transparentBrush;
        }
    }

    private enum AssetPickerRowKind
    {
        Asset,
        GroupHeader
    }

    private sealed class AssetPickerRow
    {
        public AssetPickerRowKind Kind { get; init; }

        public AssetPickerItem? Item { get; init; }

        public string? GroupKey { get; init; }

        public ListViewItem Container { get; init; } = null!;

        public Border Highlight { get; init; } = null!;

        public FontIcon? Chevron { get; init; }

        public FontIcon? SelectedMark { get; init; }
    }

    private sealed class AssetPickerGroup
    {
        public AssetPickerGroup(string key)
        {
            Key = key;
        }

        public string Key { get; }

        public List<AssetPickerItem> Items { get; } = [];

        public AssetPickerRow? Header { get; set; }
    }
}
