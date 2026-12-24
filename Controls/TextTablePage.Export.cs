using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_displayRows.Count == 0)
        {
            ShowTip("表格里还没有东西可导出。");
            return;
        }

        ToolboxLog.Info($"[文本] 导出 CSV：选择保存位置（{_displayRows.Count} 行）");
        var picker = new FileSavePicker
        {
            SuggestedFileName = _isSearching
                ? "文本搜索结果"
                : $"{_chapterCode}_文本",
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            DefaultFileExtension = ".csv"
        };
        picker.FileTypeChoices.Add("CSV 表格", new List<string> { ".csv" });

        if (HostWindow is not null)
        {
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                WinRT.Interop.WindowNative.GetWindowHandle(HostWindow));
        }

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            ToolboxLog.Info("[文本] 取消导出");
            return;
        }

        try
        {
            var rows = _displayRows.ToList();
            var searchView = _isSearching;
            var truncated = _searchTruncated;
            var csv = await Task.Run(() => BuildCsv(rows));
            // 带 BOM 输出 UTF-8，保证常见表格软件正确识别中文。
            await File.WriteAllTextAsync(file.Path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var fileName = Path.GetFileName(file.Path);
            TipToast.Show(
                TipToastSeverity.Success,
                "已导出",
                $"{rows.Count} 行{(searchView && truncated ? $"（搜索结果已截断，仅前 {TextTableService.MaxSearchHits} 句）" : string.Empty)} → {fileName}",
                owner: this);
            ToolboxLog.Info($"[文本] 导出 CSV：{rows.Count} 行 → {fileName}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn("[文本] 导出 CSV 失败。", error);
            ShowTip($"导出失败：{error.Message}");
        }
    }

    /// <summary>
    /// 生成 CSV。口径：章节 / 小节 / 句 / 说话人 / 正文。
    /// 小节使用界面的显示口径（0 起），与表格保持一致。
    /// </summary>
    internal static string BuildCsv(IEnumerable<TextTableRow> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine("章节,小节,句,说话人,正文");
        foreach (var row in rows)
        {
            builder.Append(EscapeCsv(row.ChapterCode)).Append(',')
                .Append(EscapeCsv(StorySectionDisplay.FormatName(row.Section))).Append(',')
                .Append(EscapeCsv(row.RowName)).Append(',')
                .Append(EscapeCsv(string.IsNullOrWhiteSpace(row.Speaker) ? "旁白" : row.Speaker)).Append(',')
                .Append(EscapeCsv(row.Text))
                .AppendLine();
        }

        return builder.ToString();
    }

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny([',', '"', '\n', '\r']) < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
