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
/// 项目概览的「制作人员」：主创 + 自定义职位/组别分类与成员名单。
/// 点概览那一行弹出编辑框，改任何内容都自动保存到 <c>Tools/project.credits.json</c>。
/// </summary>
public sealed partial class MainWindow
{
    private readonly ProjectCreditsService _projectCreditsService = new();
    private bool _isProjectCreditsDialogOpen;

    /// <summary>
    /// 「＋ 分类」菜单：按职能分组的推荐职位；点一下直接建分类，没有的可以自定义。
    /// 通用游戏项目口径，不限定叙事类。
    /// </summary>
    private static readonly (string Group, string[] Roles)[] ProjectCreditsRecommendedGroups =
    [
        ("制作与策划", new[]
        {
            "制作人", "制作统筹", "主策划", "系统与数值", "关卡设计", "剧情与叙事"
        }),
        ("程序与美术", new[]
        {
            "主程序", "客户端程序", "服务端程序", "引擎与工具", "技术美术", "美术总监/主美",
            "原画/概念设计", "角色美术", "场景美术", "动作/动画", "特效", "UI/UX"
        }),
        ("音频与配音", new[]
        {
            "音乐", "音效", "配音演员（Cast）", "配音导演", "动作捕捉"
        }),
        ("测试与发行", new[]
        {
            "测试/QA", "本地化", "发行/市场", "运营/社区", "合作伙伴", "特别感谢"
        })
    ];

    private void UpdateProjectDetailCreditsRow(ProjectInfo project)
    {
        var document = _projectCreditsService.Load(project);
        var mainCreators = document.MainCreators?.Trim();
        var filledSections = document.Sections
            .Where(section => section is not null && !string.IsNullOrWhiteSpace(section.Names))
            .ToList();

        ProjectDetailCreditsRow.Value = !string.IsNullOrWhiteSpace(mainCreators)
            ? mainCreators!
            : filledSections.Count > 0
                ? $"已填写 {filledSections.Count} 个分类"
                : string.Empty;

        var tooltipLines = new List<string>();
        if (!string.IsNullOrWhiteSpace(_projectCreditsService.LastLoadWarning))
        {
            tooltipLines.Add(_projectCreditsService.LastLoadWarning!);
        }

        if (!string.IsNullOrWhiteSpace(mainCreators))
        {
            tooltipLines.Add($"主创：{mainCreators}");
        }

        if (filledSections.Count > 0)
        {
            tooltipLines.Add("分类：" + string.Join("、", filledSections.Select(section =>
                string.IsNullOrWhiteSpace(section.Title) ? "未命名分类" : section.Title.Trim())));
        }

        tooltipLines.Add("点击编辑制作人员");
        ToolTipService.SetToolTip(ProjectDetailCreditsRow, string.Join("\n", tooltipLines));
    }

    private async void ProjectDetailCreditsRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectCreditsDialogAsync();
    }

    private async Task ShowProjectCreditsDialogAsync()
    {
        if (_currentProject is null || _isProjectCreditsDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectCreditsService.Load(project);

        var mainCreatorsBox = new TextBox
        {
            Text = document.MainCreators ?? string.Empty,
            PlaceholderText = "主创名单（名字，或名字 + 分工）",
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
            PlaceholderText = "职位或组别名称",
            TextWrapping = TextWrapping.Wrap
        };
        var namesBox = new TextBox
        {
            Header = "成员名单",
            PlaceholderText = "一行一个名字，或用顿号分隔",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 160
        };

        var emptyHint = CreateSecondaryText("还没有分类，点「＋ 分类」添加推荐或自定义分类。");
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();

        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectCreditsService.LastLoadWarning));
        content.Children.Add(ToolboxDialog.BuildField("主创", mainCreatorsBox));
        content.Children.Add(ToolboxDialog.BuildSection("分类", categoryRow, titleBox, namesBox, emptyHint));
        content.Children.Add(saveStatusText);

        var isSyncing = false;
        var deleteArmed = false;
        var changed = false;
        var lastSaveOk = true;
        ProjectCreditsSection? selectedSection = null;
        AutosaveDebouncer? debounce = null;

        static string FormatSectionTitle(string? title)
        {
            return string.IsNullOrWhiteSpace(title) ? "未命名分类" : title.Trim();
        }

        void Save()
        {
            debounce?.CancelPending();
            lastSaveOk = _projectCreditsService.Save(project, document);
            ToolboxDialog.SetAutoSaveStatus(saveStatusText, lastSaveOk);
            changed |= lastSaveOk;
        }

        void UpdateEditorState()
        {
            var hasSection = selectedSection is not null;
            titleBox.Visibility = hasSection ? Visibility.Visible : Visibility.Collapsed;
            namesBox.Visibility = hasSection ? Visibility.Visible : Visibility.Collapsed;
            titleBox.IsEnabled = hasSection;
            namesBox.IsEnabled = hasSection;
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
                namesBox.Text = selectedSection?.Names ?? string.Empty;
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
            var section = new ProjectCreditsSection { Title = title };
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
                namesBox.Focus(FocusState.Programmatic);
            }
        }

        void AddOrSelectCategory(string title, bool focusTitleIfAdded)
        {
            var existingItem = categoryBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item =>
                    item.Tag is ProjectCreditsSection section &&
                    string.Equals(section.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));
            if (existingItem is not null)
            {
                if (!ReferenceEquals(categoryBox.SelectedItem, existingItem))
                {
                    categoryBox.SelectedItem = existingItem;
                }
                else
                {
                    namesBox.Focus(FocusState.Programmatic);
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
            selectedSection = (categoryBox.SelectedItem as ComboBoxItem)?.Tag as ProjectCreditsSection;
        }

        LoadSelectedSectionControls();

        debounce = new AutosaveDebouncer(DispatcherQueue, Save);
        mainCreatorsBox.TextChanged += (_, _) =>
        {
            if (isSyncing)
            {
                return;
            }

            document.MainCreators = mainCreatorsBox.Text;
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
        namesBox.TextChanged += (_, _) =>
        {
            if (isSyncing || selectedSection is null)
            {
                return;
            }

            selectedSection.Names = namesBox.Text;
            debounce.Schedule();
        };
        categoryBox.SelectionChanged += (_, _) =>
        {
            if (isSyncing)
            {
                return;
            }

            selectedSection = (categoryBox.SelectedItem as ComboBoxItem)?.Tag as ProjectCreditsSection;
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
        foreach (var group in ProjectCreditsRecommendedGroups)
        {
            var groupItem = new MenuFlyoutSubItem { Text = group.Group };
            foreach (var role in group.Roles)
            {
                var title = role;
                var item = new MenuFlyoutItem { Text = title };
                item.Click += (_, _) => AddOrSelectCategory(title, focusTitleIfAdded: false);
                groupItem.Items.Add(item);
            }

            addMenu.Items.Add(groupItem);
        }

        addMenu.Items.Add(new MenuFlyoutSeparator());
        var customItem = new MenuFlyoutItem { Text = "自定义分类" };
        customItem.Click += (_, _) => AddCustomCategory();
        addMenu.Items.Add(customItem);
        addButton.Flyout = addMenu;

        _isProjectCreditsDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "制作人员", content, "关闭");
        }
        finally
        {
            _isProjectCreditsDialogOpen = false;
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
            lastSaveOk = _projectCreditsService.Save(project, document);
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

        UpdateProjectDetailCreditsRow(displayProject);
        if (!lastSaveOk)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "制作人员保存失败", "详情见日志。");
        }
    }
}
