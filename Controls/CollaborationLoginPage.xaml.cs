using System;
using System.Diagnostics;
using System.Threading;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 协作向导 · 登录页（用户 2026-12-10）。
///
/// <para>
/// 【职责】只做一件事：让用户从三个平台里选一个，登录，然后告诉外面「登上了」。
/// 后续步骤（仓库、远端）由宿主决定，这个页面不关心。
/// </para>
///
/// <para>
/// 【为什么独立成控件】用户要求一页一个文件——登录这块以后自建服务器可能单独复用，
/// 而且放在 MainWindow.xaml 里改一次就牵动整张主窗。
/// </para>
///
/// <para>
/// 【登录路径】Gitee 与 GitHub 都走「打开官方令牌页 → 生成后粘贴回来」的私人令牌登录；
/// 不再依赖 GitHub OAuth App client_id，也不内置任何应用凭据。登录成功后统一汇到
/// <see cref="CompleteLogin"/>。
/// </para>
/// </summary>
public sealed partial class CollaborationLoginPage : UserControl
{
    private readonly GitAccountService _accountService = new();

    private GitPlatform _selectedPlatform = GitPlatform.Gitee;
    private bool _busy;

    /// <summary>
    /// 登录成功：宿主据此进入下一步。参数是平台信息与账号名。
    ///
    /// 【为什么本来就是 public】XAML 编译器要求 UserControl 上的事件签名里
    /// 所有类型都可见；<see cref="GitAccountSession"/> 因此也是 public。
    /// </summary>
    public event EventHandler<GitAccountSession>? LoggedIn;

    /// <summary>已登录账号（宿主用来判断是否需要再显示这个页面）。</summary>
    public GitAccountSession? CurrentAccount => _accountService.GetCurrent();

    public CollaborationLoginPage()
    {
        InitializeComponent();
        RebuildPageDots(0);
    }

    // ============================== 页点 ==============================

    /// <summary>
    /// 底部页点：当前页拉长成小横条，其余是圆点。
    ///
    /// 【为什么不用「1 / 4」】用户 2026-12-10 的画稿就是圆点——
    /// 一眼看出"在第几步、还剩几步"，不用读数字。
    /// </summary>
    public void RebuildPageDots(int currentIndex, int totalPages = 4)
    {
        if (PageDots is null)
        {
            return;
        }

        PageDots.Children.Clear();
        for (var index = 0; index < totalPages; index++)
        {
            var isCurrent = index == currentIndex;
            PageDots.Children.Add(new Border
            {
                Width = isCurrent ? 22 : 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center,
                // 不取 Application.Current.Resources：夜间模式切的是元素 RequestedTheme，
                // 应用级资源拿到的是另一套画笔（App.xaml 里记过这条坑）。
                Background = new SolidColorBrush(isCurrent
                    ? Windows.UI.Color.FromArgb(255, 76, 194, 255)
                    : Windows.UI.Color.FromArgb(90, 140, 140, 140))
            });
        }
    }

    // ============================== 选平台 ==============================

    private void PlatformButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string tag })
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

        if (info.IsSelfHosted)
        {
            ShowWaiting("先填服务器地址", "自建服务器（Gitea / Forgejo）需要知道它在哪。");
            ShowPastePanel(showServerUrl: true);
            WaitingHint.Text = "填好地址和令牌后点「用这个令牌登录」。";
            return;
        }

        ShowWaiting($"正在打开 {info.DisplayName}…", "在浏览器里完成授权，回来自动继续。");
        BeginBrowserLogin(info);
    }

    private void BeginBrowserLogin(GitPlatformInfo info)
    {
        var isGitHub = info.Platform == GitPlatform.GitHub;
        ShowWaiting(
            "在浏览器里生成令牌",
            isGitHub
                ? "已打开 GitHub 令牌页。勾选 repo，生成后复制令牌粘贴回来。"
                : "已打开 Gitee 私人令牌页。生成后复制令牌，回到这里粘贴。");
        WaitingHint.Text = isGitHub
            ? "勾选 repo，生成后复制令牌。"
            : "勾选 projects、pull_requests、issues，生成后复制令牌。";
        ShowPastePanel(showServerUrl: false);
        // 先铺好粘贴界面再开浏览器：OpenInBrowser 失败时写进 StatusText 的提示才不会被清掉。
        OpenInBrowser(isGitHub
            ? "https://github.com/settings/tokens"
            : "https://gitee.com/profile/personal_access_tokens");
    }

    // ============================== 粘贴令牌 ==============================

    private void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        ShowPastePanel(_selectedPlatform == GitPlatform.SelfHosted);
        TokenBox.Focus(FocusState.Programmatic);
    }

    private void ReopenButton_Click(object sender, RoutedEventArgs e)
    {
        var info = GitPlatformCatalog.Get(_selectedPlatform);
        OpenInBrowser(info.IsSelfHosted
            ? SelfHostedUrlBox.Text.Trim()
            : info.Platform == GitPlatform.GitHub
                ? "https://github.com/settings/tokens"
                : "https://gitee.com/profile/personal_access_tokens");
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        BackToChooser();
    }

    private async void SubmitTokenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var token = TokenBox.Password;
        if (string.IsNullOrWhiteSpace(token))
        {
            StatusText.Text = "先粘贴私人令牌。";
            return;
        }

        var info = GitPlatformCatalog.Get(_selectedPlatform);
        var serverUrl = info.IsSelfHosted ? SelfHostedUrlBox.Text.Trim() : null;
        if (info.IsSelfHosted
            && (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps))
        {
            StatusText.Text = "自建服务器要先填 https 地址。";
            return;
        }

        _busy = true;
        SubmitTokenButton.IsEnabled = false;
        StatusText.Text = "正在验证令牌…";
        GitLoginCheck? check = null;
        try
        {
            check = await _accountService.VerifyAsync(_selectedPlatform, token, serverUrl, CancellationToken.None);
        }
        catch (Exception error)
        {
            StatusText.Text = "登录失败：" + error.Message;
        }
        finally
        {
            _busy = false;
            SubmitTokenButton.IsEnabled = true;
        }

        if (check is null)
        {
            return;
        }

        if (!check.Success)
        {
            StatusText.Text = check.Error ?? "登录失败。";
            return;
        }

        CompleteLogin(info, check.Login!, token, serverUrl);
    }

    // ============================== 内部 ==============================

    private void CompleteLogin(GitPlatformInfo info, string login, string token, string? serverUrl)
    {
        var session = new GitAccountSession
        {
            Platform = info.Platform,
            Login = login,
            Host = info.IsSelfHosted ? new Uri(serverUrl!).Host : info.Host,
            ServerUrl = serverUrl
        };

        _accountService.SaveAccount(session, token);
        TokenBox.Password = string.Empty;
        StatusText.Text = $"已登录：{info.DisplayName} · {login}";

        LoggedIn?.Invoke(this, session);
    }

    private void ShowWaiting(string title, string detail)
    {
        PlatformChooser.Visibility = Visibility.Collapsed;
        WaitingPanel.Visibility = Visibility.Visible;
        PastePanel.Visibility = Visibility.Collapsed;
        WaitingTitle.Text = title;
        WaitingDetail.Text = detail;
        StatusText.Text = string.Empty;
        WaitingProgress.IsIndeterminate = true;
    }

    private void ShowPastePanel(bool showServerUrl)
    {
        PlatformChooser.Visibility = Visibility.Collapsed;
        WaitingPanel.Visibility = Visibility.Visible;
        PastePanel.Visibility = Visibility.Visible;
        SelfHostedUrlBox.Visibility = showServerUrl ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackToChooser()
    {
        PlatformChooser.Visibility = Visibility.Visible;
        WaitingPanel.Visibility = Visibility.Collapsed;
        PastePanel.Visibility = Visibility.Collapsed;
        StatusText.Text = string.Empty;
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
        catch (Exception)
        {
            StatusText.Text = "打不开浏览器，请手动访问：" + url;
        }
    }

}
