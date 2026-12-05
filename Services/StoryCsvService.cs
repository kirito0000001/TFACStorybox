using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools.Services;

internal sealed class StoryCsvService
{
    public static readonly string[] Columns = StorySchema.Columns;

    public static readonly HashSet<string> NumericColumns = StorySchema.NumericColumns;

    public StoryCsvCompatibility InspectCompatibility(string csvPath)
    {
        if (!File.Exists(csvPath))
        {
            return new StoryCsvCompatibility(false, Columns.ToList(), []);
        }

        var firstLine = File.ReadLines(csvPath, Encoding.UTF8).FirstOrDefault(line => !string.IsNullOrWhiteSpace(line));
        if (string.IsNullOrWhiteSpace(firstLine))
        {
            return new StoryCsvCompatibility(false, Columns.ToList(), []);
        }

        var headers = NormalizeHeaders(ParseCsvLine(firstLine));
        var headerSet = headers.ToHashSet(StringComparer.Ordinal);
        var expectedSet = Columns.ToHashSet(StringComparer.Ordinal);
        var missing = Columns.Where(column => !headerSet.Contains(column)).ToList();
        var extra = headers.Where(column => !expectedSet.Contains(column)).ToList();
        return new StoryCsvCompatibility(missing.Count == 0, missing, extra);
    }

    public StoryRow CreateDefaultRow(int index = 0)
    {
        return StoryDocument.CreateEmptyRow(index);
    }

    public List<StoryRow> ReadRows(string csvPath)
    {
        if (!File.Exists(csvPath))
        {
            return [];
        }

        var records = ReadCsvRecords(csvPath);
        if (records.Count == 0)
        {
            return [];
        }

        var headers = NormalizeHeaders(ParseCsvLine(records[0]));
        var rows = new List<StoryRow>();
        foreach (var record in records.Skip(1))
        {
            var cells = ParseCsvLine(record);
            var row = CreateDefaultRow();
            for (var i = 0; i < headers.Count && i < cells.Count; i++)
            {
                row.Set(headers[i], cells[i]);
            }

            if (string.IsNullOrWhiteSpace(row.Get("Name")))
            {
                row.Set("Name", CreateRowName(rows.Count));
            }

            rows.Add(row);
        }

        return rows;
    }

    private static List<string> ReadCsvRecords(string csvPath)
    {
        var records = new List<string>();
        var builder = new StringBuilder();
        var inQuotes = false;
        using var reader = new StreamReader(csvPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        int value;
        while ((value = reader.Read()) >= 0)
        {
            var ch = (char)value;
            if (ch == '"')
            {
                builder.Append(ch);
                if (inQuotes && reader.Peek() == '"')
                {
                    builder.Append((char)reader.Read());
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                continue;
            }

            if (!inQuotes && (ch == '\r' || ch == '\n'))
            {
                if (ch == '\r' && reader.Peek() == '\n')
                {
                    reader.Read();
                }

                AddCsvRecord(records, builder);
                continue;
            }

            builder.Append(ch);
        }

        if (inQuotes)
        {
            throw new InvalidDataException($"CSV 存在未闭合的引号字段：{csvPath}");
        }

        AddCsvRecord(records, builder);
        return records;
    }

    private static void AddCsvRecord(List<string> records, StringBuilder builder)
    {
        if (builder.Length > 0 && !string.IsNullOrWhiteSpace(builder.ToString()))
        {
            records.Add(builder.ToString());
        }

        builder.Clear();
    }

    public void WriteRows(string csvPath, IReadOnlyList<StoryRow> rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(csvPath)!);
        File.WriteAllText(csvPath, BuildCsvText(rows), Encoding.UTF8);
    }

    /// <summary>
    /// 把行拼成 CSV 文本（含表头），**不碰磁盘**。
    ///
    /// <para>同步前导出要靠它做"内容一样就别写"的判断：先拼出文本、和磁盘上那份逐字节比，
    /// 相同就直接放过 —— 文件不重写，mtime 不动，事务目录也不用建。
    /// 所以这里和 <see cref="WriteRows"/> 必须是**同一份实现**：写出去的和拿来比的
    /// 只要有一丁点不同（表头、编码、换行），判断就会永远"不等"，那就等于没优化。</para>
    /// </summary>
    public string BuildCsvText(IReadOnlyList<StoryRow> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine(string.Join(",", Columns.Select(column => EscapeCsvField(GetHeaderName(column)))));
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Set("Name", CreateRowName(i));
            builder.AppendLine(string.Join(",", Columns.Select(column => EscapeCsvField(rows[i].Get(column)))));
        }

        return builder.ToString();
    }

    public string GetChapterCsvPath(ChapterInfo chapter)
    {
        return Path.Combine(chapter.Path, $"{chapter.Code}.csv");
    }

    public string GetSectionCsvPath(ChapterInfo chapter, int section)
    {
        var mainCsvPath = GetChapterCsvPath(chapter);
        if (section <= 1)
        {
            return mainCsvPath;
        }

        var candidate = Path.Combine(chapter.Path, $"{BuildSectionCsvFileBaseName(chapter.Code, section)}.csv");
        return PathsEqual(candidate, mainCsvPath)
            ? Path.Combine(chapter.Path, $"{SanitizeUnrealAssetName(chapter.Code)}-S{section - 1:00}.csv")
            : candidate;
    }

    public List<StorySectionCsvFile> GetLocalSectionCsvPaths(ChapterInfo chapter)
    {
        if (!Directory.Exists(chapter.Path))
        {
            return [];
        }

        var mainCsvPath = GetChapterCsvPath(chapter);
        var result = new List<StorySectionCsvFile>();
        foreach (var csvPath in Directory.EnumerateFiles(chapter.Path, "*.csv", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            if (PathsEqual(csvPath, mainCsvPath))
            {
                result.Add(new StorySectionCsvFile(csvPath, 1));
                continue;
            }

            var section = TryParseStorySectionFromFileName(chapter, csvPath);
            if (section is not null)
            {
                result.Add(new StorySectionCsvFile(csvPath, section.Value));
            }
        }

        return result
            .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(item => item.Section)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public int? TryParseStorySectionFromFileName(ChapterInfo chapter, string csvPath)
    {
        var fileName = Path.GetFileNameWithoutExtension(csvPath);
        var collisionSafeMatch = Regex.Match(
            fileName,
            $"^{Regex.Escape(SanitizeUnrealAssetName(chapter.Code))}-S(?<index>\\d+)$",
            RegexOptions.IgnoreCase);
        if (collisionSafeMatch.Success)
        {
            return ParseInt(collisionSafeMatch.Groups["index"].Value) + 1;
        }

        var currentPrefix = BuildSectionCsvChapterBaseName(chapter.Code);
        var currentMatch = Regex.Match(
            fileName,
            $"^{Regex.Escape(currentPrefix)}[-_](?<index>\\d+)$",
            RegexOptions.IgnoreCase);
        if (currentMatch.Success)
        {
            return ParseInt(currentMatch.Groups["index"].Value) + 1;
        }

        return null;
    }

    public static string BuildSectionCsvBaseName(string chapterCode)
    {
        var sanitized = TextUtility.SanitizeUnrealAssetName(chapterCode);
        var suffixMatch = Regex.Match(sanitized, @"^(?<base>.+?)[-_](?<section>\d+)$");
        if (suffixMatch.Success)
        {
            return suffixMatch.Groups["base"].Value;
        }

        return sanitized;
    }

    public static string BuildSectionCsvChapterBaseName(string chapterCode)
    {
        var chapterBaseCode = RemoveChapterSectionSuffix(chapterCode);
        return BuildSectionCsvBaseName(chapterBaseCode);
    }

    public static string BuildSectionCsvFileBaseName(string chapterCode, int section)
    {
        return $"{BuildSectionCsvChapterBaseName(chapterCode)}-{Math.Max(0, section - 1):00}";
    }

    public static string RemoveChapterSectionSuffix(string chapterCode)
    {
        var match = Regex.Match(chapterCode, @"^(?<base>.+?)[-_](?<section>\d+)$");
        return match.Success ? match.Groups["base"].Value : chapterCode;
    }

    public static string CreateRowName(int index)
    {
        return (index + 1).ToString();
    }

    public static List<string> ParseCsvLine(string line)
    {
        var cells = new List<string>();
        var builder = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    builder.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == ',' && !inQuotes)
            {
                cells.Add(builder.ToString());
                builder.Clear();
            }
            else
            {
                builder.Append(ch);
            }
        }

        cells.Add(builder.ToString());
        return cells;
    }

    public static List<string> NormalizeHeaders(IReadOnlyList<string> headers)
    {
        return headers
            .Select((header, index) => IsRowNameHeader(header, index) ? "Name" : header)
            .ToList();
    }

    private static bool IsRowNameHeader(string header, int index)
    {
        return index == 0 &&
            (string.IsNullOrWhiteSpace(header) ||
                string.Equals(header.Trim(), "---", StringComparison.Ordinal) ||
                string.Equals(header.Trim(), "Name", StringComparison.Ordinal));
    }

    private static string GetHeaderName(string column)
    {
        return string.Equals(column, "Name", StringComparison.Ordinal) ? "---" : column;
    }
}
