using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 项目概览「英文代号 / 中文代号」两行的修改流程：
/// 先改值，再二次确认（手输新值本身），最后才迁移数据。
///
/// <para>【为什么两步】英文代号会拖动章节代号、语音/本地化键、TODO、认领、浏览位置、
/// 完成度阶段目标一起迁移；中文代号会改项目文件夹名。两步都只做一次字段，
/// 不提供「一次改两个」的入口。</para>
/// </summary>
public sealed partial class MainWindow
{
    private async void ProjectDetailCodeRow_Click(object sender, RoutedEventArgs e)
    {
        await EditProjectIdentityAsync(editCode: true);
    }

    private async void ProjectDetailNameRow_Click(object sender, RoutedEventArgs e)
    {
        await EditProjectIdentityAsync(editCode: false);
    }

    private async Task EditProjectIdentityAsync(bool editCode)
    {
        if (_currentProject is null)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var label = editCode ? "英文代号" : "中文代号";
        var fieldLabel = $"项目{label}";
        var oldValue = editCode ? project.Code : project.Name;

        Func<string, string?>? validateExtra = null;
        if (!editCode)
        {
            validateExtra = value =>
            {
                var targetPath = _projectWorkspaceService.BuildProjectFolderPath(_projectRootPath, value);
                return Directory.Exists(targetPath) || File.Exists(targetPath)
                    ? "同名项目文件夹已存在。"
                    : null;
            };
        }

        var newValue = await PromptIdentityValueAsync(
            $"修改{fieldLabel}",
            fieldLabel,
            oldValue,
            validateExtra);
        if (newValue is null || _currentProject is null ||
            !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (editCode)
        {
            try
            {
                _projectIdentityMigrationService.ValidateProjectCodeChange(project, newValue);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "无法修改项目英文代号", error.Message);
                return;
            }
        }

        var impactText = editCode
            ? $"将同步 {GetProjectChapterCount(project)} 个章节的代号前缀与章节文件夹。\n"
              + "语音、本地化、TODO 备注、认领记录、浏览记忆、完成度阶段目标会一起迁移。\n"
              + "旧的章节 CSV 会移到回收站。"
            : "项目文件夹会同步改名，上次打开项目的位置会更新到新路径。";
        if (!await ConfirmIdentityChangeAsync(
                $"确认修改{fieldLabel}",
                label,
                oldValue,
                newValue,
                impactText,
                editCode ? "再次输入新的英文代号以确认" : "再次输入新的中文代号以确认",
                multilineValues: !editCode))
        {
            return;
        }

        if (_currentProject is null ||
            !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var updatedProject = editCode
                ? _projectIdentityMigrationService.ChangeProjectCode(_projectRootPath, project, newValue)
                : _projectIdentityMigrationService.RenameProjectName(_projectRootPath, project, newValue);

            _projectSizeCache.Remove(project.Path);
            _projectCompletionCache.Remove(project.Path);
            _projectSizeCache.Remove(updatedProject.Path);
            _projectCompletionCache.Remove(updatedProject.Path);
            _projectCompletionErrorPath = null;

            LoadProjects();
            // 重新进一次详情：RememberLastOpenedProject、浏览位置缓存、大小/完成度后台刷新都在这一条里。
            ShowProjectDetailPage(updatedProject);
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"项目{label}已修改",
                $"{oldValue} → {newValue}");
            AppendLog(LogKind.User, $"修改项目{label}：{oldValue} → {newValue}");
        }
        catch (Exception error)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                $"修改项目{label}失败",
                error.Message,
                error,
                $"修改项目{label}失败");
        }
    }

    private int GetProjectChapterCount(ProjectInfo project)
    {
        try
        {
            return _projectWorkspaceService.GetChapters(project).Count;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppendLog(LogKind.Warning, "读取章节数量失败。", error);
            return 0;
        }
    }
}
