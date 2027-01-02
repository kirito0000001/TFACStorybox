using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

public sealed partial class VoiceScriptPage
{
    private sealed class RoleExportScope
    {
        public OptionItem Role { get; init; } = null!;

        public List<ScriptLine> Lines { get; init; } = [];
    }

    private sealed class RoleWorkbookBuildResult
    {
        public List<XlsxSheet> Sheets { get; init; } = [];

        public int MissingAudioCount { get; init; }
    }

    private sealed class CastRegistryRow
    {
        public string RoleKey { get; init; } = string.Empty;

        public string Label { get; init; } = string.Empty;

        public bool IsOrphan { get; init; }

        public VoiceScriptCastEntry? Entry { get; init; }
    }

    private async Task<List<OptionItem>?> PickRolesAsync(string title, string note)
    {
        if (!_isReady)
        {
            return null;
        }

        var availableRoles = _chapterRoleOptions
            .Where(role => GetRoleLines(role).Count > 0)
            .ToList();
        if (availableRoles.Count == 0)
        {
            ShowExportNote(
                TipToastSeverity.Warning,
                "还没有可导出的角色",
                "当前章节和语种下还没有纳入台本的角色台词。");
            return null;
        }

        var selectedRoleKey = _viewMode == ScriptViewMode.Role &&
                              GetSelectedRoleOption() is { } selectedRole
            ? GetCastRoleKey(selectedRole)
            : null;
        var checks = new List<(CheckBox Box, OptionItem Role)>();
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = note,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Application.Current?.Resources["TextFillColorSecondaryBrush"] as Brush
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var selectAllButton = new Button { Content = "全选" };
        var clearButton = new Button { Content = "清空" };
        actions.Children.Add(selectAllButton);
        actions.Children.Add(clearButton);
        panel.Children.Add(actions);

        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 2, MinWidth = 360 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rowCount = (availableRoles.Count + 1) / 2;
        for (var index = 0; index < rowCount; index++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var index = 0; index < availableRoles.Count; index++)
        {
            var role = availableRoles[index];
            var checkBox = new CheckBox
            {
                Content = string.IsNullOrWhiteSpace(role.Label) ? "（未命名角色）" : role.Label,
                IsChecked = selectedRoleKey is not null &&
                            string.Equals(GetCastRoleKey(role), selectedRoleKey, StringComparison.OrdinalIgnoreCase)
            };
            checks.Add((checkBox, role));
            Grid.SetRow(checkBox, index / 2);
            Grid.SetColumn(checkBox, index % 2);
            grid.Children.Add(checkBox);
        }

        panel.Children.Add(grid);
        selectAllButton.Click += (_, _) =>
        {
            foreach (var (checkBox, _) in checks)
            {
                checkBox.IsChecked = true;
            }
        };
        clearButton.Click += (_, _) =>
        {
            foreach (var (checkBox, _) in checks)
            {
                checkBox.IsChecked = false;
            }
        };

        var confirmed = await ToolboxDialog.ShowAsync(
            XamlRoot,
            title,
            panel,
            "继续",
            "取消",
            contentMaxHeight: 520);
        if (!confirmed)
        {
            return null;
        }

        var selectedRoles = checks
            .Where(pair => pair.Box.IsChecked == true)
            .Select(pair => pair.Role)
            .ToList();
        if (selectedRoles.Count == 0)
        {
            ShowExportNote(TipToastSeverity.Warning, "请至少选择一个角色", "没有勾选角色。");
            return null;
        }

        return selectedRoles;
    }

    private List<RoleExportScope> CollectRoleExportScopes(IReadOnlyList<OptionItem> roles)
    {
        var scopes = new List<RoleExportScope>();
        foreach (var role in roles)
        {
            var lines = GetRoleLines(role);
            if (lines.Count == 0)
            {
                continue;
            }

            scopes.Add(new RoleExportScope { Role = role, Lines = lines });
        }

        return scopes;
    }

    private List<ScriptLine> GetSelectedRolesLines(IReadOnlyList<OptionItem> roles)
    {
        var roleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var includeUnmarked = false;
        foreach (var role in roles)
        {
            if (role.IsUnmarkedSpeaker)
            {
                includeUnmarked = true;
            }
            else if (!string.IsNullOrWhiteSpace(role.Value))
            {
                roleKeys.Add(role.Value);
            }
        }

        var lines = new List<ScriptLine>();
        foreach (var line in GetChapterLines(includedOnly: true))
        {
            if (string.IsNullOrWhiteSpace(line.Row.Speaker))
            {
                if (includeUnmarked)
                {
                    lines.Add(line);
                }
            }
            else if (roleKeys.Contains(SpeakerRoleKey(line.Row.Speaker)))
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    private bool EnsureRoleTranslationsComplete(IEnumerable<ScriptLine> lines, string action)
    {
        var missing = lines.Count(line => line.IsTranslationMissing);
        if (missing == 0)
        {
            return true;
        }

        ShowExportNote(
            TipToastSeverity.Warning,
            "还有缺译文的台词",
            $"所选范围有 {missing} 句没有译文，不能{action}。");
        return false;
    }

    private string SelectedChapterDisplayLabel() =>
        string.IsNullOrWhiteSpace(_chapterDisplayName) ? _chapterCode : _chapterDisplayName;

    private List<CastRegistryRow> GetCastRegistryRows()
    {
        var rows = new List<CastRegistryRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in _roleOptions)
        {
            var roleKey = GetCastRoleKey(role);
            if (roleKey.Length == 0 || !seen.Add(roleKey))
            {
                continue;
            }

            rows.Add(new CastRegistryRow
            {
                RoleKey = roleKey,
                Label = role.Label,
                IsOrphan = false,
                Entry = _document.FindCastEntry(_language, roleKey)
            });
        }

        if (_document.Cast.TryGetValue(_language, out var castByRole) && castByRole is not null)
        {
            foreach (var roleKey in castByRole.Keys
                         .Where(key => !seen.Contains(key))
                         .OrderBy(key => key, StringComparer.OrdinalIgnoreCase))
            {
                seen.Add(roleKey);
                rows.Add(new CastRegistryRow
                {
                    RoleKey = roleKey,
                    Label = string.Equals(roleKey, UnmarkedCastRoleKey, StringComparison.OrdinalIgnoreCase)
                        ? UnmarkedSpeakerLabel
                        : roleKey,
                    IsOrphan = true,
                    Entry = castByRole[roleKey]
                });
            }
        }

        return rows;
    }

    private List<VoiceScriptAppendixEntry> GetAppendixEntriesForExport() =>
        _document.GetAppendixEntries(_language)
            .Where(entry =>
                !string.IsNullOrWhiteSpace(entry.Term) ||
                !string.IsNullOrWhiteSpace(entry.Reading) ||
                !string.IsNullOrWhiteSpace(entry.Note))
            .ToList();

    private XlsxSheet BuildStatsSheet(IReadOnlyList<RoleStatRow> stats)
    {
        var sheet = new XlsxSheet("香盘表");
        sheet.ColumnWidths.AddRange([18d, 20d, 10d, 40d, 10d, 10d, 10d, 10d, 10d, 10d, 10d, 16d]);
        sheet.AddRow(
            "角色",
            "语种",
            "章节数",
            "出现章节",
            "小节数",
            "台词数",
            "台词字数",
            "已映射",
            "已存在音频",
            "未映射",
            "文件丢失",
            "已有音频总时长(秒)");
        foreach (var stat in stats)
        {
            sheet.AddRow(
                stat.Label,
                _language,
                stat.ChapterCount,
                stat.ChapterNames,
                stat.SectionCount,
                stat.LineCount,
                stat.CharacterCount,
                stat.MappedCount,
                stat.MappedCount - stat.MissingFileCount,
                stat.UnmappedCount,
                stat.MissingFileCount,
                Math.Round(stat.AudioDurationSeconds, 3));
        }

        return sheet;
    }

    private XlsxSheet BuildAppendixSheet()
    {
        var sheet = new XlsxSheet("读音称谓");
        sheet.ColumnWidths.AddRange([16d, 28d, 32d, 48d]);
        sheet.AddRow("类型", "词 / 专名 / 角色", "读音 / 声调 / 称呼写法", "备注");
        foreach (var entry in GetAppendixEntriesForExport())
        {
            sheet.AddRow(
                VoiceScriptAppendixKinds.Label(entry.Kind),
                entry.Term,
                entry.Reading,
                entry.Note);
        }

        return sheet;
    }

    private XlsxSheet BuildWorkbookInfoSheet(int roleCount, bool statsOnly)
    {
        var note = string.IsNullOrWhiteSpace(_document.Note)
            ? VoiceScriptStore.DefaultNote
            : _document.Note.Trim();
        var contentNote = statsOnly
            ? "本工作簿是当前语种、当前章节范围的角色统计，只统计纳入台本的台词。"
            : "角色页按角色分页，每行一条台词，包含音频文件名与演出提示；不包含实录核对、核对状态、声源授权与授权引用。香盘表用于统筹，读音称谓用于统一读法与称呼。";
        var sheet = new XlsxSheet("说明")
        {
            FreezeHeader = false,
            AutoFilter = false
        };
        sheet.ColumnWidths.AddRange([18d, 95d]);
        sheet.AddRow("字段", "内容");
        sheet.AddRow("项目", _project?.Name ?? string.Empty);
        sheet.AddRow("语种", _language);
        sheet.AddRow("章节范围", SelectedChapterDisplayLabel());
        sheet.AddRow("角色数", roleCount);
        sheet.AddRow("导出时间", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        sheet.AddRow("台本结构版本", VoiceScriptDocument.CurrentSchemaVersion);
        sheet.AddRow("补建声明", note);
        sheet.AddRow("内容说明", contentNote);
        return sheet;
    }

    private RoleWorkbookBuildResult BuildRoleWorkbook(IReadOnlyList<RoleExportScope> scopes)
    {
        var reservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "说明",
            "香盘表",
            "读音称谓"
        };
        var sheetNames = scopes
            .Select(scope => XlsxWorkbookWriter.CreateUniqueSheetName(scope.Role.Label, reservedNames))
            .ToList();
        var selectedKeys = scopes
            .Select(scope => scope.Role.IsUnmarkedSpeaker ? string.Empty : scope.Role.Value ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sheets = new List<XlsxSheet>();
        var missingAudioCount = 0;
        for (var index = 0; index < scopes.Count; index++)
        {
            var scope = scopes[index];
            var sheet = new XlsxSheet(sheetNames[index]);
            sheet.ColumnWidths.AddRange([18d, 18d, 12d, 8d, 14d, 10d, 24d, 52d, 30d, 28d, 20d, 20d, 12d, 28d]);
            sheet.AddRow(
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
            foreach (var line in scope.Lines)
            {
                var row = line.Row;
                var entry = line.Entry;
                if (!line.HasAudioMapping || !line.AudioExists)
                {
                    missingAudioCount++;
                }

                sheet.AddRow(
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
                    entry.LimitSeconds,
                    entry.Notes);
            }

            sheets.Add(sheet);
        }

        var stats = BuildRoleStats()
            .Where(stat => selectedKeys.Contains(stat.RoleKey))
            .ToList();
        sheets.Add(BuildStatsSheet(stats));
        sheets.Add(BuildAppendixSheet());
        sheets.Add(BuildWorkbookInfoSheet(scopes.Count, statsOnly: false));
        return new RoleWorkbookBuildResult
        {
            Sheets = sheets,
            MissingAudioCount = missingAudioCount
        };
    }

    private string BuildLanguageExportStem(string kind)
    {
        var project = SanitizeFileName(_project?.Name ?? "项目");
        var language = SanitizeFileName(_language);
        var stem = $"配音台本_{project}_{language}_{kind}_{DateTime.Now:yyyyMMdd_HHmm}";
        return stem.Length > 120 ? stem[..120] : stem;
    }

    private string BuildCastCsv(IReadOnlyList<CastRegistryRow> rows)
    {
        var builder = new StringBuilder();
        AppendCsvRow(
            builder,
            "角色键",
            "角色",
            "语种",
            "当前剧情中",
            "登记状态",
            "来源类型",
            "演员/配音员",
            "工作室/供应商",
            "录制/生成日期",
            "授权/合同引用",
            "备注");
        foreach (var row in rows)
        {
            var entry = row.Entry;
            AppendCsvRow(
                builder,
                string.Equals(row.RoleKey, UnmarkedCastRoleKey, StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : row.RoleKey,
                row.Label,
                _language,
                BoolLabel(!row.IsOrphan),
                entry is null ? "未登记" : "已登记",
                entry is null ? string.Empty : VoiceScriptSourceTypes.Label(entry.SourceType),
                entry?.Performer ?? string.Empty,
                entry?.Provider ?? string.Empty,
                entry?.RecordedOn ?? string.Empty,
                entry?.Authorization ?? string.Empty,
                entry?.Notes ?? string.Empty);
        }

        return builder.ToString();
    }

    private string BuildAppendixCsv(IReadOnlyList<VoiceScriptAppendixEntry> entries)
    {
        var builder = new StringBuilder();
        AppendCsvRow(
            builder,
            "条目ID",
            "语种",
            "类型",
            "词 / 专名 / 角色",
            "读音 / 声调 / 称呼写法",
            "备注");
        foreach (var entry in entries)
        {
            AppendCsvRow(
                builder,
                entry.Id,
                _language,
                VoiceScriptAppendixKinds.Label(entry.Kind),
                entry.Term,
                entry.Reading,
                entry.Note);
        }

        return builder.ToString();
    }

    private async void ExportStatsXlsx_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var stats = BuildRoleStats();
        if (stats.Count == 0)
        {
            ShowExportNote(
                TipToastSeverity.Warning,
                "没有可统计的台词",
                "当前语种和章节范围内没有纳入台本的台词。");
            return;
        }

        var path = await PickExportPathAsync(
            BuildExportStem("香盘表"),
            ".xlsx",
            "Excel 工作簿");
        if (path is null)
        {
            return;
        }

        try
        {
            var sheets = new List<XlsxSheet>
            {
                BuildStatsSheet(stats),
                BuildWorkbookInfoSheet(stats.Count, statsOnly: true)
            };
            await Task.Run(() => XlsxWorkbookWriter.Write(path, sheets));
            ShowExportNote(
                TipToastSeverity.Success,
                "已导出香盘表",
                $"{stats.Count} 个角色 → {Path.GetFileName(path)}");
            ToolboxLog.Info($"[配音台本] 导出香盘表：{_language} / {stats.Count} 个角色 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出香盘表失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async void ExportCastCsv_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var rows = GetCastRegistryRows();
        if (rows.Count == 0)
        {
            ShowExportNote(TipToastSeverity.Warning, "没有可导出的角色", "当前项目还没有角色登记表。");
            return;
        }

        var path = await PickExportPathAsync(
            BuildLanguageExportStem("声源授权登记"),
            ".csv",
            "CSV 表格");
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, BuildCastCsv(rows), Utf8WithBom);
            var registered = rows.Count(row => row.Entry is not null);
            ShowExportNote(
                TipToastSeverity.Success,
                "已导出声源授权登记",
                $"{rows.Count} 个角色（已登记 {registered}） → {Path.GetFileName(path)}");
            ToolboxLog.Info(
                $"[配音台本] 导出声源授权登记：{_language} / {rows.Count} 个角色（已登记 {registered}） → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出声源授权登记失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async void ExportAppendixCsv_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var entries = GetAppendixEntriesForExport();
        if (entries.Count == 0)
        {
            ShowExportNote(
                TipToastSeverity.Warning,
                "没有可导出的附录",
                "当前语种还没有读音或称谓附录。");
            return;
        }

        var path = await PickExportPathAsync(
            BuildLanguageExportStem("读音称谓附录"),
            ".csv",
            "CSV 表格");
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, BuildAppendixCsv(entries), Utf8WithBom);
            ShowExportNote(
                TipToastSeverity.Success,
                "已导出读音称谓附录",
                $"{entries.Count} 条 → {Path.GetFileName(path)}");
            ToolboxLog.Info($"[配音台本] 导出读音称谓附录：{_language} / {entries.Count} 条 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出读音称谓附录失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async void ExportMergedRolesCsv_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var roles = await PickRolesAsync(
            "合并角色台词表",
            "勾选要合并到同一份台词表的角色；行按剧情顺序排列。");
        if (roles is null)
        {
            return;
        }

        var lines = GetSelectedRolesLines(roles);
        if (lines.Count == 0)
        {
            ShowExportNote(
                TipToastSeverity.Warning,
                "没有可导出的台词",
                "所选角色在当前范围内没有纳入台本的台词。");
            return;
        }

        if (!EnsureRoleTranslationsComplete(lines, "合并导出角色台词表"))
        {
            return;
        }

        var path = await PickExportPathAsync(
            BuildExportStem("合并角色台词表"),
            ".csv",
            "CSV 表格");
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, BuildRoleCsv(lines), Utf8WithBom);
            ShowExportNote(
                TipToastSeverity.Success,
                "已导出合并角色台词表",
                $"{roles.Count} 个角色 / {lines.Count} 句 → {Path.GetFileName(path)}");
            ToolboxLog.Info(
                $"[配音台本] 导出合并角色台词表：{_language} / {roles.Count} 个角色 / {lines.Count} 句 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出合并角色台词表失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async void ExportSelectedRolesWorkbook_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var roles = await PickRolesAsync(
            "所选角色工作簿",
            "勾选要写入工作簿的角色；每个角色一个工作表，另附香盘表和读音称谓。");
        if (roles is null)
        {
            return;
        }

        await ExportRoleWorkbookAsync(roles, allRoles: false);
    }

    private async void ExportAllRolesWorkbook_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        await ExportRoleWorkbookAsync(_chapterRoleOptions, allRoles: true);
    }

    private async Task ExportRoleWorkbookAsync(IReadOnlyList<OptionItem> roles, bool allRoles)
    {
        var scopes = CollectRoleExportScopes(roles);
        if (scopes.Count == 0)
        {
            ShowExportNote(
                TipToastSeverity.Warning,
                "没有可导出的角色台词",
                allRoles
                    ? "当前范围没有可导出的角色台词。"
                    : "所选角色在当前范围内没有纳入台本的台词。");
            return;
        }

        if (!EnsureRoleTranslationsComplete(
                scopes.SelectMany(scope => scope.Lines),
                "导出角色工作簿"))
        {
            return;
        }

        var build = BuildRoleWorkbook(scopes);
        var path = await PickExportPathAsync(
            BuildExportStem(allRoles ? "全部角色工作簿" : "角色工作簿"),
            ".xlsx",
            "Excel 工作簿");
        if (path is null)
        {
            return;
        }

        try
        {
            await Task.Run(() => XlsxWorkbookWriter.Write(path, build.Sheets));
            var lineCount = scopes.Sum(scope => scope.Lines.Count);
            var missingAudio = build.MissingAudioCount > 0
                ? $"；{build.MissingAudioCount} 句缺音频"
                : string.Empty;
            ShowExportNote(
                TipToastSeverity.Success,
                allRoles ? "已导出全部角色工作簿" : "已导出角色工作簿",
                $"{scopes.Count} 个角色 / {lineCount} 句{missingAudio} → {Path.GetFileName(path)}");
            ToolboxLog.Info(
                $"[配音台本] 导出{(allRoles ? "全部角色" : "所选角色")}工作簿：{_language} / " +
                $"{scopes.Count} 个角色 / {lineCount} 句 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出角色工作簿失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private async void ExportSelectedRolesPrintHtml_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitActiveEdits())
        {
            return;
        }

        var roles = await PickRolesAsync(
            "打印版 HTML",
            "勾选要放进打印版的一个或多个角色；多个角色会分页，可直接用浏览器打印。");
        if (roles is null)
        {
            return;
        }

        var scopes = CollectRoleExportScopes(roles);
        if (scopes.Count == 0)
        {
            ShowExportNote(
                TipToastSeverity.Warning,
                "没有可导出的台词",
                "所选角色在当前范围内没有纳入台本的台词。");
            return;
        }

        if (!EnsureRoleTranslationsComplete(
                scopes.SelectMany(scope => scope.Lines),
                "导出打印版"))
        {
            return;
        }

        var path = await PickExportPathAsync(
            BuildExportStem("打印版"),
            ".html",
            "HTML 网页");
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, BuildPrintHtml(scopes), Utf8NoBom);
            ShowExportNote(
                TipToastSeverity.Success,
                "已导出打印版",
                $"{scopes.Count} 个角色 → {Path.GetFileName(path)}（用浏览器打开后按 Ctrl+P 打印）");
            ToolboxLog.Info($"[配音台本] 导出打印版 HTML：{_language} / {scopes.Count} 个角色 → {path}");
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 导出打印版失败。", error);
            ShowExportNote(TipToastSeverity.Error, "导出失败", error.Message);
        }
    }

    private const string PrintCss = """
        @page { size: A4; margin: 16mm 14mm; }
        * { box-sizing: border-box; }
        html { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
        body { margin: 0; padding: 24px; color: #1f2328; font-family: "Microsoft YaHei", "Noto Sans SC", "SimSun", sans-serif; font-size: 11pt; line-height: 1.65; }
        .page { max-width: 980px; margin: 0 auto; }
        .no-print { text-align: right; margin-bottom: 16px; }
        .no-print button { padding: 6px 16px; border: 1px solid #8c959f; border-radius: 4px; background: #fff; font: inherit; cursor: pointer; }
        .document-header { margin-bottom: 20px; }
        .document-header h1 { margin: 0 0 4px; font-size: 24pt; letter-spacing: 1px; }
        .subtitle { margin: 0 0 4px; color: #57606a; font-size: 12pt; }
        .meta { margin: 0 0 10px; color: #57606a; font-size: 9.5pt; }
        .note { margin: 0; padding: 8px 12px; border-left: 3px solid #9ba5b0; background: #f6f8fa; font-size: 10pt; color: #424a53; }
        .role-section { margin-top: 8px; }
        .role-section + .role-section { break-before: page; page-break-before: always; }
        .role-section h2, .appendix h2 { margin: 0 0 2px; font-size: 17pt; }
        .role-meta { margin: 0 0 10px; color: #57606a; font-size: 9.5pt; }
        table { width: 100%; border-collapse: collapse; margin-bottom: 16px; }
        th, td { border: 1px solid #cfd7df; padding: 7px 9px; text-align: left; vertical-align: top; }
        thead th { background: #eef1f4; font-size: 9.5pt; }
        tbody tr { break-inside: avoid; page-break-inside: avoid; }
        .pos { color: #57606a; font-size: 9pt; }
        .audio { display: block; margin-top: 4px; color: #7a848e; word-break: break-all; }
        .script-text { font-size: 11.5pt; white-space: pre-wrap; }
        .hint { margin-bottom: 4px; font-size: 9.5pt; line-height: 1.55; }
        .hint:last-child { margin-bottom: 0; }
        .hint-label { display: inline-block; min-width: 3.8em; margin-right: 4px; font-weight: 600; color: #57606a; }
        .hint-value { white-space: pre-wrap; }
        .muted { color: #8c959f; }
        .reference td { white-space: pre-wrap; }
        .appendix { break-before: page; page-break-before: always; }
        @media print {
          body { padding: 0; }
          .page { max-width: none; }
          .no-print { display: none; }
        }
        """;

    private string BuildPrintHtml(IReadOnlyList<RoleExportScope> scopes)
    {
        var appendix = GetAppendixEntriesForExport();
        var projectName = _project?.Name ?? "未命名项目";
        var note = string.IsNullOrWhiteSpace(_document.Note)
            ? VoiceScriptStore.DefaultNote
            : _document.Note.Trim();
        var builder = new StringBuilder();
        builder.AppendLine("<!doctype html>");
        builder.AppendLine("<html lang=\"zh-CN\">");
        builder.AppendLine("<head>");
        builder.AppendLine("<meta charset=\"utf-8\">");
        builder.Append("<title>")
            .Append(HtmlEscape($"配音台本 · {projectName} · {_language}"))
            .AppendLine("</title>");
        builder.AppendLine("<style>");
        builder.AppendLine(PrintCss);
        builder.AppendLine("</style>");
        builder.AppendLine("</head>");
        builder.AppendLine("<body>");
        builder.AppendLine("<div class=\"page\">");
        builder.AppendLine(
            "<div class=\"no-print\"><button type=\"button\" onclick=\"window.print()\">打印</button></div>");
        builder.AppendLine("<header class=\"document-header\">");
        builder.AppendLine("<h1>配音台本</h1>");
        builder.Append("<p class=\"subtitle\">")
            .Append(HtmlEscape(projectName))
            .Append(" · ")
            .Append(HtmlEscape(_language))
            .AppendLine("</p>");
        builder.Append("<p class=\"meta\">范围：")
            .Append(HtmlEscape(SelectedChapterDisplayLabel()))
            .Append(" · 角色：")
            .Append(HtmlEscape(string.Join("、", scopes.Select(scope => scope.Role.Label))))
            .Append(" · 生成：")
            .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
            .AppendLine("</p>");
        builder.Append("<p class=\"note\">")
            .Append(HtmlEscape(note))
            .Append(" 本打印版不含实录核对、声源授权和授权引用。")
            .AppendLine("</p>");
        builder.AppendLine("</header>");

        foreach (var scope in scopes)
        {
            builder.AppendLine("<section class=\"role-section\">");
            builder.Append("<h2>")
                .Append(HtmlEscape(scope.Role.Label))
                .AppendLine("</h2>");
            builder.Append("<p class=\"role-meta\">")
                .Append(HtmlEscape(_language))
                .Append(" · ")
                .Append(scope.Lines.Count)
                .AppendLine(" 句</p>");
            builder.AppendLine("<table>");
            builder.AppendLine("<colgroup><col style=\"width:18%\"><col style=\"width:49%\"><col style=\"width:33%\"></colgroup>");
            builder.AppendLine("<thead><tr><th>位置 / 音频</th><th>台词</th><th>提示</th></tr></thead>");
            builder.AppendLine("<tbody>");
            foreach (var line in scope.Lines)
            {
                var row = line.Row;
                var entry = line.Entry;
                var locationParts = new List<string>();
                var chapter = ChapterLabel(row);
                if (!string.IsNullOrWhiteSpace(chapter))
                {
                    locationParts.Add(chapter);
                }

                locationParts.Add(StorySectionDisplay.FormatName(row.Section));
                if (!string.IsNullOrWhiteSpace(row.RowName))
                {
                    locationParts.Add($"行 {row.RowName.Trim()}");
                }

                builder.AppendLine("<tr><td class=\"pos\">");
                builder.Append(HtmlEscape(string.Join(" · ", locationParts)));
                var audioName = AudioFileName(line);
                if (audioName.Length > 0)
                {
                    builder.Append("<span class=\"audio\">")
                        .Append(HtmlEscape(audioName))
                        .Append("</span>");
                }

                builder.AppendLine("</td><td class=\"script-text\">");
                builder.Append(HtmlEscape(line.ScriptText));
                builder.AppendLine("</td><td>");
                var hintStart = builder.Length;
                AppendPrintHint(builder, "情境 / 动作", entry.Context);
                AppendPrintHint(builder, "表演", entry.Direction);
                AppendPrintHint(builder, "读音", entry.Pronunciation);
                AppendPrintHint(builder, "音效 / 环境", entry.SoundContext);
                AppendPrintHint(
                    builder,
                    "时长上限",
                    entry.LimitSeconds is { } limit ? $"{FormatSeconds(limit)} 秒" : null);
                AppendPrintHint(builder, "备注", entry.Notes);
                if (builder.Length == hintStart)
                {
                    builder.Append("<span class=\"muted\">—</span>");
                }

                builder.AppendLine("</td></tr>");
            }

            builder.AppendLine("</tbody>");
            builder.AppendLine("</table>");
            builder.AppendLine("</section>");
        }

        if (appendix.Count > 0)
        {
            builder.AppendLine("<section class=\"appendix\">");
            builder.AppendLine("<h2>读音 / 称谓附录</h2>");
            builder.Append("<p class=\"role-meta\">")
                .Append(HtmlEscape(_language))
                .Append(" · ")
                .Append(appendix.Count)
                .AppendLine(" 条</p>");
            builder.AppendLine("<table class=\"reference\">");
            builder.AppendLine("<colgroup><col style=\"width:18%\"><col style=\"width:22%\"><col style=\"width:30%\"><col style=\"width:30%\"></colgroup>");
            builder.AppendLine("<thead><tr><th>类型</th><th>词 / 专名 / 角色</th><th>读音 / 声调 / 称呼写法</th><th>备注</th></tr></thead>");
            builder.AppendLine("<tbody>");
            foreach (var entry in appendix)
            {
                builder.Append("<tr><td>")
                    .Append(HtmlEscape(VoiceScriptAppendixKinds.Label(entry.Kind)))
                    .Append("</td><td>")
                    .Append(HtmlEscape(entry.Term))
                    .Append("</td><td>")
                    .Append(HtmlEscape(entry.Reading))
                    .Append("</td><td>")
                    .Append(HtmlEscape(entry.Note))
                    .AppendLine("</td></tr>");
            }

            builder.AppendLine("</tbody>");
            builder.AppendLine("</table>");
            builder.AppendLine("</section>");
        }

        builder.AppendLine("</div>");
        builder.AppendLine("</body>");
        builder.AppendLine("</html>");
        return builder.ToString();
    }

    private static void AppendPrintHint(StringBuilder builder, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        builder.Append("<div class=\"hint\"><span class=\"hint-label\">")
            .Append(HtmlEscape(label))
            .Append("</span><span class=\"hint-value\">")
            .Append(HtmlEscape(value))
            .AppendLine("</span></div>");
    }

    private static string HtmlEscape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;");
    }
}
