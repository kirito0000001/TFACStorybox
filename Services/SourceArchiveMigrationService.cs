using System;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 源文件「自动归档」→「规整前原件」的目录改名（2026-12-08）。
///
/// 【为什么改】用户看了这一项的实际内容：名字叫「自动归档」太泛，装的其实是
/// **规整 / 替换之前的原件**（图片缩清晰度前、音频换格式前、视频重编码前）。
/// 目录名和界面文案一起改成「规整前原件」。
///
/// 【为什么还要搬目录，而不只改常量】老项目里那个目录可能装着几 GB 的原件。
/// 只改常量等于把它变成孤儿：源文件分区看不见（按新名字判隐藏/只读），
/// 导出也带不上。所以打开项目时幂等地搬一次。
///
/// 【纪律】
///   · 新名字不存在 → 整个目录改名（同盘瞬间完成，不拷数据）；
///   · 两个都在 → 逐个搬进新目录；同名文件改成「名字 (旧1).扩展名」保住两份，最后删空旧目录；
///   · 任何失败只留日志，不打断"打开项目"：旧目录继续按只读区显示（界面认两个名字）。
/// </summary>
internal static class SourceArchiveMigrationService
{
    /// <summary>把老项目里的「自动归档」搬成「规整前原件」。幂等，没有旧目录就是空操作。</summary>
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

            // 两个都在：往新目录里并，同名保留新的那份。
            var moved = MergeInto(legacyPath, currentPath);
            ToolboxLog.Info(
                $"源文件自动归档合并：{WorkspacePathUtility.LegacySourceArchiveFolderName} -> "
                + $"{WorkspacePathUtility.SourceArchiveFolderName}，并入 {moved} 个文件（{project.Name}）");

            // 文件都搬走了就删掉旧目录（里面可能只剩空目录）。
            if (!Directory.EnumerateFiles(legacyPath, "*", SearchOption.AllDirectories).Any())
            {
                Directory.Delete(legacyPath, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 搬不动就留着：界面与查重都同时认新旧两个名字，不会让它变成看不见的孤儿。
            ToolboxLog.Warn("源文件自动归档改名失败（旧目录继续按只读区显示）。", error);
        }
    }

    /// <summary>把 <paramref name="from"/> 下的文件搬进 <paramref name="to"/>，同名跳过；返回搬走的文件数。</summary>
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
                // 同名的两份都是原件，谁也不能丢：旧的那份搬成「名字 (旧N).扩展名」。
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
