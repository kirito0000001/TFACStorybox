using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// Gitee 的任务（Issue）接口（OpenAPI v5）：
///   GET  /repos/{owner}/{repo}/issues?state=open
///   POST /repos/{owner}/{repo}/issues
///   POST /repos/{owner}/{repo}/issues/{number}/comments
///
/// PR 评论也走 Issue 评论端点，所以这里和 <see cref="GiteePullRequestProvider"/>
/// 的评论路径是同一套；分成两个类是为了让「PR 的评论」和「Issue 的评论」各自演进，
/// 不因为以后某一方换端点把另一方带坏。
/// </summary>
internal sealed class GiteeIssueProvider : IIssueProvider
{
    private const string ApiBase = "https://gitee.com/api/v5";

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public GiteeIssueProvider()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GalExcleTools/3.2");
    }

    public async Task<IReadOnlyList<IssueSummary>> ListOpenAsync(
        string owner,
        string repo,
        string token,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/repos/{Escape(owner)}/{Escape(repo)}/issues"
            + $"?state=open&per_page=50&access_token={Escape(token)}";

        using var response = await _http.GetAsync(url, cancellationToken);
        var json = await ReadOrThrowAsync(response, "读取 Issue 列表", cancellationToken);

        var result = new List<IssueSummary>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in document.RootElement.EnumerateArray())
        {
            var number = ReadInt(item, "number");
            if (number <= 0)
            {
                continue;
            }

            result.Add(new IssueSummary(
                number,
                ReadString(item, "title"),
                ReadString(item, "state"),
                ReadNested(item, "user", "login"),
                ReadString(item, "body"),
                ReadString(item, "html_url"),
                ReadDate(item, "created_at")));
        }

        return result;
    }

    public async Task<IssueCreateResult> CreateAsync(
        string owner,
        string repo,
        string token,
        string title,
        string body,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/repos/{Escape(owner)}/{Escape(repo)}/issues";
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["access_token"] = token,
            ["title"] = title,
            ["body"] = body ?? string.Empty
        });

        using var response = await _http.PostAsync(url, content, cancellationToken);
        var json = await ReadOrThrowAsync(response, "创建 Issue", cancellationToken);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new IssueCreateResult(ReadInt(root, "number"), ReadString(root, "html_url"));
    }

    public async Task CommentAsync(
        string owner,
        string repo,
        string token,
        int number,
        string body,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/repos/{Escape(owner)}/{Escape(repo)}/issues/{number}/comments";
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["access_token"] = token,
            ["body"] = body
        });

        using var response = await _http.PostAsync(url, content, cancellationToken);
        await ReadOrThrowAsync(response, "评论 Issue", cancellationToken);
    }

    private static string ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }

    private static string ReadNested(JsonElement element, string property, string child)
    {
        return element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Object
                ? ReadString(value, child)
                : string.Empty;
    }

    private static int ReadInt(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value)
            && value.TryGetInt32(out var number)
                ? number
                : 0;
    }

    private static DateTimeOffset? ReadDate(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return DateTimeOffset.TryParse(value.GetString(), out var parsed) ? parsed : null;
    }

    private static string Escape(string value)
    {
        return Uri.EscapeDataString(value ?? string.Empty);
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
