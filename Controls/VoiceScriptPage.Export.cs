using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;

namespace GalExcleTools.Controls;

public sealed partial class VoiceScriptPage
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private async void ExportRoleCsv_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var role = GetSelectedRoleOption();
        if (role is null)
        {
            ShowExportNote(TipToastSeverity.Warning, "请先选择角色", "在角色台本视图里选择一个角色，再导出他的台词表。");
            return;
        }

        var scope = GetRoleLines(role);
        if (scope.Count == 0)
        {
            ShowExportNote(TipToastSeverity.Warning, "没有可导出的台词", "当前角色在当前范围内没有纳入台本的台词。");
            return;
        }

        var missingTranslations = scope.Count(line => line.IsTranslationMissing);
        if (missingTranslations > 0)
        {
            ShowExportNote(
                TipToastSeverity.Warning,
                "还有缺译文的台词",
                $"当前语种有 {missingTranslations} 句没有译文，不能按该语种导出角色台词表。");
            return;
        }

        var path = await PickExportPathAsync(
            BuildExportStem("角色台词表", role),
            ".csv",
            "CSV 表格");
        if (path is null)
        {
            return;
        }

        try
        {
            var csv = BuildRoleCsv(scope);
            await File.WriteAllTextAsync(path, csv, Utf8WithBom);
            ShowExportNote(
                TipToastSeverity.Success,
                "已导出角色台词表",
                $"{scope.Count} 句 → {Path.GetFileName(path)}");
            ToolboxLog.Info($"[配音台本] 导出角色台词表：{_language} / {role.Label} / {scope.Count} 句 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出角色台词表失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async void ExportTotalCsv_Click(object sender, RoutedEventArgs e)
    {
        await ExportTableCsvAsync(
            BuildExportStem("全员总表"),
            "全员总表",
            BuildTotalCsv);
    }

    private async void ExportCheckCsv_Click(object sender, RoutedEventArgs e)
    {
        await ExportTableCsvAsync(
            BuildExportStem("核对档案"),
            "核对档案",
            BuildCheckCsv);
    }

    private async Task ExportTableCsvAsync(
        string suggestedFileName,
        string title,
        Func<IReadOnlyList<ScriptLine>, string> buildCsv)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var scope = GetChapterLines();
        if (scope.Count == 0)
        {
            ShowExportNote(TipToastSeverity.Warning, "没有可导出的台词", "当前范围内没有台词。");
            return;
        }

        var path = await PickExportPathAsync(suggestedFileName, ".csv", "CSV 表格");
        if (path is null)
        {
            return;
        }

        try
        {
            var csv = buildCsv(scope);
            await File.WriteAllTextAsync(path, csv, Utf8WithBom);
            ShowExportNote(
                TipToastSeverity.Success,
                $"已导出{title}",
                $"{scope.Count} 行 → {Path.GetFileName(path)}");
            ToolboxLog.Info($"[配音台本] 导出{title}：{_language} / {scope.Count} 行 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"[配音台本] 导出{title}失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async void ExportSnapshotJson_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var scope = GetChapterLines();
        if (scope.Count == 0)
        {
            ShowExportNote(TipToastSeverity.Warning, "没有可导出的台词", "当前范围内没有台词。");
            return;
        }

        var path = await PickExportPathAsync(
            BuildExportStem("核对快照"),
            ".json",
            "JSON 快照");
        if (path is null)
        {
            return;
        }

        try
        {
            var snapshot = BuildSnapshot(scope);
            var json = JsonSerializer.Serialize(snapshot, VoiceScriptStore.JsonOptions);
            await File.WriteAllTextAsync(path, json, Utf8NoBom);
            ShowExportNote(
                TipToastSeverity.Success,
                "已导出核对快照",
                $"{scope.Count} 行 → {Path.GetFileName(path)}");
            ToolboxLog.Info($"[配音台本] 导出核对快照：{_language} / {scope.Count} 行 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出核对快照失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async void ExportCoverageCsv_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var scope = GetCoverageLines();
        if (scope.Count == 0)
        {
            ShowExportNote(
                TipToastSeverity.Warning,
                "没有可导出的缺漏",
                "当前语种和章节范围内没有缺漏项。");
            return;
        }

        var path = await PickExportPathAsync(
            BuildExportStem("缺漏清单"),
            ".csv",
            "CSV 表格");
        if (path is null)
        {
            return;
        }

        try
        {
            var csv = BuildCoverageCsv(scope);
            await File.WriteAllTextAsync(path, csv, Utf8WithBom);
            ShowExportNote(
                TipToastSeverity.Success,
                "已导出缺漏清单",
                $"{scope.Count} 行 → {Path.GetFileName(path)}");
            ToolboxLog.Info($"[配音台本] 导出缺漏清单：{_language} / {scope.Count} 行 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出缺漏清单失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async Task<string?> PickExportPathAsync(string suggestedFileName, string extension, string typeLabel)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SanitizeFileName(suggestedFileName),
                DefaultFileExtension = extension
            };
            picker.FileTypeChoices.Add(typeLabel, new List<string> { extension });

            if (HostWindow is not null)
            {
                WinRT.Interop.InitializeWithWindow.Initialize(
                    picker,
                    WinRT.Interop.WindowNative.GetWindowHandle(HostWindow));
            }

            var file = await picker.PickSaveFileAsync();
            return file?.Path;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 打开导出保存对话框失败。", error);
            ShowExportNote(TipToastSeverity.Error, "无法打开保存对话框", error.Message);
            return null;
        }
    }

    private string BuildExportStem(string kind, OptionItem? role = null)
    {
        var project = SanitizeFileName(_project?.Name ?? "项目");
        var language = SanitizeFileName(_language);
        var chapter = SelectedChapterScopeLabel();
        var rolePart = role is null
            ? string.Empty
            : "_" + SanitizeFileName(role.IsUnmarkedSpeaker ? "未标注说话人" : role.Label);
        var stem = $"配音台本_{project}_{language}_{chapter}{rolePart}_{kind}_{DateTime.Now:yyyyMMdd_HHmm}";
        return stem.Length > 120 ? stem[..120] : stem;
    }

    private string SelectedChapterScopeLabel()
    {
        var option = ChapterBox.SelectedItem as OptionItem;
        return option is null || option.IsAll || string.IsNullOrWhiteSpace(option.Value)
            ? "全书"
            : SanitizeFileName(option.Value);
    }

    private static string SanitizeFileName(string? value)
    {
        var invalidChars = Path.GetInvalidFileNameChars().ToHashSet();
        var sanitized = new string((value ?? string.Empty)
            .Where(character => !invalidChars.Contains(character) && !char.IsControl(character))
            .ToArray())
            .Trim()
            .TrimEnd('.');
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return "未命名";
        }

        return sanitized.Length > 80 ? sanitized[..80] : sanitized;
    }

    private void ShowExportNote(TipToastSeverity severity, string title, string message)
    {
        TipToast.Show(severity, title, message, owner: this);
    }

    private string BuildRoleCsv(IReadOnlyList<ScriptLine> lines)
    {
        var builder = new StringBuilder();
        AppendCsvRow(
            builder,
            "行ID",
            "章节",
            "节",
            "行号",
            "角色",
            "语种",
            "音频文件",
            "台词",
            "情境/动作",
            "表演提示",
            "读音",
            "音效/环境",
            "时长上限(秒)",
            "备注");

        foreach (var line in lines)
        {
            var row = line.Row;
            var entry = line.Entry;
            AppendCsvRow(
                builder,
                row.Id,
                ChapterLabel(row),
                StorySectionDisplay.FormatName(row.Section),
                row.RowName,
                SpeakerLabel(row.Speaker),
                line.Language,
                AudioFileName(line),
                line.ScriptText,
                entry.Context,
                entry.Direction,
                entry.Pronunciation,
                entry.SoundContext,
                entry.LimitSeconds is { } limit ? FormatSeconds(limit) : string.Empty,
                entry.Notes);
        }

        return builder.ToString();
    }

    private string BuildTotalCsv(IReadOnlyList<ScriptLine> lines)
    {
        var builder = new StringBuilder();
        AppendCsvRow(
            builder,
            "行ID",
            "章节",
            "节",
            "行号",
            "角色",
            "语种",
            "台本台词",
            "缺译文",
            "纳入台本",
            "情境/动作",
            "表演提示",
            "读音",
            "音效/环境",
            "时长上限(秒)",
            "备注",
            "音频文件",
            "音频状态",
            "映射音频时长(秒)",
            "音频锁定",
            "音频路径",
            "实录文本",
            "核对状态",
            "核对备注",
            "核对时间",
            "核对人",
            "核对基准台词",
            "核对基准说话人");

        foreach (var line in lines)
        {
            var row = line.Row;
            var entry = line.Entry;
            AppendCsvRow(
                builder,
                row.Id,
                ChapterLabel(row),
                StorySectionDisplay.FormatName(row.Section),
                row.RowName,
                SpeakerLabel(row.Speaker),
                line.Language,
                line.ScriptText,
                BoolLabel(line.IsTranslationMissing),
                BoolLabel(entry.IncludeInScript),
                entry.Context,
                entry.Direction,
                entry.Pronunciation,
                entry.SoundContext,
                entry.LimitSeconds is { } limit ? FormatSeconds(limit) : string.Empty,
                entry.Notes,
                AudioFileName(line),
                AudioStateLabel(line),
                FormatAudioSeconds(GetAudioDurationSeconds(line)),
                AudioLockedLabel(line),
                AudioPathForCsv(line),
                entry.AsRecordedText,
                StatusLabel(GetEffectiveStatus(line)),
                entry.VerificationNote,
                FormatCheckedAt(entry.CheckedAt),
                entry.CheckedBy,
                entry.ReferenceText,
                ReferenceSpeakerLabel(entry.ReferenceSpeaker));
        }

        return builder.ToString();
    }

    private string BuildCheckCsv(IReadOnlyList<ScriptLine> lines)
    {
        var builder = new StringBuilder();
        AppendCsvRow(
            builder,
            "行ID",
            "章节",
            "节",
            "行号",
            "角色",
            "语种",
            "台本台词",
            "缺译文",
            "纳入台本",
            "音频文件",
            "音频状态",
            "映射音频时长(秒)",
            "音频锁定",
            "音频路径",
            "实录文本",
            "核对状态",
            "核对备注",
            "核对时间",
            "核对人",
            "核对基准台词",
            "核对基准说话人");

        foreach (var line in lines)
        {
            var row = line.Row;
            var entry = line.Entry;
            AppendCsvRow(
                builder,
                row.Id,
                ChapterLabel(row),
                StorySectionDisplay.FormatName(row.Section),
                row.RowName,
                SpeakerLabel(row.Speaker),
                line.Language,
                line.ScriptText,
                BoolLabel(line.IsTranslationMissing),
                BoolLabel(entry.IncludeInScript),
                AudioFileName(line),
                AudioStateLabel(line),
                FormatAudioSeconds(GetAudioDurationSeconds(line)),
                AudioLockedLabel(line),
                AudioPathForCsv(line),
                entry.AsRecordedText,
                StatusLabel(GetEffectiveStatus(line)),
                entry.VerificationNote,
                FormatCheckedAt(entry.CheckedAt),
                entry.CheckedBy,
                entry.ReferenceText,
                ReferenceSpeakerLabel(entry.ReferenceSpeaker));
        }

        return builder.ToString();
    }

    private string BuildCoverageCsv(IReadOnlyList<ScriptLine> lines)
    {
        var builder = new StringBuilder();
        AppendCsvRow(
            builder,
            "行ID",
            "章节",
            "节",
            "行号",
            "角色",
            "语种",
            "问题",
            "台词",
            "音频文件",
            "音频状态",
            "映射音频时长(秒)",
            "音频锁定",
            "音频路径");

        foreach (var line in lines)
        {
            var row = line.Row;
            AppendCsvRow(
                builder,
                row.Id,
                ChapterLabel(row),
                StorySectionDisplay.FormatName(row.Section),
                row.RowName,
                SpeakerLabel(row.Speaker),
                line.Language,
                BuildCoverageLabel(GetCoverageIssue(line)),
                line.ScriptText,
                AudioFileName(line),
                AudioStateLabel(line),
                FormatAudioSeconds(GetAudioDurationSeconds(line)),
                AudioLockedLabel(line),
                AudioPathForCsv(line));
        }

        return builder.ToString();
    }

    private Dictionary<string, object?> BuildSnapshot(IReadOnlyList<ScriptLine> scope)
    {
        var included = 0;
        var uncheckedCount = 0;
        var matchCount = 0;
        var differsCount = 0;
        var needsRecheckCount = 0;
        var missingTranslationCount = 0;
        var mappedAudioCount = 0;
        var unmappedAudioCount = 0;
        var missingAudioFileCount = 0;
        var rows = new List<Dictionary<string, object?>>(scope.Count);

        foreach (var line in scope)
        {
            var row = line.Row;
            var entry = line.Entry;
            var status = GetEffectiveStatus(line);
            if (entry.IncludeInScript)
            {
                included++;
                if (line.IsTranslationMissing)
                {
                    missingTranslationCount++;
                }

                if (!line.HasAudioMapping)
                {
                    unmappedAudioCount++;
                }
                else
                {
                    mappedAudioCount++;
                    if (!line.AudioExists)
                    {
                        missingAudioFileCount++;
                    }
                }

                switch (status)
                {
                    case EffectiveStatus.Unchecked:
                        uncheckedCount++;
                        break;
                    case EffectiveStatus.Match:
                        matchCount++;
                        break;
                    case EffectiveStatus.Differs:
                        differsCount++;
                        break;
                    case EffectiveStatus.NeedsRecheck:
                        needsRecheckCount++;
                        break;
                }
            }

            rows.Add(new Dictionary<string, object?>
            {
                ["lineId"] = row.Id,
                ["chapterCode"] = row.ChapterCode,
                ["chapterName"] = row.ChapterName,
                ["section"] = row.Section,
                ["sectionLabel"] = StorySectionDisplay.FormatName(row.Section),
                ["rowName"] = row.RowName,
                ["speaker"] = row.Speaker,
                ["speakerName"] = SpeakerLabel(row.Speaker),
                ["language"] = line.Language,
                ["sourceText"] = row.Text,
                ["scriptText"] = line.ScriptText,
                ["translationMissing"] = line.IsTranslationMissing,
                ["includeInScript"] = entry.IncludeInScript,
                ["context"] = entry.Context,
                ["direction"] = entry.Direction,
                ["pronunciation"] = entry.Pronunciation,
                ["soundContext"] = entry.SoundContext,
                ["limitSeconds"] = entry.LimitSeconds,
                ["notes"] = entry.Notes,
                ["audioFile"] = AudioFileName(line),
                ["audioState"] = AudioStateLabel(line),
                ["audioPath"] = AudioPathForCsv(line),
                ["audioExists"] = line.AudioExists,
                ["audioLocked"] = line.AudioLocked,
                ["audioDurationSeconds"] = GetAudioDurationSeconds(line),
                ["asRecordedText"] = entry.AsRecordedText,
                ["verification"] = entry.Verification,
                ["verificationStatus"] = StatusLabel(status),
                ["verificationNote"] = entry.VerificationNote,
                ["referenceText"] = entry.ReferenceText,
                ["referenceSpeaker"] = entry.ReferenceSpeaker,
                ["referenceSpeakerName"] = ReferenceSpeakerLabel(entry.ReferenceSpeaker),
                ["checkedAt"] = entry.CheckedAt,
                ["checkedBy"] = entry.CheckedBy
            });
        }

        return new Dictionary<string, object?>
        {
            ["tool"] = "GalExcleTools",
            ["schemaVersion"] = VoiceScriptDocument.CurrentSchemaVersion,
            ["project"] = _project?.Name,
            ["language"] = _language,
            ["chapterScope"] = SelectedChapterScopeLabel(),
            ["generatedAt"] = DateTimeOffset.Now,
            ["reconstructed"] = true,
            ["note"] = _document.Note,
            ["sourceFiles"] = new Dictionary<string, string>
            {
                ["story"] = "Tools/story.document.json",
                ["localization"] = "Tools/story.localization.json",
                ["voiceMap"] = "Tools/story.voice-map.json",
                ["voiceSettings"] = "Tools/voice.settings.json",
                ["voiceLocks"] = "Tools/voice-locks.json",
                ["voiceScript"] = $"Tools/{VoiceScriptStore.FileName}"
            },
            ["cast"] = BuildSnapshotCast(),
            ["appendix"] = BuildSnapshotAppendix(),
            ["summary"] = new Dictionary<string, object?>
            {
                ["total"] = scope.Count,
                ["included"] = included,
                ["unchecked"] = uncheckedCount,
                ["match"] = matchCount,
                ["differs"] = differsCount,
                ["needsRecheck"] = needsRecheckCount,
                ["missingTranslation"] = missingTranslationCount,
                ["mappedAudio"] = mappedAudioCount,
                ["unmappedAudio"] = unmappedAudioCount,
                ["missingAudioFile"] = missingAudioFileCount
            },
            ["lines"] = rows
        };
    }

    private List<Dictionary<string, object?>> BuildSnapshotCast()
    {
        var result = new List<Dictionary<string, object?>>();
        foreach (var row in GetCastRegistryRows())
        {
            var entry = row.Entry;
            result.Add(new Dictionary<string, object?>
            {
                ["roleKey"] = row.RoleKey,
                ["roleName"] = row.Label,
                ["inStory"] = !row.IsOrphan,
                ["registered"] = entry is not null,
                ["sourceType"] = entry?.SourceType,
                ["sourceTypeLabel"] = entry is null
                    ? null
                    : VoiceScriptSourceTypes.Label(entry.SourceType),
                ["performer"] = entry?.Performer,
                ["provider"] = entry?.Provider,
                ["recordedOn"] = entry?.RecordedOn,
                ["authorization"] = entry?.Authorization,
                ["notes"] = entry?.Notes
            });
        }

        return result;
    }

    private List<Dictionary<string, object?>> BuildSnapshotAppendix()
    {
        var result = new List<Dictionary<string, object?>>();
        foreach (var entry in GetAppendixEntriesForExport())
        {
            result.Add(new Dictionary<string, object?>
            {
                ["id"] = entry.Id,
                ["kind"] = entry.Kind,
                ["kindLabel"] = VoiceScriptAppendixKinds.Label(entry.Kind),
                ["term"] = entry.Term,
                ["reading"] = entry.Reading,
                ["note"] = entry.Note
            });
        }

        return result;
    }

    private static string ChapterLabel(ProjectTextRow row) =>
        string.IsNullOrWhiteSpace(row.ChapterName) ? row.ChapterCode : row.ChapterName;

    private static string BoolLabel(bool value) => value ? "是" : "否";

    private static string FormatCheckedAt(DateTimeOffset? value) =>
        value is { } checkedAt
            ? checkedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : string.Empty;

    private static string FormatAudioSeconds(double? seconds) =>
        seconds is { } value
            ? value.ToString("0.###", CultureInfo.InvariantCulture)
            : string.Empty;

    private static void AppendCsvRow(StringBuilder builder, params string?[] fields)
    {
        builder.AppendLine(string.Join(",", fields.Select(EscapeCsv)));
    }

    private static string EscapeCsv(string? value)
    {
        var text = value ?? string.Empty;
        if (text.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return text;
        }

        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
