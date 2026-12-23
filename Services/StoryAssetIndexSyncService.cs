using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

internal sealed class StoryAssetIndexSyncService
{
    private readonly Func<List<ProjectInfo>> _getProjects;
    private readonly Func<ProjectInfo, AssetLibraryInfo?> _resolveProjectAssetLibrary;
    private readonly Func<ProjectInfo, string> _getChaptersFolderPath;
    private readonly Func<string, ChapterInfo> _readChapterInfo;
    private readonly StoryDocumentRepository _storyDocumentRepository;

    public StoryAssetIndexSyncService(
        Func<List<ProjectInfo>> getProjects,
        Func<ProjectInfo, AssetLibraryInfo?> resolveProjectAssetLibrary,
        Func<ProjectInfo, string> getChaptersFolderPath,
        Func<string, ChapterInfo> readChapterInfo,
        StoryDocumentRepository storyDocumentRepository)
    {
        _getProjects = getProjects;
        _resolveProjectAssetLibrary = resolveProjectAssetLibrary;
        _getChaptersFolderPath = getChaptersFolderPath;
        _readChapterInfo = readChapterInfo;
        _storyDocumentRepository = storyDocumentRepository;
    }

    public AssetIndexSyncResult SyncGlobalAssetIndexes(
        AssetLibraryInfo assetLibrary,
        string assetLabel,
        string columnName,
        IReadOnlyDictionary<int, int> indexRemap,
        IReadOnlyDictionary<int, string> oldLabels,
        IReadOnlyDictionary<int, string> newLabels,
        int assetCount,
        IProgress<AssetIndexSyncProgress>? progress)
    {
        return SyncStoryRowsForAssetLibrary(
            assetLibrary,
            $"{assetLabel}索引同步",
            progress,
            rowContext =>
            {
                var oldIndex = ParseInt(rowContext.Row.Get(columnName));
                var changed = TryRecordStoryIndexRemap(rowContext, assetLabel, columnName, oldIndex, oldIndex, indexRemap, oldLabels, newLabels, assetCount, out var warning);
                if (warning is not null)
                {
                    rowContext.Warnings.Add(warning);
                }

                return changed;
            });
    }

    public AssetIndexSyncResult SyncCharacterFilterIndexes(
        AssetLibraryInfo assetLibrary,
        IReadOnlyDictionary<int, int> indexRemap,
        IReadOnlyDictionary<int, string> oldLabels,
        IReadOnlyDictionary<int, string> newLabels,
        int assetCount,
        IProgress<AssetIndexSyncProgress>? progress)
    {
        return SyncStoryRowsForAssetLibrary(
            assetLibrary,
            "角色滤镜索引同步",
            progress,
            rowContext =>
            {
                var changed = false;
                foreach (var columnName in Enumerable.Range(0, 6).Select(index => index == 0 ? "TalkVfx" : $"Vfx{index}"))
                {
                    var oldIndex = ParseInt(rowContext.Row.Get(columnName));
                    changed |= TryRecordStoryIndexRemap(rowContext, "角色滤镜", columnName, oldIndex, oldIndex, indexRemap, oldLabels, newLabels, assetCount, out var warning);
                    if (warning is not null)
                    {
                        rowContext.Warnings.Add(warning);
                    }
                }

                return changed;
            });
    }

    public AssetIndexSyncResult SyncCharacterLayerIndexes(
        AssetLibraryInfo assetLibrary,
        CharacterInfo character,
        CharacterLayerKind layerKind,
        string layerDisplayName,
        IReadOnlyDictionary<int, int> indexRemap,
        IReadOnlyDictionary<int, string> oldLabels,
        IReadOnlyDictionary<int, string> newLabels,
        int assetCount,
        IProgress<AssetIndexSyncProgress>? progress,
        int? deletedAssetIndex = null)
    {
        var assetLabel = $"{character.Name} {layerDisplayName}";
        var fieldPrefix = GetStoryLayerFieldPrefix(layerKind);
        return SyncStoryRowsForAssetLibrary(
            assetLibrary,
            $"{assetLabel}索引同步",
            progress,
            rowContext =>
            {
                var changed = false;
                if (StoryCharacterMatches(rowContext.Row.Get("TalkChar"), character))
                {
                    changed |= TryRecordStoryLayerRemap(rowContext, assetLabel, GetStoryLayerColumn(0, fieldPrefix), layerKind, indexRemap, oldLabels, newLabels, assetCount, deletedAssetIndex);
                }

                for (var slotIndex = 1; slotIndex <= 5; slotIndex++)
                {
                    if (StoryCharacterMatches(rowContext.Row.Get(GetStoryCharacterColumn(slotIndex)), character))
                    {
                        changed |= TryRecordStoryLayerRemap(rowContext, assetLabel, GetStoryLayerColumn(slotIndex, fieldPrefix), layerKind, indexRemap, oldLabels, newLabels, assetCount, deletedAssetIndex);
                    }
                }

                return changed;
            });
    }

    public static (Dictionary<int, string> OldLabels, Dictionary<int, string> NewLabels) BuildLabelMaps(
        IReadOnlyList<string> orderedPaths,
        Func<string, int?> getOldIndex)
    {
        var oldLabels = orderedPaths
            .Select(path => new { OldIndex = getOldIndex(path), Label = Path.GetFileNameWithoutExtension(path) })
            .Where(item => item.OldIndex is not null)
            .GroupBy(item => item.OldIndex!.Value)
            .ToDictionary(group => group.Key, group => group.First().Label);
        var newLabels = orderedPaths
            .Select((path, newIndex) => new { NewIndex = newIndex, Label = Path.GetFileNameWithoutExtension(path) })
            .ToDictionary(item => item.NewIndex, item => item.Label);
        return (oldLabels, newLabels);
    }

    /// <summary>
    /// 特殊音效的索引重定向。它**不在剧情列里**，而是藏在函数串里的 <c>Scene_n</c> 标记
    ///（见 StoryFunctionService.TryParseSoundEffectIndex —— 播放时按这个号在
    ///  特殊音效目录里取第 n 个文件）。
    /// 所以拖拽重排特殊音效 = 位置变了，这些标记必须跟着改，否则"某句放的那个音效"
    /// 会静默换成另一个（和背景图/BGM 是同一类坑）。
    /// </summary>
    public AssetIndexSyncResult SyncSoundEffectIndexes(
        AssetLibraryInfo assetLibrary,
        string soundEffectIndicator,
        IReadOnlyDictionary<int, int> indexRemap,
        IReadOnlyDictionary<int, string> oldLabels,
        IReadOnlyDictionary<int, string> newLabels,
        int assetCount,
        IProgress<AssetIndexSyncProgress>? progress,
        int? deletedAssetIndex = null)
    {
        return SyncIndexedFunctionValues(
            assetLibrary,
            "特殊音效索引同步",
            "特殊音效",
            soundEffectIndicator,
            (value, indicator) => StoryFunctionService.TryParseSoundEffectIndex(value, out var index, indicator)
                ? index
                : null,
            indexRemap,
            oldLabels,
            newLabels,
            assetCount,
            progress,
            deletedAssetIndex);
    }

    /// <summary>视频顺序变了：把剧情里 <c>MedPlay_n</c> 的 n 一起改掉（和特殊音效同一套）。</summary>
    public AssetIndexSyncResult SyncVideoIndexes(
        AssetLibraryInfo assetLibrary,
        string videoIndicator,
        IReadOnlyDictionary<int, int> indexRemap,
        IReadOnlyDictionary<int, string> oldLabels,
        IReadOnlyDictionary<int, string> newLabels,
        int assetCount,
        IProgress<AssetIndexSyncProgress>? progress,
        int? deletedAssetIndex = null)
    {
        return SyncIndexedFunctionValues(
            assetLibrary,
            "视频索引同步",
            "视频",
            videoIndicator,
            (value, indicator) => StoryFunctionService.TryParseVideoIndex(value, out var index, indicator)
                ? index
                : null,
            indexRemap,
            oldLabels,
            newLabels,
            assetCount,
            progress,
            deletedAssetIndex);
    }

    /// <summary>
    /// 「下标写进函数取值」的共同实现：特殊音效（Scene_n）与视频（MedPlay_n）都走这里。
    /// 取值前缀用**函数当前的主代号**（代号可改），警告文案用调用方给的素材名。
    /// </summary>
    private AssetIndexSyncResult SyncIndexedFunctionValues(
        AssetLibraryInfo assetLibrary,
        string title,
        string assetLabel,
        string indicator,
        Func<string, string, int?> tryParseIndex,
        IReadOnlyDictionary<int, int> indexRemap,
        IReadOnlyDictionary<int, string> oldLabels,
        IReadOnlyDictionary<int, string> newLabels,
        int assetCount,
        IProgress<AssetIndexSyncProgress>? progress,
        int? deletedAssetIndex = null)
    {
        return SyncStoryRowsForAssetLibrary(
            assetLibrary,
            title,
            progress,
            rowContext =>
            {
                var functions = StoryFunctionService.SplitFunctionValues(rowContext.Row.Get("Custom")).ToList();
                if (functions.Count == 0)
                {
                    return false;
                }

                var changed = false;
                for (var index = 0; index < functions.Count; index++)
                {
                    if (tryParseIndex(functions[index], indicator) is not int oldIndex)
                    {
                        continue;
                    }

                    // 删除特殊音效 / 视频时，被删项没有“默认素材”可以回退：
                    // 把这一条函数整个摘掉，比硬改成 0 号（会误播第一条音效 / 视频）安全。
                    if (deletedAssetIndex is not null && oldIndex == deletedAssetIndex.Value)
                    {
                        var removedFunction = functions[index];
                        functions.RemoveAt(index);
                        index--;
                        changed = true;
                        rowContext.Changes.Add(rowContext.CreateChange(
                            "Custom",
                            removedFunction,
                            string.Empty,
                            $"{assetLabel} {FormatAssetIndexLabel(oldIndex, oldLabels.TryGetValue(oldIndex, out var removedLabel) ? removedLabel : string.Empty)}",
                            "已移除（素材被删除）"));
                        continue;
                    }

                    if (oldIndex < 0 || oldIndex >= assetCount)
                    {
                        rowContext.Warnings.Add(rowContext.CreateWarning(
                            "Custom",
                            $"{assetLabel} 索引 {oldIndex} 超出当前素材数量 {assetCount}，未自动改动。可在章节卡右键使用“修复”检查。"));
                        continue;
                    }

                    if (!indexRemap.TryGetValue(oldIndex, out var newIndex) || oldIndex == newIndex)
                    {
                        continue;
                    }

                    // 前缀用当前代号：BGM/Scene 的代号可以改，写死 Scene_ 会把用户的改名冲掉。
                    functions[index] = $"{indicator}_{newIndex}";
                    changed = true;
                    rowContext.Changes.Add(rowContext.CreateChange(
                        "Custom",
                        oldIndex.ToString(),
                        newIndex.ToString(),
                        FormatAssetIndexLabel(oldIndex, oldLabels.TryGetValue(oldIndex, out var oldLabel) ? oldLabel : string.Empty),
                        FormatAssetIndexLabel(newIndex, newLabels.TryGetValue(newIndex, out var newLabel) ? newLabel : string.Empty)));
                }

                if (changed)
                {
                    // 函数串的分隔符就是 "/"（SplitFunctionValues 按它切）。
                    rowContext.Row.Set("Custom", string.Join("/", functions));
                }

                return changed;
            });
    }

    /// <summary>
    /// 角色英文代号（或名字）变化后，把剧情表里 <c>TalkChar</c> / <c>Chara1~5</c> 的旧写法迁到新代号。
    /// 只改角色列，不动台词和图层下标。
    /// </summary>
    public AssetIndexSyncResult SyncCharacterCodeRename(
        AssetLibraryInfo assetLibrary,
        CharacterInfo character,
        string newCode,
        IProgress<AssetIndexSyncProgress>? progress = null)
    {
        return SyncStoryRowsForAssetLibrary(
            assetLibrary,
            "角色代号同步",
            progress,
            rowContext =>
            {
                var changed = RenameCharacterCell(rowContext.Row, "TalkChar", character, newCode);
                for (var slotIndex = 1; slotIndex <= 5; slotIndex++)
                {
                    changed |= RenameCharacterCell(
                        rowContext.Row,
                        GetStoryCharacterColumn(slotIndex),
                        character,
                        newCode);
                }

                return changed;
            });
    }

    private static bool RenameCharacterCell(
        StoryRow row,
        string column,
        CharacterInfo character,
        string newCode)
    {
        var value = row.Get(column);
        if (!StoryCharacterMatches(value, character) ||
            string.Equals(value, newCode, StringComparison.Ordinal))
        {
            return false;
        }

        row.Set(column, newCode);
        return true;
    }

    private AssetIndexSyncResult SyncStoryRowsForAssetLibrary(
        AssetLibraryInfo assetLibrary,
        string title,
        IProgress<AssetIndexSyncProgress>? progress,
        Func<StoryIndexRowContext, bool> updateRow)
    {
        var csvFiles = GetRelatedStoryCsvFiles(assetLibrary);
        var changes = new List<AssetIndexChange>();
        var warnings = new List<AssetIndexWarning>();
        var changedCsvPaths = new List<string>();
        progress?.Report(new AssetIndexSyncProgress("正在收集关联项目章节 CSV...", 0, 0, csvFiles.Count, 0, 0, null));

        for (var fileIndex = 0; fileIndex < csvFiles.Count; fileIndex++)
        {
            var csvFile = csvFiles[fileIndex];
            progress?.Report(new AssetIndexSyncProgress(
                $"正在扫描 {csvFile.ProjectName} / {csvFile.ChapterName}",
                csvFiles.Count == 0 ? 100 : fileIndex * 80d / csvFiles.Count,
                fileIndex,
                csvFiles.Count,
                changes.Count,
                warnings.Count,
                Path.GetFileName(csvFile.CsvPath)));

            var document = _storyDocumentRepository.Load(csvFile.Chapter);
            var rows = document.Rows;
            var changed = false;
            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                var context = new StoryIndexRowContext(csvFile, rows[rowIndex], rowIndex, changes, warnings);
                changed |= updateRow(context);
            }

            if (changed)
            {
                _storyDocumentRepository.Save(csvFile.Chapter, document);
                changedCsvPaths.Add(csvFile.CsvPath);
            }
        }

        progress?.Report(new AssetIndexSyncProgress("索引同步检查完成。", 100, csvFiles.Count, csvFiles.Count, changes.Count, warnings.Count, null));
        return new AssetIndexSyncResult(title, csvFiles.Count, changedCsvPaths.Count, changes.Count, warnings.Count, changedCsvPaths, changes, warnings);
    }

    /// <summary>
    /// 找"这一号素材被哪些句子引用"。只读：只加载章节文档、不改不存。
    ///
    /// 用途是背景图的**影响面** —— 改序或删除前/后能一眼看到"会动到哪几句"，
    /// 而不是等打开章节时靠身份指纹报错。按 项目 → 章节 顺序返回。
    /// </summary>
    public List<StoryAssetReference> CollectAssetReferences(
        AssetLibraryInfo assetLibrary,
        string columnName,
        int assetIndex)
    {
        var references = new List<StoryAssetReference>();
        if (assetIndex < 0)
        {
            return references;
        }

        foreach (var csvFile in GetRelatedStoryCsvFiles(assetLibrary))
        {
            if (!_storyDocumentRepository.Exists(csvFile.Chapter))
            {
                continue;
            }

            StoryDocument document;
            try
            {
                document = _storyDocumentRepository.Load(csvFile.Chapter);
            }
            catch (Exception)
            {
                // 读不动某一章就跳过 —— 统计引用不该因为一章坏掉整页打不开。
                continue;
            }

            for (var rowIndex = 0; rowIndex < document.Rows.Count; rowIndex++)
            {
                var row = document.Rows[rowIndex];
                if (ParseInt(row.Get(columnName)) != assetIndex)
                {
                    continue;
                }

                references.Add(new StoryAssetReference(
                    csvFile.Project,
                    csvFile.Chapter,
                    rowIndex,
                    row.Get("Name"),
                    BuildReferenceSnippet(row.Get("Tesxt"))));
            }
        }

        return references;
    }

    /// <summary>
    /// 统计某个索引列中每个下标的引用次数（一次遍历所有相关章节，只读）。
    /// 供按使用频率排序素材使用，避免逐个下标重复加载章节。
    /// </summary>
    public Dictionary<int, int> CountAssetReferences(AssetLibraryInfo assetLibrary, string columnName)
    {
        var counts = new Dictionary<int, int>();
        foreach (var csvFile in GetRelatedStoryCsvFiles(assetLibrary))
        {
            if (!_storyDocumentRepository.Exists(csvFile.Chapter))
            {
                continue;
            }

            StoryDocument document;
            try
            {
                document = _storyDocumentRepository.Load(csvFile.Chapter);
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var row in document.Rows)
            {
                var index = ParseInt(row.Get(columnName));
                if (index >= 0)
                {
                    counts[index] = counts.GetValueOrDefault(index) + 1;
                }
            }
        }

        return counts;
    }

    /// <summary>
    /// 角色被删掉之后，把剧情表格里指向它的格子清空。
    ///
    /// 【为什么必须有这一步】用户 2026-12-03：「我刚才删除了一个角色，结果是秒删除，
    /// 好像没有做对应的剧情表格更新？」
    /// 原来的删除只**统计**引用写进警告文案，然后直接删目录 ——
    /// 表格里 TalkChar / Chara1..5 仍然留着这个名字，进章节看到的就是"空角色"，
    /// 而那些台词再也绑不回任何人。
    ///
    /// 【清空而不是删行】台词本身是内容，不能因为角色没了就丢；
    /// 清空后这一句退化成旁白（见 StoryRowNormalizationService 对空 TalkChar 的处理）。
    ///
    /// 【图层列一起清】角色没了，TalkBody / Body1 这些下标指向的图层也不存在了。
    /// 留着的话下次规整/删除图层时会按"引用了被删的图层"报一堆警告。
    ///
    /// 返回改动过的章节路径，调用方拿去提示"更新了哪几章"。
    /// </summary>
    public IReadOnlyList<string> ClearCharacterReferences(
        AssetLibraryInfo assetLibrary,
        CharacterInfo character)
    {
        var result = UpdateStoryRowsForAssetLibrary(assetLibrary, row =>
        {
            var changed = false;
            for (var slotIndex = 0; slotIndex <= 5; slotIndex++)
            {
                var characterColumn = GetStoryCharacterColumn(slotIndex);
                if (!StoryCharacterMatches(row.Get(characterColumn), character))
                {
                    continue;
                }

                row.Set(characterColumn, string.Empty);
                changed = true;

                // 角色位空了，这一位上的图层下标也该跟着清 —— 否则会留下"没有角色却有表情编号"的脏数据。
                foreach (var prefix in new[] { "Body", "Face", "Adorn", "Vfx" })
                {
                    var layerColumn = GetStoryLayerColumn(slotIndex, prefix);
                    if (!string.IsNullOrWhiteSpace(row.Get(layerColumn)))
                    {
                        row.Set(layerColumn, string.Empty);
                    }
                }
            }

            return changed;
        });

        return result.ChangedChapterPaths;
    }

    /// <summary>角色被哪些句子引用（六个位：说话人 + 1~5 号位）。只读。</summary>
    public List<StoryAssetReference> CollectCharacterReferences(
        AssetLibraryInfo assetLibrary,
        CharacterInfo character)
    {
        return CollectCharacterRows(
            assetLibrary,
            character,
            "Body",
            (_, _, _) => true);
    }

    /// <summary>
    /// 角色的某个图层被哪些句子引用。
    /// 服装/表情/滤镜是 0 起下标，装饰在剧情里是 1 起（0 = 无装饰），这里统一换算好。
    /// </summary>
    public List<StoryAssetReference> CollectCharacterLayerReferences(
        AssetLibraryInfo assetLibrary,
        CharacterInfo character,
        CharacterLayerKind layerKind,
        int assetIndex)
    {
        if (assetIndex < 0)
        {
            return [];
        }

        var fieldPrefix = GetStoryLayerFieldPrefix(layerKind);
        return CollectCharacterRows(
            assetLibrary,
            character,
            fieldPrefix,
            (row, _, layerColumn) =>
            {
                var storyIndex = ParseInt(row.Get(layerColumn));
                return layerKind == CharacterLayerKind.Adorn
                    ? storyIndex > 0 && storyIndex - 1 == assetIndex
                    : storyIndex == assetIndex;
            });
    }

    private List<StoryAssetReference> CollectCharacterRows(
        AssetLibraryInfo assetLibrary,
        CharacterInfo character,
        string fieldPrefix,
        Func<StoryRow, int, string, bool> matchesLayer)
    {
        var references = new List<StoryAssetReference>();
        foreach (var csvFile in GetRelatedStoryCsvFiles(assetLibrary))
        {
            if (!_storyDocumentRepository.Exists(csvFile.Chapter))
            {
                continue;
            }

            StoryDocument document;
            try
            {
                document = _storyDocumentRepository.Load(csvFile.Chapter);
            }
            catch
            {
                continue;
            }

            for (var rowIndex = 0; rowIndex < document.Rows.Count; rowIndex++)
            {
                var row = document.Rows[rowIndex];
                var matched = false;
                for (var slotIndex = 0; slotIndex <= 5; slotIndex++)
                {
                    var characterValue = row.Get(GetStoryCharacterColumn(slotIndex));
                    if (!StoryCharacterMatches(characterValue, character))
                    {
                        continue;
                    }

                    // 同一个角色可能同时出现在好几个位；某一位的图层不匹配，
                    // 不能因此跳过后面的位（否则引用统计会漏）。
                    var layerColumn = GetStoryLayerColumn(slotIndex, fieldPrefix);
                    matched |= matchesLayer(row, slotIndex, layerColumn);
                }

                if (!matched)
                {
                    continue;
                }

                references.Add(new StoryAssetReference(
                    csvFile.Project,
                    csvFile.Chapter,
                    rowIndex,
                    row.Get("Name"),
                    BuildReferenceSnippet(row.Get("Tesxt"))));
            }
        }

        return references;
    }

    /// <summary>特殊音效引用：在每句的 <c>Custom</c> 函数串里找 <c>Scene_n</c>。</summary>
    public List<StoryAssetReference> CollectSoundEffectReferences(
        AssetLibraryInfo assetLibrary,
        string soundEffectIndicator,
        int assetIndex)
    {
        return CollectFunctionReferences(
            assetLibrary,
            value => StoryFunctionService.TryParseSoundEffectIndex(
                value,
                out var index,
                soundEffectIndicator) && index == assetIndex);
    }

    /// <summary>视频引用：在每句的 <c>Custom</c> 函数串里找 <c>MedPlay_n</c>。</summary>
    public List<StoryAssetReference> CollectVideoReferences(
        AssetLibraryInfo assetLibrary,
        string videoIndicator,
        int assetIndex)
    {
        return CollectFunctionReferences(
            assetLibrary,
            value => StoryFunctionService.TryParseVideoIndex(
                value,
                out var index,
                videoIndicator) && index == assetIndex);
    }

    private List<StoryAssetReference> CollectFunctionReferences(
        AssetLibraryInfo assetLibrary,
        Func<string, bool> matchesFunction)
    {
        var references = new List<StoryAssetReference>();
        foreach (var csvFile in GetRelatedStoryCsvFiles(assetLibrary))
        {
            if (!_storyDocumentRepository.Exists(csvFile.Chapter))
            {
                continue;
            }

            StoryDocument document;
            try
            {
                document = _storyDocumentRepository.Load(csvFile.Chapter);
            }
            catch
            {
                continue;
            }

            for (var rowIndex = 0; rowIndex < document.Rows.Count; rowIndex++)
            {
                var row = document.Rows[rowIndex];
                if (!StoryFunctionService.SplitFunctionValues(row.Get("Custom")).Any(matchesFunction))
                {
                    continue;
                }

                references.Add(new StoryAssetReference(
                    csvFile.Project,
                    csvFile.Chapter,
                    rowIndex,
                    row.Get("Name"),
                    BuildReferenceSnippet(row.Get("Tesxt"))));
            }
        }

        return references;
    }

    /// <summary>引用列表里那句台词的短摘要：压成一行、超长截断。</summary>
    private static string BuildReferenceSnippet(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var singleLine = text
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
        return singleLine.Length <= 30 ? singleLine : singleLine[..30] + "…";
    }

    private List<RelatedStoryCsvFile> GetRelatedStoryCsvFiles(AssetLibraryInfo assetLibrary)
    {
        var result = new List<RelatedStoryCsvFile>();
        foreach (var project in _getProjects())
        {
            var projectAssetLibrary = _resolveProjectAssetLibrary(project);
            if (projectAssetLibrary is null || !PathsEqual(projectAssetLibrary.Path, assetLibrary.Path))
            {
                continue;
            }

            var chaptersFolderPath = _getChaptersFolderPath(project);
            if (!Directory.Exists(chaptersFolderPath))
            {
                continue;
            }

            foreach (var chapter in Directory.EnumerateDirectories(chaptersFolderPath).Select(_readChapterInfo))
            {
                if (_storyDocumentRepository.Exists(chapter))
                {
                    result.Add(new RelatedStoryCsvFile(
                        project,
                        chapter,
                        _storyDocumentRepository.GetDocumentPath(chapter)));
                }
            }
        }

        return result
            .OrderBy(file => file.ProjectName)
            .ThenBy(file => file.Project.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(file => ChapterCodeService.GetSortKey(file.Chapter, file.Project.Code))
            .ThenBy(file => file.CsvPath)
            .ToList();
    }

    /// <summary>
    /// 「只改了备注（文件名里的标签）」时用：号没变、位置没变，所以剧情里的**索引不用动**；
    /// 但**身份指纹记的是文件名**，必须跟着改 —— 否则下次打开章节会报一片
    /// 「记录里那张素材已不在列表里」（用户 2026-10-17 在工具箱里改备注后遇到的就是这个）。
    /// </summary>
    public StoryAssetIdentityRenameResult RenameAssetIdentity(
        AssetLibraryInfo assetLibrary,
        string columnName,
        string oldFileName,
        string newFileName)
    {
        if (string.IsNullOrWhiteSpace(oldFileName) ||
            string.IsNullOrWhiteSpace(newFileName) ||
            string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
        {
            return new StoryAssetIdentityRenameResult([]);
        }

        return UpdateStoryRowsForAssetLibrary(assetLibrary, row =>
        {
            if (!row.AssetIdentities.TryGetValue(columnName, out var recorded) ||
                !string.Equals(recorded, oldFileName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            row.AssetIdentities[columnName] = newFileName;
            return true;
        });
    }

    private StoryAssetIdentityRenameResult UpdateStoryRowsForAssetLibrary(
        AssetLibraryInfo assetLibrary,
        Func<StoryRow, bool> updateRow)
    {
        var changedChapterPaths = new List<string>();
        foreach (var project in _getProjects())
        {
            var projectAssetLibrary = _resolveProjectAssetLibrary(project);
            if (projectAssetLibrary is null || !PathsEqual(projectAssetLibrary.Path, assetLibrary.Path))
            {
                continue;
            }

            var chaptersFolderPath = _getChaptersFolderPath(project);
            if (!Directory.Exists(chaptersFolderPath))
            {
                continue;
            }

            foreach (var chapter in Directory.EnumerateDirectories(chaptersFolderPath).Select(_readChapterInfo))
            {
                if (!_storyDocumentRepository.Exists(chapter))
                {
                    continue;
                }

                var document = _storyDocumentRepository.Load(chapter);
                var changed = false;
                foreach (var row in document.Rows)
                {
                    changed |= updateRow(row);
                }

                if (!changed)
                {
                    continue;
                }

                _storyDocumentRepository.Save(chapter, document);
                changedChapterPaths.Add(chapter.Path);
            }
        }

        return new StoryAssetIdentityRenameResult(changedChapterPaths);
    }

    private static bool TryRecordStoryLayerRemap(
        StoryIndexRowContext rowContext,
        string assetLabel,
        string columnName,
        CharacterLayerKind layerKind,
        IReadOnlyDictionary<int, int> indexRemap,
        IReadOnlyDictionary<int, string> oldLabels,
        IReadOnlyDictionary<int, string> newLabels,
        int assetCount,
        int? deletedAssetIndex = null)
    {
        var storyIndex = ParseInt(rowContext.Row.Get(columnName));
        if (layerKind == CharacterLayerKind.Adorn)
        {
            if (storyIndex <= 0)
            {
                return false;
            }

            var oldAssetIndex = storyIndex - 1;
            if (deletedAssetIndex is not null && oldAssetIndex == deletedAssetIndex.Value)
            {
                return ResetDeletedStoryLayerReference(rowContext, assetLabel, columnName, storyIndex, oldAssetIndex, oldLabels);
            }

            return TryRecordStoryIndexRemap(
                rowContext,
                assetLabel,
                columnName,
                oldAssetIndex,
                storyIndex,
                indexRemap,
                oldLabels,
                newLabels,
                assetCount,
                out var warning,
                newStoryIndexOffset: 1,
                validStoryIndexOffset: 1) || AddWarning(rowContext, warning);
        }

        if (deletedAssetIndex is not null && storyIndex == deletedAssetIndex.Value && storyIndex != 0)
        {
            return ResetDeletedStoryLayerReference(rowContext, assetLabel, columnName, storyIndex, storyIndex, oldLabels);
        }

        return TryRecordStoryIndexRemap(rowContext, assetLabel, columnName, storyIndex, storyIndex, indexRemap, oldLabels, newLabels, assetCount, out var directWarning) ||
            AddWarning(rowContext, directWarning);
    }

    /// <summary>
    /// 被删除的那一张自己：所有引用重置为 0。
    /// 服装/表情的 0 是列表第一张（剧情没有“空身体/空表情”），装饰的 0 是“无装饰”。
    /// 留着旧号会静默指到后面补位上来的另一张，比归零更难发现。
    /// </summary>
    private static bool ResetDeletedStoryLayerReference(
        StoryIndexRowContext rowContext,
        string assetLabel,
        string columnName,
        int oldStoryValue,
        int oldAssetIndex,
        IReadOnlyDictionary<int, string> oldLabels)
    {
        rowContext.Row.Set(columnName, "0");
        rowContext.Changes.Add(rowContext.CreateChange(
            columnName,
            oldStoryValue.ToString(),
            "0",
            FormatAssetIndexLabel(oldStoryValue, oldLabels.TryGetValue(oldAssetIndex, out var oldLabel) ? oldLabel : string.Empty),
            $"0 / {assetLabel}已删除"));
        return true;
    }

    private static bool TryRecordStoryIndexRemap(
        StoryIndexRowContext rowContext,
        string assetLabel,
        string columnName,
        int oldAssetIndex,
        int oldStoryValue,
        IReadOnlyDictionary<int, int> indexRemap,
        IReadOnlyDictionary<int, string> oldLabels,
        IReadOnlyDictionary<int, string> newLabels,
        int assetCount,
        out AssetIndexWarning? warning,
        int newStoryIndexOffset = 0,
        int validStoryIndexOffset = 0)
    {
        warning = null;
        if (oldAssetIndex < 0 || oldAssetIndex >= assetCount)
        {
            warning = rowContext.CreateWarning(columnName, $"{assetLabel} 索引 {oldStoryValue} 超出当前素材数量 {assetCount}，未自动改动。可在章节卡右键使用“修复”检查。");
            return false;
        }

        if (!indexRemap.TryGetValue(oldAssetIndex, out var newAssetIndex) || oldAssetIndex == newAssetIndex)
        {
            return false;
        }

        var newStoryValue = newAssetIndex + newStoryIndexOffset;
        rowContext.Row.Set(columnName, newStoryValue.ToString());
        // 改了"号"，同一件事也必须落到**身份指纹**上：否则下次打开章节，校验会把这次
        // **有意的**重定向当成"被人动过"，白白报一片（指纹记的是文件名）。
        if (newLabels.TryGetValue(newAssetIndex, out var newIdentity) && !string.IsNullOrWhiteSpace(newIdentity))
        {
            rowContext.Row.AssetIdentities[columnName] = newIdentity;
        }
        rowContext.Changes.Add(rowContext.CreateChange(
            columnName,
            oldStoryValue.ToString(),
            newStoryValue.ToString(),
            FormatAssetIndexLabel(oldStoryValue, oldLabels.TryGetValue(oldAssetIndex, out var oldLabel) ? oldLabel : string.Empty),
            FormatAssetIndexLabel(newStoryValue, newLabels.TryGetValue(newAssetIndex, out var newLabel) ? newLabel : string.Empty)));

        if (newAssetIndex < 0 || newAssetIndex >= assetCount + validStoryIndexOffset)
        {
            warning = rowContext.CreateWarning(columnName, $"{assetLabel} remap 后索引 {newStoryValue} 仍然超出当前素材数量 {assetCount}。");
        }

        return true;
    }

    private static bool AddWarning(StoryIndexRowContext rowContext, AssetIndexWarning? warning)
    {
        if (warning is null)
        {
            return false;
        }

        rowContext.Warnings.Add(warning);
        return false;
    }

    private static string FormatAssetIndexLabel(int index, string label)
    {
        return string.IsNullOrWhiteSpace(label) ? index.ToString() : $"{index} / {label}";
    }

    private static bool StoryCharacterMatches(string value, CharacterInfo character)
    {
        return string.Equals(value, character.Code, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, character.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetStoryCharacterColumn(int slotIndex)
    {
        return slotIndex == 0 ? "TalkChar" : $"Chara{slotIndex}";
    }

    private static string GetStoryLayerColumn(int slotIndex, string fieldPrefix)
    {
        return slotIndex == 0 ? $"Talk{fieldPrefix}" : $"{fieldPrefix}{slotIndex}";
    }

    private static string GetStoryLayerFieldPrefix(CharacterLayerKind layerKind)
    {
        return layerKind switch
        {
            CharacterLayerKind.Cloth => "Body",
            CharacterLayerKind.Face => "Face",
            CharacterLayerKind.Adorn => "Adorn",
            CharacterLayerKind.Vfx => "Vfx",
            _ => "Body"
        };
    }
}
