using System;
using System.Collections.Generic;

namespace GalExcleTools.Cli;

internal sealed class CliUsageException : Exception
{
    public CliUsageException(string message) : base(message)
    {
    }
}

internal sealed class CliException : Exception
{
    public string Code { get; }

    public CliException(string code, string message) : base(message)
    {
        Code = code;
    }
}

internal sealed class CliInvocation
{
    public IReadOnlyList<string> Command { get; init; } = [];

    public bool Help { get; init; }

    public bool Json { get; init; }

    public bool Apply { get; init; }

    public bool VersionRequested { get; init; }

    public bool Force { get; init; }

    public string? Project { get; init; }

    public string? Chapter { get; init; }

    public string? Language { get; init; }

    public string? Path { get; init; }

    public string? Name { get; init; }

    public string? Target { get; init; }

    public IReadOnlyList<string> Files { get; init; } = [];

    public string? FfmpegPath { get; init; }

    public string? UvrCli { get; init; }

    public string? UvrModel { get; init; }

    public string? SkillDirectory { get; init; }

    public string CommandName => Command.Count == 0 ? "help" : string.Join(".", Command);

    public string RequireProject()
    {
        if (string.IsNullOrWhiteSpace(Project))
        {
            throw new CliUsageException("缺少 --project <项目目录>。");
        }

        return Project;
    }

    public string RequireChapter()
    {
        if (string.IsNullOrWhiteSpace(Chapter))
        {
            throw new CliUsageException("缺少 --chapter <章节代号>；可用代号见 `galex voice info`。");
        }

        return Chapter;
    }

    public string RequireLanguage()
    {
        if (string.IsNullOrWhiteSpace(Language))
        {
            throw new CliUsageException("缺少 --language <语种>；可用语种见 `galex voice info`。");
        }

        return Language;
    }

    public CliInvocation WithApply(bool apply) =>
        new()
        {
            Command = Command,
            Help = Help,
            Json = Json,
            Apply = apply,
            VersionRequested = VersionRequested,
            Force = Force,
            Project = Project,
            Chapter = Chapter,
            Language = Language,
            Path = Path,
            Name = Name,
            Target = Target,
            Files = Files,
            FfmpegPath = FfmpegPath,
            UvrCli = UvrCli,
            UvrModel = UvrModel,
            SkillDirectory = SkillDirectory
        };

    public CliInvocation WithJson(bool json) =>
        new()
        {
            Command = Command,
            Help = Help,
            Json = json,
            Apply = Apply,
            VersionRequested = VersionRequested,
            Force = Force,
            Project = Project,
            Chapter = Chapter,
            Language = Language,
            Path = Path,
            Name = Name,
            Target = Target,
            Files = Files,
            FfmpegPath = FfmpegPath,
            UvrCli = UvrCli,
            UvrModel = UvrModel,
            SkillDirectory = SkillDirectory
        };
}

internal static class CliArguments
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "project",
        "chapter",
        "language",
        "path",
        "name",
        "target",
        "file",
        "ffmpeg",
        "uvr-cli",
        "uvr-model",
        "dir"
    };

    public static CliInvocation Parse(IReadOnlyList<string> args)
    {
        var command = new List<string>();
        var scalars = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new List<string>();
        var json = false;
        var apply = false;
        var force = false;
        var versionRequested = false;
        var help = false;

        for (var index = 0; index < args.Count; index++)
        {
            var token = args[index];
            if (token is "--help" or "-h")
            {
                help = true;
                continue;
            }

            if (token is "--version" or "-V")
            {
                versionRequested = true;
                continue;
            }

            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                var option = token[2..];
                string? inlineValue = null;
                var equalsIndex = option.IndexOf('=');
                if (equalsIndex >= 0)
                {
                    inlineValue = option[(equalsIndex + 1)..];
                    option = option[..equalsIndex];
                }

                if (option.Length == 0)
                {
                    throw new CliUsageException("选项名不能为空。");
                }

                if (option is "json" or "apply" or "force")
                {
                    if (inlineValue is not null)
                    {
                        throw new CliUsageException($"--{option} 是开关，不能带值。");
                    }

                    if (option == "json")
                    {
                        json = true;
                    }
                    else if (option == "apply")
                    {
                        apply = true;
                    }
                    else
                    {
                        force = true;
                    }

                    continue;
                }

                if (!ValueOptions.Contains(option))
                {
                    throw new CliUsageException($"不认识的选项：--{option}。用 `galex --help` 查看可用选项。");
                }

                string value;
                if (inlineValue is not null)
                {
                    value = inlineValue;
                }
                else
                {
                    if (index + 1 >= args.Count)
                    {
                        throw new CliUsageException($"--{option} 缺少值。");
                    }

                    value = args[++index];
                    if (value == "-h" || value.StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new CliUsageException($"--{option} 缺少值。");
                    }
                }

                if (string.IsNullOrWhiteSpace(value))
                {
                    throw new CliUsageException($"--{option} 的值不能为空。");
                }

                if (option == "file")
                {
                    files.Add(value);
                }
                else if (!scalars.TryAdd(option, value))
                {
                    throw new CliUsageException($"选项 --{option} 只能给一次。");
                }

                continue;
            }

            if (token.StartsWith("-", StringComparison.Ordinal))
            {
                throw new CliUsageException($"不认识的选项：{token}。");
            }

            command.Add(token.ToLowerInvariant());
        }

        // `galex help voice format` 等价于 `galex voice format --help`。
        if (command.Count > 0 && command[0] == "help")
        {
            help = true;
            command.RemoveAt(0);
        }

        return new CliInvocation
        {
            Command = command,
            Help = help,
            Json = json,
            Apply = apply,
            VersionRequested = versionRequested,
            Force = force,
            Project = scalars.GetValueOrDefault("project"),
            Chapter = scalars.GetValueOrDefault("chapter"),
            Language = scalars.GetValueOrDefault("language"),
            Path = scalars.GetValueOrDefault("path"),
            Name = scalars.GetValueOrDefault("name"),
            Target = scalars.GetValueOrDefault("target"),
            Files = files,
            FfmpegPath = scalars.GetValueOrDefault("ffmpeg"),
            UvrCli = scalars.GetValueOrDefault("uvr-cli"),
            UvrModel = scalars.GetValueOrDefault("uvr-model"),
            SkillDirectory = scalars.GetValueOrDefault("dir")
        };
    }
}
