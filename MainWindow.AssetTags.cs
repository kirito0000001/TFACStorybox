using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using static GalExcleTools.Services.FileSystemUtility;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 素材库扁平标签：
/// · 一份 Tools/asset-metadata.json；
/// · 标签没有维度，颜色只作用于文字；
/// · 打标只在各详情页，分类卡右键「标签」打开该分类的标签管理；
/// · 路径栏漏斗放搜索和标签筛选。
/// </summary>
public sealed partial class MainWindow
{
    private readonly AssetMetadataService _assetMetadataService = new();
    private readonly HashSet<string> _selectedAssetFilterTags = new(StringComparer.OrdinalIgnoreCase);
    private string _assetFilterText = string.Empty;
    private string? _assetFilterCategoryKey;
    private string? _assetFilterLibraryPath;
    private bool _isRebuildingAssetFilterTags;
    private bool _isApplyingAssetFilterText;
    private bool _assetMetadataErrorReported;

    private bool HasActiveAssetFilter =>
        _assetFilterText.Length > 0 || _selectedAssetFilterTags.Count > 0;

    // ---------------- 筛选入口 ----------------

    private void PrepareAssetFilterForCategory(string categoryKey)
    {
        var libraryPath = _currentAssetLibrary?.Path;
        if (string.Equals(_assetFilterCategoryKey, categoryKey, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_assetFilterLibraryPath, libraryPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _assetFilterCategoryKey = categoryKey;
        _assetFilterLibraryPath = libraryPath;
        ClearAssetFilterState();
    }

    private void ResetAssetFilterForLanding()
    {
        _assetFilterCategoryKey = null;
        _assetFilterLibraryPath = null;
        ClearAssetFilterState();
        UpdateAssetLibraryFilterAvailability();
    }

    private void UpdateAssetLibraryFilterAvailability()
    {
        if (AssetLibraryFilterButton is null)
        {
            return;
        }

        var visible =
            !_browsingSourceFiles &&
            _chapterBrowserMode is null &&
            _currentAssetLibrary is not null &&
            !_isAssetCategoryLayerOpen &&
            !IsAssetDetailLayerOnTop &&
            !string.Equals(_currentAssetCategoryKey, "portraits", StringComparison.OrdinalIgnoreCase);

        AssetLibraryFilterButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AssetLibraryFilterFlyout_Opened(object? sender, object e)
    {
        _isApplyingAssetFilterText = true;
        try
        {
            AssetLibraryFilterSearchBox.Text = _assetFilterText;
        }
        finally
        {
            _isApplyingAssetFilterText = false;
        }

        RefreshAssetFilterTagsPanel();
        UpdateAssetFilterCount();
        AssetLibraryFilterSearchBox.Focus(FocusState.Programmatic);
        AssetLibraryFilterSearchBox.SelectAll();
    }

    private void AssetLibraryFilterSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isApplyingAssetFilterText)
        {
            return;
        }

        _assetFilterText = (AssetLibraryFilterSearchBox.Text ?? string.Empty).Trim();
        ApplyAssetFilter();
    }

    private void AssetLibraryFilterClearButton_Click(object sender, RoutedEventArgs e)
    {
        _assetFilterCategoryKey = _currentAssetCategoryKey;
        ClearAssetFilterState();
        ApplyAssetFilter();
    }

    private void ClearAssetFilterState()
    {
        _selectedAssetFilterTags.Clear();
        _assetFilterText = string.Empty;

        if (AssetLibraryFilterSearchBox is not null)
        {
            _isApplyingAssetFilterText = true;
            try
            {
                AssetLibraryFilterSearchBox.Text = string.Empty;
            }
            finally
            {
                _isApplyingAssetFilterText = false;
            }
        }

        RefreshAssetFilterTagsPanel();
        UpdateAssetFilterCount();
    }

    private void RefreshAssetFilterTagsPanel()
    {
        if (AssetLibraryFilterTagsPanel is null)
        {
            return;
        }

        _isRebuildingAssetFilterTags = true;
        try
        {
            AssetLibraryFilterTagsPanel.Children.Clear();
            var tagFolderPath = _currentAssetLibrary is null
                ? null
                : GetTagFolderPathForCategory(_currentAssetLibrary, _currentAssetCategoryKey);
            if (tagFolderPath is null)
            {
                AssetLibraryFilterTagsHeader.Text = "标签";
                AssetLibraryFilterTagsPanel.Children.Add(new TextBlock
                {
                    Text = "这个分类暂不支持标签，可以直接用上面的搜索框。",
                    Style = Application.Current.Resources["SubtleTextStyle"] as Style,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            var usages = GetCurrentCategoryTagUsages();
            var availableTags = new HashSet<string>(
                usages.Select(usage => usage.Tag),
                StringComparer.OrdinalIgnoreCase);
            _selectedAssetFilterTags.RemoveWhere(tag => !availableTags.Contains(tag));
            AssetLibraryFilterTagsHeader.Text = usages.Count == 0
                ? "标签"
                : $"标签（{usages.Count}）";

            if (usages.Count == 0)
            {
                AssetLibraryFilterTagsPanel.Children.Add(new TextBlock
                {
                    Text = "当前分类还没有标签。先在素材详情页打标。",
                    Style = Application.Current.Resources["SubtleTextStyle"] as Style,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            foreach (var usage in usages)
            {
                var tagText = new TextBlock
                {
                    Text = usage.Tag,
                    Foreground = new SolidColorBrush(
                        TagColorUtility.GetReadableTextColor(
                            usage.Color,
                            AssetLibraryFilterTagsPanel.ActualTheme)),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var checkBox = new CheckBox
                {
                    Content = tagText,
                    Tag = usage.Tag,
                    IsChecked = _selectedAssetFilterTags.Contains(usage.Tag),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinHeight = 30
                };
                checkBox.Checked += (_, _) => SetAssetFilterTag(usage.Tag, selected: true);
                checkBox.Unchecked += (_, _) => SetAssetFilterTag(usage.Tag, selected: false);
                AssetLibraryFilterTagsPanel.Children.Add(checkBox);
            }
        }
        finally
        {
            _isRebuildingAssetFilterTags = false;
        }
    }

    private void SetAssetFilterTag(string tag, bool selected)
    {
        if (_isRebuildingAssetFilterTags)
        {
            return;
        }

        if (selected)
        {
            _selectedAssetFilterTags.Add(tag);
        }
        else
        {
            _selectedAssetFilterTags.Remove(tag);
        }

        ApplyAssetFilter();
    }

    private void ApplyAssetFilter()
    {
        if (AssetBrowserHost is null)
        {
            return;
        }

        AssetBrowserHost.SetCardFilter(HasActiveAssetFilter ? MatchesAssetFilter : null);
        UpdateAssetFilterCount();
    }

    private void UpdateAssetFilterCount()
    {
        if (AssetLibraryFilterCountText is null)
        {
            return;
        }

        var total = AssetBrowserHost?.AssetCardCount ?? 0;
        var visible = AssetBrowserHost?.VisibleAssetCardCount ?? 0;
        AssetLibraryFilterCountText.Text = total == 0
            ? "没有素材"
            : HasActiveAssetFilter
                ? $"筛出 {visible} / {total} 个"
                : $"共 {total} 个";
    }

    private bool MatchesAssetFilter(object card)
    {
        if (!HasActiveAssetFilter)
        {
            return true;
        }

        if (card is not FrameworkElement element || element.Tag is null)
        {
            // 占位卡（+ / 新建）不参与筛选，保持可见。
            return true;
        }

        var (searchText, tags) = DescribeAssetForFilter(element.Tag);
        foreach (var token in _assetFilterText.Split(
                     [' ', '\t', '\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var normalized = token.TrimStart('#');
            if (normalized.Length > 0 &&
                !searchText.Contains(normalized, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var selectedTag in _selectedAssetFilterTags)
        {
            if (!tags.Contains(selectedTag, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private (string SearchText, List<string> Tags) DescribeAssetForFilter(object tag)
    {
        var parts = new List<string>();
        var tags = new List<string>();

        switch (tag)
        {
            case string path:
                parts.Add(Path.GetFileNameWithoutExtension(path));
                tags.AddRange(GetTagsSafe(path));
                break;

            case AssetVariantGroup group:
                parts.Add(group.Key);
                foreach (var path in group.Paths)
                {
                    parts.Add(Path.GetFileNameWithoutExtension(path));
                    foreach (var item in GetTagsSafe(path))
                    {
                        if (!tags.Contains(item, StringComparer.OrdinalIgnoreCase))
                        {
                            tags.Add(item);
                        }
                    }
                }

                break;

            case FunctionEntry function:
                parts.Add(function.Name);
                parts.Add(function.Indicator);
                parts.Add(function.Category);
                parts.Add(function.Description);
                break;

            case CharacterFilterEntry filter:
                parts.Add(filter.Remark);
                parts.Add(filter.Id);
                break;

            case CharacterInfo character:
                parts.Add(character.Name);
                parts.Add(character.Code);
                break;

            default:
                parts.Add(tag.ToString() ?? string.Empty);
                break;
        }

        parts.AddRange(tags);
        return (string.Join("\n", parts), tags);
    }

    private IReadOnlyList<AssetTagUsage> GetCurrentCategoryTagUsages()
    {
        if (_currentAssetLibrary is null)
        {
            return [];
        }

        var folderPath = GetTagFolderPathForCategory(_currentAssetLibrary, _currentAssetCategoryKey);
        if (folderPath is null)
        {
            return [];
        }

        try
        {
            return _assetMetadataService.GetTagsInFolder(_currentAssetLibrary, folderPath);
        }
        catch (Exception error)
        {
            ReportAssetMetadataError(error);
            return [];
        }
    }

    private string? GetTagFolderPathForCategory(AssetLibraryInfo assetLibrary, string? categoryKey)
    {
        return categoryKey switch
        {
            "backgrounds" => GetBackgroundFolderPath(assetLibrary),
            "props" => GetPropImageFolderPath(assetLibrary),
            "music" => GetMusicFolderPath(assetLibrary),
            "ambient" => GetAmbientSoundFolderPath(assetLibrary),
            "soundeffects" => GetSoundEffectFolderPath(assetLibrary),
            "videos" => GetVideoFolderPath(assetLibrary),
            _ => null
        };
    }

    private List<string> GetTagsSafe(string assetPath)
    {
        if (_currentAssetLibrary is null)
        {
            return [];
        }

        try
        {
            return _assetMetadataService.GetTags(_currentAssetLibrary, assetPath).ToList();
        }
        catch (Exception error)
        {
            ReportAssetMetadataError(error);
            return [];
        }
    }

    private string GetTagColorSafe(string tag)
    {
        if (_currentAssetLibrary is null)
        {
            return TagColorUtility.Palette[0];
        }

        try
        {
            return _assetMetadataService.GetTagColor(_currentAssetLibrary, tag);
        }
        catch (Exception error)
        {
            ReportAssetMetadataError(error);
            return TagColorUtility.GetAutoColor(tag);
        }
    }

    private void ReportAssetMetadataError(Exception error)
    {
        if (_assetMetadataErrorReported)
        {
            return;
        }

        _assetMetadataErrorReported = true;
        ShowFloatingTip(
            InfoBarSeverity.Error,
            "标签数据读取失败",
            "asset-metadata.json 没有被覆盖；先修好这个文件，再继续打标。",
            error,
            "读取素材库标签元数据失败");
    }

    // ---------------- 详情页标签条 ----------------

    private void RefreshAssetTagStrip(AssetTagStrip strip, string? assetPath)
    {
        if (_currentAssetLibrary is null || string.IsNullOrWhiteSpace(assetPath) || !File.Exists(assetPath))
        {
            strip.SetTags([]);
            strip.SetEditable(false);
            return;
        }

        var tags = GetTagsSafe(assetPath)
            .Select(tag => new AssetTagDisplay(tag, GetTagColorSafe(tag)))
            .ToList();
        strip.SetTags(tags);
        strip.SetEditable(true);
    }

    private void RefreshAllAssetTagStrips()
    {
        RefreshAssetTagStrip(BgmTagStrip, _playingMusicPath);
        RefreshAssetTagStrip(VideoTagStrip, _playingVideoPath);
        if (BackgroundImageViewerPage.Visibility == Visibility.Visible &&
            _viewingBackgroundImagePath is not null)
        {
            RefreshAssetTagStrip(BackgroundImageViewerTagStrip, _viewingBackgroundImagePath);
        }
    }

    private async void BgmTagStrip_EditRequested(object? sender, EventArgs e)
    {
        if (_playingMusicPath is not null)
        {
            await EditAssetTagsAsync(_playingMusicPath);
        }
    }

    private async void VideoTagStrip_EditRequested(object? sender, EventArgs e)
    {
        if (_playingVideoPath is not null)
        {
            await EditAssetTagsAsync(_playingVideoPath);
        }
    }

    private async void BackgroundImageViewerTagStrip_EditRequested(object? sender, EventArgs e)
    {
        if (_viewingBackgroundImagePath is not null)
        {
            await EditAssetTagsAsync(_viewingBackgroundImagePath);
        }
    }

    private async Task EditAssetTagsAsync(string assetPath)
    {
        if (_currentAssetLibrary is null || !File.Exists(assetPath))
        {
            return;
        }

        var currentTags = new HashSet<string>(GetTagsSafe(assetPath), StringComparer.OrdinalIgnoreCase);
        var allTags = new List<string>();
        try
        {
            allTags = _assetMetadataService.GetAllTagNames(_currentAssetLibrary).ToList();
        }
        catch (Exception error)
        {
            ReportAssetMetadataError(error);
        }

        var panel = new StackPanel
        {
            Width = 420,
            Spacing = 10
        };
        panel.Children.Add(new TextBlock
        {
            Text = Path.GetFileNameWithoutExtension(assetPath),
            Style = Application.Current.Resources["SubtleTextStyle"] as Style,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var checkBoxes = new List<CheckBox>();
        var tagListPanel = new StackPanel { Spacing = 2 };
        if (allTags.Count == 0)
        {
            tagListPanel.Children.Add(new TextBlock
            {
                Text = "还没有标签，先在下面新建一个。",
                Style = Application.Current.Resources["SubtleTextStyle"] as Style
            });
        }
        else
        {
            foreach (var tag in allTags)
            {
                var tagText = new TextBlock
                {
                    Text = tag,
                    Foreground = new SolidColorBrush(
                        TagColorUtility.GetReadableTextColor(
                            GetTagColorSafe(tag),
                            RootGrid.ActualTheme))
                };
                var checkBox = new CheckBox
                {
                    Content = tagText,
                    Tag = tag,
                    IsChecked = currentTags.Contains(tag),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinHeight = 30
                };
                checkBoxes.Add(checkBox);
                tagListPanel.Children.Add(checkBox);
            }
        }

        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 260,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = tagListPanel
        });

        var newTagBox = new TextBox
        {
            PlaceholderText = "新标签，例如：紧张"
        };
        var colorCombo = CreateTagColorComboBox(TagColorUtility.Palette[0]);
        var newTagRow = new Grid { ColumnSpacing = 8 };
        newTagRow.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star)
        });
        newTagRow.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto
        });
        newTagRow.Children.Add(newTagBox);
        Grid.SetColumn(colorCombo, 1);
        newTagRow.Children.Add(colorCombo);
        panel.Children.Add(new TextBlock
        {
            Text = "新建标签 / 颜色",
            Style = Application.Current.Resources["SubtleTextStyle"] as Style
        });
        panel.Children.Add(newTagRow);

        var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
            "标签",
            panel,
            "保存",
            "取消"));
        if (result != DialogResultKind.Primary)
        {
            return;
        }

        var selectedTags = checkBoxes
            .Where(checkBox => checkBox.IsChecked == true && checkBox.Tag is string)
            .Select(checkBox => (string)checkBox.Tag)
            .ToList();
        var newTag = (newTagBox.Text ?? string.Empty).Trim();
        var newColor = GetSelectedTagColor(colorCombo);
        if (newTag.Length > 0)
        {
            try
            {
                // 已有标签直接复用，不在“新建”框里顺手改掉全库颜色。
                if (!allTags.Contains(newTag, StringComparer.OrdinalIgnoreCase))
                {
                    _assetMetadataService.EnsureTag(_currentAssetLibrary, newTag, newColor);
                }
            }
            catch (Exception error)
            {
                ReportAssetMetadataError(error);
                return;
            }

            if (!selectedTags.Contains(newTag, StringComparer.OrdinalIgnoreCase))
            {
                selectedTags.Add(newTag);
            }
        }

        try
        {
            _assetMetadataService.SetTags(_currentAssetLibrary, assetPath, selectedTags);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "标签保存失败",
                error.Message,
                error,
                "保存素材标签失败");
            return;
        }

        RefreshAllAssetTagStrips();
        RefreshAssetFilterTagsPanel();
        ApplyAssetFilter();
        ShowFloatingTip(InfoBarSeverity.Success, "标签已保存", Path.GetFileName(assetPath));
    }

    // ---------------- 分类卡「标签」管理 ----------------

    private async Task ShowAssetCategoryTagManagerAsync(AssetCategoryEntry entry)
    {
        if (_currentAssetLibrary is null)
        {
            return;
        }

        var folderPath = GetTagFolderPathForCategory(_currentAssetLibrary, entry.Key);
        if (folderPath is null)
        {
            return;
        }

        List<AssetTagUsage> usages;
        try
        {
            usages = _assetMetadataService.GetTagsInFolder(_currentAssetLibrary, folderPath).ToList();
        }
        catch (Exception error)
        {
            ReportAssetMetadataError(error);
            return;
        }

        var panel = new StackPanel
        {
            Width = 520,
            Spacing = 10
        };
        panel.Children.Add(new TextBlock
        {
            Text = "标签是全库共用的；在这里改名/改色，其他分类里的同名标签也会跟着变。",
            Style = Application.Current.Resources["SubtleTextStyle"] as Style,
            TextWrapping = TextWrapping.Wrap
        });

        if (usages.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "这个分类还没有标签。先在素材详情页打标。",
                Style = Application.Current.Resources["SubtleTextStyle"] as Style
            });
        }

        var rows = new List<(string OldTag, TextBox NameBox, ComboBox ColorCombo)>();
        var rowsPanel = new StackPanel { Spacing = 6 };
        foreach (var usage in usages)
        {
            var nameBox = new TextBox
            {
                Text = usage.Tag,
                Width = 230,
                Foreground = new SolidColorBrush(
                    TagColorUtility.GetReadableTextColor(usage.Color, RootGrid.ActualTheme))
            };
            var colorCombo = CreateTagColorComboBox(usage.Color);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto
            });
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto
            });
            row.Children.Add(nameBox);
            Grid.SetColumn(colorCombo, 1);
            row.Children.Add(colorCombo);
            var countText = new TextBlock
            {
                Text = $"{usage.AssetCount} 个素材",
                VerticalAlignment = VerticalAlignment.Center,
                Style = Application.Current.Resources["SubtleTextStyle"] as Style
            };
            Grid.SetColumn(countText, 2);
            row.Children.Add(countText);
            rowsPanel.Children.Add(row);
            rows.Add((usage.Tag, nameBox, colorCombo));
        }

        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = rowsPanel
        });

        var result = usages.Count == 0
            ? await _dialogService.ShowContentAsync(new ContentDialogRequest(
                $"标签 · {entry.Title}",
                panel,
                "关闭",
                string.Empty))
            : await _dialogService.ShowContentAsync(new ContentDialogRequest(
                $"标签 · {entry.Title}",
                panel,
                "保存",
                "取消"));
        if (usages.Count == 0 || result != DialogResultKind.Primary)
        {
            return;
        }

        var changedRows = rows
            .Select(row => new
            {
                row.OldTag,
                NewName = AssetMetadataService.NormalizeTagName(
                    string.IsNullOrWhiteSpace(row.NameBox.Text) ? row.OldTag : row.NameBox.Text)
            })
            .Where(row => !string.Equals(row.OldTag, row.NewName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (changedRows.Any(row => changedRows.Any(other =>
                !string.Equals(other.OldTag, row.OldTag, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(other.OldTag, row.NewName, StringComparison.OrdinalIgnoreCase))))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "同一批改名冲突",
                "新标签名与另一个正在改名的旧标签重名。请分批保存，避免交换或链式改名错位。");
            return;
        }

        try
        {
            foreach (var row in rows)
            {
                var newName = (row.NameBox.Text ?? string.Empty).Trim();
                if (newName.Length == 0)
                {
                    newName = row.OldTag;
                }

                if (!string.Equals(newName, row.OldTag, StringComparison.OrdinalIgnoreCase))
                {
                    _assetMetadataService.RenameTag(_currentAssetLibrary, row.OldTag, newName);
                }

                var newColor = GetSelectedTagColor(row.ColorCombo);
                if (!string.Equals(
                    TagColorUtility.NormalizeColor(newColor, newName),
                    TagColorUtility.NormalizeColor(
                        _assetMetadataService.GetTagColor(_currentAssetLibrary, newName),
                        newName),
                    StringComparison.OrdinalIgnoreCase))
                {
                    _assetMetadataService.SetTagColor(_currentAssetLibrary, newName, newColor);
                }
            }
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "标签管理保存失败",
                error.Message,
                error,
                "保存分类标签管理失败");
            return;
        }

        RefreshAllAssetTagStrips();
        RefreshAssetFilterTagsPanel();
        ApplyAssetFilter();
        ShowFloatingTip(InfoBarSeverity.Success, "标签管理已保存", entry.Title);
    }

    private ComboBox CreateTagColorComboBox(string selectedColor)
    {
        var comboBox = new ComboBox
        {
            Width = 150
        };

        var normalizedSelection = TagColorUtility.NormalizeColor(selectedColor, selectedColor);
        ComboBoxItem? selectedItem = null;
        foreach (var color in TagColorUtility.Palette)
        {
            var swatch = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(TagColorUtility.ParseColor(color))
            };
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    swatch,
                    new TextBlock
                    {
                        Text = color,
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            };
            var item = new ComboBoxItem
            {
                Content = content,
                Tag = color
            };
            comboBox.Items.Add(item);
            if (string.Equals(
                TagColorUtility.NormalizeColor(color, color),
                normalizedSelection,
                StringComparison.OrdinalIgnoreCase))
            {
                selectedItem = item;
            }
        }

        if (selectedItem is not null)
        {
            comboBox.SelectedItem = selectedItem;
        }
        else
        {
            comboBox.SelectedIndex = 0;
        }

        return comboBox;
    }

    private static string GetSelectedTagColor(ComboBox comboBox)
    {
        return comboBox.SelectedItem is ComboBoxItem { Tag: string color }
            ? color
            : TagColorUtility.Palette[0];
    }

    // ---------------- 改名/重排迁移 ----------------

    private void MigrateAssetTagPath(string oldPath, string newPath)
    {
        if (_currentAssetLibrary is not null)
        {
            MigrateAssetTagPath(_currentAssetLibrary, oldPath, newPath);
        }
    }

    private void MigrateAssetTagPath(AssetLibraryInfo library, string oldPath, string newPath)
    {
        if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
        {
            return;
        }

        try
        {
            _assetMetadataService.MigratePath(library, oldPath, newPath);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "标签迁移失败",
                "文件已改名，但标签键没跟上；标签条目还保留着，可在标签管理里处理。",
                error,
                "迁移素材标签路径失败");
        }
    }

    /// <summary>
    /// 整批重排/删除后的路径迁移。调用方传**重命名前仍在场的旧列表**和**重命名后的最终列表**：
    /// 删除场景不要把已删文件放进 before，否则会把它后面的标签整体错配一格。
    /// </summary>
    private void MigrateAssetTagPaths(
        IReadOnlyList<string> beforePaths,
        IReadOnlyList<string> afterPaths,
        IReadOnlyList<string>? preNormalizeOrder = null)
    {
        if (_currentAssetLibrary is not null)
        {
            MigrateAssetTagPaths(_currentAssetLibrary, beforePaths, afterPaths, preNormalizeOrder);
        }
    }

    private void MigrateAssetTagPaths(
        AssetLibraryInfo library,
        IReadOnlyList<string> beforePaths,
        IReadOnlyList<string> afterPaths,
        IReadOnlyList<string>? preNormalizeOrder = null)
    {
        if (beforePaths.Count == 0 ||
            afterPaths.Count == 0)
        {
            return;
        }

        var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (preNormalizeOrder is { Count: > 0 })
        {
            // 新增副本/插入项时 before 和 after 数量不同。拿“重命名前的目标顺序”按路径
            // 找旧文件的新位置：旧文件都还在目标顺序里，新副本没有旧标签，自然不参与。
            foreach (var oldPath in beforePaths)
            {
                var newIndex = FindPathIndexInList(preNormalizeOrder, oldPath);
                if (newIndex >= 0 && newIndex < afterPaths.Count &&
                    !string.Equals(oldPath, afterPaths[newIndex], StringComparison.OrdinalIgnoreCase))
                {
                    renames[oldPath] = afterPaths[newIndex];
                }
            }
        }
        else
        {
            if (beforePaths.Count != afterPaths.Count)
            {
                // 数量不一致又不知道新顺序（例如自动规范化把 jpg 转成 png）没法配对；
                // 宁可让旧标签暂留成“丢失”，也不要错配到另一张图。
                return;
            }

            for (var index = 0; index < beforePaths.Count; index++)
            {
                if (!string.Equals(
                    beforePaths[index],
                    afterPaths[index],
                    StringComparison.OrdinalIgnoreCase))
                {
                    renames[beforePaths[index]] = afterPaths[index];
                }
            }
        }

        if (renames.Count == 0)
        {
            return;
        }

        try
        {
            _assetMetadataService.MigratePaths(library, renames);
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "标签迁移失败",
                "文件已重排，但部分标签键没跟上；标签条目还保留着，可在标签管理里处理。",
                error,
                "批量迁移素材标签路径失败");
        }
    }

    private static int FindPathIndexInList(IReadOnlyList<string> paths, string path)
    {
        for (var index = 0; index < paths.Count; index++)
        {
            if (PathsEqual(paths[index], path))
            {
                return index;
            }
        }

        return -1;
    }

}
