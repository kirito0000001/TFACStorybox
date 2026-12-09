using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 简单的 HTTP 对象接口（P8）：<c>GET/PUT/HEAD {base}/objects/{sha256}</c>。
///
/// 【为什么不是标准 LFS batch】应用自己当客户端，simple 接口够用、好实现；
/// 以后要接普通 git-lfs 客户端，再在这套存储前加一层 batch 适配器即可。
/// 对象名就是清单里的 sha256，不需要额外映射。
/// </summary>
internal sealed class HttpAssetTransport : IAssetTransport
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public HttpAssetTransport(string baseUrl, string? token)
    {
        _baseUrl = (baseUrl ?? string.Empty).TrimEnd('/');
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GalExcleTools/3.2");
        if (!string.IsNullOrWhiteSpace(token))
        {
            _http.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }
    }

    public async Task<bool> ExistsAsync(string sha256, CancellationToken cancellationToken)
    {
        using var response = await _http.SendAsync(
            new HttpRequestMessage(HttpMethod.Head, BuildUrl(sha256)),
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task UploadAsync(string filePath, string sha256, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 1 << 20,
            useAsync: true);
        using var content = new StreamContent(stream, 1 << 20);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

        using var response = await _http.PutAsync(BuildUrl(sha256), content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task DownloadAsync(string sha256, string targetPath, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(BuildUrl(sha256), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        var temporaryPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1 << 20,
                useAsync: true))
            {
                await input.CopyToAsync(output, 1 << 20, cancellationToken);
            }

            AtomicFileWriter.Replace(temporaryPath, targetPath);
        }
        catch
        {
            AtomicFileWriter.TryDelete(temporaryPath);
            throw;
        }
    }

    private string BuildUrl(string sha256)
    {
        var oid = (sha256 ?? string.Empty).Trim().ToLowerInvariant();
        if (oid.Length != 64)
        {
            throw new InvalidOperationException("对象名不是 64 位 sha256。");
        }

        return $"{_baseUrl}/objects/{oid}";
    }
}
