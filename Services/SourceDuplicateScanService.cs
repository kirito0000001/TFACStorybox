using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>查重结果里的一个文件。</summary>
/// <param name="FullPath">绝对路径。</param>
/// <param name="RelativePath">相对项目根的路径（显示用）。</param>
/// <param name="Size">字节数。</param>
/// <param name="IsSourceSide">true = 源文件区那份；false = 素材区那份。</param>
internal sealed record DuplicateFileEntry(
    string FullPath,
    string RelativePath,
    long Size,
    bool IsSourceSide);

/// <summary>一组重复文件属于哪种情况。</summary>
internal enum DuplicateGroupKind
{
    /// <summary>源文件区和素材区各至少一份 —— 素材区已经有了，源文件区那份是多余的。</summary>
    CrossRegion = 0,

    /// <summary>只在源文件区内部重复，素材区没有这份内容。</summary>
    SourceInternal = 1,
}

/// <summary>一组内容相同的文件（至少两份，且至少一份在源文件区）。</summary>
internal sealed record DuplicateGroup(
    string Hash,
    long Size,
    IReadOnlyList<DuplicateFileEntry> Files,
    DuplicateGroupKind Kind);

/// <summary>查重进度。</summary>
internal sealed record DuplicateScanProgress(string Message, double Percent);

/// <summary>
/// 重复检测：按大小分组后比较 SHA-256，返回源文件区内部以及源文件区与素材区之间的重复组。
/// 只处理至少包含一份源文件区文件的组；不记录已处理状态。
/// </summary>
internal sealed class SourceDuplicateScanService
{
    public async Task<IReadOnlyList<DuplicateGroup>> ScanAsync(
        string projectPath,
        IProgress<DuplicateScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? sourceScopePath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);

        return await Task.Run(() =>
        {
            progress?.Report(new DuplicateScanProgress("正在列出文件…", 0));

            var assetsRoot = Path.Combine(projectPath, WorkspacePathUtility.AssetsFolderNamePublic);
            var sourceRoot = Path.Combine(assetsRoot, SourceFileRules.RootFolderName);
            var scopeFullPath = string.IsNullOrWhiteSpace(sourceScopePath)
                ? null
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceScopePath));

            var sourceFiles = EnumerateFilesSafely(sourceRoot, skipArchiveFolder: true);
            var assetFiles = EnumerateFilesSafely(assetsRoot, skipArchiveFolder: false)
                // 素材区这一侧排除源文件区自己。
                .Where(candidate => !IsUnder(candidate.FullPath, sourceRoot))
                .ToList();

            var all = sourceFiles
                .Select(candidate => candidate with { IsSourceSide = true })
                .Concat(assetFiles.Select(candidate => candidate with { IsSourceSide = false }))
                .Where(candidate => candidate.Size > 0)
                .ToList();

            // 只比较至少包含一份源文件区文件、且总数至少为 2 的大小分组。
            var bySize = all.GroupBy(candidate => candidate.Size)
                .Where(group => group.Count(item => item.IsSourceSide) >= 1 && group.Count() >= 2)
                // 指定范围时只比可能和范围内文件有关的组，范围外无关的大文件不参与哈希。
                .Where(group => scopeFullPath is null ||
                                group.Any(item => item.IsSourceSide && IsUnder(item.FullPath, scopeFullPath)))
                .ToList();

            var totalToHash = bySize.Sum(group => group.Count());
            var hashed = 0;
            var result = new List<DuplicateGroup>();

            foreach (var sizeGroup in bySize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var byHash = new Dictionary<string, List<DuplicateFileEntry>>(StringComparer.OrdinalIgnoreCase);
                foreach (var candidate in sizeGroup)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string hash;
                    try
                    {
                        hash = ComputeHash(candidate.FullPath);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // 单个文件读不了就跳过，不打断整次扫描。
                        hashed++;
                        continue;
                    }

                    if (!byHash.TryGetValue(hash, out var list))
                    {
                        list = [];
                        byHash[hash] = list;
                    }

                    list.Add(new DuplicateFileEntry(
                        candidate.FullPath,
                        Path.GetRelativePath(projectPath, candidate.FullPath),
                        candidate.Size,
                        candidate.IsSourceSide));

                    hashed++;
                    if (hashed % 20 == 0)
                    {
                        progress?.Report(new DuplicateScanProgress(
                            $"正在比对 {hashed}/{totalToHash}",
                            totalToHash == 0 ? 0 : hashed * 100d / totalToHash));
                    }
                }

                foreach (var (hash, entries) in byHash)
                {
                    // 至少两份，且至少一份在源文件区。
                    if (entries.Count < 2 || !entries.Any(entry => entry.IsSourceSide))
                    {
                        continue;
                    }

                    var kind = entries.Any(entry => !entry.IsSourceSide)
                        ? DuplicateGroupKind.CrossRegion
                        : DuplicateGroupKind.SourceInternal;

                    result.Add(new DuplicateGroup(hash, sizeGroup.Key, entries, kind));
                }
            }

            progress?.Report(new DuplicateScanProgress("查重完成。", 100));

            // 跨区组优先，同类按大小降序。
            return (IReadOnlyList<DuplicateGroup>)result
                .OrderBy(group => group.Kind)
                .ThenByDescending(group => group.Size)
                .ToList();
        }, cancellationToken);
    }

    private static List<FileCandidate> EnumerateFilesSafely(string rootPath, bool skipArchiveFolder)
    {
        var files = new List<FileCandidate>();
        if (!Directory.Exists(rootPath))
        {
            return files;
        }

        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = 0
            };
            foreach (var file in new DirectoryInfo(rootPath).EnumerateFiles("*", options))
            {
                if (skipArchiveFolder && IsUnderArchive(rootPath, file.FullName))
                {
                    continue;
                }

                try
                {
                    files.Add(new FileCandidate(file.FullName, file.Length, IsSourceSide: false));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 单个文件读不到大小时跳过。
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 目录枚举中断时返回已经拿到的部分。
        }

        return files;
    }

    /// <summary>这个文件是不是在 <c>源文件/规整前原件/</c> 下（旧名字也算）。</summary>
    private static bool IsUnderArchive(string sourceRoot, string filePath) =>
        IsUnder(filePath, Path.Combine(sourceRoot, WorkspacePathUtility.SourceArchiveFolderName)) ||
        IsUnder(filePath, Path.Combine(sourceRoot, WorkspacePathUtility.LegacySourceArchiveFolderName));

    private static bool IsUnder(string path, string root)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeHash(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream));
    }

    /// <summary>扫描中间态：路径、大小、它属于哪一侧。</summary>
    private sealed record FileCandidate(string FullPath, long Size, bool IsSourceSide);

    /// <summary>
    /// 计算「一键清除重复」的目标：跨区组删源文件区副本，内部组保留创建时间最早的一份。
    /// 只按当前仍存在的文件判断，删除过程中列表快照过期时不会误删最后一份。
    /// </summary>
    public static IReadOnlyList<DuplicateFileEntry> SelectClearTargets(IReadOnlyList<DuplicateGroup> groups)
    {
        var targets = new List<DuplicateFileEntry>();
        foreach (var group in groups)
        {
            var sourceEntries = group.Files
                .Where(entry => entry.IsSourceSide && File.Exists(entry.FullPath))
                .ToList();
            if (sourceEntries.Count == 0)
            {
                continue;
            }

            if (group.Kind == DuplicateGroupKind.CrossRegion)
            {
                if (group.Files.Any(entry => !entry.IsSourceSide && File.Exists(entry.FullPath)))
                {
                    targets.AddRange(sourceEntries);
                }

                continue;
            }

            var keep = sourceEntries
                .OrderBy(entry => ReadCreationTimeUtc(entry.FullPath))
                .ThenBy(entry => entry.RelativePath.Length)
                .ThenBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .First();
            targets.AddRange(sourceEntries.Where(entry => !ReferenceEquals(entry, keep)));
        }

        return targets;
    }

    private static DateTime ReadCreationTimeUtc(string path)
    {
        try
        {
            return File.GetCreationTimeUtc(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return DateTime.MaxValue;
        }
    }
}
