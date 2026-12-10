using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 协作账号：验证令牌、记住登录过的账号、切换当前账号。
///
/// 【为什么验证要用平台 API 而不是 git】git 的「认证失败」只有一句
/// <c>authentication required</c>，说不出「令牌过期了」还是「你填错平台了」。
/// 直接问平台 <c>/user</c> 能顺手拿到登录名，还能把错误说清楚。
///
/// 【token 存哪】Windows 凭据管理器（<see cref="GitCredentialStore"/>），
/// 这个服务只存「哪个平台、哪个账号」这些不含秘密的信息。
/// </summary>
internal sealed class GitAccountService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly GitCredentialStore _credentialStore = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public GitAccountService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GalExcleTools/3.3");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public string AccountsFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GalExcleTools",
        "git-accounts.json");

    // ============================== 登录 ==============================

    /// <summary>
    /// 用令牌验证一次身份。
    ///
    /// 域名由平台决定：Gitee 问 gitee.com、GitHub 问 github.com；
    /// 自建服务器问用户填的那个地址。
    /// </summary>
    public async Task<GitLoginCheck> VerifyAsync(
        GitPlatform platform,
        string token,
        string? serverUrl,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return new GitLoginCheck(false, null, "令牌是空的。");
        }

        var info = GitPlatformCatalog.Get(platform);
        if (platform == GitPlatform.SelfHosted)
        {
            if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps)
            {
                return new GitLoginCheck(false, null, "自建服务器要先填 https 地址。");
            }
        }

        var baseUrl = platform switch
        {
            GitPlatform.Gitee => "https://gitee.com/api/v5/user",
            GitPlatform.GitHub => "https://api.github.com/user",
            _ => BuildSelfHostedUserUrl(serverUrl!)
        };

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new GitLoginCheck(
                    false,
                    null,
                    $"{info.DisplayName} 拒绝了这次登录（HTTP {(int)response.StatusCode}）。"
                        + "令牌可能过期、权限不足，或者选错了平台。");
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            // Gitee 用 login，GitHub 用 login，Gitea 也是 login；取第一个有值的。
            var login = ReadString(root, "login");
            if (login.Length == 0)
            {
                login = ReadString(root, "username");
            }

            if (login.Length == 0)
            {
                login = ReadString(root, "name");
            }

            return login.Length == 0
                ? new GitLoginCheck(false, null, "登录成功，但平台没有返回账号名。")
                : new GitLoginCheck(true, login, null);
        }
        catch (HttpRequestException error)
        {
            return new GitLoginCheck(false, null, "连不上服务器：" + error.Message);
        }
        catch (TaskCanceledException)
        {
            return new GitLoginCheck(false, null, "请求超时，检查网络后重试。");
        }
        catch (JsonException)
        {
            return new GitLoginCheck(false, null, "服务器返回的内容看不懂，确认地址对不对。");
        }
    }

    /// <summary>自建 Gitea/Forgejo 的「我是谁」接口：<c>{base}/api/v1/user</c>。</summary>
    private static string BuildSelfHostedUserUrl(string serverUrl)
    {
        var trimmed = serverUrl.Trim().TrimEnd('/');
        return trimmed.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase)
            ? trimmed + "/user"
            : trimmed + "/api/v1/user";
    }

    private static string ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    // ============================== 账号列表 ==============================

    public GitAccountFile ReadAccounts()
    {
        if (!File.Exists(AccountsFilePath))
        {
            return new GitAccountFile();
        }

        try
        {
            return JsonSerializer.Deserialize<GitAccountFile>(File.ReadAllText(AccountsFilePath))
                ?? new GitAccountFile();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return new GitAccountFile();
        }
    }

    /// <summary>
    /// 记住一个登录成功的账号（token 另行存凭据管理器）。
    ///
    /// 同一个「平台 + 登录名 + 主机」只留一条：重复登录会覆盖时间，不会堆重复项。
    /// </summary>
    public void SaveAccount(GitAccountSession session, string token)
    {
        var file = ReadAccounts();
        var key = BuildKey(session.Platform, session.Login, session.Host);
        file.Accounts.RemoveAll(item =>
            string.Equals(BuildKey(item.Platform, item.Login, item.Host), key, StringComparison.OrdinalIgnoreCase));

        session.SavedAt = DateTimeOffset.Now;
        file.Accounts.Add(session);
        file.CurrentKey = key;

        // 令牌按「平台键 + 账号」存；自建服务器用主机名当账号区分。
        var credentialKey = GitPlatformCatalog.ToCredentialKey(session.Platform);
        var credentialAccount = session.Platform == GitPlatform.SelfHosted
            ? session.Login
            : session.Login;
        _credentialStore.Save(credentialKey, credentialAccount, token);

        WriteAccounts(file);
    }

    /// <summary>切换当前账号（只改「用哪个」，不动令牌）。</summary>
    public bool SetCurrent(GitAccountSession session)
    {
        var file = ReadAccounts();
        var key = BuildKey(session.Platform, session.Login, session.Host);
        if (!file.Accounts.Any(item =>
                string.Equals(BuildKey(item.Platform, item.Login, item.Host), key, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        file.CurrentKey = key;
        WriteAccounts(file);
        return true;
    }

    public GitAccountSession? GetCurrent()
    {
        var file = ReadAccounts();
        if (string.IsNullOrWhiteSpace(file.CurrentKey))
        {
            return null;
        }

        return file.Accounts.FirstOrDefault(item =>
            string.Equals(
                BuildKey(item.Platform, item.Login, item.Host),
                file.CurrentKey,
                StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>读回某个账号的令牌（拉取/推送时用）。没有就返回 null。</summary>
    public string? ReadToken(GitAccountSession session)
    {
        return _credentialStore.TryRead(
            GitPlatformCatalog.ToCredentialKey(session.Platform),
            session.Login);
    }

    /// <summary>退出：只从列表里删掉，并顺手清掉凭据管理器里的令牌。</summary>
    public void RemoveAccount(GitAccountSession session)
    {
        var file = ReadAccounts();
        var key = BuildKey(session.Platform, session.Login, session.Host);
        file.Accounts.RemoveAll(item =>
            string.Equals(BuildKey(item.Platform, item.Login, item.Host), key, StringComparison.OrdinalIgnoreCase));

        _credentialStore.Remove(GitPlatformCatalog.ToCredentialKey(session.Platform), session.Login);

        if (string.Equals(file.CurrentKey, key, StringComparison.OrdinalIgnoreCase))
        {
            file.CurrentKey = file.Accounts.FirstOrDefault() is { } first
                ? BuildKey(first.Platform, first.Login, first.Host)
                : null;
        }

        WriteAccounts(file);
    }

    private void WriteAccounts(GitAccountFile file)
    {
        var directory = Path.GetDirectoryName(AccountsFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        AtomicFileWriter.WriteAllText(AccountsFilePath, JsonSerializer.Serialize(file, JsonOptions));
    }

    private static string BuildKey(GitPlatform platform, string login, string host)
    {
        return $"{platform}|{host}|{login}".ToLowerInvariant();
    }

    /// <summary>
    /// 给界面用的同一个组合键（判断"这条是不是当前账号"）。
    /// 键的算法只该有一处，所以开放这个而不是让调用方自己拼字符串。
    /// </summary>
    public static string BuildKeyForCompare(GitAccountSession session)
    {
        return BuildKey(session.Platform, session.Login, session.Host);
    }
}
