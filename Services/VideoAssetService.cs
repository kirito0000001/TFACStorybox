using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using static GalExcleTools.Services.FileSystemUtility;

namespace GalExcleTools.Services;

/// <summary>
/// 视频素材：一个文件夹一堆视频、编号即排序、备注写在文件名里。
///
/// 命名 <c>MV00_English（中文）.mp4</c>，和音频同一套英文/中文备注约定；
/// 视频本身**原样导入**（不转码），转码是详情页的单独操作。
/// 每条视频额外抽一条音轨到 <c>视频/音轨/</c>：PC 端播放视频只有画面，
/// 声音要靠这条独立 WAV 来放（用户 2026-11-24 的引擎侧结论）。
/// </summary>
internal sealed class VideoAssetService
{
    public static readonly string[] Extensions =
        [".mp4", ".mov", ".m4v", ".mkv", ".webm", ".avi"];

    public const string Prefix = "MV";
    public const string AudioFolderName = "音轨";

    public static bool IsSupportedPath(string path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
            File.Exists(path) &&
            Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    }

    public static List<string> GetFilePaths(string folderPath)
    {
        if (!Directory.Exists(folderPath))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(folderPath)
            .Where(path => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName)
            .ToList();
    }

    public static string GetBaseCode(string videoPath)
    {
        var name = Path.GetFileNameWithoutExtension(videoPath);
        var underscore = name.IndexOf('_');
        return underscore > 0 ? name[..underscore] : name;
    }

    public static VideoEntry ParseFileName(string videoPath)
    {
        var name = Path.GetFileNameWithoutExtension(videoPath);
        var match = Regex.Match(name, $"^{Prefix}\\d+(?:_(?<remark>.+))?$", RegexOptions.IgnoreCase);
        return new VideoEntry(
            videoPath,
            match.Success ? match.Groups["remark"].Value : string.Empty);
    }

    public static (string Title, string Subtitle) BuildCardText(string videoPath)
    {
        var remark = ParseFileName(videoPath).Remark;
        var code = GetBaseCode(videoPath);
        if (string.IsNullOrWhiteSpace(remark))
        {
            return (code, code);
        }

        var (chinese, english) = AudioAssetService.SplitRemarkParts(remark);
        var title = string.IsNullOrWhiteSpace(chinese) ? english : chinese;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = code;
        }

        var subtitle = string.IsNullOrWhiteSpace(english) ? code : $"{code} · {english}";
        return (title, subtitle);
    }

    public static string GetAudioFolderPath(string videoFolderPath)
    {
        return Path.Combine(videoFolderPath, AudioFolderName);
    }

    public static string GetAudioPath(string videoFolderPath, string videoPath)
    {
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        return Path.Combine(GetAudioFolderPath(videoFolderPath), $"{baseName}.wav");
    }

    /// <summary>
    /// 视频海报缓存：<c>%LOCALAPPDATA%\GalExcleTools\VideoPosters\{hash}.jpg</c>。
    /// 键 = 源路径 + 大小 + 最后写入时间；不往素材库里丢图。
    /// </summary>
    public static string? GetPosterCachePath(string videoPath)
    {
        try
        {
            var info = new FileInfo(videoPath);
            if (!info.Exists)
            {
                return null;
            }

            var key = $"{videoPath.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GalExcleTools",
                "VideoPosters");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, hash[..32] + ".jpg");
        }
        catch
        {
            return null;
        }
    }

    public int ImportFiles(string folderPath, IEnumerable<string> sourcePaths)
    {
        var validSourcePaths = sourcePaths
            .Where(IsSupportedPath)
            .ToList();
        if (validSourcePaths.Count == 0)
        {
            return 0;
        }

        Directory.CreateDirectory(folderPath);
        var existingEntries = GetFilePaths(folderPath).Select(ParseFileName).ToList();
        var importedEntries = new List<VideoEntry>();
        foreach (var sourcePath in validSourcePaths)
        {
            var extension = Path.GetExtension(sourcePath);
            var tempPath = Path.Combine(folderPath, $"__mv_import_{Guid.NewGuid():N}{extension}");
            File.Copy(sourcePath, tempPath, overwrite: true);
            importedEntries.Add(new VideoEntry(
                tempPath,
                TextUtility.SanitizeRemark(Path.GetFileNameWithoutExtension(sourcePath))));
        }

        RenameEntries(existingEntries.Concat(importedEntries).ToList());
        return validSourcePaths.Count;
    }

    public string? UpdateRemark(string folderPath, string videoPath, string remark)
    {
        var entries = GetFilePaths(folderPath)
            .Select(path =>
            {
                var entry = ParseFileName(path);
                return PathsEqual(path, videoPath)
                    ? entry with { Remark = TextUtility.SanitizeRemark(remark) }
                    : entry;
            })
            .ToList();

        RenameEntries(entries);
        return entries
            .Select((entry, index) => new { entry, index })
            .FirstOrDefault(pair => PathsEqual(pair.entry.Path, videoPath)) is { } match
                ? GetTargetPath(entries, match.index)
                : null;
    }

    public void DeleteAndNormalize(string folderPath, string videoPath)
    {
        RecycleBinUtility.DeleteFile(videoPath);
        RenameEntries(GetFilePaths(folderPath).Select(ParseFileName).ToList());
    }

    public void NormalizeFiles(string folderPath, IReadOnlyList<string> orderedPaths)
    {
        RenameEntries(orderedPaths.Select(ParseFileName).ToList());
    }

    public static void RenameEntries(IReadOnlyList<VideoEntry> entries)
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
                var extension = Path.GetExtension(entry.Path);
                var baseName = $"{Prefix}{index.ToString().PadLeft(digitCount, '0')}";
                var fileName = string.IsNullOrWhiteSpace(entry.Remark)
                    ? $"{baseName}{extension}"
                    : $"{baseName}_{entry.Remark}{extension}";
                return new VideoRename(entry, Path.Combine(folderPath, fileName));
            })
            .ToList();

        if (plannedMoves.All(move => PathsExactlyEqual(move.Entry.Path, move.TargetPath)))
        {
            return;
        }

        var tempMoves = plannedMoves
            .Select(move =>
            {
                var extension = Path.GetExtension(move.Entry.Path);
                var tempPath = Path.Combine(
                    Path.GetDirectoryName(move.Entry.Path)!,
                    $"__mv_rename_{Guid.NewGuid():N}{extension}");
                File.Move(move.Entry.Path, tempPath, overwrite: true);
                return move with { Entry = move.Entry with { Path = tempPath } };
            })
            .ToList();

        foreach (var move in tempMoves)
        {
            File.Move(move.Entry.Path, move.TargetPath, overwrite: true);
        }
    }

    public static string GetTargetPath(IReadOnlyList<VideoEntry> entries, int index)
    {
        var digitCount = Math.Max(2, (entries.Count - 1).ToString().Length);
        var entry = entries[index];
        var extension = Path.GetExtension(entry.Path);
        var baseName = $"{Prefix}{index.ToString().PadLeft(digitCount, '0')}";
        var fileName = string.IsNullOrWhiteSpace(entry.Remark)
            ? $"{baseName}{extension}"
            : $"{baseName}_{entry.Remark}{extension}";
        return Path.Combine(Path.GetDirectoryName(entry.Path)!, fileName);
    }
}

internal sealed record VideoEntry(string Path, string Remark);

internal sealed record VideoRename(VideoEntry Entry, string TargetPath);
