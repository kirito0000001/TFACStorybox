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
    private readonly HashSet<string> _selectedTags = new(StringComparer.OrdinalIgnoreCase);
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

    public AssetPicker()
    {
        InitializeComponent();

        // ListView 自己会吃掉方向键，挂 handledEventsToo 才收得到。
        // 双击走 XAML 事件（ListView 不处理它），键盘走这里。
        RowList.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(RowList_KeyDown), handledEventsToo: true);

        ActualThemeChanged += (_, _) =>
        {
            // 标签色是"按主题把文字调亮/调暗"，换主题要重铺一遍。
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
        _rows.Clear();
        _visibleSelectableRows.Clear();
        _selectedRow = null;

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

        foreach (var item in _items)
        {
            if (!item.IsActionRow)
            {
                _rows.Add(CreateAssetRow(item, indent: 0));
            }
        }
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
            Container = container,
            Highlight = highlight
        };
        container.Tag = row;

        AttachHover(container, item);
        return row;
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

        var visible = new List<AssetPickerRow>();
        foreach (var row in _rows)
        {
            if (row.Item is null)
            {
                continue;
            }

            // 动作行永远可见；素材行没筛选时全显示，有筛选时逐条匹配。
            if (row.Item.IsActionRow || !filterActive || Matches(row.Item, tokens))
            {
                visible.Add(row);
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
        _visibleSelectableRows.AddRange(visible);

        var visibleAssets = visible.Count(row => row.Item is { IsActionRow: false });
        UpdateFooter(filterActive, visibleAssets);
        UpdateEmpty(filterActive);

        // 当前选中项被筛掉了才改选第一条素材；否则保持原选中。
        if (_selectedRow is not null && !visible.Contains(_selectedRow))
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

    private void UpdateSelectionVisuals()
    {
        foreach (var row in _rows)
        {
            var selected = ReferenceEquals(row, _selectedRow);
            row.Highlight.Background = selected ? SelectedBackgroundBrush : _transparentBrush;
            row.Highlight.BorderBrush = selected ? AccentBrush : _transparentBrush;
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

    private void RowList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ListViewItem { Tag: AssetPickerRow row })
        {
            SelectRow(row, scroll: false);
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
                ConfirmRequested?.Invoke(this, EventArgs.Empty);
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
        _selectedBackgroundBrush ??=
            Application.Current.Resources["SubtleFillColorSecondaryBrush"] as Brush ?? _transparentBrush;

    private Brush AccentBrush =>
        _accentBrush ??=
            Application.Current.Resources["AccentFillColorDefaultBrush"] as Brush ?? _transparentBrush;

    private enum AssetPickerRowKind
    {
        Asset
    }

    private sealed class AssetPickerRow
    {
        public AssetPickerRowKind Kind { get; init; }

        public AssetPickerItem? Item { get; init; }

        public ListViewItem Container { get; init; } = null!;

        public Border Highlight { get; init; } = null!;
    }
}
