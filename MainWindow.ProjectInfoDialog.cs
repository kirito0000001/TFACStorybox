using System;
using GalExcleTools.Controls;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 项目信息类自动保存弹窗的公共收尾：重试失败保存、刷新上次修改时间与项目列表、
/// 更新概览行，并记录一条用户操作日志。
/// </summary>
public sealed partial class MainWindow
{
    private void FinishProjectInfoDialog(
        ProjectInfo project,
        string fieldName,
        bool changed,
        bool lastSaveOk,
        Func<bool> retrySave,
        Action<ProjectInfo> updateRow)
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
            AppendLog(LogKind.User, $"更新{fieldName}：{displayProject.Name}");
        }

        updateRow(displayProject);
        if (!lastSaveOk)
        {
            ShowFloatingTip(InfoBarSeverity.Error, $"{fieldName}保存失败", "详情见日志。");
        }
    }
}
