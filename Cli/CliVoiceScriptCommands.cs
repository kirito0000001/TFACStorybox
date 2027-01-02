using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>配音台本的 CLI 读写命令。</summary>
internal static class CliVoiceScriptCommands
{
    public static CliResult Execute(CliInvocation invocation)
    {
        if (invocation.Command.Count < 2 ||
            invocation.Command[0] != "voice" ||
            invocation.Command[1] != "script")
        {
            throw new CliUsageException("不认识的命令。用 `galex --help` 查看可用命令。");
        }

        var subcommand = string.Join(" ", invocation.Command.Skip(2));
        if (subcommand.Length == 0)
        {
            throw new CliUsageException("缺少配音台本子命令。用 `galex voice script --help` 查看可用命令。");
        }

        try
        {
            return subcommand switch
            {
                "list" => List(invocation),
                "show" => Show(invocation),
                "set" => SetLine(invocation),
                "verify" => Verify(invocation),
                "cast list" => CastList(invocation),
                "cast set" => SetCast(invocation),
                "cast clear" => ClearCast(invocation),
                "appendix list" => AppendixList(invocation),
                "appendix add" => AddAppendix(invocation),
                "appendix set" => SetAppendix(invocation),
                "appendix remove" => RemoveAppendix(invocation),
                _ => throw new CliUsageException(
                    $"不认识的配音台本命令：{subcommand}。用 `galex voice script --help` 查看可用命令。")
            };
        }
        catch (CliException)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new CliException("voice_script_io_error", $"处理配音台本时发生读写错误：{error.Message}");
        }
    }

    private static CliResult List(CliInvocation invocation)
    {
        RejectApply(invocation, "voice script list");
        var context = LoadLineContext(invocation);
        var data = LineData(context);
        data["note"] = context.Document.Note;
        var items = new List<object>();
        var summary = new LineSummary();

        foreach (var line in context.Lines)
        {
            var entry = context.Document.FindEntry(line.RowId, context.Language) ?? new VoiceScriptEntry();
            var verification = VoiceScriptVerifications.Normalize(entry.Verification);
            var status = CliVoiceScriptSupport.GetEffectiveStatus(entry, line);
            var statusText = CliVoiceScriptSupport.BuildStatusText(entry, line);
            AddSummary(summary, line, entry, status);
            items.Add(new
            {
                RowId = line.RowId,
                StableRowId = line.StableRowId,
                Section = line.Section,
                Ordinal = line.Ordinal,
                Speaker = line.Speaker,
                SpeakerName = line.SpeakerName,
                RoleKey = line.RoleKey,
                SpeakerColor = line.SpeakerColor,
                ScriptText = line.ScriptText,
                TranslationMissing = line.TranslationMissing,
                IncludeInScript = entry.IncludeInScript,
                Verification = verification,
                EffectiveStatus = status,
                StatusLabel = CliVoiceScriptSupport.StatusLabel(status),
                StatusText = statusText,
                Audio = BuildAudio(line, includePath: false)
            });
        }

        data["items"] = items;
        data["summary"] = new
        {
            Total = summary.Total,
            Included = summary.Included,
            NotIncluded = summary.NotIncluded,
            Unchecked = summary.Unchecked,
            Match = summary.Match,
            Differs = summary.Differs,
            NeedsRecheck = summary.NeedsRecheck,
            MissingTranslation = summary.MissingTranslation,
            UnmappedAudio = summary.UnmappedAudio,
            MissingAudioFiles = summary.MissingAudioFiles,
            LockedAudio = summary.LockedAudio
        };

        var text = new StringBuilder();
        text.AppendLine($"配音台本：{context.Chapter.DisplayName} / {context.Language}");
        if (items.Count == 0)
        {
            text.AppendLine("本章没有台本台词。");
        }

        foreach (var line in context.Lines)
        {
            var entry = context.Document.FindEntry(line.RowId, context.Language) ?? new VoiceScriptEntry();
            text.AppendLine(
                $"{line.RowId}  [{CliVoiceScriptSupport.BuildStatusText(entry, line)}]  "
                + $"{line.SpeakerName}：{InlineText(line.ScriptText)}");
        }

        text.AppendLine(BuildSummaryText(summary));
        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static CliResult Show(CliInvocation invocation)
    {
        RejectApply(invocation, "voice script show");
        var context = LoadLineContext(invocation);
        var selector = RequireRow(invocation);
        var line = CliVoiceScriptSupport.FindLine(context.Lines, selector);
        var entry = context.Document.FindEntry(line.RowId, context.Language) ?? new VoiceScriptEntry();
        var verification = VoiceScriptVerifications.Normalize(entry.Verification);
        var status = CliVoiceScriptSupport.GetEffectiveStatus(entry, line);
        var statusText = CliVoiceScriptSupport.BuildStatusText(entry, line);
        var referenceSpeakerName = string.IsNullOrWhiteSpace(entry.ReferenceSpeaker)
            ? string.Empty
            : context.Speakers.Describe(entry.ReferenceSpeaker).DisplayName;

        var item = new
        {
            RowId = line.RowId,
            StableRowId = line.StableRowId,
            Section = line.Section,
            Ordinal = line.Ordinal,
            Speaker = line.Speaker,
            SpeakerName = line.SpeakerName,
            RoleKey = line.RoleKey,
            SpeakerColor = line.SpeakerColor,
            SourceText = line.SourceText,
            ScriptText = line.ScriptText,
            TranslationMissing = line.TranslationMissing,
            IncludeInScript = entry.IncludeInScript,
            Verification = verification,
            VerificationLabel = VerificationLabel(verification),
            EffectiveStatus = status,
            StatusLabel = CliVoiceScriptSupport.StatusLabel(status),
            StatusText = statusText,
            Context = entry.Context,
            Direction = entry.Direction,
            Pronunciation = entry.Pronunciation,
            SoundContext = entry.SoundContext,
            LimitSeconds = entry.LimitSeconds,
            Notes = entry.Notes,
            AsRecordedText = entry.AsRecordedText,
            VerificationNote = entry.VerificationNote,
            ReferenceText = entry.ReferenceText,
            ReferenceSpeaker = entry.ReferenceSpeaker,
            ReferenceSpeakerName = referenceSpeakerName,
            CheckedAt = entry.CheckedAt,
            CheckedBy = entry.CheckedBy,
            Audio = BuildAudio(line, includePath: true)
        };

        var data = LineData(context);
        data["note"] = context.Document.Note;
        data["item"] = item;

        var text = new StringBuilder();
        text.AppendLine($"配音台本：{context.Chapter.DisplayName} / {context.Language}");
        text.AppendLine($"行：{line.RowId}");
        text.AppendLine($"稳定行 ID：{line.StableRowId}");
        text.AppendLine($"位置：第 {line.Section} 节 · 行序 {line.Ordinal}");
        AppendSpeakerLine(text, line);
        text.AppendLine($"台词：{InlineText(line.ScriptText)}");
        if (!string.Equals(line.SourceText, line.ScriptText, StringComparison.Ordinal))
        {
            text.AppendLine($"原语言台词：{InlineText(line.SourceText)}");
        }

        text.AppendLine($"缺译文：{YesNo(line.TranslationMissing)}");
        text.AppendLine($"纳入台本：{YesNo(entry.IncludeInScript)}");
        text.AppendLine($"核对状态：{CliVoiceScriptSupport.StatusLabel(status)}（记录：{VerificationLabel(verification)}）");
        text.AppendLine($"状态：{InlineText(statusText)}");
        text.AppendLine(BuildCheckedInfo(entry));
        AppendField(text, "音频", AudioText(line));
        AppendField(text, "情境 / 动作提示", entry.Context);
        AppendField(text, "表演提示", entry.Direction);
        AppendField(text, "读音", entry.Pronunciation);
        AppendField(text, "音效 / 环境提示", entry.SoundContext);
        AppendField(text, "时长上限（秒）", entry.LimitSeconds is { } limit
            ? limit.ToString(CultureInfo.InvariantCulture)
            : string.Empty);
        AppendField(text, "备注", entry.Notes);
        AppendField(text, "实录文本", entry.AsRecordedText);
        AppendField(text, "核对备注", entry.VerificationNote);
        AppendField(text, "上次核对时的台词", entry.ReferenceText);
        AppendField(text, "上次核对时的说话人", referenceSpeakerName);
        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static CliResult CastList(CliInvocation invocation)
    {
        RejectApply(invocation, "voice script cast list");
        var context = LoadLanguageContext(invocation);
        var data = LanguageData(context);
        data["note"] = context.Document.Note;

        var entries = new List<(string RoleKey, VoiceScriptCastEntry Entry, CliSpeakerInfo Speaker)>();
        if (context.Document.Cast.TryGetValue(context.Language, out var byRole) && byRole is not null)
        {
            foreach (var (roleKey, entry) in byRole)
            {
                entries.Add((
                    roleKey,
                    entry ?? new VoiceScriptCastEntry(),
                    context.Speakers.DescribeRole(roleKey)));
            }
        }

        var ordered = entries
            .OrderBy(item => item.Speaker.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.RoleKey, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var items = new List<object>(ordered.Count);
        foreach (var (roleKey, entry, speaker) in ordered)
        {
            var sourceType = VoiceScriptSourceTypes.Normalize(entry.SourceType);
            items.Add(new
            {
                RoleKey = roleKey,
                RoleName = speaker.DisplayName,
                RoleColor = speaker.ColorHex,
                SourceType = sourceType,
                SourceTypeLabel = VoiceScriptSourceTypes.Label(sourceType),
                Performer = entry.Performer ?? string.Empty,
                Provider = entry.Provider ?? string.Empty,
                RecordedOn = entry.RecordedOn ?? string.Empty,
                Authorization = entry.Authorization ?? string.Empty,
                Notes = entry.Notes ?? string.Empty
            });
        }

        data["items"] = items;
        var text = new StringBuilder();
        text.AppendLine($"声源与授权：{context.Language}（{items.Count} 条）");
        if (items.Count == 0)
        {
            text.AppendLine("还没有声源授权记录。");
        }

        foreach (var (roleKey, entry, speaker) in ordered)
        {
            var sourceType = VoiceScriptSourceTypes.Normalize(entry.SourceType);
            text.AppendLine($"{speaker.DisplayName}（{roleKey}）");
            text.AppendLine(
                $"  来源：{VoiceScriptSourceTypes.Label(sourceType)}"
                + $" · 演员：{InlineText(entry.Performer)}"
                + $" · 供应商：{InlineText(entry.Provider)}"
                + $" · 录制日期：{InlineText(entry.RecordedOn)}");
            text.AppendLine(
                $"  授权 / 合同：{InlineText(entry.Authorization)}"
                + $" · 备注：{InlineText(entry.Notes)}"
                + (string.IsNullOrWhiteSpace(speaker.ColorHex) ? string.Empty : $" · 角色色：{speaker.ColorHex}"));
        }

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static CliResult AppendixList(CliInvocation invocation)
    {
        RejectApply(invocation, "voice script appendix list");
        var context = LoadLanguageContext(invocation);
        var data = LanguageData(context);
        data["note"] = context.Document.Note;
        var entries = context.Document.GetAppendixEntries(context.Language);
        var items = new List<object>(entries.Count);
        foreach (var entry in entries)
        {
            var kind = VoiceScriptAppendixKinds.Normalize(entry.Kind);
            items.Add(new
            {
                Id = entry.Id,
                Kind = kind,
                KindLabel = VoiceScriptAppendixKinds.Label(kind),
                Term = entry.Term ?? string.Empty,
                Reading = entry.Reading ?? string.Empty,
                Note = entry.Note ?? string.Empty
            });
        }

        data["items"] = items;
        var text = new StringBuilder();
        text.AppendLine($"读音 / 称谓附录：{context.Language}（{items.Count} 条）");
        if (items.Count == 0)
        {
            text.AppendLine("还没有读音 / 称谓附录。");
        }

        foreach (var entry in entries)
        {
            var kind = VoiceScriptAppendixKinds.Normalize(entry.Kind);
            text.AppendLine($"{entry.Id}  [{VoiceScriptAppendixKinds.Label(kind)}]  {InlineText(entry.Term)}：{InlineText(entry.Reading)}");
            if (!string.IsNullOrWhiteSpace(entry.Note))
            {
                text.AppendLine($"  备注：{InlineText(entry.Note)}");
            }
        }

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static CliResult SetLine(CliInvocation invocation)
    {
        var context = LoadLineContext(invocation);
        var line = CliVoiceScriptSupport.FindLine(context.Lines, RequireRow(invocation));
        if (!HasLineFieldOptions(invocation))
        {
            throw new CliUsageException(
                "`voice script set` 至少要给一个要改的字段：--include、--context、--direction、--pronunciation、"
                + "--sound-context、--limit-seconds、--notes。");
        }

        var existing = context.Document.FindEntry(line.RowId, context.Language);
        var entry = existing ?? new VoiceScriptEntry();
        var changes = new List<CliVoiceScriptChange>();
        if (invocation.Include is { } includeText)
        {
            var next = ParseInclude(includeText);
            if (entry.IncludeInScript != next)
            {
                changes.Add(new CliVoiceScriptChange(
                    "includeInScript",
                    "纳入台本",
                    entry.IncludeInScript ? "true" : "false",
                    next ? "true" : "false"));
                entry.IncludeInScript = next;
            }
        }

        if (invocation.Context is { } contextText)
        {
            var next = contextText.Trim();
            AddTextChange(changes, "context", "情境 / 动作提示", entry.Context, next);
            entry.Context = next;
        }

        if (invocation.Direction is { } directionText)
        {
            var next = directionText.Trim();
            AddTextChange(changes, "direction", "表演提示", entry.Direction, next);
            entry.Direction = next;
        }

        if (invocation.Pronunciation is { } pronunciationText)
        {
            var next = pronunciationText.Trim();
            AddTextChange(changes, "pronunciation", "读音", entry.Pronunciation, next);
            entry.Pronunciation = next;
        }

        if (invocation.SoundContext is { } soundText)
        {
            var next = soundText.Trim();
            AddTextChange(changes, "soundContext", "音效 / 环境提示", entry.SoundContext, next);
            entry.SoundContext = next;
        }

        if (invocation.LimitSeconds is { } limitText)
        {
            var next = ParseLimitSeconds(limitText);
            if (entry.LimitSeconds != next)
            {
                changes.Add(new CliVoiceScriptChange(
                    "limitSeconds",
                    "时长上限（秒）",
                    FormatLimitSeconds(entry.LimitSeconds),
                    FormatLimitSeconds(next)));
                entry.LimitSeconds = next;
            }
        }

        if (invocation.Notes is { } notesText)
        {
            var next = notesText.Trim();
            AddTextChange(changes, "notes", "备注", entry.Notes, next);
            entry.Notes = next;
        }

        if (changes.Count > 0 && existing is null)
        {
            context.Document.AttachEntry(line.RowId, context.Language, entry);
        }

        var data = LineData(context);
        data["note"] = context.Document.Note;
        var item = BuildDetailItem(line, entry, context.Speakers);
        var heading = $"配音台本 · {context.Chapter.DisplayName} / {context.Language} · {line.RowId}";
        return CompleteMutation(invocation, context.Project, context.Document, data, changes, heading, item);
    }

    private static CliResult Verify(CliInvocation invocation)
    {
        var context = LoadLineContext(invocation);
        var line = CliVoiceScriptSupport.FindLine(context.Lines, RequireRow(invocation));
        var state = RequireVerificationState(invocation);
        var existing = context.Document.FindEntry(line.RowId, context.Language);
        var entry = existing ?? new VoiceScriptEntry();
        var changes = new List<CliVoiceScriptChange>();

        var oldVerification = VoiceScriptVerifications.Normalize(entry.Verification);
        var oldAsRecorded = entry.AsRecordedText ?? string.Empty;
        var oldNote = entry.VerificationNote ?? string.Empty;
        var oldReferenceText = entry.ReferenceText ?? string.Empty;
        var oldReferenceSpeaker = entry.ReferenceSpeaker ?? string.Empty;
        var oldCheckedAt = entry.CheckedAt;
        var oldCheckedBy = entry.CheckedBy ?? string.Empty;

        var newAsRecorded = state == VoiceScriptVerifications.Match
            ? line.ScriptText
            : invocation.AsRecorded is { } asRecordedText
                ? asRecordedText.Trim()
                : oldAsRecorded;
        var newNote = invocation.VerificationNote is { } noteText
            ? noteText.Trim()
            : oldNote;

        string newReferenceText;
        string newReferenceSpeaker;
        string newCheckedBy;
        DateTimeOffset? newCheckedAt;
        if (state == VoiceScriptVerifications.Unchecked)
        {
            newReferenceText = string.Empty;
            newReferenceSpeaker = string.Empty;
            newCheckedAt = null;
            newCheckedBy = string.Empty;
        }
        else
        {
            // 和页面的“按当前台词重新确认”一致：重新核对总是刷新基准与核对时间。
            newReferenceText = line.ScriptText;
            newReferenceSpeaker = line.Speaker ?? string.Empty;
            newCheckedAt = DateTimeOffset.Now;
            newCheckedBy = Environment.UserName;
        }

        AddTextChange(changes, "verification", "核对状态", oldVerification, state);
        AddTextChange(changes, "asRecordedText", "实录文本", oldAsRecorded, newAsRecorded);
        AddTextChange(changes, "verificationNote", "核对备注", oldNote, newNote);
        AddTextChange(changes, "referenceText", "上次核对时的台词", oldReferenceText, newReferenceText);
        AddTextChange(changes, "referenceSpeaker", "上次核对时的说话人", oldReferenceSpeaker, newReferenceSpeaker);
        AddTimeChange(changes, "checkedAt", "上次核对时间", oldCheckedAt, newCheckedAt);
        AddTextChange(changes, "checkedBy", "核对人", oldCheckedBy, newCheckedBy);

        entry.Verification = state;
        entry.AsRecordedText = newAsRecorded;
        entry.VerificationNote = newNote;
        entry.ReferenceText = newReferenceText;
        entry.ReferenceSpeaker = newReferenceSpeaker;
        entry.CheckedAt = newCheckedAt;
        entry.CheckedBy = newCheckedBy;

        if (changes.Count > 0 && existing is null)
        {
            context.Document.AttachEntry(line.RowId, context.Language, entry);
        }

        var data = LineData(context);
        data["note"] = context.Document.Note;
        var item = BuildDetailItem(line, entry, context.Speakers);
        var heading = $"配音台本 · {context.Chapter.DisplayName} / {context.Language} · {line.RowId} · 核对";
        return CompleteMutation(invocation, context.Project, context.Document, data, changes, heading, item);
    }

    private static CliResult SetCast(CliInvocation invocation)
    {
        var context = LoadLanguageContext(invocation);
        var roleKey = ResolveCastRoleKey(context, RequireRole(invocation), forWrite: true);
        if (!HasCastFieldOptions(invocation))
        {
            throw new CliUsageException(
                "`voice script cast set` 至少要给一个要改的字段：--source-type、--performer、--provider、"
                + "--recorded-on、--authorization、--cast-notes。");
        }

        var existing = context.Document.FindCastEntry(context.Language, roleKey);
        var previous = NormalizeCast(existing ?? new VoiceScriptCastEntry());
        var draft = NormalizeCast(previous);
        if (invocation.SourceType is { } sourceTypeText)
        {
            draft.SourceType = ParseSourceType(sourceTypeText);
        }

        if (invocation.Performer is { } performer)
        {
            draft.Performer = performer.Trim();
        }

        if (invocation.Provider is { } provider)
        {
            draft.Provider = provider.Trim();
        }

        if (invocation.RecordedOn is { } recordedOn)
        {
            draft.RecordedOn = recordedOn.Trim();
        }

        if (invocation.Authorization is { } authorization)
        {
            draft.Authorization = authorization.Trim();
        }

        if (invocation.CastNotes is { } castNotes)
        {
            draft.Notes = castNotes.Trim();
        }

        if (draft.IsEmpty)
        {
            throw new CliUsageException(
                "修改后声源授权为空。要删除登记请用 `galex voice script cast clear --role <角色键> --apply`。");
        }

        var changes = new List<CliVoiceScriptChange>();
        AddTextChange(changes, "sourceType", "来源类型", previous.SourceType, draft.SourceType);
        AddTextChange(changes, "performer", "演员 / 配音员", previous.Performer, draft.Performer);
        AddTextChange(changes, "provider", "工作室 / 供应商", previous.Provider, draft.Provider);
        AddTextChange(changes, "recordedOn", "录制日期", previous.RecordedOn, draft.RecordedOn);
        AddTextChange(changes, "authorization", "授权 / 合同", previous.Authorization, draft.Authorization);
        AddTextChange(changes, "notes", "备注", previous.Notes, draft.Notes);

        if (changes.Count > 0)
        {
            var target = existing ?? context.Document.GetOrAddCastEntry(context.Language, roleKey);
            CopyCast(draft, target);
        }

        var speaker = context.Speakers.DescribeRole(roleKey);
        var item = BuildCastItem(roleKey, draft, speaker);
        var data = LanguageData(context);
        data["note"] = context.Document.Note;
        var heading = $"声源授权 · {speaker.DisplayName}（{roleKey}） / {context.Language}";
        return CompleteMutation(invocation, context.Project, context.Document, data, changes, heading, item);
    }

    private static CliResult ClearCast(CliInvocation invocation)
    {
        var context = LoadLanguageContext(invocation);
        var requestedRole = RequireRole(invocation);
        var roleKey = ResolveCastRoleKey(context, requestedRole, forWrite: false);
        if (roleKey.Length == 0 ||
            context.Document.FindCastEntry(context.Language, roleKey) is not { } existing)
        {
            throw new CliException(
                "cast_not_found",
                $"没有这个角色的声源授权登记：{requestedRole}。用 `galex voice script cast list --json` 查看 roleKey。");
        }

        var speaker = context.Speakers.DescribeRole(roleKey);
        var data = LanguageData(context);
        data["note"] = context.Document.Note;
        var changes = new List<CliVoiceScriptChange>();
        changes.Add(new CliVoiceScriptChange(
            "entry",
            "声源授权",
            $"{speaker.DisplayName}（{roleKey}）",
            "（删除）"));
        data["removed"] = BuildCastItem(roleKey, existing, speaker);
        context.Document.RemoveCastEntry(context.Language, roleKey);

        var heading = $"声源授权 · {speaker.DisplayName}（{roleKey}） / {context.Language}";
        return CompleteMutation(invocation, context.Project, context.Document, data, changes, heading, null);
    }

    private static CliResult AddAppendix(CliInvocation invocation)
    {
        var context = LoadLanguageContext(invocation);
        var kind = invocation.Kind is { } kindText
            ? ParseAppendixKind(kindText)
            : VoiceScriptAppendixKinds.Pronunciation;
        var term = (invocation.Term ?? string.Empty).Trim();
        var reading = (invocation.Reading ?? string.Empty).Trim();
        var note = (invocation.Note ?? string.Empty).Trim();
        if (term.Length == 0 && reading.Length == 0 && note.Length == 0)
        {
            throw new CliUsageException(
                "新增附录至少要给一个非空字段：--term、--reading、--note。");
        }

        var entries = context.Document.GetOrAddAppendixEntries(context.Language);
        string id;
        do
        {
            id = Guid.NewGuid().ToString("N");
        }
        while (entries.Any(entry => string.Equals(entry.Id, id, StringComparison.Ordinal)));

        var appendix = new VoiceScriptAppendixEntry
        {
            Id = id,
            Kind = kind,
            Term = term,
            Reading = reading,
            Note = note
        };
        entries.Add(appendix);
        var changes = new List<CliVoiceScriptChange>();
        AddTextChange(changes, "kind", "类型", string.Empty, kind);
        AddTextChange(changes, "term", "词条", string.Empty, term);
        AddTextChange(changes, "reading", "读音 / 称谓", string.Empty, reading);
        AddTextChange(changes, "note", "备注", string.Empty, note);

        var data = LanguageData(context);
        data["note"] = context.Document.Note;
        var item = BuildAppendixItem(appendix);
        var heading = $"读音 / 称谓附录 · {context.Language} · 新增";
        return CompleteMutation(invocation, context.Project, context.Document, data, changes, heading, item);
    }

    private static CliResult SetAppendix(CliInvocation invocation)
    {
        var context = LoadLanguageContext(invocation);
        var id = RequireId(invocation);
        if (!HasAppendixFieldOptions(invocation))
        {
            throw new CliUsageException(
                "`voice script appendix set` 至少要给一个要改的字段：--kind、--term、--reading、--note。");
        }

        var entries = context.Document.GetOrAddAppendixEntries(context.Language);
        var appendix = entries.FirstOrDefault(entry =>
            string.Equals(entry.Id, id, StringComparison.Ordinal));
        if (appendix is null)
        {
            throw new CliException(
                "appendix_not_found",
                $"没有这条附录：{id}。用 `galex voice script appendix list --json` 查看 id。");
        }

        var previousKind = VoiceScriptAppendixKinds.Normalize(appendix.Kind);
        var previousTerm = appendix.Term ?? string.Empty;
        var previousReading = appendix.Reading ?? string.Empty;
        var previousNote = appendix.Note ?? string.Empty;
        var newKind = invocation.Kind is { } kindText
            ? ParseAppendixKind(kindText)
            : previousKind;
        var newTerm = invocation.Term is { } termText ? termText.Trim() : previousTerm;
        var newReading = invocation.Reading is { } readingText ? readingText.Trim() : previousReading;
        var newNote = invocation.Note is { } noteText ? noteText.Trim() : previousNote;
        if (newTerm.Length == 0 && newReading.Length == 0 && newNote.Length == 0)
        {
            throw new CliUsageException(
                "修改后附录条目为空。要删除它请用 `galex voice script appendix remove --id <id> --apply`。");
        }

        var changes = new List<CliVoiceScriptChange>();
        AddTextChange(changes, "kind", "类型", previousKind, newKind);
        AddTextChange(changes, "term", "词条", previousTerm, newTerm);
        AddTextChange(changes, "reading", "读音 / 称谓", previousReading, newReading);
        AddTextChange(changes, "note", "备注", previousNote, newNote);
        if (changes.Count > 0)
        {
            appendix.Kind = newKind;
            appendix.Term = newTerm;
            appendix.Reading = newReading;
            appendix.Note = newNote;
        }

        var data = LanguageData(context);
        data["note"] = context.Document.Note;
        var item = BuildAppendixItem(appendix);
        var heading = $"读音 / 称谓附录 · {context.Language} · {id}";
        return CompleteMutation(invocation, context.Project, context.Document, data, changes, heading, item);
    }

    private static CliResult RemoveAppendix(CliInvocation invocation)
    {
        var context = LoadLanguageContext(invocation);
        var id = RequireId(invocation);
        var entries = context.Document.GetOrAddAppendixEntries(context.Language);
        var appendix = entries.FirstOrDefault(entry =>
            string.Equals(entry.Id, id, StringComparison.Ordinal));
        if (appendix is null)
        {
            throw new CliException(
                "appendix_not_found",
                $"没有这条附录：{id}。用 `galex voice script appendix list --json` 查看 id。");
        }

        var data = LanguageData(context);
        data["note"] = context.Document.Note;
        data["removed"] = BuildAppendixItem(appendix);
        var display = !string.IsNullOrWhiteSpace(appendix.Term)
            ? appendix.Term
            : !string.IsNullOrWhiteSpace(appendix.Reading)
                ? appendix.Reading
                : appendix.Id;
        var changes = new List<CliVoiceScriptChange>
        {
            new("entry", "附录条目", display, "（删除）")
        };
        entries.Remove(appendix);

        var heading = $"读音 / 称谓附录 · {context.Language} · {id}";
        return CompleteMutation(invocation, context.Project, context.Document, data, changes, heading, null);
    }

    private static CliResult CompleteMutation(
        CliInvocation invocation,
        CliProject project,
        VoiceScriptDocument document,
        Dictionary<string, object?> data,
        List<CliVoiceScriptChange> changes,
        string heading,
        object? item)
    {
        data["changes"] = changes;
        if (item is not null)
        {
            data["item"] = item;
        }

        var text = new StringBuilder();
        text.AppendLine(heading);
        if (changes.Count == 0)
        {
            data["applied"] = false;
            data["saved"] = false;
            text.AppendLine("没有变化，未写入。");
            return new CliResult
            {
                ExitCode = 0,
                Text = text.ToString(),
                Data = data
            };
        }

        if (!invocation.Apply)
        {
            data["applied"] = false;
            data["saved"] = false;
            text.AppendLine("未加 --apply，以下修改不会写入：");
            foreach (var change in changes)
            {
                text.AppendLine($"  {change.Label}：{change.From} → {change.To}");
            }

            return new CliResult
            {
                ExitCode = 1,
                Text = text.ToString(),
                Data = data
            };
        }

        CliVoiceScriptSupport.SaveDocument(project, document);
        ToolboxLog.Info($"[配音台本] 写入 {CliVoiceScriptSupport.ScriptRelativePath}：{heading}，{changes.Count} 项。");
        data["applied"] = true;
        data["saved"] = true;
        text.AppendLine($"已写入：{CliVoiceScriptSupport.ScriptRelativePath}（{changes.Count} 项变更）。");
        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static object BuildDetailItem(
        CliVoiceScriptLine line,
        VoiceScriptEntry entry,
        CliSpeakerDirectory speakers)
    {
        var verification = VoiceScriptVerifications.Normalize(entry.Verification);
        var status = CliVoiceScriptSupport.GetEffectiveStatus(entry, line);
        var statusText = CliVoiceScriptSupport.BuildStatusText(entry, line);
        var referenceSpeakerName = string.IsNullOrWhiteSpace(entry.ReferenceSpeaker)
            ? string.Empty
            : speakers.Describe(entry.ReferenceSpeaker).DisplayName;

        return new
        {
            RowId = line.RowId,
            StableRowId = line.StableRowId,
            Section = line.Section,
            Ordinal = line.Ordinal,
            Speaker = line.Speaker,
            SpeakerName = line.SpeakerName,
            RoleKey = line.RoleKey,
            SpeakerColor = line.SpeakerColor,
            SourceText = line.SourceText,
            ScriptText = line.ScriptText,
            TranslationMissing = line.TranslationMissing,
            IncludeInScript = entry.IncludeInScript,
            Verification = verification,
            VerificationLabel = VerificationLabel(verification),
            EffectiveStatus = status,
            StatusLabel = CliVoiceScriptSupport.StatusLabel(status),
            StatusText = statusText,
            Context = entry.Context,
            Direction = entry.Direction,
            Pronunciation = entry.Pronunciation,
            SoundContext = entry.SoundContext,
            LimitSeconds = entry.LimitSeconds,
            Notes = entry.Notes,
            AsRecordedText = entry.AsRecordedText,
            VerificationNote = entry.VerificationNote,
            ReferenceText = entry.ReferenceText,
            ReferenceSpeaker = entry.ReferenceSpeaker,
            ReferenceSpeakerName = referenceSpeakerName,
            CheckedAt = entry.CheckedAt,
            CheckedBy = entry.CheckedBy,
            Audio = BuildAudio(line, includePath: true)
        };
    }

    private static object BuildCastItem(
        string roleKey,
        VoiceScriptCastEntry entry,
        CliSpeakerInfo speaker)
    {
        var sourceType = VoiceScriptSourceTypes.Normalize(entry.SourceType);
        return new
        {
            RoleKey = roleKey,
            RoleName = speaker.DisplayName,
            RoleColor = speaker.ColorHex,
            SourceType = sourceType,
            SourceTypeLabel = VoiceScriptSourceTypes.Label(sourceType),
            Performer = entry.Performer ?? string.Empty,
            Provider = entry.Provider ?? string.Empty,
            RecordedOn = entry.RecordedOn ?? string.Empty,
            Authorization = entry.Authorization ?? string.Empty,
            Notes = entry.Notes ?? string.Empty
        };
    }

    private static object BuildAppendixItem(VoiceScriptAppendixEntry entry)
    {
        var kind = VoiceScriptAppendixKinds.Normalize(entry.Kind);
        return new
        {
            Id = entry.Id ?? string.Empty,
            Kind = kind,
            KindLabel = VoiceScriptAppendixKinds.Label(kind),
            Term = entry.Term ?? string.Empty,
            Reading = entry.Reading ?? string.Empty,
            Note = entry.Note ?? string.Empty
        };
    }

    private static void AddTextChange(
        List<CliVoiceScriptChange> changes,
        string field,
        string label,
        string? before,
        string? after)
    {
        var oldValue = before ?? string.Empty;
        var newValue = after ?? string.Empty;
        if (string.Equals(oldValue, newValue, StringComparison.Ordinal))
        {
            return;
        }

        changes.Add(new CliVoiceScriptChange(
            field,
            label,
            InlineText(oldValue),
            InlineText(newValue)));
    }

    private static void AddTimeChange(
        List<CliVoiceScriptChange> changes,
        string field,
        string label,
        DateTimeOffset? before,
        DateTimeOffset? after)
    {
        if (before == after)
        {
            return;
        }

        changes.Add(new CliVoiceScriptChange(
            field,
            label,
            FormatDateTimeValue(before),
            FormatDateTimeValue(after)));
    }

    private static string FormatDateTimeValue(DateTimeOffset? value) =>
        value is { } timestamp
            ? timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : "（未记录）";

    private static string FormatLimitSeconds(double? value) =>
        value is { } seconds
            ? seconds.ToString(CultureInfo.InvariantCulture)
            : "（未设置）";

    private static bool ParseInclude(string raw)
    {
        return raw.Trim().ToLowerInvariant() switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => throw new CliUsageException("--include 只能是 true 或 false。")
        };
    }

    private static double? ParseLimitSeconds(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value) ||
            double.IsInfinity(value) ||
            value < 0d)
        {
            throw new CliUsageException("--limit-seconds 必须是大于等于 0 的数字；传空值可清除。");
        }

        return value;
    }

    private static string ParseSourceType(string raw)
    {
        var value = raw.Trim().ToLowerInvariant();
        if (value == VoiceScriptSourceTypes.Unknown ||
            value == VoiceScriptSourceTypes.Human ||
            value == VoiceScriptSourceTypes.Ai)
        {
            return value;
        }

        throw new CliUsageException("--source-type 只能是 unknown、human 或 ai。");
    }

    private static string ParseAppendixKind(string raw)
    {
        var value = raw.Trim().ToLowerInvariant();
        if (value == VoiceScriptAppendixKinds.Pronunciation ||
            value == VoiceScriptAppendixKinds.Appellation)
        {
            return value;
        }

        throw new CliUsageException("--kind 只能是 pronunciation 或 appellation。");
    }

    private static string RequireVerificationState(CliInvocation invocation)
    {
        if (string.IsNullOrWhiteSpace(invocation.VerificationState))
        {
            throw new CliUsageException("`voice script verify` 必须给 --state <unchecked|match|differs>。");
        }

        var value = invocation.VerificationState.Trim().ToLowerInvariant();
        if (value is "unchecked" or "match" or "differs")
        {
            return value;
        }

        throw new CliUsageException("--state 只能是 unchecked、match 或 differs。");
    }

    private static string RequireRole(CliInvocation invocation)
    {
        if (string.IsNullOrWhiteSpace(invocation.Role))
        {
            throw new CliUsageException(
                "缺少 --role <角色键>。用 `galex voice script list --json` 或 `voice script cast list --json` 查看 roleKey。");
        }

        return invocation.Role.Trim();
    }

    private static string ResolveCastRoleKey(
        LanguageCommandContext context,
        string requestedRole,
        bool forWrite)
    {
        var input = requestedRole.Trim();
        if (input.Length == 0)
        {
            return string.Empty;
        }

        if (context.Document.FindCastEntry(context.Language, input) is not null)
        {
            return input;
        }

        var canonical = context.Speakers.CanonicalRoleKey(input);
        if (canonical.Length == 0)
        {
            return forWrite ? input : string.Empty;
        }

        if (forWrite || context.Document.FindCastEntry(context.Language, canonical) is not null)
        {
            return canonical;
        }

        return string.Empty;
    }

    private static string RequireId(CliInvocation invocation)
    {
        if (string.IsNullOrWhiteSpace(invocation.Id))
        {
            throw new CliUsageException(
                "缺少 --id <附录条目 ID>。用 `galex voice script appendix list --json` 查看 id。");
        }

        return invocation.Id.Trim();
    }

    private static bool HasLineFieldOptions(CliInvocation invocation) =>
        invocation.Include is not null ||
        invocation.Context is not null ||
        invocation.Direction is not null ||
        invocation.Pronunciation is not null ||
        invocation.SoundContext is not null ||
        invocation.LimitSeconds is not null ||
        invocation.Notes is not null;

    private static bool HasCastFieldOptions(CliInvocation invocation) =>
        invocation.SourceType is not null ||
        invocation.Performer is not null ||
        invocation.Provider is not null ||
        invocation.RecordedOn is not null ||
        invocation.Authorization is not null ||
        invocation.CastNotes is not null;

    private static bool HasAppendixFieldOptions(CliInvocation invocation) =>
        invocation.Kind is not null ||
        invocation.Term is not null ||
        invocation.Reading is not null ||
        invocation.Note is not null;

    private static VoiceScriptCastEntry NormalizeCast(VoiceScriptCastEntry entry) =>
        new()
        {
            SourceType = VoiceScriptSourceTypes.Normalize(entry.SourceType),
            Performer = (entry.Performer ?? string.Empty).Trim(),
            Provider = (entry.Provider ?? string.Empty).Trim(),
            RecordedOn = (entry.RecordedOn ?? string.Empty).Trim(),
            Authorization = (entry.Authorization ?? string.Empty).Trim(),
            Notes = (entry.Notes ?? string.Empty).Trim()
        };

    private static void CopyCast(VoiceScriptCastEntry source, VoiceScriptCastEntry target)
    {
        target.SourceType = source.SourceType;
        target.Performer = source.Performer;
        target.Provider = source.Provider;
        target.RecordedOn = source.RecordedOn;
        target.Authorization = source.Authorization;
        target.Notes = source.Notes;
    }

    private static LineCommandContext LoadLineContext(CliInvocation invocation)
    {
        var project = CliProject.Load(invocation.RequireProject());
        var chapter = project.ResolveChapter(invocation.RequireChapter());
        var language = CliVoiceScriptSupport.ResolveLanguage(project, invocation.RequireLanguage());
        var document = CliVoiceScriptSupport.LoadDocument(project);
        var speakers = CliSpeakerDirectory.Load(project);
        var lines = CliVoiceScriptSupport.LoadLines(project, chapter, language, speakers);
        return new LineCommandContext(project, chapter, language, document, speakers, lines);
    }

    private static LanguageCommandContext LoadLanguageContext(CliInvocation invocation)
    {
        var project = CliProject.Load(invocation.RequireProject());
        var language = CliVoiceScriptSupport.ResolveLanguage(project, invocation.RequireLanguage());
        var document = CliVoiceScriptSupport.LoadDocument(project);
        var speakers = CliSpeakerDirectory.Load(project);
        return new LanguageCommandContext(project, language, document, speakers);
    }

    private static Dictionary<string, object?> LineData(LineCommandContext context)
    {
        var data = CliVoiceScriptSupport.BaseData(context.Project, context.Language);
        data["chapter"] = context.Chapter.Code;
        data["chapterName"] = context.Chapter.Name;
        return data;
    }

    private static Dictionary<string, object?> LanguageData(LanguageCommandContext context) =>
        CliVoiceScriptSupport.BaseData(context.Project, context.Language);

    private static object BuildAudio(CliVoiceScriptLine line, bool includePath)
    {
        if (includePath)
        {
            return new
            {
                Mapped = !string.IsNullOrWhiteSpace(line.AudioPath),
                Path = line.AudioPath,
                FileName = AudioFileName(line.AudioPath),
                Exists = line.AudioExists,
                Locked = line.AudioLocked
            };
        }

        return new
        {
            Mapped = !string.IsNullOrWhiteSpace(line.AudioPath),
            FileName = AudioFileName(line.AudioPath),
            Exists = line.AudioExists,
            Locked = line.AudioLocked
        };
    }

    private static void AddSummary(
        LineSummary summary,
        CliVoiceScriptLine line,
        VoiceScriptEntry entry,
        string status)
    {
        summary.Total++;
        if (entry.IncludeInScript)
        {
            summary.Included++;
        }
        else
        {
            summary.NotIncluded++;
        }

        switch (status)
        {
            case "unchecked":
                summary.Unchecked++;
                break;
            case "match":
                summary.Match++;
                break;
            case "differs":
                summary.Differs++;
                break;
            case "needs_recheck":
                summary.NeedsRecheck++;
                break;
        }

        if (line.TranslationMissing)
        {
            summary.MissingTranslation++;
        }

        if (string.IsNullOrWhiteSpace(line.AudioPath))
        {
            summary.UnmappedAudio++;
        }
        else if (!line.AudioExists)
        {
            summary.MissingAudioFiles++;
        }

        if (line.AudioExists && line.AudioLocked)
        {
            summary.LockedAudio++;
        }
    }

    private static string BuildSummaryText(LineSummary summary) =>
        $"共 {summary.Total} 句：纳入 {summary.Included}，未纳入 {summary.NotIncluded}；"
        + $"未核对 {summary.Unchecked}，一致 {summary.Match}，有差异 {summary.Differs}，需重新核对 {summary.NeedsRecheck}；"
        + $"缺译文 {summary.MissingTranslation}，未映射 {summary.UnmappedAudio}，音频文件丢失 {summary.MissingAudioFiles}，"
        + $"音频已锁定 {summary.LockedAudio}。";

    private static string AudioText(CliVoiceScriptLine line)
    {
        if (string.IsNullOrWhiteSpace(line.AudioPath))
        {
            return "未映射";
        }

        var path = line.AudioPath;
        if (!line.AudioExists)
        {
            return $"{path}（文件丢失）";
        }

        return line.AudioLocked ? $"{path}（已锁定）" : path;
    }

    private static string BuildCheckedInfo(VoiceScriptEntry entry)
    {
        var parts = new List<string>();
        if (entry.CheckedAt is { } checkedAt)
        {
            parts.Add($"上次核对：{checkedAt.ToLocalTime():yyyy-MM-dd HH:mm}");
        }

        if (!string.IsNullOrWhiteSpace(entry.CheckedBy))
        {
            parts.Add(entry.CheckedBy);
        }

        return parts.Count == 0 ? "核对记录：未记录" : $"核对记录：{string.Join(" · ", parts)}";
    }

    private static void AppendSpeakerLine(StringBuilder text, CliVoiceScriptLine line)
    {
        var speakerText = line.SpeakerName;
        if (!string.IsNullOrWhiteSpace(line.Speaker) &&
            !string.Equals(line.Speaker.Trim(), line.SpeakerName, StringComparison.Ordinal))
        {
            speakerText += $"（{line.Speaker.Trim()}）";
        }

        var parts = new List<string>
        {
            $"说话人：{speakerText}",
            $"角色键：{(string.IsNullOrWhiteSpace(line.RoleKey) ? "（无）" : line.RoleKey)}",
            $"角色色：{(string.IsNullOrWhiteSpace(line.SpeakerColor) ? "（无）" : line.SpeakerColor)}"
        };
        text.AppendLine(string.Join(" · ", parts));
    }

    private static void AppendField(StringBuilder text, string label, string? value) =>
        text.AppendLine($"{label}：{InlineText(value)}");

    private static string InlineText(string? value)
    {
        if (value is null)
        {
            return "（空）";
        }

        return value.Length == 0
            ? "（空）"
            : value.Replace("\r\n", " ⏎ ").Replace("\r", " ⏎ ").Replace("\n", " ⏎ ");
    }

    private static string AudioFileName(string? path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFileName(path);

    private static string VerificationLabel(string normalized) =>
        normalized switch
        {
            VoiceScriptVerifications.Match => "一致",
            VoiceScriptVerifications.Differs => "有差异",
            _ => "未核对"
        };

    private static string YesNo(bool value) => value ? "是" : "否";

    private static string RequireRow(CliInvocation invocation)
    {
        if (string.IsNullOrWhiteSpace(invocation.Row))
        {
            throw new CliUsageException(
                "缺少 --row <行键>。用 `galex voice script list --json` 查看 rowId / stableRowId。");
        }

        return invocation.Row;
    }

    private static void RejectApply(CliInvocation invocation, string commandName)
    {
        if (invocation.Apply)
        {
            throw new CliUsageException($"`{commandName}` 是只读命令，不能加 --apply。");
        }
    }

    private sealed record LineCommandContext(
        CliProject Project,
        CliChapter Chapter,
        string Language,
        VoiceScriptDocument Document,
        CliSpeakerDirectory Speakers,
        List<CliVoiceScriptLine> Lines);

    private sealed record LanguageCommandContext(
        CliProject Project,
        string Language,
        VoiceScriptDocument Document,
        CliSpeakerDirectory Speakers);

    private sealed class LineSummary
    {
        public int Total { get; set; }

        public int Included { get; set; }

        public int NotIncluded { get; set; }

        public int Unchecked { get; set; }

        public int Match { get; set; }

        public int Differs { get; set; }

        public int NeedsRecheck { get; set; }

        public int MissingTranslation { get; set; }

        public int UnmappedAudio { get; set; }

        public int MissingAudioFiles { get; set; }

        public int LockedAudio { get; set; }
    }
}

internal sealed record CliVoiceScriptChange(
    string Field,
    string Label,
    string From,
    string To);
