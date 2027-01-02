using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>识别并保护源工程目录/压缩包，避免自动整理拆散或改动工程内部结构。</summary>
internal static class CliSourceProjects
{
    private static readonly string[] ExactFileNames =
    [
        "project.godot",
        "Cargo.toml",
        "go.mod",
        "pyproject.toml",
        "package.json",
        "CMakeLists.txt",
        "Makefile",
        "composer.json",
        "Gemfile",
        "mix.exs",
        "pom.xml",
        "build.gradle",
        "build.gradle.kts",
        "settings.gradle",
        "settings.gradle.kts"
    ];

    private static readonly string[] FileExtensions =
    [
        ".uproject",
        ".uprojectdirs",
        ".sln",
        ".csproj",
        ".vcxproj",
        ".fsproj",
        ".vbproj",
        ".sublime-project",
        ".gemspec"
    ];

    private static readonly string[] FolderNames =
    [
        ".git",
        ".hg",
        ".svn",
        "ProjectSettings"
    ];

    public static bool IsProjectFileName(string name)
    {
        if (ExactFileNames.Any(marker => string.Equals(marker, name, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var extension = Path.GetExtension(name);
        return FileExtensions.Any(marker => string.Equals(marker, extension, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsProjectFolderName(string name) =>
        FolderNames.Any(marker => string.Equals(marker, name, StringComparison.OrdinalIgnoreCase));

    public static bool IsProjectDirectory(string directory)
    {
        try
        {
            var options = new EnumerationOptions
            {
                AttributesToSkip = 0,
                IgnoreInaccessible = true
            };
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", options))
            {
                if (IsProjectFileName(file.Name))
                {
                    return true;
                }
            }

            foreach (var folder in new DirectoryInfo(directory).EnumerateDirectories("*", options))
            {
                if (IsProjectFolderName(folder.Name))
                {
                    return true;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    public static bool LooksLikeProjectEntries(IEnumerable<string> entryNames)
    {
        foreach (var raw in entryNames)
        {
            var segments = raw
                .Replace('\\', '/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                continue;
            }

            for (var index = 0; index < segments.Length; index++)
            {
                var segment = segments[index];
                if (index < segments.Length - 1 && IsProjectFolderName(segment))
                {
                    return true;
                }

                if (index == segments.Length - 1 && IsProjectFileName(segment))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>递归查找源工程根目录；不会进入归档目录，找到后也不再进入其内部。</summary>
    public static HashSet<string> FindProjectRoots(string sourceRoot)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(sourceRoot, roots);
        return roots;
    }

    public static bool IsInsideProject(string directoryPath, string sourceRoot)
    {
        var current = TrimDirectory(Path.GetFullPath(directoryPath));
        var root = TrimDirectory(Path.GetFullPath(sourceRoot));
        while (true)
        {
            if (IsProjectDirectory(current))
            {
                return true;
            }

            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || !SourceFileRules.IsSameOrUnder(parent, root))
            {
                return false;
            }

            current = TrimDirectory(parent);
        }
    }

    public static bool IsUnderAny(string path, IReadOnlyCollection<string> roots)
    {
        foreach (var root in roots)
        {
            if (SourceFileRules.IsSameOrUnder(path, root))
            {
                return true;
            }
        }

        return false;
    }

    private static void Walk(string directory, HashSet<string> roots)
    {
        if (IsProjectDirectory(directory))
        {
            roots.Add(TrimDirectory(directory));
            return;
        }

        try
        {
            var options = new EnumerationOptions
            {
                AttributesToSkip = 0,
                IgnoreInaccessible = true
            };
            foreach (var subdirectory in new DirectoryInfo(directory).EnumerateDirectories("*", options))
            {
                if (SourceFileRules.IsArchiveFolderName(subdirectory.Name))
                {
                    continue;
                }

                Walk(subdirectory.FullName, roots);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string TrimDirectory(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
