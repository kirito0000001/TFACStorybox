using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>
/// 内置 AI skill：打印 Markdown、检测常见 AI 宿主的技能目录并安装。
/// skill 文本编译进程序（EmbeddedResource），不依赖安装目录里有没有散装文件。
/// </summary>
internal static class CliSkillCommands
{
    public const string SkillName = "galex";

    private const string SkillFileName = "SKILL.md";
    private const string ResourceName = "galex.skills.SKILL.md";
    private static readonly string[] AgentHomeMarkers = [".dsh", ".codex", ".claude", ".agents"];

    public static CliResult Execute(CliInvocation invocation)
    {
        if (invocation.Command.Count == 1)
        {
            return Print(invocation);
        }

        if (invocation.Command.Count == 2 && invocation.Command[1] == "install")
        {
            return Install(invocation);
        }

        throw new CliUsageException(
            "用法：galex skill [--json] | galex skill install [--dir <skills 根目录>] [--force]");
    }

    private static CliResult Print(CliInvocation invocation)
    {
        if (invocation.Apply)
        {
            throw new CliUsageException("`galex skill` 是只读命令，不能加 --apply。");
        }

        var content = LoadContent();
        return new CliResult
        {
            ExitCode = 0,
            Text = content,
            Data = new Dictionary<string, object?>
            {
                ["skill"] = SkillName,
                ["format"] = "markdown",
                ["content"] = content,
                ["installCommand"] = "galex skill install"
            }
        };
    }

    private static CliResult Install(CliInvocation invocation)
    {
        var normalized = NormalizeNewlines(LoadContent());
        var roots = ResolveRoots(invocation);
        var plans = roots
            .Select(root =>
            {
                var directory = Path.Combine(root, SkillName);
                var file = Path.Combine(directory, SkillFileName);
                var exists = File.Exists(file);
                var same = false;
                if (exists)
                {
                    try
                    {
                        same = NormalizeNewlines(File.ReadAllText(file, Encoding.UTF8)) == normalized;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        throw new CliException("skill_read_failed", $"读取已安装的 skill 失败：{file}\n{error.Message}");
                    }
                }

                return new SkillInstallPlan(root, directory, file, exists, same);
            })
            .ToList();

        var conflicts = plans.Where(plan => plan.Exists && !plan.Same).ToList();
        if (conflicts.Count > 0 && !invocation.Force)
        {
            throw new CliException(
                "skill_exists",
                "以下 AI 技能文件已存在且内容不同；确认覆盖请加 --force：\n"
                + string.Join("\n", conflicts.Select(plan => plan.File)));
        }

        foreach (var plan in plans)
        {
            if (plan.Same)
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(plan.Directory);
                AtomicFileWriter.WriteAllText(plan.File, normalized);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw new CliException("skill_write_failed", $"写入 skill 失败：{plan.File}\n{error.Message}");
            }
        }

        var changed = plans.Count(plan => !plan.Same);
        var installed = plans
            .Select(plan => new
            {
                Root = plan.Root,
                Path = plan.File,
                Changed = !plan.Same
            })
            .ToList();
        var text = new StringBuilder();
        text.AppendLine(changed > 0 ? "AI skill 已安装/更新：" : "AI skill 已是最新：");
        foreach (var item in installed)
        {
            text.AppendLine($"  {(item.Changed ? "写入" : "未变")}：{item.Path}");
        }

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = new Dictionary<string, object?>
            {
                ["skill"] = SkillName,
                ["changed"] = changed,
                ["installed"] = installed
            }
        };
    }

    private static List<string> ResolveRoots(CliInvocation invocation)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(invocation.SkillDirectory))
        {
            roots.Add(invocation.SkillDirectory);
        }
        else
        {
            var configured = Environment.GetEnvironmentVariable("GALEX_SKILLS_DIR");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                roots.AddRange(configured.Split(
                    new[] { Path.PathSeparator },
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            else
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrWhiteSpace(home))
                {
                    throw new CliException(
                        "skill_root_not_found",
                        "无法确定用户目录；请用 --dir <skills 根目录> 指定 AI 技能目录。");
                }

                foreach (var marker in AgentHomeMarkers)
                {
                    if (Directory.Exists(Path.Combine(home, marker)))
                    {
                        roots.Add(Path.Combine(home, marker, "skills"));
                    }
                }
            }
        }

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            string full;
            try
            {
                full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(root.Trim().Trim('"')));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new CliException("skill_root_invalid", $"AI 技能目录无效：{root}\n{error.Message}");
            }

            if (seen.Add(full))
            {
                normalized.Add(full);
            }
        }

        if (normalized.Count == 0)
        {
            throw new CliException(
                "skill_root_not_found",
                "没有找到现有 AI 技能目录（DSH/Codex/Claude/Agents）。"
                + "请用 --dir <skills 根目录> 指定，或设置 GALEX_SKILLS_DIR。");
        }

        return normalized;
    }

    private static string LoadContent()
    {
        using var stream = typeof(CliSkillCommands).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            throw new CliException("skill_resource_missing", $"程序里缺少内置 skill：{ResourceName}");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return NormalizeNewlines(reader.ReadToEnd());
    }

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').TrimStart('\uFEFF');

    private sealed record SkillInstallPlan(
        string Root,
        string Directory,
        string File,
        bool Exists,
        bool Same);
}
