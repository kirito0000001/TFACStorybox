using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 平台信息表：界面上每个平台的名字、地址占位、去哪拿令牌。
///
/// 【为什么集中在这里】向导的几个步骤（选平台、填地址、提示去哪拿令牌）
/// 都要用到同一份信息；散在三处迟早写成「这里叫 Gitee、那里叫 码云」。
/// </summary>
internal static class GitPlatformCatalog
{
    public static readonly GitPlatformInfo Gitee = new(
        GitPlatform.Gitee,
        "Gitee",
        "https://gitee.com/账号/仓库.git",
        "Gitee → 设置 → 私人令牌（勾 projects、pull_requests、issues）",
        "gitee.com");

    public static readonly GitPlatformInfo GitHub = new(
        GitPlatform.GitHub,
        "GitHub",
        "https://github.com/账号/仓库.git",
        "GitHub → Settings → Developer settings → Personal access tokens（勾 repo）",
        "github.com");

    public static readonly GitPlatformInfo SelfHosted = new(
        GitPlatform.SelfHosted,
        "自建服务器",
        "https://你的服务器/账号/仓库.git",
        "由服务器管理员提供（自建 Gitea / Forgejo 的用户名 + 令牌）",
        string.Empty);

    public static readonly IReadOnlyList<GitPlatformInfo> All =
        [Gitee, GitHub, SelfHosted];

    public static GitPlatformInfo Get(GitPlatform platform) => platform switch
    {
        GitPlatform.GitHub => GitHub,
        GitPlatform.SelfHosted => SelfHosted,
        _ => Gitee
    };

    /// <summary>
    /// 从一句完整地址里认出平台。认不出来就返回 null —— 调用方应当让用户自己选，
    /// 而不是悄悄当成 Gitee（自建服务器的地址长得和谁都不像）。
    /// </summary>
    public static GitPlatformInfo? Detect(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (url.Contains("gitee.com", StringComparison.OrdinalIgnoreCase))
        {
            return Gitee;
        }

        if (url.Contains("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return GitHub;
        }

        // 只要是个 https 地址但不是上面两家，就当自建。
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
                ? SelfHosted
                : null;
    }

    /// <summary>凭据管理器里用的平台键（和 token 存放一一对应）。</summary>
    public static string ToCredentialKey(GitPlatform platform) => platform switch
    {
        GitPlatform.GitHub => "github",
        GitPlatform.SelfHosted => "server",
        _ => "gitee"
    };
}
