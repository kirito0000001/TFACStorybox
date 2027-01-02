using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>配音台本 CLI 读取出来的一行台词；字段口径对齐配音台本页。</summary>
internal sealed class CliVoiceScriptLine
{
    public string RowId { get; init; } = string.Empty;

    public string StableRowId { get; init; } = string.Empty;

    public string ChapterCode { get; init; } = string.Empty;

    public int Section { get; init; }

    public int Ordinal { get; init; }

    public string Speaker { get; init; } = string.Empty;

    public string SpeakerName { get; init; } = string.Empty;

    public string RoleKey { get; init; } = string.Empty;

    public string? SpeakerColor { get; init; }

    public string SourceText { get; init; } = string.Empty;

    public string ScriptText { get; init; } = string.Empty;

    public bool TranslationMissing { get; init; }

    public string? AudioPath { get; init; }

    public bool AudioExists { get; init; }

    public bool AudioLocked { get; init; }
}

/// <summary>说话人显示名、分组键和角色固定色。</summary>
internal sealed class CliSpeakerInfo
{
    public string RawSpeaker { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string RoleKey { get; init; } = string.Empty;

    public string? ColorHex { get; init; }
}

/// <summary>
/// CLI 里的说话人目录。颜色和角色键的口径照桌面端：
/// 角色目录里按代号和中文名各登记一次；有角色代表色用代表色，没角色/没颜色用名字算稳定色。
/// </summary>
internal sealed class CliSpeakerDirectory
{
    private const string CharacterFolderName = "立绘";
    private const string CharacterMetaFileName = "character.json";
    private static readonly Regex WhitespaceRun = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex HexColorPattern = new("^#?[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions MetaJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly Dictionary<string, CliCharacter> _byKey;

    private CliSpeakerDirectory(Dictionary<string, CliCharacter> byKey)
    {
        _byKey = byKey;
    }

    public static CliSpeakerDirectory Load(CliProject project)
    {
        var directory = new Dictionary<string, CliCharacter>(StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(project.RootPath, "Assets", CharacterFolderName);
        if (!Directory.Exists(root))
        {
            return new CliSpeakerDirectory(directory);
        }

        List<string> folders;
        try
        {
            folders = Directory.EnumerateDirectories(root).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"读取角色目录失败，说话人将退回原始名字和生成色：{root}", error);
            return new CliSpeakerDirectory(directory);
        }

        var characters = folders
            .Select(ReadCharacter)
            .OrderBy(character => character.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(character => character.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(character => character.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var character in characters)
        {
            var codeKey = NormalizeSpeakerKey(character.Code);
            if (codeKey.Length > 0)
            {
                directory[codeKey] = character;
            }

            var nameKey = NormalizeSpeakerKey(character.Name);
            if (nameKey.Length > 0)
            {
                directory[nameKey] = character;
            }
        }

        return new CliSpeakerDirectory(directory);
    }

    public static string NormalizeSpeakerKey(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        text = text.Normalize(NormalizationForm.FormKC);
        return WhitespaceRun.Replace(text, " ").Trim();
    }

    public CliSpeakerInfo Describe(string? rawSpeaker)
    {
        var raw = (rawSpeaker ?? string.Empty).Trim();
        var key = NormalizeSpeakerKey(raw);
        if (key.Length == 0)
        {
            return new CliSpeakerInfo
            {
                RawSpeaker = rawSpeaker ?? string.Empty,
                DisplayName = CliVoiceScriptSupport.UnmarkedSpeakerLabel,
                RoleKey = CliVoiceScriptSupport.UnmarkedRoleKey
            };
        }

        if (_byKey.TryGetValue(key, out var character))
        {
            var code = NormalizeSpeakerKey(character.Code);
            return new CliSpeakerInfo
            {
                RawSpeaker = rawSpeaker ?? string.Empty,
                DisplayName = character.Name,
                RoleKey = code.Length > 0 ? code : key,
                ColorHex = character.ColorHex
            };
        }

        return new CliSpeakerInfo
        {
            RawSpeaker = rawSpeaker ?? string.Empty,
            DisplayName = raw,
            RoleKey = key,
            ColorHex = CreateGeneratedColorHex(key)
        };
    }

    public CliSpeakerInfo DescribeRole(string? roleKey)
    {
        var trimmed = (roleKey ?? string.Empty).Trim();
        if (string.Equals(trimmed, CliVoiceScriptSupport.UnmarkedRoleKey, StringComparison.OrdinalIgnoreCase))
        {
            return new CliSpeakerInfo
            {
                RawSpeaker = trimmed,
                DisplayName = CliVoiceScriptSupport.UnmarkedSpeakerLabel,
                RoleKey = CliVoiceScriptSupport.UnmarkedRoleKey
            };
        }

        var key = NormalizeSpeakerKey(trimmed);
        if (key.Length == 0)
        {
            return new CliSpeakerInfo
            {
                RawSpeaker = trimmed,
                DisplayName = trimmed,
                RoleKey = trimmed
            };
        }

        if (_byKey.TryGetValue(key, out var character))
        {
            return new CliSpeakerInfo
            {
                RawSpeaker = trimmed,
                DisplayName = character.Name,
                RoleKey = key,
                ColorHex = character.ColorHex
            };
        }

        return new CliSpeakerInfo
        {
            RawSpeaker = trimmed,
            DisplayName = trimmed,
            RoleKey = key,
            ColorHex = CreateGeneratedColorHex(key)
        };
    }

    public string CanonicalRoleKey(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (string.Equals(trimmed, CliVoiceScriptSupport.UnmarkedRoleKey, StringComparison.OrdinalIgnoreCase))
        {
            return CliVoiceScriptSupport.UnmarkedRoleKey;
        }

        var key = NormalizeSpeakerKey(trimmed);
        if (key.Length > 0 &&
            _byKey.TryGetValue(key, out var character))
        {
            var code = NormalizeSpeakerKey(character.Code);
            if (code.Length > 0)
            {
                return code;
            }
        }

        return key;
    }

    private static CliCharacter ReadCharacter(string path)
    {
        var folderName = Path.GetFileName(path);
        var metaPath = Path.Combine(path, CharacterMetaFileName);
        CharacterMetaFile? meta = null;
        if (File.Exists(metaPath))
        {
            try
            {
                meta = JsonSerializer.Deserialize<CharacterMetaFile>(
                    File.ReadAllText(metaPath),
                    MetaJsonOptions);
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                meta = null;
            }
        }

        var name = string.IsNullOrWhiteSpace(meta?.Name) ? folderName : meta!.Name!.Trim();
        var code = string.IsNullOrWhiteSpace(meta?.Code) ? folderName : meta!.Code!.Trim();
        return new CliCharacter(name, code, NormalizeCharacterColorHex(meta?.ColorHex), path);
    }

    private static string NormalizeCharacterColorHex(string? value)
    {
        const string defaultColor = "#008F8D";
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultColor;
        }

        var trimmed = value.Trim();
        if (!HexColorPattern.IsMatch(trimmed))
        {
            return defaultColor;
        }

        var normalized = trimmed.StartsWith('#')
            ? "#" + trimmed[1..].ToUpperInvariant()
            : "#" + trimmed.ToUpperInvariant();
        return string.Equals(normalized, "#D9E8FF", StringComparison.OrdinalIgnoreCase)
            ? defaultColor
            : normalized;
    }

    private static string CreateGeneratedColorHex(string speakerKey)
    {
        // 和配音台本 / 文本语音页同一条：不能用 string.GetHashCode()，它每个进程不同。
        var hash = 0;
        foreach (var character in speakerKey)
        {
            hash = unchecked(hash * 31 + character) & 0x7FFFFFFF;
        }

        var (red, green, blue) = FromHsl(hash % 360, 0.55, 0.58);
        return $"#{red:X2}{green:X2}{blue:X2}";
    }

    private static (byte Red, byte Green, byte Blue) FromHsl(double hueDegrees, double saturation, double lightness)
    {
        var chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        var hue = hueDegrees / 60d;
        var x = chroma * (1 - Math.Abs(hue % 2 - 1));
        var (r1, g1, b1) = hue switch
        {
            < 1 => (chroma, x, 0d),
            < 2 => (x, chroma, 0d),
            < 3 => (0d, chroma, x),
            < 4 => (0d, x, chroma),
            < 5 => (x, 0d, chroma),
            _ => (chroma, 0d, x)
        };
        var m = lightness - chroma / 2;
        return (
            (byte)Math.Round((r1 + m) * 255),
            (byte)Math.Round((g1 + m) * 255),
            (byte)Math.Round((b1 + m) * 255));
    }

    private sealed class CharacterMetaFile
    {
        public string? Name { get; set; }

        public string? Code { get; set; }

        public string? ColorHex { get; set; }
    }

    private sealed record CliCharacter(string Name, string Code, string ColorHex, string Path);
}

/// <summary>配音台本 CLI 的数据读取与公共口径。</summary>
internal static class CliVoiceScriptSupport
{
    public const string UnmarkedSpeakerLabel = "（未标注说话人）";
    public const string UnmarkedRoleKey = "__unmarked__";

    private const string StoryDocumentFileName = "story.document.json";
    private const string LocalizationFileName = "story.localization.json";

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string ScriptRelativePath =>
        $"Tools/{VoiceScriptStore.FileName}";

    public static IReadOnlyList<string> LanguageOptions(CliProject project)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (project.VoiceSettings.Languages is { } languages)
        {
            foreach (var language in languages)
            {
                if (string.IsNullOrWhiteSpace(language) || !seen.Add(language))
                {
                    continue;
                }

                result.Add(language);
            }
        }

        if (result.Count == 0)
        {
            result.Add(VoiceTrackSettings.DefaultLanguage);
        }

        return result;
    }

    public static string SourceLanguage(CliProject project) => LanguageOptions(project)[0];

    public static string ResolveLanguage(CliProject project, string requested)
    {
        var input = requested.Trim();
        var available = LanguageOptions(project);
        var match = available.FirstOrDefault(language =>
            string.Equals(language, input, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            return match;
        }

        throw new CliException(
            "language_not_found",
            $"台本语种不在项目语种列表里：{input}。可用语种：{string.Join("、", available)}");
    }

    public static VoiceScriptDocument LoadDocument(CliProject project)
    {
        try
        {
            return new VoiceScriptStore().Load(project.Info);
        }
        catch (InvalidOperationException error)
        {
            throw new CliException("voice_script_invalid", error.Message);
        }
    }

    public static void SaveDocument(CliProject project, VoiceScriptDocument document)
    {
        try
        {
            new VoiceScriptStore().Save(project.Info, document);
        }
        catch (InvalidOperationException error)
        {
            throw new CliException("voice_script_write_failed", error.Message);
        }
    }

    public static Dictionary<string, object?> BaseData(CliProject project, string language)
    {
        return new Dictionary<string, object?>
        {
            ["project"] = project.RootPath,
            ["projectName"] = project.Info.Name,
            ["projectCode"] = project.Info.Code,
            ["language"] = language,
            ["sourceLanguage"] = SourceLanguage(project),
            ["scriptFile"] = ScriptRelativePath
        };
    }

    public static List<CliVoiceScriptLine> LoadLines(
        CliProject project,
        CliChapter chapter,
        string language,
        CliSpeakerDirectory speakers)
    {
        var sourceLanguage = SourceLanguage(project);
        Dictionary<string, string>? translationMap = string.Equals(language, sourceLanguage, StringComparison.OrdinalIgnoreCase)
            ? null
            : LoadLanguageLocalization(project, language);
        var voiceMap = LoadVoiceMap(project);
        var rows = LoadStoryRows(project, chapter);
        var result = new List<CliVoiceScriptLine>(rows.Count);

        foreach (var row in rows)
        {
            var speaker = speakers.Describe(row.Speaker);
            var scriptText = row.Text;
            var translationMissing = false;
            if (translationMap is not null &&
                TryGetTranslation(translationMap, row.RowId, out var translated))
            {
                scriptText = translated;
            }
            else if (!string.Equals(language, sourceLanguage, StringComparison.OrdinalIgnoreCase))
            {
                translationMissing = true;
            }

            string? audioPath = null;
            var audioExists = false;
            var audioLocked = false;
            if (voiceMap.Voices.TryGetValue(row.RowId, out var byLanguage) &&
                byLanguage is not null &&
                byLanguage.TryGetValue(language, out var mappedPath) &&
                !string.IsNullOrWhiteSpace(mappedPath))
            {
                audioPath = mappedPath;
                audioExists = File.Exists(mappedPath);
                audioLocked = project.IsLocked(mappedPath);
            }

            result.Add(new CliVoiceScriptLine
            {
                RowId = row.RowId,
                StableRowId = row.StableRowId,
                ChapterCode = chapter.Code,
                Section = row.Section,
                Ordinal = row.Ordinal,
                Speaker = row.Speaker,
                SpeakerName = speaker.DisplayName,
                RoleKey = speaker.RoleKey,
                SpeakerColor = speaker.ColorHex,
                SourceText = row.Text,
                ScriptText = scriptText,
                TranslationMissing = translationMissing,
                AudioPath = audioPath,
                AudioExists = audioExists,
                AudioLocked = audioLocked
            });
        }

        return result;
    }

    public static CliVoiceScriptLine FindLine(IReadOnlyList<CliVoiceScriptLine> lines, string selector)
    {
        var input = selector.Trim();
        if (input.Length == 0)
        {
            throw new CliUsageException("缺少 --row <行键>。行键用 `galex voice script list --json` 里的 rowId 或 stableRowId。");
        }

        var matches = lines
            .Where(line =>
                string.Equals(line.RowId, input, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(line.StableRowId, input, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 1)
        {
            return matches[0];
        }

        if (matches.Count > 1)
        {
            throw new CliException("row_ambiguous", $"--row 匹配到多行：{input}");
        }

        throw new CliException("row_not_found", $"本章找不到这一行：{input}");
    }

    public static string GetEffectiveStatus(VoiceScriptEntry entry, CliVoiceScriptLine line)
    {
        if (!entry.IncludeInScript)
        {
            return "not_included";
        }

        var verification = VoiceScriptVerifications.Normalize(entry.Verification);
        if (verification == VoiceScriptVerifications.Unchecked)
        {
            return "unchecked";
        }

        if (!string.Equals(entry.ReferenceText ?? string.Empty, line.ScriptText, StringComparison.Ordinal) ||
            !string.Equals(entry.ReferenceSpeaker ?? string.Empty, line.Speaker ?? string.Empty, StringComparison.Ordinal))
        {
            return "needs_recheck";
        }

        return verification == VoiceScriptVerifications.Differs ? "differs" : "match";
    }

    public static string StatusLabel(string status) =>
        status switch
        {
            "not_included" => "未纳入",
            "match" => "一致",
            "differs" => "有差异",
            "needs_recheck" => "需重新核对",
            _ => "未核对"
        };

    public static string BuildStatusText(VoiceScriptEntry entry, CliVoiceScriptLine line)
    {
        var parts = new List<string>
        {
            StatusLabel(GetEffectiveStatus(entry, line))
        };
        if (line.TranslationMissing)
        {
            parts.Add("缺译文");
        }

        if (string.IsNullOrWhiteSpace(line.AudioPath))
        {
            parts.Add("未映射");
        }
        else if (!line.AudioExists)
        {
            parts.Add("音频文件丢失");
        }
        else if (line.AudioLocked)
        {
            parts.Add("音频已锁定");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// 读章节台词行。稳定 ID 修复、section 号、跳过空正文和缺译文口径都和桌面端
    /// StoryDocumentRepository + ProjectTextDataService 保持同一套；改桌面端读取规则时同步这里。
    /// </summary>
    private static List<StoryRowData> LoadStoryRows(CliProject project, CliChapter chapter)
    {
        var path = Path.Combine(chapter.FolderPath, StoryDocumentFileName);
        if (!File.Exists(path))
        {
            throw new CliException(
                "story_document_missing",
                $"章节还没有新版 StoryDocument，无法读取台词：{path}");
        }

        StoryDocumentFileDto? document;
        try
        {
            document = JsonSerializer.Deserialize<StoryDocumentFileDto>(File.ReadAllText(path), ReadJsonOptions);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw new CliException("story_document_invalid", $"读取章节台词失败：{path}\n{error.Message}");
        }

        if (document is null)
        {
            throw new CliException("story_document_invalid", $"章节台词文件无法解析：{path}");
        }

        var rows = new List<StoryRowData>();
        var assignedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowOrdinal = 0;
        if (document.Sections is not { } sections)
        {
            return rows;
        }

        foreach (var section in sections)
        {
            var sectionNumber = Math.Max(1, section.Number);
            if (section.Lines is not { } lines)
            {
                continue;
            }

            foreach (var line in lines)
            {
                var stableId = line.StableId ?? string.Empty;
                if (!Guid.TryParseExact(stableId, "N", out _) || !assignedIds.Add(stableId))
                {
                    stableId = CreateRepairedStableId(chapter.Code, rowOrdinal, assignedIds);
                }

                var text = GetCell(line.Cells, "Tesxt");
                if (!string.IsNullOrWhiteSpace(text))
                {
                    rows.Add(new StoryRowData(
                        $"{chapter.Code}#id#{stableId}",
                        stableId,
                        Math.Max(1, sectionNumber),
                        rowOrdinal + 1,
                        text,
                        GetCell(line.Cells, "TalkChar")));
                }

                rowOrdinal++;
            }
        }

        return rows;
    }

    private static string CreateRepairedStableId(
        string chapterCode,
        int rowOrdinal,
        HashSet<string> assignedIds)
    {
        for (var attempt = 0; ; attempt++)
        {
            var seed = $"{chapterCode}\u001f{rowOrdinal}\u001f{attempt}";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
            var id = new Guid(hash.AsSpan(0, 16)).ToString("N");
            if (assignedIds.Add(id))
            {
                return id;
            }
        }
    }

    private static string GetCell(Dictionary<string, string>? cells, string column)
    {
        if (cells is null)
        {
            return string.Empty;
        }

        if (cells.TryGetValue(column, out var exact))
        {
            return exact ?? string.Empty;
        }

        foreach (var pair in cells)
        {
            if (string.Equals(pair.Key, column, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value ?? string.Empty;
            }
        }

        return string.Empty;
    }

    private static Dictionary<string, string>? LoadLanguageLocalization(CliProject project, string language)
    {
        var path = Path.Combine(project.RootPath, "Tools", LocalizationFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        LocalizationFileDto? file;
        try
        {
            file = JsonSerializer.Deserialize<LocalizationFileDto>(File.ReadAllText(path), ReadJsonOptions);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"读取本地化文件失败，译文按缺失处理：{path}", error);
            return null;
        }

        if (file?.Languages is not { } languages)
        {
            return null;
        }

        foreach (var pair in languages)
        {
            if (string.Equals(pair.Key, language, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static bool TryGetTranslation(
        Dictionary<string, string>? map,
        string rowId,
        out string translated)
    {
        translated = string.Empty;
        if (map is null)
        {
            return false;
        }

        if (map.TryGetValue(rowId, out var value) &&
            !string.IsNullOrWhiteSpace(value))
        {
            translated = value;
            return true;
        }

        foreach (var pair in map)
        {
            if (string.Equals(pair.Key, rowId, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(pair.Value))
            {
                translated = pair.Value;
                return true;
            }
        }

        return false;
    }

    private static CliVoiceMapDocument LoadVoiceMap(CliProject project)
    {
        try
        {
            return project.VoiceMapStore.Load();
        }
        catch (CliException error)
        {
            ToolboxLog.Warn($"读取语音映射失败，台本里的音频状态按未映射处理：{error.Message}");
            return new CliVoiceMapDocument();
        }
    }

    private sealed record StoryRowData(
        string RowId,
        string StableRowId,
        int Section,
        int Ordinal,
        string Text,
        string Speaker);

    private sealed class StoryDocumentFileDto
    {
        public List<StorySectionDto>? Sections { get; set; }
    }

    private sealed class StorySectionDto
    {
        public int Number { get; set; }

        public List<StoryLineDto>? Lines { get; set; }
    }

    private sealed class StoryLineDto
    {
        public string? StableId { get; set; }

        public Dictionary<string, string>? Cells { get; set; }
    }

    private sealed class LocalizationFileDto
    {
        public Dictionary<string, Dictionary<string, string>>? Languages { get; set; }
    }
}
