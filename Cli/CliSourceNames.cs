using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>一次命名规整的范围计划；跳过或冲突项也保留在 Items 中供报告。</summary>
internal sealed class CliSourceNamePlan
{
    public List<CliSourceMutationItem> Items { get; } = new();

    public int ProtectedBundleCount { get; set; }
}

/// <summary>
/// 源文件命名的保守清理：保留中文、大小写和扩展名，只处理空白、控制/格式字符、
/// Windows 非法字符和结尾点；重名自动加序号，不覆盖。
/// </summary>
internal static class CliSourceNames
{
    public static string? Normalize(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var text = name.Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }

                continue;
            }

            if (char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
            {
                continue;
            }

            builder.Append(Array.IndexOf(invalidChars, ch) >= 0 ? '_' : ch);
        }

        var normalized = builder.ToString().TrimEnd(' ', '.');
        if (normalized.Length == 0 || !SourceFileRules.IsValidName(normalized))
        {
            return null;
        }

        return normalized;
    }

    public static CliSourceNamePlan BuildPlan(
        CliSourceScope scope,
        CliSourceDirectoryScope directoryScope,
        IReadOnlyCollection<string> protectedRoots)
    {
        var plan = new CliSourceNamePlan();
        var plannedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reservedNames = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<CliSourceMutationItem>();

        void AddSkipped(string fullPath, string relativePath, string? desiredName, bool isDirectory, string reason, string? error = null)
        {
            plan.Items.Add(new CliSourceMutationItem
            {
                Path = relativePath,
                FullPath = fullPath,
                NewName = desiredName,
                IsDirectory = isDirectory,
                Status = "skipped",
                Reason = reason,
                Error = error
            });
        }

        void Walk(string directory)
        {
            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory)
                    .EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 })
                    .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"扫描源文件命名时无法读取目录：{directory}", error);
                AddSkipped(
                    directory,
                    scope.GetRelativePath(directory),
                    null,
                    true,
                    "read_failed",
                    error.Message);
                return;
            }

            foreach (var entry in entries)
            {
                var isDirectory = entry is DirectoryInfo;
                var relativePath = scope.GetRelativePath(entry.FullName);

                if (isDirectory && protectedRoots.Contains(entry.FullName))
                {
                    plan.ProtectedBundleCount++;
                    continue;
                }

                if (SourceFileRules.IsInsideArchive(relativePath))
                {
                    continue;
                }

                var plannedName = entry.Name;
                var canRename = !(isDirectory && SourceFileRules.IsLockedFolder(relativePath));
                if (canRename)
                {
                    var normalized = Normalize(entry.Name);
                    if (normalized is null)
                    {
                        AddSkipped(entry.FullName, relativePath, null, isDirectory, "invalid_name");
                    }
                    else if (!string.Equals(normalized, entry.Name, StringComparison.Ordinal))
                    {
                        if (!reservedNames.TryGetValue(directory, out var reserved))
                        {
                            reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            reservedNames[directory] = reserved;
                        }

                        var uniqueName = GetUniqueName(directory, normalized, isDirectory, reserved);
                        var item = new CliSourceMutationItem
                        {
                            Path = relativePath,
                            FullPath = entry.FullName,
                            NewName = uniqueName,
                            IsDirectory = isDirectory,
                            Status = "planned"
                        };
                        plan.Items.Add(item);
                        candidates.Add(item);
                        plannedName = uniqueName;
                    }
                }

                plannedNames[entry.FullName] = plannedName;
                if (isDirectory)
                {
                    Walk(entry.FullName);
                }
            }
        }

        Walk(directoryScope.FullPath);

        foreach (var candidate in candidates)
        {
            var targetRelativePath = BuildFinalRelativePath(scope, candidate.FullPath, plannedNames);
            candidate.TargetPath = targetRelativePath;
            candidate.TargetFullPath = Path.Combine(
                scope.RootPath,
                targetRelativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        plan.Items.Sort((left, right) =>
            string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase));
        return plan;
    }

    public static void Apply(CliSourceNamePlan plan)
    {
        var operations = plan.Items
            .Where(item => item.Status == "planned")
            .OrderByDescending(item => PathDepth(item.FullPath))
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var item in operations)
        {
            var sourcePath = item.FullPath;
            var isDirectory = Directory.Exists(sourcePath);
            var isFile = File.Exists(sourcePath);
            if (!isDirectory && !isFile)
            {
                item.Status = "failed";
                item.Error = "源项目已不存在";
                continue;
            }

            if (string.IsNullOrEmpty(item.NewName))
            {
                item.Status = "failed";
                item.Error = "缺少新名称";
                continue;
            }

            var parent = Path.GetDirectoryName(sourcePath);
            if (string.IsNullOrEmpty(parent))
            {
                item.Status = "failed";
                item.Error = "无法取得父目录";
                continue;
            }

            var targetPath = Path.Combine(parent, item.NewName);
            if (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                item.Status = "failed";
                item.Error = "目标名称已存在";
                continue;
            }

            try
            {
                if (isDirectory)
                {
                    Directory.Move(sourcePath, targetPath);
                }
                else
                {
                    File.Move(sourcePath, targetPath);
                }

                item.Status = "applied";
                ToolboxLog.Info($"源文件改名：{item.Path} → {item.TargetPath}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                item.Status = "failed";
                item.Error = error.Message;
                ToolboxLog.Warn($"源文件改名失败：{item.Path}", error);
            }
        }
    }

    public static string ReasonText(string? reason) =>
        reason switch
        {
            "invalid_name" => "规整后为空或不合法",
            "read_failed" => "无法读取目录",
            _ => "已跳过"
        };

    private static string GetUniqueName(
        string directory,
        string desiredName,
        bool isDirectory,
        HashSet<string> reservedNames)
    {
        if (!reservedNames.Contains(desiredName) &&
            !File.Exists(Path.Combine(directory, desiredName)) &&
            !Directory.Exists(Path.Combine(directory, desiredName)))
        {
            reservedNames.Add(desiredName);
            return desiredName;
        }

        var stem = desiredName;
        var extension = string.Empty;
        if (!isDirectory)
        {
            stem = Path.GetFileNameWithoutExtension(desiredName);
            extension = Path.GetExtension(desiredName);
            if (string.IsNullOrEmpty(stem))
            {
                stem = desiredName;
                extension = string.Empty;
            }
        }

        for (var index = 2; index < int.MaxValue; index++)
        {
            var candidate = isDirectory
                ? $"{desiredName}_{index}"
                : $"{stem}_{index}{extension}";
            if (reservedNames.Contains(candidate) ||
                File.Exists(Path.Combine(directory, candidate)) ||
                Directory.Exists(Path.Combine(directory, candidate)))
            {
                continue;
            }

            reservedNames.Add(candidate);
            return candidate;
        }

        throw new IOException($"无法为「{desiredName}」找到不重名的名字。");
    }

    private static string BuildFinalRelativePath(
        CliSourceScope scope,
        string originalFullPath,
        IReadOnlyDictionary<string, string> plannedNames)
    {
        var relativePath = scope.GetRelativePath(originalFullPath);
        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = scope.RootPath;
        var finalSegments = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            finalSegments.Add(plannedNames.TryGetValue(current, out var plannedName) ? plannedName : segment);
        }

        return string.Join('/', finalSegments);
    }

    private static int PathDepth(string fullPath) =>
        fullPath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries).Length;
}
