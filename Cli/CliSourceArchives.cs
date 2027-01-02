using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal sealed class CliSourceArchiveItem
{
    public string Path { get; set; } = string.Empty;

    public string FullPath { get; set; } = string.Empty;

    public string Format { get; set; } = string.Empty;

    public bool Supported { get; set; }

    public bool? SourceProject { get; set; }

    public bool? PackagedBuild { get; set; }

    public bool MergeExisting { get; set; }

    public int? Entries { get; set; }

    public string? TargetPath { get; set; }

    public string? TargetFullPath { get; set; }

    public string Status { get; set; } = "planned";

    public bool? ArchiveRemoved { get; set; }

    public int? AddedFiles { get; set; }

    public int? SkippedDuplicateFiles { get; set; }

    public int? RenamedConflictFiles { get; set; }

    public string? Error { get; set; }
}

internal sealed class CliSourceArchiveScan
{
    public List<CliSourceArchiveItem> Items { get; } = new();

    public List<string> Warnings { get; } = new();

    public int ProtectedBundleCount { get; set; }
}

internal sealed class CliSourceArchiveOutcome
{
    public List<CliSourceArchiveItem> Items { get; } = new();

    public List<string> Warnings { get; } = new();

    public bool Truncated { get; set; }
}

internal sealed record CliSourceArchiveEntryInfo(string Path, long Size, bool IsDirectory);

internal sealed class CliSourceArchiveInspection
{
    public string Format { get; set; } = string.Empty;

    public bool Supported { get; set; }

    public string Status { get; set; } = "external_tool_required";

    public bool? SourceProject { get; set; }

    public bool? PackagedBuild { get; set; }

    public int? FileCount { get; set; }

    public long? TotalBytes { get; set; }

    public int JunkEntries { get; set; }

    public IReadOnlyList<CliSourceArchiveEntryInfo> Entries { get; set; } = [];

    public string? Error { get; set; }
}

/// <summary>
/// 压缩包扫描与解压。zip 使用 .NET 自带能力；其他格式只登记，交给 AI 调用本机解压软件。
/// </summary>
internal static class CliSourceArchives
{
    private const int MaxExtractRounds = 64;

    static CliSourceArchives()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Dictionary<string, string> ArchiveFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".zip"] = "zip",
        [".rar"] = "rar",
        [".7z"] = "7z",
        [".tar"] = "tar",
        [".tgz"] = "tgz",
        [".gz"] = "gz",
        [".bz2"] = "bz2",
        [".xz"] = "xz",
        [".zipx"] = "zipx",
        [".alz"] = "alz",
        [".egg"] = "egg"
    };

    public static CliSourceArchiveScan Scan(
        CliSourceScope scope,
        string scanDirectory,
        IReadOnlyCollection<string> protectedRoots,
        bool mergeExisting = false)
    {
        var scan = new CliSourceArchiveScan();
        var reservedTargets = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var directories = new Stack<string>();
        directories.Push(scanDirectory);

        while (directories.Count > 0)
        {
            var directory = directories.Pop();
            try
            {
                var info = new DirectoryInfo(directory);
                var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
                var files = info.EnumerateFiles("*", options)
                    .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var subdirectories = info.EnumerateDirectories("*", options)
                    .OrderBy(subdirectory => subdirectory.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var file in files)
                {
                    var relativePath = scope.GetRelativePath(file.FullName);
                    if (SourceFileRules.IsInsideArchive(relativePath))
                    {
                        continue;
                    }

                    if (!TryGetFormat(file.Name, out var format, out var supported))
                    {
                        continue;
                    }

                    scan.Items.Add(CreateItem(scope, file, format, supported, reservedTargets, mergeExisting));
                }

                for (var index = subdirectories.Count - 1; index >= 0; index--)
                {
                    var subdirectory = subdirectories[index];
                    if (SourceFileRules.IsInsideArchive(scope.GetRelativePath(subdirectory.FullName)))
                    {
                        continue;
                    }

                    if (protectedRoots.Contains(subdirectory.FullName))
                    {
                        scan.ProtectedBundleCount++;
                        continue;
                    }

                    directories.Push(subdirectory.FullName);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                var message = $"无法读取目录：{directory}（{error.Message}）";
                scan.Warnings.Add(message);
                ToolboxLog.Warn(message, error);
            }
        }

        scan.Items.Sort((left, right) =>
            string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase));
        return scan;
    }

    public static async Task<CliSourceArchiveOutcome> ExtractAsync(
        CliSourceScope scope,
        CliSourceDirectoryScope directoryScope,
        bool apply,
        bool mergeExisting,
        CancellationToken cancellationToken)
    {
        var outcome = new CliSourceArchiveOutcome();
        if (!apply)
        {
            var scan = Scan(
                scope,
                directoryScope.FullPath,
                CliSourceProjects.FindProtectedRoots(directoryScope.FullPath),
                mergeExisting);
            outcome.Warnings.AddRange(scan.Warnings);
            foreach (var item in scan.Items)
            {
                if (item.Status == "ready")
                {
                    item.Status = "planned";
                }

                outcome.Items.Add(item);
            }

            return outcome;
        }

        var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var round = 0;
        for (; round < MaxExtractRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var protectedRoots = CliSourceProjects.FindProtectedRoots(directoryScope.FullPath);
            var scan = Scan(scope, directoryScope.FullPath, protectedRoots, mergeExisting);
            foreach (var warning in scan.Warnings)
            {
                if (!outcome.Warnings.Contains(warning))
                {
                    outcome.Warnings.Add(warning);
                }
            }

            var fresh = scan.Items.Where(item => processed.Add(item.FullPath)).ToList();
            if (fresh.Count == 0)
            {
                break;
            }

            var pending = new List<CliSourceArchiveItem>();
            foreach (var item in fresh)
            {
                outcome.Items.Add(item);
                if (item.Status == "ready")
                {
                    item.Status = "planned";
                    pending.Add(item);
                }
            }

            if (pending.Count == 0)
            {
                break;
            }

            foreach (var item in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ExtractZipAsync(item, cancellationToken).ConfigureAwait(false);
            }
        }

        if (round == MaxExtractRounds)
        {
            outcome.Truncated = true;
            outcome.Warnings.Add($"嵌套压缩包超过 {MaxExtractRounds} 轮，后续压缩包未继续解压。");
        }

        return outcome;
    }

    public static async Task<CliSourceArchiveOutcome> ExtractSelectedAsync(
        CliSourceScope scope,
        string archiveFullPath,
        string? targetFullPathOverride,
        bool mergeExisting,
        bool apply,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(archiveFullPath))
        {
            throw new CliException("file_not_found", $"压缩包不存在：{scope.GetRelativePath(archiveFullPath)}");
        }

        var relativePath = scope.GetRelativePath(archiveFullPath);
        if (!TryGetFormat(Path.GetFileName(archiveFullPath), out var format, out var supported))
        {
            throw new CliException("not_archive", $"不是可识别的压缩包：{relativePath}");
        }

        var item = CreateItem(
            scope,
            new FileInfo(archiveFullPath),
            format,
            supported,
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase),
            mergeExisting,
            targetFullPathOverride);
        if (item.Status == "ready")
        {
            item.Status = "planned";
        }

        var outcome = new CliSourceArchiveOutcome();
        outcome.Items.Add(item);
        if (apply && item.Status == "planned")
        {
            await ExtractZipAsync(item, cancellationToken).ConfigureAwait(false);
        }

        return outcome;
    }

    public static CliSourceArchiveInspection Inspect(string archiveFullPath, string? targetFolderName = null)
    {
        if (!TryGetFormat(Path.GetFileName(archiveFullPath), out var format, out var supported))
        {
            throw new CliException("not_archive", $"不是可识别的压缩包：{archiveFullPath}");
        }

        var inspection = new CliSourceArchiveInspection
        {
            Format = format,
            Supported = supported,
            Status = supported ? "invalid_archive" : "external_tool_required"
        };
        if (!supported)
        {
            return inspection;
        }

        try
        {
            using var lease = OpenZip(archiveFullPath);
            var archive = lease.Archive;
            inspection.JunkEntries = archive.Entries.Count(entry => IsMacJunkEntry(entry.FullName));
            var plans = BuildZipEntries(
                archive,
                Path.GetFileNameWithoutExtension(archiveFullPath),
                targetFolderName);
            inspection.Entries = plans
                .Select(plan => new CliSourceArchiveEntryInfo(
                    plan.RelativePath,
                    plan.IsDirectory ? 0 : plan.Entry.Length,
                    plan.IsDirectory))
                .ToList();
            inspection.FileCount = inspection.Entries.Count(entry => !entry.IsDirectory);
            inspection.TotalBytes = inspection.Entries
                .Where(entry => !entry.IsDirectory)
                .Sum(entry => entry.Size);
            inspection.SourceProject = CliSourceProjects.LooksLikeProjectEntries(
                archive.Entries.Select(entry => entry.FullName));
            inspection.PackagedBuild = CliSourceProjects.LooksLikePackagedBuildEntries(
                archive.Entries.Select(entry => entry.FullName));
            inspection.Status = "ready";
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            inspection.Status = "invalid_archive";
            inspection.Error = error.Message;
        }

        return inspection;
    }

    public static string StatusText(string status) =>
        status switch
        {
            "ready" => "[可解压]",
            "planned" => "[计划]",
            "applied" => "[完成]",
            "failed" => "[失败]",
            "invalid_archive" => "[损坏]",
            "external_tool_required" => "[需外部工具]",
            _ => $"[{status}]"
        };

    public static string FormatText(CliSourceArchiveItem item) =>
        item.Format switch
        {
            "zip" => "ZIP",
            "rar" => "RAR",
            "7z" => "7Z",
            "tar" => "TAR",
            "tgz" => "TGZ",
            "gz" => "GZ",
            "bz2" => "BZ2",
            "xz" => "XZ",
            "zipx" => "ZIPX",
            "alz" => "ALZ",
            "egg" => "EGG",
            _ => item.Format.ToUpperInvariant()
        };

    private static CliSourceArchiveItem CreateItem(
        CliSourceScope scope,
        FileInfo file,
        string format,
        bool supported,
        Dictionary<string, HashSet<string>> reservedTargets,
        bool mergeExisting,
        string? targetFullPathOverride = null)
    {
        var relativePath = scope.GetRelativePath(file.FullName);
        var targetBaseName = Path.GetFileNameWithoutExtension(file.Name);
        if (!SourceFileRules.IsValidName(targetBaseName))
        {
            targetBaseName = CliSourceNames.Normalize(targetBaseName) ?? "压缩包";
        }

        if (!reservedTargets.TryGetValue(file.DirectoryName ?? string.Empty, out var reserved))
        {
            reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            reservedTargets[file.DirectoryName ?? string.Empty] = reserved;
        }

        var parentDirectory = file.DirectoryName ?? string.Empty;
        var targetName = targetBaseName;
        var targetFullPath = Path.Combine(parentDirectory, targetName);
        var mergeTarget = false;
        if (targetFullPathOverride is not null)
        {
            targetFullPath = targetFullPathOverride;
            targetName = Path.GetFileName(targetFullPath);
            mergeTarget = mergeExisting && supported && Directory.Exists(targetFullPath);
        }
        else if (mergeExisting &&
            supported &&
            Directory.Exists(targetFullPath) &&
            !reserved.Contains(targetFullPath) &&
            !CliSourceProjects.IsProtectedDirectory(targetFullPath))
        {
            mergeTarget = true;
        }
        else
        {
            for (var index = 2;
                 reserved.Contains(targetFullPath) || File.Exists(targetFullPath) || Directory.Exists(targetFullPath);
                 index++)
            {
                targetName = $"{targetBaseName}_{index}";
                targetFullPath = Path.Combine(parentDirectory, targetName);
            }
        }

        reserved.Add(targetFullPath);
        var item = new CliSourceArchiveItem
        {
            Path = relativePath,
            FullPath = file.FullName,
            Format = format,
            Supported = supported,
            MergeExisting = mergeTarget,
            TargetPath = scope.GetRelativePath(targetFullPath),
            TargetFullPath = targetFullPath,
            Status = "external_tool_required"
        };

        if (!supported)
        {
            return item;
        }

        try
        {
            using var lease = OpenZip(file.FullName);
            var archive = lease.Archive;
            var entries = BuildZipEntries(
                archive,
                Path.GetFileNameWithoutExtension(file.Name),
                Path.GetFileName(targetFullPath));
            item.Status = "ready";
            item.SourceProject = CliSourceProjects.LooksLikeProjectEntries(archive.Entries.Select(entry => entry.FullName));
            item.PackagedBuild = CliSourceProjects.LooksLikePackagedBuildEntries(archive.Entries.Select(entry => entry.FullName));
            item.Entries = entries.Count(entry => !entry.IsDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            item.Status = "invalid_archive";
            item.Error = error.Message;
        }

        return item;
    }

    private static bool TryGetFormat(string fileName, out string format, out bool supported)
    {
        var extension = Path.GetExtension(fileName);
        if (ArchiveFormats.TryGetValue(extension, out var known))
        {
            format = known;
            supported = string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase);
            return true;
        }

        format = string.Empty;
        supported = false;
        return false;
    }

    private static async Task ExtractZipAsync(CliSourceArchiveItem item, CancellationToken cancellationToken)
    {
        if (!File.Exists(item.FullPath))
        {
            item.Status = "failed";
            item.Error = "原压缩包已不存在";
            return;
        }

        if (string.IsNullOrEmpty(item.TargetFullPath))
        {
            item.Status = "failed";
            item.Error = "缺少解压目标";
            return;
        }

        if (item.MergeExisting)
        {
            await MergeZipAsync(item, cancellationToken).ConfigureAwait(false);
            return;
        }

        var targetFullPath = item.TargetFullPath;
        if (File.Exists(targetFullPath) || Directory.Exists(targetFullPath))
        {
            item.Status = "failed";
            item.Error = "目标目录已存在";
            return;
        }

        var stem = Path.GetFileNameWithoutExtension(item.FullPath);
        var created = false;
        try
        {
            using (var lease = OpenZip(item.FullPath))
            {
                var plans = BuildZipEntries(lease.Archive, stem, Path.GetFileName(targetFullPath));
                Directory.CreateDirectory(targetFullPath);
                created = true;
                await WriteZipPlansAsync(plans, targetFullPath, cancellationToken).ConfigureAwait(false);
            }

            item.Status = "applied";
            ToolboxLog.Info($"解压源文件压缩包：{item.Path} → {item.TargetPath}");
            TryRemoveArchive(item);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            item.Status = "failed";
            item.Error = error.Message;
            ToolboxLog.Warn($"解压源文件压缩包失败：{item.Path}", error);
            if (created)
            {
                TryDeleteDirectory(targetFullPath);
            }
        }
        catch (OperationCanceledException)
        {
            if (created)
            {
                TryDeleteDirectory(targetFullPath);
            }

            throw;
        }
    }

    private static ZipArchiveLease OpenZip(string path)
    {
        var stream = File.OpenRead(path);
        ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (!HasBrokenEntryNames(archive))
            {
                return new ZipArchiveLease(stream, archive);
            }

            archive.Dispose();
            archive = null;
            stream.Position = 0;
            archive = new ZipArchive(
                stream,
                ZipArchiveMode.Read,
                leaveOpen: true,
                entryNameEncoding: Encoding.GetEncoding(936));
            return new ZipArchiveLease(stream, archive);
        }
        catch
        {
            archive?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    private static bool HasBrokenEntryNames(ZipArchive archive) =>
        archive.Entries.Any(entry => entry.FullName.IndexOf('\uFFFD') >= 0);

    private static void TryRemoveArchive(CliSourceArchiveItem item)
    {
        try
        {
            RecycleBinUtility.DeleteFile(item.FullPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"解压后移除原压缩包失败：{item.Path}", error);
        }

        item.ArchiveRemoved = !File.Exists(item.FullPath);
        if (item.ArchiveRemoved == false)
        {
            item.Error = "已解压，但原压缩包未能移入回收站";
        }
    }

    private static async Task WriteZipPlansAsync(
        IReadOnlyList<ZipEntryPlan> plans,
        string targetDirectory,
        CancellationToken cancellationToken)
    {
        foreach (var plan in plans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = Path.GetFullPath(Path.Combine(
                targetDirectory,
                plan.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!SourceFileRules.IsSameOrUnder(destination, targetDirectory))
            {
                throw new InvalidDataException($"压缩包条目路径越出目标目录：{plan.RelativePath}");
            }

            if (plan.IsDirectory)
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            using var input = plan.Entry.Open();
            using var output = new FileStream(
                destination,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            try
            {
                File.SetLastWriteTimeUtc(destination, plan.Entry.LastWriteTime.UtcDateTime);
            }
            catch (Exception error) when (error is IOException or ArgumentOutOfRangeException)
            {
            }
        }
    }

    private static async Task MergeZipAsync(
        CliSourceArchiveItem item,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(item.TargetFullPath))
        {
            item.Status = "failed";
            item.Error = "合并目标目录已不存在";
            return;
        }

        var stagingParent = Path.GetDirectoryName(item.TargetFullPath);
        if (string.IsNullOrEmpty(stagingParent))
        {
            item.Status = "failed";
            item.Error = "无法取得合并目标的父目录";
            return;
        }

        var staging = Path.Combine(stagingParent, $".galex-merge-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(staging);
            using (var lease = OpenZip(item.FullPath))
            {
                var plans = BuildZipEntries(
                    lease.Archive,
                    Path.GetFileNameWithoutExtension(item.FullPath),
                    Path.GetFileName(item.TargetFullPath));
                await WriteZipPlansAsync(plans, staging, cancellationToken).ConfigureAwait(false);
            }

            var merged = MergeDirectory(staging, item.TargetFullPath);
            item.AddedFiles = merged.Added;
            item.SkippedDuplicateFiles = merged.Skipped;
            item.RenamedConflictFiles = merged.Renamed;
            item.Status = "applied";
            ToolboxLog.Info(
                $"合并解压源文件压缩包：{item.Path} → {item.TargetPath}"
                + $"（新增 {merged.Added}，跳过重复 {merged.Skipped}，重名改序 {merged.Renamed}）");
            TryRemoveArchive(item);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            item.Status = "failed";
            item.Error = error.Message;
            ToolboxLog.Warn($"合并解压源文件压缩包失败：{item.Path}", error);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private static MergeCounts MergeDirectory(string sourceDirectory, string targetDirectory)
    {
        var counts = new MergeCounts();
        var options = new EnumerationOptions { AttributesToSkip = 0 };
        var source = new DirectoryInfo(sourceDirectory);
        foreach (var file in source.EnumerateFiles("*", options).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            var destination = Path.Combine(targetDirectory, file.Name);
            if (File.Exists(destination))
            {
                if (FilesAreEqual(file.FullName, destination))
                {
                    file.Delete();
                    counts.Skipped++;
                    continue;
                }

                destination = SourceImportService.GetUniquePath(targetDirectory, file.Name);
                counts.Renamed++;
            }
            else if (Directory.Exists(destination))
            {
                destination = SourceImportService.GetUniquePath(targetDirectory, file.Name);
                counts.Renamed++;
            }

            File.Move(file.FullName, destination);
            counts.Added++;
        }

        foreach (var directory in source.EnumerateDirectories("*", options).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            var destination = Path.Combine(targetDirectory, directory.Name);
            if (File.Exists(destination))
            {
                destination = SourceImportService.GetUniquePath(targetDirectory, directory.Name, isDirectory: true);
                counts.Renamed++;
            }

            Directory.CreateDirectory(destination);
            var child = MergeDirectory(directory.FullName, destination);
            counts.Added += child.Added;
            counts.Skipped += child.Skipped;
            counts.Renamed += child.Renamed;
        }

        return counts;
    }

    private static bool FilesAreEqual(string leftPath, string rightPath)
    {
        var left = new FileInfo(leftPath);
        var right = new FileInfo(rightPath);
        if (left.Length != right.Length)
        {
            return false;
        }

        using var leftStream = File.OpenRead(leftPath);
        using var rightStream = File.OpenRead(rightPath);
        return SHA256.HashData(leftStream).AsSpan().SequenceEqual(SHA256.HashData(rightStream));
    }

    private static List<ZipEntryPlan> BuildZipEntries(
        ZipArchive archive,
        string stem,
        string? targetFolderName = null)
    {
        var validated = new List<ValidatedZipEntry>();
        foreach (var entry in archive.Entries)
        {
            if (IsMacJunkEntry(entry.FullName))
            {
                continue;
            }

            var isDirectory = IsDirectoryEntry(entry);
            var segments = NormalizeZipPath(entry.FullName);
            if (segments.Length == 0)
            {
                continue;
            }

            validated.Add(new ValidatedZipEntry(entry, segments, isDirectory));
        }

        var topSegments = validated.Select(item => item.Segments[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var hasRootFile = validated.Any(item => !item.IsDirectory && item.Segments.Length == 1);
        var rootName = topSegments.Count == 1 ? topSegments[0] : null;
        var stripRoot = rootName is not null &&
                        !hasRootFile &&
                        (string.Equals(rootName, stem, StringComparison.OrdinalIgnoreCase) ||
                         (targetFolderName is not null &&
                          string.Equals(rootName, targetFolderName, StringComparison.OrdinalIgnoreCase)));

        var plans = new List<ZipEntryPlan>();
        var filePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directoryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in validated)
        {
            var segments = stripRoot ? item.Segments[1..] : item.Segments;
            if (segments.Length == 0)
            {
                continue;
            }

            var relativePath = string.Join('/', segments);
            if (item.IsDirectory)
            {
                if (filePaths.Contains(relativePath) || !directoryPaths.Add(relativePath))
                {
                    if (filePaths.Contains(relativePath))
                    {
                        throw new InvalidDataException($"压缩包条目路径冲突：{relativePath}");
                    }

                    continue;
                }

                plans.Add(new ZipEntryPlan(item.Entry, relativePath, true));
                continue;
            }

            if (!filePaths.Add(relativePath) || directoryPaths.Contains(relativePath))
            {
                throw new InvalidDataException($"压缩包条目路径重复或冲突：{relativePath}");
            }

            plans.Add(new ZipEntryPlan(item.Entry, relativePath, false));
        }

        return plans;
    }

    private static bool IsDirectoryEntry(ZipArchiveEntry entry) =>
        entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');

    private static bool IsMacJunkEntry(string fullName)
    {
        var segments = fullName
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(segment =>
            string.Equals(segment, "__MACOSX", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(segment, ".DS_Store", StringComparison.OrdinalIgnoreCase) ||
            segment.StartsWith("._", StringComparison.Ordinal));
    }

    private static string[] NormalizeZipPath(string? fullName)
    {
        var name = (fullName ?? string.Empty).Replace('\\', '/');
        if (name.StartsWith('/') || name.StartsWith('\\'))
        {
            throw new InvalidDataException("压缩包包含绝对路径。");
        }

        var segments = new List<string>();
        foreach (var segment in name.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                throw new InvalidDataException($"压缩包包含越界路径：{name}");
            }

            if (!SourceFileRules.IsValidName(segment))
            {
                throw new InvalidDataException($"压缩包包含 Windows 不允许的文件名：{segment}");
            }

            segments.Add(segment);
        }

        return segments.ToArray();
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"解压失败后清理目标目录失败：{path}", error);
        }
    }

    private sealed record ValidatedZipEntry(ZipArchiveEntry Entry, string[] Segments, bool IsDirectory);

    private sealed record ZipEntryPlan(ZipArchiveEntry Entry, string RelativePath, bool IsDirectory);

    private sealed class MergeCounts
    {
        public int Added { get; set; }

        public int Skipped { get; set; }

        public int Renamed { get; set; }
    }

    private sealed class ZipArchiveLease : IDisposable
    {
        private readonly Stream _stream;

        public ZipArchiveLease(Stream stream, ZipArchive archive)
        {
            _stream = stream;
            Archive = archive;
        }

        public ZipArchive Archive { get; }

        public void Dispose()
        {
            Archive.Dispose();
            _stream.Dispose();
        }
    }
}
