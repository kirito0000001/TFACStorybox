using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

internal sealed class ProjectTextDataService
{
    private const string ToolsFolderName = "Tools";
    private const string VoiceMapFileName = "story.voice-map.json";
    private const string LocalizationFileName = "story.localization.json";

    private readonly StoryDocumentRepository _storyDocumentRepository;
    private readonly JsonSerializerOptions _jsonOptions;

    public ProjectTextDataService(
        StoryDocumentRepository storyDocumentRepository,
        JsonSerializerOptions jsonOptions)
    {
        _storyDocumentRepository = storyDocumentRepository;
        _jsonOptions = jsonOptions;
    }

    public List<ProjectTextRow> LoadTextRows(ProjectInfo project, IEnumerable<ChapterInfo> chapters)
    {
        var orderedChapters = chapters
            .OrderBy(chapter => chapter, new ChapterCodeComparer(project.Code))
            .ToList();
        if (orderedChapters.Count == 0)
        {
            return [];
        }

        // 章节之间互不依赖，读盘与解析并行执行；每章独立捕获异常，最后按章节顺序汇总。
        // 某章失败仍像原先顺序读取那样抛出第一个失败（不返回半截行）。
        var perChapterRows = new List<ProjectTextRow>?[orderedChapters.Count];
        var failures = new Exception?[orderedChapters.Count];
        Parallel.For(0, orderedChapters.Count, index =>
        {
            try
            {
                perChapterRows[index] = LoadChapterTextRows(orderedChapters[index]);
            }
            catch (Exception error)
            {
                failures[index] = error;
            }
        });

        var rows = new List<ProjectTextRow>();
        for (var index = 0; index < orderedChapters.Count; index++)
        {
            if (failures[index] is { } failure)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            if (perChapterRows[index] is { } chapterRows)
            {
                rows.AddRange(chapterRows);
            }
        }

        return rows;
    }

    private List<ProjectTextRow> LoadChapterTextRows(ChapterInfo chapter)
    {
        var rows = new List<ProjectTextRow>();
        var document = _storyDocumentRepository.Load(chapter);
        for (var i = 0; i < document.Rows.Count; i++)
        {
            var row = document.Rows[i];
            var text = row.Get("Tesxt");
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var rowName = string.IsNullOrWhiteSpace(row.Get("Name"))
                ? StoryCsvService.CreateRowName(i)
                : row.Get("Name");
            var section = document.RowSections.TryGetValue(rowName, out var mappedSection)
                ? mappedSection
                : 1;
            rows.Add(new ProjectTextRow(
                BuildStableTextRowId(chapter.Code, row.StableId),
                row.StableId,
                chapter.Code,
                chapter.Name,
                section,
                rowName,
                text,
                row.Get("TalkChar")));
        }

        return rows;
    }

    public static int CountStoryCharacters(IEnumerable<ProjectTextRow> rows)
    {
        return rows.Sum(row => CountStoryTextCharacters(row.Text));
    }

    private static int CountStoryTextCharacters(string text)
    {
        return string.IsNullOrEmpty(text)
            ? 0
            : text.Count(character => !char.IsWhiteSpace(character));
    }

    public ProjectVoiceMapState ReadVoiceMap(ProjectInfo project)
    {
        var storedState = ReadJson<ProjectVoiceMapState>(GetVoiceMapPath(project)) ?? new ProjectVoiceMapState();
        return ResolveVoiceMapPaths(project, storedState);
    }

    public void WriteVoiceMap(ProjectInfo project, ProjectVoiceMapState state)
    {
        WriteJson(GetVoiceMapPath(project), CreatePortableVoiceMap(project, state));
    }

    private static ProjectVoiceMapState ResolveVoiceMapPaths(ProjectInfo project, ProjectVoiceMapState storedState)
    {
        var resolvedState = new ProjectVoiceMapState();
        foreach (var (rowId, language, path) in storedState.EnumeratePaths())
        {
            resolvedState.SetPath(
                rowId,
                language,
                string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)
                    ? path
                    : Path.GetFullPath(Path.Combine(project.Path, path)));
        }

        return resolvedState;
    }

    private static ProjectVoiceMapState CreatePortableVoiceMap(ProjectInfo project, ProjectVoiceMapState state)
    {
        var portableState = new ProjectVoiceMapState();
        var projectRoot = Path.GetFullPath(project.Path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var projectPrefix = projectRoot + Path.DirectorySeparatorChar;

        foreach (var (rowId, language, path) in state.EnumeratePaths())
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(path);
            // 项目内的文件存相对路径（换机器 / 换工作区还能用），项目外的保持绝对路径。
            portableState.SetPath(
                rowId,
                language,
                fullPath.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase)
                    ? Path.GetRelativePath(project.Path, fullPath)
                    : path);
        }

        return portableState;
    }

    public ProjectLocalizationState ReadLocalization(ProjectInfo project)
    {
        return ReadJson<ProjectLocalizationState>(GetLocalizationPath(project)) ?? new ProjectLocalizationState();
    }

    public void WriteLocalization(ProjectInfo project, ProjectLocalizationState state)
    {
        WriteJson(GetLocalizationPath(project), state);
    }

    public static string BuildExportRowKey(string chapterCode, int section, string rowName)
    {
        return $"{chapterCode}#{Math.Max(1, section)}#{rowName}";
    }

    public static string BuildStableTextRowId(string chapterCode, string stableRowId)
    {
        return $"{chapterCode}#id#{stableRowId}";
    }

    private static string GetVoiceMapPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, VoiceMapFileName);
    }

    private static string GetLocalizationPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, LocalizationFileName);
    }

    private T? ReadJson<T>(string path)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"读取文本数据失败，按空数据处理：{path}", error);
            return default;
        }
    }

    private void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tempPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(value, _jsonOptions));
            File.Move(tempPath, path, true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
