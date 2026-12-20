using System;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using Microsoft.UI.Text;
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
        var oldValue = editCode ? project.Code : project.Name;

        var newValue = await PromptProjectIdentityValueAsync(editCode, oldValue);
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

        if (!await ConfirmProjectIdentityChangeAsync(project, editCode, oldValue, newValue))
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

    /// <summary>第一步：只输入新值；空值 / 非法字符 / 与当前相同 / 同名文件夹都会被拦下。</summary>
    private async Task<string?> PromptProjectIdentityValueAsync(bool editCode, string oldValue)
    {
        var label = editCode ? "英文代号" : "中文代号";
        var inputBox = new TextBox
        {
            Header = $"新的项目{label}",
            Text = oldValue,
            PlaceholderText = $"输入新的项目{label}"
        };
        var validationText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = GetThemeBrush("SystemFillColorCriticalBrush"),
            Visibility = Visibility.Collapsed
        };
        var panel = new StackPanel { Spacing = 8, MinWidth = 380 };
        panel.Children.Add(inputBox);
        panel.Children.Add(validationText);

        string? Validate(string? raw)
        {
            var value = (raw ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return $"请输入新的项目{label}。";
            }

            if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return "不能包含文件名非法字符（\\ / : * ? \" < > |）。";
            }

            if (value is "." or "..")
            {
                return "名称不能是 . 或 ..。";
            }

            if (string.Equals(value, oldValue, StringComparison.OrdinalIgnoreCase))
            {
                return $"和当前项目{label}相同。";
            }

            if (!editCode)
            {
                var targetPath = _projectWorkspaceService.BuildProjectFolderPath(_projectRootPath, value);
                if (Directory.Exists(targetPath) || File.Exists(targetPath))
                {
                    return "同名项目文件夹已存在。";
                }
            }

            return null;
        }

        void UpdatePrimary(ContentDialog dialog)
        {
            var value = inputBox.Text.Trim();
            var error = Validate(inputBox.Text);
            dialog.IsPrimaryButtonEnabled = error is null;
            // 打开时预填的是旧值：这时只禁用按钮，不挂一条红色「和当前相同」。
            var showError = error is not null &&
                            !(value.Length > 0 &&
                              string.Equals(value, oldValue, StringComparison.OrdinalIgnoreCase));
            validationText.Text = showError ? error! : string.Empty;
            validationText.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
        }

        var result = await ToolboxDialog.ShowWithResultAsync(
            RootGrid.XamlRoot,
            $"修改项目{label}",
            panel,
            "下一步",
            "取消",
            dialog =>
            {
                dialog.PrimaryButtonClick += (_, args) =>
                {
                    if (Validate(inputBox.Text) is not null)
                    {
                        args.Cancel = true;
                    }
                };
                inputBox.TextChanged += (_, _) => UpdatePrimary(dialog);
                dialog.Opened += (_, _) =>
                {
                    inputBox.Focus(FocusState.Programmatic);
                    inputBox.SelectAll();
                };
                UpdatePrimary(dialog);
            });
        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        var value = inputBox.Text.Trim();
        var finalError = Validate(value);
        if (finalError is not null)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, $"无法修改项目{label}", finalError);
            return null;
        }

        return value;
    }

    /// <summary>
    /// 第二步：列影响 + 手输新值本身才允许确认。
    /// 中文名称按原样比对（区分全半角/空格），英文代号同样逐字符比对。
    /// </summary>
    private async Task<bool> ConfirmProjectIdentityChangeAsync(
        ProjectInfo project,
        bool editCode,
        string oldValue,
        string newValue)
    {
        var label = editCode ? "英文代号" : "中文代号";
        var content = new StackPanel { Spacing = 10, MinWidth = 420 };
        content.Children.Add(new TextBlock
        {
            Text = editCode
                ? $"{label}：{oldValue} → {newValue}"
                : $"{label}：\n{oldValue}\n→ {newValue}",
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold
        });

        if (editCode)
        {
            var chapterCount = GetProjectChapterCount(project);
            content.Children.Add(new TextBlock
            {
                Text = $"将同步 {chapterCount} 个章节的代号前缀与章节文件夹。\n"
                    + "语音、本地化、TODO 备注、认领记录、浏览记忆、完成度阶段目标会一起迁移。\n"
                    + "旧的章节 CSV 会移到回收站。",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8
            });
        }
        else
        {
            content.Children.Add(new TextBlock
            {
                Text = "项目文件夹会同步改名，上次打开项目的位置会更新到新路径。",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8
            });
        }

        var confirmBox = new TextBox
        {
            Header = editCode ? "再次输入新的英文代号以确认" : "再次输入新的中文代号以确认"
        };
        content.Children.Add(confirmBox);
        content.Children.Add(CreateSecondaryText("输入一致后才能确认。"));

        bool Matches(string? typed)
        {
            return string.Equals(
                (typed ?? string.Empty).Trim(),
                newValue,
                StringComparison.Ordinal);
        }

        var result = await ToolboxDialog.ShowWithResultAsync(
            RootGrid.XamlRoot,
            $"确认修改项目{label}",
            content,
            "确认修改",
            "取消",
            dialog =>
            {
                dialog.PrimaryButtonClick += (_, args) =>
                {
                    if (!Matches(confirmBox.Text))
                    {
                        args.Cancel = true;
                    }
                };
                confirmBox.TextChanged += (_, _) =>
                {
                    dialog.IsPrimaryButtonEnabled = Matches(confirmBox.Text);
                };
                dialog.Opened += (_, _) => confirmBox.Focus(FocusState.Programmatic);
                dialog.IsPrimaryButtonEnabled = Matches(confirmBox.Text);
            });
        return result == ContentDialogResult.Primary && Matches(confirmBox.Text);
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
