using System;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 「发行信息」里的自由填写项：相关链接与系统需求。各自点开弹窗，修改即自动保存。
/// </summary>
public sealed partial class MainWindow
{
    private async void ProjectDetailLinksRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectLinksDialogAsync();
    }

    private async void ProjectDetailRequirementsRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectRequirementsDialogAsync();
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
        AutosaveDebouncer? saveDebouncer = null;

        void UpdateEmptyHint()
        {
            emptyHint.Visibility = document.Links.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        bool Save()
        {
            saveDebouncer?.CancelPending();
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
                saveDebouncer.Schedule();
            };
            urlBox.TextChanged += (_, _) =>
            {
                link.Url = urlBox.Text;
                saveDebouncer.Schedule();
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

        saveDebouncer = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });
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
            saveDebouncer.Flush();
            saveDebouncer.Dispose();
        }

        FinishProjectInfoDialog(project, "相关链接", changed, lastSaveOk, Save, UpdateProjectDetailReleaseRows);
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
        AutosaveDebouncer? saveDebouncer = null;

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
            saveDebouncer?.CancelPending();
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

        saveDebouncer = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });
        minimumBox.TextChanged += (_, _) =>
        {
            saveDebouncer.Schedule();
        };
        recommendedBox.TextChanged += (_, _) =>
        {
            saveDebouncer.Schedule();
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
            saveDebouncer.Flush();
            saveDebouncer.Dispose();
        }

        FinishProjectInfoDialog(project, "系统需求", changed, lastSaveOk, Save, UpdateProjectDetailReleaseRows);
    }
}
