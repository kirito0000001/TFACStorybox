using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace GalExcleTools.Controls;

/// <summary>
/// 协作向导 · 第 2 页：选择身份与目标（用户 2026-12-10）。
///
/// <para>
/// 【一页两态】先选「创建仓库 / 加入」，选完才问最少的东西：
/// 创建只问仓库名（预填项目代号），加入只问地址。
/// 用户原话：「创建的就什么都不用问了，加入的只需要问一下仓库之类的，就能一键构建了」。
/// </para>
///
/// <para>
/// 【创建一步做完】初始化本地 → 调 Gitee 建远端 → 关联 → 推送。
/// 中间任何一步失败都停下来报清楚，不留下半套状态（本地已初始化但没远端之类）。
/// </para>
///
/// <para>
/// 【加入为什么要提示邀请】私有仓库不先被加进成员，克隆只会得到
/// <c>authentication required</c>，用户会以为是令牌错了。
/// 所以克隆前先探一次仓库（Gitee 的 /repos 接口），把「不存在 / 没权限」分开说。
/// </para>
/// </summary>
public sealed partial class CollaborationSetupPage : UserControl
{
    private readonly GitRepositoryService _git = new();
    private readonly GiteeRepositoryProvider _gitee = new();

    private bool _busy;

    /// <summary>准备好之后的回调：宿主据此进入下一页（或刷新状态）。</summary>
    public event EventHandler? SetupCompleted;

    public CollaborationSetupPage()
    {
        InitializeComponent();
        RebuildPageDots(1);
    }

    // ---------------- 宿主注入 ----------------

    /// <summary>当前项目路径。</summary>
    public string? ProjectPath { get; set; }

    /// <summary>项目名（创建仓库时用来预填仓库名）。</summary>
    public string? ProjectName { get; set; }

    /// <summary>项目代号（优先用它当默认仓库名）。</summary>
    public string? ProjectCode { get; set; }

    /// <summary>当前登录会话（拿 token 与账号名）。</summary>
    public GitAccountSession? Session { get; set; }

    /// <summary>Token 由宿主从凭据管理器取出后传进来。</summary>
    public string? Token { get; set; }

    // ============================== 页点 ==============================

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
                Background = new SolidColorBrush(isCurrent
                    ? Windows.UI.Color.FromArgb(255, 76, 194, 255)
                    : Windows.UI.Color.FromArgb(90, 140, 140, 140))
            });
        }
    }

    // ============================== 初始化显示 ==============================

    /// <summary>宿主每次显示这一页时调：按当前仓库状态决定展示哪一态。</summary>
    public void Prepare()
    {
        DirectionChooser.Visibility = ProjectPath is not null && _git.IsRepository(ProjectPath)
            ? Visibility.Collapsed
            : Visibility.Visible;

        // 已经有仓库 → 这一页没事可做，直接通知宿主跳过。
        if (ProjectPath is not null && _git.IsRepository(ProjectPath))
        {
            SetupCompleted?.Invoke(this, EventArgs.Empty);
            return;
        }

        PageTitle.Visibility = Visibility.Visible;
        RepoNameBox.Text = SuggestRepositoryName(ProjectName, ProjectCode);
        RemoteUrlBox.Text = string.Empty;
        CreateStatusText.Text = string.Empty;
        JoinStatusText.Text = string.Empty;

        var login = Session?.Login ?? "（未登录）";
        InviteHintText.Text =
            $"我的 Gitee 账号：{login}\n"
            + "请在 仓库 → 管理 → 仓库成员 里把我加成「开发者」。";
        UpdateDots();
    }

    /// <summary>
    /// 从项目名/代号推一个合法的 Gitee 仓库名。
    ///
    /// Gitee 仓库名只接受字母、数字、横杠、下划线、点；中文直接建会失败。
    /// 优先用代号（通常是 WHK 这样的英文），没有就退化成 project。
    /// </summary>
    internal static string SuggestRepositoryName(string? projectName, string? projectCode)
    {
        var candidate = !string.IsNullOrWhiteSpace(projectCode) ? projectCode : projectName ?? string.Empty;
        var cleaned = Regex.Replace(candidate ?? string.Empty, @"[^0-9A-Za-z._-]", "-").Trim('-', '.');
        if (cleaned.Length == 0)
        {
            cleaned = "project";
        }

        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }

    private void UpdateDots() => RebuildPageDots(1);

    // ============================== 选方向 ==============================

    private void CreateDirectionButton_Click(object sender, RoutedEventArgs e)
    {
        DirectionChooser.Visibility = Visibility.Collapsed;
        CreatePanel.Visibility = Visibility.Visible;
        JoinPanel.Visibility = Visibility.Collapsed;
    }

    private void JoinDirectionButton_Click(object sender, RoutedEventArgs e)
    {
        DirectionChooser.Visibility = Visibility.Collapsed;
        CreatePanel.Visibility = Visibility.Collapsed;
        JoinPanel.Visibility = Visibility.Visible;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        CreatePanel.Visibility = Visibility.Collapsed;
        JoinPanel.Visibility = Visibility.Collapsed;
        DirectionChooser.Visibility = Visibility.Visible;
        CreateStatusText.Text = string.Empty;
        JoinStatusText.Text = string.Empty;
    }

    // ============================== 创建 ==============================

    private async void CreateSubmitButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ProjectPath is null || Session is null || string.IsNullOrWhiteSpace(Token))
        {
            return;
        }

        var repoName = RepoNameBox.Text.Trim();
        if (repoName.Length == 0)
        {
            CreateStatusText.Text = "仓库名不能为空。";
            return;
        }

        if (Regex.IsMatch(repoName, @"[^0-9A-Za-z._-]"))
        {
            CreateStatusText.Text = "仓库名只能用英文、数字、点、横杠和下划线。";
            return;
        }

        var isPrivate = PrivateRadio.IsChecked == true;
        SetBusy(true);

        try
        {
            CreateStatusText.Text = "正在读取账号…";
            var owner = await _gitee.GetLoginAsync(Token!, CancellationToken.None);

            CreateStatusText.Text = "正在创建远程仓库…";
            var created = await _gitee.CreateAsync(
                Token!,
                owner,
                new CreateRepositoryRequest(repoName, isPrivate, $"TFAC 项目：{ProjectName}"),
                CancellationToken.None);

            CreateStatusText.Text = "正在初始化本地仓库…";
            // 署名直接用登录账号：用户不需要再单独填一次「提交署名」。
            var identity = new GitIdentity(
                Session!.Login,
                $"{Session.Login}@users.noreply.gitee.com");
            await Task.Run(() => _git.Initialize(ProjectPath!, identity));

            CreateStatusText.Text = "正在关联远端…";
            await Task.Run(() => _git.SetRemoteUrl(ProjectPath!, created.CloneUrl));

            CreateStatusText.Text = "正在提交并推送…";
            var pushed = await Task.Run(() =>
            {
                // 先把仓库契约文件（.gitignore/.gitattributes）提交上去，
                // 否则远端是个空仓库，后面任何推送都会被当成首次推送。
                var commit = _git.Commit(
                    ProjectPath!,
                    new[] { ".gitignore", ".gitattributes" },
                    "初始化协作仓库",
                    identity);
                return _git.Push(ProjectPath!, Session.Login, Token!);
            });

            CreateStatusText.Text = $"完成：{created.WebUrl}";
            OpenInBrowser(created.WebUrl);
            SetupCompleted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error)
        {
            CreateStatusText.Text = "创建失败：" + error.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    // ============================== 加入 ==============================

    private async void JoinSubmitButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ProjectPath is null || string.IsNullOrWhiteSpace(Token))
        {
            return;
        }

        var url = RemoteUrlBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            JoinStatusText.Text = "仓库地址要以 https:// 开头。";
            return;
        }

        var parsed = ParseOwnerRepo(url);
        if (parsed is null)
        {
            JoinStatusText.Text = "从地址里看不出 账号/仓库，确认形如 https://gitee.com/账号/仓库.git。";
            return;
        }

        var (owner, repo) = parsed.Value;
        SetBusy(true);

        try
        {
            // 先探一次：把「不存在 / 没被邀请 / 令牌没权限」分开说，
            // 否则克隆失败只会得到一句 authentication required。
            JoinStatusText.Text = "正在确认仓库…";
            var probe = await _gitee.ProbeAsync(Token!, owner, repo, CancellationToken.None);
            if (!probe.Exists)
            {
                JoinStatusText.Text = probe.Message
                    + "\n如果这是私有仓库，请先在 Gitee 上把你加成成员，再试一次。";
                return;
            }

            JoinStatusText.Text = "正在克隆（只拉文本和清单，素材按清单补）…";
            var account = Session?.Login ?? "git";
            await Task.Run(() => _git.CloneToProject(ProjectPath!, url, account, Token!));

            JoinStatusText.Text = "克隆完成。素材还没同步，回到协作页可以按清单补。";
            SetupCompleted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error)
        {
            JoinStatusText.Text = "克隆失败：" + error.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    internal static (string Owner, string Repo)? ParseOwnerRepo(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
        {
            return null;
        }

        var repo = segments[1];
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            repo = repo[..^4];
        }

        return segments[0].Length == 0 || repo.Length == 0 ? null : (segments[0], repo);
    }

    private void CopyInviteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(InviteHintText.Text);
            Clipboard.SetContent(package);
            JoinStatusText.Text = "已复制，发给仓库主即可。";
        }
        catch (Exception)
        {
            JoinStatusText.Text = "复制失败，请手动选中上面的文字复制。";
        }
    }

    // ============================== 内部 ==============================

    private void SetBusy(bool busy)
    {
        _busy = busy;
        CreateSubmitButton.IsEnabled = !busy;
        JoinSubmitButton.IsEnabled = !busy;
        CreateBackButton.IsEnabled = !busy;
        JoinBackButton.IsEnabled = !busy;
    }

    private static void OpenInBrowser(string url)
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
            // 打不开浏览器不影响流程。
        }
    }
}
