using System;
using System.IO;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>读写 <c>Tools/.server.json</c>（机器本地）。</summary>
internal sealed class ServerSettingsService
{
    public string GetSettingsPath(string projectPath) =>
        Path.Combine(projectPath, "Tools", ".server.json");

    public ServerSettings Read(string projectPath)
    {
        var path = GetSettingsPath(projectPath);
        if (!File.Exists(path))
        {
            return new ServerSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<ServerSettings>(File.ReadAllText(path))
                ?? new ServerSettings();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return new ServerSettings();
        }
    }

    public void Save(string projectPath, ServerSettings settings)
    {
        settings.Url = NormalizeUrl(settings.Url);
        AtomicFileWriter.WriteAllText(
            GetSettingsPath(projectPath),
            JsonSerializer.Serialize(settings));
    }

    /// <summary>地址规整：去空格、去尾部 /，只接受 http/https（内网允许 http）。</summary>
    public static string NormalizeUrl(string url)
    {
        var trimmed = (url ?? string.Empty).Trim().TrimEnd('/');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("服务器地址要是 http:// 或 https:// 开头。");
        }

        return trimmed;
    }
}
