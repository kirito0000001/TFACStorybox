using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal static class SourceTidyCommands
{
    public static async Task<CliResult> TidyAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        if (invocation.Files.Count > 0 ||
            !string.IsNullOrWhiteSpace(invocation.Name) ||
            !string.IsNullOrWhiteSpace(invocation.Target))
        {
            throw new CliUsageException(
                "`source tidy` 不接受 --file/--name/--target；局部整理用 --path <相对目录>。");
        }

        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source tidy");
        var stepInvocation = invocation.WithApply(invocation.Apply);
        var steps = new List<TidyStep>
        {
            new("source.archive.extract", await SourceArchiveCommands.ExtractAsync(stepInvocation, cancellationToken).ConfigureAwait(false)),
            new("source.junk.clean", SourceCleanupCommands.JunkClean(scope, directoryScope, invocation.Apply)),
            new("source.name.fix", SourceNameCommands.Fix(stepInvocation)),
            new("source.duplicate.clean", await SourceWriteCommands.DuplicateCleanAsync(stepInvocation, cancellationToken).ConfigureAwait(false)),
            new("source.empty.clean", EmptyClean(scope, directoryScope, invocation.Apply, invocation.KeepEmpty))
        };
        var unresolvedSteps = steps.Count(step => step.Result.ExitCode != 0);
        var stepData = steps.Select(step => new Dictionary<string, object?>
        {
            ["command"] = step.Name,
            ["ok"] = step.Result.ExitCode == 0,
            ["exitCode"] = step.Result.ExitCode,
            ["data"] = step.Result.Data
        }).ToList();

        var data = CliSourceSupport.BaseData(scope);
        data["path"] = directoryScope.RelativePath;
        data["directory"] = directoryScope.FullPath;
        data["applied"] = invocation.Apply;
        data["steps"] = stepData;
        data["summary"] = new
        {
            Steps = steps.Count,
            UnresolvedSteps = unresolvedSteps
        };
        data["classification"] = new
        {
            automatic = false,
            note = "本命令只做解压、命名保守清理、去重和空目录清理，不自动分类；源工程和可运行打包目录整体保留。"
        };

        var text = new StringBuilder();
        text.AppendLine("source tidy：整理源文件区");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（不改文件；加 --apply 才写入）");
        text.AppendLine($"范围：{(directoryScope.RelativePath.Length == 0 ? "（根目录）" : directoryScope.RelativePath)}");
        text.AppendLine("只做解压、命名规整、去重和空目录清理，不自动分类；源工程和可运行打包目录整体保留。");
        if (!invocation.Apply)
        {
            text.AppendLine("预览基于当前磁盘状态；解压出的内容在 --apply 时会继续参与后续的命名、查重和空目录清理。");
        }

        text.AppendLine();
        for (var index = 0; index < steps.Count; index++)
        {
            text.AppendLine($"[{index + 1}/{steps.Count}] {steps[index].Name}");
            text.AppendLine(steps[index].Result.Text.TrimEnd());
            text.AppendLine();
        }

        text.AppendLine($"共 {steps.Count} 步；仍有 {unresolvedSteps} 步待处理或失败。");
        return new CliResult
        {
            ExitCode = unresolvedSteps == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    internal static CliResult EmptyClean(
        CliSourceScope scope,
        CliSourceDirectoryScope directoryScope,
        bool apply,
        bool keepEmpty = false)
    {
        if (keepEmpty)
        {
            var skipData = CliSourceSupport.BaseData(scope);
            skipData["path"] = directoryScope.RelativePath;
            skipData["directory"] = directoryScope.FullPath;
            skipData["applied"] = apply;
            skipData["items"] = Array.Empty<CliSourceMutationItem>();
            skipData["summary"] = new
            {
                Total = 0,
                Planned = 0,
                Applied = 0,
                Skipped = 0,
                Failed = 0
            };
            var skipText = new StringBuilder();
            skipText.AppendLine("source empty clean：已跳过（--keep-empty）");
            skipText.AppendLine(apply ? "模式：应用" : "模式：预览（加 --apply 才删除）");
            return new CliResult
            {
                ExitCode = 0,
                Text = skipText.ToString(),
                Data = skipData
            };
        }

        var protectedRoots = CliSourceProjects.FindProtectedRoots(directoryScope.FullPath);
        var items = new List<CliSourceMutationItem>();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };

        bool Visit(string directory)
        {
            var relativePath = scope.GetRelativePath(directory);
            var canRemoveSelf = !CliSourceProjects.IsUnderAny(directory, protectedRoots) &&
                               !SourceFileRules.IsInsideArchive(relativePath) &&
                               !SourceFileRules.IsLockedFolder(relativePath);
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
                ToolboxLog.Warn($"清理空目录时无法读取目录：{directory}", error);
                items.Add(new CliSourceMutationItem
                {
                    Path = relativePath,
                    FullPath = directory,
                    IsDirectory = true,
                    Status = "skipped",
                    Reason = "read_failed",
                    Error = error.Message
                });
                return false;
            }

            var allChildrenRemovable = true;
            var hasFile = false;
            foreach (var entry in entries)
            {
                if (entry is FileInfo)
                {
                    hasFile = true;
                    continue;
                }

                if (entry is not DirectoryInfo child)
                {
                    continue;
                }

                var childRelativePath = scope.GetRelativePath(child.FullName);
                if (CliSourceProjects.IsUnderAny(child.FullName, protectedRoots) ||
                    SourceFileRules.IsInsideArchive(childRelativePath))
                {
                    allChildrenRemovable = false;
                    continue;
                }

                if (!Visit(child.FullName))
                {
                    allChildrenRemovable = false;
                }
            }

            if (!canRemoveSelf || hasFile || !allChildrenRemovable)
            {
                return false;
            }

            items.Add(new CliSourceMutationItem
            {
                Path = relativePath,
                FullPath = directory,
                IsDirectory = true,
                Status = "planned"
            });
            return true;
        }

        List<DirectoryInfo> topDirectories;
        try
        {
            topDirectories = new DirectoryInfo(directoryScope.FullPath)
                .EnumerateDirectories("*", options)
                .OrderBy(directory => directory.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"清理空目录时无法读取整理范围：{directoryScope.FullPath}", error);
            topDirectories = new List<DirectoryInfo>();
            items.Add(new CliSourceMutationItem
            {
                Path = directoryScope.RelativePath,
                FullPath = directoryScope.FullPath,
                IsDirectory = true,
                Status = "skipped",
                Reason = "read_failed",
                Error = error.Message
            });
        }

        foreach (var directory in topDirectories)
        {
            if (CliSourceProjects.IsUnderAny(directory.FullName, protectedRoots) ||
                SourceFileRules.IsInsideArchive(scope.GetRelativePath(directory.FullName)))
            {
                continue;
            }

            Visit(directory.FullName);
        }

        if (apply)
        {
            foreach (var item in items.Where(item => item.Status == "planned"))
            {
                if (!Directory.Exists(item.FullPath))
                {
                    item.Status = "failed";
                    item.Error = "目录已不存在";
                    continue;
                }

                try
                {
                    Directory.Delete(item.FullPath, recursive: false);
                    item.Status = "applied";
                    ToolboxLog.Info($"清理空目录：{item.Path}");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    item.Status = "failed";
                    item.Error = error.Message;
                    ToolboxLog.Warn($"清理空目录失败：{item.Path}", error);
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
        text.AppendLine("source empty clean：清理空目录");
        text.AppendLine(apply ? "模式：应用" : "模式：预览（加 --apply 才删除）");
        if (directoryScope.RelativePath.Length > 0)
        {
            text.AppendLine($"范围：{directoryScope.RelativePath}");
        }
        if (items.Count == 0)
        {
            text.AppendLine("没有空目录需要清理。");
        }

        foreach (var item in items)
        {
            switch (item.Status)
            {
                case "planned":
                    text.AppendLine($"[计划] {item.Path}");
                    break;
                case "applied":
                    text.AppendLine($"[完成] {item.Path}");
                    break;
                case "failed":
                    text.AppendLine($"[失败] {item.Path}：{item.Error}");
                    break;
                case "skipped":
                    text.AppendLine($"[跳过] {item.Path}：{item.Error}");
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

    private sealed record TidyStep(string Name, CliResult Result);
}
