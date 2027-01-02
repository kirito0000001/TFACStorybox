using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>源文件区里可单独调用的清理动作：空目录与 macOS 垃圾。</summary>
internal static class SourceCleanupCommands
{
    public static CliResult EmptyClean(CliInvocation invocation)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source empty clean");
        return SourceTidyCommands.EmptyClean(scope, directoryScope, invocation.Apply);
    }

    public static CliResult JunkClean(CliInvocation invocation)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source junk clean");
        return JunkClean(scope, directoryScope, invocation.Apply);
    }

    internal static CliResult JunkClean(
        CliSourceScope scope,
        CliSourceDirectoryScope directoryScope,
        bool apply)
    {
        var protectedRoots = CliSourceProjects.FindProtectedRoots(directoryScope.FullPath);
        var items = new List<CliSourceMutationItem>();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };

        void Walk(string directory)
        {
            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory)
                    .EnumerateFileSystemInfos("*", options)
                    .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"清理 macOS 垃圾时无法读取目录：{directory}", error);
                items.Add(new CliSourceMutationItem
                {
                    Path = scope.GetRelativePath(directory),
                    FullPath = directory,
                    IsDirectory = true,
                    Status = "skipped",
                    Reason = "read_failed",
                    Error = error.Message
                });
                return;
            }

            foreach (var entry in entries)
            {
                var relativePath = scope.GetRelativePath(entry.FullName);
                if (CliSourceProjects.IsUnderAny(entry.FullName, protectedRoots) ||
                    SourceFileRules.IsInsideArchive(relativePath))
                {
                    continue;
                }

                if (entry is DirectoryInfo directoryInfo)
                {
                    if (string.Equals(directoryInfo.Name, "__MACOSX", StringComparison.OrdinalIgnoreCase))
                    {
                        items.Add(new CliSourceMutationItem
                        {
                            Path = relativePath,
                            FullPath = entry.FullName,
                            IsDirectory = true,
                            Status = "planned"
                        });
                    }
                    else
                    {
                        Walk(entry.FullName);
                    }

                    continue;
                }

                if (string.Equals(entry.Name, ".DS_Store", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.StartsWith("._", StringComparison.Ordinal))
                {
                    items.Add(new CliSourceMutationItem
                    {
                        Path = relativePath,
                        FullPath = entry.FullName,
                        IsDirectory = false,
                        Status = "planned"
                    });
                }
            }
        }

        Walk(directoryScope.FullPath);

        if (apply)
        {
            foreach (var item in items.Where(item => item.Status == "planned"))
            {
                try
                {
                    if (item.IsDirectory == true)
                    {
                        RecycleBinUtility.DeleteDirectory(item.FullPath);
                    }
                    else
                    {
                        RecycleBinUtility.DeleteFile(item.FullPath);
                    }

                    item.Status = "applied";
                    ToolboxLog.Info($"清理 macOS 垃圾：{item.Path}（移入回收站）");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    item.Status = "failed";
                    item.Error = error.Message;
                    ToolboxLog.Warn($"清理 macOS 垃圾失败：{item.Path}", error);
                }
            }
        }

        var planned = items.Count(item => item.Status == "planned");
        var applied = items.Count(item => item.Status == "applied");
        var skipped = items.Count(item => item.Status == "skipped");
        var failed = items.Count(item => item.Status == "failed");
        var summary = new
        {
            Total = items.Count,
            Planned = planned,
            Applied = applied,
            Skipped = skipped,
            Failed = failed
        };

        var data = CliSourceSupport.BaseData(scope);
        data["path"] = directoryScope.RelativePath;
        data["directory"] = directoryScope.FullPath;
        data["applied"] = apply;
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine("source junk clean：清理 macOS 垃圾（移入回收站）");
        text.AppendLine(apply ? "模式：应用" : "模式：预览（加 --apply 才清理）");
        if (directoryScope.RelativePath.Length > 0)
        {
            text.AppendLine($"范围：{directoryScope.RelativePath}");
        }

        if (items.Count == 0)
        {
            text.AppendLine("没有发现 macOS 垃圾。");
        }

        foreach (var item in items)
        {
            var error = string.IsNullOrEmpty(item.Error) ? string.Empty : $"：{item.Error}";
            switch (item.Status)
            {
                case "planned":
                    text.AppendLine($"[计划] {item.Path}");
                    break;
                case "applied":
                    text.AppendLine($"[完成] {item.Path}");
                    break;
                case "failed":
                    text.AppendLine($"[失败] {item.Path}{error}");
                    break;
                case "skipped":
                    text.AppendLine($"[跳过] {item.Path}{error}");
                    break;
            }
        }

        text.AppendLine(
            $"合计 {items.Count} 项：计划 {planned}，已处理 {applied}，跳过 {skipped}，失败 {failed}。");

        return new CliResult
        {
            ExitCode = planned > 0 || skipped > 0 || failed > 0 ? 1 : 0,
            Text = text.ToString(),
            Data = data
        };
    }
}
