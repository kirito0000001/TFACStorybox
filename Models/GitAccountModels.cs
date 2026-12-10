using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 协作要连的托管平台。
///
/// 【为什么先做三种】用户 2026-12-10：「三个可以自由选择的账号」——
/// Gitee / GitHub / 自建服务器。前两个是成品托管，第三个留给用户自己的机器，
/// 所以它不写死域名，地址由用户填。
/// </summary>
internal enum GitPlatform
{
    Gitee = 0,
    GitHub = 1,
    SelfHosted = 2
}

/// <summary>平台在界面上的展示信息（名字、地址提示、去哪拿令牌）。</summary>
internal sealed record GitPlatformInfo(
    GitPlatform Platform,
    string DisplayName,
    string UrlPlaceholder,
    string TokenHint,
    string Host)
{
    public bool IsSelfHosted => Platform == GitPlatform.SelfHosted;
}

/// <summary>
/// 一个已登录的协作账号（存在本机，token 进 Windows 凭据管理器）。
/// </summary>
internal sealed class GitAccountSession
{
    public GitPlatform Platform { get; set; }

    /// <summary>平台登录名（Gitee 的 path / GitHub 的 login）。</summary>
    public string Login { get; set; } = string.Empty;

    /// <summary>自建服务器时是它的主机名；托管平台存固定域名，便于换机器后对上令牌。</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>自建服务器时用户填的完整地址（托管平台为空）。</summary>
    public string? ServerUrl { get; set; }

    public DateTimeOffset SavedAt { get; set; }
}

/// <summary>本机保存的协作账号列表（<c>%APPDATA%\GalExcleTools\git-accounts.json</c>）。</summary>
internal sealed class GitAccountFile
{
    public List<GitAccountSession> Accounts { get; set; } = [];

    /// <summary>当前选中的那个账号（平台 + 登录名的组合键）。</summary>
    public string? CurrentKey { get; set; }
}

/// <summary>登录测试的结果：成功就给账号名，失败给一句人能看懂的话。</summary>
internal sealed record GitLoginCheck(bool Success, string? Login, string? Error);
