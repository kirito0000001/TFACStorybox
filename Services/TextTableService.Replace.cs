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

internal sealed partial class TextTableService
{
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
