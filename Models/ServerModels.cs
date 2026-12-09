namespace GalExcleTools;

/// <summary>
/// 可选的协作服务器设置（P8）。
///
/// 【为什么放 Tools/.server.json】这是「这台机器连哪个服务器」的配置，
/// 不是项目内容：换机器各自配，所以文件进 .gitignore。
/// 令牌不进这个文件，走 Windows 凭据管理器（platform = "server"）。
/// </summary>
internal sealed class ServerSettings
{
    public string Url { get; set; } = string.Empty;

    /// <summary>GitHub 镜像地址（管理员手动同步用）。</summary>
    public string MirrorUrl { get; set; } = string.Empty;

    /// <summary>GitHub 账号（令牌按这个账号存在凭据管理器里，platform = github）。</summary>
    public string MirrorAccount { get; set; } = string.Empty;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Url);
}
