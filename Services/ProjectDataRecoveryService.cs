using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 项目数据 JSON 的容错读取：文件存在但读取/解析失败时，先把原文件复制到
/// <c>Tools/RecoveryBackups/</c>，再返回空值、给界面看的警告和原始异常，避免“打开就空、一改就覆盖”。
/// </summary>
internal static class ProjectDataRecoveryService
{
    public const string RecoveryFolderName = "RecoveryBackups";

    /// <summary>工具的恢复备份目录：<c>&lt;项目&gt;/Tools/RecoveryBackups</c>（本机工件，不进导出包）。</summary>
    public static string GetRecoveryFolderPath(string projectPath)
    {
        return Path.Combine(projectPath, "Tools", RecoveryFolderName);
    }

    public static string GetRecoveryFolderPath(ProjectInfo project)
    {
        return GetRecoveryFolderPath(project.Path);
    }

    /// <summary>
    /// 读取一个项目 JSON 文件。
    /// <para>文件不存在：返回 (null, null)（由调用方走缺省逻辑）。
    /// 读取/解析失败：尝试把原文件备份到恢复目录，返回 (null, 警告文字, 原始异常)；
    /// 调用方应把警告显示给用户并阻止/标记下一次覆盖。备份文件名带源文件最后写入时间，
    /// 同一个损坏版本重复打开只会保留一份备份。</para>
    /// </summary>
    public static (T? Value, string? Warning, Exception? Error) ReadJson<T>(
        string path,
        string recoveryFolderPath,
        string dataLabel,
        JsonSerializerOptions? options = null)
        where T : class
    {
        if (!File.Exists(path))
        {
            return (null, null, null);
        }

        Exception? readError = null;
        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var value = JsonSerializer.Deserialize<T>(json, options);
                if (value is not null)
                {
                    return (value, null, null);
                }
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            readError = error;
        }

        var backupPath = TryCreateBackup(path, recoveryFolderPath);
        var warning = backupPath is not null
            ? $"{dataLabel}读取失败，原文件已备份到 Tools/{RecoveryFolderName}/{Path.GetFileName(backupPath)}；当前按空内容显示，继续编辑会生成新文件。"
            : $"{dataLabel}读取失败，且自动备份失败；当前按空内容显示，继续编辑可能覆盖原文件。";
        return (null, warning, readError);
    }

    private static string? TryCreateBackup(string sourcePath, string recoveryFolderPath)
    {
        try
        {
            Directory.CreateDirectory(recoveryFolderPath);
            var stamp = File.GetLastWriteTime(sourcePath).ToString("yyyyMMdd-HHmmss");
            var fileName = $"{Path.GetFileName(sourcePath)}.corrupt-{stamp}.bak";
            var backupPath = Path.Combine(recoveryFolderPath, fileName);
            if (!File.Exists(backupPath))
            {
                File.Copy(sourcePath, backupPath, overwrite: false);
            }

            return backupPath;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
