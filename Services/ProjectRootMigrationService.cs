using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace GalExcleTools.Services;

internal sealed class ProjectRootMigrationService
{
    public MigrationResult Migrate(string oldProjectRootPath, string newProjectRootPath, CancellationToken cancellationToken = default)
    {
        return Migrate(oldProjectRootPath, newProjectRootPath, progress: null, cancellationToken);
    }

    public MigrationResult Migrate(
        string oldProjectRootPath,
        string newProjectRootPath,
        IProgress<ProgressUpdate>? progress,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(oldProjectRootPath))
        {
            Directory.CreateDirectory(newProjectRootPath);
            progress?.Report(new ProgressUpdate("旧目录不存在，已创建新目录。", 100, newProjectRootPath));
            return new MigrationResult(0, 0);
        }

        progress?.Report(new ProgressUpdate("正在准备迁移目录...", 2, $"{oldProjectRootPath} -> {newProjectRootPath}", true));
        Directory.CreateDirectory(newProjectRootPath);

        // 工具箱自己的缓存/中转/热更新工作目录是机器级的可丢弃数据，而且缩略图、海报键里带
        // 绝对路径 —— 搬过去也全部命中不了。跳过它，省得复制几百 MB 甚至因文件占用卡住搬迁；
        // 迁移成功后当前缓存根切到新工作区，需要时自动重建。
        var sourceDirectories = Directory
            .EnumerateDirectories(oldProjectRootPath, "*", SearchOption.AllDirectories)
            .Where(path => !IsWorkspacePrivatePath(oldProjectRootPath, path))
            .ToList();
        for (var index = 0; index < sourceDirectories.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceDirectory = sourceDirectories[index];
            var targetDirectory = Path.Combine(newProjectRootPath, Path.GetRelativePath(oldProjectRootPath, sourceDirectory));
            Directory.CreateDirectory(targetDirectory);
            var percent = sourceDirectories.Count == 0
                ? 10
                : 5 + (index + 1d) / sourceDirectories.Count * 15;
            progress?.Report(new ProgressUpdate("正在创建目录结构...", percent, targetDirectory));
        }

        var sourceFiles = Directory
            .EnumerateFiles(oldProjectRootPath, "*", SearchOption.AllDirectories)
            .Where(path => !IsWorkspacePrivatePath(oldProjectRootPath, path))
            .ToList();
        for (var index = 0; index < sourceFiles.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceFile = sourceFiles[index];
            var targetFile = Path.Combine(newProjectRootPath, Path.GetRelativePath(oldProjectRootPath, sourceFile));
            var targetDirectory = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            File.Copy(sourceFile, targetFile, overwrite: true);
            var percent = sourceFiles.Count == 0
                ? 60
                : 20 + (index + 1d) / sourceFiles.Count * 45;
            progress?.Report(new ProgressUpdate("正在复制项目文件...", percent, Path.GetRelativePath(oldProjectRootPath, sourceFile)));
        }

        cancellationToken.ThrowIfCancellationRequested();
        VerifyMigratedFiles(oldProjectRootPath, newProjectRootPath, sourceFiles, progress, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new ProgressUpdate("正在删除旧目录...", 96, oldProjectRootPath));
        RecycleBinUtility.DeleteDirectory(oldProjectRootPath);
        progress?.Report(new ProgressUpdate("目录迁移完成", 100, newProjectRootPath));

        return new MigrationResult(sourceFiles.Count, sourceDirectories.Count);
    }

    private static bool IsWorkspacePrivatePath(string workspaceRoot, string path)
    {
        var relative = Path.GetRelativePath(workspaceRoot, path);
        return string.Equals(relative, AppCachePathService.WorkspaceDataFolderName, StringComparison.OrdinalIgnoreCase) ||
               relative.StartsWith(
                   AppCachePathService.WorkspaceDataFolderName + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static void VerifyMigratedFiles(
        string oldProjectRootPath,
        string newProjectRootPath,
        IReadOnlyCollection<string> sourceFiles,
        IProgress<ProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var failures = new List<string>();
        var sourceFileList = sourceFiles.ToList();

        for (var index = 0; index < sourceFileList.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceFile = sourceFileList[index];
            var relativePath = Path.GetRelativePath(oldProjectRootPath, sourceFile);
            var targetFile = Path.Combine(newProjectRootPath, relativePath);
            var percent = sourceFileList.Count == 0
                ? 92
                : 65 + (index + 1d) / sourceFileList.Count * 28;
            progress?.Report(new ProgressUpdate("正在校验迁移结果...", percent, relativePath));

            if (!File.Exists(targetFile))
            {
                failures.Add($"{relativePath} 缺失");
                continue;
            }

            var sourceInfo = new FileInfo(sourceFile);
            var targetInfo = new FileInfo(targetFile);
            if (sourceInfo.Length != targetInfo.Length)
            {
                failures.Add($"{relativePath} 大小不一致");
                continue;
            }

            if (!FileSystemUtility.HashesEqual(sourceFile, targetFile))
            {
                failures.Add($"{relativePath} 内容校验失败");
            }
        }

        if (failures.Count > 0)
        {
            throw new IOException($"迁移校验失败：{string.Join("；", failures.Take(5))}");
        }
    }
}
