using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 「发行信息」里非勾选列表的几项：预计游玩时长、预计发售 / 上线日期、
/// 售价 / 商业模式、相关链接和系统需求。各自点开弹窗，修改即自动保存。
/// </summary>
public sealed partial class MainWindow
{
    private async void ProjectDetailPlaytimeRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectPlaytimeDialogAsync();
    }

    private async void ProjectDetailReleaseDateRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectReleaseDateDialogAsync();
    }

    private async void ProjectDetailPriceRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectPriceDialogAsync();
    }

    private async void ProjectDetailLinksRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectLinksDialogAsync();
    }

    private async void ProjectDetailRequirementsRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectRequirementsDialogAsync();
    }

    private async Task ShowProjectPlaytimeDialogAsync()
    {
        if (_currentProject is null || _isProjectReleaseDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectReleaseService.Load(project);
        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectReleaseService.LastLoadWarning));
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
        var changed = false;
        var lastSaveOk = true;
        AutosaveDebouncer? debounce = null;

        var durationBox = new ComboBox
        {
            PlaceholderText = "未设置",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        durationBox.Items.Add(new ComboBoxItem { Content = "未设置", Tag = null });
        foreach (var preset in ProjectReleaseCatalog.PlaytimePresets)
        {
            durationBox.Items.Add(new ComboBoxItem { Content = preset, Tag = preset });
        }

        durationBox.Items.Add(new ComboBoxItem
        {
            Content = ProjectReleaseCatalog.CustomPlaytimeOption,
            Tag = ProjectReleaseCatalog.CustomPlaytimeOption
        });

        var customBox = new TextBox
        {
            PlaceholderText = "例如：约 6 小时",
            TextWrapping = TextWrapping.Wrap
        };
        var customField = ToolboxDialog.BuildField("自定义时长", customBox, "选择「自定义…」后在这里填写。");

        var initialPlaytime = document.Playtime?.Trim() ?? string.Empty;
        ComboBoxItem? initialItem = null;
        if (initialPlaytime.Length == 0)
        {
            initialItem = durationBox.Items.OfType<ComboBoxItem>().First();
        }
        else if (ProjectReleaseCatalog.PlaytimePresets.Contains(initialPlaytime, StringComparer.OrdinalIgnoreCase))
        {
            initialItem = durationBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals(item.Tag as string, initialPlaytime, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            initialItem = durationBox.Items.OfType<ComboBoxItem>().Last();
            customBox.Text = initialPlaytime;
        }

        durationBox.SelectedItem = initialItem ?? durationBox.Items[0];

        bool IsCustomSelected()
        {
            return string.Equals(
                (durationBox.SelectedItem as ComboBoxItem)?.Tag as string,
                ProjectReleaseCatalog.CustomPlaytimeOption,
                StringComparison.Ordinal);
        }

        void UpdateCustomFieldVisibility()
        {
            customField.Visibility = IsCustomSelected() ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateCustomFieldVisibility();

        bool Save()
        {
            debounce?.CancelPending();
            if (IsCustomSelected())
            {
                document.Playtime = string.IsNullOrWhiteSpace(customBox.Text) ? null : customBox.Text.Trim();
            }
            else
            {
                document.Playtime = (durationBox.SelectedItem as ComboBoxItem)?.Tag as string;
            }

            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        debounce = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });
        durationBox.SelectionChanged += (_, _) =>
        {
            UpdateCustomFieldVisibility();
            Save();
        };
        customBox.TextChanged += (_, _) =>
        {
            if (!IsCustomSelected())
            {
                return;
            }

            debounce.Schedule();
        };

        content.Children.Add(ToolboxDialog.BuildField(
            "预计游玩时长",
            durationBox,
            "选「自定义…」可以填写具体时长；修改即自动保存。"));
        content.Children.Add(customField);
        content.Children.Add(saveStatusText);

        _isProjectReleaseDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "预计游玩时长", content, "关闭");
        }
        finally
        {
            _isProjectReleaseDialogOpen = false;
            debounce.Flush();
            debounce.Dispose();
        }

        FinishProjectReleaseDialog(project, "预计游玩时长保存失败", changed, lastSaveOk, Save);
    }

    private async Task ShowProjectReleaseDateDialogAsync()
    {
        if (_currentProject is null || _isProjectReleaseDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectReleaseService.Load(project);
        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectReleaseService.LastLoadWarning));
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
        var changed = false;
        var lastSaveOk = true;
        var isSyncing = false;

        var datePicker = new CalendarDatePicker
        {
            Header = "预计发售 / 上线日期",
            PlaceholderText = "未定",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var clearButton = new Button
        {
            Content = "设为未定",
            HorizontalAlignment = HorizontalAlignment.Left
        };

        var storedDate = document.ReleaseDate?.Trim();
        if (!string.IsNullOrWhiteSpace(storedDate) &&
            DateTime.TryParseExact(
                storedDate,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsedDate))
        {
            datePicker.Date = new DateTimeOffset(parsedDate.Date);
        }

        bool Save()
        {
            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        datePicker.DateChanged += (_, args) =>
        {
            if (isSyncing)
            {
                return;
            }

            document.ReleaseDate = args.NewDate is { } newDate
                ? newDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : null;
            Save();
        };
        clearButton.Click += (_, _) =>
        {
            if (datePicker.Date is null && document.ReleaseDate is null)
            {
                return;
            }

            isSyncing = true;
            try
            {
                datePicker.Date = null;
            }
            finally
            {
                isSyncing = false;
            }

            document.ReleaseDate = null;
            Save();
        };

        content.Children.Add(CreateSecondaryText("留空表示未定；选择日期或点「设为未定」后自动保存。"));
        content.Children.Add(datePicker);
        content.Children.Add(clearButton);
        content.Children.Add(saveStatusText);

        _isProjectReleaseDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "预计发售 / 上线日期", content, "关闭");
        }
        finally
        {
            _isProjectReleaseDialogOpen = false;
        }

        FinishProjectReleaseDialog(project, "预计发售 / 上线日期保存失败", changed, lastSaveOk, Save);
    }

    private async Task ShowProjectPriceDialogAsync()
    {
        if (_currentProject is null || _isProjectReleaseDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectReleaseService.Load(project);
        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectReleaseService.LastLoadWarning));
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
        var changed = false;
        var lastSaveOk = true;

        var modelBox = new ComboBox
        {
            PlaceholderText = "未设置",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        modelBox.Items.Add(new ComboBoxItem { Content = "未设置", Tag = null });
        foreach (var model in ProjectReleaseCatalog.BusinessModels)
        {
            modelBox.Items.Add(new ComboBoxItem { Content = model, Tag = model });
        }

        var storedModel = document.BusinessModel?.Trim();
        ComboBoxItem? initialModelItem = null;
        if (!string.IsNullOrWhiteSpace(storedModel))
        {
            initialModelItem = modelBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals(item.Tag as string, storedModel, StringComparison.OrdinalIgnoreCase));
        }

        modelBox.SelectedItem = initialModelItem ?? modelBox.Items[0];

        var priceBox = new TextBox
        {
            Text = document.Price ?? string.Empty,
            PlaceholderText = "例如：¥ 38 / $4.99 / 免费",
            TextWrapping = TextWrapping.Wrap
        };
        AutosaveDebouncer? debounce = null;

        bool Save()
        {
            debounce?.CancelPending();
            document.BusinessModel = (modelBox.SelectedItem as ComboBoxItem)?.Tag as string;
            document.Price = string.IsNullOrWhiteSpace(priceBox.Text) ? null : priceBox.Text.Trim();
            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        debounce = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });
        modelBox.SelectionChanged += (_, _) =>
        {
            Save();
        };
        priceBox.TextChanged += (_, _) =>
        {
            debounce.Schedule();
        };

        content.Children.Add(ToolboxDialog.BuildField(
            "商业模式",
            modelBox,
            "买断、免费或内购等；修改即自动保存。"));
        content.Children.Add(ToolboxDialog.BuildField(
            "售价",
            priceBox,
            "可填价格或「免费」；修改即自动保存。"));
        content.Children.Add(saveStatusText);

        _isProjectReleaseDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "售价 / 商业模式", content, "关闭");
        }
        finally
        {
            _isProjectReleaseDialogOpen = false;
            debounce.Flush();
            debounce.Dispose();
        }

        FinishProjectReleaseDialog(project, "售价 / 商业模式保存失败", changed, lastSaveOk, Save);
    }

    private async Task ShowProjectLinksDialogAsync()
    {
        if (_currentProject is null || _isProjectReleaseDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectReleaseService.Load(project);
        var content = new StackPanel { Spacing = 12, MinWidth = 500 };
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectReleaseService.LastLoadWarning));
        var linksPanel = new StackPanel { Spacing = 8 };
        var emptyHint = CreateSecondaryText("还没有相关链接。");
        var addButton = new Button
        {
            Content = "＋ 添加链接",
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
        var changed = false;
        var lastSaveOk = true;
        AutosaveDebouncer? debounce = null;

        void UpdateEmptyHint()
        {
            emptyHint.Visibility = document.Links.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        bool Save()
        {
            debounce?.CancelPending();
            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        TextBox AddLinkRow(ProjectReleaseLink link)
        {
            var titleBox = new TextBox
            {
                Text = link.Title ?? string.Empty,
                PlaceholderText = "名称（如官网 / Steam）"
            };
            var urlBox = new TextBox
            {
                Text = link.Url ?? string.Empty,
                PlaceholderText = "https://…"
            };
            var removeButton = new Button { Content = "删除" };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(titleBox);
            Grid.SetColumn(urlBox, 1);
            row.Children.Add(urlBox);
            Grid.SetColumn(removeButton, 2);
            row.Children.Add(removeButton);

            titleBox.TextChanged += (_, _) =>
            {
                link.Title = titleBox.Text;
                debounce.Schedule();
            };
            urlBox.TextChanged += (_, _) =>
            {
                link.Url = urlBox.Text;
                debounce.Schedule();
            };
            removeButton.Click += (_, _) =>
            {
                document.Links.Remove(link);
                linksPanel.Children.Remove(row);
                UpdateEmptyHint();
                Save();
            };

            linksPanel.Children.Add(row);
            return titleBox;
        }

        debounce = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });
        foreach (var link in document.Links)
        {
            AddLinkRow(link);
        }

        UpdateEmptyHint();
        addButton.Click += (_, _) =>
        {
            var link = new ProjectReleaseLink();
            document.Links.Add(link);
            var titleBox = AddLinkRow(link);
            UpdateEmptyHint();
            titleBox.Focus(FocusState.Programmatic);
        };

        content.Children.Add(CreateSecondaryText("名称可留空；修改即自动保存。"));
        content.Children.Add(linksPanel);
        content.Children.Add(emptyHint);
        content.Children.Add(addButton);
        content.Children.Add(saveStatusText);

        _isProjectReleaseDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "相关链接", content, "关闭");
        }
        finally
        {
            _isProjectReleaseDialogOpen = false;
            debounce.Flush();
            debounce.Dispose();
        }

        FinishProjectReleaseDialog(project, "相关链接保存失败", changed, lastSaveOk, Save);
    }

    private async Task ShowProjectRequirementsDialogAsync()
    {
        if (_currentProject is null || _isProjectReleaseDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectReleaseService.Load(project);
        var content = new StackPanel { Spacing = 12, MinWidth = 460 };
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectReleaseService.LastLoadWarning));
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
        var changed = false;
        var lastSaveOk = true;
        AutosaveDebouncer? debounce = null;

        var minimumBox = new TextBox
        {
            Header = "最低配置",
            Text = document.MinimumRequirements ?? string.Empty,
            PlaceholderText = "例如：\n系统：Windows 10 64 位\n处理器：Intel Core i5\n内存：8 GB\n显卡：GTX 1050\n存储空间：10 GB",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 130
        };
        var recommendedBox = new TextBox
        {
            Header = "推荐配置",
            Text = document.RecommendedRequirements ?? string.Empty,
            PlaceholderText = "如果没有推荐配置可以留空。",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 130
        };

        bool Save()
        {
            debounce?.CancelPending();
            document.MinimumRequirements = string.IsNullOrWhiteSpace(minimumBox.Text)
                ? null
                : minimumBox.Text.Trim();
            document.RecommendedRequirements = string.IsNullOrWhiteSpace(recommendedBox.Text)
                ? null
                : recommendedBox.Text.Trim();
            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        debounce = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });
        minimumBox.TextChanged += (_, _) =>
        {
            debounce.Schedule();
        };
        recommendedBox.TextChanged += (_, _) =>
        {
            debounce.Schedule();
        };

        content.Children.Add(CreateSecondaryText("按行自由填写；修改即自动保存。"));
        content.Children.Add(minimumBox);
        content.Children.Add(recommendedBox);
        content.Children.Add(saveStatusText);

        _isProjectReleaseDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "系统需求", content, "关闭");
        }
        finally
        {
            _isProjectReleaseDialogOpen = false;
            debounce.Flush();
            debounce.Dispose();
        }

        FinishProjectReleaseDialog(project, "系统需求保存失败", changed, lastSaveOk, Save);
    }
}
