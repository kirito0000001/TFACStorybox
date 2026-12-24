using System;
using System.Collections.Generic;
using System.IO;

namespace GalExcleTools.Services;

/// <summary>
/// 语音「原始版」档案：每个工作文件在 <c>Tools/VoiceOriginals/{章节}/{语种}</c> 保留一份
/// 未经处理的副本，规整只覆盖工作版。
///
/// 原始版跟随最近一次导入；已有存量文件在首次规整前补存当前状态。
/// 目录不能放在 <c>Voice</c> 下：语音扫描会递归枚举 wav，原始版会被当成待处理素材。
/// </summary>
internal sealed class VoiceOriginalArchiveService
{
    /// <summary>原始版的路径（工作文件名原样沿用，一个工作文件对应一个原始文件）。</summary>
    public string GetOriginalPath(ProjectInfo project, string chapterCode, string language, string workPath)
    {
        return Path.Combine(
            WorkspacePathUtility.GetProjectVoiceOriginalsFolderPath(project, chapterCode, language),
            Path.GetFileName(workPath));
    }

    public bool HasOriginal(ProjectInfo project, string chapterCode, string language, string workPath)
    {
        return File.Exists(GetOriginalPath(project, chapterCode, language, workPath));
    }

    /// <summary>
    /// 导入语音时刷新原始版：**覆盖**。语义是「用户有意换了一份素材」，
    /// 旧的原始版从此没有意义，留着只会让「还原」还原到一个用户已经不想要的版本。
    ///
    /// <b>命名必须跟工作版走</b>（<paramref name="workPath"/>），不能跟用户选的原文件走：
    /// 用户选进来的是 <c>record_001.wav</c>，工具箱会把工作版改名成 <c>Vo-094-笨蛋.wav</c>，
    /// 若按源文件名存原始版，还原时按工作文件名去找永远找不到 —— 而且是静默失效。
    /// </summary>
    public void RefreshOriginal(
        ProjectInfo project,
        string chapterCode,
        string language,
        string sourcePath,
        string workPath)
    {
        var targetPath = GetOriginalPath(project, chapterCode, language, workPath);
        if (FileSystemUtility.PathsEqual(sourcePath, targetPath))
        {
            return;
        }

        // 只在已有原始版时刷新：没有处理过的语音，工作文件本身就是最初版。
        if (!File.Exists(targetPath))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        CopyAtomically(sourcePath, targetPath, overwrite: true);
    }

    /// <summary>
    /// 规整前的兜底：还没有原始版的，把**当前状态**存成原始版（不覆盖已有的）。
    /// 返回这一轮新补了几份，供日志与提示用。
    ///
    /// 失败直接抛：没有回退点的批量覆盖不该开始（和上一版整章备份的纪律一致）。
    /// </summary>
    public int EnsureOriginals(ProjectInfo project, string chapterCode, string language, IReadOnlyList<string> workPaths)
    {
        var created = 0;
        foreach (var workPath in workPaths)
        {
            var targetPath = GetOriginalPath(project, chapterCode, language, workPath);
            if (File.Exists(targetPath) || FileSystemUtility.PathsEqual(workPath, targetPath))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            CopyAtomically(workPath, targetPath, overwrite: false);
            created++;
        }

        return created;
    }

    /// <summary>工作文件改名时同步迁移原始版；失败只记日志，下一次规整会补存。</summary>
    public void RenameOriginal(ProjectInfo project, string chapterCode, string language, string oldWorkPath, string newWorkPath)
    {
        var oldOriginalPath = GetOriginalPath(project, chapterCode, language, oldWorkPath);
        var newOriginalPath = GetOriginalPath(project, chapterCode, language, newWorkPath);
        if (!File.Exists(oldOriginalPath) ||
            FileSystemUtility.PathsEqual(oldOriginalPath, newOriginalPath))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(newOriginalPath)!);
            File.Move(oldOriginalPath, newOriginalPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"原始版跟着改名失败（下次规整会补一份新的）：{oldOriginalPath}", error);
        }
    }

    /// <summary>工作文件因共用而复制时，给新文件复制一份原始版，保留下来的旧行仍可还原。</summary>
    public void CopyOriginal(ProjectInfo project, string chapterCode, string language, string oldWorkPath, string newWorkPath)
    {
        var oldOriginalPath = GetOriginalPath(project, chapterCode, language, oldWorkPath);
        var newOriginalPath = GetOriginalPath(project, chapterCode, language, newWorkPath);
        if (!File.Exists(oldOriginalPath) ||
            FileSystemUtility.PathsEqual(oldOriginalPath, newOriginalPath))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(newOriginalPath)!);
            CopyAtomically(oldOriginalPath, newOriginalPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"复制原始版失败（{Path.GetFileName(newWorkPath)}）：{newOriginalPath}", error);
        }
    }

    /// <summary>语音被移除时顺手删掉原始版，避免 Tools/VoiceOriginals 里越积越多孤儿文件。</summary>
    public void DeleteOriginal(ProjectInfo project, string chapterCode, string language, string workPath)
    {
        var originalPath = GetOriginalPath(project, chapterCode, language, workPath);
        try
        {
            if (File.Exists(originalPath))
            {
                RecycleBinUtility.DeleteFile(originalPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"删除原始版失败（不影响移除语音）：{originalPath}", error);
        }
    }

    /// <summary>删除没有对应工作文件的原始版，返回删除数量。</summary>
    public int PurgeUnreachable(ProjectInfo project, string chapterCode, string language, IReadOnlyCollection<string> liveWorkFileNames)
    {
        var folder = WorkspacePathUtility.GetProjectVoiceOriginalsFolderPath(project, chapterCode, language);
        if (!Directory.Exists(folder))
        {
            return 0;
        }

        var live = new HashSet<string>(liveWorkFileNames, StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            if (live.Contains(Path.GetFileName(path)))
            {
                continue;
            }

            try
            {
                RecycleBinUtility.DeleteFile(path);
                removed++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"清理孤儿原始版失败：{path}", error);
            }
        }

        return removed;
    }

    /// <summary>把原始版复制回工作文件。没有原始版返回 false（调用方据此提示，而不是静默成功）。</summary>
    public bool TryRestore(ProjectInfo project, string chapterCode, string language, string workPath)
    {
        var originalPath = GetOriginalPath(project, chapterCode, language, workPath);
        if (!File.Exists(originalPath))
        {
            return false;
        }

        // 写到同目录临时件再替换：复制中断或文件被占用时不会留下半截工作文件。
        CopyAtomically(originalPath, workPath, overwrite: true);
        return true;
    }

    private static void CopyAtomically(string sourcePath, string targetPath, bool overwrite)
    {
        var temporaryPath = targetPath + ".tmp";
        try
        {
            File.Copy(sourcePath, temporaryPath, overwrite: true);
            File.Move(temporaryPath, targetPath, overwrite);
        }
        finally
        {
            AtomicFileWriter.TryDelete(temporaryPath);
        }
    }
}
