using System;
using System.Collections.Generic;
using System.Text;

namespace GalExcleTools.Cli;

internal static class SourceNameCommands
{
    public static CliResult Check(CliInvocation invocation)
    {
        CliSourceSupport.RejectApply(invocation, "source name check");
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source name check");
        var protectedRoots = CliSourceProjects.FindProtectedRoots(directoryScope.FullPath);
        var plan = CliSourceNames.BuildPlan(scope, directoryScope, protectedRoots);
        foreach (var item in plan.Items)
        {
            if (item.Status == "planned")
            {
                item.Status = "needs_fix";
            }
        }

        var needsFix = plan.Items.Count(item => item.Status == "needs_fix");
        var skipped = plan.Items.Count(item => item.Status == "skipped");
        var summary = new
        {
            Total = plan.Items.Count,
            NeedsFix = needsFix,
            Skipped = skipped,
            ProtectedBundles = plan.ProtectedBundleCount
        };

        var data = BuildData(scope, directoryScope, plan, summary);
        var text = new StringBuilder();
        text.AppendLine("source name check：命名检查（只读）");
        text.AppendLine($"范围：{ScopeText(directoryScope.RelativePath)}");
        AppendItems(text, plan.Items);
        if (plan.Items.Count == 0)
        {
            text.AppendLine("命名已经规整。");
        }

        text.AppendLine($"合计 {summary.Total} 项：需改名 {summary.NeedsFix}，跳过 {summary.Skipped}。");
        AppendProtectedBundles(text, plan.ProtectedBundleCount);
        if (summary.NeedsFix > 0)
        {
            text.AppendLine("用 source name fix --apply 执行改名。");
        }

        return new CliResult
        {
            ExitCode = plan.Items.Count > 0 ? 1 : 0,
            Text = text.ToString(),
            Data = data
        };
    }

    public static CliResult Fix(CliInvocation invocation)
    {
        var scope = CliSourceSupport.LoadScope(invocation);
        scope.EnsureRootExists();
        var directoryScope = CliSourceSupport.ResolveDirectoryScope(scope, invocation, "source name fix");
        var protectedRoots = CliSourceProjects.FindProtectedRoots(directoryScope.FullPath);
        var plan = CliSourceNames.BuildPlan(scope, directoryScope, protectedRoots);
        if (invocation.Apply)
        {
            CliSourceNames.Apply(plan);
        }

        var planned = plan.Items.Count(item => item.Status == "planned");
        var applied = plan.Items.Count(item => item.Status == "applied");
        var skipped = plan.Items.Count(item => item.Status == "skipped");
        var failed = plan.Items.Count(item => item.Status == "failed");
        var summary = new
        {
            Total = plan.Items.Count,
            Planned = planned,
            Applied = applied,
            Skipped = skipped,
            Failed = failed,
            ProtectedBundles = plan.ProtectedBundleCount
        };

        var data = BuildData(scope, directoryScope, plan, summary);
        var text = new StringBuilder();
        text.AppendLine("source name fix：命名规整");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才改名）");
        text.AppendLine($"范围：{ScopeText(directoryScope.RelativePath)}");
        AppendItems(text, plan.Items);
        if (plan.Items.Count == 0)
        {
            text.AppendLine("命名已经规整。");
        }

        text.AppendLine(
            $"合计 {summary.Total} 项：计划 {summary.Planned}，已处理 {summary.Applied}，"
            + $"跳过 {summary.Skipped}，失败 {summary.Failed}。");
        AppendProtectedBundles(text, plan.ProtectedBundleCount);

        return new CliResult
        {
            ExitCode = planned > 0 || skipped > 0 || failed > 0 ? 1 : 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static Dictionary<string, object?> BuildData(
        CliSourceScope scope,
        CliSourceDirectoryScope directoryScope,
        CliSourceNamePlan plan,
        object summary)
    {
        var data = CliSourceSupport.BaseData(scope);
        data["path"] = directoryScope.RelativePath;
        data["directory"] = directoryScope.FullPath;
        data["items"] = plan.Items;
        data["summary"] = summary;
        return data;
    }

    private static void AppendItems(StringBuilder text, IReadOnlyList<CliSourceMutationItem> items)
    {
        foreach (var item in items)
        {
            var target = string.IsNullOrEmpty(item.TargetPath) ? string.Empty : $" → {item.TargetPath}";
            switch (item.Status)
            {
                case "needs_fix":
                    text.AppendLine($"[需改名] {item.Path}{target}");
                    break;
                case "planned":
                    text.AppendLine($"[计划] {item.Path}{target}");
                    break;
                case "applied":
                    text.AppendLine($"[完成] {item.Path}{target}");
                    break;
                case "failed":
                    var error = string.IsNullOrEmpty(item.Error) ? string.Empty : $"：{item.Error}";
                    text.AppendLine($"[失败] {item.Path}{error}");
                    break;
                case "skipped":
                    var reason = CliSourceNames.ReasonText(item.Reason);
                    if (!string.IsNullOrEmpty(item.NewName))
                    {
                        reason += $"：{item.NewName}";
                    }

                    if (!string.IsNullOrEmpty(item.Error))
                    {
                        reason += $"（{item.Error}）";
                    }

                    text.AppendLine($"[跳过] {item.Path}：{reason}");
                    break;
                default:
                    text.AppendLine($"[{item.Status}] {item.Path}{target}");
                    break;
            }
        }
    }

    private static void AppendProtectedBundles(StringBuilder text, int count)
    {
        if (count > 0)
        {
            text.AppendLine($"已跳过 {count} 个受保护的源工程/可运行打包目录（不进入其内部改名或去重）。");
        }
    }

    private static string ScopeText(string relativePath) =>
        relativePath.Length == 0 ? "（根目录）" : relativePath;
}
