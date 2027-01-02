using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal static class SourceTreeCommands
{
    private const int DefaultDepth = 2;
    private const int MaxDepth = 16;

    public static CliResult Execute(CliInvocation invocation)
    {
        CliSourceSupport.RejectApply(invocation, "source tree");
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var relativePath = CliSourceScope.NormalizeRelative(invocation.Path);
        var fullPath = scope.ResolveFullPath(relativePath);
        if (File.Exists(fullPath))
        {
            throw new CliException("not_a_directory", $"--path 指向的是文件而不是目录：{relativePath}");
        }

        if (!Directory.Exists(fullPath))
        {
            throw new CliException("path_not_found", $"源文件目录不存在：{relativePath}");
        }

        relativePath = scope.GetRelativePath(fullPath);
        var maxDepth = ParseDepth(invocation.Depth);
        var items = new List<SourceTreeItem>();
        var scopeExtensions = new Dictionary<string, ExtensionTally>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };

        (int Files, int Directories, long Bytes) Walk(string directory, int depth)
        {
            List<FileInfo> files;
            List<DirectoryInfo> directories;
            try
            {
                var info = new DirectoryInfo(directory);
                files = info.EnumerateFiles("*", options)
                    .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                directories = info.EnumerateDirectories("*", options)
                    .OrderBy(child => child.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"统计源文件目录时无法读取：{directory}", error);
                files = new List<FileInfo>();
                directories = new List<DirectoryInfo>();
            }

            var directExtensions = new Dictionary<string, ExtensionTally>(StringComparer.OrdinalIgnoreCase);
            long directBytes = 0;
            foreach (var file in files)
            {
                long length;
                try
                {
                    length = file.Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                directBytes += length;
                var extension = NormalizeExtension(file.Name);
                AddTally(directExtensions, extension, length);
                AddTally(scopeExtensions, extension, length);
            }

            var totalFiles = files.Count;
            var totalDirectories = directories.Count;
            var totalBytes = directBytes;
            foreach (var child in directories)
            {
                var childStats = Walk(child.FullName, depth + 1);
                totalFiles += childStats.Files;
                totalDirectories += childStats.Directories;
                totalBytes += childStats.Bytes;
            }

            if (depth <= maxDepth)
            {
                items.Add(new SourceTreeItem
                {
                    Name = new DirectoryInfo(directory).Name,
                    Path = scope.GetRelativePath(directory),
                    Depth = depth,
                    DirectFileCount = files.Count,
                    DirectDirectoryCount = directories.Count,
                    TotalFiles = totalFiles,
                    TotalDirectories = totalDirectories,
                    TotalBytes = totalBytes,
                    Extensions = ToExtensionList(directExtensions)
                });
            }

            return (totalFiles, totalDirectories, totalBytes);
        }

        var root = Walk(fullPath, 0);
        items.Sort((left, right) => string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase));
        var extensionList = ToExtensionList(scopeExtensions);
        var summary = new
        {
            DisplayedDirectories = items.Count,
            TotalDirectories = root.Directories,
            TotalFiles = root.Files,
            TotalBytes = root.Bytes
        };

        var data = CliSourceSupport.BaseData(scope);
        data["path"] = relativePath;
        data["directory"] = fullPath;
        data["depth"] = maxDepth;
        data["items"] = items;
        data["extensions"] = extensionList;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine("source tree：目录概览（只读）");
        text.AppendLine($"范围：{(relativePath.Length == 0 ? "（根目录）" : relativePath)}");
        text.AppendLine(
            $"显示深度：{maxDepth}；共 {summary.TotalDirectories} 个子目录、{summary.TotalFiles} 个文件、"
            + $"总大小 {FileSystemUtility.FormatFileSize(summary.TotalBytes)}。");
        foreach (var item in items)
        {
            var indent = new string(' ', item.Depth * 2);
            var extensions = item.Extensions.Count == 0
                ? string.Empty
                : "  " + string.Join(" ", item.Extensions.Select(pair => $"{pair.Extension}×{pair.Files}"));
            text.AppendLine(
                $"{indent}{item.Name}/  文件 {item.TotalFiles}（直属 {item.DirectFileCount}）"
                + $"  子目录 {item.TotalDirectories}  大小 {FileSystemUtility.FormatFileSize(item.TotalBytes)}"
                + extensions);
        }

        if (extensionList.Count > 0)
        {
            text.AppendLine("扩展名汇总：");
            foreach (var extension in extensionList.Take(12))
            {
                text.AppendLine(
                    $"  {extension.Extension} × {extension.Files}  {FileSystemUtility.FormatFileSize(extension.Bytes)}");
            }

            if (extensionList.Count > 12)
            {
                text.AppendLine($"  ……另有 {extensionList.Count - 12} 种扩展名");
            }
        }

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static int ParseDepth(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultDepth;
        }

        if (!int.TryParse(raw, out var depth) || depth < 0 || depth > MaxDepth)
        {
            throw new CliUsageException($"--depth 必须是 0~{MaxDepth} 的整数。");
        }

        return depth;
    }

    private static string NormalizeExtension(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(extension) ? "(无扩展名)" : extension.ToLowerInvariant();
    }

    private static void AddTally(
        Dictionary<string, ExtensionTally> tallies,
        string extension,
        long bytes)
    {
        if (!tallies.TryGetValue(extension, out var tally))
        {
            tally = new ExtensionTally { Extension = extension };
            tallies[extension] = tally;
        }

        tally.Files++;
        tally.Bytes += bytes;
    }

    private static List<ExtensionTally> ToExtensionList(Dictionary<string, ExtensionTally> tallies) =>
        tallies.Values
            .OrderByDescending(tally => tally.Files)
            .ThenByDescending(tally => tally.Bytes)
            .ThenBy(tally => tally.Extension, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private sealed class ExtensionTally
    {
        public string Extension { get; init; } = string.Empty;

        public int Files { get; set; }

        public long Bytes { get; set; }
    }

    private sealed class SourceTreeItem
    {
        public string Name { get; init; } = string.Empty;

        public string Path { get; init; } = string.Empty;

        public int Depth { get; init; }

        public int DirectFileCount { get; init; }

        public int DirectDirectoryCount { get; init; }

        public int TotalFiles { get; init; }

        public int TotalDirectories { get; init; }

        public long TotalBytes { get; init; }

        public IReadOnlyList<ExtensionTally> Extensions { get; init; } = [];
    }
}
