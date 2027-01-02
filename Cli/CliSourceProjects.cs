using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>识别并保护源工程与可运行打包目录，避免自动整理拆散或改动其内部结构。</summary>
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

    /// <summary>
    /// 可运行打包：Unreal 打包构建（Engine + 项目主 exe/Manifest）、
    /// 以及带 Unity *_Data 或 Godot .pck 的同目录可执行文件。
    /// </summary>
    public static bool IsPackagedBuildDirectory(string directory)
    {
        try
        {
            var options = new EnumerationOptions
            {
                AttributesToSkip = 0,
                IgnoreInaccessible = true
            };
            var info = new DirectoryInfo(directory);
            return IsPackagedBuildLayout(
                info.EnumerateFiles("*", options).Select(file => file.Name),
                info.EnumerateDirectories("*", options).Select(folder => folder.Name));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool IsProtectedDirectory(string directory) =>
        IsProjectDirectory(directory) || IsPackagedBuildDirectory(directory);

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

    public static bool LooksLikePackagedBuildEntries(IEnumerable<string> entryNames)
    {
        var files = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var directories = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        static string Combine(string prefix, string name) =>
            prefix.Length == 0 ? name : $"{prefix}/{name}";

        void RegisterDirectory(string prefix, string name)
        {
            if (!directories.TryGetValue(prefix, out var children))
            {
                children = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                directories[prefix] = children;
            }

            children.Add(name);
            var childPrefix = Combine(prefix, name);
            if (!directories.ContainsKey(childPrefix))
            {
                directories[childPrefix] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        foreach (var raw in entryNames)
        {
            var normalized = raw.Replace('\\', '/');
            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                continue;
            }

            var isDirectory = normalized.EndsWith('/');
            var directoryCount = isDirectory ? segments.Length : segments.Length - 1;
            var prefix = string.Empty;
            for (var index = 0; index < directoryCount; index++)
            {
                RegisterDirectory(prefix, segments[index]);
                prefix = Combine(prefix, segments[index]);
            }

            if (isDirectory)
            {
                continue;
            }

            if (!files.TryGetValue(prefix, out var names))
            {
                names = new List<string>();
                files[prefix] = names;
            }

            names.Add(segments[^1]);
        }

        foreach (var directory in files.Keys.Concat(directories.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!files.TryGetValue(directory, out var names))
            {
                names = new List<string>();
            }

            if (!directories.TryGetValue(directory, out var children))
            {
                children = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            if (IsPackagedBuildLayout(names, children))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>递归查找受保护的源工程/可运行打包根目录；不会进入归档目录，找到后也不再进入其内部。</summary>
    public static HashSet<string> FindProtectedRoots(string sourceRoot)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(sourceRoot, roots);
        return roots;
    }

    public static bool IsInsideProtectedBundle(string directoryPath, string sourceRoot)
    {
        var current = TrimDirectory(Path.GetFullPath(directoryPath));
        var root = TrimDirectory(Path.GetFullPath(sourceRoot));
        while (true)
        {
            if (IsProtectedDirectory(current))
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
        if (IsProtectedDirectory(directory))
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

    private static bool IsPackagedBuildLayout(
        IEnumerable<string> files,
        IEnumerable<string> directories)
    {
        var fileNames = files as IReadOnlyCollection<string> ?? files.ToArray();
        var directoryNames = directories as IReadOnlyCollection<string> ?? directories.ToArray();
        var hasExecutable = fileNames.Any(name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        var hasManifest = fileNames.Any(name =>
            name.StartsWith("Manifest_", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        var hasEngine = directoryNames.Any(name =>
            string.Equals(name, "Engine", StringComparison.OrdinalIgnoreCase));
        var hasUnityData = directoryNames.Any(name =>
            name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase));
        var hasPck = fileNames.Any(name => name.EndsWith(".pck", StringComparison.OrdinalIgnoreCase));
        return (hasEngine && (hasExecutable || hasManifest)) ||
               (hasExecutable && (hasUnityData || hasPck));
    }

    private static string TrimDirectory(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
