using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

internal sealed class StoryCsvExporter
{
    private readonly StoryCsvService _csvService;
    private readonly StoryDocumentRepository _repository;

    public StoryCsvExporter(StoryCsvService csvService, StoryDocumentRepository repository)
    {
        _csvService = csvService;
        _repository = repository;
    }

    public IReadOnlyList<string> ExportProject(IReadOnlyList<ChapterInfo> chapters)
    {
        var exported = new List<string>();
        foreach (var chapter in chapters)
        {
            exported.AddRange(ExportChapter(chapter));
        }

        return exported;
    }

    public IReadOnlyList<string> ExportChapter(ChapterInfo chapter)
    {
        RecoverInterruptedExport(chapter);
        var document = _repository.Load(chapter);
        var groups = document.Rows
            .Select(row => new
            {
                Row = row.Clone(),
                Section = document.RowSections.TryGetValue(row.Get("Name"), out var section) ? Math.Max(1, section) : 1
            })
            .GroupBy(item => item.Section)
            .OrderBy(group => group.Key)
            .ToList();
        var files = new Dictionary<string, List<StoryRow>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            files[_csvService.GetSectionCsvPath(chapter, group.Key)] = group.Select(item => item.Row).ToList();
        }

        if (files.Count == 0)
        {
            files[_csvService.GetChapterCsvPath(chapter)] = [CreateEmptyRow()];
        }

        ExportTransactionally(chapter, files);
        return files.Keys.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// 把这一章的行导出成 CSV，**内容没变的文件一个字节都不写**。
    ///
    /// <para><b>为什么是"逐字节比内容"而不是"文件在不在"</b>：只判存在性的话，
    /// 一旦判断逻辑走偏就会变成"以为没变化、其实什么都没写"—— 那个坑踩过，代价是
    /// 整章索引和表对不上。这里比的是**拼出来的文本和磁盘上那份是否完全相同**：
    /// 相同才放过，任何一个字符不同就照常走事务替换。所以跳过永远是安全的，
    /// 最坏情况只是白读一次文件。</para>
    ///
    /// <para>以前每次同步都把 73 个 CSV 全量重写（写 staged → 读回校验 → 备份 →
    /// 覆盖 → 删事务目录），明明内容没变，mtime 却全被刷新。</para>
    /// </summary>
    private void ExportTransactionally(ChapterInfo chapter, IReadOnlyDictionary<string, List<StoryRow>> files)
    {
        var desired = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in files)
        {
            desired[pair.Key] = _csvService.BuildCsvText(pair.Value);
        }

        var changed = desired
            .Where(pair => !File.Exists(pair.Key) ||
                           !string.Equals(File.ReadAllText(pair.Key), pair.Value, StringComparison.Ordinal))
            .ToList();

        // 不在这次导出范围内的小节文件（章节从小节数 3 减到 2）要清掉。
        var stale = _csvService.GetLocalSectionCsvPaths(chapter)
            .Select(file => file.Path)
            .Where(File.Exists)
            .Where(path => !desired.ContainsKey(path))
            .ToList();

        if (changed.Count == 0 && stale.Count == 0)
        {
            // 全都没变：不建事务目录、不写 staged、不动 mtime。
            return;
        }

        var transactionRoot = Path.Combine(chapter.Path, ".story-csv-export-transaction");
        var stagedDirectory = Path.Combine(transactionRoot, "staged");
        var backupDirectory = Path.Combine(transactionRoot, "backup");
        var markerPath = Path.Combine(transactionRoot, "commit.started");
        var targetListPath = Path.Combine(transactionRoot, "targets.txt");
        Directory.CreateDirectory(stagedDirectory);
        Directory.CreateDirectory(backupDirectory);

        var stagedNames = new List<string>();
        foreach (var pair in changed)
        {
            var targetName = Path.GetFileName(pair.Key);
            var stagedPath = Path.Combine(stagedDirectory, targetName);
            _csvService.WriteRows(stagedPath, files[pair.Key]);
            if (!_csvService.InspectCompatibility(stagedPath).IsCompatible ||
                _csvService.ReadRows(stagedPath).Count != files[pair.Key].Count)
            {
                throw new InvalidDataException($"同步前CSV校验失败：{targetName}");
            }

            stagedNames.Add(targetName);
        }

        // 只备份"会被覆盖或删除"的那几个。没变的文件不进备份、也不进 targets.txt ——
        // 这样回滚逻辑永远只管自己动过的东西。
        foreach (var pair in changed)
        {
            if (File.Exists(pair.Key))
            {
                File.Copy(pair.Key, Path.Combine(backupDirectory, Path.GetFileName(pair.Key)), true);
            }
        }

        foreach (var stalePath in stale)
        {
            File.Copy(stalePath, Path.Combine(backupDirectory, Path.GetFileName(stalePath)), true);
        }

        File.WriteAllLines(
            targetListPath,
            stagedNames
                .Concat(stale.Select(path => Path.GetFileName(path)))
                .Distinct(StringComparer.OrdinalIgnoreCase));
        File.WriteAllText(markerPath, DateTimeOffset.Now.ToString("O"));
        try
        {
            foreach (var stalePath in stale)
            {
                File.Delete(stalePath);
            }

            foreach (var targetName in stagedNames)
            {
                File.Move(Path.Combine(stagedDirectory, targetName), Path.Combine(chapter.Path, targetName), true);
            }

            Directory.Delete(transactionRoot, recursive: true);
        }
        catch
        {
            RestoreInterruptedExport(chapter, transactionRoot);
            throw;
        }
    }

    private void RecoverInterruptedExport(ChapterInfo chapter)
    {
        var transactionRoot = Path.Combine(chapter.Path, ".story-csv-export-transaction");
        if (!Directory.Exists(transactionRoot))
        {
            return;
        }

        if (File.Exists(Path.Combine(transactionRoot, "commit.started")))
        {
            RestoreInterruptedExport(chapter, transactionRoot);
        }
        else
        {
            Directory.Delete(transactionRoot, recursive: true);
        }
    }

    private static void RestoreInterruptedExport(ChapterInfo chapter, string transactionRoot)
    {
        var targetListPath = Path.Combine(transactionRoot, "targets.txt");
        if (File.Exists(targetListPath))
        {
            foreach (var targetName in File.ReadAllLines(targetListPath).Select(Path.GetFileName))
            {
                if (!string.IsNullOrWhiteSpace(targetName))
                {
                    File.Delete(Path.Combine(chapter.Path, targetName));
                }
            }
        }

        var backupDirectory = Path.Combine(transactionRoot, "backup");
        if (Directory.Exists(backupDirectory))
        {
            foreach (var backupPath in Directory.EnumerateFiles(backupDirectory))
            {
                File.Move(backupPath, Path.Combine(chapter.Path, Path.GetFileName(backupPath)), true);
            }
        }

        Directory.Delete(transactionRoot, recursive: true);
    }

    private static StoryRow CreateEmptyRow()
    {
        var row = new StoryRow();
        foreach (var column in StorySchema.Columns)
        {
            row.Set(column, StorySchema.NumericColumns.Contains(column) ? "0" : string.Empty);
        }

        row.Set("Name", "1");
        return row;
    }
}
