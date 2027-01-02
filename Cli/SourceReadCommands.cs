using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal static class SourceReadCommands
{
    public static CliResult Info(CliInvocation invocation)
    {
        CliSourceSupport.RejectApply(invocation, "source info");
        var scope = CliSourceSupport.LoadScope(invocation);
        var categoryReports = SourceFileTaxonomy.All.Select(category => new
        {
            name = category.Name,
            feedsGame = category.FeedsGame,
            locked = true,
            exists = Directory.Exists(Path.Combine(scope.RootPath, category.Name)),
            children = category.Children.Select(child => new
            {
                name = child.Name,
                feedsGame = child.FeedsGame,
                locked = true,
                exists = Directory.Exists(Path.Combine(scope.RootPath, category.Name, child.Name))
            }).ToList()
        }).ToList();

        var archive = new
        {
            path = scope.ArchivePath,
            exists = Directory.Exists(scope.ArchivePath),
            legacyPath = scope.LegacyArchivePath,
            legacyExists = Directory.Exists(scope.LegacyArchivePath),
            readOnly = true
        };

        var data = CliSourceSupport.BaseData(scope);
        data["sourceRootExists"] = scope.RootExists;
        data["maxDepth"] = SourceFileRules.MaxDepth;
        data["categories"] = categoryReports;
        data["archive"] = archive;

        var text = new StringBuilder();
        text.AppendLine($"项目：{scope.Project.Info.Name}（{scope.Project.Info.Code}）");
        text.AppendLine($"源文件目录：{scope.RootPath}{(scope.RootExists ? string.Empty : "（不存在）")}");
        foreach (var category in categoryReports)
        {
            text.AppendLine(
                $"{category.name}：{(category.exists ? "存在" : "缺失")}"
                + (category.children.Count == 0
                    ? "（无固定二层）"
                    : $"（二层 {category.children.Count(child => child.exists)}/{category.children.Count} 存在）"));
        }

        text.AppendLine(
            $"归档：{scope.ArchivePath}{(archive.exists ? "（只读）" : "（不存在）")}"
            + (archive.legacyExists ? $"；旧名目录 {scope.LegacyArchivePath} 仍存在" : string.Empty));
        text.AppendLine($"目录深度上限：{SourceFileRules.MaxDepth} 层（含「源文件」根目录）。");

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult List(CliInvocation invocation)
    {
        CliSourceSupport.RejectApply(invocation, "source list");
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var relativePath = CliSourceSupport.RequirePath(invocation, "source list", requireNonRoot: false);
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
        var items = Enumerate(scope, fullPath);
        var summary = new
        {
            Total = items.Count,
            Directories = items.Count(item => item.Kind == "directory"),
            Files = items.Count(item => item.Kind == "file")
        };

        var data = CliSourceSupport.BaseData(scope);
        data["path"] = relativePath;
        data["directory"] = fullPath;
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"源文件目录：{(relativePath.Length == 0 ? "（根目录）" : relativePath)}");
        text.AppendLine($"路径：{fullPath}");
        if (items.Count == 0)
        {
            text.AppendLine("（空目录）");
        }

        foreach (var item in items)
        {
            var flags = new List<string> { item.Kind == "directory" ? "目录" : FormatSize(item.Size ?? 0) };
            if (item.Locked)
            {
                flags.Add("固定层");
            }

            if (item.ReadOnly)
            {
                flags.Add("只读归档");
            }

            text.AppendLine($"{item.Name}  [{string.Join("；", flags)}]");
        }

        text.AppendLine($"合计 {summary.Total} 项：目录 {summary.Directories}，文件 {summary.Files}。");

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    public static async Task<CliResult> DuplicateListAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        CliSourceSupport.RejectApply(invocation, "source duplicate list");
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source duplicate list");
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
        var reportedGroups = inScopeGroups
            .Select(group => new
            {
                Group = group,
                IsProtected = CliSourceSupport.IsProtectedGroup(group, protectedRoots)
            })
            .ToList();
        var groupReports = reportedGroups
            .Select(entry => ToGroupReport(entry.Group, entry.IsProtected))
            .ToList();
        var summary = new
        {
            Groups = inScopeGroups.Count,
            ScannedGroups = groups.Count,
            BoundaryGroups = boundaryGroups,
            CrossRegion = inScopeGroups.Count(group => group.Kind == DuplicateGroupKind.CrossRegion),
            SourceInternal = inScopeGroups.Count(group => group.Kind == DuplicateGroupKind.SourceInternal),
            SourceFiles = inScopeGroups.Sum(group => group.Files.Count(file => file.IsSourceSide)),
            AssetFiles = inScopeGroups.Sum(group => group.Files.Count(file => !file.IsSourceSide)),
            ProtectedGroups = reportedGroups.Count(entry => entry.IsProtected)
        };

        var data = CliSourceSupport.BaseData(scope);
        data["path"] = directoryScope.RelativePath;
        data["directory"] = directoryScope.FullPath;
        data["groups"] = groupReports;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine("源文件查重（只读）");
        if (directoryScope.RelativePath.Length > 0)
        {
            text.AppendLine($"范围：{directoryScope.RelativePath}");
        }

        if (inScopeGroups.Count == 0)
        {
            text.AppendLine("没有发现重复。");
        }

        foreach (var entry in reportedGroups)
        {
            var group = entry.Group;
            var flags = new List<string>
            {
                group.Kind == DuplicateGroupKind.CrossRegion ? "跨区" : "源文件内部"
            };
            if (entry.IsProtected)
            {
                flags.Add("受保护");
            }

            text.AppendLine(
                $"[{string.Join("；", flags)}] {FormatSize(group.Size)} · {group.Files.Count} 份");
            foreach (var file in group.Files)
            {
                text.AppendLine($"  {(file.IsSourceSide ? "源文件" : "素材")}：{NormalizeDisplayPath(file.RelativePath)}");
            }
        }

        text.AppendLine(
            $"合计 {summary.Groups} 组：跨区 {summary.CrossRegion}，源文件内部 {summary.SourceInternal}；"
            + $"源文件区 {summary.SourceFiles} 份，素材区 {summary.AssetFiles} 份。"
            + "（只读；清理用 source duplicate clean）");
        if (summary.ProtectedGroups > 0)
        {
            text.AppendLine(
                $"其中 {summary.ProtectedGroups} 组涉及受保护的源工程/可运行打包目录：整组不参与清理，不会改动内部。");
        }

        if (boundaryGroups > 0)
        {
            text.AppendLine($"另有 {boundaryGroups} 组源文件跨出当前范围：未列出，也不参与清理。");
        }

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static List<CliSourceEntry> Enumerate(CliSourceScope scope, string directoryPath)
    {
        var options = new EnumerationOptions { AttributesToSkip = 0 };
        var directoryInfo = new DirectoryInfo(directoryPath);
        var entries = new List<CliSourceEntry>();

        foreach (var directory in directoryInfo
                     .EnumerateDirectories("*", options)
                     .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase))
        {
            var relativePath = scope.GetRelativePath(directory.FullName);
            entries.Add(new CliSourceEntry
            {
                Name = directory.Name,
                Path = relativePath,
                FullPath = directory.FullName,
                Kind = "directory",
                Locked = SourceFileRules.IsLockedFolder(relativePath),
                Archive = SourceFileRules.IsInsideArchive(relativePath),
                ReadOnly = SourceFileRules.IsInsideArchive(relativePath)
            });
        }

        foreach (var file in directoryInfo
                     .EnumerateFiles("*", options)
                     .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase))
        {
            var relativePath = scope.GetRelativePath(file.FullName);
            entries.Add(new CliSourceEntry
            {
                Name = file.Name,
                Path = relativePath,
                FullPath = file.FullName,
                Kind = "file",
                Size = file.Length,
                Archive = SourceFileRules.IsInsideArchive(relativePath),
                ReadOnly = SourceFileRules.IsInsideArchive(relativePath)
            });
        }

        return entries;
    }

    private static object ToGroupReport(DuplicateGroup group, bool isProtected)
    {
        return new
        {
            hash = group.Hash,
            size = group.Size,
            kind = group.Kind == DuplicateGroupKind.CrossRegion ? "crossRegion" : "sourceInternal",
            isProtected,
            files = group.Files.Select(file => new
            {
                path = NormalizeDisplayPath(file.RelativePath),
                fullPath = file.FullPath,
                size = file.Size,
                isSourceSide = file.IsSourceSide
            }).ToList()
        };
    }

    private static string NormalizeDisplayPath(string path) => path.Replace('\\', '/');

    private static string FormatSize(long bytes) => FileSystemUtility.FormatFileSize(bytes);
}
