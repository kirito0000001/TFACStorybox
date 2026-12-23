using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

internal sealed class AudioAssetService
{
    /// <summary>导入和改名使用的中转文件前缀；<see cref="GetFilePaths"/> 不把它们当素材。</summary>
    private static readonly string[] TemporaryPrefixes =
        ["__audio_", "__bgm_", "__sc_", "__se_"];

    /// <summary>素材库里实际存放的格式：一律 PCM WAV。</summary>
    public static readonly string[] Extensions = [".wav"];

    /// <summary>
    /// 导入时**接受**的格式：一切 ffmpeg 能解码的常见音频/视频音轨。
    /// 导入流程会统一转成 PCM WAV 再落进素材库，所以这里只决定"选什么/拖什么"。
    /// </summary>
    public static readonly string[] ImportExtensions =
    [
        ".wav", ".mp3", ".flac", ".ogg", ".opus", ".m4a", ".aac", ".wma",
        ".aiff", ".aif", ".ape", ".wv", ".mp4", ".mkv", ".mov", ".webm"
    ];

    public static string GetDisplayName(AudioAssetKind kind)
    {
        return kind switch
        {
            AudioAssetKind.Music => "音乐",
            AudioAssetKind.Ambient => "环境音",
            AudioAssetKind.SoundEffect => "特殊音效",
            _ => "音频"
        };
    }

    public static string GetPrefix(AudioAssetKind kind)
    {
        return kind switch
        {
            AudioAssetKind.Music => "BGM",
            AudioAssetKind.Ambient => "Sc",
            AudioAssetKind.SoundEffect => "SE",
            _ => "Audio"
        };
    }

    public int ImportFiles(AudioAssetKind kind, string folderPath, IEnumerable<string> sourcePaths)
    {
        var validSourcePaths = sourcePaths
            .Where(IsValidAudioPath)
            .ToList();

        if (validSourcePaths.Count == 0)
        {
            return 0;
        }

        Directory.CreateDirectory(folderPath);
        var existingOrderedPaths = GetFilePaths(folderPath);
        var importedEntries = new List<MusicEntry>();
        var stagedPaths = new List<string>();
        try
        {
            foreach (var sourcePath in validSourcePaths)
            {
                var tempWavPath = Path.Combine(folderPath, $"__audio_import_{Guid.NewGuid():N}.tmp");
                stagedPaths.Add(tempWavPath);
                File.Copy(sourcePath, tempWavPath, overwrite: true);
                importedEntries.Add(new MusicEntry(
                    tempWavPath,
                    TextUtility.SanitizeRemark(Path.GetFileNameWithoutExtension(sourcePath))));
            }

            var entries = existingOrderedPaths
                .Select(path => ParseFileName(kind, path))
                .Concat(importedEntries)
                .ToList();
            RenameEntries(kind, entries);
            return validSourcePaths.Count;
        }
        catch
        {
            foreach (var stagedPath in stagedPaths)
            {
                TryDeleteFile(stagedPath);
            }

            throw;
        }
    }

    public void NormalizeFiles(AudioAssetKind kind, string folderPath, IReadOnlyList<string>? orderedPaths = null)
    {
        DeleteIgnoredSidecarFiles(kind, folderPath);

        var sourcePaths = orderedPaths is null
            ? GetFilePaths(folderPath)
            : orderedPaths
                .Where(IsSupportedExtension)
                .ToList();

        var entries = sourcePaths
            .Select(path => ParseFileName(kind, path))
            .ToList();

        RenameEntries(kind, entries);
    }

    public string? UpdateRemark(AudioAssetKind kind, string folderPath, string audioPath, string remark)
    {
        var orderedPaths = GetFilePaths(folderPath);
        var entries = orderedPaths
            .Select(path =>
            {
                var entry = ParseFileName(kind, path);
                return FileSystemUtility.PathsEqual(path, audioPath)
                    ? entry with { Remark = TextUtility.SanitizeRemark(remark) }
                    : entry;
            })
            .ToList();

        RenameEntries(kind, entries);
        return FindRenamedPath(kind, entries, audioPath);
    }

    public void DeleteAndNormalize(AudioAssetKind kind, string folderPath, string audioPath)
    {
        RecycleBinUtility.DeleteFile(audioPath);
        NormalizeFiles(kind, folderPath);
    }

    /// <summary>按文件名排序列出一个音频分类下的 wav；分类目录不存在时返回空列表。</summary>
    public static List<string> GetFilePaths(string folderPath)
    {
        if (!Directory.Exists(folderPath))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(folderPath, "*.wav")
            .Where(path => !IsTemporaryFile(Path.GetFileName(path)))
            .OrderBy(Path.GetFileName)
            .ToList();
    }

    private static bool IsTemporaryFile(string fileName)
        => TemporaryPrefixes.Any(
            prefix => fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"清理音频中转文件失败：{path}", error);
        }
    }

    public static MusicEntry ParseFileName(AudioAssetKind kind, string audioPath)
    {
        var name = Path.GetFileNameWithoutExtension(audioPath);
        var match = Regex.Match(name, $"^{Regex.Escape(GetPrefix(kind))}\\d+(?:_(?<remark>.+))?$", RegexOptions.IgnoreCase);
        return new MusicEntry(
            audioPath,
            match.Success ? match.Groups["remark"].Value : string.Empty);
    }

    /// <summary>
    /// 音频卡的"主标题 + 副标题"：和立绘卡同一套读法 ——
    /// 大的是中文备注，小的是"代号 · 英文"。
    ///
    /// 文件名约定 <c>Sc01_Wind（风声）.wav</c>：
    ///   · 代号取第一个下划线之前那段（Sc01 / BGM00 / SE06）；
    ///   · 备注里有括号且一边中文一边英文时，中文当标题、英文进副标题；
    ///   · 只有中文（晨间的怀抱）→ 副标题只剩代号；
    ///   · 只有英文（SoundAir）→ 英文当标题，副标题只剩代号。
    /// </summary>
    public static (string Title, string Subtitle) BuildCardText(AudioAssetKind kind, string audioPath)
    {
        var name = Path.GetFileNameWithoutExtension(audioPath);
        var code = GetBaseCode(audioPath);
        var remark = ParseFileName(kind, audioPath).Remark;
        if (string.IsNullOrWhiteSpace(remark))
        {
            return (name, code);
        }

        var (chinese, english) = SplitRemarkParts(remark);
        var title = string.IsNullOrWhiteSpace(chinese) ? english : chinese;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = name;
        }

        var subtitle = string.IsNullOrWhiteSpace(english) ? code : $"{code} · {english}";
        return (title, subtitle);
    }

    /// <summary>文件名里的代号段：第一个下划线之前（Sc01 / BGM00 / SE06）。</summary>
    public static string GetBaseCode(string audioPath)
    {
        var name = Path.GetFileNameWithoutExtension(audioPath);
        var underscore = name.IndexOf('_');
        return underscore > 0 ? name[..underscore] : name;
    }

    /// <summary>
    /// 把备注拆成「中文 / 英文」两段。约定 <c>English（中文）</c>，也接受中文在前；
    /// 没有括号时：含中文 → 中文段；否则整段当英文。
    /// </summary>
    public static (string Chinese, string English) SplitRemarkParts(string remark)
    {
        if (string.IsNullOrWhiteSpace(remark))
        {
            return (string.Empty, string.Empty);
        }

        var openIndex = remark.IndexOfAny(['（', '(']);
        if (openIndex > 0)
        {
            var closeChar = remark[openIndex] == '（' ? '）' : ')';
            var closeIndex = remark.IndexOf(closeChar, openIndex + 1);
            if (closeIndex > openIndex)
            {
                var outside = remark[..openIndex].Trim();
                var inside = remark[(openIndex + 1)..closeIndex].Trim();
                var outsideCjk = ContainsCjk(outside);
                var insideCjk = ContainsCjk(inside);
                if (insideCjk && !outsideCjk)
                {
                    return (inside, outside);
                }

                if (outsideCjk && !insideCjk)
                {
                    return (outside, inside);
                }

                if (insideCjk)
                {
                    return (inside, outside);
                }

                return (outside, inside);
            }
        }

        return ContainsCjk(remark) ? (remark, string.Empty) : (string.Empty, remark);
    }

    /// <summary>
    /// 把中文、英文两段拼成备注：英文在前、中文在后，括号用半角 <c>()</c>；
    /// 解析端同时接受全角括号，旧文件无需改名。
    /// </summary>
    public static string ComposeRemark(string? chinese, string? english)
    {
        var cleanChinese = CleanRemarkPart(chinese);
        var cleanEnglish = CleanRemarkPart(english);
        if (cleanEnglish.Length > 0 && cleanChinese.Length > 0)
        {
            return $"{cleanEnglish}({cleanChinese})";
        }

        return cleanEnglish.Length > 0 ? cleanEnglish : cleanChinese;
    }

    private static string CleanRemarkPart(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var cleaned = text.Trim()
            .Replace('（', ' ')
            .Replace('）', ' ')
            .Replace('(', ' ')
            .Replace(')', ' ')
            .Trim();
        return TextUtility.SanitizeRemark(cleaned);
    }

    private static bool ContainsCjk(string text)
    {
        foreach (var ch in text)
        {
            if ((ch >= '\u4E00' && ch <= '\u9FFF') ||
                (ch >= '\u3400' && ch <= '\u4DBF') ||
                (ch >= '\u3040' && ch <= '\u30FF'))
            {
                return true;
            }
        }

        return false;
    }

    public static string? FindRenamedPath(AudioAssetKind kind, IReadOnlyList<MusicEntry> entries, string originalPath)
    {
        var originalIndex = entries
            .Select((entry, index) => new { entry, index })
            .FirstOrDefault(pair => FileSystemUtility.PathsEqual(pair.entry.Path, originalPath))?.index;
        if (originalIndex is null)
        {
            return null;
        }

        var digitCount = Math.Max(2, (entries.Count - 1).ToString().Length);
        var entryAtIndex = entries[originalIndex.Value];
        var baseName = $"{GetPrefix(kind)}{originalIndex.Value.ToString().PadLeft(digitCount, '0')}";
        var fileName = string.IsNullOrWhiteSpace(entryAtIndex.Remark)
            ? $"{baseName}.wav"
            : $"{baseName}_{entryAtIndex.Remark}.wav";
        return Path.Combine(Path.GetDirectoryName(entryAtIndex.Path)!, fileName);
    }

    public static void RenameEntries(AudioAssetKind kind, IReadOnlyList<MusicEntry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var digitCount = Math.Max(2, (entries.Count - 1).ToString().Length);
        var plannedMoves = entries
            .Select((entry, index) =>
            {
                var folderPath = Path.GetDirectoryName(entry.Path)!;
                var baseName = $"{GetPrefix(kind)}{index.ToString().PadLeft(digitCount, '0')}";
                var fileName = string.IsNullOrWhiteSpace(entry.Remark)
                    ? $"{baseName}.wav"
                    : $"{baseName}_{entry.Remark}.wav";
                return new MusicRename(entry, Path.Combine(folderPath, fileName));
            })
            .Where(move => !FileSystemUtility.PathsExactlyEqual(move.Entry.Path, move.TargetPath))
            .ToList();

        if (plannedMoves.Count == 0)
        {
            return;
        }

        var staged = new List<(string Source, string Target, string Temp)>();
        try
        {
            foreach (var move in plannedMoves)
            {
                if (!File.Exists(move.Entry.Path))
                {
                    throw new FileNotFoundException("待改名的音频不存在。", move.Entry.Path);
                }

                var tempPath = Path.Combine(
                    Path.GetDirectoryName(move.Entry.Path)!,
                    $"__audio_rename_{Guid.NewGuid():N}.tmp");
                File.Move(move.Entry.Path, tempPath);
                staged.Add((move.Entry.Path, move.TargetPath, tempPath));
            }

            foreach (var (_, target, _) in staged)
            {
                if (File.Exists(target))
                {
                    throw new IOException($"目标音频已存在：{target}");
                }
            }

            foreach (var (_, target, tempPath) in staged)
            {
                File.Move(tempPath, target);
            }
        }
        catch
        {
            RollbackMoves(staged);
            throw;
        }
    }

    private static void RollbackMoves(List<(string Source, string Target, string Temp)> staged)
    {
        foreach (var (_, target, tempPath) in staged)
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    continue;
                }

                if (File.Exists(target))
                {
                    File.Move(target, tempPath);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"回滚音频改名失败：{target} → {tempPath}", error);
            }
        }

        foreach (var (source, _, tempPath) in staged)
        {
            try
            {
                if (File.Exists(tempPath) && !File.Exists(source))
                {
                    File.Move(tempPath, source);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"回滚音频改名失败：{tempPath} → {source}", error);
            }
        }
    }

    public static bool IsValidAudioPath(string path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
            File.Exists(path) &&
            IsSupportedExtension(path);
    }

    /// <summary>导入源可以是多种格式（转换在 MainWindow 那边走 ffmpeg）。</summary>
    public static bool IsValidImportPath(string path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
            File.Exists(path) &&
            ImportExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsSupportedExtension(string path)
    {
        return Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    }

    public static void DeleteIgnoredSidecarFiles(AudioAssetKind kind, string folderPath)
    {
        DeleteSidecarFiles(folderPath, "*.pkf");
    }

    private static void DeleteSidecarFiles(string folderPath, string searchPattern)
    {
        if (!Directory.Exists(folderPath))
        {
            return;
        }

        foreach (var metadataPath in Directory.EnumerateFiles(folderPath, searchPattern))
        {
            File.Delete(metadataPath);
        }
    }
}
