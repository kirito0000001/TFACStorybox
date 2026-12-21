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
/// 「发行信息」里的短字段：预计游玩时长、预计发售 / 上线日期、售价 / 商业模式。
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
        AutosaveDebouncer? saveDebouncer = null;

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
            saveDebouncer?.CancelPending();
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

        saveDebouncer = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });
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

            saveDebouncer.Schedule();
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
            saveDebouncer.Flush();
            saveDebouncer.Dispose();
        }

        FinishProjectInfoDialog(project, "预计游玩时长", changed, lastSaveOk, Save, UpdateProjectDetailReleaseRows);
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

        FinishProjectInfoDialog(project, "预计发售 / 上线日期", changed, lastSaveOk, Save, UpdateProjectDetailReleaseRows);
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
        AutosaveDebouncer? saveDebouncer = null;

        bool Save()
        {
            saveDebouncer?.CancelPending();
            document.BusinessModel = (modelBox.SelectedItem as ComboBoxItem)?.Tag as string;
            document.Price = string.IsNullOrWhiteSpace(priceBox.Text) ? null : priceBox.Text.Trim();
            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        saveDebouncer = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });
        modelBox.SelectionChanged += (_, _) =>
        {
            Save();
        };
        priceBox.TextChanged += (_, _) =>
        {
            saveDebouncer.Schedule();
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
            saveDebouncer.Flush();
            saveDebouncer.Dispose();
        }

        FinishProjectInfoDialog(project, "售价 / 商业模式", changed, lastSaveOk, Save, UpdateProjectDetailReleaseRows);
    }

}
