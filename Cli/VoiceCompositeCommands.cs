using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>
/// 界面一键操作的命令行组合。
/// 每个组合只负责按既定顺序调用原子命令；失败或跳过都留在各自步骤里。
/// </summary>
internal static class VoiceCompositeCommands
{
    public static async Task<CliResult> FixAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var scope = CliVoiceSupport.LoadScope(invocation);

        // 格式统一能处理所有受支持音频，但响度规整只处理 wav；
        // 先校验一次，避免已经改了一半才发现 --file 里混入了不能响度规整的格式。
        if (invocation.Files.Count > 0)
        {
            _ = scope.SelectWavFiles(invocation.Files);
        }

        var stepInvocation = invocation.WithApply(invocation.Apply);
        var steps = new List<CompositeStep>
        {
            Step(
                "voice.format.fix",
                await VoiceWriteCommands.FormatFixAsync(stepInvocation, cancellationToken).ConfigureAwait(false)),
            Step(
                "voice.loudness.fix",
                await VoiceDspCommands.LoudnessFixAsync(stepInvocation, cancellationToken).ConfigureAwait(false))
        };

        return BuildResult(scope, invocation.Apply, "检查规范规整", steps);
    }

    public static async Task<CliResult> NormalizeAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        if (invocation.Files.Count > 0)
        {
            throw new CliUsageException(
                "`voice normalize` 按整章执行，不接受 --file；只处理部分文件请用 `voice fix` 或单独调用原子命令。");
        }

        var scope = CliVoiceSupport.LoadScope(invocation);
        var stepInvocation = invocation.WithApply(invocation.Apply);
        var steps = new List<CompositeStep>
        {
            Step(
                "voice.orphan.clean",
                VoiceWriteCommands.OrphanClean(stepInvocation, cancellationToken)),
            Step(
                "voice.format.fix",
                await VoiceWriteCommands.FormatFixAsync(stepInvocation, cancellationToken).ConfigureAwait(false)),
            Step(
                "voice.filename.fix",
                VoiceWriteCommands.FilenameFix(stepInvocation, cancellationToken)),
            Step(
                "voice.original.purge",
                VoiceWriteCommands.OriginalPurge(stepInvocation, cancellationToken)),
            Step(
                "voice.loudness.fix",
                await VoiceDspCommands.LoudnessFixAsync(stepInvocation, cancellationToken).ConfigureAwait(false))
        };

        if (!scope.Project.VoiceSettings.UseUvrDenoise)
        {
            steps.Add(Skipped("voice.denoise", "语音设置未开启 UVR 降噪。"));
        }
        else if (!invocation.Apply)
        {
            steps.Add(Step(
                "voice.denoise",
                await VoiceDspCommands.DenoiseAsync(stepInvocation, cancellationToken).ConfigureAwait(false)));
        }
        else if (CanRunUvr(invocation))
        {
            steps.Add(Step(
                "voice.denoise",
                await VoiceDspCommands.DenoiseAsync(stepInvocation, cancellationToken).ConfigureAwait(false)));
        }
        else
        {
            steps.Add(Skipped(
                "voice.denoise",
                "找不到 UVR 去噪程序或模型，按桌面端行为跳过去噪；可用 --uvr-cli / --uvr-model 指定。"));
        }

        return BuildResult(scope, invocation.Apply, "一键规整", steps);
    }

    private static bool CanRunUvr(CliInvocation invocation)
    {
        if (!string.IsNullOrWhiteSpace(invocation.UvrCli) || !string.IsNullOrWhiteSpace(invocation.UvrModel))
        {
            // 显式给路径就交给原子命令验证；路径不对要明确报错，而不是静默跳过。
            return true;
        }

        return PymssDenoiseService.LocateCli() is not null &&
               PymssDenoiseService.LocateModelDir() is not null;
    }

    private static CompositeStep Step(string name, CliResult result) =>
        new(name, result, Skipped: false, Note: null);

    private static CompositeStep Skipped(string name, string note) =>
        new(name, Result: null, Skipped: true, Note: note);

    private static CliResult BuildResult(
        CliVoiceScope scope,
        bool applied,
        string title,
        IReadOnlyList<CompositeStep> steps)
    {
        var stepData = steps.Select(step =>
        {
            var item = new Dictionary<string, object?>
            {
                ["command"] = step.Name,
                ["ok"] = step.ExitCode == 0,
                ["exitCode"] = step.ExitCode
            };
            if (step.Skipped)
            {
                item["skipped"] = true;
            }

            if (!string.IsNullOrWhiteSpace(step.Note))
            {
                item["note"] = step.Note;
            }

            if (step.Result is not null)
            {
                item["data"] = step.Result.Data;
            }

            return item;
        }).ToList();
        var unresolvedSteps = steps.Count(step => step.ExitCode != 0);

        var data = CliVoiceSupport.BaseData(scope);
        data["applied"] = applied;
        data["steps"] = stepData;
        data["summary"] = new
        {
            Steps = steps.Count,
            UnresolvedSteps = unresolvedSteps
        };

        var text = new StringBuilder();
        text.AppendLine($"{title}：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(applied ? "模式：应用" : "模式：预览（不改音频；加 --apply 才处理）");
        text.AppendLine();
        foreach (var step in steps)
        {
            if (step.Skipped)
            {
                text.AppendLine($"[SKIP] {step.Name}：{step.Note}");
                text.AppendLine();
                continue;
            }

            text.AppendLine(step.Result!.Text.TrimEnd());
            text.AppendLine();
        }

        text.AppendLine($"共 {steps.Count} 步；仍有 {unresolvedSteps} 步待处理或失败。");

        return new CliResult
        {
            ExitCode = unresolvedSteps == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    private sealed record CompositeStep(string Name, CliResult? Result, bool Skipped, string? Note)
    {
        public int ExitCode => Result?.ExitCode ?? 0;
    }
}
