using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>读取项目 JSON 文档的结果；<see cref="FileExists"/> 用于区分“没写过”和“写坏了”。</summary>
internal readonly record struct ProjectJsonReadResult<T>(
    T? Value,
    bool FileExists,
    string? Warning,
    Exception? Error)
    where T : class;

/// <summary>
/// 项目 <c>Tools/&lt;fileName&gt;</c> JSON 文档的统一读写：
/// 读取先经 <see cref="ProjectDataRecoveryService"/> 容错，写入走临时文件原子替换。
/// </summary>
internal static class ProjectJsonFile
{
    private const string ToolsFolderName = "Tools";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string GetPath(ProjectInfo project, string fileName)
    {
        return Path.Combine(project.Path, ToolsFolderName, fileName);
    }

    public static ProjectJsonReadResult<T> Read<T>(
        ProjectInfo project,
        string fileName,
        string dataLabel,
        JsonSerializerOptions options)
        where T : class
    {
        var path = GetPath(project, fileName);
        if (!File.Exists(path))
        {
            return new ProjectJsonReadResult<T>(null, FileExists: false, Warning: null, Error: null);
        }

        var result = ProjectDataRecoveryService.ReadJson<T>(
            path,
            ProjectDataRecoveryService.GetRecoveryFolderPath(project),
            dataLabel,
            options);
        return new ProjectJsonReadResult<T>(result.Value, FileExists: true, result.Warning, result.Error);
    }

    /// <summary>整份覆盖写；失败写日志并返回 false。调用方负责先 Normalize。</summary>
    public static bool Save<T>(
        ProjectInfo project,
        string fileName,
        string saveFailureLabel,
        T document,
        JsonSerializerOptions options)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(document);
        var path = GetPath(project, fileName);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(document, options), Utf8NoBom);
            File.Move(temporaryPath, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn($"{saveFailureLabel}保存失败：{path}", error);
            return false;
        }
        finally
        {
            TryDeleteTemporary(temporaryPath);
        }
    }

    private static void TryDeleteTemporary(string temporaryPath)
    {
        try
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
        catch (IOException)
        {
            // 临时文件清理失败不影响主文件。
        }
    }
}
