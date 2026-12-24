using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 用 PyMSS 的 UVR-DeNoise 给语音去噪：整批先转码到临时目录，再启动一次推理处理整个目录。
/// 转码只改编码格式为 pcm_s16le，不调整电平；最终响度由后续规整统一。
/// </summary>
internal sealed class PymssDenoiseService
{
    private static readonly string[] CandidateCli =
    [
        @"E:\Pymss Studio\pymss-cli\Scripts\pymss.exe",
        @"D:\Pymss Studio\pymss-cli\Scripts\pymss.exe",
        @"C:\Pymss Studio\pymss-cli\Scripts\pymss.exe"
    ];

    private static readonly string[] CandidateModelDirs =
    [
        @"E:\Pymss Studio\models",
        @"D:\Pymss Studio\models",
        @"C:\Pymss Studio\models"
    ];

    public const string ModelName = "UVR-DeNoise";

    /// <summary>VR 模型给两条轨：干净的是 "No Noise"，另一条是被抽走的噪声。</summary>
    private const string CleanStemSuffix = "_No Noise.wav";


    /// <summary>
    /// 混回原始的比例（0 = 纯去噪，1 = 纯原始）。
    ///
    /// UVR 是把"噪声 + 瞬态"一起拿走的 —— 底噪没了，但字头、气口、齿音的边缘
    /// 也被抹平，听感是"黏糊了一层"。用户 2026-11-06 实际 A/B 后定为 0.25：
    /// 混回四分之一原始，字头回来了，嘶声回升约 2 dB，仍可接受。
    ///
    /// 这是取舍不是优化：混得越多越清晰、底噪也越多，没有两全。
    /// </summary>

    public static string? LocateCli() => CandidateCli.FirstOrDefault(File.Exists);

    public static string? LocateModelDir() => CandidateModelDirs.FirstOrDefault(Directory.Exists);

    /// <summary>批量结果：成功替换回原位的文件，以及失败的文件与原因。</summary>
    public sealed record DenoiseBatchResult(
        IReadOnlyList<string> Succeeded,
        IReadOnlyList<(string File, string Reason)> Failed);

    /// <summary>
    /// 一次处理整批。<paramref name="onProgress"/> 给 0~1（本批内部进度），
    /// <paramref name="onPhase"/> 给阶段名（准备 / 加载模型 / 去噪 / 回写）。
    /// </summary>
    public async Task<DenoiseBatchResult> DenoiseBatchAsync(
        string cliPath,
        string modelDir,
        string ffmpegPath,
        IReadOnlyList<string> files,
        string workDir,
        Action<double, string>? onProgress,
        Action<string>? onPhase,
        CancellationToken cancellationToken)
    {
        var stagingIn = Path.Combine(workDir, "in");
        var stagingOut = Path.Combine(workDir, "out");
        ResetDirectory(stagingIn);
        ResetDirectory(stagingOut);

        // 文件名加序号前缀：同名文件不会互相覆盖，回写时也能一一对应。
        var staged = new List<(string Source, string Stem)>();
        var failed = new List<(string, string)>();
        onPhase?.Invoke("正在准备（转码）");

        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var source = files[index];
            var stem = $"{index + 1:000}_{Path.GetFileNameWithoutExtension(source)}";
            var stagedPath = Path.Combine(stagingIn, stem + ".wav");

            // 只转码，不做电平处理；模型内部会自行归一化。
            var prepared = await RunFfmpegAsync(
                ffmpegPath,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", source,
                 "-c:a", "pcm_s16le", stagedPath],
                cancellationToken).ConfigureAwait(false);

            if (prepared && File.Exists(stagedPath))
            {
                staged.Add((source, stem));
            }
            else
            {
                failed.Add((source, "暂存失败"));
                AtomicFileWriter.TryDelete(stagedPath);
            }

            // 准备只占一小截：这一步每条 0.2 秒，推理才是大头。
            onProgress?.Invoke(
                (index + 1) / (double)files.Count * 0.08,
                $"第 {index + 1} / {files.Count} 条 · {Path.GetFileName(source)} · 转码中");
        }

        if (staged.Count == 0)
        {
            return new DenoiseBatchResult([], failed);
        }

        onPhase?.Invoke("正在加载模型");
        var exitCode = await RunInferAsync(
            cliPath, modelDir, stagingIn, stagingOut, onProgress, onPhase, cancellationToken).ConfigureAwait(false);

        onPhase?.Invoke("正在回写");

        var succeeded = new List<string>();

        // 回写只是把结果盖回原位（纯文件操作），占最后 8% 纯属收尾的视觉缓冲：
        // 大文件复制也要几秒，进度条别在 92% 处突然跳到完成。
        var written = 0;
        void ReportWrite()
        {
            written++;
            onProgress?.Invoke(
                0.92 + Math.Min(written, staged.Count) / (double)staged.Count * 0.07,
                $"回写 {Math.Min(written, staged.Count)} / {staged.Count} 条");
        }

        foreach (var (source, stem) in staged)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var clean = Path.Combine(stagingOut, stem, stem + CleanStemSuffix);
            if (!File.Exists(clean))
            {
                failed.Add((source, exitCode == 0 ? "没有产出干净轨" : $"pymss 退出码 {exitCode}"));
                ReportWrite();
                continue;
            }

            try
            {
                // 直接落去噪结果，不再与原始音频混合。
                var temp = source + ".denoised.wav";
                try
                {
                    File.Copy(clean, temp, overwrite: true);
                    File.Move(temp, source, overwrite: true);
                    succeeded.Add(source);
                }
                finally
                {
                    AtomicFileWriter.TryDelete(temp);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failed.Add((source, error.Message));
            }

            ReportWrite();
        }

        onProgress?.Invoke(1d, $"回写完成：{succeeded.Count} 条成功"
            + (failed.Count > 0 ? $"，{failed.Count} 条失败" : string.Empty));
        return new DenoiseBatchResult(succeeded, failed);
    }

    private static async Task<int> RunInferAsync(
        string cliPath,
        string modelDir,
        string inputDir,
        string outputDir,
        Action<double, string>? onProgress,
        Action<string>? onPhase,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = cliPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in new[]
        {
            "infer", ModelName,
            "--model-dir", modelDir,
            "-i", inputDir,
            "-o", outputDir,
            "--save-as-folder",
            "--device", "cuda"
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return -1;
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var lastPercent = -1d;
        var lastOverall = -1d;
        var firstLine = true;
        var innerPercent = 0d;
        var startedFiles = 0;   // tqdm 外层报的是"正在处理第几条"，从 1 开始
        var totalFiles = 0;

        try
        {
            while (true)
            {
                var line = await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                // 两行 tqdm 的百分比含义不同：
                //   Processing VR batches: 47%   ← 这一条内部的进度
                //   Total progress:        12%   ← 整批文件的进度
                // 之前两种都收，数字就在两个尺度之间来回跳（2026-11-05 实测）。
                // 现在只认 Processing 的百分比，Total 只用来取"第几条"。
                var isTotalLine = line.Contains("Total progress", StringComparison.OrdinalIgnoreCase);
                var isInnerLine = !isTotalLine && line.Contains("Processing", StringComparison.OrdinalIgnoreCase);

                if (isTotalLine)
                {
                    var (done, total) = ParseFileCounter(line);
                    if (total > 0)
                    {
                        startedFiles = done;
                        totalFiles = total;
                    }
                }
                else if (isInnerLine)
                {
                    var parsed = ParseProgressPercent(line);
                    if (parsed is not null)
                    {
                        innerPercent = parsed.Value;
                    }
                }
                else
                {
                    continue;
                }

                if (firstLine)
                {
                    firstLine = false;
                    onPhase?.Invoke("正在去噪");
                }

                if (Math.Abs(innerPercent - lastPercent) < 0.5)
                {
                    continue;
                }

                lastPercent = innerPercent;

                // 还没读到外层的 "Total progress" 之前先不动：
                // 拿 1 当总数会算出 90% 的假进度，之后又被单调保护卡在那里下不来。
                if (totalFiles <= 0)
                {
                    continue;
                }

                // 整批进度 =（已完成的条数 + 本条百分比）/ 总条数。
                // 原来直接拿本条百分比映射整条进度，每换一条就跌回 8%
                //（三条文件时 8→100→8→100→8→100，2026-11-09 用户报的）。
                // tqdm 外层报的 "1/3" 是"正在处理第 1 条"，所以已完成 = started - 1。
                var batchTotal = totalFiles;
                var completedFiles = Math.Clamp(startedFiles - 1, 0, Math.Max(batchTotal - 1, 0));
                var overall = (completedFiles + Math.Clamp(innerPercent, 0d, 100d) / 100d) / batchTotal;

                // 推理占整段 8% ~ 92%：留 8% 给回写（复制结果、逐条推进）。
                var mapped = 0.08 + Math.Clamp(overall, 0d, 1d) * 0.84;
                if (mapped <= lastOverall)
                {
                    continue;
                }

                lastOverall = mapped;

                var counter = $" · 第 {Math.Clamp(Math.Max(startedFiles, 1), 1, batchTotal)} / {batchTotal} 条";
                var vram = ReadVramText();

                onProgress?.Invoke(
                    mapped,
                    $"本条 {innerPercent:0}%{counter}"
                    + (vram.Length > 0 ? " · " + vram : string.Empty));
            }
        }
        catch (OperationCanceledException)
        {
            // 只取消"读"没用：pymss 还在跑。必须把进程树杀掉，界面才真的停下。
            TryKill(process);
            throw;
        }

        try
        {
            await stdoutTask.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        return process.ExitCode;
    }

    private static string _vramCache = string.Empty;
    private static DateTime _vramCacheAt = DateTime.MinValue;

    /// <summary>
    /// 读一次显存占用。用户要拿它判断"能不能同时开别的程序"。
    ///
    /// nvidia-smi 一次要 50~100ms，进度回调却是几十毫秒一次，
    /// 所以缓存 5 秒 —— 数字够新，又不会把推理拖慢。
    /// </summary>
    private static string ReadVramText()
    {
        if (DateTime.UtcNow - _vramCacheAt < TimeSpan.FromSeconds(5))
        {
            return _vramCache;
        }

        _vramCacheAt = DateTime.UtcNow;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var argument in new[]
            {
                "--query-gpu=memory.used,memory.total",
                "--format=csv,noheader,nounits"
            })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                _vramCache = string.Empty;
                return _vramCache;
            }

            var output = process.StandardOutput.ReadLine();
            process.WaitForExit(1500);

            if (string.IsNullOrWhiteSpace(output))
            {
                _vramCache = string.Empty;
                return _vramCache;
            }

            var parts = output.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 2 ||
                !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var used) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var total))
            {
                _vramCache = string.Empty;
                return _vramCache;
            }

            _vramCache = $"显存 {used / 1024:0.0}/{total / 1024:0.0} GB（剩 {(total - used) / 1024:0.0} GB）";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // 没有 NVIDIA 显卡或没装驱动：不显示这一段就是了。
            _vramCache = string.Empty;
        }

        return _vramCache;
    }

    /// <summary>从 tqdm 的 <c>5/40</c> 里抠出"第几条 / 共几条"。</summary>
    private static (int Done, int Total) ParseFileCounter(string line)
    {
        var match = Regex.Match(line, @"(\d+)/(\d+)");
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var done) ||
            !int.TryParse(match.Groups[2].Value, out var total) ||
            total <= 0 || done > total)
        {
            return (0, 0);
        }

        return (done, total);
    }

    /// <summary>
    /// 从 tqdm 的一行里抠百分比。形如
    /// <c>Processing VR batches:  45%|████     | 1/3 [00:20&lt;00:35, 30s/it]</c>。
    ///
    /// <c>Total progress</c> 是文件级（1/1），<c>Processing</c> 才是批内 —— 两个都收，
    /// 取任意一个能拿到的百分比即可（它们单调递增）。
    /// </summary>
    private static double? ParseProgressPercent(string line)
    {
        if (string.IsNullOrWhiteSpace(line) ||
            (!line.Contains("Processing", StringComparison.OrdinalIgnoreCase) &&
             !line.Contains("Total progress", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var match = Regex.Match(line, @"(\d{1,3})%");
        return match.Success && double.TryParse(match.Groups[1].Value, out var value) ? value : null;
    }

    private static async Task<bool> RunFfmpegAsync(string ffmpegPath, string[] arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return false;
        }

        try
        {
            await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    private static void ResetDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 删不掉就复用：里面的旧文件会被同名覆盖。
        }

        Directory.CreateDirectory(path);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 已经退了就没什么可杀的。
        }
    }
}

/// <summary>
/// 记录"哪些文件已经去噪过"。
///
/// 去噪一条要一两分钟，不能每次规整都重跑 —— 靠「文件名 + 大小 + 修改时间」
/// 认身份，文件被换掉（大小或时间变了）就自然失效，需要重新去噪。
/// </summary>
internal sealed class VoiceDenoiseCacheService
{
    private sealed record Entry(string FileName, long Length, long Ticks);

    public bool IsDenoised(ProjectInfo project, string chapterCode, string language, string filePath)
    {
        var entry = Load(project, chapterCode, language).FirstOrDefault(item =>
            string.Equals(item.FileName, Path.GetFileName(filePath), StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return false;
        }

        var info = new FileInfo(filePath);
        return info.Exists && entry.Length == info.Length && entry.Ticks == info.LastWriteTimeUtc.Ticks;
    }

    public void MarkDenoised(ProjectInfo project, string chapterCode, string language, string filePath)
    {
        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            return;
        }

        var entries = Load(project, chapterCode, language)
            .Where(item => !string.Equals(item.FileName, info.Name, StringComparison.OrdinalIgnoreCase))
            .Append(new Entry(info.Name, info.Length, info.LastWriteTimeUtc.Ticks))
            .ToList();

        Save(project, chapterCode, language, entries);
    }

    /// <summary>工作文件改名或复制出新文件后同步去噪标记，避免下一次规整重复去噪。</summary>
    public void RenameDenoised(
        ProjectInfo project,
        string chapterCode,
        string language,
        string oldPath,
        string newPath,
        bool keepOld = false)
    {
        var oldName = Path.GetFileName(oldPath);
        var entries = Load(project, chapterCode, language);
        var index = entries.FindIndex(item =>
            string.Equals(item.FileName, oldName, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return;
        }

        var newInfo = new FileInfo(newPath);
        if (!newInfo.Exists)
        {
            if (!keepOld)
            {
                entries.RemoveAt(index);
            }
        }
        else
        {
            var renamed = new Entry(newInfo.Name, newInfo.Length, newInfo.LastWriteTimeUtc.Ticks);
            if (keepOld)
            {
                entries.Add(renamed);
            }
            else
            {
                entries[index] = renamed;
            }
        }

        Save(project, chapterCode, language, entries);
    }

    private static void Save(ProjectInfo project, string chapterCode, string language, List<Entry> entries)
    {
        var path = GetPath(project, chapterCode, language);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFileWriter.WriteAllText(
                path,
                System.Text.Json.JsonSerializer.Serialize(
                    entries,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ToolboxLog.Warn($"去噪标记保存失败：{path}", error);
        }
    }

    private static List<Entry> Load(ProjectInfo project, string chapterCode, string language)
    {
        var path = ResolveExistingPath(project, chapterCode, language);
        if (path is null)
        {
            return [];
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ToolboxLog.Warn($"去噪标记读取失败，按未去噪处理：{path}", error);
            return [];
        }
    }

    /// <summary>去噪标记的当前落盘路径；文件不存在返回 null。</summary>
    private static string? ResolveExistingPath(ProjectInfo project, string chapterCode, string language)
    {
        var path = GetPath(project, chapterCode, language);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// 落点：<c>&lt;项目&gt;/Derived/Denoise/{章节}__{语种}.json</c>（可丢弃的派生数据）。
    ///
    /// 带语种是因为标记按**文件名**认身份：多语种下每个语种目录里都有 <c>Vo-001.wav</c>，
    /// 共用一份标记会把别的语种的文件当成"已去噪"。
    /// </summary>
    private static string GetPath(ProjectInfo project, string chapterCode, string language) =>
        Path.Combine(
            WorkspacePathUtility.GetProjectDerivedDenoiseFolderPath(project),
            $"{chapterCode}__{language}.json");


}
