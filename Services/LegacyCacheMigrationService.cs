using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AxTools.UpdateKit;

namespace GalExcleTools.Services;

/// <summary>
/// 一次性把旧版留在 <c>%LOCALAPPDATA%\GalExcleTools</c> 的缓存（缩略图/视频海报）与热更新工作文件搬到当前工作区。
///
/// <para>旧位置只留日志（不属于缓存），搬完即删源文件；热更新工作文件也不再在系统盘产生新写入。
/// 跨盘不直接 Move，而是先在目标目录写带唯一
/// 后缀的临时文件再改名，避免应用正在读/写同名新缓存时看到半截文件。目标已有同名文件时以新文件
/// 为准（缓存键相同，内容等价），删掉旧副本即可。</para>
///
/// <para>后台执行、失败只留痕，下次启动还会重试；缓存丢失最多重新生成，绝不能因此影响启动。</para>
/// </summary>
internal static class LegacyCacheMigrationService
{
    private const string LegacyFolderName = "GalExcleTools";
    private const string MigrationTempMarker = ".galexcle-migrating-";

    private static readonly object SyncRoot = new();
    private static Task? _running;

    /// <summary>启动后台搬迁；已有任务在跑就不重复起。<paramref name="onCompleted"/> 在后台线程收尾时调用。</summary>
    public static void StartInBackground(string? workspaceRoot, Action? onCompleted = null)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return;
        }

        lock (SyncRoot)
        {
            if (_running is { IsCompleted: false })
            {
                return;
            }

            _running = Task.Run(() =>
            {
                try
                {
                    Migrate(workspaceRoot);
                }
                catch (Exception error)
                {
                    ToolboxLog.Warn("旧缓存迁移到工作区失败，下次启动再试。", error);
                }
                finally
                {
                    try
                    {
                        onCompleted?.Invoke();
                    }
                    catch (Exception)
                    {
                        // 通知界面刷新只是锦上添花，不能影响启动或埋掉上面已经写出的迁移结果。
                    }
                }
            });
        }
    }

    private static void Migrate(string workspaceRoot)
    {
        var layout = AppCachePathService.GetLayout(workspaceRoot);
        var legacyRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LegacyFolderName);
        if (!Directory.Exists(layout.WorkspaceRoot) || !Directory.Exists(legacyRoot))
        {
            return;
        }

        CleanupAbandonedTempFiles(layout.DataDirectory);
        var counters = new MigrationCounters();
        MigrateDirectory(
            Path.Combine(legacyRoot, "ThumbnailCache"),
            layout.ThumbnailCacheDirectory,
            counters);
        MigrateDirectory(
            Path.Combine(legacyRoot, "VideoPosters"),
            layout.VideoPosterCacheDirectory,
            counters);
        var updateWorkDirectory = layout.UpdateWorkDirectory;
        foreach (var folderName in new[]
                 {
                     UpdateCacheStore.UpdatesFolderName,
                     UpdateLaunchService.RunnerDirectoryName,
                     AppCachePathService.UpdateStagingFolderName,
                     "UpdateLogs",
                 })
        {
            MigrateDirectory(
                Path.Combine(legacyRoot, folderName),
                Path.Combine(updateWorkDirectory, folderName),
                counters);
        }

        MigrateFile(
            Path.Combine(legacyRoot, UpdateCleanup.StartupMarkFileName),
            Path.Combine(updateWorkDirectory, UpdateCleanup.StartupMarkFileName),
            counters);
        MigrateFile(
            Path.Combine(legacyRoot, UpdateCleanup.PendingCleanupFileName),
            Path.Combine(updateWorkDirectory, UpdateCleanup.PendingCleanupFileName),
            counters);

        if (counters.Migrated > 0 || counters.ExistingCleaned > 0)
        {
            ToolboxLog.Info(
                $"旧缓存与更新工作文件已迁入工作区 {layout.DataDirectory}：搬运 {counters.Migrated} 个文件"
                + (counters.ExistingCleaned > 0 ? $"，清理目标已存在的旧副本 {counters.ExistingCleaned} 个" : string.Empty)
                + "。");
        }

        if (counters.Failed > 0)
        {
            ToolboxLog.Warn(
                $"旧缓存仍有 {counters.Failed} 个文件没搬完（可能正被占用），下次启动会重试："
                + string.Join("；", counters.Errors));
        }
    }

    private static void MigrateDirectory(string sourceRoot, string targetRoot, MigrationCounters counters)
    {
        if (!Directory.Exists(sourceRoot))
        {
            return;
        }

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            counters.RecordFailure($"枚举 {sourceRoot} 失败：{error.Message}");
            return;
        }

        foreach (var sourcePath in files)
        {
            string relativePath;
            try
            {
                relativePath = Path.GetRelativePath(sourceRoot, sourcePath);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException)
            {
                counters.RecordFailure($"{sourcePath}：{error.Message}");
                continue;
            }

            MigrateFile(sourcePath, Path.Combine(targetRoot, relativePath), counters);
        }

        DeleteEmptyLegacyDirectories(sourceRoot);
    }

    private static void MigrateFile(string sourcePath, string targetPath, MigrationCounters counters)
    {
        var tempPath = string.Empty;
        try
        {
            if (!File.Exists(sourcePath))
            {
                return;
            }

            if (File.Exists(targetPath))
            {
                File.Delete(sourcePath);
                counters.ExistingCleaned++;
                return;
            }

            var targetDirectory = Path.GetDirectoryName(targetPath);
            if (string.IsNullOrWhiteSpace(targetDirectory))
            {
                counters.RecordFailure($"{sourcePath}：算不出目标目录");
                return;
            }

            Directory.CreateDirectory(targetDirectory);
            tempPath = Path.Combine(
                targetDirectory,
                $".{Path.GetFileName(targetPath)}{MigrationTempMarker}{Guid.NewGuid():N}.tmp");
            File.Copy(sourcePath, tempPath, overwrite: false);
            if (new FileInfo(tempPath).Length != new FileInfo(sourcePath).Length)
            {
                throw new IOException("跨盘复制后文件长度不一致");
            }

            try
            {
                File.Move(tempPath, targetPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(targetPath))
            {
                // 应用在迁移途中已经自己生成了同一份缓存，保留新生成的那份。
            }

            File.Delete(sourcePath);
            counters.Migrated++;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            counters.RecordFailure($"{Path.GetFileName(sourcePath)}：{error.Message}");
        }
        finally
        {
            if (tempPath.Length > 0)
            {
                AtomicFileWriter.TryDelete(tempPath);
            }
        }
    }

    private static void CleanupAbandonedTempFiles(string dataDirectory)
    {
        try
        {
            if (!Directory.Exists(dataDirectory))
            {
                return;
            }

            foreach (var path in Directory
                         .EnumerateFiles(dataDirectory, $"*{MigrationTempMarker}*.tmp", SearchOption.AllDirectories)
                         .ToList())
            {
                AtomicFileWriter.TryDelete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 清残留失败不影响本次搬迁；它们只是占一点空间，下次再清。
        }
    }

    private static void DeleteEmptyLegacyDirectories(string root)
    {
        try
        {
            var directories = Directory
                .EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length)
                .ToList();
            foreach (var directory in directories)
            {
                try
                {
                    Directory.Delete(directory, recursive: false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 里面还有没搬走的文件或临时占用：留着，下次启动继续。
                }
            }

            try
            {
                Directory.Delete(root, recursive: false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 还有没搬走/被占用的文件，保留目录让下次启动重试。
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 扫描不到旧目录就留给下次启动，绝不影响启动。
        }
    }

    private sealed class MigrationCounters
    {
        public int Migrated { get; set; }

        public int ExistingCleaned { get; set; }

        public int Failed { get; set; }

        public List<string> Errors { get; } = [];

        public void RecordFailure(string message)
        {
            Failed++;
            if (Errors.Count < 3)
            {
                Errors.Add(message);
            }
        }
    }
}
