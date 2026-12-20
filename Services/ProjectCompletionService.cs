using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 项目完成度的自动估算（只读磁盘，可放后台线程跑）。
///
/// <para>【口径】四个分项：剧情正文、素材引用、配音、本地化，权重依次 35 / 30 / 25 / 10。
/// 没有数据的项不参与，权重按剩下有数据的项重新归一；四项都没有数据时综合值为 null
/// （界面显示「暂无数据」，不是 0%）。</para>
///
/// <para>【局限】它只知道「已经存在的内容做完了多少」：台词填了多少、引用能不能对上、
/// 勾了有语音的台词配了多少、翻译填了多少。还没写的章节、还没做的美术它看不见 ——
/// 所以界面永远标「自动」，用户随时可以用手动值覆盖。</para>
/// </summary>
internal sealed class ProjectCompletionService
{
    public const int StoryWeight = 35;

    public const int AssetReferenceWeight = 30;

    public const int VoiceWeight = 25;

    public const int LocalizationWeight = 10;

    private readonly ProjectWorkspaceService _projectWorkspaceService;
    private readonly StoryDocumentRepository _storyDocumentRepository;
    private readonly ProjectTextDataService _projectTextDataService;
    private readonly ChapterRepairService _chapterRepairService;
    private readonly CharacterFilterService _characterFilterService = new();
    private readonly VoiceTrackSettingsStore _voiceTrackSettingsStore = new();
    private readonly JsonSerializerOptions _jsonOptions;

    public ProjectCompletionService(
        ProjectWorkspaceService projectWorkspaceService,
        StoryDocumentRepository storyDocumentRepository,
        ProjectTextDataService projectTextDataService,
        ChapterRepairService chapterRepairService,
        JsonSerializerOptions jsonOptions)
    {
        _projectWorkspaceService = projectWorkspaceService;
        _storyDocumentRepository = storyDocumentRepository;
        _projectTextDataService = projectTextDataService;
        _chapterRepairService = chapterRepairService;
        _jsonOptions = jsonOptions;
    }

    /// <summary>
    /// 估算一个项目的自动完成度。调用方负责在后台线程调用（会读全部章节与映射文件）。
    /// assetLibrary 为 null 时素材引用项没有数据（不参与综合值）。
    /// </summary>
    public ProjectCompletionEvaluation Evaluate(ProjectInfo project, AssetLibraryInfo? assetLibrary)
    {
        var loaded = LoadChapters(project);
        var voiceSettings = _voiceTrackSettingsStore.Read(project);
        var voiceMap = _projectTextDataService.ReadVoiceMap(project);
        var localization = _projectTextDataService.ReadLocalization(project);

        var components = new List<ProjectCompletionComponent>
        {
            BuildStoryComponent(loaded),
            BuildAssetReferenceComponent(project, assetLibrary, loaded),
            BuildVoiceComponent(loaded, voiceSettings, voiceMap),
            BuildLocalizationComponent(loaded, localization)
        };

        var active = components.Where(component => component.HasData).ToList();
        var activeWeight = active.Sum(component => component.Weight);
        double? autoPercent = null;
        if (active.Count > 0 && activeWeight > 0)
        {
            var weighted = active.Sum(component => component.Percent!.Value * component.Weight);
            autoPercent = Math.Clamp(weighted / activeWeight, 0, 100);
        }

        return new ProjectCompletionEvaluation(components, autoPercent);
    }

    private List<LoadedChapter> LoadChapters(ProjectInfo project)
    {
        var loaded = new List<LoadedChapter>();
        foreach (var chapter in _projectWorkspaceService.GetChapters(project)
                     .OrderBy(chapter => chapter.Code, StringComparer.OrdinalIgnoreCase))
        {
            if (!_storyDocumentRepository.Exists(chapter))
            {
                continue;
            }

            try
            {
                loaded.Add(new LoadedChapter(chapter, _storyDocumentRepository.Load(chapter)));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or JsonException)
            {
                // 某一章坏掉不该让整个估算失败：跳过它，其它章照常算。
                ToolboxLog.Warn($"自动估算完成度时跳过读不了的章节：{chapter.Code}", error);
            }
        }

        return loaded;
    }

    private static ProjectCompletionComponent BuildStoryComponent(IReadOnlyList<LoadedChapter> loaded)
    {
        var totalRows = 0;
        var textRows = 0;
        foreach (var item in loaded)
        {
            totalRows += item.Document.Rows.Count;
            textRows += item.Document.Rows.Count(row => !string.IsNullOrWhiteSpace(row.Get("Tesxt")));
        }

        if (totalRows == 0)
        {
            return new ProjectCompletionComponent("story", "剧情正文", StoryWeight, null, "还没有剧情行");
        }

        return new ProjectCompletionComponent(
            "story",
            "剧情正文",
            StoryWeight,
            textRows * 100d / totalRows,
            $"{textRows} / {totalRows} 行有正文");
    }

    /// <summary>
    /// 素材引用：复用「章节索引检查」同一套口径（背景 / BGM / 环境音 / 角色立绘层）。
    /// 没有任何索引问题就算这一行引用正常；有任意一条问题就不算。
    /// </summary>
    private ProjectCompletionComponent BuildAssetReferenceComponent(
        ProjectInfo project,
        AssetLibraryInfo? assetLibrary,
        IReadOnlyList<LoadedChapter> loaded)
    {
        if (assetLibrary is null)
        {
            return new ProjectCompletionComponent("assets", "素材引用", AssetReferenceWeight, null, "没有可用的素材库目录");
        }

        if (loaded.Sum(item => item.Document.Rows.Count) == 0)
        {
            return new ProjectCompletionComponent("assets", "素材引用", AssetReferenceWeight, null, "还没有可检查的剧情行");
        }

        try
        {
            var characters = new CharacterWorkspaceService(_jsonOptions).GetCharactersByCode(assetLibrary);
            var context = ChapterRepairService.BuildAssetContext(
                characters,
                ImageSetService.GetFilePaths(WorkspacePathUtility.GetBackgroundFolderPath(assetLibrary)).Count,
                AudioAssetService.GetFilePaths(WorkspacePathUtility.GetMusicFolderPath(assetLibrary)).Count,
                AudioAssetService.GetFilePaths(WorkspacePathUtility.GetAmbientSoundFolderPath(assetLibrary)).Count,
                _characterFilterService.Read(assetLibrary).Count);

            var issueRows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var checkedRows = 0;
            foreach (var item in loaded)
            {
                try
                {
                    var result = _chapterRepairService.Scan(project, item.Chapter, context, repair: false, progress: null);
                    checkedRows += item.Document.Rows.Count;
                    foreach (var issue in result.Issues)
                    {
                        issueRows.Add($"{issue.ChapterCode}#{issue.RowNumber}");
                    }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or JsonException)
                {
                    ToolboxLog.Warn($"自动估算完成度时跳过索引检查失败的章节：{item.Chapter.Code}", error);
                }
            }

            if (checkedRows == 0)
            {
                return new ProjectCompletionComponent("assets", "素材引用", AssetReferenceWeight, null, "索引检查没有可读的章节");
            }

            var badRows = Math.Min(issueRows.Count, checkedRows);
            var okRows = checkedRows - badRows;
            return new ProjectCompletionComponent(
                "assets",
                "素材引用",
                AssetReferenceWeight,
                okRows * 100d / checkedRows,
                $"{okRows} / {checkedRows} 行引用正常");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn("自动估算素材引用失败。", error);
            return new ProjectCompletionComponent("assets", "素材引用", AssetReferenceWeight, null, "素材目录读取失败");
        }
    }

    /// <summary>
    /// 配音：每语种看「需配音行」里有多少行有映射且 wav 真的存在，再按语种平均。
    /// 需配音行 = 有正文、且说话人命中该章「有语音」说话人列表的行。
    /// </summary>
    private static ProjectCompletionComponent BuildVoiceComponent(
        IReadOnlyList<LoadedChapter> loaded,
        VoiceTrackSettings settings,
        ProjectVoiceMapState voiceMap)
    {
        var neededRowIds = new List<string>();
        foreach (var item in loaded)
        {
            var voicedSpeakers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in settings.GetSpeakers(item.Chapter.Code))
            {
                var key = StorySpeakerService.NormalizeKey(raw);
                if (key.Length > 0)
                {
                    voicedSpeakers.Add(key);
                }
            }

            if (voicedSpeakers.Count == 0)
            {
                continue;
            }

            foreach (var row in item.Document.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.Get("Tesxt")))
                {
                    continue;
                }

                var speakerKey = StorySpeakerService.NormalizeKey(row.Get("TalkChar"));
                if (speakerKey.Length == 0 || !voicedSpeakers.Contains(speakerKey))
                {
                    continue;
                }

                neededRowIds.Add(ProjectTextDataService.BuildStableTextRowId(item.Chapter.Code, row.StableId));
            }
        }

        if (neededRowIds.Count == 0)
        {
            return new ProjectCompletionComponent(
                "voice",
                "配音",
                VoiceWeight,
                null,
                "没有需要配音的台词（还没有勾选有语音的说话人）");
        }

        var languages = settings.Languages is { Count: > 0 }
            ? settings.Languages
            : new List<string> { VoiceTrackSettings.DefaultLanguage };
        var details = new List<string>();
        var sum = 0d;
        foreach (var language in languages)
        {
            var found = neededRowIds.Count(rowId => VoiceFileExists(voiceMap.GetPath(rowId, language)));
            sum += found * 100d / neededRowIds.Count;
            details.Add($"{language} {found} / {neededRowIds.Count}");
        }

        return new ProjectCompletionComponent(
            "voice",
            "配音",
            VoiceWeight,
            sum / languages.Count,
            string.Join(" · ", details));
    }

    private static bool VoiceFileExists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            return File.Exists(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>本地化：每语种看「有正文行」里有多少行已填非空译文，再按语种平均。</summary>
    private static ProjectCompletionComponent BuildLocalizationComponent(
        IReadOnlyList<LoadedChapter> loaded,
        ProjectLocalizationState localization)
    {
        if (localization.Languages is null || localization.Languages.Count == 0)
        {
            return new ProjectCompletionComponent("localization", "本地化", LocalizationWeight, null, "还没有本地化语种");
        }

        var textRowIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in loaded)
        {
            foreach (var row in item.Document.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.Get("Tesxt")))
                {
                    continue;
                }

                textRowIds.Add(ProjectTextDataService.BuildStableTextRowId(item.Chapter.Code, row.StableId));
            }
        }

        if (textRowIds.Count == 0)
        {
            return new ProjectCompletionComponent("localization", "本地化", LocalizationWeight, null, "还没有有正文的剧情行");
        }

        var details = new List<string>();
        var sum = 0d;
        foreach (var pair in localization.Languages)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                continue;
            }

            var languageMap = pair.Value;
            var translated = languageMap is null
                ? 0
                : textRowIds.Count(rowId =>
                    languageMap.TryGetValue(rowId, out var text) && !string.IsNullOrWhiteSpace(text));
            sum += translated * 100d / textRowIds.Count;
            details.Add($"{pair.Key} {translated} / {textRowIds.Count}");
        }

        if (details.Count == 0)
        {
            return new ProjectCompletionComponent("localization", "本地化", LocalizationWeight, null, "还没有本地化语种");
        }

        return new ProjectCompletionComponent(
            "localization",
            "本地化",
            LocalizationWeight,
            sum / details.Count,
            string.Join(" · ", details));
    }

    private sealed record LoadedChapter(ChapterInfo Chapter, StoryDocument Document);
}
