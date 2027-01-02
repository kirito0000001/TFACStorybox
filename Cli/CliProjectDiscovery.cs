using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace GalExcleTools.Cli;

/// <summary>桌面端 settings.json 中与项目发现有关的字段。</summary>
internal sealed class CliWorkspaceSettings
{
    public string? ProjectRootPath { get; set; }

    public string? LastProjectPath { get; set; }
}

/// <summary>
/// 读取桌面端保存的工作区和当前项目。CLI 不猜测工作区路径，也不扫描磁盘找项目。
/// </summary>
internal static class CliProjectDiscovery
{
    private const string DefaultWorkspaceRoot = @"D:\GalExcelProject";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string SettingsFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GalExcleTools",
        "settings.json");

    public static CliWorkspaceSettings LoadSettings()
    {
        if (!File.Exists(SettingsFilePath))
        {
            throw new CliException(
                "settings_not_found",
                $"找不到桌面端设置：{SettingsFilePath}。先打开一次桌面端并选择项目，或直接给 --project <项目目录>。");
        }

        try
        {
            var settings = JsonSerializer.Deserialize<CliWorkspaceSettings>(
                File.ReadAllText(SettingsFilePath),
                JsonOptions);
            return settings ?? new CliWorkspaceSettings();
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw new CliException(
                "settings_invalid",
                $"读取桌面端设置失败：{SettingsFilePath}\n{error.Message}");
        }
    }

    public static string GetWorkspaceRoot(CliWorkspaceSettings settings) =>
        string.IsNullOrWhiteSpace(settings.ProjectRootPath)
            ? DefaultWorkspaceRoot
            : settings.ProjectRootPath.Trim();

    public static string RequireCurrentProjectPath(CliWorkspaceSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.LastProjectPath))
        {
            throw new CliException(
                "current_project_not_set",
                $"桌面端设置里没有记录上次打开的项目：{SettingsFilePath}。可用 `galex project list` 查看工作区项目。");
        }

        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.LastProjectPath));
        if (!Directory.Exists(path))
        {
            throw new CliException(
                "current_project_not_found",
                $"桌面端上次打开的项目目录不存在：{path}。可用 `galex project list` 或直接给 --project。");
        }

        if (!File.Exists(Path.Combine(path, "Tools", "project.meta.json")))
        {
            throw new CliException(
                "current_project_invalid",
                $"桌面端上次打开的位置不是可识别的项目（缺少 Tools/project.meta.json）：{path}。");
        }

        return path;
    }

    public static IReadOnlyList<string> FindWorkspaceProjects(string workspaceRoot)
    {
        var projects = new List<string>();
        if (!Directory.Exists(workspaceRoot))
        {
            return projects;
        }

        foreach (var directory in new DirectoryInfo(workspaceRoot).EnumerateDirectories())
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tools", "project.meta.json")))
            {
                projects.Add(directory.FullName);
            }
        }

        projects.Sort(StringComparer.OrdinalIgnoreCase);
        return projects;
    }
}
