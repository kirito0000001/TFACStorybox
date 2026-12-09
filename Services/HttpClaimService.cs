using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 服务器版章节认领（P8）：
///   GET    {base}/claims
///   POST   {base}/claims        { chapterCode, member, note, force }
///   DELETE {base}/claims/{code}?member=...
///
/// 服务器只当「实时状态」用；离线仍然写本地 <c>claims.json</c>，
/// 由 FileClaimService 兜底 —— 两者不会同时启用，界面按 URL 是否配置二选一。
/// </summary>
internal sealed class HttpClaimService : IClaimService
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public HttpClaimService(string baseUrl, string? token)
    {
        _baseUrl = (baseUrl ?? string.Empty).TrimEnd('/');
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GalExcleTools/3.2");
        if (!string.IsNullOrWhiteSpace(token))
        {
            _http.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }
    }

    public async Task<IReadOnlyList<ChapterClaimEntry>> ReadActiveAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync($"{_baseUrl}/claims", cancellationToken);
        var json = await ReadOrThrowAsync(response, "读取认领", cancellationToken);

        var result = new List<ChapterClaimEntry>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in document.RootElement.EnumerateArray())
        {
            var chapterCode = ReadString(item, "chapterCode");
            var member = ReadString(item, "member");
            if (chapterCode.Length == 0 || member.Length == 0)
            {
                continue;
            }

            result.Add(new ChapterClaimEntry
            {
                ChapterCode = chapterCode,
                Member = member,
                StartedAt = ReadDate(item, "startedAt") ?? DateTimeOffset.Now,
                Note = ReadString(item, "note")
            });
        }

        return result;
    }

    public async Task<ChapterClaimResult> ClaimAsync(
        string projectPath,
        string chapterCode,
        string member,
        string? note,
        bool force,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            chapterCode,
            member,
            note,
            force
        });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync($"{_baseUrl}/claims", content, cancellationToken);
        var json = await ReadOrThrowAsync(response, "认领章节", cancellationToken);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var claimed = root.TryGetProperty("claimed", out var claimedValue)
            && claimedValue.ValueKind == JsonValueKind.True;
        ChapterClaimEntry? existing = null;
        if (root.TryGetProperty("existing", out var existingValue)
            && existingValue.ValueKind == JsonValueKind.Object)
        {
            existing = new ChapterClaimEntry
            {
                ChapterCode = ReadString(existingValue, "chapterCode"),
                Member = ReadString(existingValue, "member"),
                StartedAt = ReadDate(existingValue, "startedAt") ?? DateTimeOffset.Now,
                Note = ReadString(existingValue, "note")
            };
        }

        return new ChapterClaimResult(claimed, existing);
    }

    public async Task<bool> ReleaseAsync(
        string projectPath,
        string chapterCode,
        string member,
        CancellationToken cancellationToken)
    {
        var url = $"{_baseUrl}/claims/{Uri.EscapeDataString(chapterCode)}"
            + $"?member={Uri.EscapeDataString(member)}";
        using var response = await _http.DeleteAsync(url, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await ReadOrThrowAsync(response, "释放认领", cancellationToken);
        return true;
    }

    private static string ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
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
