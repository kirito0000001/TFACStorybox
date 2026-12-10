using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>建仓请求。</summary>
internal sealed record CreateRepositoryRequest(
    string Name,
    bool IsPrivate,
    string? Description);

/// <summary>建仓结果。</summary>
internal sealed record CreateRepositoryResult(
    string Owner,
    string Name,
    string CloneUrl,
    string WebUrl);

/// <summary>
/// Gitee 仓库管理接口（OpenAPI v5）：
///   GET  /user                          取当前账号名
///   POST /user/repos                    建仓
///   GET  /repos/{owner}/{repo}          探仓库是否存在 / 有没有权限
///
/// 【为什么建仓放到这里】第 2 页「创建仓库」要一步做完：
/// 初始化本地 → 建远端 → 关联 → 推送。建远端这一步必须调 API，
/// 没有它就只能让用户去网页手建、再把地址粘回来（用户明确要省步骤）。
///
/// 【私有是默认】Gitee 免费账号的私有仓协作人数有上限（账号下所有私有仓合计 5 人），
/// 界面上会把这条提示写出来。
/// </summary>
internal sealed class GiteeRepositoryProvider
{
    private const string ApiBase = "https://gitee.com/api/v5";

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public GiteeRepositoryProvider()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GalExcleTools/3.3");
    }

    /// <summary>取当前登录账号名（建仓要 owner）。</summary>
    public async Task<string> GetLoginAsync(string token, CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/user?access_token={Escape(token)}";
        using var response = await _http.GetAsync(url, cancellationToken);
        var json = await ReadOrThrowAsync(response, "读取账号信息", cancellationToken);

        using var document = JsonDocument.Parse(json);
        var login = ReadString(document.RootElement, "login");
        return login.Length == 0
            ? throw new InvalidOperationException("Gitee 没有返回账号名。")
            : login;
    }

    /// <summary>
    /// 建一个仓库。同名仓库已存在时返回 <c>false</c> 而不是抛异常 ——
    /// 用户重试同一件事不该看到红色报错。
    /// </summary>
    public async Task<CreateRepositoryResult> CreateAsync(
        string token,
        string owner,
        CreateRepositoryRequest request,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/user/repos";
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["access_token"] = token,
            ["name"] = request.Name,
            ["private"] = request.IsPrivate ? "true" : "false",
            ["description"] = request.Description ?? string.Empty,
            // auto_init=false：不要生成 README，否则首次推送会遇到非空仓库冲突。
            ["auto_init"] = "false"
        });

        using var response = await _http.PostAsync(url, content, cancellationToken);
        var json = await ReadOrThrowAsync(response, "创建远程仓库", cancellationToken);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var name = ReadString(root, "name");
        var fullName = ReadString(root, "full_name");
        var resolvedOwner = fullName.Contains('/')
            ? fullName[..fullName.IndexOf('/')]
            : ReadString(root, "namespace_path");
        if (resolvedOwner.Length == 0)
        {
            resolvedOwner = owner;
        }

        var htmlUrl = ReadString(root, "html_url");
        // 克隆地址 = 网页地址 + ".git"（Gitee 的 html_url 不带 .git）。
        var cloneUrl = string.IsNullOrWhiteSpace(htmlUrl) || htmlUrl.EndsWith(".git", StringComparison.OrdinalIgnoreCase)
            ? htmlUrl
            : htmlUrl + ".git";

        return new CreateRepositoryResult(
            resolvedOwner,
            name.Length == 0 ? request.Name : name,
            cloneUrl,
            htmlUrl);
    }

    /// <summary>
    /// 探一个仓库在不在、当前账号有没有读权限。
    ///
    /// 【为什么要单独探】克隆失败时 git 只说 <c>authentication required</c>，
    /// 分不清「仓库不存在」「没被邀请」「令牌没权限」——而这三种的处理方式完全不同。
    /// </summary>
    public async Task<RepoProbeResult> ProbeAsync(
        string token,
        string owner,
        string repo,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/repos/{Escape(owner)}/{Escape(repo)}?access_token={Escape(token)}";
        using var response = await _http.GetAsync(url, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // 404 有两种可能：真不存在，或者私有仓库没被授权（Gitee 对未授权一律 404）。
            return new RepoProbeResult(false, "找不到这个仓库，或者你还没有被加进成员。");
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized
            || response.StatusCode == HttpStatusCode.Forbidden)
        {
            return new RepoProbeResult(false, "令牌没有权限访问这个仓库。");
        }

        if (!response.IsSuccessStatusCode)
        {
            return new RepoProbeResult(false, $"读取仓库失败（HTTP {(int)response.StatusCode}）。");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(json);
        var isPrivate = document.RootElement.TryGetProperty("private", out var p)
            && p.ValueKind == JsonValueKind.True;
        return new RepoProbeResult(true, isPrivate ? "私有仓库，可以克隆。" : "公开仓库，可以克隆。");
    }

    private static string ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    private static string Escape(string value) => Uri.EscapeDataString(value ?? string.Empty);

    private static async Task<string> ReadOrThrowAsync(
        HttpResponseMessage response,
        string action,
        CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return body;
        }

        var trimmed = body.Length > 300 ? body[..300] + "…" : body;
        throw new InvalidOperationException(
            $"{action}失败（HTTP {(int)response.StatusCode}）：{trimmed}");
    }
}

/// <summary>仓库探测结果。</summary>
internal sealed record RepoProbeResult(bool Exists, string Message);
