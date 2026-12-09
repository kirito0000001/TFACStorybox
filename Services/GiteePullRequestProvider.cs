using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// Gitee 的 PR 接口（OpenAPI v5）。
///
/// 【端点说明】Gitee 的文档会随版本调整，这里用的都是最常规的几条：
///   GET  /repos/{owner}/{repo}/pulls?state=open
///   POST /repos/{owner}/{repo}/pulls
///   PUT  /repos/{owner}/{repo}/pulls/{number}/merge
///   POST /repos/{owner}/{repo}/issues/{number}/comments（PR 评论）
/// 若某个实例/版本上端点不同，页面会把 HTTP 状态和返回正文显示出来，
/// 不会静默当成成功。
///
/// 【token 怎么带】Gitee 支持 access_token 查询参数；这里统一放表单/查询参数，
/// 不放 URL 日志里（AppendLog 只记操作，不记完整 URL）。
/// </summary>
internal sealed class GiteePullRequestProvider : IPullRequestProvider
{
    private const string ApiBase = "https://gitee.com/api/v5";

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public GiteePullRequestProvider()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GalExcleTools/3.2");
    }

    public string Name => "Gitee";

    public bool CanHandle(string remoteUrl)
    {
        return !string.IsNullOrWhiteSpace(remoteUrl)
            && remoteUrl.Contains("gitee.com", StringComparison.OrdinalIgnoreCase);
    }

    public (string Owner, string Repo)? ParseRepository(string remoteUrl)
    {
        if (!Uri.TryCreate(remoteUrl, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var segments = uri.AbsolutePath
            .Trim('/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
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

    public async Task<IReadOnlyList<PullRequestSummary>> ListAsync(
        string owner,
        string repo,
        string token,
        PullRequestFilter filter,
        CancellationToken cancellationToken)
    {
        var state = filter == PullRequestFilter.Open ? "open" : "all";
        var url = $"{ApiBase}/repos/{Escape(owner)}/{Escape(repo)}/pulls"
            + $"?state={state}&per_page=50&access_token={Escape(token)}";

        using var response = await _http.GetAsync(url, cancellationToken);
        var json = await ReadOrThrowAsync(response, "读取 PR 列表", cancellationToken);

        var result = new List<PullRequestSummary>();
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

            result.Add(new PullRequestSummary(
                number,
                ReadString(item, "title"),
                ReadString(item, "state"),
                ReadNested(item, "user", "login"),
                ReadNested(item, "head", "ref"),
                ReadNested(item, "base", "ref"),
                ReadString(item, "html_url"),
                ReadDate(item, "created_at")));
        }

        return result;
    }

    public async Task<PullRequestCreateResult> CreateAsync(
        string owner,
        string repo,
        string token,
        string title,
        string body,
        string head,
        string baseBranch,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/repos/{Escape(owner)}/{Escape(repo)}/pulls";
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["access_token"] = token,
            ["title"] = title,
            ["head"] = head,
            ["base"] = baseBranch,
            ["body"] = body ?? string.Empty
        });

        using var response = await _http.PostAsync(url, content, cancellationToken);
        var json = await ReadOrThrowAsync(response, "创建 PR", cancellationToken);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new PullRequestCreateResult(
            ReadInt(root, "number"),
            ReadString(root, "html_url"));
    }

    public async Task<PullRequestMergeResult> MergeAsync(
        string owner,
        string repo,
        string token,
        int number,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBase}/repos/{Escape(owner)}/{Escape(repo)}/pulls/{number}/merge";
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["access_token"] = token,
            ["merge_method"] = "merge"
        });

        using var response = await _http.PutAsync(url, content, cancellationToken);
        var json = await ReadOrThrowAsync(response, "合并 PR", cancellationToken);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var merged = root.TryGetProperty("merged", out var mergedValue)
            && mergedValue.ValueKind == JsonValueKind.True;
        var message = ReadString(root, "message");
        return new PullRequestMergeResult(merged, message);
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
        await ReadOrThrowAsync(response, "评论 PR", cancellationToken);
    }

    // ============================== JSON 读取 ==============================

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
