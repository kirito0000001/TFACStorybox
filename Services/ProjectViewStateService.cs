using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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

    /// <summary>
    /// 缓存：避免每切一次页都读盘。按项目路径区分。
    ///
    /// 【线程】这是浏览位置记忆，UI 线程频繁 Update；磁盘写可能慢（实测 G: 盘一次
    /// last-view.json 可卡 2.5 秒）。所以缓存读写由 <see cref="_gate"/> 保护，
    /// 延迟写用后台循环合并，磁盘 I/O 由 <see cref="_writerGate"/> 串行；UI 读缓存不碰磁盘写锁。
    /// </summary>
    private readonly object _gate = new();

    private readonly object _writerGate = new();

    private string? _cachedProjectPath;
    private ProjectViewState? _cachedState;

    private long _version;
    private PendingDeferredWrite? _pendingDeferred;
    private bool _writerRunning;

    private sealed record PendingDeferredWrite(string Path, ProjectViewState State, long Version);

    /// <summary>某个项目的状态文件路径。</summary>
    public static string GetPath(ProjectInfo project)
    {
        return WorkspacePathUtility.GetProjectViewStatePath(project);
    }

    /// <summary>读。文件不在、读坏、字段缺失 —— 一律给一份默认值。</summary>
    public ProjectViewState Read(ProjectInfo project)
    {
        var normalizedPath = Normalize(project.Path);
        lock (_gate)
        {
            if (_cachedState is not null &&
                string.Equals(_cachedProjectPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedState.Clone();
            }
        }

        var state = ReadFromDisk(project);
        lock (_gate)
        {
            if (_cachedState is not null &&
                string.Equals(_cachedProjectPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedState.Clone();
            }

            _cachedProjectPath = normalizedPath;
            _cachedState = state;
            return state.Clone();
        }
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

    /// <summary>
    /// 立即改内存里的状态，但**不在当前线程写盘**：写盘交给后台合并循环。
    /// 连续改多次只保留最后一份，同一时刻最多一次写盘；UI 读始终走缓存，不等磁盘。
    /// 返回 true 表示内存状态真的变了。
    /// </summary>
    public bool UpdateDeferred(ProjectInfo project, Action<ProjectViewState> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        var current = Read(project);
        mutate(current);
        var normalizedPath = Normalize(project.Path);
        var path = GetPath(project);
        lock (_gate)
        {
            var cachedForThisProject =
                _cachedState is not null &&
                string.Equals(_cachedProjectPath, normalizedPath, StringComparison.OrdinalIgnoreCase);
            if (cachedForThisProject && _cachedState!.ContentEquals(current))
            {
                return false;
            }

            _cachedProjectPath = normalizedPath;
            _cachedState = current;
            _version++;
            _pendingDeferred = new PendingDeferredWrite(path, current.Clone(), _version);
            if (!_writerRunning)
            {
                _writerRunning = true;
                _ = Task.Run(DeferredWriterLoop);
            }

            return true;
        }
    }

    /// <summary>整份覆盖写。内容与缓存一致时直接返回 false。</summary>
    public bool Write(ProjectInfo project, ProjectViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var normalizedPath = Normalize(project.Path);
        var path = GetPath(project);
        long version;
        lock (_gate)
        {
            var cachedForThisProject =
                _cachedState is not null &&
                string.Equals(_cachedProjectPath, normalizedPath, StringComparison.OrdinalIgnoreCase);
            if (cachedForThisProject && _cachedState!.ContentEquals(state) && _pendingDeferred is null)
            {
                return false;
            }

            _cachedProjectPath = normalizedPath;
            _cachedState = state.Clone();
            _version++;
            version = _version;
            _pendingDeferred = null; // 显式整份写覆盖前面挂起的延迟写
        }

        lock (_writerGate)
        {
            lock (_gate)
            {
                if (_version != version)
                {
                    // 等锁期间又来了更新的状态：写旧快照可能覆盖新值，跳过。
                    return false;
                }
            }

            return WriteStateToDisk(path, state);
        }
    }

    /// <summary>
    /// 只做磁盘这一半（原子写：临时文件 → 替换）。半截 json 会让下次读到默认值，
    /// 也就是"位置全丢"，虽然不致命但没必要。失败只写 Log，不抛。
    /// </summary>
    private static bool WriteStateToDisk(string path, ProjectViewState state)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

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

            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 浏览位置写不进去不是什么大事：这次记不住而已，不要打断用户。
            ToolboxLog.Warn($"项目浏览位置保存失败：{path}", error);
            return false;
        }
    }

    /// <summary>
    /// 换项目时清缓存（避免读到上一个项目的值）。
    /// 还没落盘的延迟写一并丢弃（只是浏览位置，换项目/退出时不值得为它卡几秒）。
    /// </summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _cachedProjectPath = null;
            _cachedState = null;
            _version++;
            _pendingDeferred = null;
        }
    }

    /// <summary>后台合并写：始终只写最新一份；拿锁期间已有更新则跳过旧快照。</summary>
    private void DeferredWriterLoop()
    {
        try
        {
            while (true)
            {
                PendingDeferredWrite? pending;
                lock (_gate)
                {
                    pending = _pendingDeferred;
                    _pendingDeferred = null;
                    if (pending is null)
                    {
                        _writerRunning = false;
                        Monitor.PulseAll(_gate);
                        return;
                    }
                }

                lock (_writerGate)
                {
                    lock (_gate)
                    {
                        if (pending.Version != _version)
                        {
                            // 已经有更新的状态（延迟写或同步写）取代这一份，跳过旧快照。
                            continue;
                        }
                    }

                    WriteStateToDisk(pending.Path, pending.State);
                }
            }
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                _writerRunning = false;
                Monitor.PulseAll(_gate);
            }

            ToolboxLog.Warn("项目浏览位置后台写盘循环异常。", error);
        }
    }

    /// <summary>退出前尽量把挂起的浏览位置落盘（最多等 5 秒；写不进去也不挡退出）。</summary>
    public void FlushDeferredWrites()
    {
        var deadline = Environment.TickCount64 + 5000;
        lock (_gate)
        {
            while (_pendingDeferred is not null || _writerRunning)
            {
                var remaining = (int)(deadline - Environment.TickCount64);
                if (remaining <= 0)
                {
                    return;
                }

                Monitor.Wait(_gate, remaining);
            }
        }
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
