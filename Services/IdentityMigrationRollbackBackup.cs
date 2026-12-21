using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>一次路径移动记录：供英文代号迁移失败时反向移动。</summary>
internal readonly record struct IdentityPathMove(string From, string To, bool IsDirectory);

/// <summary>
/// 项目英文代号迁移的快照（只备份小数据，不碰 Assets/Voice 大文件）：
/// 完整复制 <c>Chapters/</c>（章节文档、meta、CSV）和 Tools 下会被迁移改写的 7 个 JSON；
/// 路径移动（语音目录 / 原始件目录 / 派生缓存文件）由调用方记录到 move 列表。
/// 失败时先反向移动，再用快照覆盖恢复；全部恢复成功才删除备份目录，恢复失败则保留在临时目录供手工找回。
/// </summary>
internal sealed class IdentityMigrationRollbackBackup : IDisposable
{
    private readonly string _projectPath;
    private readonly string _backupRoot;
    private readonly string _toolsBackupPath;
    private readonly List<(string RelativePath, bool Existed)> _metadataFiles = [];
    private readonly bool _chaptersExisted;
    private bool _keepBackup;

    private IdentityMigrationRollbackBackup(string projectPath, string backupRoot)
    {
        _projectPath = projectPath;
        _backupRoot = backupRoot;
        _toolsBackupPath = Path.Combine(backupRoot, "metadata");
        _chaptersExisted = Directory.Exists(Path.Combine(projectPath, "Chapters"));
    }

    public static IdentityMigrationRollbackBackup Create(
        string projectPath,
        IEnumerable<string> metadataRelativePaths)
    {
        var backupRoot = Path.Combine(
            Path.GetTempPath(),
            "GalExcleTools",
            "IdentityMigrationBackup",
            Guid.NewGuid().ToString("N"));
        var backup = new IdentityMigrationRollbackBackup(projectPath, backupRoot);
        try
        {
            Directory.CreateDirectory(backupRoot);
            Directory.CreateDirectory(backup._toolsBackupPath);
            foreach (var relativePath in metadataRelativePaths)
            {
                var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
                var source = Path.Combine(projectPath, normalized);
                var existed = File.Exists(source);
                backup._metadataFiles.Add((relativePath, existed));
                if (existed)
                {
                    var destination = Path.Combine(backup._toolsBackupPath, normalized);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(source, destination, overwrite: false);
                }
            }

            if (backup._chaptersExisted)
            {
                var chaptersPath = Path.Combine(projectPath, "Chapters");
                CopyDirectory(chaptersPath, Path.Combine(backupRoot, "Chapters"));
            }

            return backup;
        }
        catch
        {
            backup.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 恢复快照：反向移动 → 恢复 Tools 元数据 → 恢复整个 Chapters。
    /// 返回 null 表示全部成功；否则返回错误摘要且保留备份目录。
    /// </summary>
    public string? Restore(
        IReadOnlyList<IdentityPathMove> moves,
        Action? invalidateCaches = null)
    {
        var errors = new List<string>();

        for (var index = moves.Count - 1; index >= 0; index--)
        {
            var move = moves[index];
            try
            {
                if (move.IsDirectory)
                {
                    if (Directory.Exists(move.To) && !Directory.Exists(move.From))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(move.From)!);
                        Directory.Move(move.To, move.From);
                    }
                }
                else if (File.Exists(move.To) && !File.Exists(move.From))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(move.From)!);
                    File.Move(move.To, move.From);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                errors.Add($"还原路径 {Path.GetFileName(move.To)} 失败：{error.Message}");
            }
        }

        foreach (var (relativePath, existed) in _metadataFiles)
        {
            var target = Path.Combine(_projectPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                var backup = Path.Combine(_toolsBackupPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (existed)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(backup, target, overwrite: true);
                }
                else if (File.Exists(target))
                {
                    File.Delete(target);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                errors.Add($"还原 {relativePath} 失败：{error.Message}");
            }
        }

        if (_chaptersExisted)
        {
            var chaptersPath = Path.Combine(_projectPath, "Chapters");
            var backupChapters = Path.Combine(_backupRoot, "Chapters");
            var failedChapters = Path.Combine(_backupRoot, "failed-Chapters");
            try
            {
                if (Directory.Exists(failedChapters))
                {
                    Directory.Delete(failedChapters, recursive: true);
                }

                if (Directory.Exists(chaptersPath))
                {
                    Directory.Move(chaptersPath, failedChapters);
                }

                try
                {
                    CopyDirectory(backupChapters, chaptersPath);
                }
                catch
                {
                    // 快照复制失败时把失败现场挪回来，至少保留刚移开的现状。
                    if (!Directory.Exists(chaptersPath) && Directory.Exists(failedChapters))
                    {
                        try
                        {
                            Directory.Move(failedChapters, chaptersPath);
                        }
                        catch (Exception)
                        {
                            // 现场也挪不回去就保留 failed-Chapters 并让错误上抛。
                        }
                    }

                    throw;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                errors.Add($"还原 Chapters 失败：{error.Message}");
            }
        }

        try
        {
            invalidateCaches?.Invoke();
        }
        catch (Exception error)
        {
            errors.Add($"重置缓存失败：{error.Message}");
        }

        if (errors.Count == 0)
        {
            Dispose();
            return null;
        }

        _keepBackup = true;
        return $"回滚不完整（备份保留在 {_backupRoot}）：{string.Join("；", errors.Take(3))}";
    }

    public void Dispose()
    {
        if (_keepBackup)
        {
            return;
        }

        try
        {
            if (Directory.Exists(_backupRoot))
            {
                Directory.Delete(_backupRoot, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"英文代号迁移备份清理失败：{_backupRoot}", error);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: false);
        }
    }
}
