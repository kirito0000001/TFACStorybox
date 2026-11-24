using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace GalExcleTools.Views;

internal static class StoryDialogContentFactory
{
    public static FunctionSelectionDialogContent CreateFunctionSelectionContent(
        IReadOnlyList<FunctionEntry> functions,
        string nextChoiceIndicator)
    {
        return new FunctionSelectionDialogContent(functions, nextChoiceIndicator);
    }

    public static UIElement CreateCurrentStoryChoicesContent(
        IReadOnlyList<string> choices,
        IReadOnlyDictionary<string, List<string>> noteMap)
    {
        var choicesPanel = new StackPanel
        {
            Spacing = 16
        };
        foreach (var choice in choices)
        {
            noteMap.TryGetValue(choice, out var notes);
            var choicePanel = new StackPanel
            {
                Spacing = 8
            };
            choicePanel.Children.Add(DialogContentFactory.CreateResultHeading(choice));

            if (notes is { Count: > 0 })
            {
                for (var i = 0; i < notes.Count; i++)
                {
                    var row = CreateChoiceNoteRow(
                        $"选项 {i + 1}",
                        string.IsNullOrWhiteSpace(notes[i]) ? "无备注" : notes[i],
                        isReadOnly: true);
                    choicePanel.Children.Add(row);
                }
            }
            else
            {
                choicePanel.Children.Add(DialogContentFactory.CreateSubtleParagraph("无备注"));
            }

            choicesPanel.Children.Add(choicePanel);
        }

        return new ScrollViewer
        {
            Width = 520,
            MaxHeight = 420,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = choicesPanel
        };
    }

    public static StorySectionImportDialogContent CreateStorySectionImportContent(
        Func<Task> pickCsvFilesAsync,
        Func<IReadOnlyList<string>, Task> acceptDroppedFilesAsync)
    {
        return new StorySectionImportDialogContent(pickCsvFilesAsync, acceptDroppedFilesAsync);
    }

    public static FrameworkElement CreateStoryCsvCompatibilityContent(
        string sourceCsvPath,
        StoryCsvCompatibility compatibility)
    {
        var panel = new StackPanel
        {
            Spacing = 8,
            MaxWidth = 520
        };

        panel.Children.Add(new TextBlock
        {
            Text = $"文件：{System.IO.Path.GetFileName(sourceCsvPath)}",
            TextWrapping = TextWrapping.Wrap
        });

        panel.Children.Add(new InfoBar
        {
            IsOpen = true,
            IsClosable = false,
            Severity = compatibility.IsCompatible ? InfoBarSeverity.Success : InfoBarSeverity.Error,
            Title = compatibility.IsCompatible ? "结构体兼容" : "结构体不兼容",
            Message = compatibility.IsCompatible
                ? "CSV 表头可以映射到当前 FStoryStruct。额外列会在导入副本中忽略。"
                : "CSV 表头缺少剧情表必要字段，已取消导入。"
        });

        if (compatibility.MissingColumns.Count > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"缺少字段：{string.Join(", ", compatibility.MissingColumns)}",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush
            });
        }

        if (compatibility.ExtraColumns.Count > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"额外字段：{string.Join(", ", compatibility.ExtraColumns.Take(12))}{(compatibility.ExtraColumns.Count > 12 ? " ..." : string.Empty)}",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Application.Current.Resources["SystemFillColorCautionBrush"] as Brush
            });
        }

        return panel;
    }

    public static SelectionDialogRequest<StoryObjectChoice> CreateStorySimpleChoiceRequest(
        string title,
        IReadOnlyList<StoryObjectChoice> choices)
    {
        return CreateStoryChoiceRequestCore(
            title,
            choices.Select(choice => new SelectionDialogItem<StoryObjectChoice>(
                choice.DisplayName,
                choice,
                // 特殊音效这类"选一个值"的弹窗也吃悬停试听（从头播）。
                HoverAudioPath: choice.AudioPath,
                HoverAudioStartFraction: choice.AudioStartFraction)).ToList());
    }

    /// <summary>
    /// 带预览图的选择请求。
    ///
    /// 【2026-10-16 回退】当天试过让它走「图片条带」（Controls/ImageStripPicker，
    /// 上方大图 + 下方横向缩略图）。用户看过之后觉得不合适，要求**立绘的选择改回原样**，
    /// 于是这里恢复成原来那套：每一项挂一个懒加载的悬停预览（ToolTip）。
    /// 条带控件与 SelectionDialogItem.ImagePath 都留着没删 —— 哪天要再试，把这里改成传
    /// ImagePath 就切回去了（判据在 WinUiDialogService.SelectAsync）。
    /// </summary>
    public static async Task<SelectionDialogRequest<StoryObjectChoice>> CreateStoryPreviewChoiceRequestAsync(
        string title,
        IReadOnlyList<StoryObjectChoice> choices)
    {
        var items = new List<SelectionDialogItem<StoryObjectChoice>>();
        foreach (var choice in choices)
        {
            // ⚠️ 这个守卫**不能省**：角色的选择框、滤镜的选择框都不带预览图
            //（PreviewPaths 是 null），直接喂给 CreateStoryChoicePreviewToolTipAsync
            // 就会在它里面的 previewPaths.Where(...) 上抛 ArgumentNullException。
            //
            // 【2026-10-16】回退「图片条带」那次把这个守卫弄丢了，表现是
            // **右键→角色点不开面板**（滤镜那条同理），异常还被菜单的 async void 吃掉、
            // 只留在 crash.log 里（当晚 18:57 连报 4 次）。
            // 注意：菜单项没有图时应该给**空 ToolTip**（null），不是给一个空的预览框 ——
            // 所以守卫放这里，而不是让下面那个方法返回一个空框。
            ToolTip? toolTip = null;
            if (choice.PreviewPaths is { Count: > 0 })
            {
                toolTip = await CreateStoryChoicePreviewToolTipAsync(choice.PreviewPaths);
            }

            items.Add(new SelectionDialogItem<StoryObjectChoice>(choice.DisplayName, choice, toolTip));
        }

        return CreateStoryChoiceRequestCore(title, items);
    }

    /// <summary>这一项拿哪张图当缩略图：从后往前找第一个能当预览的路径（条带封存期间暂时没人调用）。</summary>
    private static string? GetChoiceRepresentativeImagePath(StoryObjectChoice choice)
    {
        if (choice.PreviewPaths is not { Count: > 0 })
        {
            return null;
        }

        for (var index = choice.PreviewPaths.Count - 1; index >= 0; index--)
        {
            if (IsPreviewableImagePath(choice.PreviewPaths[index]))
            {
                return choice.PreviewPaths[index];
            }
        }

        return null;
    }

    private static SelectionDialogRequest<StoryObjectChoice> CreateStoryChoiceRequestCore(
        string title,
        IReadOnlyList<SelectionDialogItem<StoryObjectChoice>> items)
    {
        return new SelectionDialogRequest<StoryObjectChoice>(
            title,
            "选择一个项目后确认。",
            items,
            "确定",
            "取消",
            420,
            420);
    }

    /// <summary>
    /// 悬停预览：延迟解码 + 640×360 那一档。
    ///
    /// <paramref name="decodePixelWidth"/> 0 = 按显示宽度 ×1.5 解码（照顾 150% 缩放），
    /// 背景图源文件常有 4K，按显示尺寸解码能省一大块内存，也不至于糊。
    /// </summary>
    public static ToolTip CreateLazyImagePreviewToolTip(
        string previewPath,
        double width = 360,
        double height = 220,
        int decodePixelWidth = 0)
    {
        var image = new Image
        {
            Width = width,
            Height = height,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var decodeWidth = decodePixelWidth > 0
            ? decodePixelWidth
            : (int)Math.Ceiling(width * 1.5);
        var toolTip = new ToolTip
        {
            // ⚠️ 默认 ToolTip 样式把 MaxWidth 限在 320（generic.xaml 的 ToolTipMaxWidth），
            // 640×360 的预览会被裁成一条 —— 必须显式放宽，模板是 TemplateBinding 到这里的。
            MaxWidth = width + 24,
            Content = new Border
            {
                Padding = new Thickness(8),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(238, 30, 30, 30)),
                CornerRadius = new CornerRadius(6),
                Child = image
            }
        };
        var previewRequestId = 0;

        toolTip.Opened += async (_, _) =>
        {
            var requestId = ++previewRequestId;
            if (await LoadPreviewImageAsync(image, previewPath, decodeWidth) &&
                requestId == previewRequestId &&
                toolTip.IsOpen)
            {
                image.Visibility = Visibility.Visible;
                return;
            }

            image.Source = null;
            if (requestId == previewRequestId)
            {
                toolTip.IsOpen = false;
            }
        };
        toolTip.Closed += (_, _) =>
        {
            previewRequestId++;
            image.Source = null;
            image.Visibility = Visibility.Collapsed;
        };

        return toolTip;
    }

    private static async Task<ToolTip> CreateStoryChoicePreviewToolTipAsync(IReadOnlyList<string> previewPaths)
    {
        var grid = new Grid
        {
            Width = 220,
            Height = 320,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(224, 36, 36, 36))
        };

        foreach (var previewPath in previewPaths.Where(IsPreviewableImagePath))
        {
            var image = new Image
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(image);
            await LoadPreviewImageAsync(image, previewPath);
        }

        return new ToolTip
        {
            Content = new Border
            {
                Padding = new Thickness(8),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(238, 30, 30, 30)),
                CornerRadius = new CornerRadius(6),
                Child = grid
            }
        };
    }

    private static async Task<bool> LoadPreviewImageAsync(Image image, string imagePath, int decodePixelWidth = 0)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(imagePath);
            using var stream = await file.OpenReadAsync();
            var bitmap = new BitmapImage();
            if (decodePixelWidth > 0)
            {
                bitmap.DecodePixelWidth = decodePixelWidth;
            }

            await bitmap.SetSourceAsync(stream);
            image.Source = bitmap;
            return true;
        }
        catch
        {
            image.Source = null;
            return false;
        }
    }

    private static bool IsPreviewableImagePath(string path)
    {
        var extension = System.IO.Path.GetExtension(path);
        return string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".webp", StringComparison.OrdinalIgnoreCase);
    }

    private static Grid CreateChoiceNoteRow(string label, string text, bool isReadOnly)
    {
        var row = new Grid
        {
            ColumnSpacing = 8
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var noteBox = new TextBox
        {
            Text = text,
            IsReadOnly = isReadOnly,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = isReadOnly ? 0 : 42,
            PlaceholderText = isReadOnly ? string.Empty : "例如：接受邀请"
        };
        Grid.SetColumn(noteBox, 1);
        row.Children.Add(noteBox);
        return row;
    }
}

internal sealed class FunctionSelectionDialogContent
{
    private readonly IReadOnlyList<FunctionSelectionRow> _rows;
    private readonly AutoSuggestBox _searchBox;
    private readonly ListView _listView;
    private readonly TextBlock _emptyText;

    public FunctionSelectionDialogContent(
        IReadOnlyList<FunctionEntry> functions,
        string nextChoiceIndicator)
    {
        _rows = functions
            .Select(function =>
            {
                var indicator = StoryFunctionService.IsChoiceFunctionTemplate(function)
                    ? nextChoiceIndicator
                    : function.Indicator;
                return new FunctionSelectionRow(
                    function,
                    function.Name,
                    indicator,
                    $"{function.Name} {indicator}");
            })
            .ToList();

        _listView = new ListView
        {
            Width = 560,
            MaxHeight = 460,
            SelectionMode = ListViewSelectionMode.Single,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        _searchBox = new AutoSuggestBox
        {
            PlaceholderText = "搜索中文名称或英文代码",
            QueryIcon = new SymbolIcon(Symbol.Find),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _searchBox.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                RefreshRows(_searchBox.Text);
            }
        };
        _searchBox.QuerySubmitted += (_, _) =>
        {
            if (_listView.SelectedItem is null && _listView.Items.Count > 0)
            {
                _listView.SelectedIndex = 0;
            }
            _listView.Focus(FocusState.Keyboard);
        };

        _emptyText = new TextBlock
        {
            Text = "没有匹配的函数",
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = 0.6,
            Visibility = Visibility.Collapsed
        };

        Content = new StackPanel
        {
            Width = 560,
            Spacing = 10,
            Children =
            {
                _searchBox,
                _listView,
                _emptyText
            }
        };
        RefreshRows(string.Empty);
    }

    public StackPanel Content { get; }

    public FunctionEntry? SelectedFunction =>
        (_listView.SelectedItem as ListViewItem)?.Tag as FunctionEntry;

    public void AttachDialog(ContentDialog dialog)
    {
        dialog.IsPrimaryButtonEnabled = SelectedFunction is not null;
        _listView.SelectionChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled = SelectedFunction is not null;
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = SelectedFunction is null;
        dialog.Opened += (_, _) => _searchBox.Focus(FocusState.Keyboard);
    }

    private void RefreshRows(string searchText)
    {
        var query = searchText.Trim();
        var filteredRows = string.IsNullOrWhiteSpace(query)
            ? _rows
            : _rows.Where(row => row.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        _listView.Items.Clear();
        foreach (var row in filteredRows)
        {
            var primaryText = new TextBlock
            {
                Text = row.DisplayName,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            var secondaryText = new TextBlock
            {
                Text = row.Indicator,
                FontSize = 12,
                Opacity = 0.6,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            var listItem = new ListViewItem
            {
                MinHeight = 56,
                Padding = new Thickness(10, 5, 10, 5),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        primaryText,
                        secondaryText
                    }
                },
                Tag = row.Function
            };
            ToolTipService.SetToolTip(listItem, row.Indicator);
            _listView.Items.Add(listItem);
        }

        _listView.SelectedIndex = _listView.Items.Count > 0 ? 0 : -1;
        _emptyText.Visibility = _listView.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record FunctionSelectionRow(
        FunctionEntry Function,
        string DisplayName,
        string Indicator,
        string SearchText);
}

internal sealed class StorySectionImportDialogContent
{
    private readonly Func<Task> _pickCsvFilesAsync;
    private readonly Func<IReadOnlyList<string>, Task> _acceptDroppedFilesAsync;

    public StorySectionImportDialogContent(
        Func<Task> pickCsvFilesAsync,
        Func<IReadOnlyList<string>, Task> acceptDroppedFilesAsync)
    {
        _pickCsvFilesAsync = pickCsvFilesAsync;
        _acceptDroppedFilesAsync = acceptDroppedFilesAsync;
        var plusText = new TextBlock
        {
            Text = "+",
            FontSize = 72,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var hintText = new TextBlock
        {
            Text = "点击选择 CSV，或把小节 CSV 拖到这里",
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
        };

        Content = new Border
        {
            MinHeight = 260,
            Padding = new Thickness(24),
            Background = Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] as Brush,
            BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            AllowDrop = true,
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 8,
                Children =
                {
                    plusText,
                    hintText
                }
            }
        };

        Content.Tapped += async (_, _) => await _pickCsvFilesAsync();
        Content.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "导入小节 CSV";
                e.DragUIOverride.IsCaptionVisible = true;
            }
        };
        Content.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            var items = await e.DataView.GetStorageItemsAsync();
            var csvPaths = items
                .OfType<StorageFile>()
                .Select(file => file.Path)
                .Where(path => string.Equals(System.IO.Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
                .ToList();
            await _acceptDroppedFilesAsync(csvPaths);
        };
    }

    public Border Content { get; }
}
