using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 项目发行信息文档（<c>Tools/project.release.json</c>）的读写。
///
/// <para>【读写不抛】发行信息是商店 / 发行资料；文件读坏了先备份原文件（<see cref="ProjectDataRecoveryService"/>），
/// 本次按空文档继续，并在 <see cref="LastLoadWarning"/> 留给界面提示。</para>
/// </summary>
internal sealed class ProjectReleaseService
{
    private const string FileName = "project.release.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>最近一次读取是否遇到损坏文件；非空时界面应显示警告（原文件已自动备份）。</summary>
    public string? LastLoadWarning { get; private set; }

    public static string GetPath(ProjectInfo project)
    {
        return ProjectJsonFile.GetPath(project, FileName);
    }

    public ProjectReleaseDocument Load(ProjectInfo project)
    {
        LastLoadWarning = null;
        var result = ProjectJsonFile.Read<ProjectReleaseDocument>(project, FileName, "发行信息", JsonOptions);
        if (result.Warning is not null)
        {
            LastLoadWarning = result.Warning;
            ToolboxLog.Warn(result.Warning, result.Error);
            return new ProjectReleaseDocument();
        }

        if (!result.FileExists)
        {
            return new ProjectReleaseDocument();
        }

        return result.Value is not null ? Normalize(result.Value) : new ProjectReleaseDocument();
    }

    /// <summary>整份覆盖写（先写临时文件再替换）。返回 false 表示这次没写进去。</summary>
    public bool Save(ProjectInfo project, ProjectReleaseDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return ProjectJsonFile.Save(project, FileName, "项目发行信息", Normalize(document), JsonOptions);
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
