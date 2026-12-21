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
/// 项目概览的「平台」：按分组多选，另可加自定义平台。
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
        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        var saveStatusText = ToolboxDialog.BuildAutoSaveStatusText();
        var changed = false;
        var lastSaveOk = true;
        ProjectInfo? latestProject = null;

        // 按分组顺序先列已选固定平台，再按原自定义顺序列自定义平台，
        // 让通用勾选编辑器重建时保持保存顺序稳定。
        var initialSelected = new List<string>();
        foreach (var group in ProjectPlatformCatalog.Groups)
        {
            foreach (var platform in group.Platforms)
            {
                if (parsed.Selected.Contains(platform))
                {
                    initialSelected.Add(platform);
                }
            }
        }

        foreach (var custom in parsed.CustomPlatforms)
        {
            if (parsed.Selected.Contains(custom))
            {
                initialSelected.Add(custom);
            }
        }

        var editor = new ToolboxDialog.ChecklistEditor(
            ProjectPlatformCatalog.Groups,
            initialSelected,
            content,
            "添加自定义平台",
            ProjectPlatformCatalog.NormalizeCustomName,
            "还没有自定义平台。");

        bool Save()
        {
            try
            {
                var platformText = string.Join(" / ", editor.GetSelectedValues());
                latestProject = _projectWorkspaceService.UpdateProjectPlatform(project, platformText);
                changed = true;
                lastSaveOk = true;
                ToolboxDialog.SetAutoSaveStatus(saveStatusText, saved: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                lastSaveOk = false;
                ToolboxDialog.SetAutoSaveStatus(saveStatusText, saved: false);
                AppendLog(LogKind.Error, "保存项目平台失败。", error);
            }

            return lastSaveOk;
        }

        editor.Changed += () =>
        {
            Save();
        };
        content.Children.Add(saveStatusText);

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
        if (changed)
        {
            AppendLog(LogKind.User, $"更新项目平台：{displayProject.Name}");
        }

        if (!lastSaveOk)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "项目平台保存失败", "详情见日志。");
        }
    }
}
