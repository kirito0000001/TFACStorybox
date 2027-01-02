using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>源文件命令的路径边界：所有相对路径都相对 Assets/源文件 根目录。</summary>
internal sealed class CliSourceScope
{
    public CliSourceScope(CliProject project)
    {
        Project = project;
        RootPath = WorkspacePathUtility.GetProjectSourceFileFolderPath(project.Info);
    }

    public CliProject Project { get; }

    public string RootPath { get; }

    public bool RootExists => Directory.Exists(RootPath);

    public string ArchivePath => Path.Combine(RootPath, WorkspacePathUtility.SourceArchiveFolderName);

    public string LegacyArchivePath => Path.Combine(RootPath, WorkspacePathUtility.LegacySourceArchiveFolderName);

    public static string NormalizeRelative(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        if (Path.IsPathRooted(trimmed) || trimmed.StartsWith('/') || trimmed.StartsWith('\\'))
        {
            throw new CliUsageException("--path / --target 必须是相对 Assets/源文件 的路径。");
        }

        var segments = trimmed.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is "." or ".."))
        {
            throw new CliUsageException("--path / --target 不能包含 . 或 .. 路径段。");
        }

        return string.Join('/', segments);
    }

    public string ResolveFullPath(string relativePath)
    {
        var fullPath = relativePath.Length == 0
            ? RootPath
            : Path.GetFullPath(Path.Combine(
                RootPath,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));

        if (!SourceFileRules.IsSameOrUnder(fullPath, RootPath))
        {
            throw new CliException("path_outside_source", $"路径不在源文件目录内：{relativePath}");
        }

        return fullPath;
    }

    public string GetRelativePath(string fullPath) => SourceFileRules.GetRelativePath(RootPath, fullPath);

    public void EnsureRootExists()
    {
        if (!RootExists)
        {
            throw new CliException("source_root_not_found", $"源文件目录不存在：{RootPath}");
        }
    }

    public void EnsureWritable(string relativePath)
    {
        if (SourceFileRules.IsInsideArchive(relativePath))
        {
            throw new CliException(
                "archive_readonly",
                $"「{WorkspacePathUtility.SourceArchiveFolderName}」是只读区域：{relativePath}");
        }
    }
}

internal sealed class CliSourceEntry
{
    public string Name { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string FullPath { get; set; } = string.Empty;

    public string Kind { get; set; } = "file";

    public long? Size { get; set; }

    public bool Locked { get; set; }

    public bool Archive { get; set; }

    public bool ReadOnly { get; set; }
}

internal sealed class CliSourceMutationItem
{
    public string Path { get; set; } = string.Empty;

    public string FullPath { get; set; } = string.Empty;

    public string? NewName { get; set; }

    public string? TargetPath { get; set; }

    public string? TargetFullPath { get; set; }

    public bool? IsDirectory { get; set; }

    public string Status { get; set; } = "planned";

    public string? Reason { get; set; }

    public string? Error { get; set; }
}

internal sealed record CliSourceDirectoryScope(string RelativePath, string FullPath);

internal static class CliSourceSupport
{
    public static CliSourceScope LoadScope(CliInvocation invocation) =>
        new(CliProject.Load(invocation.RequireProject()));

    public static void RejectApply(CliInvocation invocation, string commandName)
    {
        if (invocation.Apply)
        {
            throw new CliUsageException($"`{commandName}` 是只读命令，不能加 --apply。");
        }
    }

    public static string RequirePath(CliInvocation invocation, string commandName, bool requireNonRoot = true)
    {
        if (string.IsNullOrWhiteSpace(invocation.Path))
        {
            if (requireNonRoot)
            {
                throw new CliUsageException($"{commandName} 缺少 --path <相对路径>。");
            }

            return string.Empty;
        }

        var relativePath = CliSourceScope.NormalizeRelative(invocation.Path);
        if (requireNonRoot && relativePath.Length == 0)
        {
            throw new CliUsageException($"{commandName} 的 --path 不能是源文件根目录。");
        }

        return relativePath;
    }

    public static string RequireName(CliInvocation invocation, string commandName)
    {
        if (string.IsNullOrWhiteSpace(invocation.Name))
        {
            throw new CliUsageException($"{commandName} 缺少 --name <新名称>。");
        }

        var name = invocation.Name.Trim();
        if (!SourceFileRules.IsValidName(name))
        {
            throw new CliUsageException($"名称不合法：{invocation.Name}。不能包含路径分隔符或 Windows 非法字符，也不能以点或空格结尾。");
        }

        return name;
    }

    public static string RequireTarget(CliInvocation invocation, string commandName)
    {
        if (string.IsNullOrWhiteSpace(invocation.Target))
        {
            throw new CliUsageException($"{commandName} 缺少 --target <目标目录>。");
        }

        var relativePath = CliSourceScope.NormalizeRelative(invocation.Target);
        if (relativePath.Length == 0)
        {
            throw new CliUsageException($"{commandName} 的 --target 不能是源文件根目录。");
        }

        return relativePath;
    }

    public static Dictionary<string, object?> BaseData(CliSourceScope scope) =>
        new()
        {
            ["project"] = scope.Project.RootPath,
            ["projectName"] = scope.Project.Info.Name,
            ["projectCode"] = scope.Project.Info.Code,
            ["sourceRoot"] = scope.RootPath
        };

    public static bool IsProtectedGroup(
        DuplicateGroup group,
        IReadOnlyCollection<string> protectedRoots)
    {
        return group.Files.Any(file =>
            file.IsSourceSide && CliSourceProjects.IsUnderAny(file.FullPath, protectedRoots));
    }

    /// <summary>一组重复的源文件侧是否全部位于指定目录范围内。</summary>
    public static bool IsGroupWithinScope(DuplicateGroup group, string scopeFullPath) =>
        group.Files
            .Where(file => file.IsSourceSide)
            .All(file => SourceFileRules.IsSameOrUnder(file.FullPath, scopeFullPath));

    /// <summary>
    /// 解析可选 --path 目录范围（默认源文件根）。归档、源工程和文件路径都会被拒绝。
    /// </summary>
    public static CliSourceDirectoryScope ResolveDirectoryScope(
        CliSourceScope scope,
        CliInvocation invocation,
        string commandName)
    {
        var relativePath = CliSourceScope.NormalizeRelative(invocation.Path);
        var fullPath = scope.ResolveFullPath(relativePath);
        if (File.Exists(fullPath))
        {
            throw new CliException("not_a_directory", $"{commandName} 的 --path 指向的是文件而不是目录：{relativePath}");
        }

        if (!Directory.Exists(fullPath))
        {
            throw new CliException("path_not_found", $"源文件目录不存在：{relativePath}");
        }

        relativePath = scope.GetRelativePath(fullPath);
        if (SourceFileRules.IsInsideArchive(relativePath))
        {
            throw new CliException(
                "archive_readonly",
                $"「{WorkspacePathUtility.SourceArchiveFolderName}」是只读区域：{relativePath}");
        }

        if (CliSourceProjects.IsInsideProtectedBundle(fullPath, scope.RootPath))
        {
            throw new CliException(
                "protected_bundle",
                $"受保护的源工程或可运行打包目录不能自动整理：{relativePath}");
        }

        return new CliSourceDirectoryScope(relativePath, fullPath);
    }
}
