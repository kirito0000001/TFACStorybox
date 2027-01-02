using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal static class SourceArchiveCommands
{
    public static CliResult List(CliInvocation invocation)
    {
        CliSourceSupport.RejectApply(invocation, "source archive list");
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source archive list");
        var scan = CliSourceArchives.Scan(
            scope,
            directoryScope.FullPath,
            CliSourceProjects.FindProtectedRoots(directoryScope.FullPath));

        var extractable = scan.Items.Count(item => item.Status == "ready");
        var external = scan.Items.Count(item => item.Status == "external_tool_required");
        var invalid = scan.Items.Count(item => item.Status == "invalid_archive");
        var packagedBuilds = scan.Items.Count(item => item.PackagedBuild == true);
        var summary = new
        {
            Total = scan.Items.Count,
            Extractable = extractable,
            SourceProjects = scan.Items.Count(item => item.SourceProject == true),
            PackagedBuilds = packagedBuilds,
            ExternalToolRequired = external,
            Invalid = invalid
        };

        var data = CliSourceSupport.BaseData(scope);
        data["path"] = directoryScope.RelativePath;
        data["directory"] = directoryScope.FullPath;
        data["items"] = scan.Items;
        data["summary"] = summary;
        data["warnings"] = scan.Warnings;

        var text = new StringBuilder();
        text.AppendLine("source archive list：压缩包清单（只读）");
        text.AppendLine($"范围：{(directoryScope.RelativePath.Length == 0 ? "（根目录）" : directoryScope.RelativePath)}");
        if (scan.Items.Count == 0)
        {
            text.AppendLine("没有发现压缩包。");
        }

        foreach (var item in scan.Items)
        {
            text.AppendLine(FormatListLine(item));
        }

        text.AppendLine(
            $"合计 {summary.Total} 个：可解压 {summary.Extractable}，需外部工具 {summary.ExternalToolRequired}，"
            + $"损坏 {summary.Invalid}；其中源工程压缩包 {summary.SourceProjects} 个，"
            + $"可运行打包 {summary.PackagedBuilds} 个。");
        if (summary.Extractable > 0)
        {
            text.AppendLine("ZIP 可解压到同名目录；运行 source archive extract --apply 才会解压并移走原压缩包。");
        }

        if (summary.ExternalToolRequired > 0)
        {
            text.AppendLine("RAR/7Z 等格式没有内置解压器：请按本机安装的解压软件处理，或参考 galex skill 的说明。");
        }

        AppendWarnings(text, scan.Warnings);

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    public static async Task<CliResult> ExtractAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var requestedRelativePath = CliSourceScope.NormalizeRelative(invocation.Path);
        var requestedFullPath = scope.ResolveFullPath(requestedRelativePath);
        CliSourceArchiveOutcome outcome;
        string pathDisplay;
        string? directoryFullPath;
        if (File.Exists(requestedFullPath))
        {
            var parentDirectory = Path.GetDirectoryName(requestedFullPath)
                ?? throw new CliException("path_invalid", $"无法取得压缩包的父目录：{requestedRelativePath}");
            var parentRelativePath = scope.GetRelativePath(parentDirectory);
            if (SourceFileRules.IsInsideArchive(parentRelativePath))
            {
                throw new CliException(
                    "archive_readonly",
                    $"「{WorkspacePathUtility.SourceArchiveFolderName}」是只读区域：{requestedRelativePath}");
            }

            if (CliSourceProjects.IsInsideProtectedBundle(parentDirectory, scope.RootPath))
            {
                throw new CliException(
                    "protected_bundle",
                    $"受保护的源工程或可运行打包目录不能自动整理：{parentRelativePath}");
            }

            var targetOverrideFullPath = ResolveExtractTargetOverride(scope, invocation);
            pathDisplay = scope.GetRelativePath(requestedFullPath);
            directoryFullPath = null;
            outcome = await CliSourceArchives
                .ExtractSelectedAsync(
                    scope,
                    requestedFullPath,
                    targetOverrideFullPath,
                    invocation.Merge,
                    invocation.Apply,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(invocation.Target))
            {
                throw new CliUsageException(
                    "`--target` 只能和 `--path` 指向的单个压缩包一起用；目录范围解压请用目标同名目录。");
            }

            var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source archive extract");
            pathDisplay = directoryScope.RelativePath;
            directoryFullPath = directoryScope.FullPath;
            outcome = await CliSourceArchives
                .ExtractAsync(scope, directoryScope, invocation.Apply, invocation.Merge, cancellationToken)
                .ConfigureAwait(false);
        }

        var planned = outcome.Items.Count(item => item.Status == "planned");
        var applied = outcome.Items.Count(item => item.Status == "applied");
        var failed = outcome.Items.Count(item => item.Status == "failed");
        var external = outcome.Items.Count(item => item.Status == "external_tool_required");
        var invalid = outcome.Items.Count(item => item.Status == "invalid_archive");
        var removalFailed = outcome.Items.Count(item => item.Status == "applied" && item.ArchiveRemoved == false);
        var sourceProjects = outcome.Items.Count(item => item.SourceProject == true);
        var packagedBuilds = outcome.Items.Count(item => item.PackagedBuild == true);
        var summary = new
        {
            Total = outcome.Items.Count,
            Planned = planned,
            Applied = applied,
            Failed = failed,
            ExternalToolRequired = external,
            Invalid = invalid,
            SourceProjects = sourceProjects,
            PackagedBuilds = packagedBuilds,
            ArchiveRemovalFailed = removalFailed,
            Truncated = outcome.Truncated
        };
        var unresolved = planned + failed + external + invalid + removalFailed;

        var data = CliSourceSupport.BaseData(scope);
        data["path"] = pathDisplay;
        if (directoryFullPath is not null)
        {
            data["directory"] = directoryFullPath;
        }
        data["applied"] = invocation.Apply;
        data["merge"] = invocation.Merge;
        data["items"] = outcome.Items;
        data["summary"] = summary;
        data["warnings"] = outcome.Warnings;

        var text = new StringBuilder();
        text.AppendLine("source archive extract：解压源文件压缩包");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才解压）");
        text.AppendLine(directoryFullPath is null
            ? $"压缩包：{pathDisplay}"
            : $"范围：{(pathDisplay.Length == 0 ? "（根目录）" : pathDisplay)}");
        if (invocation.Merge)
        {
            text.AppendLine(
                "合并模式：目标同名目录存在时合并；相同内容跳过，不同内容或文件/目录冲突自动追加序号，不覆盖已有文件。");
        }

        if (outcome.Items.Count == 0)
        {
            text.AppendLine("没有发现压缩包。");
        }

        foreach (var item in outcome.Items)
        {
            text.AppendLine(FormatExtractLine(item));
        }

        text.AppendLine(
            $"合计 {summary.Total} 个：计划 {summary.Planned}，完成 {summary.Applied}，失败 {summary.Failed}，"
            + $"需外部工具 {summary.ExternalToolRequired}，损坏 {summary.Invalid}。");
        if (summary.SourceProjects > 0)
        {
            text.AppendLine(
                $"其中源工程压缩包 {summary.SourceProjects} 个：整包解压，后续命名和查重不会改动其内部。");
        }

        if (summary.PackagedBuilds > 0)
        {
            text.AppendLine(
                $"其中可运行打包 {summary.PackagedBuilds} 个：整包解压，后续命名和查重不会改动其内部。");
        }

        if (!invocation.Apply && outcome.Items.Count > 0)
        {
            text.AppendLine(directoryFullPath is null
                ? "预览基于当前磁盘状态；单个压缩包只处理当前包，其中嵌套的压缩包需要另行处理。"
                : "预览基于当前磁盘状态；解压出的内容在 --apply 时会继续处理其中的嵌套压缩包。");
        }

        if (summary.ExternalToolRequired > 0)
        {
            text.AppendLine("仍有需外部工具的压缩包：rar/7z/tar 等请用本机解压软件处理，ZIP 可继续用本命令。");
        }

        if (summary.ArchiveRemovalFailed > 0)
        {
            text.AppendLine("有压缩包已解压但原文件未能移入回收站，请检查占用或权限。");
        }

        if (outcome.Truncated)
        {
            text.AppendLine("嵌套压缩包轮次达到上限，后续压缩包没有继续解压。");
        }

        AppendWarnings(text, outcome.Warnings);

        return new CliResult
        {
            ExitCode = unresolved > 0 || outcome.Truncated ? 1 : 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static string? ResolveExtractTargetOverride(
        CliSourceScope scope,
        CliInvocation invocation)
    {
        if (string.IsNullOrWhiteSpace(invocation.Target))
        {
            return null;
        }

        var relativePath = CliSourceScope.NormalizeRelative(invocation.Target);
        if (relativePath.Length == 0)
        {
            throw new CliUsageException("`--target` 不能是源文件根目录。");
        }

        var fullPath = scope.ResolveFullPath(relativePath);
        if (SourceFileRules.IsInsideArchive(relativePath))
        {
            throw new CliException(
                "archive_readonly",
                $"「{WorkspacePathUtility.SourceArchiveFolderName}」是只读区域：{relativePath}");
        }

        if (SourceFileTaxonomy.IsFixedCategory(relativePath))
        {
            throw new CliException("target_forbidden", $"不能把压缩包直接解到固定的第一层大类：{relativePath}");
        }

        if (CliSourceProjects.IsInsideProtectedBundle(fullPath, scope.RootPath))
        {
            throw new CliException(
                "protected_bundle",
                $"受保护的源工程或可运行打包目录不能作为解压目标：{relativePath}");
        }

        if (File.Exists(fullPath))
        {
            throw new CliException("target_not_directory", $"解压目标不是目录：{relativePath}");
        }

        if (Directory.Exists(fullPath))
        {
            if (!invocation.Merge)
            {
                throw new CliException(
                    "target_exists",
                    $"解压目标目录已存在：{relativePath}；加 --merge 合并，或指定另一个目标。");
            }
        }
        else
        {
            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
            {
                throw new CliException("parent_not_found", $"解压目标的父目录不存在：{relativePath}");
            }
        }

        return fullPath;
    }

    public static CliResult Inspect(CliInvocation invocation)
    {
        CliSourceSupport.RejectApply(invocation, "source archive inspect");
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var relativePath = CliSourceSupport.RequirePath(invocation, "source archive inspect");
        var fullPath = scope.ResolveFullPath(relativePath);
        if (Directory.Exists(fullPath))
        {
            throw new CliException("not_a_file", $"`--path` 必须指向一个压缩包文件：{relativePath}");
        }

        if (!File.Exists(fullPath))
        {
            throw new CliException("file_not_found", $"压缩包不存在：{relativePath}");
        }

        string? targetRelativePath = null;
        string? targetFullPath = null;
        var targetExists = false;
        if (!string.IsNullOrWhiteSpace(invocation.Target))
        {
            targetRelativePath = CliSourceScope.NormalizeRelative(invocation.Target);
            if (targetRelativePath.Length == 0)
            {
                throw new CliUsageException("`--target` 不能是源文件根目录。");
            }

            targetFullPath = scope.ResolveFullPath(targetRelativePath);
            if (File.Exists(targetFullPath))
            {
                throw new CliException("not_a_directory", $"`--target` 指向的是文件而不是目录：{targetRelativePath}");
            }

            targetExists = Directory.Exists(targetFullPath);
        }

        var inspection = CliSourceArchives.Inspect(
            fullPath,
            targetFullPath is null ? null : Path.GetFileName(targetFullPath));
        var fileEntries = inspection.Entries.Where(entry => !entry.IsDirectory).ToList();

        static string TopLevelOf(string path)
        {
            var separator = path.IndexOf('/');
            return separator < 0 ? "(根目录)" : path[..separator];
        }

        static string ExtensionOf(string path)
        {
            var extension = Path.GetExtension(path);
            return string.IsNullOrEmpty(extension) ? "(无扩展名)" : extension.ToLowerInvariant();
        }

        var topLevel = fileEntries
            .GroupBy(entry => TopLevelOf(entry.Path), StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                name = group.Key,
                files = group.Count(),
                bytes = group.Sum(entry => entry.Size)
            })
            .OrderByDescending(group => group.files)
            .ThenByDescending(group => group.bytes)
            .ThenBy(group => group.name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var extensions = fileEntries
            .GroupBy(entry => ExtensionOf(entry.Path), StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                extension = group.Key,
                files = group.Count(),
                bytes = group.Sum(entry => entry.Size)
            })
            .OrderByDescending(group => group.files)
            .ThenByDescending(group => group.bytes)
            .ThenBy(group => group.extension, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var sampleEntries = fileEntries
            .Take(20)
            .Select(entry => new { path = entry.Path, size = entry.Size })
            .ToList();
        var targetFileCount = 0;
        var compared = false;
        var newFileCount = 0;
        var sameSizeCount = 0;
        var differentSizeCount = 0;
        var pathConflictCount = 0;
        var targetOnlyFileCount = 0;
        var newFileSamples = new List<string>();
        var differentSizeSamples = new List<string>();
        var pathConflictSamples = new List<string>();
        if (targetRelativePath is not null)
        {
            var targetFiles = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (targetExists)
            {
                foreach (var file in new DirectoryInfo(targetFullPath!).EnumerateFiles(
                             "*",
                             new EnumerationOptions
                             {
                                 RecurseSubdirectories = true,
                                 IgnoreInaccessible = true,
                                 AttributesToSkip = 0
                             }))
                {
                    var relative = Path.GetRelativePath(targetFullPath!, file.FullName).Replace('\\', '/');
                    targetFiles[relative] = file.Length;
                }
            }

            targetFileCount = targetFiles.Count;
            if (inspection.Status == "ready")
            {
                compared = true;
                var archivePaths = fileEntries
                    .Select(entry => entry.Path)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in fileEntries)
                {
                    if (targetFiles.TryGetValue(entry.Path, out var targetSize))
                    {
                        if (targetSize == entry.Size)
                        {
                            sameSizeCount++;
                        }
                        else
                        {
                            differentSizeCount++;
                            if (differentSizeSamples.Count < 12)
                            {
                                differentSizeSamples.Add(entry.Path);
                            }
                        }

                        continue;
                    }

                    if (targetExists)
                    {
                        var targetItemPath = Path.GetFullPath(Path.Combine(
                            targetFullPath!,
                            entry.Path.Replace('/', Path.DirectorySeparatorChar)));
                        if (SourceFileRules.IsSameOrUnder(targetItemPath, targetFullPath!) &&
                            Directory.Exists(targetItemPath))
                        {
                            pathConflictCount++;
                            if (pathConflictSamples.Count < 12)
                            {
                                pathConflictSamples.Add(entry.Path);
                            }

                            continue;
                        }
                    }

                    newFileCount++;
                    if (newFileSamples.Count < 12)
                    {
                        newFileSamples.Add(entry.Path);
                    }
                }

                targetOnlyFileCount = targetFiles.Keys.Count(key => !archivePaths.Contains(key));
            }
        }

        var data = CliSourceSupport.BaseData(scope);
        data["path"] = relativePath;
        data["fullPath"] = fullPath;
        data["format"] = inspection.Format;
        data["supported"] = inspection.Supported;
        data["status"] = inspection.Status;
        data["sourceProject"] = inspection.SourceProject;
        data["packagedBuild"] = inspection.PackagedBuild;
        data["fileCount"] = inspection.FileCount;
        data["totalBytes"] = inspection.TotalBytes;
        data["junkEntries"] = inspection.JunkEntries;
        data["topLevel"] = topLevel;
        data["extensions"] = extensions;
        data["sampleEntries"] = sampleEntries;
        if (inspection.Error is not null)
        {
            data["archiveError"] = inspection.Error;
        }

        if (targetRelativePath is not null)
        {
            data["target"] = new
            {
                path = targetRelativePath,
                fullPath = targetFullPath,
                exists = targetExists,
                fileCount = targetFileCount
            };
        }

        if (compared)
        {
            data["comparison"] = new
            {
                newFiles = newFileCount,
                sameNameSameSize = sameSizeCount,
                sameNameDifferentSize = differentSizeCount,
                pathConflicts = pathConflictCount,
                targetOnlyFiles = targetOnlyFileCount,
                newFileSamples,
                differentSizeSamples,
                pathConflictSamples,
                hashChecked = false
            };
        }

        var text = new StringBuilder();
        text.AppendLine("source archive inspect：压缩包内容检查（只读）");
        text.AppendLine($"压缩包：{relativePath}");
        var statusText = inspection.Status switch
        {
            "ready" => "可读取",
            "invalid_archive" => "损坏",
            "external_tool_required" => "需外部工具",
            _ => inspection.Status
        };
        text.AppendLine(
            $"格式：{inspection.Format.ToUpperInvariant()}；状态：{statusText}");
        if (inspection.Status == "ready")
        {
            text.AppendLine(
                $"文件：{inspection.FileCount ?? 0}；忽略 macOS 垃圾：{inspection.JunkEntries} 项；"
                + $"解压后大小：{FileSystemUtility.FormatFileSize(inspection.TotalBytes ?? 0)}");
            if (topLevel.Count > 0)
            {
                text.AppendLine("顶层内容：");
                foreach (var group in topLevel.Take(12))
                {
                    var label = group.name == "(根目录)" ? group.name : $"{group.name}/";
                    text.AppendLine(
                        $"  {label}  文件 {group.files}，{FileSystemUtility.FormatFileSize(group.bytes)}");
                }

                if (topLevel.Count > 12)
                {
                    text.AppendLine($"  ……另有 {topLevel.Count - 12} 个顶层目录/文件");
                }
            }

            if (extensions.Count > 0)
            {
                text.AppendLine("扩展名：");
                foreach (var group in extensions.Take(10))
                {
                    text.AppendLine(
                        $"  {group.extension} × {group.files}，{FileSystemUtility.FormatFileSize(group.bytes)}");
                }

                if (extensions.Count > 10)
                {
                    text.AppendLine($"  ……另有 {extensions.Count - 10} 种扩展名");
                }
            }

            if (sampleEntries.Count > 0)
            {
                text.AppendLine("文件样例：");
                foreach (var entry in sampleEntries.Take(10))
                {
                    text.AppendLine($"  {entry.path}  [{FileSystemUtility.FormatFileSize(entry.size)}]");
                }
            }
        }
        else if (inspection.Status == "invalid_archive")
        {
            text.AppendLine($"无法读取：{inspection.Error}");
        }
        else
        {
            text.AppendLine("该格式没有内置解析器；请用本机解压软件查看内容。");
        }

        if (targetRelativePath is not null)
        {
            text.AppendLine(
                $"对比目标：{targetRelativePath}（{(targetExists ? "存在" : "不存在")}，文件 {targetFileCount} 个）");
            if (compared)
            {
                text.AppendLine(
                    $"按路径与大小比较：新增 {newFileCount}，同名同大小 {sameSizeCount}，"
                    + $"同名不同大小 {differentSizeCount}，路径冲突 {pathConflictCount}，"
                    + $"目标额外文件 {targetOnlyFileCount}。");
                AppendSampleList(text, "新增样例", newFileSamples);
                AppendSampleList(text, "同名不同大小样例", differentSizeSamples);
                AppendSampleList(text, "路径冲突样例", pathConflictSamples);
                text.AppendLine(
                    "注意：只比较路径和大小，不校验文件内容；--merge 解压时会确认内容，相同则跳过，冲突则追加序号。");
            }
            else
            {
                text.AppendLine("当前无法读取压缩包内容，因此未做内容对比。");
            }
        }

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static void AppendSampleList(StringBuilder text, string label, IReadOnlyList<string> samples)
    {
        if (samples.Count == 0)
        {
            return;
        }

        text.AppendLine($"{label}：");
        foreach (var sample in samples)
        {
            text.AppendLine($"  {sample}");
        }
    }

    private static string FormatListLine(CliSourceArchiveItem item)
    {
        var flags = new List<string> { CliSourceArchives.FormatText(item) };
        if (item.SourceProject == true)
        {
            flags.Add("源工程");
        }

        if (item.PackagedBuild == true)
        {
            flags.Add("可运行打包");
        }

        if (item.Entries is { } entries)
        {
            flags.Add($"{entries} 个文件");
        }

        var target = string.IsNullOrEmpty(item.TargetPath) ? string.Empty : $" → {item.TargetPath}";
        var line = $"{CliSourceArchives.StatusText(item.Status)} {item.Path}{target} [{string.Join("；", flags)}]";
        if (!string.IsNullOrEmpty(item.Error))
        {
            line += $"：{item.Error}";
        }

        return line;
    }

    private static string FormatExtractLine(CliSourceArchiveItem item)
    {
        var flags = new List<string> { CliSourceArchives.FormatText(item) };
        if (item.SourceProject == true)
        {
            flags.Add("源工程");
        }

        if (item.PackagedBuild == true)
        {
            flags.Add("可运行打包");
        }

        if (item.MergeExisting)
        {
            flags.Add("合并到已有目录");
        }

        if (item.ArchiveRemoved == true)
        {
            flags.Add("原压缩包已移入回收站");
        }
        else if (item.ArchiveRemoved == false)
        {
            flags.Add("原压缩包仍在");
        }

        var target = string.IsNullOrEmpty(item.TargetPath) ? string.Empty : $" → {item.TargetPath}";
        var line = $"{CliSourceArchives.StatusText(item.Status)} {item.Path}{target} [{string.Join("；", flags)}]";
        if (item.AddedFiles is { } addedFiles)
        {
            line += $"（新增 {addedFiles}；跳过重复 {item.SkippedDuplicateFiles ?? 0}；重名改序 {item.RenamedConflictFiles ?? 0}）";
        }

        if (!string.IsNullOrEmpty(item.Error))
        {
            line += $"：{item.Error}";
        }

        return line;
    }

    private static void AppendWarnings(StringBuilder text, IReadOnlyList<string> warnings)
    {
        foreach (var warning in warnings)
        {
            text.AppendLine($"提示：{warning}");
        }
    }
}
