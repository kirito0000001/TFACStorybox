using System;
using System.IO;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 左栏「协作」分区（用户 2026-12-09：「给左分区新建一个 git 区」）。
///
/// 【这一页现在做什么】只读地报告本机仓库状态：是不是 git 仓库、在哪个分支、
/// 最近一次提交、连的远端是谁。**不写任何文件** —— 初始化、提交、推送、
/// 合并请求按 <c>Docs/2026-12-09-多人协作与版本管理-设计.md</c> 的 P0–P4
/// 分阶段接入，这一步先把位置和状态口径定下来。
///
/// 【为什么页面骨架在 XAML 里】主题画笔必须走 ThemeResource（App.xaml 的
/// 注释里记过：代码里取 Application.Current.Resources 会拿到应用级主题那套，
/// 夜间模式切的是元素 RequestedTheme，会取错）。所以字段只负责填值，
/// 不负责画卡片。
/// </summary>
public sealed partial class MainWindow
{
    private ProjectInfo? _collaborationProject;
    private StackPanel? _collaborationStatusRows;
    private TextBlock? _collaborationEmptyHint;

    /// <summary>
    /// 打开协作页。入口只有左栏一项，别的页面不会借它。
    /// </summary>
    private void ShowCollaborationPage()
    {
        if (_currentProject is not { } project || !Directory.Exists(project.Path))
        {
            // 项目被删/被移走：别把人留在一张空壳页上。
            ShowProjectOverviewPage();
            return;
        }

        _collaborationProject = project;
        _collaborationStatusRows = CollaborationStatusRows;
        _collaborationEmptyHint = CollaborationEmptyHint;

        CollaborationSubtitleText.Text = $"{project.Name} · 版本、推送与合并请求";

        ShowShellPage(CollaborationPage);
        if (!ReferenceEquals(ShellNavigation.SelectedItem, CollaborationNavItem))
        {
            SelectShellNavigationItem(CollaborationNavItem);
        }

        RefreshCollaborationStatus();
        PlayPageEntrance(CollaborationPage);
    }

    /// <summary>
    /// 重新读一遍 .git 并填状态行。
    ///
    /// 每次进页面和点「刷新状态」都走这里；不缓存 —— 状态是外面随时会变的
    /// 东西（别的工具、命令行、同步盘），缓存反而会显示过期信息。
    /// </summary>
    private void RefreshCollaborationStatus()
    {
        var project = _collaborationProject;
        if (project is null || _collaborationStatusRows is null)
        {
            return;
        }

        var snapshot = GitRepositoryProbe.Inspect(project.Path);
        var status = snapshot.IsRepository ? "已初始化" : "未接入版本管理";
        var branch = snapshot.BranchName
            ?? (snapshot.IsRepository ? "（游离 HEAD，不在任何分支上）" : "—");
        var commit = string.IsNullOrEmpty(snapshot.ShortCommit)
            ? "—"
            : snapshot.ShortCommit;
        // 先落到局部变量：IsNullOrWhiteSpace 的否定分支能收窄成非空，
        // 直接从 record 的属性上取，编译器不会替我们记住这一点。
        var remoteUrl = snapshot.RemoteUrl;
        var remote = string.IsNullOrWhiteSpace(remoteUrl) ? "（未配置）" : remoteUrl;
        var gitDirectory = snapshot.GitDirectory ?? "—";

        _collaborationStatusRows.Children.Clear();
        _collaborationStatusRows.Children.Add(BuildCollaborationStatusRow("仓库状态", status));
        _collaborationStatusRows.Children.Add(BuildCollaborationStatusRow("当前分支", branch));
        _collaborationStatusRows.Children.Add(BuildCollaborationStatusRow(
            "最近提交",
            commit,
            snapshot.HeadCommit));
        _collaborationStatusRows.Children.Add(BuildCollaborationStatusRow("远端地址", remote));
        _collaborationStatusRows.Children.Add(BuildCollaborationStatusRow(
            "仓库位置",
            gitDirectory,
            gitDirectory));
        _collaborationStatusRows.Children.Add(BuildCollaborationStatusRow(
            "项目路径",
            project.Path,
            project.Path));

        if (_collaborationEmptyHint is not null)
        {
            _collaborationEmptyHint.Visibility = snapshot.IsRepository
                ? Visibility.Collapsed
                : Visibility.Visible;
            _collaborationEmptyHint.Text = snapshot.IsRepository
                ? string.Empty
                : "这个项目还没有版本库。初始化会新建 .git 与忽略规则（P0 下一步接入），"
                    + "不会改动现有文件；在那之前，导出/导入项目包仍是交换内容的办法。";
        }
    }

    /// <summary>
    /// 一行「标签 + 值」。值允许换行（远端地址可能很长），完整内容挂在 tooltip 上。
    /// </summary>
    private static Grid BuildCollaborationStatusRow(string label, string value, string? toolTip = null)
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

    private void BackToProjectDetailFromCollaboration_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationProject is not { } project || !Directory.Exists(project.Path))
        {
            ShowProjectOverviewPage();
            return;
        }

        ShowProjectDetailPage(_projectWorkspaceService.ReadProjectInfo(project.Path));
    }

    private void RefreshCollaborationStatusButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshCollaborationStatus();
        AppendLog(LogKind.Info, "已刷新协作状态。");
    }
}
