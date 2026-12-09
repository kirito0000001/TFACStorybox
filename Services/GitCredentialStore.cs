using System;
using Windows.Security.Credentials;

namespace GalExcleTools.Services;

/// <summary>
/// 远端私人令牌的存放处（Windows 凭据管理器 / Credential Locker）。
///
/// 【为什么不用文件】token 一旦落明文文件，导出包、备份、同步盘都会把它带走。
/// Credential Locker 按「当前 Windows 用户」加密保存，WinUI 3 打包/非打包都能用；
/// 仓库的 .git/config 里只记账号名，绝不写 token。
///
/// 【key 怎么定】资源名固定 "GalExcleTools.Git"，用户名 = "平台:登录名"。
/// 这样同一台机器可以同时存 Gitee 和 GitHub、也可以存多个账号，互不覆盖。
/// </summary>
internal sealed class GitCredentialStore
{
    private const string ResourceName = "GalExcleTools.Git";

    private readonly PasswordVault _vault = new();

    /// <summary>读一个已保存的 token；没有或读失败都返回 null（调用方只当「没存过」）。</summary>
    public string? TryRead(string platform, string login)
    {
        if (string.IsNullOrWhiteSpace(platform) || string.IsNullOrWhiteSpace(login))
        {
            return null;
        }

        try
        {
            var credential = _vault.Retrieve(ResourceName, BuildUserName(platform, login));
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (Exception)
        {
            // PasswordVault 在「没找到」时抛的是 COM 异常，没有更细的类型可捕。
            return null;
        }
    }

    /// <summary>保存 token；同一个账号先删再写，避免「已存在」异常。</summary>
    public void Save(string platform, string login, string token)
    {
        if (string.IsNullOrWhiteSpace(platform)
            || string.IsNullOrWhiteSpace(login)
            || string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        Remove(platform, login);
        _vault.Add(new PasswordCredential(ResourceName, BuildUserName(platform, login), token));
    }

    /// <summary>删掉一个账号的 token（退出登录用，P1 先留接口）。</summary>
    public void Remove(string platform, string login)
    {
        try
        {
            var credential = _vault.Retrieve(ResourceName, BuildUserName(platform, login));
            _vault.Remove(credential);
        }
        catch (Exception)
        {
            // 没有就算了。
        }
    }

    /// <summary>
    /// 从地址判断平台，决定 token 存在哪个 key 下、提示语怎么写。
    /// 自建 Gitea 之类认不出的一律当 "git"。
    /// </summary>
    public static string DetectPlatform(string remoteUrl)
    {
        if (string.IsNullOrWhiteSpace(remoteUrl))
        {
            return "git";
        }

        if (remoteUrl.Contains("gitee.com", StringComparison.OrdinalIgnoreCase))
        {
            return "gitee";
        }

        if (remoteUrl.Contains("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return "github";
        }

        return "git";
    }

    private static string BuildUserName(string platform, string login)
    {
        return $"{platform}:{login}".ToLowerInvariant();
    }
}
