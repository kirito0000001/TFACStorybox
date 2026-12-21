using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 项目发行信息文档（<c>Tools/project.release.json</c>）的读写。
///
/// <para>【读写不抛】发行信息是商店 / 发行资料；文件读坏了当成空文档，不拦页面。</para>
/// </summary>
internal sealed class ProjectReleaseService
{
    private const string ToolsFolderName = "Tools";
    private const string FileName = "project.release.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>最近一次读取是否遇到损坏文件；非空时界面应显示警告（原文件已自动备份）。</summary>
    public string? LastLoadWarning { get; private set; }

    public static string GetPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, FileName);
    }

    public ProjectReleaseDocument Load(ProjectInfo project)
    {
        LastLoadWarning = null;
        var path = GetPath(project);
        if (!File.Exists(path))
        {
            return new ProjectReleaseDocument();
        }

        var result = ProjectDataRecoveryService.ReadJson<ProjectReleaseDocument>(
            path,
            ProjectDataRecoveryService.GetRecoveryFolderPath(project),
            "发行信息",
            JsonOptions);
        if (result.Warning is not null)
        {
            LastLoadWarning = result.Warning;
            ToolboxLog.Warn(result.Warning);
            return new ProjectReleaseDocument();
        }

        return result.Value is not null ? Normalize(result.Value) : new ProjectReleaseDocument();
    }

    /// <summary>整份覆盖写（先写临时文件再替换）。返回 false 表示这次没写进去。</summary>
    public bool Save(ProjectInfo project, ProjectReleaseDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var path = GetPath(project);
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var normalized = Normalize(document);
            var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(
                    temporaryPath,
                    JsonSerializer.Serialize(normalized, JsonOptions),
                    Utf8NoBom);
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    try
                    {
                        File.Delete(temporaryPath);
                    }
                    catch (IOException)
                    {
                        // 临时文件清理失败不影响主文件。
                    }
                }
            }

            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn($"项目发行信息保存失败：{path}", error);
            return false;
        }
    }

    private static ProjectReleaseDocument Normalize(ProjectReleaseDocument document)
    {
        var links = new List<ProjectReleaseLink>();
        if (document.Links is not null)
        {
            foreach (var link in document.Links)
            {
                if (link is null)
                {
                    continue;
                }

                var title = link.Title?.Trim() ?? string.Empty;
                var url = link.Url?.Trim() ?? string.Empty;
                if (title.Length == 0 && url.Length == 0)
                {
                    continue;
                }

                links.Add(new ProjectReleaseLink { Title = title, Url = url });
            }
        }

        return new ProjectReleaseDocument
        {
            Version = Math.Max(1, document.Version),
            Tags = NormalizeStringList(document.Tags),
            Playtime = NormalizeText(document.Playtime),
            Languages = NormalizeStringList(document.Languages),
            ReleaseDate = NormalizeText(document.ReleaseDate),
            AgeRating = NormalizeText(document.AgeRating),
            ContentTags = NormalizeStringList(document.ContentTags),
            BusinessModel = NormalizeText(document.BusinessModel),
            Price = NormalizeText(document.Price),
            Links = links,
            MinimumRequirements = NormalizeText(document.MinimumRequirements),
            RecommendedRequirements = NormalizeText(document.RecommendedRequirements)
        };
    }

    private static List<string> NormalizeStringList(IEnumerable<string>? values)
    {
        var result = new List<string>();
        if (values is null)
        {
            return result;
        }

        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var trimmed = value.Trim();
            if (!result.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    private static string? NormalizeText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
