using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {

        private string? ResolveFfmpegPathOrNull()
        {
            var resolution = new FfmpegLocator(() => Settings.CurrentSettings.FFmpegPath).Resolve();
            return resolution.IsFound ? resolution.ExecutablePath : null;
        }

        /// <summary>ffprobe 不与 ffmpeg 同目录时退回随包路径；都没有就返回 null。</summary>
        private string? ResolveFfprobePath()
        {
            var ffmpeg = ResolveFfmpegPathOrNull();
            if (ffmpeg is not null)
            {
                var candidate = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            var bundled = Path.Combine(
                AppContext.BaseDirectory,
                FfmpegLocator.BundledFolderRelativePath.Replace('\\', Path.DirectorySeparatorChar),
                "ffprobe.exe");
            return File.Exists(bundled) ? bundled : null;
        }

        /// <summary>
        /// 跑 ffmpeg 并按处理时间回报进度（需要调用方加 <c>-progress pipe:1</c>）。
        ///
        /// ffmpeg 默认只在结束时给结果，长文件（5.1/250 MB）会让人盯着 0% 三十多秒。
        /// `-progress pipe:1` 会周期性往 stdout 打 key=value，其中 out_time 是已处理时长，
        /// 除以总时长就是真实百分比；仅有 out_time_us 时按微秒换算。
        /// </summary>
        private static async Task<string> RunProcessWithProgressAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan totalDuration,
            Action<double>? onProgress,
            CancellationToken cancellationToken)
        {
            var result = await RunProcessWithProgressResultAsync(
                executablePath,
                arguments,
                totalDuration,
                onProgress,
                cancellationToken).ConfigureAwait(true);
            return result.StandardError;
        }

        /// <summary>跑 ffmpeg 并回报进度，同时保留退出码和 stderr。</summary>
        private static async Task<ProcessRunResult> RunProcessWithProgressResultAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan totalDuration,
            Action<double>? onProgress,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = startInfo };
            process.Start();

            // stderr 要整段留着：loudnorm 的 JSON 是在结束时打到 stderr 的。
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            var totalSeconds = totalDuration.TotalSeconds;
            try
            {
                while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(true) is { } line)
                {
                    if (onProgress is null || totalSeconds <= 0)
                    {
                        continue;
                    }

                    double seconds = -1;
                    if (line.StartsWith("out_time=", StringComparison.Ordinal) &&
                        TimeSpan.TryParse(line["out_time=".Length..], out var parsed))
                    {
                        seconds = parsed.TotalSeconds;
                    }
                    else if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                             double.TryParse(line["out_time_us=".Length..], NumberStyles.Float,
                                 CultureInfo.InvariantCulture, out var micro))
                    {
                        seconds = micro / 1_000_000d;
                    }

                    if (seconds >= 0)
                    {
                        onProgress(Math.Clamp(seconds / totalSeconds, 0d, 1d));
                    }
                }

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(true);
                return new ProcessRunResult(
                    process.ExitCode,
                    string.Empty,
                    await stderrTask.ConfigureAwait(true));
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                throw;
            }
        }

        private sealed record ProcessRunResult(int ExitCode, string StandardOutput, string StandardError);

        /// <summary>跑一次外部进程，保留退出码和两路输出，供需要区分“没有结果”和“执行失败”的调用方使用。</summary>
        private static async Task<ProcessRunResult> RunProcessWithResultAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = startInfo };
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(true);
                var stdout = await stdoutTask.ConfigureAwait(true);
                var stderr = await stderrTask.ConfigureAwait(true);
                return new ProcessRunResult(process.ExitCode, stdout, stderr);
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                throw;
            }
        }

        /// <summary>跑一次外部进程，返回 stdout + stderr（ffprobe/ffmpeg 的提示都在 stderr）。</summary>
        private static async Task<string> RunProcessAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            var result = await RunProcessWithResultAsync(executablePath, arguments, cancellationToken)
                .ConfigureAwait(true);
            // ffprobe 把结果给 stdout、warning 给 stderr；stdout 有内容时以 stdout 为准。
            return string.IsNullOrEmpty(result.StandardOutput) ? result.StandardError : result.StandardOutput;
        }

        /// <summary>取消时把子进程杀掉：只取消读取的话 ffmpeg 会继续跑、继续占文件。</summary>
        private static void TryKillProcess(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("结束音频处理进程失败", error);
            }
        }

        private static string FormatDuration(TimeSpan duration) =>
            duration.TotalHours >= 1
                ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
                : $"{duration.Minutes}:{duration.Seconds:00}";

        private static string FormatFileSize(long bytes) =>
            bytes >= 1024L * 1024 * 1024
                ? $"{bytes / (1024d * 1024 * 1024):0.00} GB"
                : bytes >= 1024L * 1024
                    ? $"{bytes / (1024d * 1024):0.0} MB"
                    : $"{bytes / 1024d:0} KB";

        /// <summary>输出 WAV 的位深跟着源走：16 bit 源不升位，24/32 位源不降位。</summary>
        private static string GetPcmCodec(BgmAudioInfo info)
            => info.BitDepth > 16 ? "pcm_s24le" : "pcm_s16le";

        /// <summary>限幅器天花板：按响度口径固定 −1 dBTP；按峰值口径取目标峰值 +0.1 dB。</summary>
        private static double GetLimiterLimit(AudioLevelProfile profile)
            => profile.ByLoudness
                ? 0.89
                : Math.Clamp(Math.Pow(10, (profile.TargetPeakDbtp + 0.1) / 20d), 0.2, 0.999);

        /// <summary>
        /// 用 ffmpeg 滤镜处理音频并写入临时 WAV，带进度回报；输出缺失或不足 WAV 头长度时删除并返回 null。
        /// </summary>
        private async Task<string?> RunAudioFilterAsync(
            string sourcePath,
            string filter,
            TimeSpan duration,
            string outputCodec,
            string tempFolder,
            string fileName,
            string progressLabel,
            double progressStart,
            double progressSpan,
            CancellationToken cancellationToken)
        {
            var ffmpeg = ResolveFfmpegPathOrNull()
                ?? throw new InvalidOperationException("找不到 ffmpeg.exe。");
            Directory.CreateDirectory(tempFolder);
            var tempPath = Path.Combine(tempFolder, fileName);
            await RunProcessWithProgressAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1",
                 "-i", sourcePath,
                 "-af", filter,
                 "-ar", "48000",
                 "-c:a", outputCodec,
                 tempPath],
                duration,
                ratio => UpdateGlobalProgress(
                    $"{progressLabel} {ratio * 100:0}%",
                    progressStart + Math.Clamp(ratio * progressSpan, 0d, progressSpan),
                    fileName),
                cancellationToken).ConfigureAwait(true);
            if (!File.Exists(tempPath) || new FileInfo(tempPath).Length <= 44)
            {
                TryDeleteFile(tempPath);
                return null;
            }

            return tempPath;
        }

        /// <summary>ffprobe 读出来的一行信息。位深对 float 容器可能是 0，交给调用方显示「—」。</summary>
        private sealed record BgmAudioInfo(
            string? Codec,
            int SampleRate,
            int BitDepth,
            int Channels,
            TimeSpan Duration,
            long FileSize,
            long BitRate);

        private async Task<BgmAudioInfo> ProbeAudioInfoAsync(string path, CancellationToken cancellationToken)
        {
            var ffprobe = ResolveFfprobePath();
            if (ffprobe is null)
            {
                throw new InvalidOperationException("找不到 ffprobe.exe（应和 ffmpeg 放在一起）。");
            }

            var output = await RunProcessAsync(
                ffprobe,
                ["-v", "error",
                 "-select_streams", "a:0",
                 "-show_entries", "stream=codec_name,sample_rate,channels,bits_per_sample,bits_per_raw_sample,duration",
                 "-show_entries", "format=duration,size,bit_rate",
                 "-of", "default=noprint_wrappers=1",
                 path],
                cancellationToken).ConfigureAwait(true);

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var index = line.IndexOf('=');
                if (index > 0)
                {
                    map[line[..index].Trim()] = line[(index + 1)..].Trim();
                }
            }

            static int ParseInt(Dictionary<string, string> source, params string[] keys)
            {
                foreach (var key in keys)
                {
                    if (source.TryGetValue(key, out var raw) &&
                        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    {
                        return value;
                    }
                }

                return 0;
            }

            static long ParseLong(Dictionary<string, string> source, params string[] keys)
            {
                foreach (var key in keys)
                {
                    if (source.TryGetValue(key, out var raw) &&
                        long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    {
                        return value;
                    }
                }

                return 0;
            }

            static double ParseDouble(Dictionary<string, string> source, params string[] keys)
            {
                foreach (var key in keys)
                {
                    if (source.TryGetValue(key, out var raw) &&
                        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    {
                        return value;
                    }
                }

                return 0d;
            }

            map.TryGetValue("codec_name", out var codec);
            var durationSeconds = ParseDouble(map, "duration");
            // 少数容器的 stream 段没有 duration，只有 format 段有。
            if (durationSeconds <= 0)
            {
                durationSeconds = ParseDouble(map, "DURATION");
            }

            return new BgmAudioInfo(
                codec,
                ParseInt(map, "sample_rate"),
                // bits_per_sample 对 float 容器常给 0，退回 bits_per_raw_sample。
                ParseInt(map, "bits_per_sample", "bits_per_raw_sample"),
                ParseInt(map, "channels"),
                TimeSpan.FromSeconds(Math.Max(0, durationSeconds)),
                ParseLong(map, "size"),
                ParseLong(map, "bit_rate"));
        }

        /// <summary>
        /// 用 loudnorm 量一条的响度（ITU-R BS.1770-3）。<paramref name="duration"/> 给了就走带进度的分支
        /// （回调 0~1 的比例），否则一次性跑完。
        /// </summary>
        private async Task<VoiceLoudnessMeasurement?> MeasureBgmLoudnessAsync(
            string path,
            CancellationToken cancellationToken,
            TimeSpan duration = default,
            Action<double>? onProgress = null)
        {
            var ffmpeg = ResolveFfmpegPathOrNull();
            if (ffmpeg is null)
            {
                throw new InvalidOperationException("找不到 ffmpeg.exe。");
            }

            var arguments = new List<string>
            {
                "-hide_banner", "-nostats"
            };
            if (onProgress is not null && duration > TimeSpan.Zero)
            {
                arguments.Add("-progress");
                arguments.Add("pipe:1");
            }

            arguments.AddRange(["-i", path,
                "-af", "loudnorm=I=-12:TP=-1:print_format=json",
                "-f", "null", "-"]);

            var output = onProgress is not null && duration > TimeSpan.Zero
                ? await RunProcessWithProgressAsync(ffmpeg, arguments, duration, onProgress, cancellationToken)
                    .ConfigureAwait(true)
                : await RunProcessAsync(ffmpeg, arguments, cancellationToken).ConfigureAwait(true);

            var parsed = AudioLoudnormJson.Parse(output);
            if (parsed is not null && parsed.HasPeak)
            {
                return parsed;
            }

            // 短音效（0.2~0.5 秒的按键、解锁声）在这条路上量不出东西：
            // loudnorm 的积分响度被门控吃掉，真峰有时也读不到。
            // 退回 ebur128 单独量真峰 —— 音效本来就只看峰值。
            var peak = await MeasureTruePeakAsync(ffmpeg, path, cancellationToken).ConfigureAwait(true);
            if (double.IsNaN(peak))
            {
                return parsed;   // 连峰值都没有：真的静音或损坏，交给调用方判"测不出"
            }

            return new VoiceLoudnessMeasurement(double.NaN, peak, double.NaN)
            {
                Duration = parsed?.Duration
            };
        }

        /// <summary>只用 ebur128 量真峰（dBFS）。量不到返回 NaN。</summary>
        private static async Task<double> MeasureTruePeakAsync(
            string ffmpegPath,
            string path,
            CancellationToken cancellationToken)
        {
            var output = await RunProcessAsync(
                ffmpegPath,
                ["-hide_banner", "-nostats", "-i", path,
                 "-af", "ebur128=peak=true", "-f", "null", "-"],
                cancellationToken).ConfigureAwait(true);

            // ebur128 的摘要行是 "True peak:  -0.8 dBFS"；
            // 老版本没有真峰时退回采样峰 "Peak:"。
            var match = Regex.Match(output, @"True peak:\s*(-?[\d.]+)", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                match = Regex.Match(output, @"Peak:\s*(-?[\d.]+)", RegexOptions.IgnoreCase);
            }

            return match.Success
                && double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var value)
                ? value
                : double.NaN;
        }
    }
}
