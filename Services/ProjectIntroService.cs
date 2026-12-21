using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 项目介绍文档（<c>Tools/project.intro.json</c>）的读写。
///
/// <para>【旧数据】文件不存在、而项目 meta 里还有旧的 <c>Intro</c> 文本时，
/// 读出来先当作一个「故事简介」分类；用户一改就会随保存落成新文件。</para>
///
/// <para>【读写不抛】介绍是辅助内容；文件读坏了当成没有介绍，不拦页面。</para>
/// </summary>
internal sealed class ProjectIntroService
{
    private const string ToolsFolderName = "Tools";
    private const string FileName = "project.intro.json";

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

    /// <summary>读取介绍文档；没有新文件时把旧 <c>Intro</c> 文本当「故事简介」返回。</summary>
    public ProjectIntroDocument Load(ProjectInfo project)
    {
        LastLoadWarning = null;
        var path = GetPath(project);
        if (File.Exists(path))
        {
            var result = ProjectDataRecoveryService.ReadJson<ProjectIntroDocument>(
                path,
                ProjectDataRecoveryService.GetRecoveryFolderPath(project),
                "项目介绍",
                JsonOptions);
            if (result.Warning is not null)
            {
                LastLoadWarning = result.Warning;
                ToolboxLog.Warn(result.Warning);
                return new ProjectIntroDocument();
            }

            return result.Value is not null ? Normalize(result.Value) : new ProjectIntroDocument();

        }

        if (!string.IsNullOrWhiteSpace(project.Intro))
        {
            return new ProjectIntroDocument
            {
                Sections =
                [
                    new ProjectIntroSection
                    {
                        Title = "故事简介",
                        Body = project.Intro.Trim()
                    }
                ]
            };
        }

        return new ProjectIntroDocument();
    }

    /// <summary>整份覆盖写（先写临时文件再替换）。返回 false 表示这次没写进去。</summary>
    public bool Save(ProjectInfo project, ProjectIntroDocument document)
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
            ToolboxLog.Warn($"项目介绍保存失败：{path}", error);
            return false;
        }
    }

    private static ProjectIntroDocument Normalize(ProjectIntroDocument document)
    {
        var result = new ProjectIntroDocument
        {
            Version = Math.Max(1, document.Version),
            Summary = document.Summary ?? string.Empty,
            Sections = []
        };

        if (document.Sections is null)
        {
            return result;
        }

        foreach (var section in document.Sections)
        {
            if (section is null)
            {
                continue;
            }

            result.Sections.Add(new ProjectIntroSection
            {
                Title = section.Title ?? string.Empty,
                Body = section.Body ?? string.Empty
            });
        }

        return result;
    }
}
