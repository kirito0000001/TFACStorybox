using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// GitHub Device Flow（P1 的补课）：
///   POST https://github.com/login/device/code      → device_code / user_code
///   POST https://github.com/login/oauth/access_token → 轮询拿 access_token
///   GET  https://api.github.com/user                → 账号名
///
/// 【为什么用 Device Flow】桌面程序没有安全的客户端密钥存放处；
/// Device Flow 不需要客户端密钥，只要一个公开的 OAuth App client_id。
/// client_id 由用户自己在 GitHub 建 App 后填进来，程序不内置任何凭据。
/// </summary>
internal sealed class GitHubDeviceFlowService
{
    private const string DeviceCodeUrl = "https://github.com/login/device/code";
    private const string TokenUrl = "https://github.com/login/oauth/access_token";
    private const string UserUrl = "https://api.github.com/user";
    private const string DeviceGrantType = "urn:ietf:params:oauth:grant-type:device_code";
    private const string Scope = "repo";

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public GitHubDeviceFlowService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GalExcleTools/3.2");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public async Task<GitHubDeviceCode> StartAsync(
        string clientId,
        CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["scope"] = Scope
        });
        using var response = await _http.PostAsync(DeviceCodeUrl, content, cancellationToken);
        var json = await ReadOrThrowAsync(response, "申请 GitHub 设备码", cancellationToken);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var deviceCode = ReadString(root, "device_code");
        var userCode = ReadString(root, "user_code");
        var verificationUri = ReadString(root, "verification_uri");
        if (deviceCode.Length == 0 || userCode.Length == 0 || verificationUri.Length == 0)
        {
            throw new InvalidOperationException("GitHub 没有返回设备码，检查 client_id 是否正确。");
        }

        return new GitHubDeviceCode(
            deviceCode,
            userCode,
            verificationUri,
            ReadInt(root, "interval", 5),
            ReadInt(root, "expires_in", 900));
    }

    /// <summary>
    /// 轮询直到用户授权或超时。每次间隔按 GitHub 返回的 interval 走，
    /// 收到 slow_down 就加 5 秒。
    /// </summary>
    public async Task<GitHubLoginResult> PollAsync(
        string clientId,
        GitHubDeviceCode deviceCode,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, deviceCode.IntervalSeconds));
        var deadline = DateTimeOffset.Now.AddSeconds(deviceCode.ExpiresInSeconds);
        while (DateTimeOffset.Now < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(interval, cancellationToken);

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["device_code"] = deviceCode.DeviceCode,
                ["grant_type"] = DeviceGrantType
            });
            using var response = await _http.PostAsync(TokenUrl, content, cancellationToken);
            var json = await ReadOrThrowAsync(response, "轮询 GitHub 授权", cancellationToken);

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var token = ReadString(root, "access_token");
            if (token.Length > 0)
            {
                var login = await GetLoginAsync(token, cancellationToken);
                return new GitHubLoginResult(token, login);
            }

            var error = ReadString(root, "error");
            if (error == "slow_down")
            {
                interval += TimeSpan.FromSeconds(5);
                progress?.Report("GitHub 要求慢一点，继续等待…");
                continue;
            }

            if (error is "authorization_pending")
            {
                progress?.Report("等待在浏览器里确认授权…");
                continue;
            }

            if (error is "access_denied")
            {
                throw new InvalidOperationException("你取消了 GitHub 授权。");
            }

            if (error is "expired_token")
            {
                throw new InvalidOperationException("设备码过期了，重新点一次登录。");
            }

            throw new InvalidOperationException($"GitHub 授权失败：{error}");
        }

        throw new InvalidOperationException("等太久没有授权，重新点一次登录。");
    }

    public async Task<string> GetLoginAsync(string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UserUrl);
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        var json = await ReadOrThrowAsync(response, "读取 GitHub 账号", cancellationToken);

        using var document = JsonDocument.Parse(json);
        return ReadString(document.RootElement, "login");
    }

    private static string ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    private static int ReadInt(JsonElement element, string property, int fallback)
    {
        return element.TryGetProperty(property, out var value)
            && value.TryGetInt32(out var number)
                ? number
                : fallback;
    }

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
