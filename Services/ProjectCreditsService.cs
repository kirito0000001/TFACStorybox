using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 制作人员文档（<c>Tools/project.credits.json</c>）的读写。
///
/// <para>【旧数据】文件不存在、而项目 meta 里还有旧的 <c>Credits</c> 文本时，
/// 读出来先当作一个「制作人员」分类；用户一改就会随保存落成新文件。</para>
///
/// <para>【读写不抛】制作人员是辅助内容；文件读坏了先备份原文件（<see cref="ProjectDataRecoveryService"/>），
/// 本次按空名单继续，并在 <see cref="LastLoadWarning"/> 留给界面提示。</para>
/// </summary>
internal sealed class ProjectCreditsService
{
    private const string FileName = "project.credits.json";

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

    /// <summary>读取制作人员文档；没有新文件时把旧 <c>Credits</c> 文本当「制作人员」分类返回。</summary>
    public ProjectCreditsDocument Load(ProjectInfo project)
    {
        LastLoadWarning = null;
        var result = ProjectJsonFile.Read<ProjectCreditsDocument>(project, FileName, "制作人员", JsonOptions);
        if (result.Warning is not null)
        {
            LastLoadWarning = result.Warning;
            ToolboxLog.Warn(result.Warning, result.Error);
            return new ProjectCreditsDocument();
        }

        if (result.FileExists)
        {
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
        return ProjectJsonFile.Save(project, FileName, "制作人员", Normalize(document), JsonOptions);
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
