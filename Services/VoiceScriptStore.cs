using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalExcleTools.Services;

/// <summary>
/// 配音台本的读写：<c>{项目}/Tools/story.voice-script.json</c>。
///
/// <para>
/// 剧情正文、译文和语音映射分别留在自己的文件里；这里只落台本字段。
/// 读坏了不静默清空重写 —— 这份文件本身要作为记录使用。
/// </para>
/// </summary>
internal sealed class VoiceScriptStore
{
    public const string FileName = "story.voice-script.json";

    public const string DefaultNote = "录制时未提供台本；本表为录制后补建。";

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string GetPath(ProjectInfo project) =>
        Path.Combine(project.Path, WorkspacePathUtility.ToolsFolderName, FileName);

    public VoiceScriptDocument Load(ProjectInfo project)
    {
        var path = GetPath(project);
        if (!File.Exists(path))
        {
            var now = DateTimeOffset.Now;
            return new VoiceScriptDocument
            {
                CreatedAt = now,
                UpdatedAt = now,
                Note = DefaultNote
            };
        }

        try
        {
            var stored = JsonSerializer.Deserialize<VoiceScriptDocument>(File.ReadAllText(path), JsonOptions)
                ?? new VoiceScriptDocument();
            return Normalize(stored);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw new InvalidOperationException($"读取配音台本失败：{path}\n{error.Message}", error);
        }
    }

    public void Save(ProjectInfo project, VoiceScriptDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var now = DateTimeOffset.Now;
        if (document.CreatedAt == default)
        {
            document.CreatedAt = now;
        }

        document.UpdatedAt = now;
        Normalize(document);
        if (document.SchemaVersion < VoiceScriptDocument.CurrentSchemaVersion)
        {
            document.SchemaVersion = VoiceScriptDocument.CurrentSchemaVersion;
        }

        var path = GetPath(project);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFileWriter.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new InvalidOperationException($"保存配音台本失败：{path}\n{error.Message}", error);
        }
    }

    private static VoiceScriptDocument Normalize(VoiceScriptDocument document)
    {
        document.SchemaVersion = document.SchemaVersion <= 0
            ? VoiceScriptDocument.CurrentSchemaVersion
            : document.SchemaVersion;
        document.Note = string.IsNullOrWhiteSpace(document.Note) ? DefaultNote : document.Note.Trim();

        var normalized = new Dictionary<string, Dictionary<string, VoiceScriptEntry>>(StringComparer.OrdinalIgnoreCase);
        if (document.Lines is not null)
        {
            foreach (var (rowId, byLanguage) in document.Lines)
            {
                if (string.IsNullOrWhiteSpace(rowId) || byLanguage is null)
                {
                    continue;
                }

                var normalizedLanguages = new Dictionary<string, VoiceScriptEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var (language, entry) in byLanguage)
                {
                    if (string.IsNullOrWhiteSpace(language))
                    {
                        continue;
                    }

                    var normalizedEntry = entry ?? new VoiceScriptEntry();
                    NormalizeEntry(normalizedEntry);
                    normalizedLanguages[language] = normalizedEntry;
                }

                if (normalizedLanguages.Count > 0)
                {
                    normalized[rowId] = normalizedLanguages;
                }
            }
        }

        document.Lines = normalized;
        NormalizeCast(document);
        NormalizeAppendix(document);
        return document;
    }

    private static void NormalizeCast(VoiceScriptDocument document)
    {
        var normalized = new Dictionary<string, Dictionary<string, VoiceScriptCastEntry>>(
            StringComparer.OrdinalIgnoreCase);
        if (document.Cast is not null)
        {
            foreach (var (language, byRole) in document.Cast)
            {
                var normalizedLanguage = language?.Trim();
                if (string.IsNullOrEmpty(normalizedLanguage) || byRole is null)
                {
                    continue;
                }

                var normalizedRoles = new Dictionary<string, VoiceScriptCastEntry>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var (roleKey, entry) in byRole)
                {
                    var normalizedRoleKey = roleKey?.Trim();
                    if (string.IsNullOrEmpty(normalizedRoleKey) || entry is null)
                    {
                        continue;
                    }

                    NormalizeCastEntry(entry);
                    if (!entry.IsEmpty)
                    {
                        normalizedRoles[normalizedRoleKey] = entry;
                    }
                }

                if (normalizedRoles.Count > 0)
                {
                    normalized[normalizedLanguage] = normalizedRoles;
                }
            }
        }

        document.Cast = normalized;
    }

    private static void NormalizeCastEntry(VoiceScriptCastEntry entry)
    {
        entry.SourceType = VoiceScriptSourceTypes.Normalize(entry.SourceType);
        entry.Performer = (entry.Performer ?? string.Empty).Trim();
        entry.Provider = (entry.Provider ?? string.Empty).Trim();
        entry.RecordedOn = (entry.RecordedOn ?? string.Empty).Trim();
        entry.Authorization = (entry.Authorization ?? string.Empty).Trim();
        entry.Notes = (entry.Notes ?? string.Empty).Trim();
    }

    private static void NormalizeAppendix(VoiceScriptDocument document)
    {
        var normalized = new Dictionary<string, List<VoiceScriptAppendixEntry>>(
            StringComparer.OrdinalIgnoreCase);
        if (document.Appendix is not null)
        {
            foreach (var (language, entries) in document.Appendix)
            {
                var normalizedLanguage = language?.Trim();
                if (string.IsNullOrEmpty(normalizedLanguage) || entries is null)
                {
                    continue;
                }

                var normalizedEntries = new List<VoiceScriptAppendixEntry>();
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in entries)
                {
                    if (entry is null)
                    {
                        continue;
                    }

                    NormalizeAppendixEntry(entry);
                    if (entry.Term.Length == 0 && entry.Reading.Length == 0 && entry.Note.Length == 0)
                    {
                        continue;
                    }

                    if (entry.Id.Length == 0 || !seenIds.Add(entry.Id))
                    {
                        entry.Id = Guid.NewGuid().ToString("N");
                        seenIds.Add(entry.Id);
                    }

                    normalizedEntries.Add(entry);
                }

                if (normalizedEntries.Count > 0)
                {
                    normalized[normalizedLanguage] = normalizedEntries;
                }
            }
        }

        document.Appendix = normalized;
    }

    private static void NormalizeAppendixEntry(VoiceScriptAppendixEntry entry)
    {
        entry.Id = (entry.Id ?? string.Empty).Trim();
        entry.Kind = VoiceScriptAppendixKinds.Normalize(entry.Kind);
        entry.Term = (entry.Term ?? string.Empty).Trim();
        entry.Reading = (entry.Reading ?? string.Empty).Trim();
        entry.Note = (entry.Note ?? string.Empty).Trim();
    }

    private static void NormalizeEntry(VoiceScriptEntry entry)
    {
        entry.Context ??= string.Empty;
        entry.Direction ??= string.Empty;
        entry.Pronunciation ??= string.Empty;
        entry.SoundContext ??= string.Empty;
        entry.Notes ??= string.Empty;
        entry.AsRecordedText ??= string.Empty;
        entry.VerificationNote ??= string.Empty;
        entry.ReferenceText ??= string.Empty;
        entry.ReferenceSpeaker ??= string.Empty;
        entry.CheckedBy ??= string.Empty;
        entry.Verification = VoiceScriptVerifications.Normalize(entry.Verification);

        if (entry.LimitSeconds is { } limit && (double.IsNaN(limit) || double.IsInfinity(limit)))
        {
            entry.LimitSeconds = null;
        }
    }
}
