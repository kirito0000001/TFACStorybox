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

/// <summary>一组内容相同的文件（至少跨了源文件区与素材区）。</summary>
internal sealed record DuplicateGroup(
    string Hash,
    long Size,
    IReadOnlyList<DuplicateFileEntry> Files);

/// <summary>查重进度。</summary>
internal sealed record DuplicateScanProgress(string Message, double Percent);

/// <summary>
/// 源文件区 ↔ 素材区 的重复检测（设计 §9.6）。
///
/// 【为什么比内容不比文件名】素材区会改名（`BG00_xxx.png`），
/// 源文件里可能叫 `xxx 最终版.png`，名字对不上但内容一样。
///
/// 【为什么先按大小分组】大小唯一的文件不可能重复，直接跳过不读内容 ——
/// 用户以后会有虚幻备份那种上万文件的目录，全量算哈希顶不住。
///
/// 【为什么不做"已处理"记录】设计 §9.6：下次再查还会列出来，
/// 没有状态就没有漂移 —— 和"不建账本"是同一条原则。
/// </summary>
internal sealed class SourceDuplicateScanService
{
    /// <summary>自动归档不参与查重：它是工具自己收的旧版本，本来就可能和素材重名。</summary>
    private const string ArchiveFolderName = "自动归档";

    /// <summary>源文件区里**不参与**查重的目录名（相对 <c>Assets/源文件</c> 的首层）。</summary>
    private const string SourceRootFolderName = "源文件";

    public async Task<IReadOnlyList<DuplicateGroup>> ScanAsync(
        string projectPath,
        IProgress<DuplicateScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);

        return await Task.Run(() =>
        {
            progress?.Report(new DuplicateScanProgress("正在列出文件…", 0));

            var assetsRoot = Path.Combine(projectPath, WorkspacePathUtility.AssetsFolderNamePublic);
            var sourceRoot = Path.Combine(assetsRoot, SourceRootFolderName);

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

            // 只保留"两边都出现过"的大小：只有一边的大小不可能构成跨区重复。
            var bySize = all.GroupBy(candidate => candidate.Size)
                .Where(group => group.Any(item => item.IsSourceSide) && group.Any(item => !item.IsSourceSide))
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
                    // 只要跨区重复：两边都得有。
                    if (entries.Any(entry => entry.IsSourceSide) && entries.Any(entry => !entry.IsSourceSide))
                    {
                        result.Add(new DuplicateGroup(hash, sizeGroup.Key, entries));
                    }
                }
            }

            progress?.Report(new DuplicateScanProgress("查重完成。", 100));

            return (IReadOnlyList<DuplicateGroup>)result
                .OrderByDescending(group => group.Size)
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
            foreach (var path in Directory.EnumerateFiles(rootPath, "*", SearchOption.AllDirectories))
            {
                if (skipArchiveFolder && IsUnderArchive(rootPath, path))
                {
                    continue;
                }

                long size;
                try
                {
                    size = new FileInfo(path).Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                // 这一层只负责"列出文件 + 拿大小"，属于哪一侧由调用方用 with 覆盖。
                files.Add(new FileCandidate(path, size, IsSourceSide: false));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 目录读不了就返回已经拿到的部分。
        }

        return files;
    }

    /// <summary>这个文件是不是在 <c>源文件/自动归档/</c> 下。</summary>
    private static bool IsUnderArchive(string sourceRoot, string filePath)
    {
        var archiveRoot = Path.Combine(sourceRoot, ArchiveFolderName);
        return IsUnder(filePath, archiveRoot);
    }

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

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
