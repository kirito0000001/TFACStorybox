using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services.Atlas;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

internal sealed partial class UnrealSyncService
{

    public List<UnrealStoryTableSyncEntry> BuildStoryTableSyncEntries(
        UnrealSyncContext context,
        IReadOnlyList<UnrealStoryTableSource> sources)
    {
        var result = new List<UnrealStoryTableSyncEntry>();
        foreach (var source in sources)
        {
            foreach (var entry in source.CsvEntries)
            {
                var assetName = entry.AssetName;
                var tableFolder = BuildStoryTableFolder(context, source.Chapter, entry.IsSectionCsv);
                result.Add(new UnrealStoryTableSyncEntry(
                    entry.CsvPath,
                    $"{tableFolder}/{assetName}.{assetName}",
                    "/Script/GALLibrary.StoryStruct",
                    BuildLegacyStoryTableAssets(context, source.Chapter, entry.CsvPath, tableFolder, assetName),
                    source.Chapter.Code,
                    _storyCsvService.TryParseStorySectionFromFileName(source.Chapter, entry.CsvPath) ?? 1));
            }
        }

        return result
            .OrderBy(entry => entry.TableAsset, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<UnrealStoryTableSyncEntry> BuildStoryTableSyncEntries(
        UnrealSyncContext context,
        IReadOnlyList<ChapterInfo> chapters)
    {
        var sources = chapters
            .Select(chapter => new UnrealStoryTableSource(chapter, GetChapterStoryCsvPathsForSync(chapter)))
            .Where(source => source.CsvEntries.Count > 0)
            .ToList();
        return BuildStoryTableSyncEntries(context, sources);
    }

    public List<string> GetProjectStoryCsvPaths(IReadOnlyList<ChapterInfo> chapters)
    {
        return chapters
            .SelectMany(chapter => GetChapterStoryCsvPathsForSync(chapter).Select(entry => entry.CsvPath))
            .Where(File.Exists)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 一次变更计划内**只加载一遍**章节文档。
    ///
    /// 原先 <see cref="BuildStoryBranchSyncEntries"/> 和 <see cref="BuildStableVoiceRowIds"/>
    /// 各自 <c>new ProjectWorkspaceService()</c> + 逐章反序列化，同一份
    /// <c>story.document.json</c> 每轮计划读两遍；章节多时这一段的耗时很可观。
    ///
    /// 【为什么只收"存在的"文档】
    /// 分支那段本来就要先 Exists 再 Load；语音那段原来是无条件 Load（缺文档会抛）。
    /// 缓存只装存在的文档，语音那段拿不到缓存项时会自己 Load 一次 —— 严格性不变。
    /// 键用章节路径（大小写不敏感），换项目也不会串。
    /// </summary>
    private Dictionary<string, StoryDocument> LoadChapterDocuments(UnrealSyncContext context)
    {
        var documents = new Dictionary<string, StoryDocument>(StringComparer.OrdinalIgnoreCase);
        var workspaceService = new ProjectWorkspaceService();
        foreach (var chapter in workspaceService.GetChapters(context.Project))
        {
            if (!_storyDocumentRepository.Exists(chapter))
            {
                continue;
            }

            documents[chapter.Path] = _storyDocumentRepository.Load(chapter);
        }

        return documents;
    }

    public List<UnrealStoryBranchSourceSyncEntry> BuildStoryBranchSyncEntries(
        UnrealSyncContext context,
        IReadOnlyList<UnrealStoryTableSyncEntry> storyTables,
        IReadOnlyDictionary<string, StoryDocument> chapterDocuments)
    {
        var result = new List<UnrealStoryBranchSourceSyncEntry>();
        var workspaceService = new ProjectWorkspaceService();
        foreach (var chapter in workspaceService.GetChapters(context.Project))
        {
            // 缓存里只会收**存在的**文档（见 LoadChapterDocuments）——
            // 和原先"先 Exists 再 Load"的语义一致：没有文档的章节不出分支。
            if (!chapterDocuments.TryGetValue(chapter.Path, out var document))
            {
                continue;
            }

            var chapterBaseCode = StoryCsvService.RemoveChapterSectionSuffix(chapter.Code);
            var projectPrefix = context.Project.Code.Trim() + "-";
            var managerRow = chapterBaseCode.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase)
                ? chapterBaseCode[projectPrefix.Length..]
                : chapterBaseCode;
            result.AddRange(BuildChapterStoryBranchSyncEntries(
                managerRow,
                chapter.Code,
                document,
                storyTables));
        }

        return result
            .OrderBy(source => source.ManagerRow, StringComparer.OrdinalIgnoreCase)
            .ThenBy(source => source.SourceTable, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<UnrealStoryBranchSourceSyncEntry> BuildChapterStoryBranchSyncEntries(
        string managerRow,
        string chapterCode,
        StoryDocument document,
        IReadOnlyList<UnrealStoryTableSyncEntry> storyTables)
    {
        var chapterTables = storyTables
            .Where(table => string.Equals(table.ChapterCode, chapterCode, StringComparison.OrdinalIgnoreCase))
            .OrderBy(table => table.Section)
            .ToList();
        if (chapterTables.Count == 0)
        {
            return [];
        }

        var tablesBySection = BuildChapterTablesBySection(chapterTables, chapterCode);
        var result = new List<UnrealStoryBranchSourceSyncEntry>();
        foreach (var section in StoryBranchFlowService.Build(document).Sections)
        {
            // Custom = 这一节的 AllRoad 交给手工，本来就不生成；没有对应表 = 文档里有小节、
            // 磁盘上却没有它的 CSV。后者正常不该出现，但真出现时少生成一条路线，
            // 也好过整次同步崩在 KeyNotFoundException 上（原先是 tablesBySection[...] 直取）。
            if (section.Kind == StoryBranchSectionKind.Custom ||
                !tablesBySection.TryGetValue(section.Section, out var sourceTable))
            {
                continue;
            }

            result.Add(new UnrealStoryBranchSourceSyncEntry(
                managerRow,
                sourceTable.TableAsset,
                section.Options.Count > 0
                    ? section.Options
                        .Where(option => option.EffectiveTargetSection is not null &&
                                         tablesBySection.ContainsKey(option.EffectiveTargetSection.Value))
                        .Select(option => new UnrealStoryBranchRouteSyncEntry(
                            option.ChoiceFunction,
                            option.OptionKey,
                            option.Text,
                            tablesBySection[option.EffectiveTargetSection!.Value].TableAsset,
                            RequiresChoiceCondition: true))
                        .ToList()
                    : section.DefaultTargetSection is not null && tablesBySection.ContainsKey(section.DefaultTargetSection.Value)
                        ?
                        [
                            new UnrealStoryBranchRouteSyncEntry(
                                ChoiceFunction: string.Empty,
                                OptionKey: string.Empty,
                                OptionText: string.Empty,
                                TargetTable: tablesBySection[section.DefaultTargetSection.Value].TableAsset,
                                RequiresChoiceCondition: false)
                        ]
                        : []));
        }

        return result;
    }

    /// <summary>
    /// 按小节号把章节的剧情表归组。
    ///
    /// 一个章节号只该有一张表，直接 ToDictionary 本来也行 —— 但章节目录里可能同时躺着
    /// `WHK-M6-06.csv`（导出器给第 1 节写的正式文件，名字就是章节号）和 `WHK-M6-00.csv`
    /// 这类**都能被解析成同一节**的历史文件（老的 -00 命名、手工拷贝……）。
    /// 那种情况下 ToDictionary 会抛「已添加了具有相同键的项」，整条同步链就断在这里，
    /// 而且报出来的异常跟真正的原因（多了一个 csv）毫无关系。
    /// 所以这里按节号归组，组内优先取**文件名就是章节号**的那一张，其余丢掉。
    /// </summary>
    private static Dictionary<int, UnrealStoryTableSyncEntry> BuildChapterTablesBySection(
        IReadOnlyList<UnrealStoryTableSyncEntry> chapterTables,
        string chapterCode)
    {
        var result = new Dictionary<int, UnrealStoryTableSyncEntry>();
        foreach (var group in chapterTables.GroupBy(table => table.Section))
        {
            result[group.Key] = group.FirstOrDefault(table => IsChapterMainStoryTable(table, chapterCode))
                                ?? group.First();
        }

        return result;
    }

    private static bool IsChapterMainStoryTable(UnrealStoryTableSyncEntry table, string chapterCode)
    {
        return string.Equals(
            Path.GetFileNameWithoutExtension(table.CsvPath),
            chapterCode,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 生成 MusicPlayer 的两份语音映射：主语言 → <c>VoiceMaps</c>，次级语言 → <c>VoiceSubMaps</c>。
    ///
    /// <para><b>语种和槽位的对应是固定的</b>（用户 2026-12-12 定死）：
    /// <c>voice.settings.json</c> 的 <c>Languages</c> 第一个是**默认语种** → 主槽，
    /// 第二个 → 次槽。不是"当前正在编辑的语种" —— 同步结果必须只由项目设置决定，
    /// 不能因为用户切了一下工具栏就变。</para>
    ///
    /// <para><b>第三种语言直接拦住</b>：虚幻侧只有 <c>VoiceMaps</c> / <c>VoiceSubMaps</c>
    /// 两个 <c>TMap</c>，运行时靠 <c>VoiceMainLanguage</c> 这个 bool 二选一。
    /// 配了三种及以上就抛异常 —— 调用方会把它显示成"同步准备失败"，同步不会开跑。
    /// 与其悄悄丢掉第三种，不如让用户先决定删哪个。</para>
    ///
    /// <para><b>只有一个语种时次槽写空</b>：不是"复制一份主语言"，是明确的空 ——
    /// 游戏里切到次级语言就该没声音，而不是莫名放回默认语言。</para>
    /// </summary>
    public (List<UnrealVoiceMapSyncEntry> Primary, List<UnrealVoiceMapSyncEntry> Secondary) BuildVoiceMaps(
        UnrealSyncContext context,
        IReadOnlyList<UnrealStoryTableSyncEntry> storyTables,
        ProjectVoiceMapState voiceMapState,
        IReadOnlyDictionary<string, StoryDocument>? chapterDocuments)
    {
        var settings = new VoiceTrackSettingsStore().Read(context.Project);
        var languages = (settings.Languages ?? [])
            .Where(language => !string.IsNullOrWhiteSpace(language))
            .ToList();
        if (languages.Count == 0)
        {
            languages.Add(VoiceTrackSettings.DefaultLanguage);
        }

        if (languages.Count > 2)
        {
            // 拦住同步，而不是默默丢掉第三种。文案要直接告诉用户怎么解决。
            throw new UnrealSyncBlockedException(
                $"虚幻目前只支持两种语音语言（默认语音 + 次级语音），项目里配了 {languages.Count} 种："
                + $"{string.Join("、", languages)}。\n\n请先在语音工具栏里删到两种再同步。");
        }

        var stableRowIds = BuildStableVoiceRowIds(context, chapterDocuments);
        var primary = BuildVoiceMapEntriesForLanguage(
            context, storyTables, voiceMapState, stableRowIds, languages[0]);
        var secondary = languages.Count > 1
            ? BuildVoiceMapEntriesForLanguage(context, storyTables, voiceMapState, stableRowIds, languages[1])
            : [];
        return (primary, secondary);
    }

    /// <summary>
    /// 某一个语种的映射条目：每张剧情表一份，<c>Waves</c> 按行号对齐（没语音的行留 <c>null</c>）。
    ///
    /// <para>行号来自 CSV 的 <c>Name</c> 列（数字）；语音路径按"行 ID + 语种"从
    /// <c>story.voice-map.json</c> 里取 —— 语种目录（<c>Voice/&lt;章&gt;/&lt;语种&gt;/</c>）
    /// 只是落盘位置，真正的对应关系在映射表里，不要按目录猜。</para>
    /// </summary>
    private List<UnrealVoiceMapSyncEntry> BuildVoiceMapEntriesForLanguage(
        UnrealSyncContext context,
        IReadOnlyList<UnrealStoryTableSyncEntry> storyTables,
        ProjectVoiceMapState voiceMapState,
        IReadOnlyDictionary<string, string> stableRowIds,
        string voiceLanguage)
    {
        var result = new List<UnrealVoiceMapSyncEntry>();
        foreach (var table in storyTables)
        {
            if (!File.Exists(table.CsvPath))
            {
                continue;
            }

            var rows = _storyCsvService.ReadRows(table.CsvPath);
            var indexedRows = rows
                .Select((row, index) => new
                {
                    RowName = string.IsNullOrWhiteSpace(row.Get("Name"))
                        ? StoryCsvService.CreateRowName(index)
                        : row.Get("Name")
                })
                .Select(item =>
                {
                    var isNumeric = int.TryParse(item.RowName, out var rowNumber);
                    return new
                    {
                        item.RowName,
                        IsNumeric = isNumeric,
                        RowNumber = rowNumber
                    };
                })
                .Where(item => item.IsNumeric && item.RowNumber >= 0)
                .ToList();
            if (indexedRows.Count == 0)
            {
                continue;
            }

            var wavesByRowName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in indexedRows)
            {
                var exportRowKey = ProjectTextDataService.BuildExportRowKey(table.ChapterCode, table.Section, row.RowName);
                var rowId = stableRowIds.TryGetValue(exportRowKey, out var stableRowId)
                    ? ProjectTextDataService.BuildStableTextRowId(table.ChapterCode, stableRowId)
                    : string.Empty;
                var voicePath = string.IsNullOrWhiteSpace(rowId)
                    ? null
                    : voiceMapState.GetPath(rowId, voiceLanguage);
                if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
                {
                    continue;
                }

                var destination = GetProjectVoiceDestinationPath(context, voicePath);
                wavesByRowName[row.RowName] = BuildAssetObjectPath(destination, voicePath);
            }

            var waves = BuildSparseVoiceWaveSlots(indexedRows.Select(row => row.RowName).ToList(), wavesByRowName);
            var assignedCount = wavesByRowName.Count;
            if (assignedCount > 0)
            {
                result.Add(new UnrealVoiceMapSyncEntry(table.TableAsset, waves, assignedCount));
            }
        }

        return result
            .OrderBy(entry => entry.TableAsset, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private Dictionary<string, string> BuildStableVoiceRowIds(
        UnrealSyncContext context,
        IReadOnlyDictionary<string, StoryDocument>? chapterDocuments)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var workspaceService = new ProjectWorkspaceService();
        foreach (var chapter in workspaceService.GetChapters(context.Project))
        {
            // 缓存里只有"存在的文档"（分支那段的语义）；语音这一段以前是**无条件 Load**，
            // 缺文档时会抛 —— 所以缓存没有时必须补一次 Load，保持原来的严格行为。
            var document = chapterDocuments is not null &&
                           chapterDocuments.TryGetValue(chapter.Path, out var cachedDocument)
                ? cachedDocument
                : _storyDocumentRepository.Load(chapter);
            var localIndexes = new Dictionary<int, int>();
            foreach (var row in document.Rows)
            {
                var section = document.RowSections.TryGetValue(row.Get("Name"), out var mappedSection)
                    ? Math.Max(1, mappedSection)
                    : 1;
                var localIndex = localIndexes.TryGetValue(section, out var currentIndex) ? currentIndex + 1 : 1;
                localIndexes[section] = localIndex;
                var exportRowKey = ProjectTextDataService.BuildExportRowKey(
                    chapter.Code,
                    section,
                    StoryCsvService.CreateRowName(localIndex - 1));
                result[exportRowKey] = row.StableId;
            }
        }

        return result;
    }

    public static List<string?> BuildSparseVoiceWaveSlots(
        IReadOnlyList<string> rowNames,
        IReadOnlyDictionary<string, string> wavesByRowName)
    {
        var rowNumbers = rowNames
            .Select(rowName => int.TryParse(rowName, out var rowNumber) ? rowNumber : -1)
            .Where(rowNumber => rowNumber >= 0)
            .ToList();
        if (rowNumbers.Count == 0)
        {
            return [];
        }

        var maxRowNumber = rowNumbers.Max();
        var waves = new string?[maxRowNumber + 1];
        foreach (var pair in wavesByRowName)
        {
            if (int.TryParse(pair.Key, out var rowNumber) && rowNumber >= 0 && rowNumber < waves.Length)
            {
                waves[rowNumber] = pair.Value;
            }
        }

        return waves.ToList();
    }

    private static string BuildStoryTableFolder(UnrealSyncContext context, ChapterInfo chapter, bool hasMultipleSections)
    {
        var categoryFolder = GetChapterCategoryFolder(chapter.Type);
        var folder = $"{UnrealSyncPathPolicy.ExcelTextsRoot}/{categoryFolder}";
        return hasMultipleSections
            ? $"{folder}/{SanitizeUnrealAssetName(StoryCsvService.RemoveChapterSectionSuffix(chapter.Code))}"
            : folder;
    }

    private List<string> BuildLegacyStoryTableAssets(
        UnrealSyncContext context,
        ChapterInfo chapter,
        string csvPath,
        string targetFolder,
        string targetAssetName)
    {
        var categoryFolder = GetChapterCategoryFolder(chapter.Type);
        var rootFolder = $"{UnrealSyncPathPolicy.ExcelTextsRoot}/{categoryFolder}";
        var previousFolder = $"{rootFolder}/{SanitizeUnrealAssetName(chapter.Code)}";
        var previousUnderscoreFolder = $"{rootFolder}/{SanitizeUnrealAssetName(chapter.Code.Replace('-', '_'))}";
        var legacyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            SanitizeUnrealAssetName(Path.GetFileNameWithoutExtension(csvPath)),
            SanitizeUnrealAssetName(Path.GetFileNameWithoutExtension(csvPath).Replace('-', '_')),
            $"{StoryCsvService.BuildSectionCsvBaseName(chapter.Code)}_小节{_storyCsvService.TryParseStorySectionFromFileName(chapter, csvPath) ?? 1}"
        };
        foreach (var legacyUnderscoreName in legacyNames.Select(name => name.Replace('-', '_')).ToList())
        {
            legacyNames.Add(legacyUnderscoreName);
        }

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { rootFolder, previousFolder, previousUnderscoreFolder, targetFolder })
        {
            foreach (var name in legacyNames)
            {
                var objectPath = $"{folder}/{name}.{name}";
                if (!string.Equals(objectPath, $"{targetFolder}/{targetAssetName}.{targetAssetName}", StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(objectPath);
                }
            }
        }

        return result.ToList();
    }

    private List<StoryTableCsvEntry> GetChapterStoryCsvPathsForSync(ChapterInfo chapter)
    {
        var sectionFiles = _storyCsvService.GetLocalSectionCsvPaths(chapter)
            .OrderBy(item => item.Section)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (sectionFiles.Count == 0)
        {
            return [];
        }

        var activeSections = new List<StorySectionCsvFile>();
        foreach (var sectionFile in sectionFiles)
        {
            var rows = _storyCsvService.ReadRows(sectionFile.Path);
            if (rows.Count == 0)
            {
                // 空小节文件由同步前的剧情导出按当前文档清理；计划构建只读磁盘。
                continue;
            }

            activeSections.Add(sectionFile);
        }

        if (activeSections.Count == 0)
        {
            return [];
        }

        var hasMultipleSections = activeSections.Count > 1 || activeSections.Any(item => item.Section > 1);
        var mainCsvPath = _storyCsvService.GetChapterCsvPath(chapter);
        return activeSections
            // 同一节只留一张表：正牌文件是**文件名就是章节号**的那份（导出器给第 1 节写的就是它）。
            // 目录里多出来的 `-00.csv` 这类历史文件同样能被解析成第 1 节，放过去的话
            // 计划里会出现两个算出来同名（都是 `章节基名-00`）的目标资产，而且会让按节号
            // 建索引的 AllRoad 生成直接撞重复键。
            .GroupBy(item => item.Section)
            .Select(group => group.FirstOrDefault(item => PathsEqual(item.Path, mainCsvPath)) ?? group.First())
            .OrderBy(item => item.Section)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Select(item => new StoryTableCsvEntry(
                item.Path,
                // 表名**一律**带「-{小节:00}」。以前单小节章节会省成 `WHK-M7`，
                // 多小节却是 `WHK-M2-00`；Unreal 侧按 `WHK-M7-00` 取表，少一个后缀就是
                // “找不到表”（2026-11-10 用户报的）。目录是否分章节子文件夹仍由
                // hasMultipleSections 决定，这里只统一表名。
                StoryCsvService.BuildSectionCsvFileBaseName(chapter.Code, item.Section),
                hasMultipleSections))
            .ToList();
    }

    private static string GetChapterCategoryFolder(string chapterType)
    {
        return chapterType switch
        {
            ChapterKind.MainThread => "MainStory",
            ChapterKind.Interlude => "Interlude",
            ChapterKind.Simulation => "Simulation",
            ChapterKind.EventActivity => "EventActivity",
            ChapterKind.WorldDialog => "WorldDialog",
            ChapterKind.Minecraft => "Minecraft",
            _ => "Other"
        };
    }
}
