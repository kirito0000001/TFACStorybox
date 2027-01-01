using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>
/// CLI 的 ffmpeg 定位。规则跟桌面端一致：优先使用显式指定的路径，其次读应用设置，
/// 再找随包/仓库里的副本；不偷偷从 PATH 里捡一个版本不可控的 ffmpeg。
/// CLI 额外支持 --ffmpeg，方便从任意目录运行。
/// </summary>
internal static class CliFfmpegResolver
{
    private const string BundledRelativePath = @"Tools\Audio\ffmpeg\ffmpeg.exe";

    public static async Task<string> RequireAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(invocation.FfmpegPath))
        {
            var explicitPath = ResolvePath(invocation.FfmpegPath);
            await RequireUsableAsync(explicitPath, "命令行传入的 --ffmpeg", cancellationToken);
            return explicitPath;
        }

        var configured = ReadConfiguredFfmpegPath();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var configuredPath = ResolvePath(configured);
            // 和桌面端一样：显式配置过却找不到，就明确报错，不偷偷回落到随包副本。
            await RequireUsableAsync(configuredPath, "整体设置里的 FFmpeg 路径", cancellationToken);
            return configuredPath;
        }

        var tried = new List<string>();
        foreach (var candidate in EnumerateBundledCandidates())
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            var probe = await TryProbeAsync(candidate, cancellationToken);
            if (probe.IsUsable)
            {
                return candidate;
            }

            tried.Add($"{candidate}：{probe.FailureReason}");
        }

        var detail = tried.Count == 0 ? string.Empty : $"\n尝试过但不可用：\n{string.Join("\n", tried)}";
        throw new CliException(
            "ffmpeg_not_found",
            "找不到可用的 ffmpeg。请用 --ffmpeg <ffmpeg.exe> 指定，"
            + "或把 ffmpeg 放在命令行工具/桌面程序旁的 Tools/Audio/ffmpeg/ 下。"
            + detail);
    }

    private static async Task RequireUsableAsync(
        string path,
        string source,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new CliException("ffmpeg_not_found", $"{source}指向的文件不存在：{path}");
        }

        var probe = await TryProbeAsync(path, cancellationToken);
        if (!probe.IsUsable)
        {
            throw new CliException(
                "ffmpeg_not_found",
                $"{source}不可用：{path}\n{probe.FailureReason}");
        }
    }

    private static async Task<FfmpegProbeResult> TryProbeAsync(string path, CancellationToken cancellationToken)
    {
        var locator = new FfmpegLocator(() => null, AppContext.BaseDirectory);
        try
        {
            return await locator.ProbeAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return FfmpegProbeResult.Failure(error.Message);
        }
    }

    private static string? ReadConfiguredFfmpegPath()
    {
        var settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GalExcleTools",
            "settings.json");
        if (!File.Exists(settingsPath))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name, "FFmpegPath", StringComparison.OrdinalIgnoreCase) ||
                    property.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var value = property.Value.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim().Trim('"');
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"读取整体设置里的 ffmpeg 路径失败，改找随包副本：{settingsPath}", error);
        }

        return null;
    }

    private static IEnumerable<string> EnumerateBundledCandidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            foreach (var directory in EnumerateAncestors(start))
            {
                var bundled = Path.Combine(directory, BundledRelativePath);
                if (seen.Add(bundled))
                {
                    yield return bundled;
                }

                var flat = Path.Combine(directory, "ffmpeg.exe");
                if (seen.Add(flat))
                {
                    yield return flat;
                }
            }
        }
    }

    private static IEnumerable<string> EnumerateAncestors(string path)
    {
        string? resolved;
        try
        {
            resolved = Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            resolved = null;
        }

        if (string.IsNullOrEmpty(resolved))
        {
            yield break;
        }

        var current = resolved;
        while (!string.IsNullOrEmpty(current))
        {
            yield return current;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) ||
                string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }

            current = parent;
        }
    }

    private static string ResolvePath(string path)
    {
        var trimmed = path.Trim().Trim('"');
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliException("ffmpeg_not_found", $"ffmpeg 路径无效：{path}\n{error.Message}");
        }
    }
}
