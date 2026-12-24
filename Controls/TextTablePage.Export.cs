using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    // ---------------- 导出 ----------------

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_displayRows.Count == 0)
        {
            ShowTip("表格里还没有东西可导出。");
            return;
        }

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
            return;
        }

        try
        {
            var csv = BuildCsv(_displayRows);
            // 带 BOM：不带的话 Excel 打开是乱码，这是用户最容易骂街的一步。
            await File.WriteAllTextAsync(file.Path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            TipToast.Show(
                TipToastSeverity.Success,
                "已导出",
                $"{_displayRows.Count} 行{(_isSearching && _searchTruncated ? $"（搜索结果已截断，仅前 {TextTableService.MaxSearchHits} 句）" : string.Empty)} → {Path.GetFileName(file.Path)}",
                owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowTip($"导出失败：{error.Message}");
        }
    }

    /// <summary>
    /// 生成 CSV。口径：章节 / 小节 / 句 / 说话人 / 正文。
    /// 小节用**显示口径**（0 起），和界面上看到的一致 —— 两处对不上会让人以为导错了文件。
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
        var text = value ?? string.Empty;
        if (text.IndexOfAny([',', '"', '\n', '\r']) < 0)
        {
            return text;
        }

        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
