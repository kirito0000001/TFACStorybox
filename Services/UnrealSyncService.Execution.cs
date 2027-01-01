using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services.Atlas;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

internal sealed partial class UnrealSyncService
{

    /// <summary>
    /// 进程输出只留末尾这一段。
    ///
    /// 留**末尾**而不是开头：报错时要的是"最后发生了什么"（脚本抛的异常、编辑器崩在哪），
    /// 开头那几十行都是插件加载、日志初始化之类，对定位没多大用。
    /// </summary>
    private static string TrimProcessOutput(string? output, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return "（进程没有任何输出 —— 这一条本身就是线索：它可能根本没启动起来）";
        }

        return output.Length <= maxLength
            ? output
            : $"…（前文已省略 {output.Length - maxLength} 个字符）…{Environment.NewLine}{output[^maxLength..]}";
    }

    /// <summary>
    /// 写清单与脚本、启动并等待 Unreal 任务、读取本轮结果文件。
    /// 成败以本轮结果文件与执行报告为准，不看退出码；在线编辑器不可用时由执行服务回退到离线。
    /// </summary>
    public async Task<UnrealSyncResult> RunAsync(
        UnrealSyncContext context,
        UnrealSyncChangePlan changePlan,
        IProgress<UnrealSyncProgressUpdate>? progress = null,
        Action<string>? onUsedOffline = null,
        Action<string>? onOfflineFallback = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var savedFolder = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Saved", "GalExcleTools");
        var manifestPath = Path.Combine(savedFolder, "gal-sync-manifest.json");
        var scriptPath = Path.Combine(savedFolder, "gal_sync_import.py");
        var progressPath = Path.Combine(savedFolder, "gal-sync-progress.json");
        var resultPath = Path.Combine(savedFolder, "gal-sync-result.json");
        var importDetailsPath = Path.Combine(savedFolder, ImportDetailsFileName);

        // 清单 / 脚本 / 启动参数都是同步写盘：放到后台线程，避免调用方在 UI 线程上卡住。
        var (launch, offlineStartInfo) = await Task.Run(() =>
        {
            Directory.CreateDirectory(savedFolder);
            // 上一轮的结果先清掉；删不掉时由「结果文件是否本轮写入」的新鲜度判定兜住。
            UnrealSyncProcessRunner.TryClearStaleFile(progressPath);
            UnrealSyncProcessRunner.TryClearStaleFile(resultPath);
            UnrealSyncProcessRunner.TryClearStaleFile(importDetailsPath);

            progress?.Report(new UnrealSyncProgressUpdate("正在写入同步清单...", 0)
            {
                Stage = UnrealSyncProgressPlan.Prepare
            });
            WriteManifest(context, changePlan, manifestPath, progressPath, resultPath);
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new UnrealSyncProgressUpdate("正在写入 Unreal Python 脚本...", 40)
            {
                Stage = UnrealSyncProgressPlan.Prepare
            });
            WritePythonScript(scriptPath, manifestPath);
            cancellationToken.ThrowIfCancellationRequested();

            var offlineStart = CreateOfflineStartInfo(context, scriptPath);
            var preparedLaunch = _taskExecutionService.BuildLaunch(
                context.EditorPath,
                context.UnrealProjectPath,
                scriptPath,
                Path.Combine(savedFolder, "gal-sync-remote-job.json"),
                offlineStart);
            return (preparedLaunch, offlineStart);
        }, cancellationToken);

        progress?.Report(new UnrealSyncProgressUpdate(
            launch.UsesRunningEditor
                ? "正在通过运行中的编辑器执行（在线）..."
                : "正在启动 Unreal Editor 命令进程（离线，较慢）...",
            80)
        {
            // 构造启动参数的收尾，仍属于"准备"；随后脚本自己从 60 开始报执行进度。
            Stage = UnrealSyncProgressPlan.Prepare
        });

        var processResult = await UnrealPythonTaskExecutionService.RunWithOfflineFallbackAsync(
            launch,
            offlineStartInfo,
            startInfo => UnrealSyncProcessRunner.RunAsync(
                startInfo,
                progressPath,
                progress,
                _jsonOptions,
                UnrealSyncTimeout,
                "无法启动 Unreal Editor。",
                "Unreal Editor 同步超过 30 分钟，已终止进程。",
                // 判成败看**结果文件是不是这一轮写的**，不看退出码：
                // 退出码非 0 可能只是工程里别处有编译错误，与本轮成不成无关；
                // 而脚本走到最后一定会 write_result（见脚本末尾），
                // 所以"结果不新鲜"就等于"它没跑完"。
                //
                // 失败时必须带上进程输出：编辑器为什么没跑起来，通常只体现在 stdout/stderr 里。
                verdict: result => UnrealSyncProcessRunner.IsFreshOutput(resultPath, result.StartedAtUtc)
                    ? null
                    : $"Unreal 没有写出这一轮的同步结果（结果文件缺失，或仍是上一轮留下的）。"
                      + $"\r\n退出码：{result.ExitCode}；用时：{(result.StartedAtUtc == default ? "未知" : (DateTime.UtcNow - result.StartedAtUtc).ToString(@"mm\:ss"))}"
                      + $"\r\n结果文件：{resultPath}"
                      + $"\r\n—— Unreal 进程输出 ——\r\n{TrimProcessOutput(result.Output, 3000)}",
                cancellationToken: cancellationToken),
            onNoOnlineEditor: onUsedOffline,
            onOfflineFallback: onOfflineFallback).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        // 脚本已经报了 100，这里只是 C# 在收尾（读结果文件 / 日志）。百分比也给 100，
        // 否则归一化之后会从 100% 倒退回 87.5% —— 那正是"进度条忽然往回走"的来源。
        progress?.Report(new UnrealSyncProgressUpdate("正在收集 Unreal 同步结果...", 100)
        {
            Stage = "Collect"
        });
        var output = processResult.Output + ReadLatestLogSnippet(context);
        var report = ReadExecutionReport(resultPath);
        return new UnrealSyncResult(processResult.ExitCode, manifestPath, scriptPath, progressPath, resultPath, output, report);
    }

    /// <summary>
    /// 离线执行参数：冷启一个无头编辑器运行同一份脚本。
    /// 必须用 <c>-run=pythonscript -script=...</c>；<c>-ExecutePythonScript=...</c> 在无头 commandlet 路径下
    /// 不保证被执行，脚本不执行就不会写结果文件。
    /// </summary>
    private static ProcessStartInfo CreateOfflineStartInfo(UnrealSyncContext context, string scriptPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = context.EditorPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(context.UnrealProjectPath);
        startInfo.ArgumentList.Add("-run=pythonscript");
        startInfo.ArgumentList.Add($"-script={scriptPath}");
        startInfo.ArgumentList.Add("-unattended");
        startInfo.ArgumentList.Add("-nosplash");
        startInfo.ArgumentList.Add("-nosound");
        startInfo.ArgumentList.Add("-nop4");
        return startInfo;
    }

    private UnrealSyncExecutionReport? ReadExecutionReport(string resultPath)
    {
        try
        {
            return File.Exists(resultPath)
                ? JsonSerializer.Deserialize<UnrealSyncExecutionReport>(ReadSharedText(resultPath), _jsonOptions)
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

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

    private static string ReadLatestLogSnippet(UnrealSyncContext context)
    {
        try
        {
            var logsFolder = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Saved", "Logs");
            if (!Directory.Exists(logsFolder))
            {
                return string.Empty;
            }

            var latestLogPath = Directory
                .EnumerateFiles(logsFolder, "*.log", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (latestLogPath is null)
            {
                return string.Empty;
            }

            var lines = File
                .ReadLines(latestLogPath, Encoding.UTF8)
                .Where(line =>
                    line.Contains("GalExcleTools", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("LogCSVImportFactory", StringComparison.OrdinalIgnoreCase))
                .TakeLast(200)
                .ToList();
            return lines.Count == 0
                ? string.Empty
                : $"\n[Unreal 日志确认：{latestLogPath}]\n{string.Join('\n', lines)}";
        }
        catch
        {
            return string.Empty;
        }
    }
}
