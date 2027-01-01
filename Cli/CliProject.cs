using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal sealed class CliChapter
{
    public CliChapter(string code, string name, string folderPath)
    {
        Code = code;
        Name = name;
        FolderPath = folderPath;
    }

    public string Code { get; }

    public string Name { get; }

    public string FolderPath { get; }

    public string FolderName => Path.GetFileName(FolderPath);

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Name) || string.Equals(Name, Code, StringComparison.OrdinalIgnoreCase)
            ? Code
            : $"{Code}（{Name}）";
}

/// <summary>
/// CLI 的项目入口：只读项目元数据、章节、语音设置与文件锁。
/// 语音映射按需读取，避免只查格式时被坏掉的映射文件挡住。
/// </summary>
internal sealed class CliProject
{
    private static readonly JsonSerializerOptions MetaJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private CliProject(
        ProjectInfo info,
        IReadOnlyList<CliChapter> chapters,
        VoiceTrackSettings voiceSettings,
        HashSet<string> lockedFiles)
    {
        Info = info;
        Chapters = chapters;
        VoiceSettings = voiceSettings;
        LockedFiles = lockedFiles;
        VoiceMapStore = new CliVoiceMapStore(info.Path);
    }

    public ProjectInfo Info { get; }

    public string RootPath => Info.Path;

    public IReadOnlyList<CliChapter> Chapters { get; }

    public VoiceTrackSettings VoiceSettings { get; }

    public HashSet<string> LockedFiles { get; }

    public CliVoiceMapStore VoiceMapStore { get; }

    public static CliProject Load(string projectPath)
    {
        string root;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectPath));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliException("project_path_invalid", $"项目路径无效：{projectPath}\n{error.Message}");
        }

        if (!Directory.Exists(root))
        {
            throw new CliException("project_not_found", $"项目目录不存在：{root}");
        }

        var metaPath = Path.Combine(root, "Tools", "project.meta.json");
        if (!File.Exists(metaPath))
        {
            throw new CliException(
                "not_a_project",
                $"这不是可识别的项目目录（缺少 Tools/project.meta.json）：{root}");
        }

        ProjectMetaFile meta;
        try
        {
            meta = JsonSerializer.Deserialize<ProjectMetaFile>(File.ReadAllText(metaPath), MetaJsonOptions)
                   ?? new ProjectMetaFile();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw new CliException("project_meta_invalid", $"读取项目元数据失败：{metaPath}\n{error.Message}");
        }

        var folderName = Path.GetFileName(root);
        var projectName = string.IsNullOrWhiteSpace(meta.ProjectName) ? folderName : meta.ProjectName;
        var projectCode = string.IsNullOrWhiteSpace(meta.ProjectCode) ? folderName : meta.ProjectCode;
        var lastEditedAt = meta.LastEditedAt == default
            ? Directory.GetLastWriteTime(root)
            : meta.LastEditedAt;

        var info = new ProjectInfo(
            projectName,
            projectCode,
            folderName,
            root,
            null,
            string.IsNullOrWhiteSpace(meta.AssetLibraryName) ? "未关联素材库" : meta.AssetLibraryName,
            meta.AssetLibraryFolderName,
            lastEditedAt);

        var chapters = LoadChapters(root);
        var voiceSettings = new VoiceTrackSettingsStore().Read(info);
        var lockedFiles = new VoiceFileLockStore().Read(info);
        return new CliProject(info, chapters, voiceSettings, lockedFiles);
    }

    public CliChapter ResolveChapter(string value)
    {
        var input = value.Trim();
        var byCode = Chapters
            .Where(chapter => string.Equals(chapter.Code, input, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byCode.Count == 1)
        {
            return byCode[0];
        }

        if (byCode.Count > 1)
        {
            throw new CliException(
                "chapter_ambiguous",
                $"章节代号「{input}」匹配到多个章节：{string.Join("、", byCode.Select(chapter => chapter.FolderPath))}");
        }

        var byName = Chapters
            .Where(chapter =>
                string.Equals(chapter.Name, input, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(chapter.FolderName, input, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byName.Count == 1)
        {
            return byName[0];
        }

        var available = Chapters.Count == 0
            ? "（项目里还没有章节）"
            : string.Join("、", Chapters.Select(chapter => chapter.Code));
        throw new CliException("chapter_not_found", $"章节不存在：{input}。可用章节：{available}");
    }

    public string ResolveLanguage(string chapterCode, string value)
    {
        var input = value.Trim();
        var fromSettings = VoiceSettings.Languages
            .FirstOrDefault(language => string.Equals(language, input, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(fromSettings))
        {
            return fromSettings;
        }

        // 设置文件缺失或被改坏时，仍允许映射表 / 语音目录里真实存在的语种。
        var mapLanguages = VoiceMapStore.Load().GetLanguages();
        var fromMap = mapLanguages.FirstOrDefault(language =>
            string.Equals(language, input, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(fromMap))
        {
            return fromMap;
        }

        var folder = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(Info, chapterCode, input);
        if (Directory.Exists(folder))
        {
            return input;
        }

        var available = VoiceSettings.Languages
            .Concat(mapLanguages)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        throw new CliException(
            "language_not_found",
            $"语种不存在：{input}。可用语种：{(available.Count == 0 ? "（无）" : string.Join("、", available))}");
    }

    public bool IsLocked(string filePath)
    {
        try
        {
            return LockedFiles.Contains(Path.GetFullPath(filePath));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static List<CliChapter> LoadChapters(string root)
    {
        var chaptersRoot = Path.Combine(root, "Chapters");
        if (!Directory.Exists(chaptersRoot))
        {
            return [];
        }

        var chapters = new List<CliChapter>();
        foreach (var folder in Directory.EnumerateDirectories(chaptersRoot))
        {
            var folderName = Path.GetFileName(folder);
            var metaPath = Path.Combine(folder, "chapter.meta.json");
            var meta = new ChapterMetaFile();
            if (File.Exists(metaPath))
            {
                try
                {
                    meta = JsonSerializer.Deserialize<ChapterMetaFile>(File.ReadAllText(metaPath), MetaJsonOptions)
                           ?? new ChapterMetaFile();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
                {
                    ToolboxLog.Warn($"读取章节元数据失败，按目录名处理：{metaPath}", error);
                    meta = new ChapterMetaFile();
                }
            }

            var code = string.IsNullOrWhiteSpace(meta.ChapterCode) ? folderName : meta.ChapterCode;
            var name = string.IsNullOrWhiteSpace(meta.ChapterName) ? folderName : meta.ChapterName;
            chapters.Add(new CliChapter(code, name, folder));
        }

        chapters.Sort((left, right) => string.Compare(left.Code, right.Code, StringComparison.OrdinalIgnoreCase));
        return chapters;
    }

    private sealed class ProjectMetaFile
    {
        public ProjectMetaFile()
        {
        }

        public string? ProjectName { get; set; }

        public string? ProjectCode { get; set; }

        public string? AssetLibraryName { get; set; }

        public string? AssetLibraryFolderName { get; set; }

        public DateTime LastEditedAt { get; set; }
    }

    private sealed class ChapterMetaFile
    {
        public ChapterMetaFile()
        {
        }

        public string? ChapterName { get; set; }

        public string? ChapterCode { get; set; }
    }
}

/// <summary>
/// 某个章节 + 语种的语音工作区。只处理语音目录顶层的受支持音频文件；
/// 这是当前界面实际存放语音的形状，也方便 AI 精确指定范围。
/// </summary>
internal sealed class CliVoiceScope
{
    public CliVoiceScope(CliProject project, CliChapter chapter, string language)
    {
        Project = project;
        Chapter = chapter;
        Language = language;
        FolderPath = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(project.Info, chapter.Code, language);
    }

    public CliProject Project { get; }

    public CliChapter Chapter { get; }

    public string Language { get; }

    public string FolderPath { get; }

    public IReadOnlyList<string> SelectFiles(IReadOnlyList<string> requested)
    {
        if (requested.Count == 0)
        {
            if (!Directory.Exists(FolderPath))
            {
                return [];
            }

            return Directory
                .EnumerateFiles(FolderPath, "*.*", SearchOption.TopDirectoryOnly)
                .Where(path => VoiceAudioFormat.ImportableExtensions.Contains(
                    Path.GetExtension(path),
                    StringComparer.OrdinalIgnoreCase))
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var selected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in requested)
        {
            var candidate = Path.IsPathRooted(raw)
                ? Path.GetFullPath(raw)
                : Path.GetFullPath(Path.Combine(FolderPath, raw));

            if (!string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(candidate) ?? string.Empty),
                    Path.TrimEndingDirectorySeparator(FolderPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new CliException(
                    "file_outside_scope",
                    $"只能指定语音目录里顶层的文件：{raw}（目录：{FolderPath}）");
            }

            if (!File.Exists(candidate))
            {
                throw new CliException("file_not_found", $"语音文件不存在：{raw}");
            }

            var extension = Path.GetExtension(candidate);
            if (!VoiceAudioFormat.ImportableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                throw new CliException(
                    "file_type_unsupported",
                    $"不是受支持的语音文件：{Path.GetFileName(candidate)}（扩展名 {extension}）");
            }

            selected[candidate] = candidate;
        }

        return selected.Values
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>只处理 .wav 的命令（响度规整、去噪）用的选择器；顶层没有 wav 时返回空。</summary>
    public IReadOnlyList<string> SelectWavFiles(IReadOnlyList<string> requested)
    {
        if (requested.Count == 0)
        {
            if (!Directory.Exists(FolderPath))
            {
                return [];
            }

            return Directory
                .EnumerateFiles(FolderPath, "*.wav", SearchOption.TopDirectoryOnly)
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var files = SelectFiles(requested);
        var unsupported = files
            .Where(file => !string.Equals(Path.GetExtension(file), ".wav", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (unsupported.Count > 0)
        {
            throw new CliException(
                "file_type_unsupported",
                "这个命令只支持 .wav：" + string.Join("、", unsupported.Select(file => Path.GetFileName(file))));
        }

        return files;
    }
}
