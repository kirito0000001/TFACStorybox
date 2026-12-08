using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

/// <summary>
/// 「文本」分区的数据层：把章节摊平成表格行、搜索、改一行的正文。
///
/// <para>
/// 【为什么自己读一遍，不复用 <c>ProjectTextDataService.LoadTextRows</c>】那个是语音/本地化页的：
/// 它**只保留有文本的行**（空行直接跳过），而文本分区恰恰要能看见空行 ——
/// "有函数但没有台词"是同步到引擎会出错的一种状态，正是检查器要找的东西。
/// 字段也不一样（要备注数、问题标记）。两边的取舍不同，硬合会互相拖累。
/// </para>
///
/// <para>
/// 【为什么写只写到"一行的正文"】批量替换这类操作要跨章、要备份、要能整体回滚，
/// 那是**操作**的事，不该沉到数据层。这里只提供最小原语：定位一行 → 改 → 存。
/// </para>
/// </summary>
internal sealed class TextTableService
{
    /// <summary>搜索最多返回多少条（再多用户也不会一条条看，反而是白花的 UI 时间）。</summary>
    public const int MaxSearchHits = 2000;

    private readonly StoryDocumentRepository _repository;

    public TextTableService(StoryDocumentRepository repository)
    {
        _repository = repository;
    }

    /// <summary>
    /// 读一章，摊成表格行。**包含空文本行**（检查器要用，见类注释）。
    /// </summary>
    /// <param name="todoCounts">按 <see cref="TextTableRow.Key"/> 索引的备注数；null = 不算备注。</param>
    public List<TextTableRow> LoadRows(ChapterInfo chapter, IReadOnlyDictionary<string, int>? todoCounts)
    {
        var rows = new List<TextTableRow>();
        if (!_repository.Exists(chapter))
        {
            return rows;
        }

        var document = _repository.Load(chapter);
        for (var index = 0; index < document.Rows.Count; index++)
        {
            rows.Add(BuildRow(chapter, document, document.Rows[index], index, todoCounts));
        }

        return rows;
    }

    /// <summary>读全项目（章节按代号排，和章节卡页的顺序一致）。</summary>
    public List<TextTableRow> LoadAllRows(
        IEnumerable<ChapterInfo> chapters,
        IReadOnlyDictionary<string, int>? todoCounts)
    {
        var rows = new List<TextTableRow>();
        foreach (var chapter in chapters.OrderBy(item => item.Code, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                rows.AddRange(LoadRows(chapter, todoCounts));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or FormatException)
            {
                // 某一章读坏了不该让整张表空掉：跳过它，其余照常。
                ToolboxLog.Warn($"[文本] 跳过读不了的章节：{chapter.Code}", error);
            }
        }

        return rows;
    }

    /// <summary>
    /// 读 TODO 备注的计数（键 = <see cref="TextTableRow.Key"/>）。
    ///
    /// 找不到备注文件就是空表 —— 那是正常状态（这个项目还没记过备注）。
    /// 老数据里 <c>StableId</c> 是空串（只有行号），那种**不参与计数**：
    /// 按行号猜是错的（插一句后面全偏），宁可这行不显示备注标记。
    /// </summary>
    public static Dictionary<string, int> LoadTodoCounts(ProjectInfo? project)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (project is null)
        {
            return counts;
        }

        foreach (var note in StoryTodoStore.Load(project.Path))
        {
            if (string.IsNullOrWhiteSpace(note.StableId))
            {
                continue;
            }

            var key = $"{note.ChapterCode}:{note.StableId}";
            counts[key] = counts.TryGetValue(key, out var count) ? count + 1 : 1;
        }

        return counts;
    }

    private static TextTableRow BuildRow(
        ChapterInfo chapter,
        StoryDocument document,
        StoryRow row,
        int index,
        IReadOnlyDictionary<string, int>? todoCounts)
    {
        var rowName = row.Get("Name");
        if (string.IsNullOrWhiteSpace(rowName))
        {
            rowName = StoryCsvService.CreateRowName(index);
        }

        var section = document.RowSections.TryGetValue(rowName, out var mappedSection)
            ? Math.Max(1, mappedSection)
            : 1;

        var text = row.Get("Tesxt");
        var speaker = row.Get("TalkChar");
        var key = $"{chapter.Code}:{row.StableId}";
        var todoCount = todoCounts is not null && todoCounts.TryGetValue(key, out var count) ? count : 0;

        return new TextTableRow(
            chapter.Code,
            chapter.Name,
            row.StableId,
            rowName,
            section,
            speaker,
            text,
            todoCount);
    }

    /// <summary>
    /// 搜索。**只在正文（Tesxt）里搜** —— 说话人/函数/素材号混进来只会让结果变吵，
    /// 而且那些列各有各的入口。口径和剧情编辑器的 Ctrl+F 保持一致：一句最多一条。
    /// </summary>
    public static List<TextSearchHit> Search(
        IReadOnlyList<TextTableRow> rows,
        string query,
        TextSearchOptions options)
    {
        var hits = new List<TextSearchHit>();
        var keyword = query ?? string.Empty;
        if (keyword.Length == 0 || rows.Count == 0)
        {
            return hits;
        }

        Regex? regex = null;
        if (options.UseRegex)
        {
            try
            {
                regex = new Regex(
                    keyword,
                    options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase,
                    TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException)
            {
                // 正则写坏了当普通文本搜 —— 比"什么都不返回"更不容易让人以为表坏了。
                regex = null;
            }
        }

        var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        foreach (var row in rows)
        {
            var text = row.Text;
            if (text.Length == 0)
            {
                continue;
            }

            int matchIndex;
            int matchLength;

            if (regex is not null)
            {
                Match match;
                try
                {
                    match = regex.Match(text);
                }
                catch (RegexMatchTimeoutException)
                {
                    continue;
                }

                if (!match.Success)
                {
                    continue;
                }

                matchIndex = match.Index;
                matchLength = Math.Max(1, match.Length);
            }
            else if (options.WholeCell)
            {
                if (!string.Equals(text, keyword, comparison))
                {
                    continue;
                }

                matchIndex = 0;
                matchLength = text.Length;
            }
            else
            {
                matchIndex = text.IndexOf(keyword, comparison);
                if (matchIndex < 0)
                {
                    continue;
                }

                matchLength = keyword.Length;
            }

            hits.Add(new TextSearchHit(row, matchIndex, matchLength));
            if (hits.Count >= MaxSearchHits)
            {
                break;
            }
        }

        return hits;
    }

    /// <summary>
    /// 改一行的正文并存盘。
    ///
    /// 【为什么按 <paramref name="stableRowId"/> 找，不按行号】行号会随着插删漂移，
    /// 而 <see cref="StoryRow.StableId"/> 不会 —— 项目里 TODO 备注就是因为按行号定位
    /// 贴错过句子，那次之后统一改成认 id。
    /// </summary>
    /// <param name="rowIndex">改的是第几行（0 起），用来更新章节的"最后编辑到哪一行"。</param>
    public bool TryUpdateText(
        ChapterInfo chapter,
        string stableRowId,
        string newText,
        out int rowIndex,
        out string? error)
    {
        rowIndex = -1;
        error = null;

        try
        {
            if (!_repository.Exists(chapter))
            {
                error = "章节文件不存在。";
                return false;
            }

            var document = _repository.Load(chapter);
            var index = document.Rows.FindIndex(row =>
                string.Equals(row.StableId, stableRowId, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                error = "这一句已经不在章节里了（可能刚被删掉）。";
                return false;
            }

            document.Rows[index].Set("Tesxt", newText ?? string.Empty);
            _repository.Save(chapter, document);
            rowIndex = index;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            error = exception.Message;
            ToolboxLog.Warn($"[文本] 保存正文失败：{chapter.Code} / {stableRowId}", exception);
            return false;
        }
    }
}
