using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>拖入导入的进度。</summary>
/// <param name="Message">主文案（显示在进度条上方）。</param>
/// <param name="Detail">细节（当前在拷哪个文件）。</param>
/// <param name="Percent">0~100。</param>
internal sealed record SourceImportProgress(string Message, string Detail, double Percent);

/// <summary>拖入导入的结果。</summary>
/// <param name="FileCount">成功送进目标目录的文件数（含文件夹里的）。</param>
/// <param name="FolderCount">成功送进来的文件夹数。</param>
/// <param name="Failures">没搬成的（路径 + 原因），用来提示和写日志。</param>
internal sealed record SourceImportResult(
    int FileCount,
    int FolderCount,
    IReadOnlyList<SourceImportFailure> Failures)
{
    public bool HasImported => FileCount > 0 || FolderCount > 0;
}

/// <summary>一个没搬成的项。</summary>
internal sealed record SourceImportFailure(string Path, string Reason);

/// <summary>导入前的文件清单：统计结果供进度判断和实际复制复用，包含空文件夹。</summary>
internal sealed class SourceImportPlan
{
    internal SourceImportPlan(
        IReadOnlyList<(string Path, bool IsDirectory, long Size)> entries,
        IReadOnlyList<SourceImportFailure> failures,
        long totalBytes,
        int totalItems,
        int totalFileCount,
        int totalFolderCount)
    {
        Entries = entries;
        Failures = failures;
        TotalBytes = totalBytes;
        TotalItems = totalItems;
        TotalFileCount = totalFileCount;
        TotalFolderCount = totalFolderCount;
    }

    /// <summary>拖进来的顶层项（读作"要拷几样东西"）。</summary>
    internal IReadOnlyList<(string Path, bool IsDirectory, long Size)> Entries { get; }

    /// <summary>枚举阶段就失败的（文件已经不在、没权限）。</summary>
    internal IReadOnlyList<SourceImportFailure> Failures { get; }

    internal long TotalBytes { get; }

    /// <summary>顶层项数。**进度按它算** —— 和循环里搬的东西一一对应。</summary>
    internal int TotalItems { get; }

    /// <summary>展开之后的真实文件数（文件夹里的也算）。给提示文案用。</summary>
    internal int TotalFileCount { get; }

    /// <summary>展开之后的真实文件夹数（含顶层那些）。给提示文案用。</summary>
    internal int TotalFolderCount { get; }

    /// <summary>
    /// 这批东西值不值得显示进度条：又小又少就不值得 ——
    /// 几十个小 png 闪一下比不闪更烦。
    /// </summary>
    public bool ShouldShowProgress =>
        TotalBytes >= SourceImportService.ProgressByteThreshold ||
        TotalItems >= SourceImportService.ProgressItemThreshold;
}

/// <summary>
/// 源文件导入：保留原文件名与内容并复制到指定目录；重名自动追加 _2、_3，不覆盖已有文件。
/// </summary>
internal sealed class SourceImportService
{
    /// <summary>低于这个字节数不显示进度条。</summary>
    public const long ProgressByteThreshold = 20L * 1024 * 1024;

    /// <summary>低于这个数量不显示进度条（和体积门槛是"或"的关系）。</summary>
    public const int ProgressItemThreshold = 4;

    /// <summary>在线程池中展开待导入路径，生成包含文件/文件夹数量和总大小的清单。</summary>
    public Task<SourceImportPlan> PrepareImportAsync(
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        return Task.Run(() => PrepareImportCore(sourcePaths, cancellationToken), cancellationToken);
    }

    private static SourceImportPlan PrepareImportCore(
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken)
    {
        var entries = new List<(string Path, bool IsDirectory, long Size)>();
        var failures = new List<SourceImportFailure>();
        var totalBytes = 0L;
        var totalFileCount = 0;
        var totalFolderCount = 0;

        foreach (var path in sourcePaths)
        {
            // 统计大目录可能要几十秒，取消按钮在这时按下去必须真的停。
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (Directory.Exists(path))
            {
                var (bytes, fileCount, folderCount) = SafeMeasureDirectory(path, cancellationToken);
                entries.Add((path, true, bytes));
                totalBytes += bytes;
                // 顶层这个文件夹自己也算一个，其余是它里面的。
                totalFileCount += fileCount;
                totalFolderCount += folderCount + 1;
                continue;
            }

            if (File.Exists(path))
            {
                var size = SafeMeasureFile(path);
                entries.Add((path, false, size));
                totalBytes += size;
                totalFileCount++;
                continue;
            }

            failures.Add(new SourceImportFailure(path, "文件不存在或已经没有访问权限"));
        }

        return new SourceImportPlan(
            entries,
            failures,
            totalBytes,
            entries.Count,
            totalFileCount,
            totalFolderCount);
    }

    /// <summary>
    /// 按清单把东西复制到 <paramref name="targetDirectory"/>。
    ///
    /// 文件和文件夹都收：文件按原名落地，文件夹整个递归拷进去。
    /// 目标不存在会**自己建**（拖进一个还没建好的自由层目录时不该报错）。
    /// </summary>
    /// <param name="targetDirectory">落点，绝对路径，必须是源文件区里的目录。</param>
    /// <param name="plan">由 <see cref="PrepareImportAsync"/> 算好的清单。</param>
    /// <param name="progress">进度；小批量时调用方不会显示进度条。</param>
    /// <param name="cancellationToken">全局进度条上的取消按钮。</param>
    public async Task<SourceImportResult> ImportAsync(
        string targetDirectory,
        SourceImportPlan plan,
        IProgress<SourceImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.Entries.Count == 0)
        {
            return new SourceImportResult(0, 0, plan.Failures);
        }

        Directory.CreateDirectory(targetDirectory);

        // 在后台线程复制文件，避免大文件阻塞 UI；Progress<T> 负责把进度回传 UI 线程。
        return await Task.Run(() =>
        {
            var importedFiles = 0;
            var importedFolders = 0;
            var failures = new List<SourceImportFailure>(plan.Failures);
            var completedItems = 0;

            foreach (var (sourcePath, isDirectory, _) in plan.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    // 文件撞了在扩展名前加 _2；文件夹撞了在名字末尾加 _2（文件夹名里的点不是扩展名）。
                    var uniquePath = GetUniquePath(
                        targetDirectory,
                        Path.GetFileName(sourcePath),
                        isDirectory);

                    if (isDirectory)
                    {
                        CopyDirectoryRecursive(sourcePath, uniquePath, cancellationToken);
                        importedFolders++;
                    }
                    else
                    {
                        File.Copy(sourcePath, uniquePath);
                        importedFiles++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 单项失败记录下来，继续处理剩余项。
                    failures.Add(new SourceImportFailure(sourcePath, error.Message));
                }

                completedItems++;
                if (progress is not null)
                {
                    var percent = plan.TotalItems == 0
                        ? 100
                        : Math.Clamp(completedItems * 100d / plan.TotalItems, 0, 100);
                    var detail = $"{completedItems} / {plan.TotalItems}：{Path.GetFileName(sourcePath)}";
                    progress.Report(new SourceImportProgress("正在导入", detail, percent));
                }
            }

            return new SourceImportResult(importedFiles, importedFolders, failures);
        }, cancellationToken);
    }

    private static long SafeMeasureFile(string path)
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

    /// <summary>一次遍历统计目录的总字节数、文件数和子目录数。</summary>
    private static (long TotalBytes, int FileCount, int FolderCount) SafeMeasureDirectory(
        string path,
        CancellationToken cancellationToken = default)
    {
        long totalBytes = 0;
        var fileCount = 0;
        var folderCount = 0;

        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = 0
            };
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo)
                {
                    folderCount++;
                    continue;
                }

                fileCount++;
                if (entry is FileInfo file)
                {
                    try
                    {
                        totalBytes += file.Length;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // 单个文件读不到大小就按 0 计，不影响其余条目。
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 枚举中断时保留已经统计到的部分。
        }

        return (totalBytes, fileCount, folderCount);
    }

    /// <summary>递归复制目录；调用方需先确认源目录不在目标目录内。</summary>
    private static void CopyDirectoryRecursive(
        string sourceDirectory,
        string targetDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(targetDirectory);

        foreach (var file in Directory.EnumerateFiles(sourceDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Copy(file, Path.Combine(targetDirectory, Path.GetFileName(file)));
        }

        foreach (var child in Directory.EnumerateDirectories(sourceDirectory))
        {
            CopyDirectoryRecursive(child, Path.Combine(targetDirectory, Path.GetFileName(child)), cancellationToken);
        }
    }

    /// <summary>
    /// <summary>
    /// 在 <paramref name="directory"/> 中为 <paramref name="fileName"/> 生成不冲突的路径：
    /// 文件在扩展名前追加 _2、_3；文件夹在名称末尾追加，不按扩展名拆分。
    /// </summary>
    public static string GetUniquePath(string directory, string fileName, bool isDirectory = false)
    {
        var candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate) && !Directory.Exists(candidate))
        {
            return candidate;
        }

        if (isDirectory)
        {
            // 文件夹名里的点不是扩展名：`UE5.3备份` 撞了必须是 `UE5.3备份_2`，
            // 不能按文件那套把后缀插到点前面变成 `UE5_2.3备份`。
            for (var index = 2; index < int.MaxValue; index++)
            {
                candidate = Path.Combine(directory, $"{fileName}_{index}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                {
                    return candidate;
                }
            }

            throw new IOException($"无法为「{fileName}」找到不重名的名字。");
        }

        // 后缀加在扩展名**之前**：`a.psd` → `a_2.psd`，不是 `a.psd_2`。
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        // 没有扩展名的文件，GetFileNameWithoutExtension 会原样返回，
        // 这时 extension 是空串，拼出来就是 `名字_2`，正好。
        if (string.IsNullOrEmpty(baseName))
        {
            // 以点开头的文件（`.gitignore`）：整串都是名字，不是扩展名。
            baseName = fileName;
            extension = string.Empty;
        }

        for (var index = 2; index < int.MaxValue; index++)
        {
            candidate = Path.Combine(directory, $"{baseName}_{index}{extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        // 理论上到不了这里（int.MaxValue 个同名）。
        throw new IOException($"无法为「{fileName}」找到不重名的名字。");
    }
}
