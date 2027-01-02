using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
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

    public int? Entries { get; set; }

    public string? TargetPath { get; set; }

    public string? TargetFullPath { get; set; }

    public string Status { get; set; } = "planned";

    public bool? ArchiveRemoved { get; set; }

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

/// <summary>
/// 压缩包扫描与解压。zip 使用 .NET 自带能力；其他格式只登记，交给 AI 调用本机解压软件。
/// </summary>
internal static class CliSourceArchives
{
    private const int MaxExtractRounds = 64;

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
        IReadOnlyCollection<string> protectedRoots)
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

                    scan.Items.Add(CreateItem(scope, file, format, supported, reservedTargets));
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
        CancellationToken cancellationToken)
    {
        var outcome = new CliSourceArchiveOutcome();
        if (!apply)
        {
            var scan = Scan(scope, directoryScope.FullPath, CliSourceProjects.FindProtectedRoots(directoryScope.FullPath));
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
            var scan = Scan(scope, directoryScope.FullPath, protectedRoots);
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
        Dictionary<string, HashSet<string>> reservedTargets)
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

        var targetName = targetBaseName;
        var targetFullPath = Path.Combine(file.DirectoryName ?? string.Empty, targetName);
        for (var index = 2;
             reserved.Contains(targetFullPath) || File.Exists(targetFullPath) || Directory.Exists(targetFullPath);
             index++)
        {
            targetName = $"{targetBaseName}_{index}";
            targetFullPath = Path.Combine(file.DirectoryName ?? string.Empty, targetName);
        }

        reserved.Add(targetFullPath);
        var item = new CliSourceArchiveItem
        {
            Path = relativePath,
            FullPath = file.FullName,
            Format = format,
            Supported = supported,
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
            using var archive = ZipFile.OpenRead(file.FullName);
            var entries = BuildZipEntries(archive, Path.GetFileNameWithoutExtension(file.Name));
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
            using (var archive = ZipFile.OpenRead(item.FullPath))
            {
                var plans = BuildZipEntries(archive, stem);
                Directory.CreateDirectory(targetFullPath);
                created = true;

                foreach (var plan in plans)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var destination = Path.GetFullPath(Path.Combine(
                        targetFullPath,
                        plan.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                    if (!SourceFileRules.IsSameOrUnder(destination, targetFullPath))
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

            item.Status = "applied";
            ToolboxLog.Info($"解压源文件压缩包：{item.Path} → {item.TargetPath}");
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

    private static List<ZipEntryPlan> BuildZipEntries(ZipArchive archive, string stem)
    {
        var validated = new List<ValidatedZipEntry>();
        foreach (var entry in archive.Entries)
        {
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
        var stripRoot = topSegments.Count == 1 &&
                        !hasRootFile &&
                        string.Equals(topSegments[0], stem, StringComparison.OrdinalIgnoreCase);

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
}
