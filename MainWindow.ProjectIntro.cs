using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 项目概览的「项目介绍」：一句话简介 + 自定义分类正文。
/// 点概览那一行弹出编辑框，改任何内容都自动保存到 <c>Tools/project.intro.json</c>。
/// </summary>
public sealed partial class MainWindow
{
    private readonly ProjectIntroService _projectIntroService = new();
    private bool _isProjectIntroDialogOpen;

    /// <summary>「＋ 分类」菜单里的推荐分类名；点一下直接建分类，没有也可以自己建。</summary>
    private static readonly string[] ProjectIntroRecommendedCategories =
    [
        "核心特色",
        "玩法与系统",
        "世界观与设定",
        "故事简介",
        "角色介绍",
        "美术与音乐",
        "目标玩家",
        "开发计划"
    ];

    private void UpdateProjectDetailIntroRow(ProjectInfo project)
    {
        var document = _projectIntroService.Load(project);
        var summary = document.Summary?.Trim();
        var filledSections = document.Sections
            .Where(section => section is not null && !string.IsNullOrWhiteSpace(section.Body))
            .ToList();

        ProjectDetailIntroRow.Value = !string.IsNullOrWhiteSpace(summary)
            ? summary!
            : filledSections.Count > 0
                ? $"已填写 {filledSections.Count} 个分类"
                : string.Empty;

        var tooltipLines = new List<string>();
        if (!string.IsNullOrWhiteSpace(_projectIntroService.LastLoadWarning))
        {
            tooltipLines.Add(_projectIntroService.LastLoadWarning!);
        }

        if (!string.IsNullOrWhiteSpace(summary))
        {
            tooltipLines.Add(summary!);
        }

        if (filledSections.Count > 0)
        {
            tooltipLines.Add("分类：" + string.Join("、", filledSections.Select(section =>
                string.IsNullOrWhiteSpace(section.Title) ? "未命名分类" : section.Title.Trim())));
        }

        tooltipLines.Add("点击编辑项目介绍");
        ToolTipService.SetToolTip(ProjectDetailIntroRow, string.Join("\n", tooltipLines));
    }

    private async void ProjectDetailIntroRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectIntroDialogAsync();
    }

    private async Task ShowProjectIntroDialogAsync()
    {
        if (_currentProject is null || _isProjectIntroDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectIntroService.Load(project);

        var summaryBox = new TextBox
        {
            Text = document.Summary ?? string.Empty,
            PlaceholderText = "一句话说清这个项目",
            TextWrapping = TextWrapping.Wrap,
            MinWidth = 420
        };

        var categoryBox = new ComboBox
        {
            PlaceholderText = "还没有分类",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var addButton = new Button { Content = "＋ 分类" };
        var deleteButton = new Button { Content = "删除分类", IsEnabled = false };
        var categoryRow = new Grid { ColumnSpacing = 8 };
        categoryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        categoryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        categoryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        categoryRow.Children.Add(categoryBox);
        Grid.SetColumn(addButton, 1);
        categoryRow.Children.Add(addButton);
        Grid.SetColumn(deleteButton, 2);
        categoryRow.Children.Add(deleteButton);

        var titleBox = new TextBox
        {
            Header = "分类标题",
            PlaceholderText = "分类名称",
            TextWrapping = TextWrapping.Wrap
        };
        var bodyBox = new TextBox
        {
            Header = "分类内容",
            PlaceholderText = "写这个分类的内容",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 160
        };

        var emptyHint = CreateSecondaryText("还没有分类，点「＋ 分类」添加推荐或自定义分类。");
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();

        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectIntroService.LastLoadWarning));
        content.Children.Add(ToolboxDialog.BuildField("一句话简介", summaryBox));
        content.Children.Add(ToolboxDialog.BuildSection("分类", categoryRow, titleBox, bodyBox, emptyHint));
        content.Children.Add(saveStatusText);

        var isSyncing = false;
        var deleteArmed = false;
        var changed = false;
        var lastSaveOk = true;
        ProjectIntroSection? selectedSection = null;
        AutosaveDebouncer? debounce = null;

        static string FormatSectionTitle(string? title)
        {
            return string.IsNullOrWhiteSpace(title) ? "未命名分类" : title.Trim();
        }

        void Save()
        {
            debounce?.CancelPending();
            lastSaveOk = _projectIntroService.Save(project, document);
            ToolboxDialog.SetAutoSaveStatus(saveStatusText, lastSaveOk);
            changed |= lastSaveOk;
        }

        void UpdateEditorState()
        {
            var hasSection = selectedSection is not null;
            titleBox.Visibility = hasSection ? Visibility.Visible : Visibility.Collapsed;
            bodyBox.Visibility = hasSection ? Visibility.Visible : Visibility.Collapsed;
            titleBox.IsEnabled = hasSection;
            bodyBox.IsEnabled = hasSection;
            deleteButton.IsEnabled = hasSection;
            categoryBox.IsEnabled = document.Sections.Count > 0;
            emptyHint.Visibility = document.Sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void LoadSelectedSectionControls()
        {
            isSyncing = true;
            try
            {
                titleBox.Text = selectedSection?.Title ?? string.Empty;
                bodyBox.Text = selectedSection?.Body ?? string.Empty;
                deleteArmed = false;
                deleteButton.Content = "删除分类";
                if (categoryBox.SelectedItem is ComboBoxItem item)
                {
                    item.Content = FormatSectionTitle(selectedSection?.Title);
                }
            }
            finally
            {
                isSyncing = false;
            }

            UpdateEditorState();
        }

        void AddCategory(string title, bool focusTitle)
        {
            var section = new ProjectIntroSection { Title = title };
            document.Sections.Add(section);
            var item = new ComboBoxItem
            {
                Content = FormatSectionTitle(title),
                Tag = section
            };
            categoryBox.Items.Add(item);
            selectedSection = section;
            isSyncing = true;
            try
            {
                categoryBox.SelectedIndex = categoryBox.Items.Count - 1;
            }
            finally
            {
                isSyncing = false;
            }

            LoadSelectedSectionControls();
            Save();
            if (focusTitle)
            {
                titleBox.Focus(FocusState.Programmatic);
                titleBox.SelectAll();
            }
            else
            {
                bodyBox.Focus(FocusState.Programmatic);
            }
        }

        void AddOrSelectCategory(string title, bool focusTitleIfAdded)
        {
            var existingItem = categoryBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item =>
                    item.Tag is ProjectIntroSection section &&
                    string.Equals(section.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));
            if (existingItem is not null)
            {
                if (!ReferenceEquals(categoryBox.SelectedItem, existingItem))
                {
                    categoryBox.SelectedItem = existingItem;
                }
                else
                {
                    bodyBox.Focus(FocusState.Programmatic);
                }

                return;
            }

            AddCategory(title, focusTitleIfAdded);
        }

        void AddCustomCategory()
        {
            var baseTitle = "新分类";
            var title = baseTitle;
            var suffix = 2;
            while (document.Sections.Any(section =>
                       string.Equals(section.Title.Trim(), title, StringComparison.OrdinalIgnoreCase)))
            {
                title = $"{baseTitle} {suffix++}";
            }

            AddCategory(title, focusTitle: true);
        }

        foreach (var section in document.Sections)
        {
            categoryBox.Items.Add(new ComboBoxItem
            {
                Content = FormatSectionTitle(section.Title),
                Tag = section
            });
        }

        if (categoryBox.Items.Count > 0)
        {
            categoryBox.SelectedIndex = 0;
            selectedSection = (categoryBox.SelectedItem as ComboBoxItem)?.Tag as ProjectIntroSection;
        }

        LoadSelectedSectionControls();

        debounce = new AutosaveDebouncer(DispatcherQueue, Save);
        summaryBox.TextChanged += (_, _) =>
        {
            if (isSyncing)
            {
                return;
            }

            document.Summary = summaryBox.Text;
            debounce.Schedule();
        };
        titleBox.TextChanged += (_, _) =>
        {
            if (isSyncing || selectedSection is null)
            {
                return;
            }

            selectedSection.Title = titleBox.Text;
            if (categoryBox.SelectedItem is ComboBoxItem item)
            {
                item.Content = FormatSectionTitle(selectedSection.Title);
            }

            debounce.Schedule();
        };
        bodyBox.TextChanged += (_, _) =>
        {
            if (isSyncing || selectedSection is null)
            {
                return;
            }

            selectedSection.Body = bodyBox.Text;
            debounce.Schedule();
        };
        categoryBox.SelectionChanged += (_, _) =>
        {
            if (isSyncing)
            {
                return;
            }

            selectedSection = (categoryBox.SelectedItem as ComboBoxItem)?.Tag as ProjectIntroSection;
            LoadSelectedSectionControls();
        };
        deleteButton.Click += (_, _) =>
        {
            if (selectedSection is null)
            {
                return;
            }

            if (!deleteArmed)
            {
                deleteArmed = true;
                deleteButton.Content = "再点一次删除";
                return;
            }

            var selectedItem = categoryBox.SelectedItem as ComboBoxItem;
            var removedIndex = categoryBox.SelectedIndex;
            document.Sections.Remove(selectedSection);
            if (selectedItem is not null)
            {
                categoryBox.Items.Remove(selectedItem);
            }

            deleteArmed = false;
            deleteButton.Content = "删除分类";
            selectedSection = null;
            Save();
            if (categoryBox.Items.Count > 0)
            {
                categoryBox.SelectedIndex = Math.Clamp(removedIndex, 0, categoryBox.Items.Count - 1);
            }
            else
            {
                LoadSelectedSectionControls();
            }
        };

        var addMenu = new MenuFlyout();
        foreach (var categoryTitle in ProjectIntroRecommendedCategories)
        {
            var title = categoryTitle;
            var item = new MenuFlyoutItem { Text = title };
            item.Click += (_, _) => AddOrSelectCategory(title, focusTitleIfAdded: false);
            addMenu.Items.Add(item);
        }

        addMenu.Items.Add(new MenuFlyoutSeparator());
        var customItem = new MenuFlyoutItem { Text = "自定义分类" };
        customItem.Click += (_, _) => AddCustomCategory();
        addMenu.Items.Add(customItem);
        addButton.Flyout = addMenu;

        _isProjectIntroDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "项目介绍", content, "关闭");
        }
        finally
        {
            _isProjectIntroDialogOpen = false;
            debounce.Flush();
            debounce.Dispose();
        }

        if (_currentProject is null ||
            !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!lastSaveOk)
        {
            lastSaveOk = _projectIntroService.Save(project, document);
            changed |= lastSaveOk;
        }

        var displayProject = project;
        if (changed)
        {
            _projectWorkspaceService.TouchProjectLastEditedAt(project);
            displayProject = _projectWorkspaceService.ReadProjectInfo(project.Path);
            _currentProject = displayProject;
            ProjectDetailLastEditedRow.Value = displayProject.LastEditedAt.ToString("yyyy-MM-dd HH:mm");
            LoadProjects();
            RequestDelayedRefresh();
        }

        UpdateProjectDetailIntroRow(displayProject);
        if (!lastSaveOk)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "项目介绍保存失败", "详情见日志。");
        }
    }
}
