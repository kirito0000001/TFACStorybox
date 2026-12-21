using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 项目概览的「平台」：按 PC / 主机 / 移动 / VR 分组多选，另可加自定义平台。
/// 点概览那一行弹出编辑框，勾选后立即写回 <c>ProjectMeta.Platform</c>
/// （按 <c>Windows / PlayStation 5 / iOS</c> 形式保存，旧自由文本读时自动拆分）。
/// </summary>
public sealed partial class MainWindow
{
    private bool _isProjectPlatformDialogOpen;

    private void UpdateProjectDetailPlatformRow(ProjectInfo project)
    {
        var parsed = ProjectPlatformCatalog.Parse(project.Platform);
        var displayText = ProjectPlatformCatalog.Format(parsed.Selected, parsed.CustomPlatforms);
        ProjectDetailPlatformRow.Value = displayText;
        ToolTipService.SetToolTip(
            ProjectDetailPlatformRow,
            string.IsNullOrWhiteSpace(displayText)
                ? "点击编辑项目平台"
                : $"{displayText}\n点击编辑项目平台");
    }

    private async void ProjectDetailPlatformRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectPlatformDialogAsync();
    }

    private async Task ShowProjectPlatformDialogAsync()
    {
        if (_currentProject is null || _isProjectPlatformDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var parsed = ProjectPlatformCatalog.Parse(project.Platform);
        var selected = new HashSet<string>(parsed.Selected, StringComparer.OrdinalIgnoreCase);
        var customPlatforms = new List<string>(parsed.CustomPlatforms);
        var knownChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        var customChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        var isSyncing = false;
        var changed = false;
        var lastSaveOk = true;
        ProjectInfo? latestProject = null;

        var saveStatusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = GetThemeBrush("SystemFillColorCriticalBrush"),
            Visibility = Visibility.Collapsed
        };

        var customPanel = new StackPanel { Spacing = 6 };
        var customEmptyText = CreateSecondaryText("还没有自定义平台。");
        customPanel.Children.Add(customEmptyText);
        var customInput = new TextBox
        {
            PlaceholderText = "添加自定义平台",
            TextWrapping = TextWrapping.Wrap
        };
        var addCustomButton = new Button { Content = "添加", MinWidth = 64 };
        var customInputRow = new Grid { ColumnSpacing = 8 };
        customInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        customInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        customInputRow.Children.Add(customInput);
        Grid.SetColumn(addCustomButton, 1);
        customInputRow.Children.Add(addCustomButton);

        var content = new StackPanel { Spacing = 12, MinWidth = 440 };

        void Save()
        {
            try
            {
                latestProject = _projectWorkspaceService.UpdateProjectPlatform(
                    project,
                    ProjectPlatformCatalog.Format(selected, customPlatforms));
                changed = true;
                lastSaveOk = true;
                saveStatusText.Text = string.Empty;
                saveStatusText.Visibility = Visibility.Collapsed;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                lastSaveOk = false;
                saveStatusText.Text = "自动保存失败，详情见日志。";
                saveStatusText.Visibility = Visibility.Visible;
                AppendLog(LogKind.Error, "保存项目平台失败。", error);
            }
        }

        void UpdateCustomEmptyHint()
        {
            customEmptyText.Visibility = customPlatforms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void AddCustomRow(string name)
        {
            var checkBox = new CheckBox
            {
                Content = name,
                IsChecked = selected.Contains(name),
                Tag = name
            };
            var removeButton = new Button { Content = "移除" };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(checkBox);
            Grid.SetColumn(removeButton, 1);
            row.Children.Add(removeButton);

            customChecks[name] = checkBox;
            checkBox.Checked += (_, _) =>
            {
                if (isSyncing)
                {
                    return;
                }

                selected.Add(name);
                Save();
            };
            checkBox.Unchecked += (_, _) =>
            {
                if (isSyncing)
                {
                    return;
                }

                selected.Remove(name);
                Save();
            };
            removeButton.Click += (_, _) =>
            {
                selected.Remove(name);
                customPlatforms.RemoveAll(existing =>
                    string.Equals(existing, name, StringComparison.OrdinalIgnoreCase));
                customChecks.Remove(name);
                customPanel.Children.Remove(row);
                UpdateCustomEmptyHint();
                Save();
            };

            customPanel.Children.Add(row);
        }

        void AddCustomFromInput()
        {
            var name = ProjectPlatformCatalog.NormalizeCustomName(customInput.Text);
            if (name.Length == 0)
            {
                return;
            }

            var knownPlatform = ProjectPlatformCatalog.FindKnownPlatform(name);
            if (knownPlatform is not null)
            {
                if (knownChecks.TryGetValue(knownPlatform, out var knownCheck))
                {
                    isSyncing = true;
                    try
                    {
                        knownCheck.IsChecked = true;
                    }
                    finally
                    {
                        isSyncing = false;
                    }
                }

                selected.Add(knownPlatform);
                customInput.Text = string.Empty;
                Save();
                return;
            }

            var existingCustom = customPlatforms.FirstOrDefault(existing =>
                string.Equals(existing, name, StringComparison.OrdinalIgnoreCase));
            if (existingCustom is not null)
            {
                if (customChecks.TryGetValue(existingCustom, out var customCheck))
                {
                    isSyncing = true;
                    try
                    {
                        customCheck.IsChecked = true;
                    }
                    finally
                    {
                        isSyncing = false;
                    }
                }

                selected.Add(existingCustom);
                customInput.Text = string.Empty;
                Save();
                return;
            }

            customPlatforms.Add(name);
            selected.Add(name);
            AddCustomRow(name);
            UpdateCustomEmptyHint();
            customInput.Text = string.Empty;
            Save();
        }

        foreach (var group in ProjectPlatformCatalog.Groups)
        {
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 2 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var rowCount = (group.Platforms.Length + 1) / 2;
            for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            for (var index = 0; index < group.Platforms.Length; index++)
            {
                var platform = group.Platforms[index];
                var checkBox = new CheckBox
                {
                    Content = platform,
                    IsChecked = selected.Contains(platform),
                    Tag = platform
                };
                knownChecks[platform] = checkBox;
                checkBox.Checked += (_, _) =>
                {
                    if (isSyncing)
                    {
                        return;
                    }

                    selected.Add(platform);
                    Save();
                };
                checkBox.Unchecked += (_, _) =>
                {
                    if (isSyncing)
                    {
                        return;
                    }

                    selected.Remove(platform);
                    Save();
                };
                Grid.SetRow(checkBox, index / 2);
                Grid.SetColumn(checkBox, index % 2);
                grid.Children.Add(checkBox);
            }

            content.Children.Add(ToolboxDialog.BuildSection(group.Group, grid));
        }

        foreach (var customPlatform in customPlatforms.ToList())
        {
            AddCustomRow(customPlatform);
        }

        UpdateCustomEmptyHint();
        content.Children.Add(ToolboxDialog.BuildSection("自定义", customPanel, customInputRow));
        content.Children.Add(saveStatusText);

        customInput.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                AddCustomFromInput();
                args.Handled = true;
            }
        };
        addCustomButton.Click += (_, _) => AddCustomFromInput();

        _isProjectPlatformDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "平台", content, "关闭");
        }
        finally
        {
            _isProjectPlatformDialogOpen = false;
        }

        if (_currentProject is null ||
            !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!lastSaveOk)
        {
            Save();
        }

        if (changed && latestProject is not null)
        {
            _currentProject = latestProject;
            ProjectDetailLastEditedRow.Value = latestProject.LastEditedAt.ToString("yyyy-MM-dd HH:mm");
            LoadProjects();
            RequestDelayedRefresh();
        }

        var displayProject = latestProject ?? project;
        UpdateProjectDetailPlatformRow(displayProject);
        if (!lastSaveOk)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "项目平台保存失败", "详情见日志。");
        }
    }
}
