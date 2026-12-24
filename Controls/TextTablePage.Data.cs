using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    /// <summary>全项目行的缓存，按文档 / TODO 指纹失效。</summary>
    private List<TextTableRow>? _allRows;

    /// <summary>
    /// 建立 <see cref="_allRows"/> 时读取失败被跳过的章节代号（按章节顺序）。
    /// 统计 / 搜索 / 检查 / 替换都需要把它作为“结果不完整”的提示依据。
    /// </summary>
    private List<string> _allRowsFailedChapters = [];

    /// <summary>全项目行缓存建立时，数据源（章节文档 + TODO）的指纹。</summary>
    private string? _allRowsFingerprint;

    /// <summary>本次页面停留里是否已经记录过一次“复用全项目缓存”。</summary>
    private bool _allRowsReuseLogged;

    /// <summary>读全项目行：TODO 计数与章节 JSON 的读取、解析都在后台线程执行。</summary>
    private static Task<(List<TextTableRow> Rows, List<string> FailedChapters)> LoadAllRowsAsync(
        ProjectInfo project,
        TextTableService service,
        IReadOnlyList<ChapterInfo> chapters)
    {
        return Task.Run(() =>
        {
            var todoCounts = TextTableService.LoadTodoCounts(project);
            var rows = service.LoadAllRows(chapters, todoCounts, out var failedChapters);
            return (rows, failedChapters);
        });
    }

    private void AdoptAllRows(List<TextTableRow> rows, List<string> failedChapters)
    {
        _allRows = rows;
        _allRowsFailedChapters = failedChapters;
        _allRowsFingerprint = BuildAllRowsFingerprint();
        _allRowsReuseLogged = false;
    }

    private void InvalidateAllRowsCache()
    {
        _allRows = null;
        _allRowsFailedChapters = [];
        _allRowsReuseLogged = false;
    }

    private string BuildAllRowsFingerprint() =>
        _project is { } project && _service is { } service
            ? service.BuildCacheFingerprint(project, _chapters)
            : string.Empty;

    private static TextTableRow? FindRow(IEnumerable<TextTableRow>? rows, string key) =>
        rows?.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase));

    private static void UpdateRowInList(
        List<TextTableRow> rows,
        string key,
        Func<TextTableRow, TextTableRow> update)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            if (!string.Equals(rows[index].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            rows[index] = update(rows[index]);
            return;
        }
    }

    /// <summary>
    /// 行内容变化后同步当前章、当前显示列表和全项目缓存，并刷新全项目缓存指纹。
    /// 列表必须原地替换元素：ItemsRepeater.ItemsSource 持有 _displayRows 的引用。
    /// </summary>
    private void UpdateCachedRows(string key, Func<TextTableRow, TextTableRow> update)
    {
        UpdateRowInList(_chapterRows, key, update);
        UpdateRowInList(_displayRows, key, update);
        if (_allRows is null)
        {
            return;
        }

        UpdateRowInList(_allRows, key, update);
        _allRowsFingerprint = BuildAllRowsFingerprint();
    }
}
