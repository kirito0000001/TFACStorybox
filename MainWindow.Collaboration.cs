using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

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
    private readonly GitCredentialStore _gitCredentialStore = new();
    private readonly AssetManifestService _assetManifestService = new();
    private readonly GiteePullRequestProvider _pullRequestProvider = new();
    private readonly GiteeIssueProvider _issueProvider = new();
    private readonly IssueService _issueService = new();
    private readonly ServerSettingsService _serverSettingsService = new();
    private readonly TeamRoleService _teamRoleService = new();
    private readonly GitHubDeviceFlowService _gitHubDeviceFlowService = new();
    private readonly GitAccountService _gitAccountService = new();
    private GitPlatform _selectedPlatform = GitPlatform.Gitee;
    private bool _loginBusy;
    private CancellationTokenSource? _loginCancellation;
    private string? _serverLoadedForPath;
    private GitRepositoryStatus? _collaborationStatus;
    private readonly HashSet<string> _collaborationSelectedPaths =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _collaborationBusy;
    private ProjectInfo? _collaborationProject;
    private string? _collaborationIdentityLoadedForPath;
    private string? _collaborationRemoteLoadedForPath;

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
        RefreshLoginUi();
        _ = RefreshCollaborationPageAsync();
    }

    // ============================== 第 1 步：选择账号 ==============================

    /// <summary>
    /// 登录卡的两态：先选平台（三张卡），点下去之后换成「等待授权」。
    ///
    /// 【为什么不是一屏摆完】用户 2026-12-10：「三个按钮，点了之后跳转对应的登录界面，
    /// 选择一个方案之后这个页面就变为等待登录中」。
    /// 一页只做一件事，比「选平台 + 填地址 + 填令牌」同时摊在眼前清楚得多。
    /// </summary>
    private void RefreshLoginUi()
    {
        if (CollaborationPlatformChooser is null)
        {
            return;
        }

        var hasAccount = _gitAccountService.GetCurrent() is not null;
        CollaborationPlatformChooser.Visibility = hasAccount ? Visibility.Collapsed : Visibility.Visible;
        CollaborationLoginWaiting.Visibility = Visibility.Collapsed;

        // 已登录就整块藏起来（这一页只在初次 / 重新登录时出现）。
        CollaborationLoginPanel.Visibility = hasAccount ? Visibility.Collapsed : Visibility.Visible;
        CollaborationAfterLoginPanel.Visibility = hasAccount ? Visibility.Visible : Visibility.Collapsed;

        RebuildPageDots(hasAccount ? 1 : 0);
    }

    /// <summary>
    /// 底部页点：当前页那一颗拉长成小横条，其余是圆点。
    ///
    /// 【为什么用圆点不用「1 / 4」文字】用户 2026-12-10 的画稿就是这种——
    /// 一眼看得出"我在第几步、还有几步"，不用读数字。
    ///
    /// 【为什么画笔不用 Application.Current.Resources】夜间模式切的是元素的
    /// RequestedTheme，应用级资源拿到的是另一套画笔（App.xaml 里记过这条坑）。
    /// 这里用代码里的固定色，配 CurrentTheme 不需要额外照顾。
    /// </summary>
    private void RebuildPageDots(int currentIndex)
    {
        if (CollaborationPageDots is null)
        {
            return;
        }

        // 协作向导暂时按四页规划：登录 → 仓库 → 远端 → 完成。
        const int totalPages = 4;
        CollaborationPageDots.Children.Clear();
        for (var index = 0; index < totalPages; index++)
        {
            var isCurrent = index == currentIndex;
            var dot = new Border
            {
                Width = isCurrent ? 22 : 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(isCurrent
                    ? Windows.UI.Color.FromArgb(255, 76, 194, 255)
                    : Windows.UI.Color.FromArgb(90, 140, 140, 140))
            };
            CollaborationPageDots.Children.Add(dot);
        }
    }

    /// <summary>切换到「等待授权」：藏掉三张卡，显示进度与操纵按钮。</summary>
    private void ShowLoginWaiting(string title, string detail)
    {
        CollaborationPlatformChooser.Visibility = Visibility.Collapsed;
        CollaborationLoginWaiting.Visibility = Visibility.Visible;
        CollaborationPasteTokenPanel.Visibility = Visibility.Collapsed;
        CollaborationWaitingTitle.Text = title;
        CollaborationWaitingDetail.Text = detail;
        CollaborationLoginStatusText.Text = string.Empty;
        CollaborationWaitingProgress.IsIndeterminate = true;
    }

    private void BackToPlatformChooser()
    {
        _loginCancellation?.Cancel();
        CollaborationPlatformChooser.Visibility = Visibility.Visible;
        CollaborationLoginWaiting.Visibility = Visibility.Collapsed;
        CollaborationPasteTokenPanel.Visibility = Visibility.Collapsed;
        CollaborationLoginStatusText.Text = string.Empty;
    }

    private async void CollaborationChoosePlatform_Click(object sender, RoutedEventArgs e)
    {
        if (_loginBusy || sender is not Button { Tag: string tag })
        {
            return;
        }

        _selectedPlatform = tag switch
        {
            "GitHub" => GitPlatform.GitHub,
            "SelfHosted" => GitPlatform.SelfHosted,
            _ => GitPlatform.Gitee
        };

        var info = GitPlatformCatalog.Get(_selectedPlatform);

        // 自建服务器还不知道问谁，先要地址。
        if (info.IsSelfHosted)
        {
            ShowLoginWaiting("先填服务器地址", "自建服务器（Gitea / Forgejo）需要知道它在哪。");
            CollaborationPasteTokenPanel.Visibility = Visibility.Visible;
            CollaborationSelfHostedUrlBox.Visibility = Visibility.Visible;
            CollaborationWaitingHint.Text = "填好地址和令牌后点「用这个令牌登录」。";
            return;
        }

        // Gitee / GitHub：直接走浏览器授权，之后等结果。
        ShowLoginWaiting(
            $"正在打开 {info.DisplayName} 授权页…",
            "会在浏览器里完成授权，回来自动继续。");
        await BeginBrowserLoginAsync(info);
    }

    /// <summary>
    /// 打开浏览器发起授权，然后等结果。
    ///
    /// 【当前实现】Gitee / GitHub 都用「设备码（Device Flow）」风格的等待：
    /// GitHub 有正式的 Device Flow；Gitee 目前没有公开的 Device Flow 端点，
    /// 所以这里先打开它的令牌页面，让用户建好令牌后粘贴回来（见下面的降级路径）。
    /// 等确认 Gitee 的端点后再换成真轮询，界面不用改。
    /// </summary>
    private async Task BeginBrowserLoginAsync(GitPlatformInfo info)
    {
        _loginCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _loginCancellation = cancellation;
        _loginBusy = true;

        try
        {
            if (info.Platform == GitPlatform.GitHub)
            {
                await RunGitHubDeviceFlowAsync(info, cancellation.Token);
                return;
            }

            // Gitee：没有 Device Flow，退化成「打开令牌页 → 粘贴回来」。
            OpenInBrowser("https://gitee.com/profile/personal_access_tokens");
            ShowLoginWaiting(
                "在浏览器里生成令牌",
                "已打开 Gitee 的私人令牌页。生成后复制令牌，回到这里粘贴。");
            CollaborationWaitingHint.Text = "勾选 projects、pull_requests、issues，生成后复制令牌。";
            CollaborationPasteTokenButton_Click(this, new RoutedEventArgs());
        }
        catch (OperationCanceledException)
        {
            BackToPlatformChooser();
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, "发起登录失败。", error);
            CollaborationLoginStatusText.Text = "登录失败：" + error.Message;
        }
        finally
        {
            _loginBusy = false;
        }
    }

    /// <summary>GitHub 的正式设备码流程：显示 user_code，轮询到授权为止。</summary>
    private async Task RunGitHubDeviceFlowAsync(GitPlatformInfo info, CancellationToken cancellationToken)
    {
        var clientId = _appSettings.GitHubOAuthClientId;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            // 没配 OAuth App 时同样退化成粘贴令牌，不让用户卡在这里。
            OpenInBrowser("https://github.com/settings/tokens");
            ShowLoginWaiting(
                "在浏览器里生成令牌",
                "已打开 GitHub 的令牌页。勾选 repo，生成后复制令牌粘贴回来。");
            CollaborationPasteTokenButton_Click(this, new RoutedEventArgs());
            return;
        }

        var deviceCode = await _gitHubDeviceFlowService.StartAsync(clientId, cancellationToken);
        CopyToClipboard(deviceCode.UserCode);
        OpenInBrowser(deviceCode.VerificationUri);

        ShowLoginWaiting(
            "等待浏览器授权…",
            $"在打开的页面里输入代码 {deviceCode.UserCode}（已复制到剪贴板）。");
        CollaborationWaitingHint.Text = "授权完成后这里会自动进入下一步，不用手动刷新。";

        var progress = new Progress<string>(message =>
            CollaborationWaitingDetail.Text = message);
        var login = await _gitHubDeviceFlowService.PollAsync(
            clientId,
            deviceCode,
            progress,
            cancellationToken);

        CompleteLogin(info, login.Login, login.Token, serverUrl: null);
    }

    /// <summary>登录成功：存账号、切下一步。</summary>
    private void CompleteLogin(GitPlatformInfo info, string login, string token, string? serverUrl)
    {
        _gitAccountService.SaveAccount(
            new GitAccountSession
            {
                Platform = info.Platform,
                Login = login,
                Host = info.IsSelfHosted
                    ? new Uri(serverUrl!).Host
                    : info.Host,
                ServerUrl = serverUrl
            },
            token);

        CollaborationLoginTokenBox.Password = string.Empty;
        AppendLog(LogKind.User, $"协作账号登录成功：{info.DisplayName} · {login}");

        RefreshLoginUi();
        _ = RefreshCollaborationPageAsync();
    }

    private void CollaborationCancelLoginButton_Click(object sender, RoutedEventArgs e)
    {
        BackToPlatformChooser();
    }

    private void CollaborationPasteTokenButton_Click(object sender, RoutedEventArgs e)
    {
        CollaborationPasteTokenPanel.Visibility = Visibility.Visible;
        CollaborationLoginTokenBox.Focus(FocusState.Programmatic);
    }

    private void CollaborationReopenBrowserButton_Click(object sender, RoutedEventArgs e)
    {
        var info = GitPlatformCatalog.Get(_selectedPlatform);
        OpenInBrowser(info.IsSelfHosted
            ? CollaborationSelfHostedUrlBox.Text.Trim()
            : info.Platform == GitPlatform.GitHub
                ? "https://github.com/settings/tokens"
                : "https://gitee.com/profile/personal_access_tokens");
    }

    private async void CollaborationLoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loginBusy)
        {
            return;
        }

        var token = CollaborationLoginTokenBox.Password;
        if (string.IsNullOrWhiteSpace(token))
        {
            CollaborationLoginStatusText.Text = "先粘贴私人令牌。";
            return;
        }

        var info = GitPlatformCatalog.Get(_selectedPlatform);
        var serverUrl = info.IsSelfHosted ? CollaborationSelfHostedUrlBox.Text.Trim() : null;
        if (info.IsSelfHosted
            && (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps))
        {
            CollaborationLoginStatusText.Text = "自建服务器要先填 https 地址。";
            return;
        }

        _loginBusy = true;
        CollaborationLoginButton.IsEnabled = false;
        CollaborationLoginStatusText.Text = "正在验证令牌…";
        GitLoginCheck? check = null;
        try
        {
            check = await _gitAccountService.VerifyAsync(
                _selectedPlatform,
                token,
                serverUrl,
                CancellationToken.None);
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Error, "登录验证失败。", error);
            CollaborationLoginStatusText.Text = "登录失败：" + error.Message;
        }
        finally
        {
            _loginBusy = false;
            CollaborationLoginButton.IsEnabled = true;
        }

        if (check is null)
        {
            return;
        }

        if (!check.Success)
        {
            CollaborationLoginStatusText.Text = check.Error ?? "登录失败。";
            return;
        }

        CompleteLogin(info, check.Login!, token, serverUrl);
    }

    private void OpenInBrowser(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, "打开浏览器失败。", error);
        }
    }

    private void CopyToClipboard(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception)
        {
            // 剪贴板被占用不影响流程，用户还能手抄。
        }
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

        LoadCollaborationRemote(project);
        LoadServerSettings(project);
        UpdateCollaborationManifestSummary(project);
        UpdatePullRequestStatus(project);
        UpdateIssueStatus(project);
        _ = UpdateClaimsUiAsync(project);
        UpdateConflictsUi(project);
        SetCollaborationBusy(true);
        try
        {
            var status = await Task.Run(() => GitService.GetStatus(project.Path));
            var history = await Task.Run(() => GitService.GetHistory(project.Path, 20));
            var remoteUrl = GitService.GetRemoteUrl(project.Path);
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

            ApplyCollaborationStatus(status, remoteUrl);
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

    /// <summary>把仓库里记的远端地址和账号灌进输入框（同一项目只灌一次）。</summary>
    private void LoadCollaborationRemote(ProjectInfo project)
    {
        if (string.Equals(
                _collaborationRemoteLoadedForPath,
                project.Path,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CollaborationRemoteUrlBox.Text = GitService.GetRemoteUrl(project.Path) ?? string.Empty;
        CollaborationAccountBox.Text = GitService.GetAccount(project.Path) ?? string.Empty;
        CollaborationTokenBox.Password = string.Empty;
        UpdateCollaborationCredentialHint();
        _collaborationRemoteLoadedForPath = project.Path;
    }

    private void UpdateCollaborationManifestSummary(ProjectInfo project)
    {
        var info = _assetManifestService.GetManifestInfo(project.Path);
        CollaborationManifestSummary.Text = info.Exists
            ? $"共 {info.Count} 条，最后更新 {info.UpdatedAt!.Value.ToLocalTime():yyyy-MM-dd HH:mm}。"
            : "还没有生成清单。";
    }

    private void UpdateCollaborationCredentialHint()
    {        var platform = GitCredentialStore.DetectPlatform(CollaborationRemoteUrlBox.Text);
        var login = CollaborationAccountBox.Text.Trim();
        var stored = login.Length > 0 && _gitCredentialStore.TryRead(platform, login) is not null;
        CollaborationCredentialHint.Text = stored
            ? "这个账号的令牌已保存在 Windows 凭据管理器；留空表示沿用。"
            : "第一次连接要填私人令牌：Gitee 在「设置 → 私人令牌」，GitHub 在「Settings → Developer settings → Tokens」。";
    }

    /// <summary>读三个输入框并做基本校验（https + 账号）。</summary>
    private bool TryReadRemoteSettings(out string url, out string account, out string? error)
    {
        url = CollaborationRemoteUrlBox.Text.Trim();
        account = CollaborationAccountBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            error = "仓库地址要是 https 开头，例如 https://gitee.com/账号/仓库.git。";
            return false;
        }

        if (account.Length == 0)
        {
            error = "填一下 Gitee / GitHub 的登录名。";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>输入框里有就用输入的，没有就取凭据库里存的。</summary>
    private string? ResolveCollaborationToken(string url, string account)
    {
        var typed = CollaborationTokenBox.Password;
        if (!string.IsNullOrWhiteSpace(typed))
        {
            return typed;
        }

        return _gitCredentialStore.TryRead(GitCredentialStore.DetectPlatform(url), account);
    }

    private void PersistTypedToken(string url, string account)
    {
        var typed = CollaborationTokenBox.Password;
        if (string.IsNullOrWhiteSpace(typed))
        {
            return;
        }

        _gitCredentialStore.Save(GitCredentialStore.DetectPlatform(url), account, typed);
        CollaborationTokenBox.Password = string.Empty;
        UpdateCollaborationCredentialHint();
    }

    /// <summary>拉取/推送前确认：输入框里的地址确实已经保存进仓库。</summary>
    private bool EnsureRemoteSaved(ProjectInfo project, string url)
    {
        return string.Equals(
            GitService.GetRemoteUrl(project.Path),
            url,
            StringComparison.Ordinal);
    }

    private void ApplyCollaborationStatus(GitRepositoryStatus status, string? remoteUrl)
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
            remoteUrl ?? "（未配置）",
            remoteUrl));
        if (!status.IsUnborn && status.UpstreamBranch is not null)
        {
            CollaborationStatusRows.Children.Add(CreateCollaborationKeyValueRow(
                "领先/落后",
                $"领先 {status.AheadBy ?? 0} 个提交 · 落后 {status.BehindBy ?? 0} 个提交"));
        }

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

    private async void CollaborationConnectRemoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        if (!TryReadRemoteSettings(out var url, out var account, out var error))
        {
            await ShowCollaborationMessageAsync("远端还没填好", error!);
            return;
        }

        var token = ResolveCollaborationToken(url, account);
        if (token is null)
        {
            await ShowCollaborationMessageAsync("还差令牌", "第一次连接需要填私人令牌。");
            return;
        }

        SetCollaborationBusy(true);
        var referenceCount = -1;
        try
        {
            await Task.Run(() =>
            {
                GitService.SetRemoteUrl(project.Path, url);
                GitService.SetAccount(project.Path, account);
            });
            PersistTypedToken(url, account);
            referenceCount = await Task.Run(() => GitService.TestRemote(url, account, token));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "连接远端失败。", exception);
            await ShowCollaborationMessageAsync("连接失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (referenceCount >= 0)
        {
            AppendLog(LogKind.User, $"已连接远端：{url}（{referenceCount} 个引用）。");
            await RefreshCollaborationPageAsync();
        }
    }

    private async void CollaborationTestRemoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy)
        {
            return;
        }

        if (!TryReadRemoteSettings(out var url, out var account, out var error))
        {
            await ShowCollaborationMessageAsync("远端还没填好", error!);
            return;
        }

        var token = ResolveCollaborationToken(url, account);
        if (token is null)
        {
            await ShowCollaborationMessageAsync("还差令牌", "填一下私人令牌再测试。");
            return;
        }

        SetCollaborationBusy(true);
        var referenceCount = -1;
        try
        {
            referenceCount = await Task.Run(() => GitService.TestRemote(url, account, token));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "测试远端失败。", exception);
            await ShowCollaborationMessageAsync("连接失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (referenceCount >= 0)
        {
            AppendLog(LogKind.User, $"测试成功：能看到 {referenceCount} 个引用。");
            await ShowCollaborationMessageAsync("连接成功", $"能看到 {referenceCount} 个引用。");
        }
    }

    private async void CollaborationPullButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        if (!TryReadRemoteSettings(out var url, out var account, out var error))
        {
            await ShowCollaborationMessageAsync("远端还没填好", error!);
            return;
        }

        if (!EnsureRemoteSaved(project, url))
        {
            await ShowCollaborationMessageAsync("先保存并连接", "这个地址还没保存进仓库，点一下「保存并连接」。");
            return;
        }

        if (!TryReadCollaborationIdentity(out var identity, out var identityError))
        {
            await ShowCollaborationMessageAsync("先填提交身份", identityError!);
            return;
        }

        var token = ResolveCollaborationToken(url, account);
        if (token is null)
        {
            await ShowCollaborationMessageAsync("还差令牌", "填一下私人令牌再更新。");
            return;
        }

        PersistTypedToken(url, account);
        var transfer = new Progress<string>(message => CollaborationBusyText.Text = message);
        SetCollaborationBusy(true);
        GitPullResult? result = null;
        try
        {
            result = await Task.Run(() => GitService.Pull(project.Path, identity, account, token, transfer));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "拉取失败。", exception);
            await ShowCollaborationMessageAsync("更新失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (result is not null)
        {
            AppendLog(LogKind.User, "更新：" + result.Summary);
            await RefreshCollaborationPageAsync();
        }
    }

    private async void CollaborationPushButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        if (!TryReadRemoteSettings(out var url, out var account, out var error))
        {
            await ShowCollaborationMessageAsync("远端还没填好", error!);
            return;
        }

        if (!EnsureRemoteSaved(project, url))
        {
            await ShowCollaborationMessageAsync("先保存并连接", "这个地址还没保存进仓库，点一下「保存并连接」。");
            return;
        }

        if (!TryReadCollaborationIdentity(out var identity, out var identityError))
        {
            await ShowCollaborationMessageAsync("先填提交身份", identityError!);
            return;
        }

        var token = ResolveCollaborationToken(url, account);
        if (token is null)
        {
            await ShowCollaborationMessageAsync("还差令牌", "填一下私人令牌再推送。");
            return;
        }

        PersistTypedToken(url, account);
        var transfer = new Progress<string>(message => CollaborationBusyText.Text = message);
        SetCollaborationBusy(true);
        GitPushResult? result = null;
        try
        {
            result = await Task.Run(() => GitService.Push(
                project.Path,
                account,
                token,
                progress: transfer));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "推送失败。", exception);
            await ShowCollaborationMessageAsync("推送失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (result is not null)
        {
            AppendLog(LogKind.User, result.Summary);
            await RefreshCollaborationPageAsync();
        }
    }

    // ============================== P5：合并请求（Gitee） ==============================

    private void UpdatePullRequestStatus(ProjectInfo project)
    {
        var branch = GitService.GetCurrentBranchName(project.Path);
        CollaborationPullRequestStatus.Text = $"当前分支：{branch}。点「刷新列表」读取 Gitee 上的 PR。";
    }

    private async void CollaborationRefreshPullRequestButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshPullRequestsAsync();
    }

    private async Task RefreshPullRequestsAsync()
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        if (!TryPreparePullRequest(project, out var owner, out var repo, out var token, out var error))
        {
            await ShowCollaborationMessageAsync("还差一点", error!);
            return;
        }

        SetCollaborationBusy(true);
        CollaborationPullRequestStatus.Text = "正在读取 PR 列表…";
        try
        {
            var list = await Task.Run(() => _pullRequestProvider.ListAsync(
                owner,
                repo,
                token,
                PullRequestFilter.All,
                CancellationToken.None));
            BuildPullRequestRows(list, owner, repo, token);
            CollaborationPullRequestStatus.Text = list.Count == 0
                ? "没有 PR。"
                : $"共 {list.Count} 条 PR。";
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "读取 PR 列表失败。", exception);
            CollaborationPullRequestStatus.Text = "读取失败：" + exception.Message;
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private void BuildPullRequestRows(
        IReadOnlyList<PullRequestSummary> list,
        string owner,
        string repo,
        string token)
    {
        CollaborationPullRequestList.Children.Clear();
        if (list.Count == 0)
        {
            CollaborationPullRequestList.Children.Add(new TextBlock
            {
                Text = "还没有 PR。",
                Opacity = 0.65
            });
            return;
        }

        foreach (var pullRequest in list)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(2, 2, 2, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var number = new TextBlock
            {
                Text = $"#{pullRequest.Number}",
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center
            };

            var title = new TextBlock
            {
                Text = pullRequest.Title,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(title, pullRequest.Title);

            var state = new TextBlock
            {
                Text = pullRequest.StateText,
                Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center
            };

            var meta = new TextBlock
            {
                Text = string.IsNullOrEmpty(pullRequest.CreatedAt?.ToString())
                    ? pullRequest.Author
                    : $"{pullRequest.Author} · {pullRequest.CreatedAt.Value.ToLocalTime():MM-dd HH:mm}",
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(meta, pullRequest.Author);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };

            var open = new Button
            {
                Content = "打开",
                MinWidth = 0,
                Padding = new Thickness(8, 2, 8, 2)
            };
            open.Click += (_, _) => OpenPullRequestInBrowser(pullRequest.WebUrl);
            buttons.Children.Add(open);

            var changes = new Button
            {
                Content = "改动",
                MinWidth = 0,
                Padding = new Thickness(8, 2, 8, 2)
            };
            changes.Click += async (_, _) => await ShowPullRequestChangesAsync(pullRequest);
            buttons.Children.Add(changes);

            if (string.Equals(pullRequest.State, "open", StringComparison.OrdinalIgnoreCase))
            {
                var merge = new Button
                {
                    Content = "合并",
                    MinWidth = 0,
                    Padding = new Thickness(8, 2, 8, 2)
                };
                merge.Click += async (_, _) => await MergePullRequestAsync(pullRequest, owner, repo, token);
                buttons.Children.Add(merge);
            }

            row.Children.Add(number);
            Grid.SetColumn(title, 1);
            row.Children.Add(title);
            Grid.SetColumn(state, 2);
            row.Children.Add(state);
            Grid.SetColumn(meta, 3);
            row.Children.Add(meta);
            Grid.SetColumn(buttons, 4);
            row.Children.Add(buttons);
            CollaborationPullRequestList.Children.Add(row);
        }
    }

    private async Task ShowPullRequestChangesAsync(PullRequestSummary pullRequest)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        IReadOnlyList<GitChangedFile> changes;
        try
        {
            changes = await Task.Run(() => GitService.GetChangesBetween(
                project.Path,
                pullRequest.BaseRef,
                pullRequest.HeadRef));
        }
        catch (Exception exception)
        {
            await ShowCollaborationMessageAsync("读取改动失败", exception.Message);
            return;
        }

        if (changes.Count == 0)
        {
            await ShowCollaborationMessageAsync(
                "本地还没有这个分支的提交",
                "先更新（拉取）一次，让远端分支落到本地，再点「改动」。");
            return;
        }

        var assetCount = changes.Count(change => change.IsAsset);
        var lines = new StringBuilder();
        lines.AppendLine($"#{pullRequest.Number} {pullRequest.Title}");
        lines.AppendLine($"{pullRequest.HeadRef} → {pullRequest.BaseRef} · 共 {changes.Count} 个文件（素材 {assetCount}）");
        lines.AppendLine();
        foreach (var change in changes.Take(40))
        {
            lines.AppendLine($"[{change.StatusText}] {change.Path}");
        }

        if (changes.Count > 40)
        {
            lines.AppendLine($"…还有 {changes.Count - 40} 个文件，打开网页看完整 diff。");
        }

        await ShowCollaborationMessageAsync("PR 改动（文件级）", lines.ToString());
    }

    private async Task MergePullRequestAsync(
        PullRequestSummary pullRequest,
        string owner,
        string repo,
        string token)
    {
        if (_collaborationBusy)
        {
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
            "合并 PR",
            $"把 #{pullRequest.Number}「{pullRequest.Title}」合并到 main？",
            "合并",
            "取消"));
        if (!confirmed)
        {
            return;
        }

        SetCollaborationBusy(true);
        PullRequestMergeResult? result = null;
        try
        {
            result = await Task.Run(() => _pullRequestProvider.MergeAsync(
                owner,
                repo,
                token,
                pullRequest.Number,
                CancellationToken.None));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, $"合并 PR #{pullRequest.Number} 失败。", exception);
            await ShowCollaborationMessageAsync("合并失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (result is not null)
        {
            AppendLog(
                LogKind.User,
                result.Merged
                    ? $"已合并 PR #{pullRequest.Number}。"
                    : $"PR #{pullRequest.Number} 没有合并：{result.Message}");
            await RefreshPullRequestsAsync();
        }
    }

    private async void CollaborationCreateBranchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var suffix = CollaborationWorkBranchBox.Text.Trim();
        if (suffix.Length == 0)
        {
            suffix = DateTime.Now.ToString("MMdd-HHmm");
        }

        var branchName = "work/" + SanitizeBranchSuffix(suffix);
        SetCollaborationBusy(true);
        var created = false;
        try
        {
            await Task.Run(() => GitService.CreateAndCheckoutBranch(project.Path, branchName));
            created = true;
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, $"创建分支 {branchName} 失败。", exception);
            await ShowCollaborationMessageAsync("创建分支失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (created)
        {
            AppendLog(LogKind.User, $"已切换到工作分支 {branchName}。");
            await RefreshCollaborationPageAsync();
        }
    }

    private async void CollaborationCreatePullRequestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        if (!TryPreparePullRequest(project, out var owner, out var repo, out var token, out var error))
        {
            await ShowCollaborationMessageAsync("还差一点", error!);
            return;
        }

        var branch = GitService.GetCurrentBranchName(project.Path);
        if (string.Equals(branch, "main", StringComparison.OrdinalIgnoreCase)
            || string.Equals(branch, "master", StringComparison.OrdinalIgnoreCase))
        {
            await ShowCollaborationMessageAsync(
                "先建工作分支",
                "main 受保护，直接在 main 上的改动不能开 PR。先在下面新建并切换一个工作分支，再提交。");
            return;
        }

        var title = CollaborationPullRequestTitleBox.Text.Trim();
        if (title.Length == 0)
        {
            title = $"{branch} 的改动";
        }

        var body = CollaborationPullRequestBodyBox.Text.Trim();
        SetCollaborationBusy(true);
        PullRequestCreateResult? created = null;
        try
        {
            created = await Task.Run(() => _pullRequestProvider.CreateAsync(
                owner,
                repo,
                token,
                title,
                body,
                branch,
                "main",
                CancellationToken.None));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "创建 PR 失败。", exception);
            await ShowCollaborationMessageAsync("创建 PR 失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (created is not null)
        {
            CollaborationPullRequestTitleBox.Text = string.Empty;
            CollaborationPullRequestBodyBox.Text = string.Empty;
            AppendLog(LogKind.User, $"已创建 PR #{created.Number}：{title}");
            await RefreshPullRequestsAsync();
        }
    }

    /// <summary>PR 操作共用的前置检查：远端已保存、是 Gitee、能拆出 owner/repo、有 token。</summary>
    private bool TryPreparePullRequest(
        ProjectInfo project,
        out string owner,
        out string repo,
        out string token,
        out string? error)
    {
        owner = string.Empty;
        repo = string.Empty;
        token = string.Empty;

        if (!TryReadRemoteSettings(out var url, out var account, out error))
        {
            return false;
        }

        if (!_pullRequestProvider.CanHandle(url))
        {
            error = "PR 目前只支持 Gitee；GitHub/Gitea 的 provider 以后再加。";
            return false;
        }

        var parsed = _pullRequestProvider.ParseRepository(url);
        if (parsed is null)
        {
            error = "从仓库地址里看不出 owner/repo，确认地址形如 https://gitee.com/账号/仓库.git。";
            return false;
        }

        if (!EnsureRemoteSaved(project, url))
        {
            error = "这个地址还没保存进仓库，点一下「保存并连接」。";
            return false;
        }

        var resolved = ResolveCollaborationToken(url, account);
        if (resolved is null)
        {
            error = "还没有令牌：填一下私人令牌。";
            return false;
        }

        owner = parsed.Value.Owner;
        repo = parsed.Value.Repo;
        token = resolved;
        error = null;
        return true;
    }

    private void OpenPullRequestInBrowser(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Warning, "打不开 PR 网页。", exception);
        }
    }

    private static string SanitizeBranchSuffix(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var invalid = ch is '~' or '^' or ':' or '?' or '*' or '[' or '\\'
                || char.IsWhiteSpace(ch);
            builder.Append(invalid ? '-' : ch);
        }

        var result = builder.ToString().Trim('/', '-');
        return result.Length == 0 ? "change" : result;
    }

    // ============================== P6：任务（Issue） ==============================

    private void UpdateIssueStatus(ProjectInfo project)
    {
        var drafts = _issueService.ReadDrafts(project.Path).Count;
        CollaborationIssueStatus.Text = drafts > 0
            ? $"有 {drafts} 条草稿还没发出去；联网后点「重试草稿」。"
            : "点「刷新列表」读取未关闭的 Issue。";
    }

    private async void CollaborationRefreshIssueButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshIssuesAsync();
    }

    private async Task RefreshIssuesAsync()
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        if (!TryPreparePullRequest(project, out var owner, out var repo, out var token, out var error))
        {
            await ShowCollaborationMessageAsync("还差一点", error!);
            return;
        }

        SetCollaborationBusy(true);
        CollaborationIssueStatus.Text = "正在读取 Issue…";
        try
        {
            var list = await Task.Run(() => _issueProvider.ListOpenAsync(
                owner,
                repo,
                token,
                CancellationToken.None));
            _issueService.UpdateChapterCache(project.Path, list);
            BuildIssueRows(list, owner, repo, token);
            CollaborationIssueStatus.Text = list.Count == 0
                ? "没有未关闭的 Issue。"
                : $"共 {list.Count} 条未关闭 Issue。";
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "读取 Issue 列表失败。", exception);
            CollaborationIssueStatus.Text = "读取失败：" + exception.Message;
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private void BuildIssueRows(
        IReadOnlyList<IssueSummary> list,
        string owner,
        string repo,
        string token)
    {
        CollaborationIssueList.Children.Clear();
        if (list.Count == 0)
        {
            CollaborationIssueList.Children.Add(new TextBlock
            {
                Text = "没有未关闭的 Issue。",
                Opacity = 0.65
            });
            return;
        }

        foreach (var issue in list)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(2, 2, 2, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var number = new TextBlock
            {
                Text = $"#{issue.Number}",
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center
            };

            var title = new TextBlock
            {
                Text = issue.Title,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(title, issue.Title);

            var chapter = new TextBlock
            {
                Text = string.IsNullOrEmpty(issue.ChapterCode) ? "—" : issue.ChapterCode,
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            var meta = new TextBlock
            {
                Text = issue.CreatedAt is null
                    ? issue.Author
                    : $"{issue.Author} · {issue.CreatedAt.Value.ToLocalTime():MM-dd HH:mm}",
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };

            var open = new Button
            {
                Content = "打开",
                MinWidth = 0,
                Padding = new Thickness(8, 2, 8, 2)
            };
            open.Click += (_, _) => OpenPullRequestInBrowser(issue.WebUrl);
            buttons.Children.Add(open);

            var comment = new Button
            {
                Content = "评论",
                MinWidth = 0,
                Padding = new Thickness(8, 2, 8, 2)
            };
            comment.Click += async (_, _) => await CommentIssueAsync(issue, owner, repo, token);
            buttons.Children.Add(comment);

            row.Children.Add(number);
            Grid.SetColumn(title, 1);
            row.Children.Add(title);
            Grid.SetColumn(chapter, 2);
            row.Children.Add(chapter);
            Grid.SetColumn(meta, 3);
            row.Children.Add(meta);
            Grid.SetColumn(buttons, 4);
            row.Children.Add(buttons);
            CollaborationIssueList.Children.Add(row);
        }
    }

    private async Task CommentIssueAsync(
        IssueSummary issue,
        string owner,
        string repo,
        string token)
    {
        if (_collaborationBusy)
        {
            return;
        }

        var text = await _dialogService.PromptTextAsync(new TextInputDialogRequest(
            "评论 Issue",
            $"给 #{issue.Number}「{issue.Title}」写评论",
            InitialText: string.Empty,
            PlaceholderText: "评论内容",
            PrimaryButtonText: "发送",
            CloseButtonText: "取消",
            Width: 460));
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        SetCollaborationBusy(true);
        try
        {
            await Task.Run(() => _issueProvider.CommentAsync(
                owner,
                repo,
                token,
                issue.Number,
                text,
                CancellationToken.None));
            AppendLog(LogKind.User, $"已评论 Issue #{issue.Number}。");
            CollaborationIssueStatus.Text = $"已评论 #{issue.Number}。";
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, $"评论 Issue #{issue.Number} 失败。", exception);
            await ShowCollaborationMessageAsync("评论失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private async void CollaborationCreateIssueButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var title = CollaborationIssueTitleBox.Text.Trim();
        if (title.Length == 0)
        {
            await ShowCollaborationMessageAsync("先写标题", "Issue 至少要有一个标题。");
            return;
        }

        if (!TryPreparePullRequest(project, out var owner, out var repo, out var token, out var error))
        {
            await ShowCollaborationMessageAsync("还差一点", error!);
            return;
        }

        var chapterCode = CollaborationIssueChapterBox.Text.Trim();
        var body = IssueChapterMarker.Append(CollaborationIssueBodyBox.Text.Trim(), chapterCode);

        SetCollaborationBusy(true);
        IssueCreateResult? created = null;
        try
        {
            created = await Task.Run(() => _issueProvider.CreateAsync(
                owner,
                repo,
                token,
                title,
                body,
                CancellationToken.None));
        }
        catch (Exception exception)
        {
            if (IsOffline(exception))
            {
                _issueService.SaveDraft(project.Path, new IssueDraft
                {
                    Title = title,
                    Body = body,
                    ChapterCode = chapterCode,
                    CreatedAt = DateTimeOffset.Now
                });
                CollaborationIssueStatus.Text = "网络不通：已存成草稿，联网后点「重试草稿」。";
                AppendLog(LogKind.Warning, "创建 Issue 失败，已存成草稿。", exception);
            }
            else
            {
                AppendLog(LogKind.Error, "创建 Issue 失败。", exception);
                await ShowCollaborationMessageAsync("创建 Issue 失败", exception.Message);
            }
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (created is not null)
        {
            CollaborationIssueTitleBox.Text = string.Empty;
            CollaborationIssueBodyBox.Text = string.Empty;
            AppendLog(LogKind.User, $"已创建 Issue #{created.Number}：{title}");
            await RefreshIssuesAsync();
        }
    }

    private async void CollaborationRetryIssueDraftButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var drafts = _issueService.ReadDrafts(project.Path);
        if (drafts.Count == 0)
        {
            CollaborationIssueStatus.Text = "没有草稿。";
            return;
        }

        if (!TryPreparePullRequest(project, out var owner, out var repo, out var token, out var error))
        {
            await ShowCollaborationMessageAsync("还差一点", error!);
            return;
        }

        SetCollaborationBusy(true);
        var sent = 0;
        string? lastError = null;
        foreach (var draft in drafts.ToList())
        {
            try
            {
                await Task.Run(() => _issueProvider.CreateAsync(
                    owner,
                    repo,
                    token,
                    draft.Title,
                    draft.Body,
                    CancellationToken.None));
                _issueService.RemoveDraft(project.Path, draft);
                sent++;
            }
            catch (Exception exception)
            {
                lastError = exception.Message;
                break;
            }
        }

        SetCollaborationBusy(false);
        CollaborationIssueStatus.Text = sent > 0
            ? $"已补发 {sent} 条草稿。" + (lastError is null ? string.Empty : $" 还有失败：{lastError}")
            : "草稿还没发出去：" + lastError;
        if (sent > 0)
        {
            await RefreshIssuesAsync();
        }
    }

    private static bool IsOffline(Exception exception)
    {
        return exception is HttpRequestException or TaskCanceledException
            || exception.InnerException is HttpRequestException;
    }

    /// <summary>章节卡尾行：有未关闭 Issue 就追加一项，没有就原样返回。</summary>
    private string BuildChapterCardStatusLine(ChapterInfo chapter, string text)
    {
        if (_currentProject is not { } project)
        {
            return text;
        }

        var badge = _issueService.GetChapterBadgeText(project.Path, chapter.Code);
        return string.IsNullOrEmpty(badge) ? text : $"{text} · {badge}";
    }

    // ============================== P7/P8：章节认领 ==============================

    /// <summary>有服务器走 HTTP、没服务器读写 claims.json；界面只认 IClaimService。</summary>
    private IClaimService GetClaimService(ProjectInfo project)
    {
        var settings = _serverSettingsService.Read(project.Path);
        return settings.IsConfigured
            ? new HttpClaimService(settings.Url, ResolveServerToken(settings.Url))
            : new FileClaimService();
    }

    private async Task UpdateClaimsUiAsync(ProjectInfo project)
    {
        IReadOnlyList<ChapterClaimEntry> claims;
        try
        {
            claims = await GetClaimService(project).ReadActiveAsync(
                project.Path,
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            CollaborationClaimStatus.Text = "读取认领失败：" + exception.Message;
            return;
        }

        CollaborationClaimList.Children.Clear();
        if (claims.Count == 0)
        {
            CollaborationClaimList.Children.Add(new TextBlock
            {
                Text = "还没有人认领章节。",
                Opacity = 0.65
            });
        }
        else
        {
            foreach (var claim in claims)
            {
                var text = $"{claim.ChapterCode} · {claim.Member} · {claim.StartedAt.ToLocalTime():MM-dd HH:mm}";
                if (!string.IsNullOrWhiteSpace(claim.Note))
                {
                    text += $" · {claim.Note}";
                }

                CollaborationClaimList.Children.Add(new TextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.85
                });
            }
        }

        CollaborationClaimStatus.Text = claims.Count == 0
            ? "没有生效中的认领。"
            : $"共 {claims.Count} 条生效中的认领。";
    }

    private async void CollaborationRefreshClaimButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentProject is { } project)
        {
            await UpdateClaimsUiAsync(project);
        }
    }

    private async void CollaborationClaimButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var chapter = CollaborationClaimChapterBox.Text.Trim();
        var member = CollaborationNameBox.Text.Trim();
        if (chapter.Length == 0 || member.Length == 0)
        {
            await ShowCollaborationMessageAsync("还差一点", "章节代号和提交身份里的名字都要有。");
            return;
        }

        var note = CollaborationClaimNoteBox.Text.Trim();
        var claimService = GetClaimService(project);
        SetCollaborationBusy(true);
        ChapterClaimResult? result = null;
        try
        {
            result = await claimService.ClaimAsync(
                project.Path,
                chapter,
                member,
                note,
                force: false,
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "认领章节失败。", exception);
            await ShowCollaborationMessageAsync("认领失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (result is { Claimed: false, Existing: { } existing })
        {
            var takeOver = await _dialogService.ConfirmAsync(new DialogRequest(
                "这一章有人认领了",
                $"{existing.Member} 从 {existing.StartedAt.ToLocalTime():MM-dd HH:mm} 起在改 {existing.ChapterCode}。"
                    + "要强制接管吗？",
                "接管",
                "取消"));
            if (!takeOver)
            {
                return;
            }

            try
            {
                result = await claimService.ClaimAsync(
                    project.Path,
                    chapter,
                    member,
                    note,
                    force: true,
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                AppendLog(LogKind.Error, "接管章节失败。", exception);
                await ShowCollaborationMessageAsync("接管失败", exception.Message);
                return;
            }
        }

        if (result?.Claimed == true)
        {
            AppendLog(LogKind.User, $"已认领章节 {chapter}。");
            await UpdateClaimsUiAsync(project);
        }
    }

    private async void CollaborationReleaseClaimButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var chapter = CollaborationClaimChapterBox.Text.Trim();
        var member = CollaborationNameBox.Text.Trim();
        if (chapter.Length == 0 || member.Length == 0)
        {
            await ShowCollaborationMessageAsync("还差一点", "章节代号和名字都要有。");
            return;
        }

        var released = false;
        try
        {
            released = await GetClaimService(project).ReleaseAsync(
                project.Path,
                chapter,
                member,
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "释放认领失败。", exception);
            await ShowCollaborationMessageAsync("释放失败", exception.Message);
            return;
        }

        if (released)
        {
            AppendLog(LogKind.User, $"已释放章节 {chapter} 的认领。");
            await UpdateClaimsUiAsync(project);
        }
        else
        {
            await ShowCollaborationMessageAsync("没有你的认领", "这一章没有用当前名字认领过。");
        }
    }

    // ============================== P7：冲突 ==============================

    private void UpdateConflictsUi(ProjectInfo project)
    {
        IReadOnlyList<GitConflictEntry> conflicts;
        try
        {
            conflicts = GitService.GetConflicts(project.Path);
        }
        catch (Exception exception)
        {
            CollaborationConflictStatus.Text = "读取冲突失败：" + exception.Message;
            return;
        }

        CollaborationConflictList.Children.Clear();
        if (conflicts.Count == 0)
        {
            CollaborationConflictStatus.Text = "没有冲突。";
            CollaborationConflictList.Children.Add(new TextBlock
            {
                Text = "当前没有未解决的冲突。",
                Opacity = 0.65
            });
            return;
        }

        CollaborationConflictStatus.Text = $"有 {conflicts.Count} 个文件冲突，逐个选一边或语义合并。";
        foreach (var conflict in conflicts)
        {
            CollaborationConflictList.Children.Add(BuildConflictRow(project, conflict));
        }
    }

    private Grid BuildConflictRow(ProjectInfo project, GitConflictEntry conflict)
    {
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(2, 2, 2, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var path = new TextBlock
        {
            Text = conflict.Path,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(path, conflict.Path);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (conflict.OursText is not null)
        {
            var ours = new Button
            {
                Content = "用我的",
                MinWidth = 0,
                Padding = new Thickness(8, 2, 8, 2)
            };
            ours.Click += async (_, _) => await ResolveConflictAsync(project, conflict, useOurs: true);
            buttons.Children.Add(ours);
        }

        if (conflict.TheirsText is not null)
        {
            var theirs = new Button
            {
                Content = "用对方的",
                MinWidth = 0,
                Padding = new Thickness(8, 2, 8, 2)
            };
            theirs.Click += async (_, _) => await ResolveConflictAsync(project, conflict, useOurs: false);
            buttons.Children.Add(theirs);
        }

        if (conflict.IsStoryDocument)
        {
            var merge = new Button
            {
                Content = "语义合并",
                MinWidth = 0,
                Padding = new Thickness(8, 2, 8, 2)
            };
            merge.Click += async (_, _) => await ResolveStoryConflictAsync(project, conflict);
            buttons.Children.Add(merge);
        }

        row.Children.Add(path);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        return row;
    }

    private async Task ResolveConflictAsync(
        ProjectInfo project,
        GitConflictEntry conflict,
        bool useOurs)
    {
        if (_collaborationBusy)
        {
            return;
        }

        SetCollaborationBusy(true);
        try
        {
            await Task.Run(() => GitService.ResolveConflictWithSide(
                project.Path,
                conflict.Path,
                useOurs));
            AppendLog(LogKind.User, $"冲突已解决（{(useOurs ? "我的" : "对方的")}）：{conflict.Path}");
            UpdateConflictsUi(project);
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "解决冲突失败。", exception);
            await ShowCollaborationMessageAsync("解决冲突失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private async Task ResolveStoryConflictAsync(ProjectInfo project, GitConflictEntry conflict)
    {
        if (_collaborationBusy)
        {
            return;
        }

        SetCollaborationBusy(true);
        try
        {
            var outcome = await Task.Run(() => GitService.ResolveStoryDocumentConflict(
                project.Path,
                conflict));
            if (outcome.Success)
            {
                AppendLog(LogKind.User, $"语义合并完成：{conflict.Path}");
                UpdateConflictsUi(project);
                await ShowCollaborationMessageAsync(
                    "语义合并完成",
                    $"已自动合并 {outcome.AppliedChanges} 处对方改动，没有真冲突。\n"
                        + "记得再提交一次完成合并。");
                return;
            }

            var message = outcome.Conflicts.Count == 0
                ? string.Join(Environment.NewLine, outcome.Conflicts)
                : string.Join(
                    Environment.NewLine,
                    outcome.Conflicts.Take(20))
                    + (outcome.Conflicts.Count > 20
                        ? $"{Environment.NewLine}…还有 {outcome.Conflicts.Count - 20} 处"
                        : string.Empty);
            await ShowCollaborationMessageAsync(
                "合并不了，需要人选",
                "这些地方两边改的是同一格，自动合并会丢改动：\n\n" + message);
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "语义合并失败。", exception);
            await ShowCollaborationMessageAsync("语义合并失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private void CollaborationRefreshConflictButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentProject is { } project)
        {
            UpdateConflictsUi(project);
        }
    }

    // ============================== P8：服务器（可选） ==============================

    private void LoadServerSettings(ProjectInfo project)
    {
        if (string.Equals(
                _serverLoadedForPath,
                project.Path,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var settings = _serverSettingsService.Read(project.Path);
        CollaborationServerUrlBox.Text = settings.Url;
        CollaborationServerTokenBox.Password = string.Empty;
        CollaborationServerStatus.Text = settings.IsConfigured
            ? $"已配置：{settings.Url}"
            : "没有配置服务器；素材仍走增量包。";
        CollaborationMirrorUrlBox.Text = settings.MirrorUrl;
        CollaborationMirrorAccountBox.Text = settings.MirrorAccount;
        CollaborationMirrorTokenBox.Password = string.Empty;
        CollaborationMirrorStatus.Text = string.IsNullOrWhiteSpace(settings.MirrorUrl)
            ? "没有配置 GitHub 镜像。"
            : $"镜像：{settings.MirrorUrl}";
        CollaborationGitHubClientIdBox.Text = _appSettings.GitHubOAuthClientId ?? string.Empty;
        _serverLoadedForPath = project.Path;
    }

    private string? ResolveServerToken(string url)
    {
        var typed = CollaborationServerTokenBox.Password;
        if (!string.IsNullOrWhiteSpace(typed))
        {
            return typed;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return _gitCredentialStore.TryRead("server", uri.Host);
    }

    private void PersistServerToken(string url)
    {
        var typed = CollaborationServerTokenBox.Password;
        if (string.IsNullOrWhiteSpace(typed) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }

        _gitCredentialStore.Save("server", uri.Host, typed);
        CollaborationServerTokenBox.Password = string.Empty;
    }

    private async void CollaborationSaveServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentProject is not { } project)
        {
            return;
        }

        try
        {
            var settings = _serverSettingsService.Read(project.Path);
            settings.Url = CollaborationServerUrlBox.Text;
            _serverSettingsService.Save(project.Path, settings);
            PersistServerToken(settings.Url);
            CollaborationServerStatus.Text = settings.Url.Length == 0
                ? "已清空服务器地址。"
                : $"已保存：{settings.Url}";
            AppendLog(LogKind.User, "已保存服务器设置。");
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "保存服务器设置失败。", exception);
            await ShowCollaborationMessageAsync("保存失败", exception.Message);
        }
    }

    private async void CollaborationTestServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy)
        {
            return;
        }

        var url = CollaborationServerUrlBox.Text.Trim();
        if (url.Length == 0)
        {
            await ShowCollaborationMessageAsync("还差地址", "先填服务器地址。");
            return;
        }

        SetCollaborationBusy(true);
        try
        {
            var transport = new HttpAssetTransport(url, ResolveServerToken(url));
            // 用一个肯定不存在的对象探一下：404 = 通了；其它错误会把状态码抛出来。
            var exists = await Task.Run(() => transport.ExistsAsync(
                new string('0', 64),
                CancellationToken.None));
            CollaborationServerStatus.Text = exists
                ? "服务器可达（零对象返回存在，检查一下服务端实现）。"
                : "服务器可达（404 视为正常）。";
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "测试服务器失败。", exception);
            CollaborationServerStatus.Text = "连接失败：" + exception.Message;
            await ShowCollaborationMessageAsync("连接失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private async void CollaborationUploadMissingButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var url = CollaborationServerUrlBox.Text.Trim();
        if (url.Length == 0)
        {
            await ShowCollaborationMessageAsync("还差地址", "先保存服务器地址。");
            return;
        }

        var manifest = _assetManifestService.ReadManifest(project.Path);
        if (manifest.Entries.Count == 0)
        {
            await ShowCollaborationMessageAsync("还没有清单", "先在「素材清单」里扫描一次。");
            return;
        }

        SetCollaborationBusy(true);
        var uploaded = 0;
        var skipped = 0;
        var missingLocal = 0;
        try
        {
            var transport = new HttpAssetTransport(url, ResolveServerToken(url));
            IProgress<string> progress = new Progress<string>(message => CollaborationServerStatus.Text = message);
            await Task.Run(async () =>
            {
                foreach (var (path, entry) in manifest.Entries)
                {
                    if (entry.Sha256.Length != 64)
                    {
                        continue;
                    }

                    if (await transport.ExistsAsync(entry.Sha256, CancellationToken.None))
                    {
                        skipped++;
                        continue;
                    }

                    var fullPath = Path.Combine(
                        project.Path,
                        path.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(fullPath))
                    {
                        missingLocal++;
                        continue;
                    }

                    progress.Report($"上传 {path}…");
                    await transport.UploadAsync(fullPath, entry.Sha256, CancellationToken.None);
                    uploaded++;
                }
            });

            CollaborationServerStatus.Text =
                $"上传完成：新传 {uploaded}、服务器已有 {skipped}、本地缺 {missingLocal}。";
            AppendLog(LogKind.User, $"服务器上传完成：{uploaded} 个。");
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "上传缺失素材失败。", exception);
            CollaborationServerStatus.Text = "上传失败：" + exception.Message;
            await ShowCollaborationMessageAsync("上传失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private async void CollaborationDownloadMissingButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var url = CollaborationServerUrlBox.Text.Trim();
        if (url.Length == 0)
        {
            await ShowCollaborationMessageAsync("还差地址", "先保存服务器地址。");
            return;
        }

        SetCollaborationBusy(true);
        var downloaded = 0;
        try
        {
            var transport = new HttpAssetTransport(url, ResolveServerToken(url));
            var manifest = _assetManifestService.ReadManifest(project.Path);
            var comparison = await Task.Run(() => _assetManifestService.Compare(project.Path));
            IProgress<string> progress = new Progress<string>(message => CollaborationServerStatus.Text = message);

            await Task.Run(async () =>
            {
                foreach (var path in comparison.MissingPaths)
                {
                    if (!manifest.Entries.TryGetValue(path, out var entry)
                        || entry.Sha256.Length != 64)
                    {
                        continue;
                    }

                    var target = Path.Combine(
                        project.Path,
                        path.Replace('/', Path.DirectorySeparatorChar));
                    progress.Report($"下载 {path}…");
                    await transport.DownloadAsync(entry.Sha256, target, CancellationToken.None);
                    downloaded++;
                }
            });

            CollaborationServerStatus.Text = downloaded == 0
                ? "没有缺失的素材。"
                : $"下载完成：{downloaded} 个文件。";
            AppendLog(LogKind.User, $"服务器下载完成：{downloaded} 个。");
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "下载缺失素材失败。", exception);
            CollaborationServerStatus.Text = "下载失败：" + exception.Message;
            await ShowCollaborationMessageAsync("下载失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private async void CollaborationCloneButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var url = CollaborationCloneUrlBox.Text.Trim();
        var account = CollaborationCloneAccountBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            await ShowCollaborationMessageAsync("地址不对", "远端地址要是 https 开头。");
            return;
        }

        if (account.Length == 0)
        {
            await ShowCollaborationMessageAsync("还差账号", "填一下远端账号。");
            return;
        }

        var token = CollaborationCloneTokenBox.Password;
        if (string.IsNullOrWhiteSpace(token))
        {
            token = _gitCredentialStore.TryRead(
                GitCredentialStore.DetectPlatform(url),
                account);
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            await ShowCollaborationMessageAsync("还差令牌", "填一下私人令牌。");
            return;
        }

        SetCollaborationBusy(true);
        var cloned = false;
        var transfer = new Progress<string>(message => CollaborationCloneStatus.Text = message);
        try
        {
            await Task.Run(() => GitService.CloneToProject(
                url,
                project.Path,
                account,
                token,
                transfer));
            cloned = true;
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "从远端克隆失败。", exception);
            CollaborationCloneStatus.Text = "克隆失败：" + exception.Message;
            await ShowCollaborationMessageAsync("克隆失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (cloned)
        {
            CollaborationCloneStatus.Text = "已克隆到当前项目。";
            AppendLog(LogKind.User, $"已从远端克隆：{url}");
            await RefreshCollaborationPageAsync();
        }
    }

    private async void CollaborationGitHubLoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy)
        {
            return;
        }

        var clientId = CollaborationGitHubClientIdBox.Text.Trim();
        if (clientId.Length == 0)
        {
            await ShowCollaborationMessageAsync(
                "还差 client_id",
                "去 GitHub → Settings → Developer settings → OAuth Apps 建一个应用，"
                    + "勾上 Device Flow，把 client_id 填进来（不是 secret）。");
            return;
        }

        _appSettings.GitHubOAuthClientId = clientId;
        SaveAppSettings();

        SetCollaborationBusy(true);
        try
        {
            var deviceCode = await _gitHubDeviceFlowService.StartAsync(
                clientId,
                CancellationToken.None);

            try
            {
                var package = new DataPackage();
                package.SetText(deviceCode.UserCode);
                Clipboard.SetContent(package);
            }
            catch (Exception)
            {
                // 剪贴板被占用不影响登录，用户还能手抄。
            }

            try
            {
                Process.Start(new ProcessStartInfo(deviceCode.VerificationUri)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception)
            {
                // 打不开浏览器就只看提示。
            }

            CollaborationGitHubLoginStatus.Text =
                $"在浏览器输入 {deviceCode.UserCode}（已复制），等待授权…";
            var progress = new Progress<string>(message =>
                CollaborationGitHubLoginStatus.Text = message);
            var login = await _gitHubDeviceFlowService.PollAsync(
                clientId,
                deviceCode,
                progress,
                CancellationToken.None);

            _gitCredentialStore.Save("github", login.Login, login.Token);
            CollaborationMirrorAccountBox.Text = login.Login;
            CollaborationGitHubLoginStatus.Text = $"已登录：{login.Login}（令牌已保存）。";
            AppendLog(LogKind.User, $"GitHub 登录成功：{login.Login}");
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "GitHub 登录失败。", exception);
            CollaborationGitHubLoginStatus.Text = "登录失败：" + exception.Message;
            await ShowCollaborationMessageAsync("登录失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }
    }

    private string? ResolveMirrorToken(string account)
    {
        var typed = CollaborationMirrorTokenBox.Password;
        if (!string.IsNullOrWhiteSpace(typed))
        {
            return typed;
        }

        return account.Length == 0 ? null : _gitCredentialStore.TryRead("github", account);
    }

    private async void CollaborationSyncMirrorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        var giteeLogin = CollaborationAccountBox.Text.Trim();
        if (!_teamRoleService.IsAdmin(project.Path, giteeLogin))
        {
            await ShowCollaborationMessageAsync(
                "没有权限",
                "只有 .team/roles.json 里标成 admin（或「主策」）的账号能同步 GitHub。\n"
                    + "把当前 Gitee 账号加进那份文件再试。");
            return;
        }

        var url = CollaborationMirrorUrlBox.Text.Trim();
        var account = CollaborationMirrorAccountBox.Text.Trim();
        if (url.Length == 0 || account.Length == 0)
        {
            await ShowCollaborationMessageAsync("还差一点", "镜像地址和 GitHub 账号都要填。");
            return;
        }

        var token = ResolveMirrorToken(account);
        if (token is null)
        {
            await ShowCollaborationMessageAsync("还差令牌", "填一下 GitHub 私人令牌。");
            return;
        }

        var settings = _serverSettingsService.Read(project.Path);
        settings.MirrorUrl = url;
        settings.MirrorAccount = account;
        _serverSettingsService.Save(project.Path, settings);
        var typedToken = CollaborationMirrorTokenBox.Password;
        if (!string.IsNullOrWhiteSpace(typedToken))
        {
            _gitCredentialStore.Save("github", account, typedToken);
            CollaborationMirrorTokenBox.Password = string.Empty;
        }

        SetCollaborationBusy(true);
        GitPushResult? result = null;
        try
        {
            result = await Task.Run(() =>
            {
                GitService.SetRemoteUrl(project.Path, url, "github", setUpstream: false);
                return GitService.PushToRemote(project.Path, "github", account, token);
            });
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "同步 GitHub 镜像失败。", exception);
            CollaborationMirrorStatus.Text = "同步失败：" + exception.Message;
            await ShowCollaborationMessageAsync("同步失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (result is not null)
        {
            CollaborationMirrorStatus.Text = result.Summary;
            AppendLog(LogKind.User, result.Summary);
        }
    }

    private async void CollaborationScanManifestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_collaborationBusy || _currentProject is not { } project)
        {
            return;
        }

        SetCollaborationBusy(true);
        CollaborationBusyText.Text = "扫描素材…（首次会慢）";
        AssetManifestScanResult? result = null;
        try
        {
            result = await Task.Run(() => _assetManifestService.ScanAndWrite(project.Path));
        }
        catch (Exception exception)
        {
            AppendLog(LogKind.Error, "扫描素材清单失败。", exception);
            await ShowCollaborationMessageAsync("扫描失败", exception.Message);
        }
        finally
        {
            SetCollaborationBusy(false);
        }

        if (result is not null)
        {
            UpdateCollaborationManifestSummary(project);
            AppendLog(
                LogKind.User,
                $"素材清单：共 {result.Total} 条，新增 {result.Added}、更新 {result.Updated}、移除 {result.Removed}。");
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
        CollaborationBusyText.Text = busy ? "处理中…" : string.Empty;
        CollaborationCommitButton.IsEnabled = !busy;
        CollaborationInitializeButton.IsEnabled = !busy;
        CollaborationConnectButton.IsEnabled = !busy;
        CollaborationTestButton.IsEnabled = !busy;
        CollaborationPullButton.IsEnabled = !busy;
        CollaborationPushButton.IsEnabled = !busy;
        CollaborationScanManifestButton.IsEnabled = !busy;
        CollaborationRefreshPullRequestButton.IsEnabled = !busy;
        CollaborationCreatePullRequestButton.IsEnabled = !busy;
        CollaborationCreateBranchButton.IsEnabled = !busy;
        CollaborationRefreshIssueButton.IsEnabled = !busy;
        CollaborationCreateIssueButton.IsEnabled = !busy;
        CollaborationRetryIssueDraftButton.IsEnabled = !busy;
        CollaborationRefreshClaimButton.IsEnabled = !busy;
        CollaborationClaimButton.IsEnabled = !busy;
        CollaborationReleaseClaimButton.IsEnabled = !busy;
        CollaborationRefreshConflictButton.IsEnabled = !busy;
        CollaborationSaveServerButton.IsEnabled = !busy;
        CollaborationTestServerButton.IsEnabled = !busy;
        CollaborationUploadMissingButton.IsEnabled = !busy;
        CollaborationDownloadMissingButton.IsEnabled = !busy;
        CollaborationSyncMirrorButton.IsEnabled = !busy;
        CollaborationCloneButton.IsEnabled = !busy;
        CollaborationGitHubLoginButton.IsEnabled = !busy;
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
