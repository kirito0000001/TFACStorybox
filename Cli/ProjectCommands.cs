using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal static class ProjectCommands
{
    public static CliResult Execute(CliInvocation invocation)
    {
        var subcommand = string.Join(" ", invocation.Command.Skip(1));
        if (subcommand.Length == 0)
        {
            throw new CliUsageException("缺少 project 子命令。用 `galex project --help` 查看可用命令。");
        }

        return subcommand switch
        {
            "current" => Current(invocation),
            "list" => List(invocation),
            _ => throw new CliUsageException(
                $"不认识的 project 子命令：{subcommand}。用 `galex project --help` 查看可用命令。")
        };
    }

    private static CliResult Current(CliInvocation invocation)
    {
        RejectApply(invocation, "project current");
        var settings = CliProjectDiscovery.LoadSettings();
        var projectPath = CliProjectDiscovery.RequireCurrentProjectPath(settings);
        var project = CliProject.Load(projectPath);
        var info = project.Info;
        var workspaceRoot = CliProjectDiscovery.GetWorkspaceRoot(settings);
        var sourceRoot = WorkspacePathUtility.GetProjectSourceFileFolderPath(info);

        var data = new Dictionary<string, object?>
        {
            ["project"] = info.Path,
            ["projectName"] = info.Name,
            ["projectCode"] = info.Code,
            ["folderName"] = info.FolderName,
            ["sourceRoot"] = sourceRoot,
            ["workspaceRoot"] = workspaceRoot,
            ["settingsPath"] = CliProjectDiscovery.SettingsFilePath
        };

        var text = new StringBuilder();
        text.AppendLine("当前项目（来自桌面端设置）");
        text.AppendLine($"项目：{info.Name}（{info.Code}）");
        text.AppendLine($"目录：{info.Path}");
        text.AppendLine($"工作区：{workspaceRoot}");
        text.AppendLine($"源文件：{sourceRoot}");
        text.AppendLine("把上面的项目目录传给其它命令的 --project。");

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static CliResult List(CliInvocation invocation)
    {
        RejectApply(invocation, "project list");
        var settings = CliProjectDiscovery.LoadSettings();
        var workspaceRoot = CliProjectDiscovery.GetWorkspaceRoot(settings);
        if (!Directory.Exists(workspaceRoot))
        {
            throw new CliException("workspace_not_found", $"工作区目录不存在：{workspaceRoot}");
        }

        var currentPath = string.IsNullOrWhiteSpace(settings.LastProjectPath)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.LastProjectPath));
        var projects = new List<ProjectListItem>();
        var warnings = new List<string>();
        foreach (var projectPath in CliProjectDiscovery.FindWorkspaceProjects(workspaceRoot))
        {
            try
            {
                var project = CliProject.Load(projectPath);
                var info = project.Info;
                projects.Add(new ProjectListItem(
                    info.Name,
                    info.Code,
                    info.Path,
                    info.FolderName,
                    WorkspacePathUtility.GetProjectSourceFileFolderPath(info),
                    info.LastEditedAt,
                    string.Equals(info.Path, currentPath, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception error) when (error is CliException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{projectPath}：{error.Message}");
            }
        }

        var data = new Dictionary<string, object?>
        {
            ["workspaceRoot"] = workspaceRoot,
            ["settingsPath"] = CliProjectDiscovery.SettingsFilePath,
            ["currentProject"] = currentPath,
            ["items"] = projects,
            ["warnings"] = warnings,
            ["summary"] = new
            {
                Total = projects.Count,
                Warnings = warnings.Count
            }
        };

        var text = new StringBuilder();
        text.AppendLine("工作区项目（来自桌面端设置）");
        text.AppendLine($"工作区：{workspaceRoot}");
        if (projects.Count == 0)
        {
            text.AppendLine("没有找到可识别的项目。");
        }

        var current = projects.FirstOrDefault(project => project.IsCurrent);
        if (current is not null)
        {
            text.AppendLine($"当前项目：{current.Name}");
        }

        foreach (var project in projects)
        {
            var currentMark = project.IsCurrent ? "[当前] " : string.Empty;
            text.AppendLine($"  {currentMark}{project.Name}（{project.Code}）  {project.Path}");
        }

        if (current is null && !string.IsNullOrWhiteSpace(currentPath))
        {
            text.AppendLine($"当前项目（不在工作区项目中）：{currentPath}");
        }

        foreach (var warning in warnings)
        {
            text.AppendLine($"提示：{warning}");
        }

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static void RejectApply(CliInvocation invocation, string commandName)
    {
        if (invocation.Apply)
        {
            throw new CliUsageException($"`{commandName}` 是只读命令，不能加 --apply。");
        }
    }

    private sealed record ProjectListItem(
        string Name,
        string Code,
        string Path,
        string FolderName,
        string SourceRoot,
        DateTime LastEditedAt,
        bool IsCurrent);
}
