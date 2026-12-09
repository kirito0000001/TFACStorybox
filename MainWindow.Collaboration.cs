using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 左栏「协作」分区（用户 2026-12-09：「给左分区新建一个 git 区」）。
///
/// 【P0 范围】本地仓库：初始化、变更列表、提交、历史、单文件还原。
/// 远端、素材包、PR、Issue 按 Docs/2026-12-09-多人协作与版本管理-设计.md 后续接入；
/// 这一版不摆假按钮。
///
/// 【为什么页面骨架在 XAML 里】主题画笔必须走 ThemeResource（App.xaml 的注释里记过：
/// 代码里取 Application.Current.Resources 会拿到应用级主题那套，夜间模式切的是元素
/// RequestedTheme，会取错）。所以代码只负责填值、建列表行，不负责画卡片。
///
/// 【为什么所有 git 读写都丢到 Task.Run】21 GB 的项目即便只扫文本，状态读取也可能
/// 几百毫秒；UI 线程上直接调会把页面卡住。LibGit2Sharp 每次调用新开 Repository，
/// 后台线程各用各的实例，不做共享。
/// </summary>
public sealed partial class MainWindow
{
    private GitRepositoryService? _gitRepositoryService;
    private GitRepositoryStatus? _collaborationStatus;
    private readonly HashSet<string> _collaborationSelectedPaths =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _collaborationBusy;
    private ProjectInfo? _collaborationProject;
    private string? _collaborationIdentityLoadedForPath;

    private GitRepositoryService GitService => _gitRepositoryService ??= new GitRepositoryService();

    /// <summary>打开协作页。入口只有左栏一项，别的页面不会借它。</summary>
    private void ShowCollaborationPage()
    {
        if (_currentProject is not { } project || !Directory.Exists(project.Path))
        {
            // 项目被删/被移走：别把人留在一张空壳页上。
            ShowProjectOverviewPage();
            return;
        }

        _collaborationProject = project;
        CollaborationSubtitleText.Text = $"{project.Name} · 本地版本管理（P0）";

        ShowShellPage(CollaborationPage);
        if (!ReferenceEquals(ShellNavigation.SelectedItem, CollaborationNavItem))
        {
            SelectShellNavigationItem(CollaborationNavItem);
        }

        PlayPageEntrance(CollaborationPage);
        _ = RefreshCollaborationPageAsync();
    }

    /// <summary>
    /// 重新读一遍仓库并铺页面。
    ///
    /// 不缓存状态：外部随时可能改文件（编辑器自动保存、别的工具、命令行）。
    /// 每次进来/点刷新都重新读，读的时候禁用按钮，避免「提交到一半又刷新」。
    /// </summary>
    private async Task RefreshCollaborationPageAsync()
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        LoadCollaborationIdentity(project);
        var isRepository = GitService.IsRepository(project.Path);
        CollaborationUninitializedPanel.Visibility = isRepository
            ? Visibility.Collapsed
            : Visibility.Visible;
        CollaborationRepositoryPanel.Visibility = isRepository
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!isRepository)
        {
            _collaborationStatus = null;
            _collaborationSelectedPaths.Clear();
            CollaborationStatusRows.Children.Clear();
            CollaborationChangesPanel.Children.Clear();
            CollaborationHistoryPanel.Children.Clear();
            CollaborationChangesSummary.Text = "初始化之后这里会显示改动。";
            return;
        }

        SetCollaborationBusy(true);
        try
        {
            var status = await Task.Run(() => GitService.GetStatus(project.Path));
            var history = await Task.Run(() => GitService.GetHistory(project.Path, 20));
            if (_currentProject?.Path != project.Path)
            {
                return;
            }

            _collaborationStatus = status;
            _collaborationSelectedPaths.Clear();
            foreach (var change in status.Changes)
            {
                _collaborationSelectedPaths.Add(change.Path);
            }

            ApplyCollaborationStatus(status);
            BuildCollaborationChangeRows(status);
            BuildCollaborationHistoryRows(history);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, "读取协作仓库状态失败。", error);
            CollaborationChangesSummary.Text = "读取失败：" + error.Message;
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    /// <summary>
    /// 身份：仓库里配过就用仓库的，否则用本机设置。
    ///
    /// 【为什么仓库优先】同一台电脑可能被两个人用；仓库里的 user.name 是
    /// 「这个项目的提交人」，本机设置只是默认值。
    /// </summary>
    private void LoadCollaborationIdentity(ProjectInfo project)
    {
        // 同一项目只灌一次：刷新状态不该把用户正在输入的名字/邮箱冲掉。
        if (string.Equals(
                _collaborationIdentityLoadedForPath,
                project.Path,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var repositoryIdentity = GitService.ReadIdentity(project.Path);
        var identity = repositoryIdentity.IsComplete
            ? repositoryIdentity
            : new GitIdentity(
                _appSettings.GitUserName ?? string.Empty,
                _appSettings.GitUserEmail ?? string.Empty);

        CollaborationNameBox.Text = identity.Name;
        CollaborationEmailBox.Text = identity.Email;
        _collaborationIdentityLoadedForPath = project.Path;
    }

    private void ApplyCollaborationStatus(GitRepositoryStatus status)
    {
        CollaborationStatusRows.Children.Clear();
        CollaborationStatusRows.Children.Add(CreateCollaborationKeyValueRow(
            "分支",
            status.IsUnborn ? $"{status.BranchName}（还没有提交）" : status.BranchName));
        CollaborationStatusRows.Children.Add(CreateCollaborationKeyValueRow(
            "最近提交",
            status.IsUnborn
                ? "—"
                : $"{status.ShortHeadSha} {status.HeadMessage}",
            status.HeadSha));
        CollaborationStatusRows.Children.Add(CreateCollaborationKeyValueRow(
            "提交人",
            status.IsUnborn || status.HeadWhen is null
                ? "—"
                : $"{status.HeadAuthor} · {status.HeadWhen.Value.ToLocalTime():yyyy-MM-dd HH:mm}"));
        CollaborationStatusRows.Children.Add(CreateCollaborationKeyValueRow(
            "远端",
            status.UpstreamBranch ?? "（未配置，P2 接入）"));
        CollaborationStatusRows.Children.Add(CreateCollaborationKeyValueRow(
            "变更",
            status.Changes.Count == 0
                ? "没有未提交的改动"
                : $"{status.Changes.Count} 个文件"));
    }

    private void BuildCollaborationChangeRows(GitRepositoryStatus status)
    {
        CollaborationChangesPanel.Children.Clear();
        if (status.Changes.Count == 0)
        {
            CollaborationChangesPanel.Children.Add(new TextBlock
            {
                Text = "没有未提交的改动。",
                Opacity = 0.65
            });
            UpdateCollaborationChangesSummary();
            return;
        }

        foreach (var change in status.Changes)
        {
            CollaborationChangesPanel.Children.Add(BuildCollaborationChangeRow(change));
        }

        UpdateCollaborationChangesSummary();
    }

    private Grid BuildCollaborationChangeRow(GitChangeEntry change)
    {
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(2, 1, 2, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var check = new CheckBox
        {
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = _collaborationSelectedPaths.Contains(change.Path)
        };
        check.Checked += (_, _) =>
        {
            _collaborationSelectedPaths.Add(change.Path);
            UpdateCollaborationChangesSummary();
        };
        check.Unchecked += (_, _) =>
        {
            _collaborationSelectedPaths.Remove(change.Path);
            UpdateCollaborationChangesSummary();
        };

        var kind = new TextBlock
        {
            Text = change.KindText,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        };

        var path = new TextBlock
        {
            Text = change.Path,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(path, change.Path);

        row.Children.Add(check);
        Grid.SetColumn(kind, 1);
        row.Children.Add(kind);
        Grid.SetColumn(path, 2);
        row.Children.Add(path);

        if (change.CanRestore)
        {
            var restore = new Button
            {
                Content = "还原",
                MinWidth = 0,
                Padding = new Thickness(8, 2, 8, 2)
            };
            ToolTipService.SetToolTip(restore, "把这个文件恢复到最近一次提交的版本");
            restore.Click += async (_, _) => await RestoreCollaborationFileAsync(change);
            Grid.SetColumn(restore, 3);
            row.Children.Add(restore);
        }

        return row;
    }

    private void UpdateCollaborationChangesSummary()
    {
        var total = _collaborationStatus?.Changes.Count ?? 0;
        CollaborationChangesSummary.Text = total == 0
            ? "没有未提交的改动。"
            : $"共 {total} 个文件，已选 {_collaborationSelectedPaths.Count} 个。";
    }

    private void BuildCollaborationHistoryRows(IReadOnlyList<GitCommitInfo> history)
    {
        CollaborationHistoryPanel.Children.Clear();
        if (history.Count == 0)
        {
            CollaborationHistoryPanel.Children.Add(new TextBlock
            {
                Text = "还没有提交。",
                Opacity = 0.65
            });
            return;
        }

        foreach (var commit in history)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(2, 1, 2, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sha = new TextBlock
            {
                Text = commit.ShortSha,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(sha, commit.Sha);

            var message = new TextBlock
            {
                Text = commit.Message,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(message, commit.Message);

            var meta = new TextBlock
            {
                Text = $"{commit.AuthorName} · {commit.When.ToLocalTime():MM-dd HH:mm}",
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center
            };

            row.Children.Add(sha);
            Grid.SetColumn(message, 1);
            row.Children.Add(message);
            Grid.SetColumn(meta, 2);
            row.Children.Add(meta);
            CollaborationHistoryPanel.Children.Add(row);
        }
    }

    /// <summary>一行「标签 + 值」。值允许换行（路径可能很长），完整内容挂 tooltip。</summary>
    private static Grid CreateCollaborationKeyValueRow(string label, string value, string? toolTip = null)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var labelBlock = new TextBlock
        {
            Text = label,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        };

        var valueBlock = new TextBlock
        {
            Text = value,
            TextWrapping = TextWrapping.Wrap
        };
        if (!string.IsNullOrWhiteSpace(toolTip))
        {
            ToolTipService.SetToolTip(valueBlock, toolTip);
        }

        Grid.SetColumn(valueBlock, 1);
        row.Children.Add(labelBlock);
        row.Children.Add(valueBlock);
        return row;
    }

    // ============================== 动作 ==============================

    private void CollaborationRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshCollaborationPageAsync();
    }

    private void RefreshCollaborationStatusButton_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshCollaborationPageAsync();
    }

    private void CollaborationSelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationStatus is not { } status)
        {
            return;
        }

        _collaborationSelectedPaths.Clear();
        foreach (var change in status.Changes)
        {
            _collaborationSelectedPaths.Add(change.Path);
        }

        BuildCollaborationChangeRows(status);
    }

    private void CollaborationClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationStatus is not { } status)
        {
            return;
        }

        _collaborationSelectedPaths.Clear();
        BuildCollaborationChangeRows(status);
    }

    private void CollaborationSaveIdentityButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadCollaborationIdentity(out var identity, out var error))
        {
            _ = ShowCollaborationMessageAsync("身份还没填好", error!);
            return;
        }

        SaveCollaborationIdentity(identity);
        AppendLog(LogKind.User, "已保存提交身份。");
    }

    private async void CollaborationInitializeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        if (!TryReadCollaborationIdentity(out var identity, out var error))
        {
            await ShowCollaborationMessageAsync("先填提交身份", error!);
            return;
        }

        SaveCollaborationIdentity(identity);
        SetCollaborationBusy(true);
        GitInitializationResult? result = null;
        try
        {
            result = await Task.Run(() => GitService.Initialize(project.Path, identity));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "初始化协作仓库失败。", exception);
            await ShowCollaborationMessageAsync("初始化失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (result is not null)
        {
            AppendLog(
                LogKind.User,
                result.Created
                    ? $"已初始化协作仓库（{GitRepositoryService.DefaultBranchName} 分支）。"
                    : "仓库已经存在，没有重复初始化。");
            await RefreshCollaborationPageAsync();
        }
    }

    private async void CollaborationCommitButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        if (!TryReadCollaborationIdentity(out var identity, out var error))
        {
            await ShowCollaborationMessageAsync("先填提交身份", error!);
            return;
        }

        var paths = _collaborationSelectedPaths.ToList();
        if (paths.Count == 0)
        {
            await ShowCollaborationMessageAsync("没有选中文件", "先在变更列表里勾选要提交的文件。");
            return;
        }

        var message = CollaborationCommitMessageBox.Text.Trim();
        if (message.Length == 0)
        {
            message = BuildCommitMessageSuggestion(paths);
        }

        SaveCollaborationIdentity(identity);
        SetCollaborationBusy(true);
        GitCommitResult? result = null;
        try
        {
            result = await Task.Run(() => GitService.Commit(project.Path, paths, message, identity));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "提交失败。", exception);
            await ShowCollaborationMessageAsync("提交失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (result is not null)
        {
            CollaborationCommitMessageBox.Text = string.Empty;
            AppendLog(LogKind.User, $"已提交 {result.ShortSha}：{message}");
            await RefreshCollaborationPageAsync();
        }
    }

    private async Task RestoreCollaborationFileAsync(GitChangeEntry change)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "还原文件",
            $"把「{change.Path}」恢复到最近一次提交的版本？当前未提交的改动会丢失。",
            "还原",
            "取消"));
        if (!confirmed)
        {
            return;
        }

        SetCollaborationBusy(true);
        var restored = false;
        try
        {
            await Task.Run(() => GitService.RestoreFile(project.Path, change.Path));
            restored = true;
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, $"还原失败：{change.Path}", exception);
            await ShowCollaborationMessageAsync("还原失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (restored)
        {
            AppendLog(LogKind.User, $"已还原：{change.Path}");
            await RefreshCollaborationPageAsync();
        }
    }

    // ============================== 辅助 ==============================

    private bool TryReadCollaborationIdentity(out GitIdentity identity, out string? error)
    {
        var name = CollaborationNameBox.Text.Trim();
        var email = CollaborationEmailBox.Text.Trim();
        if (name.Length == 0)
        {
            identity = GitIdentity.Empty;
            error = "先填一个名字，它会写进每条提交记录。";
            return false;
        }

        if (email.Length == 0 || !email.Contains('@'))
        {
            identity = GitIdentity.Empty;
            error = "邮箱看起来不对，填一个能联系到你的邮箱。";
            return false;
        }

        identity = new GitIdentity(name, email);
        error = null;
        return true;
    }

    private void SaveCollaborationIdentity(GitIdentity identity)
    {
        if (!string.Equals(_appSettings.GitUserName, identity.Name, StringComparison.Ordinal)
            || !string.Equals(_appSettings.GitUserEmail, identity.Email, StringComparison.Ordinal))
        {
            _appSettings.GitUserName = identity.Name;
            _appSettings.GitUserEmail = identity.Email;
            SaveAppSettings();
        }

        if (_currentProject is { } project && GitService.IsRepository(project.Path))
        {
            try
            {
                GitService.WriteIdentity(project.Path, identity);
            }
            catch (Exception error)
            {
                // 写不进仓库配置不影响提交（提交用的是内存里的 Signature），只留一行警告。
                AppendLog(LogKind.Warning, "写入仓库提交身份失败。", error);
            }
        }
    }

    private void SetCollaborationBusy(bool busy)
    {
        _collaborationBusy = busy;
        CollaborationBusyText.Text = busy ? "读取中…" : string.Empty;
        CollaborationCommitButton.IsEnabled = !busy;
        CollaborationInitializeButton.IsEnabled = !busy;
    }

    private async Task ShowCollaborationMessageAsync(string title, string message)
    {
        await _dialogService.ShowAsync(new DialogRequest(title, message, "好", "关闭"));
    }

    /// <summary>
    /// 提交说明草稿：看路径里有没有 <c>Chapters/&lt;章&gt;/...</c>。
    /// 一章内改动就说章，跨章就说几章；都不沾就说文件数。
    /// </summary>
    internal static string BuildCommitMessageSuggestion(IReadOnlyList<string> paths)
    {
        var chapters = paths
            .Select(path => path.Split('/'))
            .Where(parts => parts.Length >= 3
                && parts[0].Equals("Chapters", StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[1])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (chapters.Count == 1)
        {
            return $"更新 {chapters[0]}（{paths.Count} 个文件）";
        }

        if (chapters.Count > 1)
        {
            return $"更新 {chapters.Count} 个章节（{paths.Count} 个文件）";
        }

        return $"更新 {paths.Count} 个文件";
    }

    private void BackToProjectDetailFromCollaboration_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationProject is not { } project || !Directory.Exists(project.Path))
        {
            ShowProjectOverviewPage();
            return;
        }

        ShowProjectDetailPage(_projectWorkspaceService.ReadProjectInfo(project.Path));
    }
}
