using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>
/// 语音映射文件（<c>Tools/story.voice-map.json</c>）的 CLI 版本。
/// 路径在内存中以绝对路径使用，写盘时再按桌面端规则转回项目相对路径。
/// </summary>
internal sealed class CliVoiceMapDocument
{
    public int SchemaVersion { get; set; } = 2;

    public Dictionary<string, Dictionary<string, string>> Voices { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<(string RowId, string Language, string Path)> EnumerateEntries()
    {
        foreach (var (rowId, byLanguage) in Voices)
        {
            if (string.IsNullOrWhiteSpace(rowId) || byLanguage is null)
            {
                continue;
            }

            foreach (var (language, path) in byLanguage)
            {
                if (string.IsNullOrWhiteSpace(language) || string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                yield return (rowId, language, path);
            }
        }
    }

    public List<string> GetLanguages() =>
        EnumerateEntries()
            .Select(entry => entry.Language)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(language => language, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// 把映射表里指向 <paramref name="oldPath"/> 的条目改到 <paramref name="newPath"/>。
    /// 优先比绝对路径，再比“同目录 + 同名”，兜住分隔符与大小写差异（和桌面端改名一致）。
    /// </summary>
    public int UpdatePath(string oldPath, string newPath)
    {
        var oldFull = Path.GetFullPath(oldPath);
        var newFull = Path.GetFullPath(newPath);
        var oldName = Path.GetFileName(oldFull);
        var oldDirectory = Path.GetDirectoryName(oldFull);
        var changed = 0;

        foreach (var byLanguage in Voices.Values)
        {
            if (byLanguage is null)
            {
                continue;
            }

            foreach (var language in byLanguage.Keys.ToList())
            {
                var current = byLanguage[language];
                if (string.IsNullOrWhiteSpace(current))
                {
                    continue;
                }

                string currentFull;
                try
                {
                    currentFull = Path.GetFullPath(current);
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                var samePath = string.Equals(currentFull, oldFull, StringComparison.OrdinalIgnoreCase);
                var sameNameInSameFolder =
                    string.Equals(Path.GetFileName(currentFull), oldName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Path.GetDirectoryName(currentFull), oldDirectory, StringComparison.OrdinalIgnoreCase);
                if (!samePath && !sameNameInSameFolder)
                {
                    continue;
                }

                byLanguage[language] = newFull;
                changed++;
            }
        }

        return changed;
    }
}

internal sealed class CliVoiceMapStore
{
    private const string RelativePath = "Tools/story.voice-map.json";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _projectRoot;

    public CliVoiceMapStore(string projectRoot)
    {
        _projectRoot = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public string FilePath => Path.Combine(_projectRoot, "Tools", "story.voice-map.json");

    public CliVoiceMapDocument Load()
    {
        if (!File.Exists(FilePath))
        {
            return new CliVoiceMapDocument();
        }

        CliVoiceMapDocument? stored;
        try
        {
            stored = JsonSerializer.Deserialize<CliVoiceMapDocument>(File.ReadAllText(FilePath), ReadOptions);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw new CliException("voice_map_invalid", $"读取语音映射失败：{FilePath}\n{error.Message}");
        }

        var raw = stored ?? new CliVoiceMapDocument();
        var resolved = new CliVoiceMapDocument
        {
            SchemaVersion = raw.SchemaVersion > 0 ? raw.SchemaVersion : 2
        };

        if (raw.Voices is not null)
        {
            foreach (var (rowId, byLanguage) in raw.Voices)
            {
                if (string.IsNullOrWhiteSpace(rowId) || byLanguage is null)
                {
                    continue;
                }

                var normalizedLanguages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (language, path) in byLanguage)
                {
                    if (string.IsNullOrWhiteSpace(language) || string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    try
                    {
                        var full = Path.IsPathRooted(path)
                            ? path
                            : Path.Combine(_projectRoot, path);
                        normalizedLanguages[language] = Path.GetFullPath(full);
                    }
                    catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        throw new CliException("voice_map_invalid", $"语音映射里有无法解析的路径：{path}\n{error.Message}");
                    }
                }

                if (normalizedLanguages.Count > 0)
                {
                    resolved.Voices[rowId] = normalizedLanguages;
                }
            }
        }

        return resolved;
    }

    public void Save(CliVoiceMapDocument document)
    {
        var portable = new CliVoiceMapDocument
        {
            SchemaVersion = document.SchemaVersion > 0 ? document.SchemaVersion : 2
        };

        var prefix = _projectRoot + Path.DirectorySeparatorChar;
        foreach (var (rowId, byLanguage) in document.Voices)
        {
            if (string.IsNullOrWhiteSpace(rowId) || byLanguage is null)
            {
                continue;
            }

            var portableLanguages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (language, path) in byLanguage)
            {
                if (string.IsNullOrWhiteSpace(language) || string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                string portablePath;
                try
                {
                    var full = Path.GetFullPath(path);
                    portablePath = full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        ? Path.GetRelativePath(_projectRoot, full)
                        : full;
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    throw new CliException("voice_map_invalid", $"写回语音映射时路径无效：{path}\n{error.Message}");
                }

                portableLanguages[language] = portablePath;
            }

            if (portableLanguages.Count > 0)
            {
                portable.Voices[rowId] = portableLanguages;
            }
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            AtomicFileWriter.WriteAllText(FilePath, JsonSerializer.Serialize(portable, WriteOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new CliException("voice_map_write_failed", $"保存语音映射失败：{FilePath}\n{error.Message}");
        }
    }

    /// <summary>映射文件相对项目根的统一写法，供帮助/报告展示。</summary>
    public static string DisplayPath => RelativePath;
}
