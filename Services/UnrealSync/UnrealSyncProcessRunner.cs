using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 一次 Unreal 子进程运行的结果。
/// <see cref="StartedAtUtc"/> 是判断结果文件「是不是这一轮写的」的基准时刻，不是给用户看的时间。
/// </summary>
internal sealed record UnrealSyncProcessResult(int ExitCode, string Output, DateTime StartedAtUtc);

/// <summary>
/// 起 Unreal 命令进程、轮询进度文件、超时/取消收尾、拿回输出。
///
/// 【为什么要单独抽出来】
/// 老代码把"起进程 + 每秒轮询进度文件 + 30 分钟超时 + 取消即 Kill"整段写在
/// <c>UnrealSyncService.Run</c> 里，和清单构建、Python 脚本生成缠在一起。
/// 那段有三个坑，这里逐个修掉：
///
/// 一、**取消时进程杀不掉**。老写法把
/// <c>if (ct.IsCancellationRequested) Kill(...)</c> 放在轮询循环顶部，但取消几乎总是落在
/// <c>await Task.Delay(..., ct)</c> 里 —— 它直接抛 OperationCanceledException 掀掉整个循环，
/// 顶部那句检查永远轮不到。而 <c>using var process</c> 的 Dispose 只释放句柄、不结束进程，
/// 于是 UnrealEditor-Cmd.exe 变成孤儿继续占着工程锁，下一次同步根本起不来。
/// 这里把等待整段包进 try，取消和超时都在 catch 里**先杀进程树再往外抛**。
///
/// 二、**子进程输出编码没固定**。老代码只开了重定向没设编码，.NET 于是按父进程的
/// OEM 代码页解码（中文 Windows 是 936），而 Unreal 的 Python 层写的是 UTF-8
/// （在线执行路径还显式设了 <c>PYTHONUTF8=1</c>），结果所有中文日志必然乱码 ——
/// 偏偏这些输出只在出错时才会被人看，等于故障时线索全丢。
///
/// 三、**拿退出码判成败**。commandlet 只要工程里别处有编译错误就会返回非 0，
/// 那跟这次同步成没成功无关。判定规则各条链路也不一样，所以做成
/// <c>verdict</c> 回调交给调用方；链路该用的是
/// <see cref="IsFreshOutput"/>（结果文件是不是这一轮写的），不是退出码。
/// </summary>
internal static class UnrealSyncProcessRunner
{
    /// <summary>
    /// 轮询间隔。单次开销只是一个 FileInfo 取时间戳，取细一点让进度条跟得上
    /// Unreal 侧的阶段切换。取消响应速度不受这个值影响 ——
    /// 取消是 Task.Delay 自己中断的，不用等下一轮。
    /// </summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 起进程、等它跑完，把退出码和合并后的输出带回来。
    ///
    /// 这里**不判成败**：见类型注释第三条，交给 <paramref name="verdict"/>。
    /// </summary>
    /// <param name="onPoll">每轮轮询回调，参数是已等待时长；用来转发进度。</param>
    /// <param name="verdict">
    /// 可选的成败判定：返回 null 算成功，返回非空字符串就当失败原因抛出。
    /// </param>
    public static async Task<UnrealSyncProcessResult> RunAsync(
        ProcessStartInfo startInfo,
        TimeSpan timeout,
        string startFailureMessage,
        string timeoutMessage,
        Action<TimeSpan>? onPoll = null,
        Func<UnrealSyncProcessResult, string?>? verdict = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ApplyUtf8Redirection(startInfo);

        // 先记时刻再起进程：结果文件的新鲜度要跟这个时刻比，
        // 记晚了就可能把进程刚写出来的结果误判成上一轮的残留。
        var startedAtUtc = DateTime.UtcNow;
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(startFailureMessage);

        // 输出流必须在进程还活着的时候就开始读：Unreal 的日志量足够填满管道缓冲区，
        // 读晚了子进程会阻塞在写 stdout 上，表现就是「跑到一半不动了」。
        // 这两个任务故意不传 cancellationToken —— 取消时我们要杀进程，管道随之关闭，
        // 读取自然结束；传了 token 反而会在取消路径上留下没人 await 的失败任务。
        var outputTask = startInfo.RedirectStandardOutput
            ? process.StandardOutput.ReadToEndAsync()
            : Task.FromResult(string.Empty);
        var errorTask = startInfo.RedirectStandardError
            ? process.StandardError.ReadToEndAsync()
            : Task.FromResult(string.Empty);

        try
        {
            while (!process.HasExited)
            {
                var elapsed = DateTime.UtcNow - startedAtUtc;
                if (elapsed >= timeout)
                {
                    throw new TimeoutException(timeoutMessage);
                }

                onPoll?.Invoke(elapsed);
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
            }

            // 进程正好在取消的同一瞬间退出时也要认取消，否则会接着去解析
            // 用户已经放弃的这一轮结果，还把它当有效数据用下去。
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error) when (error is OperationCanceledException or TimeoutException)
        {
            KillProcessTree(process);
            // 杀完等一下读取任务收尾，免得 process 被 Dispose 时管道读到一半炸出
            // 没人接的异常，把真正的取消/超时原因盖掉。
            await DrainAsync(outputTask, errorTask).ConfigureAwait(false);
            throw;
        }

        // 进程已退出，但子进程可能还握着输出管道；给输出读取一个上限，
        // 否则超时和取消都不再生效，界面会一直停在"正在同步"。
        var outputWait = timeout - (DateTime.UtcNow - startedAtUtc);
        if (outputWait < TimeSpan.FromSeconds(1))
        {
            outputWait = TimeSpan.FromSeconds(1);
        }

        string output;
        try
        {
            await Task.WhenAll(outputTask, errorTask)
                .WaitAsync(outputWait, cancellationToken)
                .ConfigureAwait(false);
            output = await outputTask.ConfigureAwait(false) + await errorTask.ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            KillProcessTree(process);
            await DrainAsync(outputTask, errorTask).ConfigureAwait(false);
            throw new TimeoutException($"{timeoutMessage}（进程已经退出，但输出流没有结束）");
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            await DrainAsync(outputTask, errorTask).ConfigureAwait(false);
            throw;
        }

        var result = new UnrealSyncProcessResult(process.ExitCode, output, startedAtUtc);
        var failureReason = verdict?.Invoke(result);
        if (!string.IsNullOrEmpty(failureReason))
        {
            throw new InvalidOperationException(failureReason);
        }

        return result;
    }

    /// <summary>
    /// 带进度文件转发的重载：进度文件的读取与去重都交给
    /// <see cref="UnrealProgressFileWatcher{TState}"/>，调用方只管给类型和 JSON 选项。
    /// </summary>
    public static Task<UnrealSyncProcessResult> RunAsync<TState>(
        ProcessStartInfo startInfo,
        string progressFilePath,
        IProgress<TState>? progress,
        JsonSerializerOptions jsonOptions,
        TimeSpan timeout,
        string startFailureMessage,
        string timeoutMessage,
        Func<UnrealSyncProcessResult, string?>? verdict = null,
        CancellationToken cancellationToken = default)
        where TState : class
    {
        var watcher = new UnrealProgressFileWatcher<TState>(progressFilePath, progress, jsonOptions);
        return RunAsync(
            startInfo,
            timeout,
            startFailureMessage,
            timeoutMessage,
            _ => watcher.Poll(),
            verdict,
            cancellationToken);
    }

    /// <summary>
    /// 结果文件是不是**这一轮**写出来的。
    ///
    /// 判成败只看 <c>File.Exists</c> 是不够的：结果路径是固定的，而清场用的删除
    /// 会被占用等 IO 异常吞掉，删不掉时留在那儿的一定是上一次运行的结果 ——
    /// 于是这一轮明明没写出结果，却拿着上一轮的内容当成功往下走。
    /// 这是本项目「结果文件新鲜度判成败」的兜底，比看退出码可靠。
    /// </summary>
    public static bool IsFreshOutput(string path, DateTime startedAtUtc) =>
        TryGetLastWriteUtc(path) > startedAtUtc;

    /// <summary>取文件最后写入时间；取不到就当没有，交给调用方判失败。</summary>
    public static DateTime TryGetLastWriteUtc(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return DateTime.MinValue;
        }

        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>
    /// 清掉上一轮留下的进度/结果文件，并告诉调用方删干净了没有。
    ///
    /// 删不掉不是致命错误 —— <see cref="IsFreshOutput"/> 才是真正的兜底 ——
    /// 但调用方可以据此把「残留文件删不掉」写进报错，免得用户对着一份陈旧结果排查半天。
    /// </summary>
    public static bool TryClearStaleFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        try
        {
            if (!File.Exists(path))
            {
                return true;
            }

            File.Delete(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 被别的进程占着是常态（编辑器可能刚读了一半），交给新鲜度校验兜底。
            return false;
        }
    }

    private static void ApplyUtf8Redirection(ProcessStartInfo startInfo)
    {
        // UseShellExecute 为真时设编码会在 Process.Start 直接抛异常，先挡掉。
        if (startInfo.UseShellExecute)
        {
            return;
        }

        if (startInfo.RedirectStandardOutput)
        {
            startInfo.StandardOutputEncoding = Encoding.UTF8;
        }

        if (startInfo.RedirectStandardError)
        {
            startInfo.StandardErrorEncoding = Encoding.UTF8;
        }
    }

    private static async Task DrainAsync(Task<string> outputTask, Task<string> errorTask)
    {
        try
        {
            await Task.WhenAll(outputTask, errorTask)
                .WaitAsync(TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);
        }
        catch
        {
            // 收尾用的等待，任何失败都不该盖掉外面正在抛的取消/超时。
        }
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 清理失败不该盖掉原本的取消/超时信号。
        }
    }
}

/// <summary>
/// 进度文件转发器：文件的写入时间没变就不重复上报，
/// 免得每轮轮询都把同一段文案再推一次给界面。
/// </summary>
internal sealed class UnrealProgressFileWatcher<TState>
    where TState : class
{
    private readonly string _path;
    private readonly IProgress<TState>? _progress;
    private readonly JsonSerializerOptions _jsonOptions;
    private DateTime _lastWriteUtc = DateTime.MinValue;

    public UnrealProgressFileWatcher(string path, IProgress<TState>? progress, JsonSerializerOptions jsonOptions)
    {
        ArgumentNullException.ThrowIfNull(jsonOptions);
        _path = path ?? string.Empty;
        _progress = progress;
        _jsonOptions = jsonOptions;
    }

    public void Poll()
    {
        if (_progress is null || string.IsNullOrWhiteSpace(_path))
        {
            return;
        }

        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists || info.LastWriteTimeUtc <= _lastWriteUtc)
            {
                return;
            }

            _lastWriteUtc = info.LastWriteTimeUtc;
            // 用**共享删除**的方式读：Python 侧是用 os.replace 原子替换进度文件的，
            // 普通 File.ReadAllText 只共享读，替换端会拿到 PermissionError（然后靠它的
            // 40 次重试硬扛）；共享 ReadWrite/Delete 才能让"边读边替换"不互相卡。
            var state = JsonSerializer.Deserialize<TState>(ReadSharedText(_path), _jsonOptions);
            if (state is not null)
            {
                _progress.Report(state);
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            // 正在被写的进度文件读不全是常态，下一轮再读。
        }
    }

    /// <summary>
    /// 与 <c>UnrealSyncService.ReadSharedText</c> 同一套共享读语义（FileShare.ReadWrite | Delete）。
    /// 进度文件和结果文件都会在 Unreal 进程运行期间被原子替换，读的一侧必须让出删除权限。
    /// </summary>
    private static string ReadSharedText(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
