using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>
/// 语音 DSP 原子命令：测量并规整响度、调用 Pymss UVR 去噪。
/// 去噪和响度规整前都会补原始版；锁定文件不碰。
/// </summary>
internal static class VoiceDspCommands
{
    private static VoiceLoudnessPreset Preset => CliVoiceSupport.Preset;

    public static async Task<CliResult> LoudnessFixAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectWavFiles(invocation.Files);
        var items = new List<CliItemReport>();
        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["preset"] = CliVoiceSupport.PresetData();
        data["items"] = items;

        if (files.Count == 0)
        {
            var emptySummary = VoiceWriteCommands.Summarize(items);
            data["summary"] = emptySummary;
            return new CliResult
            {
                ExitCode = 0,
                Text = $"规整响度：{scope.Chapter.Code} / {scope.Language}\n没有找到 wav 语音文件。",
                Data = data
            };
        }

        var ffmpegPath = await CliFfmpegResolver.RequireAsync(invocation, cancellationToken).ConfigureAwait(false);
        var processor = new VoiceBatchProcessor();
        var report = await processor.MeasureAsync(
            ffmpegPath,
            files,
            Preset,
            progress: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var itemByPath = new Dictionary<string, CliItemReport>(StringComparer.OrdinalIgnoreCase);
        var complianceByPath = new Dictionary<string, VoiceComplianceItem>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(string File, CliItemReport Item)>();
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            var compliance = report.Items[index];
            var fullPath = Path.GetFullPath(file);
            var locked = scope.Project.IsLocked(file);
            var reasons = LoudnessReasons(compliance);
            var item = new CliItemReport
            {
                File = Path.GetFileName(file),
                Path = fullPath,
                Locked = locked,
                Loudness = CliReports.Loudness(compliance, Preset)
            };

            if (!compliance.Measurement.IsUsable)
            {
                item.Status = "skipped";
                if (locked)
                {
                    reasons.Add("locked");
                }

                item.Reasons = reasons;
                item.Fixable = false;
            }
            else if (!compliance.NeedsFix)
            {
                item.Status = "ok";
                item.Reasons = reasons.Count == 0 ? null : reasons;
            }
            else if (locked)
            {
                reasons.Add("locked");
                item.Status = "skipped";
                item.Reasons = reasons;
                item.Fixable = false;
            }
            else if (!invocation.Apply)
            {
                item.Status = "planned";
                item.Reasons = reasons;
                item.Fixable = true;
            }
            else
            {
                item.Status = "needs_fix";
                item.Reasons = reasons;
                item.Fixable = true;
                candidates.Add((file, item));
            }

            items.Add(item);
            itemByPath[fullPath] = item;
            complianceByPath[fullPath] = compliance;
        }

        var createdOriginals = 0;
        if (invocation.Apply && candidates.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            createdOriginals = EnsureOriginals(scope, candidates.Select(candidate => candidate.File).ToList());
            cancellationToken.ThrowIfCancellationRequested();

            var targets = candidates.Select(candidate => candidate.File).ToList();
            VoiceNormalizeResult normalizeResult;
            try
            {
                normalizeResult = await processor.NormalizeAsync(
                    ffmpegPath,
                    targets,
                    Preset,
                    progress: null,
                    cancellationToken: cancellationToken,
                    compressFirstFiles: null).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                throw new CliException("loudness_normalize_failed", $"响度规整失败：{error.Message}");
            }

            foreach (var outcome in normalizeResult.Outcomes)
            {
                var fullPath = Path.GetFullPath(outcome.SourcePath);
                if (!itemByPath.TryGetValue(fullPath, out var item))
                {
                    continue;
                }

                if (!outcome.Succeeded)
                {
                    item.Status = "failed";
                    item.Fixable = false;
                    item.Error = string.IsNullOrWhiteSpace(outcome.FailureReason)
                        ? "规整失败"
                        : outcome.FailureReason;
                    continue;
                }

                var after = EvaluateSingle(fullPath, outcome.After);
                complianceByPath[fullPath] = after;
                item.Loudness = CliReports.Loudness(after, Preset);
                item.Fixable = false;
                if (!after.Measurement.IsUsable)
                {
                    item.Status = "failed";
                    item.Error = "规整后测不出响度";
                    item.Reasons = LoudnessReasons(after);
                }
                else if (after.NeedsFix)
                {
                    item.Status = "failed";
                    item.Error = "已写入文件，但规整后仍未达标（可能受峰值上限限制）";
                    item.Reasons = LoudnessReasons(after);
                }
                else
                {
                    item.Status = "applied";
                    item.Reasons = LoudnessReasons(after);
                }
            }
        }

        UpdateLoudnessCache(scope, complianceByPath.Values.ToList());

        var summary = VoiceWriteCommands.Summarize(items);
        data["summary"] = summary;
        if (invocation.Apply)
        {
            data["createdOriginals"] = createdOriginals;
        }

        var text = new StringBuilder();
        text.AppendLine($"规整响度：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才写入）");
        text.AppendLine(Preset.Summary);
        foreach (var item in items)
        {
            text.AppendLine(LoudnessFixItemLine(item));
        }

        VoiceWriteCommands.AppendMutationSummary(text, summary);
        if (createdOriginals > 0)
        {
            text.AppendLine($"为 {createdOriginals} 条语音补存了原始版。");
        }

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    public static async Task<CliResult> DenoiseAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectWavFiles(invocation.Files);
        var denoiseCache = new VoiceDenoiseCacheService();
        var items = new List<CliItemReport>();
        var candidates = new List<(string File, CliItemReport Item)>();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = Path.GetFullPath(file);
            var locked = scope.Project.IsLocked(file);
            var alreadyDenoised = denoiseCache.IsDenoised(
                scope.Project.Info,
                scope.Chapter.Code,
                scope.Language,
                fullPath);
            var item = new CliItemReport
            {
                File = Path.GetFileName(file),
                Path = fullPath,
                Locked = locked
            };

            if (alreadyDenoised)
            {
                item.Status = "ok";
                item.Detail = "已去噪";
            }
            else if (locked)
            {
                item.Status = "skipped";
                item.Reasons = new List<string> { "denoise", "locked" };
                item.Fixable = false;
            }
            else if (!invocation.Apply)
            {
                item.Status = "planned";
                item.Reasons = new List<string> { "denoise" };
                item.Fixable = true;
            }
            else
            {
                item.Status = "needs_fix";
                item.Reasons = new List<string> { "denoise" };
                item.Fixable = true;
                candidates.Add((file, item));
            }

            items.Add(item);
        }

        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = invocation.Apply;
        data["items"] = items;
        var createdOriginals = 0;

        if (invocation.Apply && candidates.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (cliPath, modelDir) = ResolveUvrTools(invocation);
            var ffmpegPath = await CliFfmpegResolver.RequireAsync(invocation, cancellationToken).ConfigureAwait(false);
            createdOriginals = EnsureOriginals(scope, candidates.Select(candidate => candidate.File).ToList());
            var workDir = Path.Combine(
                Path.GetTempPath(),
                "GalExcleTools.Cli",
                "VoiceDenoise",
                Guid.NewGuid().ToString("N"));

            var processor = new VoiceBatchProcessor();
            var inputPaths = candidates.Select(candidate => candidate.File).ToList();
            PymssDenoiseService.DenoiseBatchResult batch;
            try
            {
                Directory.CreateDirectory(workDir);
                var service = new PymssDenoiseService();
                batch = await service.DenoiseBatchAsync(
                    cliPath,
                    modelDir,
                    ffmpegPath,
                    inputPaths,
                    workDir,
                    onProgress: null,
                    onPhase: null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                throw new CliException("uvr_failed", $"UVR 去噪失败：{error.Message}");
            }
            finally
            {
                DeleteDirectoryQuietly(workDir);
            }

            var itemByPath = items.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
            var denoisedPaths = new List<string>();
            foreach (var file in batch.Succeeded)
            {
                var fullPath = Path.GetFullPath(file);
                if (itemByPath.TryGetValue(fullPath, out var item))
                {
                    item.Status = "applied";
                    item.Fixable = false;
                    item.Detail = "已去噪";
                }

                denoisedPaths.Add(fullPath);
                denoiseCache.MarkDenoised(scope.Project.Info, scope.Chapter.Code, scope.Language, fullPath);
            }

            foreach (var (file, reason) in batch.Failed)
            {
                var fullPath = Path.GetFullPath(file);
                if (!itemByPath.TryGetValue(fullPath, out var item))
                {
                    continue;
                }

                item.Status = "failed";
                item.Fixable = false;
                item.Error = string.IsNullOrWhiteSpace(reason) ? "去噪失败" : reason;
            }

            if (denoisedPaths.Count > 0)
            {
                var report = await processor.MeasureAsync(
                    ffmpegPath,
                    denoisedPaths,
                    Preset,
                    progress: null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                UpdateLoudnessCache(scope, report.Items);
                foreach (var compliance in report.Items)
                {
                    var fullPath = Path.GetFullPath(compliance.SourcePath);
                    if (itemByPath.TryGetValue(fullPath, out var item))
                    {
                        item.Loudness = CliReports.Loudness(compliance, Preset);
                    }
                }
            }
        }

        var summary = VoiceWriteCommands.Summarize(items);
        data["summary"] = summary;
        if (invocation.Apply)
        {
            data["createdOriginals"] = createdOriginals;
        }

        var text = new StringBuilder();
        text.AppendLine($"UVR 去噪：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(invocation.Apply ? "模式：应用" : "模式：预览（加 --apply 才写入）");
        if (items.Count == 0)
        {
            text.AppendLine("没有找到 wav 语音文件。");
        }

        foreach (var item in items)
        {
            text.AppendLine(DenoiseItemLine(item));
        }

        VoiceWriteCommands.AppendMutationSummary(text, summary);
        if (createdOriginals > 0)
        {
            text.AppendLine($"为 {createdOriginals} 条语音补存了原始版。");
        }

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    private static int EnsureOriginals(CliVoiceScope scope, IReadOnlyList<string> targets)
    {
        var archive = new VoiceOriginalArchiveService();
        try
        {
            return archive.EnsureOriginals(
                scope.Project.Info,
                scope.Chapter.Code,
                scope.Language,
                targets);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new CliException(
                "original_backup_failed",
                $"建立语音原始版失败，未修改音频：{error.Message}");
        }
    }

    private static void UpdateLoudnessCache(
        CliVoiceScope scope,
        IReadOnlyList<VoiceComplianceItem> measured)
    {
        try
        {
            CliVoiceCache.UpdateLoudness(
                scope.Project,
                scope.Chapter.Code,
                scope.Language,
                Preset,
                measured);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ToolboxLog.Warn("更新响度缓存失败（不影响已完成的音频处理）。", error);
        }
    }

    private static VoiceComplianceItem EvaluateSingle(string path, VoiceLoudnessMeasurement? measurement)
    {
        var measured = new List<(string SourcePath, VoiceLoudnessMeasurement? Measurement)>
        {
            (path, measurement)
        };
        return VoiceLoudnessCompliance.Evaluate(Preset, measured).Items[0];
    }

    private static List<string> LoudnessReasons(VoiceComplianceItem compliance)
    {
        var reasons = new List<string>();
        if (!compliance.Measurement.IsUsable)
        {
            reasons.Add("unmeasurable");
            return reasons;
        }

        if (compliance.LoudnessVerdict == VoiceLoudnessVerdict.Off)
        {
            reasons.Add("loudness");
        }

        if (compliance.PeakVerdict == VoicePeakVerdict.Over)
        {
            reasons.Add("peak");
        }

        return reasons;
    }

    private static (string CliPath, string ModelDir) ResolveUvrTools(CliInvocation invocation)
    {
        var cliPath = string.IsNullOrWhiteSpace(invocation.UvrCli)
            ? PymssDenoiseService.LocateCli()
            : ResolveExplicitPath(invocation.UvrCli, "UVR CLI");
        var modelDir = string.IsNullOrWhiteSpace(invocation.UvrModel)
            ? PymssDenoiseService.LocateModelDir()
            : ResolveExplicitPath(invocation.UvrModel, "UVR 模型目录");

        if (string.IsNullOrWhiteSpace(cliPath) || !File.Exists(cliPath))
        {
            throw new CliException(
                "uvr_not_found",
                "找不到 UVR 去噪程序。请用 --uvr-cli <pymss.exe> 指定，或确认 Pymss Studio 路径。");
        }

        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
        {
            throw new CliException(
                "uvr_not_found",
                "找不到 UVR 模型目录。请用 --uvr-model <UVR-DeNoise 所在目录> 指定，或确认 Pymss Studio 路径。");
        }

        return (cliPath, modelDir);
    }

    private static string ResolveExplicitPath(string path, string label)
    {
        try
        {
            return Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliException("uvr_not_found", $"{label} 路径无效：{path}\n{error.Message}");
        }
    }

    private static void DeleteDirectoryQuietly(string path)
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
            ToolboxLog.Warn($"清理去噪临时目录失败：{path}", error);
        }
    }

    private static string LoudnessFixItemLine(CliItemReport item)
    {
        var detail = item.Status switch
        {
            "ok" => "达标",
            "planned" or "needs_fix" => "待规整",
            "applied" => "已规整",
            "skipped" => item.Reasons?.Contains("locked") == true ? "已锁定" : "无法测量",
            "failed" => $"失败：{item.Error}",
            _ => item.Status
        };
        return $"{VoiceWriteCommands.Marker(item)} {item.File}  {detail}  {FormatMetrics(item.Loudness)}";
    }

    private static string DenoiseItemLine(CliItemReport item)
    {
        var detail = item.Status switch
        {
            "ok" => string.IsNullOrWhiteSpace(item.Detail) ? "无需去噪" : item.Detail!,
            "planned" => "待去噪",
            "applied" => "已去噪",
            "skipped" => item.Reasons?.Contains("locked") == true ? "已锁定" : "跳过",
            "failed" => $"失败：{item.Error}",
            _ => item.Status
        };
        return $"{VoiceWriteCommands.Marker(item)} {item.File}  {detail}";
    }

    private static string FormatMetrics(CliLoudnessReport? loudness)
    {
        if (loudness is null || !loudness.Usable)
        {
            return "测不出";
        }

        var text = $"{FormatNumber(loudness.Lufs)} LUFS / {FormatNumber(loudness.TruePeakDb)} dBTP";
        if (loudness.LoudnessRangeLu is not null)
        {
            text += $" / LRA {FormatNumber(loudness.LoudnessRangeLu)} LU";
        }

        return text;
    }

    private static string FormatNumber(double? value) =>
        value is { } number ? number.ToString("0.0", CultureInfo.InvariantCulture) : "—";
}
