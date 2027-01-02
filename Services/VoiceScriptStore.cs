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
        if (document.SchemaVersion <= 0)
        {
            document.SchemaVersion = VoiceScriptDocument.CurrentSchemaVersion;
        }

        if (string.IsNullOrWhiteSpace(document.Note))
        {
            document.Note = DefaultNote;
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
        return document;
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
