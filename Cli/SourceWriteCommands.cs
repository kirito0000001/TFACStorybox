using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal static class SourceWriteCommands
{
    public static async Task<CliResult> ImportAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var targetRelative = CliSourceScope.NormalizeRelative(invocation.Path);
        scope.EnsureWritable(targetRelative);
        var targetFullPath = scope.ResolveFullPath(targetRelative);
        if (File.Exists(targetFullPath))
        {
            throw new CliException("target_not_directory", $"导入目标不是目录：{targetRelative}");
        }

        if (invocation.Files.Count == 0)
        {
            throw new CliUsageException("source import 至少需要一个 --file <本地文件或目录>。");
        }

        var sourcePaths = new List<string>();
        foreach (var raw in invocation.Files)
        {
            var fullPath = Path.GetFullPath(raw);
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                throw new CliException("file_not_found", $"要导入的文件或目录不存在：{raw}");
            }

            if (Directory.Exists(fullPath) && SourceFileRules.IsSameOrUnder(targetFullPath, fullPath))
            {
                throw new CliException("source_import_into_self", $"不能把目录导入到它自己或它的子目录里：{raw}");
            }

            sourcePaths.Add(fullPath);
        }

        var service = new SourceImportService();
        var plan = await service.PrepareImportAsync(sourcePaths, cancellationToken).ConfigureAwait(false);
        var plannedItems = plan.Entries.Select(entry => new
        {
            path = entry.Path,
            name = Path.GetFileName(entry.Path.TrimEnd(Path.DirectorySeparatorChar)),
            isDirectory = entry.IsDirectory,
            size = entry.Size
        }).ToList();

        var data = CliSourceSupport.BaseData(scope);
        data["targetPath"] = targetRelative;
        data["targetFullPath"] = targetFullPath;
        data["applied"] = invocation.Apply;
        data["items"] = plannedItems;

        if (!invocation.Apply)
        {
            data["failures"] = plan.Failures.Select(ToFailureReport).ToList();
            data["summary"] = new
            {
                Requested = sourcePaths.Count,
                Entries = plan.Entries.Count,
                Files = plan.TotalFileCount,
                Folders = plan.TotalFolderCount,
                Bytes = plan.TotalBytes,
                Failures = plan.Failures.Count
            };
            var text = new StringBuilder();
            AppendImportHeader(text, targetFullPath, applied: false);
            AppendImportLines(text, plannedItems.Select(item => new ImportLine(
                item.path,
                item.isDirectory ? "directory" : "file",
                item.size)).ToList());
            AppendFailures(text, plan.Failures);
            text.AppendLine(
                $"合计 {plan.Entries.Count} 项：文件 {plan.TotalFileCount}，文件夹 {plan.TotalFolderCount}，"
                + $"大小 {FileSystemUtility.FormatFileSize(plan.TotalBytes)}，枚举失败 {plan.Failures.Count}。");
            return new CliResult
            {
                ExitCode = plan.Entries.Count > 0 || plan.Failures.Count > 0 ? 1 : 0,
                Text = text.ToString(),
                Data = data
            };
        }

        var result = await service
            .ImportAsync(targetFullPath, plan, progress: null, cancellationToken)
            .ConfigureAwait(false);
        data["failures"] = result.Failures.Select(ToFailureReport).ToList();
        data["summary"] = new
        {
            Requested = sourcePaths.Count,
            ImportedFiles = result.FileCount,
            ImportedFolders = result.FolderCount,
            Failures = result.Failures.Count
        };

        var resultText = new StringBuilder();
        AppendImportHeader(resultText, targetFullPath, applied: true);
        AppendImportLines(resultText, plannedItems.Select(item => new ImportLine(
            item.path,
            item.isDirectory ? "directory" : "file",
            item.size)).ToList());
        AppendFailures(resultText, result.Failures);
        resultText.AppendLine(
            $"已导入 {result.FileCount} 个文件 / {result.FolderCount} 个文件夹，失败 {result.Failures.Count} 项。");
        if (result.HasImported)
        {
            ToolboxLog.Info($"源文件导入：{result.FileCount} 个文件 / {result.FolderCount} 个文件夹 → {targetFullPath}");
        }

        if (result.Failures.Count > 0)
        {
            ToolboxLog.Warn(
                $"源文件导入失败 {result.Failures.Count} 项："
                + string.Join("；", result.Failures.Take(5).Select(failure => $"{failure.Path}（{failure.Reason}）")));
        }

        return new CliResult
        {
            ExitCode = result.HasImported && result.Failures.Count == 0 ? 0 : 1,
            Text = resultText.ToString(),
            Data = data
        };
    }

    public static async Task<CliResult> DuplicateCleanAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source duplicate clean");
        var scanScope = directoryScope.RelativePath.Length == 0 ? null : directoryScope.FullPath;
        var service = new SourceDuplicateScanService();
        var groups = await service
            .ScanAsync(
                scope.Project.RootPath,
                progress: null,
                cancellationToken,
                sourceScopePath: scanScope)
            .ConfigureAwait(false);
        var inScopeGroups = groups
            .Where(group => CliSourceSupport.IsGroupWithinScope(group, directoryScope.FullPath))
            .ToList();
        var boundaryGroups = groups.Count - inScopeGroups.Count;
        var protectedRoots = CliSourceProjects.FindProtectedRoots(directoryScope.FullPath);
        var protectedGroups = inScopeGroups.Count(group =>
            CliSourceSupport.IsProtectedGroup(group, protectedRoots));
        var actionableGroups = inScopeGroups
            .Where(group => !CliSourceSupport.IsProtectedGroup(group, protectedRoots))
            .ToList();
        var targets = SourceDuplicateScanService.SelectClearTargets(actionableGroups);
        var items = targets.Select(target => new CliSourceMutationItem
        {
            Path = target.RelativePath.Replace('\\', '/'),
            FullPath = target.FullPath
        }).ToList();

        if (invocation.Apply && items.Count > 0)
        {
            try
            {
                RecycleBinUtility.DeleteAll(items.Select(item => item.FullPath).ToList());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn("清除源文件重复项时出现错误。", error);
            }

            foreach (var item in items)
            {
                if (File.Exists(item.FullPath))
                {
                    item.Status = "failed";
                    item.Error = "没有移走（可能被占用或无权限）";
                }
                else
                {
                    item.Status = "applied";
                }
            }
        }

        var result = MutationResult(
            invocation,
            scope,
            "source duplicate clean",
            "源文件查重清除",
            items);
        result.Data["path"] = directoryScope.RelativePath;
        result.Data["directory"] = directoryScope.FullPath;
        result.Data["scannedGroups"] = groups.Count;
        result.Data["inScopeGroups"] = inScopeGroups.Count;
        result.Data["boundaryGroups"] = boundaryGroups;
        result.Data["protectedGroups"] = protectedGroups;
        var notes = new List<string>();
        if (directoryScope.RelativePath.Length > 0)
        {
            notes.Add($"范围：{directoryScope.RelativePath}");
        }

        if (protectedGroups > 0)
        {
            notes.Add($"受保护目录：跳过 {protectedGroups} 组涉及源工程/可运行打包的重复，不改动其内部。");
        }

        if (boundaryGroups > 0)
        {
            notes.Add($"另有 {boundaryGroups} 组源文件跨出当前范围，不在本次清理范围。");
        }

        if (notes.Count > 0)
        {
            result = new CliResult
            {
                ExitCode = result.ExitCode,
                Text = result.Text.TrimEnd() + Environment.NewLine
                    + string.Join(Environment.NewLine, notes)
                    + Environment.NewLine,
                Data = result.Data
            };
        }

        return result;
    }

    public static CliResult MakeDirectory(CliInvocation invocation)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var relativePath = CliSourceSupport.RequirePath(invocation, "source mkdir");
        scope.EnsureWritable(relativePath);
        var segments = relativePath.Split('/');
        if (segments.Length + 1 > SourceFileRules.MaxDepth)
        {
            throw new CliException(
                "depth_limit",
                $"目录最多 {SourceFileRules.MaxDepth} 层（含「源文件」根目录）：{relativePath}");
        }

        if (!SourceFileRules.IsValidName(segments[^1]))
        {
            throw new CliUsageException($"名称不合法：{segments[^1]}");
        }

        var fullPath = scope.ResolveFullPath(relativePath);
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new CliException("path_exists", $"路径已存在：{relativePath}");
        }

        var parentRelative = segments.Length <= 1 ? string.Empty : string.Join('/', segments[..^1]);
        if (!Directory.Exists(scope.ResolveFullPath(parentRelative)))
        {
            throw new CliException("parent_not_found", $"父目录不存在：{parentRelative}");
        }

        var item = new CliSourceMutationItem { Path = relativePath, FullPath = fullPath };
        if (invocation.Apply)
        {
            try
            {
                Directory.CreateDirectory(fullPath);
                item.Status = "applied";
                ToolboxLog.Info($"新建源文件夹：{relativePath}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                item.Status = "failed";
                item.Error = error.Message;
            }
        }

        return MutationResult(invocation, scope, "source mkdir", "新建文件夹", [item]);
    }

    public static CliResult Rename(CliInvocation invocation)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var relativePath = CliSourceSupport.RequirePath(invocation, "source rename");
        scope.EnsureWritable(relativePath);
        var fullPath = scope.ResolveFullPath(relativePath);
        var isDirectory = Directory.Exists(fullPath);
        if (!isDirectory && !File.Exists(fullPath))
        {
            throw new CliException("path_not_found", $"源文件项目不存在：{relativePath}");
        }

        if (isDirectory && SourceFileRules.IsLockedFolder(relativePath))
        {
            throw new CliException("locked_folder", $"固定分类目录不能重命名：{relativePath}");
        }

        var newName = CliSourceSupport.RequireName(invocation, "source rename");
        var currentName = Path.GetFileName(fullPath);
        if (string.Equals(newName, currentName, StringComparison.Ordinal))
        {
            var unchanged = new CliSourceMutationItem
            {
                Path = relativePath,
                FullPath = fullPath,
                Status = "unchanged"
            };
            return MutationResult(invocation, scope, "source rename", "重命名", [unchanged]);
        }

        if (!isDirectory &&
            !string.Equals(Path.GetExtension(fullPath), Path.GetExtension(newName), StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException(
                "extension_change_not_allowed",
                $"重命名文件时不能改变扩展名：{Path.GetFileName(fullPath)} → {newName}");
        }

        var parent = Path.GetDirectoryName(fullPath)
            ?? throw new CliException("path_invalid", $"无法取得父目录：{relativePath}");
        var targetFullPath = Path.Combine(parent, newName);
        if (File.Exists(targetFullPath) || Directory.Exists(targetFullPath))
        {
            throw new CliException("target_exists", $"目标名称已存在：{newName}");
        }

        var targetRelative = scope.GetRelativePath(targetFullPath);
        var item = new CliSourceMutationItem
        {
            Path = relativePath,
            FullPath = fullPath,
            TargetPath = targetRelative,
            TargetFullPath = targetFullPath
        };
        if (invocation.Apply)
        {
            try
            {
                if (isDirectory)
                {
                    Directory.Move(fullPath, targetFullPath);
                }
                else
                {
                    File.Move(fullPath, targetFullPath);
                }

                item.Status = "applied";
                ToolboxLog.Info($"源文件重命名：{relativePath} → {targetRelative}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                item.Status = "failed";
                item.Error = error.Message;
            }
        }

        return MutationResult(invocation, scope, "source rename", "重命名", [item]);
    }

    public static CliResult Move(CliInvocation invocation)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var relativePath = CliSourceSupport.RequirePath(invocation, "source move");
        scope.EnsureWritable(relativePath);
        var fullPath = scope.ResolveFullPath(relativePath);
        var isDirectory = Directory.Exists(fullPath);
        if (!isDirectory && !File.Exists(fullPath))
        {
            throw new CliException("path_not_found", $"源文件项目不存在：{relativePath}");
        }

        if (isDirectory && SourceFileRules.IsLockedFolder(relativePath))
        {
            throw new CliException("locked_folder", $"固定分类目录不能移动：{relativePath}");
        }

        var targetRelative = CliSourceSupport.RequireTarget(invocation, "source move");
        scope.EnsureWritable(targetRelative);
        if (targetRelative.IndexOf('/') < 0 && SourceFileTaxonomy.IsFixedCategory(targetRelative))
        {
            throw new CliException("target_forbidden", $"不能移动到固定的第一层大类：{targetRelative}");
        }

        var targetFullPath = scope.ResolveFullPath(targetRelative);
        if (!Directory.Exists(targetFullPath))
        {
            throw new CliException("target_not_found", $"目标目录不存在：{targetRelative}");
        }

        if (isDirectory && SourceFileRules.IsSameOrUnder(targetFullPath, fullPath))
        {
            throw new CliException("move_into_self", $"不能移动到它自己或它的子目录：{relativePath}");
        }

        var name = Path.GetFileName(fullPath);
        var resultFullPath = Path.Combine(targetFullPath, name);
        if (File.Exists(resultFullPath) || Directory.Exists(resultFullPath))
        {
            throw new CliException("target_exists", $"目标目录里已有同名项：{targetRelative}/{name}");
        }

        var resultRelative = scope.GetRelativePath(resultFullPath);
        var item = new CliSourceMutationItem
        {
            Path = relativePath,
            FullPath = fullPath,
            TargetPath = resultRelative,
            TargetFullPath = resultFullPath
        };
        if (invocation.Apply)
        {
            try
            {
                if (isDirectory)
                {
                    Directory.Move(fullPath, resultFullPath);
                }
                else
                {
                    File.Move(fullPath, resultFullPath);
                }

                item.Status = "applied";
                ToolboxLog.Info($"源文件移动：{relativePath} → {resultRelative}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                item.Status = "failed";
                item.Error = error.Message;
            }
        }

        return MutationResult(invocation, scope, "source move", "移动", [item]);
    }

    public static CliResult Delete(CliInvocation invocation)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var relativePath = CliSourceSupport.RequirePath(invocation, "source delete");
        scope.EnsureWritable(relativePath);
        var fullPath = scope.ResolveFullPath(relativePath);
        var isDirectory = Directory.Exists(fullPath);
        if (!isDirectory && !File.Exists(fullPath))
        {
            throw new CliException("path_not_found", $"源文件项目不存在：{relativePath}");
        }

        if (isDirectory && SourceFileRules.IsLockedFolder(relativePath))
        {
            throw new CliException("locked_folder", $"固定分类目录不能删除：{relativePath}");
        }

        var item = new CliSourceMutationItem { Path = relativePath, FullPath = fullPath };
        if (invocation.Apply)
        {
            try
            {
                if (isDirectory)
                {
                    RecycleBinUtility.DeleteDirectory(fullPath);
                }
                else
                {
                    RecycleBinUtility.DeleteFile(fullPath);
                }

                item.Status = "applied";
                ToolboxLog.Info($"源文件删除：{relativePath}（移入回收站）");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                item.Status = "failed";
                item.Error = error.Message;
            }
        }

        return MutationResult(invocation, scope, "source delete", "移入回收站", [item]);
    }

    private static CliResult MutationResult(
        CliInvocation invocation,
        CliSourceScope scope,
        string commandName,
        string action,
        IReadOnlyList<CliSourceMutationItem> items)
    {
        var planned = items.Count(item => item.Status == "planned");
        var applied = items.Count(item => item.Status == "applied");
        var unchanged = items.Count(item => item.Status == "unchanged");
        var failed = items.Count(item => item.Status == "failed");
        var summary = new
        {
            Total = items.Count,
            Planned = planned,
            Applied = applied,
            Unchanged = unchanged,
            Failed = failed
        };

        var data = CliSourceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"{commandName}：{action}");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才写入）");
        if (items.Count == 0)
        {
            text.AppendLine("没有需要处理的项目。");
        }

        foreach (var item in items)
        {
            var target = string.IsNullOrEmpty(item.TargetPath) ? string.Empty : $" → {item.TargetPath}";
            var error = string.IsNullOrEmpty(item.Error) ? string.Empty : $"：{item.Error}";
            text.AppendLine($"{StatusText(item.Status)} {item.Path}{target}{error}");
        }

        text.AppendLine(
            $"合计 {items.Count} 项：计划 {planned}，已处理 {applied}，无变化 {unchanged}，失败 {failed}。");
        return new CliResult
        {
            ExitCode = planned > 0 || failed > 0 ? 1 : 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static string StatusText(string status) =>
        status switch
        {
            "planned" => "[计划]",
            "applied" => "[完成]",
            "failed" => "[失败]",
            "unchanged" => "[无变化]",
            _ => $"[{status}]"
        };

    private static object ToFailureReport(SourceImportFailure failure) =>
        new { path = failure.Path, reason = failure.Reason };

    private static void AppendImportHeader(StringBuilder text, string targetFullPath, bool applied)
    {
        text.AppendLine($"源文件导入：{targetFullPath}");
        text.AppendLine(applied ? "模式：应用" : "模式：预览（加 --apply 才写入）");
    }

    private static void AppendImportLines(StringBuilder text, IReadOnlyList<ImportLine> items)
    {
        foreach (var item in items)
        {
            var kind = item.Kind == "directory" ? "目录" : FileSystemUtility.FormatFileSize(item.Size);
            text.AppendLine($"{item.Path}  [{kind}]");
        }
    }

    private static void AppendFailures(StringBuilder text, IReadOnlyList<SourceImportFailure> failures)
    {
        if (failures.Count == 0)
        {
            return;
        }

        text.AppendLine($"枚举失败 {failures.Count} 项：");
        foreach (var failure in failures.Take(10))
        {
            text.AppendLine($"  {failure.Path}：{failure.Reason}");
        }
    }

    private sealed record ImportLine(string Path, string Kind, long Size);
}
