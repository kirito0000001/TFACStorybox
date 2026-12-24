using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

internal sealed class StoryDocumentRepository
{
    public const string DocumentFileName = "story.document.json";
    private const int CurrentSchemaVersion = 3;
    private readonly JsonSerializerOptions _jsonOptions;

    public StoryDocumentRepository(JsonSerializerOptions jsonOptions)
    {
        _jsonOptions = new JsonSerializerOptions(jsonOptions)
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };
    }

    public string GetDocumentPath(ChapterInfo chapter)
    {
        return Path.Combine(chapter.Path, DocumentFileName);
    }

    public bool Exists(ChapterInfo chapter)
    {
        return File.Exists(GetDocumentPath(chapter));
    }

    public StoryDocument Load(ChapterInfo chapter)
    {
        var path = GetDocumentPath(chapter);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("章节还没有新版 StoryDocument。", path);
        }

        var state = JsonSerializer.Deserialize<StoryDocumentFile>(File.ReadAllText(path), _jsonOptions)
            ?? throw new InvalidDataException($"StoryDocument 无法解析：{path}");
        Validate(state, chapter, path);
        var document = CreateDocument(state, out var repairedStableIdCount);
        if (repairedStableIdCount > 0)
        {
            RepairStableIdsOnDisk(chapter, state, document, path, repairedStableIdCount);
        }

        return document;
    }

    public void UpdateChapterCode(ChapterInfo chapter)
    {
        var path = GetDocumentPath(chapter);
        var state = JsonSerializer.Deserialize<StoryDocumentFile>(File.ReadAllText(path), _jsonOptions)
            ?? throw new InvalidDataException($"StoryDocument 无法解析：{path}");
        state.ChapterCode = chapter.Code;
        state.SavedAt = DateTimeOffset.Now;
        SaveFile(path, state);
    }

    public StoryDocumentFile CreateFile(ChapterInfo chapter, StoryDocument document)
    {
        var state = new StoryDocumentFile
        {
            SchemaVersion = CurrentSchemaVersion,
            ChapterCode = chapter.Code,
            SavedAt = DateTimeOffset.Now,
            ChoiceNotes = document.ChoiceNotes.Clone(),
            BranchRoutes = document.BranchRoutes.Select(route => route with { }).ToList(),
            CustomBranchSectionFirstRowIds = document.CustomBranchSectionFirstRowIds.ToList()
        };
        StoryDocumentSectionFile? currentSection = null;
        var previousSection = -1;
        foreach (var row in document.Rows)
        {
            var section = document.RowSections.TryGetValue(row.Get("Name"), out var mappedSection)
                ? Math.Max(1, mappedSection)
                : 1;
            if (currentSection is null || section != previousSection)
            {
                currentSection = new StoryDocumentSectionFile { Number = state.Sections.Count + 1 };
                state.Sections.Add(currentSection);
                previousSection = section;
            }

            var line = new StoryDocumentLineFile { StableId = row.StableId };
            foreach (var column in StorySchema.Columns.Where(column => column != "Name"))
            {
                line.Cells[column] = row.Get(column);
            }

            foreach (var pair in row.AssetIdentities)
            {
                line.AssetIdentities[pair.Key] = pair.Value;
            }

            currentSection.Lines.Add(line);
        }

        if (state.Sections.Count == 0)
        {
            state.Sections.Add(new StoryDocumentSectionFile { Number = 1 });
        }

        return state;
    }

    public void Save(ChapterInfo chapter, StoryDocument document)
    {
        SaveFile(GetDocumentPath(chapter), CreateFile(chapter, document));
    }

    public Task SaveFileAsync(
        ChapterInfo chapter,
        StoryDocumentFile state,
        CancellationToken cancellationToken = default)
    {
        return SaveFileAsync(GetDocumentPath(chapter), state, cancellationToken);
    }

    private StoryDocument CreateDocument(StoryDocumentFile state, out int repairedStableIdCount)
    {
        repairedStableIdCount = 0;
        var document = new StoryDocument();
        document.ChoiceNotes = state.ChoiceNotes?.Clone() ?? new StoryChoiceNoteState();
        document.BranchRoutes.AddRange((state.BranchRoutes ?? []).Select(route => route with { }));
        document.CustomBranchSectionFirstRowIds.UnionWith(state.CustomBranchSectionFirstRowIds ?? []);
        var assignedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowOrdinal = 0;
        foreach (var section in state.Sections)
        {
            foreach (var line in section.Lines)
            {
                var stableId = line.StableId;
                if (!Guid.TryParseExact(stableId, "N", out _) || !assignedIds.Add(stableId))
                {
                    // 缺失 / 非法 / 重复的 StableId：按章节 + 行序生成固定 ID。
                    // 不能再每次 Load 都换一个 Guid.NewGuid() —— 那样同一条老数据
                    // 两次读取的 ID 不同，按 StableId 定位 / 保存 / 备注都会对不上。
                    stableId = CreateRepairedStableId(state.ChapterCode, rowOrdinal, assignedIds);
                    repairedStableIdCount++;
                }

                var row = new StoryRow { StableId = stableId };
                foreach (var column in StorySchema.Columns)
                {
                    row.Set(column, StorySchema.NumericColumns.Contains(column) ? "0" : string.Empty);
                }

                foreach (var pair in line.Cells)
                {
                    if (StorySchema.Columns.Contains(pair.Key, StringComparer.Ordinal))
                    {
                        row.Set(pair.Key, pair.Value ?? string.Empty);
                    }
                }

                foreach (var pair in line.AssetIdentities)
                {
                    if (StorySchema.Columns.Contains(pair.Key, StringComparer.Ordinal) &&
                        !string.IsNullOrWhiteSpace(pair.Value))
                    {
                        row.AssetIdentities[pair.Key] = pair.Value;
                    }
                }

                row.Set("Name", (document.Rows.Count + 1).ToString());
                document.Rows.Add(row);
                document.RowSections[row.Get("Name")] = Math.Max(1, section.Number);
                rowOrdinal++;
            }
        }

        if (document.Rows.Count == 0)
        {
            return StoryDocument.CreateEmpty();
        }

        return document;
    }

    /// <summary>
    /// 给老数据里缺失 / 非法 / 重复的 StableId 生成一个**固定**的 32 位 ID：
    /// 同章节 + 同一行序 + 同一次尝试永远得到同一个值。这样即使补写盘失败，
    /// 之后每次 Load 也会得到同一批 ID（重复读取不再漂移）；补写成功后更是永久固定。
    /// </summary>
    private static string CreateRepairedStableId(
        string chapterCode,
        int rowOrdinal,
        HashSet<string> assignedIds)
    {
        for (var attempt = 0; ; attempt++)
        {
            var seed = $"{chapterCode}\u001f{rowOrdinal}\u001f{attempt}";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
            var id = new Guid(hash.AsSpan(0, 16)).ToString("N");
            if (assignedIds.Add(id))
            {
                return id;
            }
        }
    }

    /// <summary>
    /// 把刚补齐的 StableId 原样写回磁盘（只改 `StableId` 字段，保留原有 Sections / Cells）。
    /// 写回失败不让读取失败：上面生成的 ID 是固定的，内存和后续每次 Load 仍一致，
    /// 等下一次正常保存时就会把所有行 ID 落盘。
    /// </summary>
    private void RepairStableIdsOnDisk(
        ChapterInfo chapter,
        StoryDocumentFile state,
        StoryDocument document,
        string path,
        int repairedCount)
    {
        try
        {
            var rowIndex = 0;
            foreach (var section in state.Sections)
            {
                foreach (var line in section.Lines)
                {
                    if (rowIndex >= document.Rows.Count)
                    {
                        break;
                    }

                    line.StableId = document.Rows[rowIndex].StableId;
                    rowIndex++;
                }

                if (rowIndex >= document.Rows.Count)
                {
                    break;
                }
            }

            SaveFile(path, state);
            ToolboxLog.Info(
                $"[文档] {chapter.Code} 有 {repairedCount} 行 StableId 缺失 / 非法 / 重复，已按固定规则补齐并写回。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn(
                $"[文档] {chapter.Code} 的 StableId 补齐结果写回失败，本次只在内存使用；重复加载仍按同一规则得到同一批 ID。",
                error);
        }
    }

    private void SaveFile(string path, StoryDocumentFile state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tempPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(state, _jsonOptions));
            File.Move(tempPath, path, true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    private async Task SaveFileAsync(string path, StoryDocumentFile state, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tempPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                             tempPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             64 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, state, _jsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, path, true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    private static void Validate(StoryDocumentFile state, ChapterInfo chapter, string path)
    {
        if (state.SchemaVersion is < 1 or > CurrentSchemaVersion)
        {
            throw new InvalidDataException($"StoryDocument 版本不受支持：{state.SchemaVersion}，文件：{path}");
        }

        if (!string.Equals(state.ChapterCode, chapter.Code, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"StoryDocument 章节代码不匹配：{state.ChapterCode} != {chapter.Code}");
        }
    }
}
