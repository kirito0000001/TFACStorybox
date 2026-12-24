using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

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
internal sealed partial class TextTableService
{
    /// <summary>搜索命中上限；超出后只返回前 <see cref="MaxSearchHits"/> 条并标记截断。</summary>
    public const int MaxSearchHits = 2000;

    private readonly StoryDocumentRepository _repository;
    private readonly FolderBackupService? _backups;

    public TextTableService(StoryDocumentRepository repository, FolderBackupService? backups = null)
    {
        _repository = repository;
        _backups = backups;
    }

    /// <summary>
    /// 读一章，摊成表格行。**包含空文本行**（检查器要用，见类注释）。
    /// </summary>
    /// <param name="todoCounts">按 <see cref="TextTableRow.Key"/> 索引的备注数；null = 不算备注。</param>
    public List<TextTableRow> LoadRows(ChapterInfo chapter, IReadOnlyDictionary<string, int>? todoCounts)
    {
        if (!_repository.Exists(chapter))
        {
            return [];
        }

        var document = _repository.Load(chapter);
        var rows = new List<TextTableRow>(document.Rows.Count);
        for (var index = 0; index < document.Rows.Count; index++)
        {
            rows.Add(BuildRow(chapter, document, document.Rows[index], index, todoCounts));
        }

        return rows;
    }

    /// <summary>读全项目；章节顺序由调用方按统一章节顺序传入。</summary>
    public List<TextTableRow> LoadAllRows(
        IEnumerable<ChapterInfo> chapters,
        IReadOnlyDictionary<string, int>? todoCounts)
    {
        return LoadAllRows(chapters, todoCounts, out _);
    }

    /// <param name="failedChapters">
    /// 读取失败被跳过的章节代号（按传入顺序）。调用方需要在界面提示并计入统计，
    /// 避免把缺少章节的结果当成全项目结果。
    /// </param>
    public List<TextTableRow> LoadAllRows(
        IEnumerable<ChapterInfo> chapters,
        IReadOnlyDictionary<string, int>? todoCounts,
        out List<string> failedChapters)
    {
        failedChapters = [];
        var chapterList = chapters as IReadOnlyList<ChapterInfo> ?? chapters.ToList();
        if (chapterList.Count == 0)
        {
            return [];
        }

        // 章节之间互不依赖，读盘和解析并行执行；每章独立捕获异常，失败章节按传入顺序收集。
        var perChapterRows = new List<TextTableRow>?[chapterList.Count];
        var failed = new string?[chapterList.Count];
        var chapterMilliseconds = new long[chapterList.Count];
        var loadWatch = Stopwatch.StartNew();
        Parallel.For(0, chapterList.Count, index =>
        {
            var chapterWatch = Stopwatch.StartNew();
            var chapter = chapterList[index];
            try
            {
                perChapterRows[index] = LoadRows(chapter, todoCounts);
            }
            catch (Exception error) when (
                error is IOException or InvalidDataException or FormatException
                    or UnauthorizedAccessException or JsonException)
            {
                // 某一章读坏了不该让整张表空掉：跳过它，其余照常。
                failed[index] = chapter.Code;
                ToolboxLog.Warn($"[文本] 跳过读不了的章节：{chapter.Code}", error);
            }
            finally
            {
                chapterMilliseconds[index] = chapterWatch.ElapsedMilliseconds;
            }
        });

        var rows = new List<TextTableRow>();
        for (var index = 0; index < chapterList.Count; index++)
        {
            if (failed[index] is { } code)
            {
                failedChapters.Add(code);
            }
            else if (perChapterRows[index] is { } chapterRows)
            {
                rows.AddRange(chapterRows);
            }
        }

        ToolboxLog.Info(
            $"[性能] 文本分区：全项目读取 {chapterList.Count} 章 {loadWatch.ElapsedMilliseconds} ms（" +
            string.Join(" / ", chapterList.Select((chapter, index) => $"{chapter.Code} {chapterMilliseconds[index]} ms")) +
            "）");
        return rows;
    }

    /// <summary>
    /// 全项目行的缓存指纹：章节列表 + 各章 story 文档的 mtime/长度 + TODO 文件 mtime/长度。
    /// 只读文件元数据，不读 JSON 内容；文本分区页面用它判断上次缓存的全项目行还能不能复用。
    /// </summary>
    public string BuildCacheFingerprint(ProjectInfo project, IEnumerable<ChapterInfo> chapters)
    {
        var builder = new StringBuilder(project.Path);
        foreach (var chapter in chapters)
        {
            builder.Append('|')
                .Append(chapter.Path)
                .Append('|')
                .Append(chapter.Code)
                .Append('=')
                .Append(chapter.Name);
            var path = _repository.GetDocumentPath(chapter);
            var info = new FileInfo(path);
            builder.Append(':')
                .Append(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)
                .Append(':')
                .Append(info.Exists ? info.Length : 0);
        }

        var todoPath = StoryTodoStore.ResolvePath(project.Path);
        var todoInfo = new FileInfo(todoPath);
        builder.Append("|todo=")
            .Append(todoInfo.Exists ? todoInfo.LastWriteTimeUtc.Ticks : 0)
            .Append(':')
            .Append(todoInfo.Exists ? todoInfo.Length : 0);
        return builder.ToString();
    }

    /// <summary>
    /// 读 TODO 备注的计数（键 = <see cref="TextTableRow.Key"/>）。
    ///
    /// 找不到备注文件就是空表 —— 那是正常状态（这个项目还没记过备注）。
    /// 历史数据中 <c>StableId</c> 为空串（只有行号）时不参与计数：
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

            var key = TextTableRow.BuildKey(note.ChapterCode, note.StableId);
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
        var key = TextTableRow.BuildKey(chapter.Code, row.StableId);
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
    /// 按选项构造正则（200 ms 匹配超时）。表达式无效时记录警告并返回 null，
    /// 由调用方按普通文本继续处理。
    /// </summary>
    private static Regex? CreateRegexOrNull(string pattern, bool matchCase)
    {
        try
        {
            return new Regex(
                pattern,
                matchCase ? RegexOptions.None : RegexOptions.IgnoreCase,
                TimeSpan.FromMilliseconds(200));
        }
        catch (ArgumentException error)
        {
            ToolboxLog.Warn($"[文本] 正则表达式无效，按普通文本处理：{pattern}", error);
            return null;
        }
    }
}
