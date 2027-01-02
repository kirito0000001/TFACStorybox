using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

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
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source archive extract");
        var outcome = await CliSourceArchives
            .ExtractAsync(scope, directoryScope, invocation.Apply, invocation.Merge, cancellationToken)
            .ConfigureAwait(false);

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
        data["path"] = directoryScope.RelativePath;
        data["directory"] = directoryScope.FullPath;
        data["applied"] = invocation.Apply;
        data["merge"] = invocation.Merge;
        data["items"] = outcome.Items;
        data["summary"] = summary;
        data["warnings"] = outcome.Warnings;

        var text = new StringBuilder();
        text.AppendLine("source archive extract：解压源文件压缩包");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才解压）");
        text.AppendLine($"范围：{(directoryScope.RelativePath.Length == 0 ? "（根目录）" : directoryScope.RelativePath)}");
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
            text.AppendLine("预览基于当前磁盘状态；解压出的内容在 --apply 时会继续处理其中的嵌套压缩包。");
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
