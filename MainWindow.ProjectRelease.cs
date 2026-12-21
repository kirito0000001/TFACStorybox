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
/// 项目概览的「发行信息」：类型 / 标签、预计游玩时长、语言、预计发售 / 上线日期、
/// 分级 / 内容提示、售价 / 商业模式、相关链接与系统需求。
///
/// <para>每一行点开自己的弹窗，改任何内容都自动保存到 <c>Tools/project.release.json</c>；
/// 关闭弹窗后更新上次修改时间、项目列表和概览行。</para>
/// </summary>
public sealed partial class MainWindow
{
    private readonly ProjectReleaseService _projectReleaseService = new();
    private bool _isProjectReleaseDialogOpen;

    private void UpdateProjectDetailReleaseRows(ProjectInfo project)
    {
        var document = _projectReleaseService.Load(project);

        var tagsText = string.Join(" / ", document.Tags);
        SetProjectReleaseRow(ProjectDetailTagsRow, tagsText, "点击编辑类型与标签");

        SetProjectReleaseRow(ProjectDetailPlaytimeRow, document.Playtime ?? string.Empty, "点击编辑预计游玩时长");

        var languagesText = string.Join(" / ", document.Languages);
        SetProjectReleaseRow(ProjectDetailLanguagesRow, languagesText, "点击编辑语言");

        var releaseDateText = string.IsNullOrWhiteSpace(document.ReleaseDate)
            ? "未定"
            : document.ReleaseDate.Trim();
        SetProjectReleaseRow(ProjectDetailReleaseDateRow, releaseDateText, "点击设置预计发售 / 上线日期");

        var ratingParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(document.AgeRating))
        {
            ratingParts.Add(document.AgeRating.Trim());
        }

        if (document.ContentTags.Count > 0)
        {
            ratingParts.Add(string.Join(" / ", document.ContentTags));
        }

        SetProjectReleaseRow(
            ProjectDetailRatingRow,
            string.Join(" · ", ratingParts),
            "点击编辑分级 / 内容提示");

        var priceParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(document.BusinessModel))
        {
            priceParts.Add(document.BusinessModel.Trim());
        }

        if (!string.IsNullOrWhiteSpace(document.Price))
        {
            priceParts.Add(document.Price.Trim());
        }

        SetProjectReleaseRow(ProjectDetailPriceRow, string.Join(" · ", priceParts), "点击编辑售价 / 商业模式");

        var activeLinks = document.Links
            .Where(link => !string.IsNullOrWhiteSpace(link.Title) || !string.IsNullOrWhiteSpace(link.Url))
            .ToList();
        var linksText = string.Join(" / ", activeLinks.Select(link =>
            string.IsNullOrWhiteSpace(link.Title) ? link.Url.Trim() : link.Title.Trim()));
        var linksDetail = string.Join("\n", activeLinks.Select(link =>
            string.IsNullOrWhiteSpace(link.Title)
                ? link.Url.Trim()
                : $"{link.Title.Trim()}：{link.Url.Trim()}"));
        SetProjectReleaseRow(ProjectDetailLinksRow, linksText, "点击编辑相关链接", linksDetail);

        var hasMinimum = !string.IsNullOrWhiteSpace(document.MinimumRequirements);
        var hasRecommended = !string.IsNullOrWhiteSpace(document.RecommendedRequirements);
        var requirementsText = (hasMinimum, hasRecommended) switch
        {
            (true, true) => "最低配置 / 推荐配置",
            (true, false) => "最低配置",
            (false, true) => "推荐配置",
            _ => string.Empty
        };
        var requirementsDetail = string.Empty;
        if (hasMinimum)
        {
            requirementsDetail = "最低配置：\n" + document.MinimumRequirements!.Trim();
        }

        if (hasRecommended)
        {
            if (requirementsDetail.Length > 0)
            {
                requirementsDetail += "\n";
            }

            requirementsDetail += "推荐配置：\n" + document.RecommendedRequirements!.Trim();
        }

        SetProjectReleaseRow(
            ProjectDetailRequirementsRow,
            requirementsText,
            "点击编辑系统需求",
            requirementsDetail);
    }

    private static void SetProjectReleaseRow(
        SettingRowButton row,
        string value,
        string clickHint,
        string? tooltipDetail = null)
    {
        row.Value = value;
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(tooltipDetail))
        {
            lines.Add(tooltipDetail);
        }
        else if (!string.IsNullOrWhiteSpace(value))
        {
            lines.Add(value);
        }

        lines.Add(clickHint);
        ToolTipService.SetToolTip(row, string.Join("\n", lines));
    }

    private static TextBlock CreateProjectReleaseSaveStatus()
    {
        return new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = GetThemeBrush("SystemFillColorCriticalBrush"),
            Visibility = Visibility.Collapsed
        };
    }

    private bool SaveProjectReleaseDocument(
        ProjectInfo project,
        ProjectReleaseDocument document,
        TextBlock saveStatusText)
    {
        var saved = _projectReleaseService.Save(project, document);
        if (saved)
        {
            saveStatusText.Text = string.Empty;
            saveStatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            saveStatusText.Text = "自动保存失败，详情见日志。";
            saveStatusText.Visibility = Visibility.Visible;
        }

        return saved;
    }

    private void FinishProjectReleaseDialog(
        ProjectInfo project,
        string failureTitle,
        bool changed,
        bool lastSaveOk,
        Func<bool> retrySave)
    {
        if (_currentProject is null ||
            !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!lastSaveOk)
        {
            lastSaveOk = retrySave();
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

        UpdateProjectDetailReleaseRows(displayProject);
        if (!lastSaveOk)
        {
            ShowFloatingTip(InfoBarSeverity.Error, failureTitle, "详情见日志。");
        }
    }

    private async void ProjectDetailTagsRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectTagsDialogAsync();
    }

    private async void ProjectDetailLanguagesRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectLanguagesDialogAsync();
    }

    private async void ProjectDetailRatingRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectRatingDialogAsync();
    }

    private async Task ShowProjectTagsDialogAsync()
    {
        if (_currentProject is null || _isProjectReleaseDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectReleaseService.Load(project);
        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        var saveStatusText = CreateProjectReleaseSaveStatus();
        var changed = false;
        var lastSaveOk = true;

        var editor = new ProjectChecklistEditor(
            ProjectReleaseCatalog.TagGroups,
            document.Tags,
            content,
            "添加自定义标签");

        bool Save()
        {
            document.Tags = editor.GetSelectedValues();
            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        editor.Changed += () =>
        {
            Save();
        };
        content.Children.Add(saveStatusText);

        _isProjectReleaseDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "类型 / 标签", content, "关闭");
        }
        finally
        {
            _isProjectReleaseDialogOpen = false;
        }

        FinishProjectReleaseDialog(project, "类型 / 标签保存失败", changed, lastSaveOk, Save);
    }

    private async Task ShowProjectLanguagesDialogAsync()
    {
        if (_currentProject is null || _isProjectReleaseDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectReleaseService.Load(project);
        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        var saveStatusText = CreateProjectReleaseSaveStatus();
        var changed = false;
        var lastSaveOk = true;

        var editor = new ProjectChecklistEditor(
            ProjectReleaseCatalog.LanguageGroups,
            document.Languages,
            content,
            "添加自定义语言");

        bool Save()
        {
            document.Languages = editor.GetSelectedValues();
            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        editor.Changed += () =>
        {
            Save();
        };
        content.Children.Add(saveStatusText);

        _isProjectReleaseDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "语言", content, "关闭");
        }
        finally
        {
            _isProjectReleaseDialogOpen = false;
        }

        FinishProjectReleaseDialog(project, "语言保存失败", changed, lastSaveOk, Save);
    }

    private async Task ShowProjectRatingDialogAsync()
    {
        if (_currentProject is null || _isProjectReleaseDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var document = _projectReleaseService.Load(project);
        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        var saveStatusText = CreateProjectReleaseSaveStatus();
        var changed = false;
        var lastSaveOk = true;

        var ratingBox = new ComboBox
        {
            PlaceholderText = "未设置",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ratingBox.Items.Add(new ComboBoxItem { Content = "未设置", Tag = null });
        foreach (var rating in ProjectReleaseCatalog.AgeRatings)
        {
            ratingBox.Items.Add(new ComboBoxItem { Content = rating, Tag = rating });
        }

        var storedRating = document.AgeRating?.Trim();
        ComboBoxItem? initialRatingItem = null;
        if (!string.IsNullOrWhiteSpace(storedRating))
        {
            initialRatingItem = ratingBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals(item.Tag as string, storedRating, StringComparison.OrdinalIgnoreCase));
        }

        ratingBox.SelectedItem = initialRatingItem ?? ratingBox.Items[0];
        content.Children.Add(ToolboxDialog.BuildField(
            "分级",
            ratingBox,
            "按商店或平台要求选择；修改即自动保存。"));

        var editor = new ProjectChecklistEditor(
            ProjectReleaseCatalog.ContentTagGroups,
            document.ContentTags,
            content,
            "添加自定义内容提示");

        bool Save()
        {
            document.AgeRating = (ratingBox.SelectedItem as ComboBoxItem)?.Tag as string;
            document.ContentTags = editor.GetSelectedValues();
            lastSaveOk = SaveProjectReleaseDocument(project, document, saveStatusText);
            if (lastSaveOk)
            {
                changed = true;
            }

            return lastSaveOk;
        }

        ratingBox.SelectionChanged += (_, _) =>
        {
            Save();
        };
        editor.Changed += () =>
        {
            Save();
        };
        content.Children.Add(saveStatusText);

        _isProjectReleaseDialogOpen = true;
        try
        {
            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "分级 / 内容提示", content, "关闭");
        }
        finally
        {
            _isProjectReleaseDialogOpen = false;
        }

        FinishProjectReleaseDialog(project, "分级 / 内容提示保存失败", changed, lastSaveOk, Save);
    }

    /// <summary>
    /// 弹窗里的通用「勾选列表 + 自定义」：
    /// 固定项按分组排成两列，最下面一组可输入自定义项、勾选和移除。
    /// 勾选变化通过 <see cref="Changed"/> 通知外层保存。
    /// </summary>
    private sealed class ProjectChecklistEditor
    {
        private readonly (string Group, string[] Items)[] _groups;
        private readonly HashSet<string> _selected;
        private readonly List<string> _custom = [];
        private readonly Dictionary<string, CheckBox> _knownChecks = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CheckBox> _customChecks = new(StringComparer.OrdinalIgnoreCase);
        private readonly StackPanel _customPanel = new() { Spacing = 6 };
        private readonly TextBlock _customEmptyText;
        private readonly TextBox _customInput;
        private bool _isSyncing;

        public event Action? Changed;

        public ProjectChecklistEditor(
            (string Group, string[] Items)[] groups,
            IEnumerable<string> initialSelected,
            StackPanel host,
            string customInputPlaceholder)
        {
            _groups = groups;
            _selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in initialSelected)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                var trimmed = value.Trim();
                var known = FindKnown(trimmed);
                if (known is not null)
                {
                    _selected.Add(known);
                    continue;
                }

                var normalized = ProjectReleaseCatalog.NormalizeCustomName(trimmed);
                if (normalized.Length == 0)
                {
                    continue;
                }

                var existingCustom = _custom.FirstOrDefault(item =>
                    string.Equals(item, normalized, StringComparison.OrdinalIgnoreCase));
                if (existingCustom is not null)
                {
                    _selected.Add(existingCustom);
                }
                else
                {
                    _custom.Add(normalized);
                    _selected.Add(normalized);
                }
            }

            foreach (var group in _groups)
            {
                var grid = new Grid { ColumnSpacing = 8, RowSpacing = 2 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var rowCount = (group.Items.Length + 1) / 2;
                for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }

                for (var index = 0; index < group.Items.Length; index++)
                {
                    var item = group.Items[index];
                    var checkBox = new CheckBox
                    {
                        Content = item,
                        IsChecked = _selected.Contains(item),
                        Tag = item
                    };
                    _knownChecks[item] = checkBox;
                    checkBox.Checked += (_, _) =>
                    {
                        if (_isSyncing)
                        {
                            return;
                        }

                        _selected.Add(item);
                        Changed?.Invoke();
                    };
                    checkBox.Unchecked += (_, _) =>
                    {
                        if (_isSyncing)
                        {
                            return;
                        }

                        _selected.Remove(item);
                        Changed?.Invoke();
                    };
                    Grid.SetRow(checkBox, index / 2);
                    Grid.SetColumn(checkBox, index % 2);
                    grid.Children.Add(checkBox);
                }

                host.Children.Add(ToolboxDialog.BuildSection(group.Group, grid));
            }

            _customEmptyText = MainWindow.CreateSecondaryText("还没有自定义项。");
            _customPanel.Children.Add(_customEmptyText);
            _customInput = new TextBox
            {
                PlaceholderText = customInputPlaceholder,
                TextWrapping = TextWrapping.Wrap
            };
            var addButton = new Button { Content = "添加", MinWidth = 64 };
            var customInputRow = new Grid { ColumnSpacing = 8 };
            customInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            customInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            customInputRow.Children.Add(_customInput);
            Grid.SetColumn(addButton, 1);
            customInputRow.Children.Add(addButton);

            foreach (var customItem in _custom.ToList())
            {
                AddCustomRow(customItem);
            }

            UpdateCustomEmptyHint();
            host.Children.Add(ToolboxDialog.BuildSection("自定义", _customPanel, customInputRow));

            _customInput.KeyDown += (_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Enter)
                {
                    AddCustomFromInput();
                    args.Handled = true;
                }
            };
            addButton.Click += (_, _) => AddCustomFromInput();
        }

        public List<string> GetSelectedValues()
        {
            return ProjectReleaseCatalog.FormatSelected(_groups, _selected, _custom);
        }

        private string? FindKnown(string name)
        {
            foreach (var group in _groups)
            {
                foreach (var item in group.Items)
                {
                    if (string.Equals(item, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return item;
                    }
                }
            }

            return null;
        }

        private void AddCustomRow(string name)
        {
            var checkBox = new CheckBox
            {
                Content = name,
                IsChecked = _selected.Contains(name),
                Tag = name
            };
            var removeButton = new Button { Content = "移除" };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(checkBox);
            Grid.SetColumn(removeButton, 1);
            row.Children.Add(removeButton);

            _customChecks[name] = checkBox;
            checkBox.Checked += (_, _) =>
            {
                if (_isSyncing)
                {
                    return;
                }

                _selected.Add(name);
                Changed?.Invoke();
            };
            checkBox.Unchecked += (_, _) =>
            {
                if (_isSyncing)
                {
                    return;
                }

                _selected.Remove(name);
                Changed?.Invoke();
            };
            removeButton.Click += (_, _) =>
            {
                _selected.Remove(name);
                _custom.RemoveAll(existing =>
                    string.Equals(existing, name, StringComparison.OrdinalIgnoreCase));
                _customChecks.Remove(name);
                _customPanel.Children.Remove(row);
                UpdateCustomEmptyHint();
                Changed?.Invoke();
            };

            _customPanel.Children.Add(row);
        }

        private void AddCustomFromInput()
        {
            var name = ProjectReleaseCatalog.NormalizeCustomName(_customInput.Text);
            if (name.Length == 0)
            {
                return;
            }

            var known = FindKnown(name);
            if (known is not null)
            {
                if (_knownChecks.TryGetValue(known, out var knownCheck))
                {
                    SetChecked(knownCheck);
                }

                _selected.Add(known);
                _customInput.Text = string.Empty;
                Changed?.Invoke();
                return;
            }

            var existingCustom = _custom.FirstOrDefault(existing =>
                string.Equals(existing, name, StringComparison.OrdinalIgnoreCase));
            if (existingCustom is not null)
            {
                if (_customChecks.TryGetValue(existingCustom, out var customCheck))
                {
                    SetChecked(customCheck);
                }

                _selected.Add(existingCustom);
                _customInput.Text = string.Empty;
                Changed?.Invoke();
                return;
            }

            _custom.Add(name);
            _selected.Add(name);
            AddCustomRow(name);
            UpdateCustomEmptyHint();
            _customInput.Text = string.Empty;
            Changed?.Invoke();
        }

        private void SetChecked(CheckBox checkBox)
        {
            _isSyncing = true;
            try
            {
                checkBox.IsChecked = true;
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void UpdateCustomEmptyHint()
        {
            _customEmptyText.Visibility = _custom.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
