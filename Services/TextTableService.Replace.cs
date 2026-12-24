using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

internal sealed partial class TextTableService
{
    /// <summary>最多列多少条替换预览（超出后只展示前 200 条，且不会执行）。</summary>
    public const int MaxReplacePreview = 200;

    /// <summary>
    /// 把一处替换作用到一段文字上。预览和执行共用同一份匹配规则，
    /// 保证预览里看到的结果就是实际写入的内容。
    /// </summary>
    public static string ReplaceIn(string text, string find, string replacement, TextSearchOptions options)
    {
        if (string.IsNullOrEmpty(find))
        {
            return text ?? string.Empty;
        }

        return new ReplaceRule(find, replacement ?? string.Empty, options).Apply(text);
    }

    /// <summary>
    /// 生成替换预览：只列**真的会变**的行。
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

        var rule = new ReplaceRule(find, replacement ?? string.Empty, options);
        foreach (var row in rows)
        {
            var after = rule.Apply(row.Text);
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
                rule.CountMatches(row.Text)));
        }

        return plan;
    }

    /// <summary>
    /// 一次替换操作共用的匹配规则：同一批预览 / 执行共用一份编译好的正则和比较方式。
    /// </summary>
    private sealed class ReplaceRule
    {
        private readonly string _find;
        private readonly string _replacement;
        private readonly TextSearchOptions _options;
        private readonly Regex? _regex;
        private readonly StringComparison _comparison;

        public ReplaceRule(string find, string replacement, TextSearchOptions options)
        {
            _find = find;
            _replacement = replacement;
            _options = options;
            _comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            _regex = options.UseRegex ? TextTableService.CreateRegexOrNull(find, options.MatchCase) : null;
        }

        public string Apply(string? text)
        {
            var source = text ?? string.Empty;
            if (_find.Length == 0)
            {
                return source;
            }

            if (_regex is not null)
            {
                return _regex.Replace(source, _replacement);
            }

            if (_options.WholeCell)
            {
                return string.Equals(source, _find, _comparison) ? _replacement : source;
            }

            return source.Replace(_find, _replacement, _comparison);
        }

        /// <summary>这一行会命中几处（供替换预览统计）。</summary>
        public int CountMatches(string? text)
        {
            var source = text ?? string.Empty;
            if (source.Length == 0 || _find.Length == 0)
            {
                return 0;
            }

            if (_options.WholeCell)
            {
                return string.Equals(source, _find, _comparison) ? 1 : 0;
            }

            if (_regex is not null)
            {
                return _regex.Matches(source).Count;
            }

            var count = 0;
            var index = 0;
            while (index <= source.Length - _find.Length)
            {
                index = source.IndexOf(_find, index, _comparison);
                if (index < 0)
                {
                    break;
                }

                count++;
                index += Math.Max(1, _find.Length);
            }

            return count;
        }
    }

    /// <summary>
    /// 执行批量替换。先备份所有涉及章节（任一失败即整体放弃），再逐章读取、修改、保存。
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
        var rule = new ReplaceRule(find, replacement ?? string.Empty, options);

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

                    var before = row.Get("Tesxt");
                    var after = rule.Apply(before);
                    if (string.Equals(after, before, StringComparison.Ordinal))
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
