using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 读写 <c>&lt;项目&gt;/Tools/last-view.json</c> —— 项目级的浏览位置记忆。
///
/// 【设计口径】用户 2026-11-30：状态分三层。
/// <list type="number">
/// <item><b>项目内容</b>：写在项目里，跟项目走（就是本服务管的这层）。</item>
/// <item><b>机器偏好</b>：<c>AppSettings</c>，跟机器走（最近打开的项目、上次的分区）。</item>
/// <item><b>会话内</b>：不落盘（返回栈、播放、撤销）。</item>
/// </list>
///
/// 【读写都不抛】它只是浏览位置，坏了就当没有 —— 绝不能让一个 json
/// 把整个页面拦住。这条和 <c>StoryTodoStore</c> 是同一个规矩。
/// </summary>
internal sealed class ProjectViewStateService
{
    private const string FileName = "last-view.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // 中文原样写，方便人直接看这个文件。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>缓存：避免每切一次页都读盘。按项目路径区分。</summary>
    private string? _cachedProjectPath;
    private ProjectViewState? _cachedState;

    /// <summary>某个项目的状态文件路径。</summary>
    public static string GetPath(ProjectInfo project)
    {
        return WorkspacePathUtility.GetProjectViewStatePath(project);
    }

    /// <summary>读。文件不在、读坏、字段缺失 —— 一律给一份默认值。</summary>
    public ProjectViewState Read(ProjectInfo project)
    {
        var normalizedPath = Normalize(project.Path);
        if (_cachedState is not null &&
            string.Equals(_cachedProjectPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
        {
            return _cachedState.Clone();
        }

        var state = ReadFromDisk(project);
        _cachedProjectPath = normalizedPath;
        _cachedState = state;
        return state.Clone();
    }

    /// <summary>
    /// 改一处就写一次。内容没变就不写盘（切页很频繁，别让磁盘跟着抖）。
    /// 返回 true 表示真的写了。
    /// </summary>
    public bool Update(ProjectInfo project, Action<ProjectViewState> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        var current = Read(project);
        mutate(current);
        return Write(project, current);
    }

    /// <summary>整份覆盖写。内容与缓存一致时直接返回 false。</summary>
    public bool Write(ProjectInfo project, ProjectViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var normalizedPath = Normalize(project.Path);
        var cachedForThisProject =
            _cachedState is not null &&
            string.Equals(_cachedProjectPath, normalizedPath, StringComparison.OrdinalIgnoreCase);

        if (cachedForThisProject && _cachedState!.ContentEquals(state))
        {
            return false;
        }

        var path = GetPath(project);
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 原子写：先写临时文件再替换。半截 json 会让下次读到默认值，
            // 也就是"位置全丢"，虽然不致命但没必要。
            var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(state, JsonOptions), Utf8NoBom);
                File.Move(tempPath, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch
                    {
                        // 临时文件清理失败不影响主文件。
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 浏览位置写不进去不是什么大事：这次记不住而已，不要打断用户。
            ToolboxLog.Warn($"项目浏览位置保存失败：{path}", error);
            return false;
        }

        _cachedProjectPath = normalizedPath;
        _cachedState = state.Clone();
        return true;
    }

    /// <summary>换项目时清缓存（避免读到上一个项目的值）。</summary>
    public void Invalidate()
    {
        _cachedProjectPath = null;
        _cachedState = null;
    }

    private static ProjectViewState ReadFromDisk(ProjectInfo project)
    {
        var path = GetPath(project);
        if (!File.Exists(path))
        {
            return new ProjectViewState();
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new ProjectViewState();
            }

            return JsonSerializer.Deserialize<ProjectViewState>(json, JsonOptions) ?? new ProjectViewState();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"项目浏览位置读取失败，按默认值处理：{path}", error);
            return new ProjectViewState();
        }
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path;
        }
    }
}
