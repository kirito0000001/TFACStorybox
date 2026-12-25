using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 储存管理：缓存/日志大小统计与清理。
///
/// <para>这里只触碰应用自己的数据目录；项目文件、用户素材、同步目标永远不在这里清。</para>
/// </summary>
internal static class AppMaintenanceService
{
    public static string LocalDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GalExcleTools");

    /// <summary>运行日志属于诊断数据，仍留在系统应用数据目录，不随工作区迁移。</summary>
    public static string LogsDirectory => Path.Combine(LocalDirectory, "Logs");

    public static string ThumbnailCacheDirectory => AppCachePathService.ThumbnailCacheDirectory;

    public static string VideoPosterCacheDirectory => AppCachePathService.VideoPosterCacheDirectory;

    public static string UpdateWorkDirectory => AppCachePathService.UpdateWorkDirectory;

    /// <summary>已下载的更新包（含半截 .download）；和 UpdateKit 的 UpdateCacheStore 同一个目录。</summary>
    public static string UpdatePackagesDirectory => AppCachePathService.UpdatePackagesDirectory;

    /// <summary>覆盖器解包更新时的暂存目录（由热更新脚本清理；失败退出时可能留下）。</summary>
    public static string UpdateStagingDirectory => AppCachePathService.UpdateStagingDirectory;

    /// <summary>统计目录内文件总字节数；目录不存在返回 0，读取失败由调用方处理。</summary>
    public static long GetDirectorySizeBytes(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return 0;
        }

        long total = 0;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            total += new FileInfo(file).Length;
        }

        return total;
    }

    public static long GetRuntimeLogArchiveSizeBytes()
    {
        long total = 0;
        foreach (var archive in RuntimeLogFile.ListArchives(LogsDirectory))
        {
            total += new FileInfo(archive).Length;
        }

        return total;
    }

    /// <summary>清空应用级缓存目录（文件永久删除，目录本身保留）。返回成功删除的文件数与字节数。</summary>
    public static (int Files, long Bytes) ClearDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return (0, 0);
        }

        var files = 0;
        long bytes = 0;
        var skippedFiles = 0;
        var skippedDirectories = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList())
            {
                try
                {
                    var length = new FileInfo(file).Length;
                    File.Delete(file);
                    files++;
                    bytes += length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    skippedFiles++;
                }
            }

            foreach (var directory in Directory
                         .EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                         .OrderByDescending(item => item.Length)
                         .ToList())
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        Directory.Delete(directory);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    skippedDirectories++;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"清理目录中断，已删除 {files} 个文件：{path}", error);
        }

        if (skippedFiles > 0 || skippedDirectories > 0)
        {
            ToolboxLog.Warn(
                $"清理目录时跳过 {skippedFiles} 个文件、{skippedDirectories} 个子目录：{path}");
        }

        return (files, bytes);
    }

    /// <summary>删掉运行日志的历史归档（当前正在写的 runtime.log 不动）。</summary>
    public static (int Files, long Bytes) ClearRuntimeLogArchives()
    {
        var files = 0;
        long bytes = 0;
        var skipped = 0;
        foreach (var archive in RuntimeLogFile.ListArchives(LogsDirectory))
        {
            try
            {
                var length = new FileInfo(archive).Length;
                File.Delete(archive);
                files++;
                bytes += length;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }

        if (skipped > 0)
        {
            ToolboxLog.Warn($"清理日志归档时跳过 {skipped} 个无法删除的文件：{LogsDirectory}");
        }

        return (files, bytes);
    }

    /// <summary>热更新可清理缓存：已下载的更新包 + 解包暂存；不含运行器、更新日志和启动标记。</summary>
    public static long GetUpdateCacheSizeBytes(WorkspaceCacheLayout layout) =>
        GetDirectorySizeBytes(layout.UpdatePackagesDirectory) + GetDirectorySizeBytes(layout.UpdateStagingDirectory);

    public static (int Files, long Bytes) ClearUpdateCache() =>
        ClearUpdateCache(AppCachePathService.CurrentLayout);

    public static (int Files, long Bytes) ClearUpdateCache(WorkspaceCacheLayout layout)
    {
        var packages = ClearDirectory(layout.UpdatePackagesDirectory);
        var staging = ClearDirectory(layout.UpdateStagingDirectory);
        return (packages.Files + staging.Files, packages.Bytes + staging.Bytes);
    }

    public static bool OpenDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"打开目录失败：{path}", error);
            return false;
        }
    }
}
