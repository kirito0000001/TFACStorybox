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
/// 声音要靠这条独立 WAV 来放。
/// </summary>
internal sealed class VideoAssetService
{
    public static readonly string[] Extensions =
        [".mp4", ".mov", ".m4v", ".mkv", ".webm", ".avi"];

    public const string Prefix = "MV";
    public const string AudioFolderName = "音轨";
    public const string AudioTrackCacheKind = "视频音轨";

    /// <summary>改名/导入中转文件的前缀；<see cref="GetFilePaths"/> 不把它们当素材。</summary>
    private const string TemporaryPrefix = "__mv_";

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
            .Where(path => !Path.GetFileName(path).StartsWith(TemporaryPrefix, StringComparison.OrdinalIgnoreCase))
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
        catch (Exception error)
        {
            ToolboxLog.Warn($"获取视频海报缓存路径失败：{videoPath}", error);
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
        var stagedPaths = new List<string>();
        try
        {
            foreach (var sourcePath in validSourcePaths)
            {
                var extension = Path.GetExtension(sourcePath);
                var tempPath = Path.Combine(folderPath, $"{TemporaryPrefix}import_{Guid.NewGuid():N}.tmp");
                stagedPaths.Add(tempPath);
                File.Copy(sourcePath, tempPath, overwrite: true);
                importedEntries.Add(new VideoEntry(
                    tempPath,
                    TextUtility.SanitizeRemark(Path.GetFileNameWithoutExtension(sourcePath)),
                    extension,
                    IsStagedNew: true));
            }

            RenameEntries(existingEntries.Concat(importedEntries).ToList());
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
        var moves = new List<(string Source, string Target)>();
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            var targetPath = BuildTargetPath(entry, index, digitCount);
            if (entry.IsStagedNew || !PathsExactlyEqual(entry.Path, targetPath))
            {
                moves.Add((entry.Path, targetPath));
            }
        }

        MoveFilesTransactional(moves);
    }

    public static string GetTargetPath(IReadOnlyList<VideoEntry> entries, int index)
    {
        var digitCount = Math.Max(2, (entries.Count - 1).ToString().Length);
        return BuildTargetPath(entries[index], index, digitCount);
    }

    private static string BuildTargetPath(VideoEntry entry, int index, int digitCount)
    {
        var folderPath = Path.GetDirectoryName(entry.Path)!;
        var extension = entry.ExtensionOverride ?? Path.GetExtension(entry.Path);
        var baseName = $"{Prefix}{index.ToString().PadLeft(digitCount, '0')}";
        var fileName = string.IsNullOrWhiteSpace(entry.Remark)
            ? $"{baseName}{extension}"
            : $"{baseName}_{entry.Remark}{extension}";
        return Path.Combine(folderPath, fileName);
    }

    /// <summary>
    /// 批量移动文件，两段式落地（先全部挪到临时名，再落到目标名）。
    /// 任何一步失败都会回滚已移动的文件并抛给调用方，不留下半改完的素材目录。
    /// </summary>
    public static void MoveFilesTransactional(IReadOnlyList<(string Source, string Target)> moves)
    {
        if (moves.Count == 0)
        {
            return;
        }

        var planned = moves
            .Where(move => !PathsExactlyEqual(move.Source, move.Target))
            .ToList();
        if (planned.Count == 0)
        {
            return;
        }

        var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var move in planned)
        {
            if (!targetNames.Add(Path.GetFullPath(move.Target)))
            {
                throw new InvalidOperationException($"目标文件重复：{move.Target}");
            }
        }

        var staged = new List<(string Source, string Target, string Temp)>();
        try
        {
            foreach (var move in planned)
            {
                if (!File.Exists(move.Source))
                {
                    throw new FileNotFoundException("待移动的文件不存在。", move.Source);
                }

                var tempPath = Path.Combine(
                    Path.GetDirectoryName(move.Source)!,
                    $"{TemporaryPrefix}move_{Guid.NewGuid():N}.tmp");
                File.Move(move.Source, tempPath);
                staged.Add((move.Source, move.Target, tempPath));
            }

            foreach (var (_, target, _) in staged)
            {
                if (File.Exists(target))
                {
                    throw new IOException($"目标文件已存在：{target}");
                }
            }

            for (var index = 0; index < staged.Count; index++)
            {
                var (_, target, tempPath) = staged[index];
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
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
        foreach (var (source, target, tempPath) in staged)
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    continue;
                }

                if (File.Exists(target))
                {
                    File.Move(target, tempPath, overwrite: true);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"回滚视频文件移动失败：{target} → {tempPath}", error);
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
                ToolboxLog.Warn($"恢复视频文件失败：{tempPath} → {source}", error);
            }
        }
    }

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
            ToolboxLog.Warn($"清理视频临时文件失败：{path}", error);
        }
    }
}

internal sealed record VideoEntry(
    string Path,
    string Remark,
    string? ExtensionOverride = null,
    bool IsStagedNew = false);
