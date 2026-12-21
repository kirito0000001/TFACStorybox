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
    private readonly HashSet<string> _shownProjectDataWarnings = new(StringComparer.OrdinalIgnoreCase);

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

        var loadWarning = _projectReleaseService.LastLoadWarning;
        if (!string.IsNullOrWhiteSpace(loadWarning))
        {
            foreach (var row in new[]
                     {
                         ProjectDetailTagsRow, ProjectDetailPlaytimeRow, ProjectDetailLanguagesRow,
                         ProjectDetailReleaseDateRow, ProjectDetailRatingRow, ProjectDetailPriceRow,
                         ProjectDetailLinksRow, ProjectDetailRequirementsRow
                     })
            {
                var existing = ToolTipService.GetToolTip(row) as string;
                ToolTipService.SetToolTip(
                    row,
                    string.IsNullOrWhiteSpace(existing) ? loadWarning : $"{loadWarning}\n{existing}");
            }
        }
    }

    /// <summary>
    /// 打开项目详情时汇总 meta / 介绍 / 人员 / 发行信息的读取异常提示；
    /// 同一条警告在当前进程内只弹一次，避免每次重进详情重复打扰（弹窗内仍会再次显示警告）。
    /// </summary>
    private void ShowProjectDataLoadWarnings(ProjectInfo project)
    {
        var warnings = new List<string>();
        void Add(string? warning)
        {
            if (!string.IsNullOrWhiteSpace(warning) && !warnings.Contains(warning))
            {
                warnings.Add(warning);
            }
        }

        Add(project.MetaLoadWarning);
        Add(_projectIntroService.LastLoadWarning);
        Add(_projectCreditsService.LastLoadWarning);
        Add(_projectReleaseService.LastLoadWarning);
        if (warnings.Count == 0)
        {
            return;
        }

        var key = project.Path + "|" + string.Join("\n", warnings);
        if (!_shownProjectDataWarnings.Add(key))
        {
            return;
        }

        ShowFloatingTip(InfoBarSeverity.Warning, "项目数据读取异常", string.Join("\n", warnings));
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

    private bool SaveProjectReleaseDocument(
        ProjectInfo project,
        ProjectReleaseDocument document,
        TextBlock saveStatusText)
    {
        var saved = _projectReleaseService.Save(project, document);
        ToolboxDialog.SetAutoSaveStatus(saveStatusText, saved);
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
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectReleaseService.LastLoadWarning));
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
        var changed = false;
        var lastSaveOk = true;

        var editor = new ToolboxDialog.ChecklistEditor(
            ProjectReleaseCatalog.TagGroups,
            document.Tags,
            content,
            "添加自定义标签",
            ProjectReleaseCatalog.NormalizeCustomName);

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
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectReleaseService.LastLoadWarning));
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
        var changed = false;
        var lastSaveOk = true;

        var editor = new ToolboxDialog.ChecklistEditor(
            ProjectReleaseCatalog.LanguageGroups,
            document.Languages,
            content,
            "添加自定义语言",
            ProjectReleaseCatalog.NormalizeCustomName);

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
        content.Children.Add(ToolboxDialog.BuildWarningText(_projectReleaseService.LastLoadWarning));
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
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

        var editor = new ToolboxDialog.ChecklistEditor(
            ProjectReleaseCatalog.ContentTagGroups,
            document.ContentTags,
            content,
            "添加自定义内容提示",
            ProjectReleaseCatalog.NormalizeCustomName);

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
}
