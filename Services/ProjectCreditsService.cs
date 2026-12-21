using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 制作人员文档（<c>Tools/project.credits.json</c>）的读写。
///
/// <para>【旧数据】文件不存在、而项目 meta 里还有旧的 <c>Credits</c> 文本时，
/// 读出来先当作一个「制作人员」分类；用户一改就会随保存落成新文件。</para>
///
/// <para>【读写不抛】制作人员是辅助内容；文件读坏了当成没有名单，不拦页面。</para>
/// </summary>
internal sealed class ProjectCreditsService
{
    private const string ToolsFolderName = "Tools";
    private const string FileName = "project.credits.json";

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

    /// <summary>读取制作人员文档；没有新文件时把旧 <c>Credits</c> 文本当「制作人员」分类返回。</summary>
    public ProjectCreditsDocument Load(ProjectInfo project)
    {
        LastLoadWarning = null;
        var path = GetPath(project);
        if (File.Exists(path))
        {
            var result = ProjectDataRecoveryService.ReadJson<ProjectCreditsDocument>(
                path,
                ProjectDataRecoveryService.GetRecoveryFolderPath(project),
                "制作人员",
                JsonOptions);
            if (result.Warning is not null)
            {
                LastLoadWarning = result.Warning;
                ToolboxLog.Warn(result.Warning);
                return new ProjectCreditsDocument();
            }

            return result.Value is not null ? Normalize(result.Value) : new ProjectCreditsDocument();
        }

        if (!string.IsNullOrWhiteSpace(project.Credits))
        {
            return new ProjectCreditsDocument
            {
                Sections =
                [
                    new ProjectCreditsSection
                    {
                        Title = "制作人员",
                        Names = project.Credits.Trim()
                    }
                ]
            };
        }

        return new ProjectCreditsDocument();
    }

    /// <summary>整份覆盖写（先写临时文件再替换）。返回 false 表示这次没写进去。</summary>
    public bool Save(ProjectInfo project, ProjectCreditsDocument document)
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
            ToolboxLog.Warn($"制作人员保存失败：{path}", error);
            return false;
        }
    }

    private static ProjectCreditsDocument Normalize(ProjectCreditsDocument document)
    {
        var result = new ProjectCreditsDocument
        {
            Version = Math.Max(1, document.Version),
            MainCreators = document.MainCreators ?? string.Empty,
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

            result.Sections.Add(new ProjectCreditsSection
            {
                Title = section.Title ?? string.Empty,
                Names = section.Names ?? string.Empty
            });
        }

        return result;
    }
}
