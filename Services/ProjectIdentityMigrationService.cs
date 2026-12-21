using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 项目英文代号 / 中文代号改动时的数据迁移。
///
/// <para>【英文代号】不是只改 meta：章节代号前缀、章节文件夹与文档代号、
/// 语音映射键和路径、本地化键、语音设置的章节说话人键、TODO 备注、认领记录、
/// 浏览位置、完成度阶段目标，以及语音/原始件目录都要一起换，否则改完会静默失联。</para>
///
/// <para>【中文代号】只改项目文件夹名；项目里的数据全是相对路径，跟着文件夹走。</para>
///
/// <para>【失败回滚】英文代号迁移前由 <see cref="IdentityMigrationRollbackBackup"/> 快照
/// Chapters 与受影响的 Tools 文件，并记录路径移动；迁移抛错时反向移动并恢复快照。</para>
/// </summary>
internal sealed class ProjectIdentityMigrationService
{
    private readonly ProjectWorkspaceService _projectWorkspaceService;
    private readonly StoryDocumentRepository _storyDocumentRepository;
    private readonly ProjectTextDataService _projectTextDataService;
    private readonly ProjectViewStateService _projectViewStateService;
    private readonly StoryCsvService _storyCsvService = new();
    private readonly VoiceTrackSettingsStore _voiceTrackSettingsStore = new();
    private readonly ChapterClaimService _chapterClaimService = new();

    /// <summary>英文代号迁移会改写的 Tools 数据文件（相对项目根）；失败时按快照恢复。</summary>
    private static readonly string[] IdentityMetadataRelativePaths =
    [
        "Tools/project.meta.json",
        "Tools/story.voice-map.json",
        "Tools/story.localization.json",
        "Tools/voice.settings.json",
        "Tools/claims.json",
        "Tools/story-todos.json",
        "Tools/last-view.json"
    ];

    public ProjectIdentityMigrationService(
        ProjectWorkspaceService projectWorkspaceService,
        StoryDocumentRepository storyDocumentRepository,
        ProjectTextDataService projectTextDataService,
        ProjectViewStateService projectViewStateService)
    {
        _projectWorkspaceService = projectWorkspaceService;
        _storyDocumentRepository = storyDocumentRepository;
        _projectTextDataService = projectTextDataService;
        _projectViewStateService = projectViewStateService;
    }

    /// <summary>改项目中文代号（文件夹跟着改名）。</summary>
    public ProjectInfo RenameProjectName(string projectRootPath, ProjectInfo project, string newName)
    {
        var trimmed = newName.Trim();
        if (string.Equals(project.Name, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return project;
        }

        return _projectWorkspaceService.UpdateProjectInfo(projectRootPath, project, trimmed, project.Code);
    }

    /// <summary>改项目英文代号：章节代号前缀与所有带章节代号的索引一起迁移。</summary>
    public ProjectInfo ChangeProjectCode(string projectRootPath, ProjectInfo project, string newCode)
    {
        var targetCode = newCode.Trim();
        if (string.Equals(project.Code, targetCode, StringComparison.OrdinalIgnoreCase))
        {
            return project;
        }

        var oldChapters = _projectWorkspaceService.GetChapters(project)
            .OrderBy(chapter => chapter.Code, NaturalSortComparer.Instance)
            .ToList();
        var chapterCodeMap = BuildChapterCodeMap(oldChapters, project.Code, targetCode);
        ValidateChapterCodeTargets(project, oldChapters, chapterCodeMap);

        // 旧章节导出的 CSV 在章节目录改名后按旧名字挪进回收站；先记下名字。
        IdentityMigrationRollbackBackup? backup = null;
        var moves = new List<IdentityPathMove>();
        try
        {
            // 动手前备份小数据与路径移动日志：任何一步失败都尽量回到修改前。
            backup = IdentityMigrationRollbackBackup.Create(project.Path, IdentityMetadataRelativePaths);

            var oldExportNames = oldChapters.ToDictionary(
                chapter => chapter.Code,
                chapter => _storyCsvService.GetLocalSectionCsvPaths(chapter)
                    .Select(file => Path.GetFileName(file.Path))
                    .ToList(),
                StringComparer.OrdinalIgnoreCase);

            var updatedProject = _projectWorkspaceService.UpdateProjectInfo(
                projectRootPath,
                project,
                project.Name,
                targetCode);
            _projectWorkspaceService.UpdateChapterProjectCodePrefix(updatedProject.Path, project.Code, targetCode);

            var newChapters = _projectWorkspaceService.GetChapters(updatedProject)
                .OrderBy(chapter => chapter.Code, NaturalSortComparer.Instance)
                .ToList();
            var newCodeToOldCode = chapterCodeMap.ToDictionary(
                pair => pair.Value,
                pair => pair.Key,
                StringComparer.OrdinalIgnoreCase);
            foreach (var chapter in newChapters)
            {
                if (_storyDocumentRepository.Exists(chapter))
                {
                    _storyDocumentRepository.UpdateChapterCode(chapter);
                }

                if (newCodeToOldCode.TryGetValue(chapter.Code, out var oldCode) &&
                    oldExportNames.TryGetValue(oldCode, out var exportNames))
                {
                    foreach (var exportName in exportNames)
                    {
                        var stalePath = Path.Combine(chapter.Path, exportName);
                        if (File.Exists(stalePath))
                        {
                            RecycleBinUtility.DeleteFile(stalePath);
                        }
                    }
                }
            }

            MoveChapterVoiceFolders(updatedProject, oldChapters, chapterCodeMap, moves);
            RenameDerivedCacheFiles(updatedProject, oldChapters, chapterCodeMap, moves);
            RemapVoiceMap(updatedProject, chapterCodeMap);
            RemapLocalization(updatedProject, chapterCodeMap);
            RemapVoiceSettings(updatedProject, chapterCodeMap);
            RemapStoryTodos(updatedProject, chapterCodeMap);
            _chapterClaimService.RemapChapterCodes(updatedProject.Path, chapterCodeMap);
            RemapProjectViewState(updatedProject, chapterCodeMap);
            RemapCompletionChapterCodes(updatedProject, chapterCodeMap);

            return _projectWorkspaceService.ReadProjectInfo(updatedProject.Path);
        }
        catch (Exception error)
        {
            if (backup is null)
            {
                throw;
            }

            var restoreError = backup.Restore(moves, _projectViewStateService.Invalidate);
            if (restoreError is not null)
            {
                ToolboxLog.Error($"项目英文代号迁移失败且回滚不完整：{restoreError}", error);
                throw new IOException($"{error.Message}\n{restoreError}", error);
            }

            ToolboxLog.Warn($"项目英文代号迁移失败，已回滚到修改前：{error.Message}", error);
            throw;
        }
        finally
        {
            backup?.Dispose();
        }
    }

    /// <summary>只做目标冲突预检（不写盘）：第二次确认前调用，避免确认完才发现章节/语音目录撞名。</summary>
    public void ValidateProjectCodeChange(ProjectInfo project, string newCode)
    {
        var targetCode = newCode.Trim();
        if (string.Equals(project.Code, targetCode, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var chapters = _projectWorkspaceService.GetChapters(project)
            .OrderBy(chapter => chapter.Code, NaturalSortComparer.Instance)
            .ToList();
        var chapterCodeMap = BuildChapterCodeMap(chapters, project.Code, targetCode);
        ValidateChapterCodeTargets(project, chapters, chapterCodeMap);
    }

    private static Dictionary<string, string> BuildChapterCodeMap(
        IReadOnlyList<ChapterInfo> chapters,
        string oldProjectCode,
        string newProjectCode)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chapter in chapters)
        {
            var newCode = ProjectWorkspaceService.ReplaceChapterProjectCode(
                chapter.Code,
                oldProjectCode,
                newProjectCode);
            if (map.Values.Any(existing => string.Equals(existing, newCode, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"章节代号同步后出现重复代号：{newCode}");
            }

            map[chapter.Code] = newCode;
        }

        return map;
    }

    /// <summary>动文件前先查目标：章节文件夹、语音目录、语音原始件目录都不能撞名。</summary>
    private static void ValidateChapterCodeTargets(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var voiceRoot = WorkspacePathUtility.GetProjectVoiceFolderPath(project);
        var originalsRoot = WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(project, "语音");
        foreach (var chapter in chapters)
        {
            if (!chapterCodeMap.TryGetValue(chapter.Code, out var newCode) ||
                string.Equals(chapter.Code, newCode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var targetChapterFolder = Path.Combine(
                WorkspacePathUtility.GetChaptersFolderPath(project),
                TextUtility.SanitizeCharacterFolderName(newCode));
            if (!FileSystemUtility.PathsEqual(chapter.Path, targetChapterFolder) &&
                Directory.Exists(targetChapterFolder))
            {
                throw new InvalidOperationException($"章节代号同步目标已存在：{Path.GetFileName(targetChapterFolder)}");
            }

            EnsureFolderTargetFree(voiceRoot, chapter.Code, newCode, "语音目录同步目标已存在");
            EnsureFolderTargetFree(originalsRoot, chapter.Code, newCode, "语音原始件目录同步目标已存在");

            var oldLegacy = WorkspacePathUtility.GetLegacyProjectVoiceOriginalsFolderPath(project, chapter.Code);
            var newLegacy = WorkspacePathUtility.GetLegacyProjectVoiceOriginalsFolderPath(project, newCode);
            if (Directory.Exists(oldLegacy) &&
                !FileSystemUtility.PathsEqual(oldLegacy, newLegacy) &&
                Directory.Exists(newLegacy))
            {
                throw new InvalidOperationException($"语音原始件目录同步目标已存在：{Path.GetFileName(newLegacy)}");
            }
        }
    }

    private static void EnsureFolderTargetFree(string rootPath, string oldCode, string newCode, string message)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return;
        }

        var oldFolder = Path.Combine(rootPath, TextUtility.SanitizeCharacterFolderName(oldCode));
        var newFolder = Path.Combine(rootPath, TextUtility.SanitizeCharacterFolderName(newCode));
        if (FileSystemUtility.PathsEqual(oldFolder, newFolder))
        {
            return;
        }

        if (Directory.Exists(oldFolder) && Directory.Exists(newFolder))
        {
            throw new InvalidOperationException($"{message}：{Path.GetFileName(newFolder)}");
        }
    }

    private static void MoveChapterVoiceFolders(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        IReadOnlyDictionary<string, string> chapterCodeMap,
        List<IdentityPathMove> moves)
    {
        MoveSanitizedChapterFolders(
            WorkspacePathUtility.GetProjectVoiceFolderPath(project),
            chapters,
            chapterCodeMap,
            moves);
        MoveSanitizedChapterFolders(
            WorkspacePathUtility.GetProjectSourceArchiveCategoryFolderPath(project, "语音"),
            chapters,
            chapterCodeMap,
            moves);

        foreach (var chapter in chapters)
        {
            if (!chapterCodeMap.TryGetValue(chapter.Code, out var newCode) ||
                string.Equals(chapter.Code, newCode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            MoveFolderIfNeeded(
                WorkspacePathUtility.GetLegacyProjectVoiceOriginalsFolderPath(project, chapter.Code),
                WorkspacePathUtility.GetLegacyProjectVoiceOriginalsFolderPath(project, newCode),
                moves);
        }
    }

    private static void MoveSanitizedChapterFolders(
        string rootPath,
        IReadOnlyList<ChapterInfo> chapters,
        IReadOnlyDictionary<string, string> chapterCodeMap,
        List<IdentityPathMove> moves)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            return;
        }

        foreach (var chapter in chapters)
        {
            if (!chapterCodeMap.TryGetValue(chapter.Code, out var newCode) ||
                string.Equals(chapter.Code, newCode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            MoveFolderIfNeeded(
                Path.Combine(rootPath, TextUtility.SanitizeCharacterFolderName(chapter.Code)),
                Path.Combine(rootPath, TextUtility.SanitizeCharacterFolderName(newCode)),
                moves);
        }
    }

    private static void MoveFolderIfNeeded(string oldFolder, string newFolder, List<IdentityPathMove> moves)
    {
        if (!Directory.Exists(oldFolder) || FileSystemUtility.PathsEqual(oldFolder, newFolder))
        {
            return;
        }

        if (Directory.Exists(newFolder))
        {
            throw new InvalidOperationException($"目录同步目标已存在：{newFolder}");
        }

        Directory.Move(oldFolder, newFolder);
        moves.Add(new IdentityPathMove(oldFolder, newFolder, IsDirectory: true));
    }

    /// <summary>响度缓存与降噪标记的文件名带章节代号；留着旧名会让这些缓存全失效重算。</summary>
    private static void RenameDerivedCacheFiles(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        IReadOnlyDictionary<string, string> chapterCodeMap,
        List<IdentityPathMove> moves)
    {
        var folders = new[]
        {
            WorkspacePathUtility.GetProjectVoiceLoudnessFolderPath(project),
            WorkspacePathUtility.GetProjectDerivedDenoiseFolderPath(project)
        };
        foreach (var chapter in chapters)
        {
            if (!chapterCodeMap.TryGetValue(chapter.Code, out var newCode) ||
                string.Equals(chapter.Code, newCode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var folder in folders)
            {
                RenameCacheFiles(folder, chapter.Code, newCode, moves);
            }
        }
    }

    private static void RenameCacheFiles(
        string folder,
        string oldCode,
        string newCode,
        List<IdentityPathMove> moves)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        var oldPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            oldCode + "__",
            TextUtility.SanitizeCharacterFolderName(oldCode) + "__"
        };
        foreach (var filePath in Directory.EnumerateFiles(folder).ToList())
        {
            var fileName = Path.GetFileName(filePath);
            var matchedPrefix = oldPrefixes.FirstOrDefault(prefix =>
                fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (matchedPrefix is null)
            {
                continue;
            }

            var newPrefix = matchedPrefix == oldCode + "__"
                ? newCode + "__"
                : TextUtility.SanitizeCharacterFolderName(newCode) + "__";
            var targetPath = Path.Combine(folder, newPrefix + fileName[matchedPrefix.Length..]);
            if (!FileSystemUtility.PathsEqual(filePath, targetPath) && !File.Exists(targetPath))
            {
                File.Move(filePath, targetPath);
                moves.Add(new IdentityPathMove(filePath, targetPath, IsDirectory: false));
            }
        }
    }

    private void RemapVoiceMap(ProjectInfo project, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var state = _projectTextDataService.ReadVoiceMap(project);
        if (!state.EnumeratePaths().Any())
        {
            return;
        }

        var remapped = new ProjectVoiceMapState();
        foreach (var (rowId, language, path) in state.EnumeratePaths())
        {
            remapped.SetPath(
                RemapChapterPrefixedKey(rowId, chapterCodeMap),
                language,
                RemapVoiceFilePath(path, project, chapterCodeMap));
        }

        _projectTextDataService.WriteVoiceMap(project, remapped);
    }

    private void RemapLocalization(ProjectInfo project, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var state = _projectTextDataService.ReadLocalization(project);
        if (state.Languages is null || state.Languages.Count == 0)
        {
            return;
        }

        var remapped = new ProjectLocalizationState();
        foreach (var language in state.Languages)
        {
            var languageMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (language.Value is not null)
            {
                foreach (var entry in language.Value)
                {
                    languageMap[RemapChapterPrefixedKey(entry.Key, chapterCodeMap)] = entry.Value;
                }
            }

            remapped.Languages[language.Key] = languageMap;
        }

        _projectTextDataService.WriteLocalization(project, remapped);
    }

    private void RemapVoiceSettings(ProjectInfo project, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var settings = _voiceTrackSettingsStore.Read(project);
        if (settings.ChapterSpeakers is null || settings.ChapterSpeakers.Count == 0)
        {
            return;
        }

        var remapped = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in settings.ChapterSpeakers)
        {
            var key = RemapChapterCode(pair.Key, chapterCodeMap) ?? pair.Key;
            if (remapped.TryGetValue(key, out var existing))
            {
                foreach (var speaker in pair.Value)
                {
                    if (!existing.Contains(speaker, StringComparer.OrdinalIgnoreCase))
                    {
                        existing.Add(speaker);
                    }
                }
            }
            else
            {
                remapped[key] = pair.Value.ToList();
            }
        }

        settings.ChapterSpeakers = remapped;
        _voiceTrackSettingsStore.Write(project, settings);
    }

    private static void RemapStoryTodos(ProjectInfo project, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var notes = StoryTodoStore.Load(project.Path);
        if (notes.Count == 0)
        {
            return;
        }

        var remapped = notes
            .Select(note => chapterCodeMap.TryGetValue(note.ChapterCode, out var newCode)
                ? note with { ChapterCode = newCode }
                : note)
            .ToList();
        StoryTodoStore.Save(project.Path, remapped);
    }

    private void RemapProjectViewState(ProjectInfo project, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var path = ProjectViewStateService.GetPath(project);
        if (!File.Exists(path))
        {
            return;
        }

        var state = _projectViewStateService.Read(project);
        state.StoryChapterCode = RemapChapterCode(state.StoryChapterCode, chapterCodeMap);
        state.VoiceChapterCode = RemapChapterCode(state.VoiceChapterCode, chapterCodeMap);
        state.LocalizationChapterCode = RemapChapterCode(state.LocalizationChapterCode, chapterCodeMap);
        _projectViewStateService.Write(project, state);
    }

    private void RemapCompletionChapterCodes(ProjectInfo project, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var current = _projectWorkspaceService.ReadProjectInfo(project.Path);
        var completion = current.Completion;
        var remapped = completion with
        {
            StageChapterCode = RemapChapterCode(completion.StageChapterCode, chapterCodeMap),
            StageTargets = RemapKeyedDictionary(completion.StageTargets, chapterCodeMap),
            StageManualPercents = RemapKeyedDictionary(completion.StageManualPercents, chapterCodeMap)
        };
        _projectWorkspaceService.UpdateProjectCompletion(current, remapped);
    }

    private static string? RemapChapterCode(string? chapterCode, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        return !string.IsNullOrWhiteSpace(chapterCode) &&
               chapterCodeMap.TryGetValue(chapterCode, out var newCode)
            ? newCode
            : chapterCode;
    }

    private static string RemapChapterPrefixedKey(string key, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        if (string.IsNullOrEmpty(key))
        {
            return key;
        }

        var separatorIndex = key.IndexOf('#');
        var chapterCode = separatorIndex >= 0 ? key[..separatorIndex] : key;
        return chapterCodeMap.TryGetValue(chapterCode, out var newCode)
            ? newCode + key[chapterCode.Length..]
            : key;
    }

    private static string RemapVoiceFilePath(
        string path,
        ProjectInfo project,
        IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        var fullPath = Path.GetFullPath(path);
        var voiceRoot = Path.GetFullPath(WorkspacePathUtility.GetProjectVoiceFolderPath(project));
        foreach (var pair in chapterCodeMap)
        {
            if (string.Equals(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var oldPrefix = Path.Combine(voiceRoot, TextUtility.SanitizeCharacterFolderName(pair.Key))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var newFolder = Path.Combine(voiceRoot, TextUtility.SanitizeCharacterFolderName(pair.Value));
            return Path.Combine(newFolder, fullPath[oldPrefix.Length..]);
        }

        return path;
    }

    private static Dictionary<string, T> RemapKeyedDictionary<T>(
        Dictionary<string, T> source,
        IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var remapped = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in source)
        {
            var key = RemapChapterCode(pair.Key, chapterCodeMap) ?? pair.Key;
            remapped[key] = pair.Value;
        }

        return remapped;
    }
}
