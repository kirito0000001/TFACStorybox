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

internal static class VoiceCommands
{
    private static VoiceLoudnessPreset Preset => CliVoiceSupport.Preset;

    public static async Task<CliResult> ExecuteAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        if (invocation.Command.Count == 0 || invocation.Command[0] != "voice")
        {
            throw new CliUsageException("不认识的命令。用 `galex --help` 查看可用命令。");
        }

        var subcommand = string.Join(" ", invocation.Command.Skip(1));
        if (subcommand.Length == 0)
        {
            throw new CliUsageException("缺少语音子命令。用 `galex voice --help` 查看可用命令。");
        }

        if (subcommand == "script" || subcommand.StartsWith("script ", StringComparison.Ordinal))
        {
            return CliVoiceScriptCommands.Execute(invocation);
        }

        switch (subcommand)
        {
            case "info":
                return Info(invocation);
            case "list":
                return List(invocation);
            case "format check":
                return FormatCheck(invocation);
            case "format fix":
                return await VoiceWriteCommands.FormatFixAsync(invocation, cancellationToken);
            case "loudness check":
                return await LoudnessCheckAsync(invocation, cancellationToken);
            case "loudness fix":
                return await VoiceDspCommands.LoudnessFixAsync(invocation, cancellationToken);
            case "check":
                return await CheckAsync(invocation, cancellationToken);
            case "fix":
                return await VoiceCompositeCommands.FixAsync(invocation, cancellationToken);
            case "normalize":
                return await VoiceCompositeCommands.NormalizeAsync(invocation, cancellationToken);
            case "filename check":
                return VoiceWriteCommands.FilenameCheck(invocation);
            case "filename fix":
                return VoiceWriteCommands.FilenameFix(invocation, cancellationToken);
            case "orphan list":
                return VoiceWriteCommands.OrphanList(invocation);
            case "orphan clean":
                return VoiceWriteCommands.OrphanClean(invocation, cancellationToken);
            case "lock list":
                return VoiceWriteCommands.LockList(invocation);
            case "lock set":
                return VoiceWriteCommands.LockSetOrClear(
                    invocation,
                    locked: true,
                    cancellationToken: cancellationToken);
            case "lock clear":
                return VoiceWriteCommands.LockSetOrClear(
                    invocation,
                    locked: false,
                    cancellationToken: cancellationToken);
            case "original list":
                return VoiceWriteCommands.OriginalList(invocation);
            case "original restore":
                return VoiceWriteCommands.OriginalRestore(invocation, cancellationToken);
            case "original purge":
                return VoiceWriteCommands.OriginalPurge(invocation, cancellationToken);
            case "denoise":
                return await VoiceDspCommands.DenoiseAsync(invocation, cancellationToken);
            default:
                throw new CliUsageException($"不认识的语音命令：{subcommand}。用 `galex voice --help` 查看可用命令。");
        }
    }

    private static CliResult Info(CliInvocation invocation)
    {
        RejectApply(invocation, "voice info");
        var project = CliProject.Load(invocation.RequireProject());
        var activeLanguage = project.VoiceSettings.GetActiveLanguage();
        var chapters = project.Chapters
            .Select(chapter => new { chapter.Code, chapter.Name })
            .ToList();

        var data = new Dictionary<string, object?>
        {
            ["project"] = project.RootPath,
            ["projectName"] = project.Info.Name,
            ["projectCode"] = project.Info.Code,
            ["projectFolder"] = project.Info.FolderName,
            ["languages"] = project.VoiceSettings.Languages,
            ["activeLanguage"] = activeLanguage,
            ["uvrDenoiseEnabled"] = project.VoiceSettings.UseUvrDenoise,
            ["voiceMap"] = CliVoiceMapStore.DisplayPath,
            ["chapters"] = chapters
        };

        var text = new StringBuilder();
        text.AppendLine($"项目：{project.Info.Name}（{project.Info.Code}）");
        text.AppendLine($"路径：{project.RootPath}");
        text.AppendLine(
            $"章节：{(project.Chapters.Count == 0 ? "（无）" : string.Join("；", project.Chapters.Select(chapter => chapter.DisplayName)))}");
        text.AppendLine($"语种：{string.Join("、", project.VoiceSettings.Languages)}（当前：{activeLanguage}）");
        text.AppendLine($"UVR 降噪：{(project.VoiceSettings.UseUvrDenoise ? "开" : "关")}");
        text.AppendLine($"语音映射：{CliVoiceMapStore.DisplayPath}");
        text.Append("提示：所有语音命令的 --chapter 与 --language 都必须明确指定。");

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static CliResult List(CliInvocation invocation)
    {
        RejectApply(invocation, "voice list");
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var map = scope.Project.VoiceMapStore.Load();
        var languageEntries = map.EnumerateEntries()
            .Where(entry => string.Equals(entry.Language, scope.Language, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in languageEntries)
        {
            referencedNames.Add(Path.GetFileName(entry.Path));
            try
            {
                referencedPaths.Add(Path.GetFullPath(entry.Path));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                ToolboxLog.Warn($"语音映射里有无效路径：{entry.Path}", error);
            }
        }

        var missingMappings = languageEntries
            .Where(entry => !File.Exists(entry.Path))
            .Select(entry => new
            {
                RowId = entry.RowId,
                File = Path.GetFileName(entry.Path),
                entry.Path
            })
            .ToList();

        var items = new List<CliItemReport>();
        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            var fullPath = Path.GetFullPath(file);
            var mappedRows = languageEntries
                .Where(entry =>
                    string.Equals(entry.Path, fullPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(entry.Path), fileName, StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.RowId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(rowId => rowId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var isOrphan = !referencedNames.Contains(fileName) && !referencedPaths.Contains(fullPath);

            items.Add(new CliItemReport
            {
                File = fileName,
                Path = fullPath,
                Status = "ok",
                Locked = scope.Project.IsLocked(fullPath),
                Format = CliReports.Format(fullPath),
                Mapping = new CliMappingReport
                {
                    MappedRows = mappedRows,
                    IsOrphan = isOrphan
                }
            });
        }

        var summary = new
        {
            Total = items.Count,
            WavCount = items.Count(item => item.Format?.ExtensionIsWav == true),
            NonWavCount = items.Count(item => item.Format?.ExtensionIsWav == false),
            Locked = items.Count(item => item.Locked == true),
            Orphans = items.Count(item => item.Mapping?.IsOrphan == true),
            FormatIssues = items.Count(item =>
                item.Format is { ExtensionIsWav: true, Canonical: false } ||
                item.Format is { ExtensionIsWav: false }),
            MissingMappings = missingMappings.Count
        };

        var data = CliVoiceSupport.BaseData(scope);
        data["items"] = items;
        data["missingMappings"] = missingMappings;
        data["summary"] = summary;
        data["scope"] = "top-level audio files";

        var text = new StringBuilder();
        text.AppendLine($"语音文件：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine($"目录：{scope.FolderPath}");
        if (items.Count == 0)
        {
            text.AppendLine("没有找到语音文件。");
        }

        foreach (var item in items)
        {
            var tags = new List<string>();
            if (item.Locked == true)
            {
                tags.Add("已锁定");
            }

            if (item.Mapping?.IsOrphan == true)
            {
                tags.Add("未映射");
            }

            tags.Add(item.Format?.ExtensionIsWav == false
                ? "非 WAV"
                : item.Format?.Canonical == false
                    ? "需统一格式"
                    : "格式合规");
            tags.Add($"映射 {item.Mapping?.MappedRows.Count ?? 0} 行");
            text.AppendLine($"{Marker(item)} {item.File}  {string.Join("；", tags)}");
        }

        if (missingMappings.Count > 0)
        {
            text.AppendLine($"映射指向不存在的文件（{missingMappings.Count} 条）：");
            foreach (var mapping in missingMappings)
            {
                text.AppendLine($"  {mapping.RowId} → {mapping.File}");
            }
        }

        text.AppendLine(
            $"合计 {summary.Total} 个音频：非 WAV {summary.NonWavCount}，锁定 {summary.Locked}，"
            + $"未映射 {summary.Orphans}，格式问题 {summary.FormatIssues}，断链映射 {summary.MissingMappings}。");

        return new CliResult
        {
            ExitCode = 0,
            Text = text.ToString(),
            Data = data
        };
    }

    private static CliResult FormatCheck(CliInvocation invocation)
    {
        RejectApply(invocation, "voice format check");
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        var items = files.Select(file => BuildFormatItem(scope.Project, file)).ToList();
        var summary = new
        {
            Total = items.Count,
            Ok = items.Count(item => item.Status == "ok"),
            NeedsFix = items.Count(item => item.Status != "ok"),
            FormatIssues = items.Count(item => item.Reasons?.Any(IsFormatReason) == true),
            Fixable = items.Count(item => item.Fixable == true),
            Locked = items.Count(item => item.Locked == true)
        };

        var data = CliVoiceSupport.BaseData(scope);
        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"格式检查：{scope.Chapter.Code} / {scope.Language}");
        foreach (var item in items)
        {
            text.AppendLine(FormatItemLine(item));
        }

        if (items.Count == 0)
        {
            text.AppendLine("没有找到语音文件。");
        }

        text.AppendLine(
            $"合计 {summary.Total} 条：达标 {summary.Ok}，需处理 {summary.NeedsFix}"
            + $"（其中可自动处理 {summary.Fixable}，锁定 {summary.Locked}）。");

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    private static async Task<CliResult> LoudnessCheckAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        RejectApply(invocation, "voice loudness check");
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        Dictionary<string, object?> data = CliVoiceSupport.BaseData(scope);
        data["preset"] = CliVoiceSupport.PresetData();
        data["items"] = new List<CliItemReport>();
        data["summary"] = new
        {
            Total = 0,
            Ok = 0,
            NeedsFix = 0,
            Fixable = 0,
            Locked = 0,
            Unmeasurable = 0
        };

        if (files.Count == 0)
        {
            return new CliResult
            {
                ExitCode = 0,
                Text = $"响度检查：{scope.Chapter.Code} / {scope.Language}\n没有找到语音文件。",
                Data = data
            };
        }

        var ffmpegPath = await CliFfmpegResolver.RequireAsync(invocation, cancellationToken);
        var processor = new VoiceBatchProcessor();
        var report = await processor.MeasureAsync(
            ffmpegPath,
            files,
            Preset,
            progress: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        CliVoiceCache.UpdateLoudness(scope.Project, scope.Chapter.Code, scope.Language, Preset, report.Items);

        var items = new List<CliItemReport>(files.Count);
        for (var index = 0; index < files.Count; index++)
        {
            items.Add(BuildLoudnessItem(scope.Project, files[index], report.Items[index], Preset));
        }

        var summary = new
        {
            Total = items.Count,
            Ok = items.Count(item => item.Status == "ok"),
            NeedsFix = items.Count(item => item.Status != "ok"),
            Fixable = items.Count(item => item.Fixable == true),
            Locked = items.Count(item => item.Locked == true),
            Unmeasurable = items.Count(item => item.Reasons?.Contains("unmeasurable") == true)
        };

        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"响度检查：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(Preset.Summary);
        foreach (var item in items)
        {
            text.AppendLine(LoudnessItemLine(item));
        }

        text.AppendLine(
            $"合计 {summary.Total} 条：达标 {summary.Ok}，需处理 {summary.NeedsFix}"
            + $"（测不出 {summary.Unmeasurable}，可自动处理 {summary.Fixable}，锁定 {summary.Locked}）。");

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    private static async Task<CliResult> CheckAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        RejectApply(invocation, "voice check");
        var scope = CliVoiceSupport.LoadScope(invocation);
        var files = scope.SelectFiles(invocation.Files);
        Dictionary<string, object?> data = CliVoiceSupport.BaseData(scope);
        data["preset"] = CliVoiceSupport.PresetData();
        data["items"] = new List<CliItemReport>();
        data["summary"] = new
        {
            Total = 0,
            Ok = 0,
            NeedsFix = 0,
            Fixable = 0,
            Locked = 0,
            FormatIssues = 0,
            LoudnessIssues = 0,
            Unmeasurable = 0
        };

        if (files.Count == 0)
        {
            return new CliResult
            {
                ExitCode = 0,
                Text = $"检查规范：{scope.Chapter.Code} / {scope.Language}\n没有找到语音文件。",
                Data = data
            };
        }

        var ffmpegPath = await CliFfmpegResolver.RequireAsync(invocation, cancellationToken);
        var processor = new VoiceBatchProcessor();
        var report = await processor.MeasureAsync(
            ffmpegPath,
            files,
            Preset,
            progress: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        CliVoiceCache.UpdateLoudness(scope.Project, scope.Chapter.Code, scope.Language, Preset, report.Items);

        var items = new List<CliItemReport>(files.Count);
        for (var index = 0; index < files.Count; index++)
        {
            items.Add(BuildCombinedItem(scope.Project, files[index], report.Items[index], Preset));
        }

        var summary = new
        {
            Total = items.Count,
            Ok = items.Count(item => item.Status == "ok"),
            NeedsFix = items.Count(item => item.Status != "ok"),
            Fixable = items.Count(item => item.Fixable == true),
            Locked = items.Count(item => item.Locked == true),
            FormatIssues = items.Count(item => item.Reasons?.Any(IsFormatReason) == true),
            LoudnessIssues = items.Count(item => item.Reasons?.Any(IsLoudnessReason) == true),
            Unmeasurable = items.Count(item => item.Reasons?.Contains("unmeasurable") == true)
        };

        data["items"] = items;
        data["summary"] = summary;

        var text = new StringBuilder();
        text.AppendLine($"检查规范：{scope.Chapter.Code} / {scope.Language}");
        text.AppendLine(Preset.Summary);
        foreach (var item in items)
        {
            text.AppendLine(CombinedItemLine(item));
        }

        text.AppendLine(
            $"合计 {summary.Total} 条：达标 {summary.Ok}，需处理 {summary.NeedsFix}"
            + $"（格式问题 {summary.FormatIssues}，响度/峰值问题 {summary.LoudnessIssues}，"
            + $"测不出 {summary.Unmeasurable}，可自动处理 {summary.Fixable}，锁定 {summary.Locked}）。");

        return new CliResult
        {
            ExitCode = summary.NeedsFix == 0 ? 0 : 1,
            Text = text.ToString(),
            Data = data
        };
    }

    private static CliItemReport BuildFormatItem(CliProject project, string file)
    {
        var format = CliReports.Format(file);
        var reasons = new List<string>();
        if (!format.ExtensionIsWav)
        {
            reasons.Add("not_wav");
        }
        else if (!format.Canonical)
        {
            reasons.Add("format");
        }

        var needsFix = reasons.Count > 0;
        var locked = project.IsLocked(file);
        return new CliItemReport
        {
            File = Path.GetFileName(file),
            Path = file,
            Status = needsFix ? "needs_fix" : "ok",
            Locked = locked,
            Fixable = needsFix ? !locked && format.ExtensionIsWav && !format.Canonical : null,
            Reasons = needsFix ? reasons : null,
            Format = format
        };
    }

    private static CliItemReport BuildLoudnessItem(
        CliProject project,
        string file,
        VoiceComplianceItem compliance,
        VoiceLoudnessPreset preset)
    {
        var reasons = LoudnessReasons(compliance);
        var locked = project.IsLocked(file);
        var extensionIsWav = string.Equals(Path.GetExtension(file), ".wav", StringComparison.OrdinalIgnoreCase);
        var needsFix = reasons.Count > 0;
        return new CliItemReport
        {
            File = Path.GetFileName(file),
            Path = file,
            Status = needsFix ? "needs_fix" : "ok",
            Locked = locked,
            Fixable = needsFix
                ? !locked && extensionIsWav && compliance.Measurement.IsUsable && compliance.NeedsFix
                : null,
            Reasons = needsFix ? reasons : null,
            Loudness = CliReports.Loudness(compliance, preset)
        };
    }

    private static CliItemReport BuildCombinedItem(
        CliProject project,
        string file,
        VoiceComplianceItem compliance,
        VoiceLoudnessPreset preset)
    {
        var format = CliReports.Format(file);
        var reasons = new List<string>();
        if (!format.ExtensionIsWav)
        {
            reasons.Add("not_wav");
        }
        else if (!format.Canonical)
        {
            reasons.Add("format");
        }

        var loudnessReasons = LoudnessReasons(compliance);
        reasons.AddRange(loudnessReasons);

        var formatNeedsFix = !format.ExtensionIsWav || !format.Canonical;
        var loudnessNeedsFix = compliance.Measurement.IsUsable && compliance.NeedsFix;
        var locked = project.IsLocked(file);
        var needsFix = reasons.Count > 0;
        return new CliItemReport
        {
            File = Path.GetFileName(file),
            Path = file,
            Status = needsFix ? "needs_fix" : "ok",
            Locked = locked,
            Fixable = needsFix
                ? !locked && format.ExtensionIsWav && (formatNeedsFix || loudnessNeedsFix)
                : null,
            Reasons = needsFix ? reasons : null,
            Format = format,
            Loudness = CliReports.Loudness(compliance, preset)
        };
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

    private static bool IsFormatReason(string reason) => reason is "not_wav" or "format";

    private static bool IsLoudnessReason(string reason) => reason is "loudness" or "peak" or "unmeasurable";

    private static void RejectApply(CliInvocation invocation, string commandName)
    {
        if (invocation.Apply)
        {
            throw new CliUsageException($"`{commandName}` 是只读命令，不能加 --apply。");
        }
    }

    private static string Marker(CliItemReport item)
    {
        if (item.Status == "ok")
        {
            return "[OK]";
        }

        return item.Locked == true ? "[LOCK]" : "[FIX]";
    }

    private static string FormatItemLine(CliItemReport item)
    {
        var locked = item.Locked == true ? "；已锁定" : string.Empty;
        if (item.Format?.ExtensionIsWav == false)
        {
            return $"{Marker(item)} {item.File}  非 WAV 文件（不能自动规整）{locked}";
        }

        return item.Format?.Canonical == true
            ? $"{Marker(item)} {item.File}  格式合规{locked}"
            : $"{Marker(item)} {item.File}  需统一为 {item.Format?.Expected ?? "WAV / 48000 Hz / 16-bit PCM"}{locked}";
    }

    private static string LoudnessItemLine(CliItemReport item)
    {
        var loudness = item.Loudness
            ?? throw new InvalidOperationException("响度检查条目缺少测量结果。");
        var locked = item.Locked == true ? "；已锁定" : string.Empty;
        if (!loudness.Usable)
        {
            return $"{Marker(item)} {item.File}  测不出{locked}";
        }

        var metrics = FormatMetrics(loudness);
        var reasons = item.Reasons is { Count: > 0 }
            ? $"（{string.Join("、", item.Reasons.Select(ReasonText))}）"
            : string.Empty;
        return $"{Marker(item)} {item.File}  {metrics}  {loudness.VerdictText}{reasons}{locked}";
    }

    private static string CombinedItemLine(CliItemReport item)
    {
        var loudness = item.Loudness
            ?? throw new InvalidOperationException("检查条目缺少测量结果。");
        var formatText = item.Format?.ExtensionIsWav == false
            ? "格式：非 WAV"
            : item.Format?.Canonical == true
                ? "格式：合规"
                : "格式：需统一";
        var loudnessText = loudness.Usable
            ? $"响度：{FormatMetrics(loudness)}（{loudness.VerdictText}）"
            : "响度：测不出";
        var locked = item.Locked == true ? "；已锁定" : string.Empty;
        return $"{Marker(item)} {item.File}  {formatText}；{loudnessText}{locked}";
    }

    private static string FormatMetrics(CliLoudnessReport loudness)
    {
        return $"{FormatNumber(loudness.Lufs)} LUFS / {FormatNumber(loudness.TruePeakDb)} dBTP"
            + $" / LRA {FormatNumber(loudness.LoudnessRangeLu)} LU"
            + (loudness.DurationSeconds is { } duration ? $" / {duration:0.00}s" : string.Empty);
    }

    private static string FormatNumber(double? value) =>
        value is { } number ? number.ToString("0.0", CultureInfo.InvariantCulture) : "—";

    private static string ReasonText(string reason) =>
        reason switch
        {
            "not_wav" => "非 WAV",
            "format" => "格式",
            "loudness" => "响度超差",
            "peak" => "峰值超标",
            "unmeasurable" => "测不出",
            _ => reason
        };
}
