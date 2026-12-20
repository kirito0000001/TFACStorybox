using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 项目完成度的自动估算（只读磁盘，可放后台线程跑）。
///
/// <para>【口径】四个分项：剧情字数（35）、素材数量 / 素材新增（30）、配音（25）、本地化（10）。
/// 每个分项都按「目标数字」算达成率，达成率最高 100%（超出目标只拿满该项权重）；
/// 没有填目标的项不参与，权重按剩下有数据的项重新归一；全都没有目标时综合值为 null
/// （界面显示「暂无数据」，不是 0%）。</para>
///
/// <para>【完结型与持续更新型】完结型用项目目标，素材数量按项目当前总量算；
/// 持续更新型用选中的章节 + 该章自己的目标，素材按「本章首次引用（前面章节都没引用过）」算新增。</para>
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
    private readonly VoiceTrackSettingsStore _voiceTrackSettingsStore = new();
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly object _evaluateGate = new();

    public ProjectCompletionService(
        ProjectWorkspaceService projectWorkspaceService,
        StoryDocumentRepository storyDocumentRepository,
        ProjectTextDataService projectTextDataService,
        JsonSerializerOptions jsonOptions)
    {
        _projectWorkspaceService = projectWorkspaceService;
        _storyDocumentRepository = storyDocumentRepository;
        _projectTextDataService = projectTextDataService;
        _jsonOptions = jsonOptions;
    }

    /// <summary>
    /// 估算完成度。<paramref name="settingsOverride"/> 非空时按它算（弹窗里改设置时预览用），
    /// 不读项目里旧的目标。调用方负责在后台线程调用。
    /// </summary>
    public ProjectCompletionEvaluation Evaluate(
        ProjectInfo project,
        AssetLibraryInfo? assetLibrary,
        ProjectCompletionSettings? settingsOverride = null)
    {
        // 后台刷新与弹窗实时预览可能同时进来：串行化，避免函数表 / 素材扫描的静态缓存并发读写。
        lock (_evaluateGate)
        {
            return EvaluateCore(project, assetLibrary, settingsOverride);
        }
    }

    private ProjectCompletionEvaluation EvaluateCore(
        ProjectInfo project,
        AssetLibraryInfo? assetLibrary,
        ProjectCompletionSettings? settingsOverride)
    {
        var completion = (settingsOverride ?? project.Completion ?? new ProjectCompletionSettings()).Normalize();
        var allChapters = LoadChapters(project);
        var voiceSettings = _voiceTrackSettingsStore.Read(project);
        var voiceMap = _projectTextDataService.ReadVoiceMap(project);
        var localization = _projectTextDataService.ReadLocalization(project);

        if (completion.IsOngoing && string.IsNullOrWhiteSpace(completion.StageChapterCode))
        {
            return BuildMissingStageEvaluation();
        }

        var targets = completion.Targets;
        IReadOnlyList<LoadedChapter> scope = allChapters;
        if (completion.IsOngoing)
        {
            var stageChapterCode = completion.StageChapterCode!;
            targets = completion.StageTargets.TryGetValue(stageChapterCode, out var stageTargets)
                ? stageTargets
                : new ProjectCompletionTargets();
            scope = allChapters
                .Where(item => string.Equals(item.Chapter.Code, stageChapterCode, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var components = new List<ProjectCompletionComponent>
        {
            BuildStoryComponent(scope, targets.WordCount),
            BuildAssetComponent(project, assetLibrary, allChapters, targets, completion.IsOngoing, completion.StageChapterCode),
            BuildVoiceComponent(scope, targets.VoicePercent, voiceSettings, voiceMap),
            BuildLocalizationComponent(scope, targets.LocalizationCount, localization)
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
                     .OrderBy(chapter => chapter.Code, NaturalSortComparer.Instance))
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

    private static ProjectCompletionComponent BuildStoryComponent(
        IReadOnlyList<LoadedChapter> scope,
        int? targetWordCount)
    {
        if (targetWordCount is not > 0)
        {
            return new ProjectCompletionComponent("story", "剧情字数", StoryWeight, null, "还没有设置字数目标");
        }

        var actual = 0;
        foreach (var item in scope)
        {
            foreach (var row in item.Document.Rows)
            {
                actual += CountTextCharacters(row.Get("Tesxt"));
            }
        }

        var percent = Math.Clamp(actual * 100d / targetWordCount.Value, 0, 100);
        return new ProjectCompletionComponent(
            "story",
            "剧情字数",
            StoryWeight,
            percent,
            $"{FormatNumber(actual)} / {FormatNumber(targetWordCount.Value)} 字");
    }

    private ProjectCompletionComponent BuildAssetComponent(
        ProjectInfo project,
        AssetLibraryInfo? assetLibrary,
        IReadOnlyList<LoadedChapter> allChapters,
        ProjectCompletionTargets targets,
        bool ongoing,
        string? stageChapterCode)
    {
        var label = ongoing ? "素材新增" : "素材数量";
        var hasTarget = targets.BackgroundCount is > 0 ||
                        targets.CharacterCount is > 0 ||
                        targets.MusicCount is > 0 ||
                        targets.SoundEffectCount is > 0;
        if (!hasTarget)
        {
            return new ProjectCompletionComponent("assets", label, AssetReferenceWeight, null, "还没有设置素材目标");
        }

        if (assetLibrary is null)
        {
            return new ProjectCompletionComponent("assets", label, AssetReferenceWeight, null, "没有可用的素材库目录");
        }

        try
        {
            var backgroundPaths = ImageSetService.GetFilePaths(WorkspacePathUtility.GetBackgroundFolderPath(assetLibrary));
            var musicPaths = AudioAssetService.GetFilePaths(WorkspacePathUtility.GetMusicFolderPath(assetLibrary));
            var ambientPaths = AudioAssetService.GetFilePaths(WorkspacePathUtility.GetAmbientSoundFolderPath(assetLibrary));
            var soundEffectPaths = AudioAssetService.GetFilePaths(WorkspacePathUtility.GetSoundEffectFolderPath(assetLibrary));
            var characterService = new CharacterWorkspaceService(_jsonOptions);

            int actualBackgrounds;
            int actualCharacters;
            int actualMusic;
            int actualSoundEffects;
            if (ongoing)
            {
                var newCounts = CountNewAssetsForStage(
                    assetLibrary,
                    allChapters,
                    stageChapterCode,
                    characterService,
                    backgroundPaths,
                    musicPaths,
                    ambientPaths,
                    soundEffectPaths);
                actualBackgrounds = newCounts.Backgrounds;
                actualCharacters = newCounts.Characters;
                actualMusic = newCounts.Music;
                actualSoundEffects = newCounts.SoundEffects;
            }
            else
            {
                // 完结型：按项目当前总量对比计划总量（默认素材不计）。
                actualBackgrounds = backgroundPaths.Count(path => !DefaultAssetService.IsProtectedDefault(path));
                actualCharacters = characterService.GetCharactersByCode(assetLibrary).Count(character => !character.IsLinked);
                actualMusic = musicPaths.Count(path => !DefaultAssetService.IsProtectedDefault(path));
                actualSoundEffects =
                    ambientPaths.Count(path => !DefaultAssetService.IsProtectedDefault(path)) +
                    soundEffectPaths.Count(path => !DefaultAssetService.IsProtectedDefault(path));
            }

            var progress = new List<AssetTargetProgress>();
            AddAssetTargetProgress(progress, "背景图", actualBackgrounds, targets.BackgroundCount);
            AddAssetTargetProgress(progress, "角色", actualCharacters, targets.CharacterCount);
            AddAssetTargetProgress(progress, "音乐", actualMusic, targets.MusicCount);
            AddAssetTargetProgress(progress, "音效", actualSoundEffects, targets.SoundEffectCount);

            if (progress.Count == 0)
            {
                return new ProjectCompletionComponent("assets", label, AssetReferenceWeight, null, "还没有设置素材目标");
            }

            var percent = Math.Clamp(progress.Average(item => item.Percent), 0, 100);
            var detail = string.Join(
                " · ",
                progress.Select(item => $"{item.Label} {item.Actual} / {item.Target}"));
            return new ProjectCompletionComponent("assets", label, AssetReferenceWeight, percent, detail);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn("自动估算素材目标失败。", error);
            return new ProjectCompletionComponent("assets", label, AssetReferenceWeight, null, "素材目录读取失败");
        }
    }

    private static void AddAssetTargetProgress(
        List<AssetTargetProgress> progress,
        string label,
        int actual,
        int? target)
    {
        if (target is not > 0)
        {
            return;
        }

        var percent = Math.Min(100d, actual * 100d / target.Value);
        progress.Add(new AssetTargetProgress(label, actual, target.Value, percent));
    }

    /// <summary>
    /// 持续更新型的新增素材：按章节自然顺序（代号）遍历，只看从开头到选中章节；
    /// 某章引用的素材如果前面任何一章都没引用过，就算这一章的新增（后面章节再引用不算重复）。
    /// </summary>
    private AssetReferenceCounts CountNewAssetsForStage(
        AssetLibraryInfo assetLibrary,
        IReadOnlyList<LoadedChapter> allChapters,
        string? stageChapterCode,
        CharacterWorkspaceService characterService,
        IReadOnlyList<string> backgroundPaths,
        IReadOnlyList<string> musicPaths,
        IReadOnlyList<string> ambientPaths,
        IReadOnlyList<string> soundEffectPaths)
    {
        if (string.IsNullOrWhiteSpace(stageChapterCode))
        {
            return AssetReferenceCounts.Zero;
        }

        var soundEffectIndicator = ResolveSoundEffectIndicator(assetLibrary);
        var seenBackgrounds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenCharacters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenMusic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenSoundEffects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in allChapters)
        {
            var references = CollectChapterAssetReferences(
                item.Document,
                assetLibrary,
                characterService,
                backgroundPaths,
                musicPaths,
                ambientPaths,
                soundEffectPaths,
                soundEffectIndicator);

            var newBackgrounds = CountNewReferences(seenBackgrounds, references.Backgrounds);
            var newCharacters = CountNewReferences(seenCharacters, references.Characters);
            var newMusic = CountNewReferences(seenMusic, references.Music);
            var newSoundEffects = CountNewReferences(seenSoundEffects, references.SoundEffects);

            if (string.Equals(item.Chapter.Code, stageChapterCode, StringComparison.OrdinalIgnoreCase))
            {
                return new AssetReferenceCounts(newBackgrounds, newCharacters, newMusic, newSoundEffects);
            }
        }

        return AssetReferenceCounts.Zero;
    }

    private static int CountNewReferences(HashSet<string> seen, IEnumerable<string> references)
    {
        var count = 0;
        foreach (var reference in references)
        {
            if (seen.Add(reference))
            {
                count++;
            }
        }

        return count;
    }

    private string ResolveSoundEffectIndicator(AssetLibraryInfo assetLibrary)
    {
        try
        {
            var functions = StoryFunctionService.ReadFunctions(assetLibrary, _jsonOptions);
            return StoryFunctionService.ResolveSoundEffectIndicator(functions);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or JsonException)
        {
            ToolboxLog.Warn("读取函数表失败，特殊音效按默认代号 Scene 继续。", error);
            return "Scene";
        }
    }

    private static ChapterAssetReferences CollectChapterAssetReferences(
        StoryDocument document,
        AssetLibraryInfo assetLibrary,
        CharacterWorkspaceService characterService,
        IReadOnlyList<string> backgroundPaths,
        IReadOnlyList<string> musicPaths,
        IReadOnlyList<string> ambientPaths,
        IReadOnlyList<string> soundEffectPaths,
        string soundEffectIndicator)
    {
        var references = new ChapterAssetReferences();
        foreach (var row in document.Rows)
        {
            AddIndexedReference(references.Backgrounds, row.Get("BGindex"), backgroundPaths);
            AddIndexedReference(references.Music, row.Get("BGM"), musicPaths);
            AddIndexedReference(references.Ambient, row.Get("Scene"), ambientPaths);

            foreach (var functionValue in StoryFunctionService.SplitFunctionValues(row.Get("Custom")))
            {
                if (!StoryFunctionService.TryParseSoundEffectIndex(functionValue, out var rawIndex, soundEffectIndicator) ||
                    StoryRowInspectorService.ResolveAssetIndex(rawIndex, soundEffectPaths.Count) is not int index)
                {
                    continue;
                }

                var path = soundEffectPaths[index];
                if (!DefaultAssetService.IsProtectedDefault(path))
                {
                    references.SpecialEffects.Add(path);
                }
            }

            AddCharacterReference(references.Characters, assetLibrary, characterService, row.Get("TalkChar"));
            for (var slot = 1; slot <= 5; slot++)
            {
                AddCharacterReference(references.Characters, assetLibrary, characterService, row.Get($"Chara{slot}"));
            }
        }

        references.SoundEffects.UnionWith(references.Ambient);
        references.SoundEffects.UnionWith(references.SpecialEffects);
        return references;
    }

    private static void AddIndexedReference(
        HashSet<string> target,
        string rawValue,
        IReadOnlyList<string> paths)
    {
        var rawIndex = TextUtility.ParseInt(rawValue);
        if (StoryRowInspectorService.ResolveAssetIndex(rawIndex, paths.Count) is not int index)
        {
            return;
        }

        var path = paths[index];
        if (!DefaultAssetService.IsProtectedDefault(path))
        {
            target.Add(path);
        }
    }

    private static void AddCharacterReference(
        HashSet<string> target,
        AssetLibraryInfo assetLibrary,
        CharacterWorkspaceService characterService,
        string rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return;
        }

        var character = characterService.ResolveCharacter(assetLibrary, rawValue);
        if (character is null)
        {
            return;
        }

        // 别名共用本体素材：按本体代号算，避免别名和本体被算成两个新角色。
        var code = string.IsNullOrWhiteSpace(character.LinkedToCode) ? character.Code : character.LinkedToCode;
        if (!string.IsNullOrWhiteSpace(code))
        {
            target.Add(code);
        }
    }

    private static ProjectCompletionComponent BuildVoiceComponent(
        IReadOnlyList<LoadedChapter> scope,
        int? targetVoicePercent,
        VoiceTrackSettings settings,
        ProjectVoiceMapState voiceMap)
    {
        if (targetVoicePercent is not > 0)
        {
            return new ProjectCompletionComponent("voice", "配音", VoiceWeight, null, "还没有设置配音目标");
        }

        var rowIds = CollectTextRowIds(scope);
        if (rowIds.Count == 0)
        {
            return new ProjectCompletionComponent("voice", "配音", VoiceWeight, null, "还没有正文行");
        }

        var languages = settings.Languages is { Count: > 0 }
            ? settings.Languages
            : new List<string> { VoiceTrackSettings.DefaultLanguage };
        var details = new List<string>();
        var coverageSum = 0d;
        foreach (var language in languages)
        {
            var voiced = rowIds.Count(rowId => VoiceFileExists(voiceMap.GetPath(rowId, language)));
            coverageSum += voiced * 100d / rowIds.Count;
            details.Add($"{language} {voiced} / {rowIds.Count}");
        }

        var averageCoverage = coverageSum / languages.Count;
        var percent = Math.Clamp(averageCoverage / targetVoicePercent.Value * 100d, 0, 100);
        details.Add($"目标 {targetVoicePercent.Value}%");
        return new ProjectCompletionComponent(
            "voice",
            "配音",
            VoiceWeight,
            percent,
            string.Join(" · ", details));
    }

    private static ProjectCompletionComponent BuildLocalizationComponent(
        IReadOnlyList<LoadedChapter> scope,
        int? targetCount,
        ProjectLocalizationState localization)
    {
        if (targetCount is not > 0)
        {
            return new ProjectCompletionComponent("localization", "本地化", LocalizationWeight, null, "还没有设置本地化目标");
        }

        var rowIds = CollectTextRowIds(scope);
        if (rowIds.Count == 0)
        {
            return new ProjectCompletionComponent("localization", "本地化", LocalizationWeight, null, "还没有正文行");
        }

        var rowIdSet = new HashSet<string>(rowIds, StringComparer.OrdinalIgnoreCase);
        var translated = 0;
        if (localization.Languages is not null)
        {
            foreach (var languageMap in localization.Languages.Values)
            {
                if (languageMap is null)
                {
                    continue;
                }

                foreach (var pair in languageMap)
                {
                    if (rowIdSet.Contains(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                    {
                        translated++;
                    }
                }
            }
        }

        var percent = Math.Clamp(translated * 100d / targetCount.Value, 0, 100);
        return new ProjectCompletionComponent(
            "localization",
            "本地化",
            LocalizationWeight,
            percent,
            $"{FormatNumber(translated)} / {FormatNumber(targetCount.Value)} 条");
    }

    private static List<string> CollectTextRowIds(IReadOnlyList<LoadedChapter> scope)
    {
        var rowIds = new List<string>();
        foreach (var item in scope)
        {
            foreach (var row in item.Document.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.Get("Tesxt")))
                {
                    continue;
                }

                rowIds.Add(ProjectTextDataService.BuildStableTextRowId(item.Chapter.Code, row.StableId));
            }
        }

        return rowIds;
    }

    private static int CountTextCharacters(string text)
    {
        return string.IsNullOrEmpty(text)
            ? 0
            : text.Count(character => !char.IsWhiteSpace(character));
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

    private static string FormatNumber(int value)
    {
        return value.ToString("N0", CultureInfo.InvariantCulture);
    }

    private static ProjectCompletionEvaluation BuildMissingStageEvaluation()
    {
        var components = new List<ProjectCompletionComponent>
        {
            new("story", "剧情字数", StoryWeight, null, "还没有选择阶段"),
            new("assets", "素材新增", AssetReferenceWeight, null, "还没有选择阶段"),
            new("voice", "配音", VoiceWeight, null, "还没有选择阶段"),
            new("localization", "本地化", LocalizationWeight, null, "还没有选择阶段")
        };
        return new ProjectCompletionEvaluation(components, null);
    }

    private sealed record LoadedChapter(ChapterInfo Chapter, StoryDocument Document);

    private sealed record AssetTargetProgress(string Label, int Actual, int Target, double Percent);

    private sealed record AssetReferenceCounts(int Backgrounds, int Characters, int Music, int SoundEffects)
    {
        public static AssetReferenceCounts Zero { get; } = new(0, 0, 0, 0);
    }

    private sealed class ChapterAssetReferences
    {
        public HashSet<string> Backgrounds { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Characters { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Music { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Ambient { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> SpecialEffects { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> SoundEffects { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
