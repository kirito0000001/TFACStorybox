using System;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 将旧版源文件归档目录「自动归档」迁移为「规整前原件」。
/// 新目录不存在时直接改名；已存在时合并，同名文件改名为「名字 (旧N).扩展名」保留两份。
/// 迁移失败只记录日志，旧目录继续作为只读归档使用。
/// </summary>
internal static class SourceArchiveMigrationService
{
    /// <summary>迁移旧归档目录；幂等，没有旧目录时为空操作。</summary>
    public static void EnsureRenamed(ProjectInfo project)
    {
        try
        {
            var sourceRoot = WorkspacePathUtility.GetProjectSourceFileFolderPath(project);
            var legacyPath = Path.Combine(sourceRoot, WorkspacePathUtility.LegacySourceArchiveFolderName);
            if (!Directory.Exists(legacyPath))
            {
                return;
            }

            var currentPath = Path.Combine(sourceRoot, WorkspacePathUtility.SourceArchiveFolderName);
            if (!Directory.Exists(currentPath))
            {
                Directory.Move(legacyPath, currentPath);
                ToolboxLog.Info(
                    $"源文件自动归档改名：{WorkspacePathUtility.LegacySourceArchiveFolderName} -> "
                    + $"{WorkspacePathUtility.SourceArchiveFolderName}（{project.Name}）");
                return;
            }

            var moved = MergeInto(legacyPath, currentPath);
            ToolboxLog.Info(
                $"源文件自动归档合并：{WorkspacePathUtility.LegacySourceArchiveFolderName} -> "
                + $"{WorkspacePathUtility.SourceArchiveFolderName}，并入 {moved} 个文件（{project.Name}）");

            // 旧目录已无文件时连同空目录一起删除。
            if (!Directory.EnumerateFiles(legacyPath, "*", SearchOption.AllDirectories).Any())
            {
                Directory.Delete(legacyPath, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn("源文件自动归档改名失败（旧目录继续按只读区显示）。", error);
        }
    }

    /// <summary>把 <paramref name="from"/> 下的文件移入 <paramref name="to"/>；同名项重命名保留，返回移动数量。</summary>
    private static int MergeInto(string from, string to)
    {
        Directory.CreateDirectory(to);

        foreach (var directory in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, directory)));
        }

        var moved = 0;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            var targetDirectory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            if (File.Exists(target))
            {
                // 同名文件改名保留旧的一份。
                var directory = Path.GetDirectoryName(target) ?? to;
                var name = Path.GetFileNameWithoutExtension(target);
                var extension = Path.GetExtension(target);
                var duplicateIndex = 1;
                do
                {
                    target = Path.Combine(directory, $"{name} (旧{duplicateIndex}){extension}");
                    duplicateIndex++;
                }
                while (File.Exists(target));
            }

            File.Move(file, target);
            moved++;
        }

        return moved;
    }
}
