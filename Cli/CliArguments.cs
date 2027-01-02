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

    public bool Merge { get; init; }

    public bool KeepEmpty { get; init; }

    public string? Project { get; init; }

    public string? Chapter { get; init; }

    public string? Language { get; init; }

    public string? Path { get; init; }

    public string? Name { get; init; }

    public string? Target { get; init; }

    public string? Depth { get; init; }

    public string? Row { get; init; }

    public string? Role { get; init; }

    public string? Id { get; init; }

    public string? Include { get; init; }

    public string? Context { get; init; }

    public string? Direction { get; init; }

    public string? Pronunciation { get; init; }

    public string? SoundContext { get; init; }

    public string? LimitSeconds { get; init; }

    public string? Notes { get; init; }

    public string? AsRecorded { get; init; }

    public string? VerificationState { get; init; }

    public string? VerificationNote { get; init; }

    public string? SourceType { get; init; }

    public string? Performer { get; init; }

    public string? Provider { get; init; }

    public string? RecordedOn { get; init; }

    public string? Authorization { get; init; }

    public string? CastNotes { get; init; }

    public string? Kind { get; init; }

    public string? Term { get; init; }

    public string? Reading { get; init; }

    public string? Note { get; init; }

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
            throw new CliUsageException(
                "缺少 --project <项目目录>；可用 `galex project current --json` 查找当前项目。");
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
            Merge = Merge,
            KeepEmpty = KeepEmpty,
            VersionRequested = VersionRequested,
            Force = Force,
            Project = Project,
            Chapter = Chapter,
            Language = Language,
            Path = Path,
            Name = Name,
            Target = Target,
            Depth = Depth,
            Row = Row,
            Role = Role,
            Id = Id,
            Include = Include,
            Context = Context,
            Direction = Direction,
            Pronunciation = Pronunciation,
            SoundContext = SoundContext,
            LimitSeconds = LimitSeconds,
            Notes = Notes,
            AsRecorded = AsRecorded,
            VerificationState = VerificationState,
            VerificationNote = VerificationNote,
            SourceType = SourceType,
            Performer = Performer,
            Provider = Provider,
            RecordedOn = RecordedOn,
            Authorization = Authorization,
            CastNotes = CastNotes,
            Kind = Kind,
            Term = Term,
            Reading = Reading,
            Note = Note,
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
            Merge = Merge,
            KeepEmpty = KeepEmpty,
            VersionRequested = VersionRequested,
            Force = Force,
            Project = Project,
            Chapter = Chapter,
            Language = Language,
            Path = Path,
            Name = Name,
            Target = Target,
            Depth = Depth,
            Row = Row,
            Role = Role,
            Id = Id,
            Include = Include,
            Context = Context,
            Direction = Direction,
            Pronunciation = Pronunciation,
            SoundContext = SoundContext,
            LimitSeconds = LimitSeconds,
            Notes = Notes,
            AsRecorded = AsRecorded,
            VerificationState = VerificationState,
            VerificationNote = VerificationNote,
            SourceType = SourceType,
            Performer = Performer,
            Provider = Provider,
            RecordedOn = RecordedOn,
            Authorization = Authorization,
            CastNotes = CastNotes,
            Kind = Kind,
            Term = Term,
            Reading = Reading,
            Note = Note,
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
        "depth",
        "row",
        "role",
        "id",
        "include",
        "context",
        "direction",
        "pronunciation",
        "sound-context",
        "limit-seconds",
        "notes",
        "as-recorded",
        "state",
        "verification-note",
        "source-type",
        "performer",
        "provider",
        "recorded-on",
        "authorization",
        "cast-notes",
        "kind",
        "term",
        "reading",
        "note",
        "file",
        "ffmpeg",
        "uvr-cli",
        "uvr-model",
        "dir"
    };

    /// <summary>台本字段允许传空值来清空；其他选项仍然拒绝空值。</summary>
    private static readonly HashSet<string> EmptyValueOptions = new(StringComparer.Ordinal)
    {
        "context",
        "direction",
        "pronunciation",
        "sound-context",
        "limit-seconds",
        "notes",
        "as-recorded",
        "verification-note",
        "performer",
        "provider",
        "recorded-on",
        "authorization",
        "cast-notes",
        "term",
        "reading",
        "note"
    };

    public static CliInvocation Parse(IReadOnlyList<string> args)
    {
        var command = new List<string>();
        var scalars = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new List<string>();
        var json = false;
        var apply = false;
        var force = false;
        var merge = false;
        var keepEmpty = false;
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

                if (option is "json" or "apply" or "force" or "merge" or "keep-empty")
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
                    else if (option == "merge")
                    {
                        merge = true;
                    }
                    else if (option == "keep-empty")
                    {
                        keepEmpty = true;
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

                if (string.IsNullOrWhiteSpace(value) && !EmptyValueOptions.Contains(option))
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
            Merge = merge,
            KeepEmpty = keepEmpty,
            VersionRequested = versionRequested,
            Force = force,
            Project = scalars.GetValueOrDefault("project"),
            Chapter = scalars.GetValueOrDefault("chapter"),
            Language = scalars.GetValueOrDefault("language"),
            Path = scalars.GetValueOrDefault("path"),
            Name = scalars.GetValueOrDefault("name"),
            Target = scalars.GetValueOrDefault("target"),
            Depth = scalars.GetValueOrDefault("depth"),
            Row = scalars.GetValueOrDefault("row"),
            Role = scalars.GetValueOrDefault("role"),
            Id = scalars.GetValueOrDefault("id"),
            Include = scalars.GetValueOrDefault("include"),
            Context = scalars.GetValueOrDefault("context"),
            Direction = scalars.GetValueOrDefault("direction"),
            Pronunciation = scalars.GetValueOrDefault("pronunciation"),
            SoundContext = scalars.GetValueOrDefault("sound-context"),
            LimitSeconds = scalars.GetValueOrDefault("limit-seconds"),
            Notes = scalars.GetValueOrDefault("notes"),
            AsRecorded = scalars.GetValueOrDefault("as-recorded"),
            VerificationState = scalars.GetValueOrDefault("state"),
            VerificationNote = scalars.GetValueOrDefault("verification-note"),
            SourceType = scalars.GetValueOrDefault("source-type"),
            Performer = scalars.GetValueOrDefault("performer"),
            Provider = scalars.GetValueOrDefault("provider"),
            RecordedOn = scalars.GetValueOrDefault("recorded-on"),
            Authorization = scalars.GetValueOrDefault("authorization"),
            CastNotes = scalars.GetValueOrDefault("cast-notes"),
            Kind = scalars.GetValueOrDefault("kind"),
            Term = scalars.GetValueOrDefault("term"),
            Reading = scalars.GetValueOrDefault("reading"),
            Note = scalars.GetValueOrDefault("note"),
            Files = files,
            FfmpegPath = scalars.GetValueOrDefault("ffmpeg"),
            UvrCli = scalars.GetValueOrDefault("uvr-cli"),
            UvrModel = scalars.GetValueOrDefault("uvr-model"),
            SkillDirectory = scalars.GetValueOrDefault("dir")
        };
    }
}
