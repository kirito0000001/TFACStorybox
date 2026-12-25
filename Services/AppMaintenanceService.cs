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

    /// <summary>目录体积；不存在 / 读不动都返回 0，不抛。</summary>
    public static long GetDirectorySizeBytes(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return 0;
        }

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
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
                    // 被占用 / 没权限的单文件跳过，其余继续清。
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
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }

        return (files, bytes);
    }

    /// <summary>删掉运行日志的历史归档（当前正在写的 runtime.log 不动）。</summary>
    public static (int Files, long Bytes) ClearRuntimeLogArchives()
    {
        var files = 0;
        long bytes = 0;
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
            }
        }

        return (files, bytes);
    }

    /// <summary>热更新可清理缓存：已下载的更新包 + 解包暂存；不含运行器、更新日志和启动标记。</summary>
    public static long GetUpdateCacheSizeBytes(WorkspaceCacheLayout layout) =>
        GetDirectorySizeBytes(layout.UpdatePackagesDirectory) + GetDirectorySizeBytes(layout.UpdateStagingDirectory);

    public static (int Files, long Bytes) ClearUpdateCache()
    {
        // 清理在后台线程跑：先固定布局，避免中途换工作区时清一半旧目录、一半新目录。
        var layout = AppCachePathService.CurrentLayout;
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
