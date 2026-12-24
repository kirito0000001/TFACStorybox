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
internal sealed class TextTableService
{
    /// <summary>搜索最多返回多少条（再多用户也不会一条条看，反而是白花的 UI 时间）。</summary>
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

    /// <summary>读全项目；章节顺序由调用方按统一章节顺序传入。</summary>
    public List<TextTableRow> LoadAllRows(
        IEnumerable<ChapterInfo> chapters,
        IReadOnlyDictionary<string, int>? todoCounts)
    {
        return LoadAllRows(chapters, todoCounts, out _);
    }

    /// <param name="failedChapters">
    /// 读取失败被跳过的章节代号（按传入顺序）。调用方必须把它提示给用户 / 写进统计 ——
    /// 否则跨章搜索、检查、替换会把缺了章节的结果当成全项目结果。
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

        // 章节之间互不依赖：7 个 JSON 合计 5.8 MB，串行解析实测 265~661 ms；
        // 分到线程池并行解析（每章仍独立 try/catch；失败章节按传入章节顺序收集）。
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
    /// 搜索。命中范围：**正文 + 说话人**。
    ///
    /// <para>
    /// 【为什么带上说话人】用户 2026-12-12：「搜索框也可以搜名字」——
    /// 想找"夏疏影都说了什么"时，只搜正文是搜不到这个人的。
    /// 说话人列显示中文名、表里存的是代号（`Xia`），所以两种写法都要认。
    /// </para>
    /// <para>
    /// 【命中位置】正文命中给正文里的下标（高亮用）；说话人命中给 <c>-1</c>，
    /// 表示"这一行是因为说话人对上的"——页面据此只列出来，不去加粗正文。
    /// 一句最多一条：正文命中了就不再拿说话人重复占一条。
    /// </para>
    /// </summary>
    /// <param name="speakerDisplayName">行 → 说话人显示名（中文名 / 旁白）；null = 只认原始值。</param>
    public static List<TextSearchHit> Search(
        IReadOnlyList<TextTableRow> rows,
        string query,
        TextSearchOptions options,
        Func<TextTableRow, string?>? speakerDisplayName = null)
    {
        return Search(rows, query, options, speakerDisplayName, out _);
    }

    /// <param name="truncated">
    /// 命中超过 <see cref="MaxSearchHits"/> 条时只返回前 2000 条，这个标志表示还有没列出来的
    ///（页面必须提示，不能把截断后的数量当全量）。
    /// </param>
    public static List<TextSearchHit> Search(
        IReadOnlyList<TextTableRow> rows,
        string query,
        TextSearchOptions options,
        Func<TextTableRow, string?>? speakerDisplayName,
        out bool truncated)
    {
        truncated = false;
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

        // 正文和说话人共用这一份口径：正则 / 整句 / 包含，三选一。
        bool TryMatch(string? candidate, out int matchIndex, out int matchLength)
        {
            matchIndex = -1;
            matchLength = 0;
            if (string.IsNullOrEmpty(candidate))
            {
                return false;
            }

            if (regex is not null)
            {
                // 匹配超时不在这里吞掉：逐行各等 200ms 会把界面晾在那里好几分钟，
                // 让 RegexMatchTimeoutException 抛给调用方，整次搜索立刻失败并提示。
                var match = regex.Match(candidate);

                if (!match.Success)
                {
                    return false;
                }

                matchIndex = match.Index;
                matchLength = Math.Max(1, match.Length);
                return true;
            }

            if (options.WholeCell)
            {
                if (!string.Equals(candidate, keyword, comparison))
                {
                    return false;
                }

                matchIndex = 0;
                matchLength = candidate.Length;
                return true;
            }

            matchIndex = candidate.IndexOf(keyword, comparison);
            if (matchIndex < 0)
            {
                return false;
            }

            matchLength = keyword.Length;
            return true;
        }

        foreach (var row in rows)
        {
            if (TryMatch(row.Text, out var matchIndex, out var matchLength))
            {
                if (hits.Count >= MaxSearchHits)
                {
                    truncated = true;
                    break;
                }

                hits.Add(new TextSearchHit(row, matchIndex, matchLength));
            }
            else if (TryMatch(row.Speaker, out _, out _) ||
                TryMatch(speakerDisplayName?.Invoke(row), out _, out _))
            {
                if (hits.Count >= MaxSearchHits)
                {
                    truncated = true;
                    break;
                }

                // 说话人命中：不在正文里，下标给 -1（页面不高亮正文）。
                hits.Add(new TextSearchHit(row, -1, 0));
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
            exception is IOException or InvalidDataException or UnauthorizedAccessException
                or FormatException or JsonException)
        {
            error = exception.Message;
            ToolboxLog.Warn($"[文本] 保存正文失败：{chapter.Code} / {stableRowId}", exception);
            return false;
        }
    }

    /// <summary>
    /// 改一行的说话人（<c>TalkChar</c>）并存盘。
    ///
    /// 定位口径和改正文完全一样：认 <see cref="StoryRow.StableId"/>，不认行号 ——
    /// 行号会随着插删漂移，按行号找会改错人。
    ///
    /// 存什么由调用方决定：文本分区那边会把"能对上角色卡的中文名"翻成代号再交进来
    ///（和剧情编辑器 <c>ResolveStorageValue</c> 的口径一致），对不上的名字原样存。
    /// </summary>
    public bool TryUpdateSpeaker(
        ChapterInfo chapter,
        string stableRowId,
        string newSpeaker,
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

            document.Rows[index].Set("TalkChar", newSpeaker?.Trim() ?? string.Empty);
            _repository.Save(chapter, document);
            rowIndex = index;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException
                or FormatException or JsonException)
        {
            error = exception.Message;
            ToolboxLog.Warn($"[文本] 保存说话人失败：{chapter.Code} / {stableRowId}", exception);
            return false;
        }
    }

    // ---------------- 检查器 ----------------

    /// <summary>超过多少字算"过长"（一行文本框装不下，UI 会溢出）。</summary>
    public const int MaxTextLength = 120;

    /// <summary>
    /// 跑一遍检查，返回 `行键 → 问题`。
    ///
    /// <para>
    /// 【为什么全项目跑】重复句只有在整个项目范围内看才有意义（同一句在 M1 和 M5 各一份，
    /// 只看当前章永远发现不了）。成本也不高：3850 行纯字符串操作，几十毫秒。
    /// </para>
    /// <para>
    /// 【为什么不做"说话人不存在"】那要解析角色表 + 说话人归一化，
    /// 依赖比这几个纯文本检查重得多；等这套用顺了再加，别一上来就牵扯三个服务。
    /// </para>
    /// </summary>
    public static Dictionary<string, IReadOnlyList<TextIssue>> CheckAll(
        IReadOnlyList<TextTableRow> rows,
        int maxLength = MaxTextLength)
    {
        var issuesByKey = new Dictionary<string, IReadOnlyList<TextIssue>>(StringComparer.OrdinalIgnoreCase);
        if (rows.Count == 0)
        {
            return issuesByKey;
        }

        // 重复句：先去空白、去空串，再按内容分组数次数。
        var duplicateCounts = rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Text))
            .GroupBy(row => row.Text.Trim(), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var issues = CheckRow(row, duplicateCounts, maxLength);
            if (issues.Count > 0)
            {
                issuesByKey[row.Key] = issues;
            }
        }

        return issuesByKey;
    }

    private static List<TextIssue> CheckRow(
        TextTableRow row,
        IReadOnlyDictionary<string, int> duplicateCounts,
        int maxLength)
    {
        var issues = new List<TextIssue>();
        var text = row.Text ?? string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            issues.Add(new TextIssue(TextIssueKind.Empty, "空文本"));
            return issues;
        }

        if (text.Length > maxLength)
        {
            issues.Add(new TextIssue(TextIssueKind.TooLong, $"过长（{text.Length} 字）"));
        }

        if (!string.Equals(text, text.Trim(), StringComparison.Ordinal))
        {
            issues.Add(new TextIssue(TextIssueKind.OuterWhitespace, "首尾有空格"));
        }

        if (HasMixedPunctuation(text))
        {
            issues.Add(new TextIssue(TextIssueKind.MixedPunctuation, "全半角标点混用"));
        }

        if (CountChar(text, '{') != CountChar(text, '}'))
        {
            issues.Add(new TextIssue(TextIssueKind.UnbalancedBraces, "花括号不配对"));
        }

        if (duplicateCounts.TryGetValue(text.Trim(), out var count) && count > 1)
        {
            issues.Add(new TextIssue(TextIssueKind.Duplicate, $"重复（{count} 次）"));
        }

        return issues;
    }

    /// <summary>同一句里既有全角标点又有半角标点。中文正文里半角逗号是最扎眼的排版问题。</summary>
    private static bool HasMixedPunctuation(string text)
    {
        var hasFullWidth = false;
        var hasHalfWidth = false;

        foreach (var ch in text)
        {
            switch (ch)
            {
                case '，' or '。' or '！' or '？' or '；' or '：':
                    hasFullWidth = true;
                    break;
                case ',' or '.' or '!' or '?' or ';' or ':':
                    hasHalfWidth = true;
                    break;
            }

            if (hasFullWidth && hasHalfWidth)
            {
                return true;
            }
        }

        return false;
    }

    private static int CountChar(string text, char target)
    {
        var count = 0;
        foreach (var ch in text)
        {
            if (ch == target)
            {
                count++;
            }
        }

        return count;
    }

    // ---------------- 批量替换 ----------------

    /// <summary>最多列多少条替换预览（再多用户也不会一条条勾，而对话框里塞 500 个复选框会卡）。</summary>
    public const int MaxReplacePreview = 200;

    /// <summary>
    /// 把一处替换作用到一段文字上。
    ///
    /// 【为什么预览和执行都走这一个函数】预览里看到的"改完是什么样"必须就是执行时写进去的东西。
    /// 各写一套迟早分叉（预览说改 3 处、执行改了 5 处，用户没法信）。
    /// </summary>
    public static string ReplaceIn(string text, string find, string replacement, TextSearchOptions options)
    {
        var source = text ?? string.Empty;
        if (string.IsNullOrEmpty(find))
        {
            return source;
        }

        var target = replacement ?? string.Empty;

        if (options.UseRegex)
        {
            try
            {
                var regex = new Regex(
                    find,
                    options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase,
                    TimeSpan.FromMilliseconds(200));
                return regex.Replace(source, target);
            }
            catch (ArgumentException)
            {
                // 正则写坏了按普通文本替 —— 和搜索那边同一个兜底口径。
            }
        }

        if (options.WholeCell)
        {
            var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return string.Equals(source, find, comparison) ? target : source;
        }

        return source.Replace(
            find,
            target,
            options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 生成替换预览：只列**真的会变**的行。
    ///
    /// 【为什么要把"改完的文本"一起算出来】对话框里要显示前后对照，
    /// 而且执行时直接比对这段文本就知道该不该写 —— 不用再去担心下标过期。
    /// </summary>
    public static List<TextReplacePlanItem> BuildReplacePreview(
        IEnumerable<TextTableRow> rows,
        string find,
        string replacement,
        TextSearchOptions options)
    {
        return BuildReplacePreview(rows, find, replacement, options, out _);
    }

    /// <param name="truncated">
    /// 命中超过 <see cref="MaxReplacePreview"/> 条时只列前 200 条，这个标志表示还有没列进来的
    /// （对话框必须提示；超出的行不会被替换）。
    /// </param>
    public static List<TextReplacePlanItem> BuildReplacePreview(
        IEnumerable<TextTableRow> rows,
        string find,
        string replacement,
        TextSearchOptions options,
        out bool truncated)
    {
        truncated = false;
        var plan = new List<TextReplacePlanItem>();
        if (string.IsNullOrEmpty(find))
        {
            return plan;
        }

        foreach (var row in rows)
        {
            var after = ReplaceIn(row.Text, find, replacement, options);
            if (string.Equals(after, row.Text, StringComparison.Ordinal))
            {
                continue;
            }

            if (plan.Count >= MaxReplacePreview)
            {
                truncated = true;
                break;
            }

            plan.Add(new TextReplacePlanItem(
                row.ChapterCode,
                row.StableRowId,
                row.RowName,
                row.Section,
                row.Speaker,
                row.Text,
                after,
                CountHits(row.Text, find, replacement, options)));
        }

        return plan;
    }

    /// <summary>这一行会命中几处（预览里显示"这一行改 2 处"用）。</summary>
    private static int CountHits(string text, string find, string replacement, TextSearchOptions options)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(find))
        {
            return 0;
        }

        if (options.WholeCell)
        {
            var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return string.Equals(text, find, comparison) ? 1 : 0;
        }

        if (options.UseRegex)
        {
            try
            {
                var regex = new Regex(
                    find,
                    options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase,
                    TimeSpan.FromMilliseconds(200));
                return regex.Matches(text).Count;
            }
            catch (ArgumentException)
            {
                // 正则写坏：按普通文本数下文。
            }
        }

        var comparisonType = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var count = 0;
        var index = 0;
        while (true)
        {
            index = text.IndexOf(find, index, comparisonType);
            if (index < 0)
            {
                break;
            }

            count++;
            index += Math.Max(1, find.Length);
        }

        return count;
    }

    /// <summary>
    /// 执行批量替换。
    ///
    /// 【两阶段，顺序不能换】
    ///   1. **先把涉及到的每一章都备份掉**，任何一章备份失败就整体放弃 —— 一处都不写；
    ///   2. 再逐章"读 → 改 → 存"。
    /// 反过来（边备份边写）会出现"前两章改了、第三章备份失败"的半截状态，那是最难收拾的。
    /// </summary>
    public TextReplaceResult ApplyReplace(
        IReadOnlyList<TextReplacePlanItem> items,
        IReadOnlyList<ChapterInfo> chapters,
        string find,
        string replacement,
        TextSearchOptions options,
        out string? error)
    {
        error = null;
        var backups = new List<TextReplaceBackup>();
        if (items.Count == 0)
        {
            return new TextReplaceResult(0, backups);
        }

        var chapterMap = chapters.ToDictionary(chapter => chapter.Code, StringComparer.OrdinalIgnoreCase);

        // ---- 阶段一：备份 ----
        if (_backups is not null)
        {
            foreach (var code in items.Select(item => item.ChapterCode).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!chapterMap.TryGetValue(code, out var chapter))
                {
                    continue;
                }

                try
                {
                    var entry = _backups.CreateBackup(
                        chapter.Path,
                        FolderBackupService.ChapterBackupsFolderName,
                        chapter.Code,
                        "文本替换");
                    backups.Add(new TextReplaceBackup(chapter, entry));
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
                {
                    error = $"备份 {chapter.Code} 失败，为安全起见一处都没改：{exception.Message}";
                    ToolboxLog.Warn("[文本] 替换前备份失败，已放弃。", exception);
                    return new TextReplaceResult(0, []);
                }
            }
        }

        // ---- 阶段二：逐章读 → 改 → 存 ----
        var replaced = 0;
        foreach (var group in items.GroupBy(item => item.ChapterCode, StringComparer.OrdinalIgnoreCase))
        {
            if (!chapterMap.TryGetValue(group.Key, out var chapter))
            {
                continue;
            }

            try
            {
                var document = _repository.Load(chapter);
                var changed = false;

                foreach (var item in group)
                {
                    var row = document.Rows.Find(candidate =>
                        string.Equals(candidate.StableId, item.StableRowId, StringComparison.OrdinalIgnoreCase));
                    if (row is null)
                    {
                        // 预览之后这一句被删了：跳过它，别把整批拖垮。
                        continue;
                    }

                    var after = ReplaceIn(row.Get("Tesxt"), find, replacement, options);
                    if (string.Equals(after, row.Get("Tesxt"), StringComparison.Ordinal))
                    {
                        continue;
                    }

                    row.Set("Tesxt", after);
                    changed = true;
                    replaced++;
                }

                if (changed)
                {
                    _repository.Save(chapter, document);
                }
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or UnauthorizedAccessException
                    or FormatException or JsonException or RegexMatchTimeoutException)
            {
                error = $"处理 {chapter.Code} 失败：{exception.Message}（已替换 {replaced} 行，可撤销）";
                ToolboxLog.Warn($"[文本] 批量替换失败：{chapter.Code}", exception);
                return new TextReplaceResult(replaced, backups);
            }
        }

        return new TextReplaceResult(replaced, backups);
    }

    /// <summary>
    /// 用备份还原（撤销上一次批量替换）。
    ///
    /// ⚠️ 还原是**整章**回滚：备份之后你在别处对这一章做的改动也会一起没。
    /// 所以这个动作要提示清楚，而且只在"刚替换完"那段时间有用。
    /// </summary>
    public int RestoreBackups(IReadOnlyList<TextReplaceBackup> backups, out string? error)
    {
        error = null;
        if (_backups is null || backups.Count == 0)
        {
            error = "没有可用的备份。";
            return 0;
        }

        var restored = 0;
        foreach (var backup in backups)
        {
            try
            {
                _backups.Restore(backup.Chapter.Path, FolderBackupService.ChapterBackupsFolderName, backup.Entry);
                restored++;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException)
            {
                error = $"还原 {backup.Chapter.Code} 失败：{exception.Message}（已还原 {restored} 章，其余未动）";
                ToolboxLog.Warn("[文本] 撤销替换失败。", exception);
                break;
            }
        }

        return restored;
    }
}
