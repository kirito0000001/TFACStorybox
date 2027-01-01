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
    /// <summary>
    /// 同步状态的结构版本。**升一次 = 老状态做一次全量校验**（见
    /// <c>requiresVerifiedTableSync</c>）。
    ///
    /// 【4 → 5 的原因】
    /// 老版本把"这一轮没写的表"也当成已同步记进 <c>SourceHashes</c>（计划时全量算、
    /// 成功后整体覆盖），结果表一旦被外部改旧，差分永远判定"没变化"，错位修不回来。
    /// 现在改成"只有真写过的表才记账"，并给表记内容指纹；升版本让老状态先全表重写一遍，
    /// 顺便把指纹补上。
    /// </summary>
    private const int CurrentUnrealSyncStateVersion = 5;
    public const string MusicPlayerBlueprintAssetPath = UnrealSyncPathPolicy.MusicPlayerAsset;
    public const string StoryBranchDataTableAssetPath = UnrealSyncPathPolicy.StoryBranchTableAsset;
    public const string ImportDetailsFileName = "gal-sync-import-details.json";
    private const string InvalidUnrealObjectNameCharacters = "\\:*?\"<>|' ,/.&!~@#(){}[]=;^%$`";

    /// <summary>
    /// 删除组里"这个目录什么都不该留"用的空期望集合。
    /// 单独建一个共享实例，是因为它只读、而且会在每个角色目录上被取一次。
    /// </summary>
    private static readonly HashSet<string> EmptyExpectedAssetNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// "这份计划没有成员哈希"时用的空表。
    /// 单独一份只读实例，省得每个待丢弃的计划都 new 一个字典。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> EmptyAtlasHashes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly JsonSerializerOptions _jsonOptions;
    private readonly StoryCsvService _storyCsvService;
    private readonly StoryDocumentRepository _storyDocumentRepository;

    /// <summary>单次同步的超时。</summary>
    private static readonly TimeSpan UnrealSyncTimeout = TimeSpan.FromMinutes(30);

    /// <summary>在线 / 离线的选路与启动构造。见 <see cref="UnrealPythonTaskExecutionService"/>。</summary>
    private readonly UnrealPythonTaskExecutionService _taskExecutionService = new();

    public UnrealSyncService()
        : this(new JsonSerializerOptions { WriteIndented = true }, new StoryCsvService())
    {
    }

    public UnrealSyncService(JsonSerializerOptions jsonOptions)
        : this(jsonOptions, new StoryCsvService())
    {
    }

    public UnrealSyncService(JsonSerializerOptions jsonOptions, StoryCsvService storyCsvService)
    {
        _jsonOptions = jsonOptions;
        _storyCsvService = storyCsvService;
        _storyDocumentRepository = new StoryDocumentRepository(jsonOptions);
    }

    public UnrealSyncChangePlan BuildChangePlan(
        UnrealSyncContext context,
        bool forceFullSync,
        IReadOnlyList<CharacterInfo> characters,
        IReadOnlyList<ImageSetSyncInput> imageSets,
        IReadOnlyCollection<string> musicPaths,
        IReadOnlyCollection<string> ambientPaths,
        IReadOnlyCollection<string> soundEffectPaths,
        IReadOnlyCollection<string> voicePaths,
        IReadOnlyCollection<string> movieAudioPaths,
        ProjectVoiceMapState voiceMapState,
        IReadOnlyList<UnrealStoryTableSyncEntry> allStoryTables,
        Func<CharacterInfo, IReadOnlyDictionary<string, string>> getPortraitPreviewPathsByLayerFileName,
        LustrationAtlasPreparation? atlasPreparation = null)
    {
        var syncState = ReadState(context);
        var requiresVerifiedTableSync = syncState.StateVersion < CurrentUnrealSyncStateVersion;

        // 图集索引：一次计划只建一份，下面导入组 / 数据行 / 删除组三处共用。
        // 纯图片模式下是 Empty，三处的分支都会自然退化成"全是贴图"。
        //
        // 真正同步时调用方会先把图集合约打好、把准备结果传进来（那边已经建过索引、
        // 也拿到了每格的矩形）；检测差异时不传 —— 检测不该为了看差异去跑 Pillow。
        var atlasIndex = atlasPreparation?.Index ?? BuildLustrationAtlasIndex(context, characters);

        // ⚠️ 成员哈希**只有真同步时才算**（准备结果里带）。
        // 检测差异这条路上不算：它要为每张成员图读一遍文件，而检测根本用不到这个值 ——
        // 上一轮"要不要重打"的判断只在打包前做一次。
        // 代价是"没有准备结果时写出来的 AtlasHashes 是空的"，但那种情况只会出现在
        // 计划被丢弃的检测里；真同步永远带着准备结果。
        var atlasHashes = atlasPreparation?.MemberHashes ?? EmptyAtlasHashes;

        // 背景图这一版只有一处**只有它才需要**的用处：写 UI_Story 的变量。
        // 用前缀把它挑出来 —— 以后加图集分类时，这里一个字都不用动
        // （前提是不要写"第一个就是背景图"那种假设，所以我没按下标取）。
        var backgroundPaths = imageSets
            .FirstOrDefault(set => set.Prefix == ImageSetPrefix.Background)
            ?.FilePaths ?? [];

        // 道具图同理：按前缀挑，不按下标。写进 UI_Story 的 ItemMaps。
        var propImagePaths = imageSets
            .FirstOrDefault(set => set.Prefix == ImageSetPrefix.Prop)
            ?.FilePaths ?? [];

        // 视频源同样按前缀挑（MV），写进 UI_Story 的 MediaMaps。
        var videoPaths = imageSets
            .FirstOrDefault(set => set.Prefix == VideoAssetService.Prefix)
            ?.FilePaths ?? [];

        var allImportGroups = BuildImportGroups(
                context,
                characters,
                imageSets,
                musicPaths,
                ambientPaths,
                soundEffectPaths,
                voicePaths,
                movieAudioPaths,
                atlasIndex)
            .Concat(context.AssetLibrary.IsPortraitPreviewEnabled
                ? BuildPortraitPreviewImportGroups(context, characters, getPortraitPreviewPathsByLayerFileName)
                : [])
            .ToList();
        var sourceHashes = ComputeSourceHashes(
            allImportGroups,
            allStoryTables,
            syncState,
            forceFullSync,
            out var sourceFingerprints,
            out var localFileFingerprints);
        var directoryStamps = CollectDirectoryStamps(context, localFileFingerprints.Keys);
        // 计划还依赖一批**不是导入素材**的 JSON：角色名/颜色、章节的 story.document、
        // 语音映射、语种列表。它们改了不会动任何素材文件，所以不会出现在
        // ComputeSourceHashes 里；不让它们进指纹，复用的计划就会漏掉这些改动。
        AddPlanMetadataFingerprints(context, localFileFingerprints);

        // 表资产也进"输入快照"：在编辑器里保存一次表，改的是 .uasset 的 mtime，
        // 源 CSV 和目录 mtime 都不动 —— 不把表文件算进来，复用就会漏掉"表被改过"。
        foreach (var table in allStoryTables)
        {
            var tableFilePath = AssetObjectPathToFilePath(context, table.TableAsset);
            if (File.Exists(tableFilePath))
            {
                localFileFingerprints[tableFilePath] = DescribeSourceFingerprint(tableFilePath);
            }
        }
        // 逐项算进组原因并记进组里：清单会带给脚本写进导入明细，
        // 界面也用它汇总"这次为什么重导"。
        var importGroups = new List<UnrealSyncImportGroup>();
        foreach (var group in allImportGroups)
        {
            var selectedFiles = new List<string>();
            var reasons = new Dictionary<string, UnrealSyncImportReason>(StringComparer.OrdinalIgnoreCase);
            foreach (var sourcePath in group.Files)
            {
                var reason = ResolveImportReason(
                    context, group.Destination, sourcePath, syncState, sourceHashes, forceFullSync);
                if (reason == UnrealSyncImportReason.None)
                {
                    continue;
                }

                selectedFiles.Add(sourcePath);
                reasons[BuildAssetObjectPath(group.Destination, sourcePath)] = reason;
            }

            if (selectedFiles.Count > 0)
            {
                importGroups.Add(new UnrealSyncImportGroup(
                    group.Destination,
                    selectedFiles,
                    group.SoundClassPath,
                    reasons));
            }
        }

        var deleteGroups = BuildDeleteGroups(
            context,
            characters,
            imageSets,
            movieAudioPaths,
            musicPaths,
            ambientPaths,
            soundEffectPaths,
            voicePaths,
            allStoryTables,
            getPortraitPreviewPathsByLayerFileName,
            syncState,
            atlasIndex);

        // 删除范围的两条规则：
        //
        //   1. **工具箱独占的子目录** → 清空（"素材文件夹里不能有别的"）。
        //      背景图 ImageS/Background_Image/PlotUse、BGM Sound/BGM/PlotUse、
        //      语音 Sound/Voice/<章节>/、ExcelTexts —— 这些目录里只有工具箱的东西。
        //
        //   2. **和工程共用的目录** → 只删**工具箱自己写过的那些**（名单来自同步状态）。
        //      Sound/Scene_Effect 就是这一类：里面同时住着工程自己的
        //      MetaScene / Scene_Class，整目录清一次就把它俩清掉了。
        //
        // 路径在工具箱的落点里，不等于这个目录归工具箱；还要看目录里有没有工程自己的资产。
        //
        // 补一条相关的：**引用还没改好就删** 是另一个坑（写 BGMaps 失败、删除照跑，
        // 于是引用全断）。那道闸门加在脚本里 —— 删之前先看有没有失败项，不在这一层。

        // ── 素材改名：能改名就不要"删旧 + 导新" ──────────────────────
        //
        // 源文件改名时用 Unreal 的重命名保留资产引用；直接删旧导新会打断所有旧引用。
        //
        // ⚠️ 顺序很关键：**先认出改名，再把它从删除组里摘掉**。
        // 不摘的话，计划表上会同时出现"改名"和"删除同一个旧路径"两条互相矛盾的行 ——
        // 虽然实际执行时旧路径已经不存在、删除是空操作，但看的人会以为工具在乱来。
        var renames = BuildUnrealSyncRenameEntries(context, allImportGroups, deleteGroups, sourceHashes, syncState);
        if (renames.Count > 0)
        {
            var renamedSourcePaths = renames
                .Select(entry => entry.SourceObjectPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            deleteGroups = deleteGroups
                .Select(group => group with
                {
                    Assets = group.Assets.Where(asset => !renamedSourcePaths.Contains(asset)).ToList()
                })
                .Where(group => group.Assets.Count > 0)
                .ToList();
        }

        // 表资产的"内容指纹"：CSV 没变、表资产却被外部重导/改过，也必须重写。
        // 只在增量这条路逐张比 —— 全量反正都要写，比了也是白花时间。
        var allStoryTableAssets = allStoryTables
            .Select(entry => entry.TableAsset)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var storyTables = forceFullSync || requiresVerifiedTableSync
            ? allStoryTables.ToList()
            : allStoryTables
                .Where(entry =>
                    SourceFileNeedsAssetUpdate(context, entry.CsvPath, entry.TableAsset, syncState, sourceHashes) ||
                    StoryTableAssetChanged(context, entry.TableAsset, syncState))
                .ToList();
        // 这一轮**真写**的表。写状态时只有它们能把源哈希记成已同步 ——
        // 跳过的表一旦被记账，下一轮比对就永远相等，那张表再也补不回来。
        var storyTableWriteAssets = storyTables
            .Select(entry => entry.TableAsset)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 特殊音效写变量列表，不再生成/导入旧的素材索引表。

        // 剧情选项分支和语音行号都要读全部章节文档；这里**只加载一次**，两段共用。
        // 原先两段各自 new ProjectWorkspaceService + 逐章 Load，同一份 JSON 每轮计划读两遍。
        var chapterDocuments = LoadChapterDocuments(context);
        var storyBranches = BuildStoryBranchSyncEntries(context, allStoryTables, chapterDocuments);
        var storyBranchesHash = ComputeSha256Hex(
            "story-branches-v2|" + JsonSerializer.Serialize(storyBranches, _jsonOptions));
        var storyBranchAssetFilePath = UnrealObjectPathToContentFilePath(context, StoryBranchDataTableAssetPath);
        var currentStoryBranchAssetHash = File.Exists(storyBranchAssetFilePath)
            ? ComputeFileHash(storyBranchAssetFilePath)
            : string.Empty;
        // 旧状态记过分支、现在章节被删光时也要再走一次：Sources 为空时
        // 脚本会清掉 AllRoad 里指向已删除 ExcelTexts 表的托管条目。
        var storyBranchesChanged =
            (storyBranches.Count > 0 || !string.IsNullOrWhiteSpace(syncState.StoryBranchesHash)) &&
            (forceFullSync ||
             requiresVerifiedTableSync ||
             !string.Equals(syncState.StoryBranchesHash, storyBranchesHash, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(syncState.StoryBranchesAssetHash, currentStoryBranchAssetHash, StringComparison.OrdinalIgnoreCase) ||
             !File.Exists(storyBranchAssetFilePath));

        // 两个槽位：主语言（语种列表第一个）→ VoiceMaps，次级（第二个）→ VoiceSubMaps。
        // 配了三种以上会在 BuildVoiceMaps 里抛异常，同步根本不会开跑。
        var (voiceMaps, voiceSubMaps) = BuildVoiceMaps(context, allStoryTables, voiceMapState, chapterDocuments);
        // 哈希升到 v2：结构从"一个列表"变成"主 + 次两份"，老状态必须重写一遍。
        var voiceMapsHash = ComputeSha256Hex(
            "music-player-voice-maps-v2|" + JsonSerializer.Serialize(new { Primary = voiceMaps, Secondary = voiceSubMaps }, _jsonOptions));
        // 没有剧情表但旧状态记过语音映射时也要走一次空计划：否则删光章节后
        // MusicPlayer 里的 VoiceMaps 还指着已经删掉的 ExcelTexts 表。
        var voiceMapsChanged =
            (allStoryTables.Count > 0 || !string.IsNullOrWhiteSpace(syncState.VoiceMapsHash)) &&
            (forceFullSync ||
                requiresVerifiedTableSync ||
                !string.Equals(syncState.VoiceMapsHash, voiceMapsHash, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(UnrealObjectPathToContentFilePath(context, MusicPlayerBlueprintAssetPath)));

        // 形态进哈希：同一批源图在两种形态下对应**不同的资产路径**
        // （纯图片是贴图、图集是精灵），不进哈希的话切了形态哈希还是老值，
        // 就不会触发全量，上一形态的资产会当孤儿留在目标工程里。
        // 版本号同时从 v3 抬到 v4：结构体元素类型刚放宽到 UObject，
        // 老状态里记的贴图路径虽然还认得，但让这一轮重来一次更干净。
        var lustrationModeToken = context.LustrationMode.ToHashToken();
        var lustrationRows = BuildLustrationSyncEntries(context, characters, atlasIndex);
        var lustrationHash = ComputeSha256Hex($"lustration-dataasset-v4-{lustrationModeToken}-preserve-vfx|" + JsonSerializer.Serialize(lustrationRows, _jsonOptions));
        var lustrationAssetPath = UnrealSyncPathPolicy.LustrationInfoAsset;
        var lustrationAssetFilePath = AssetObjectPathToFilePath(context, lustrationAssetPath);
        var lustrationChanged =
            forceFullSync ||
            !File.Exists(lustrationAssetFilePath) ||
            !string.Equals(syncState.LustrationHash, lustrationHash, StringComparison.OrdinalIgnoreCase);

        var portraitRows = context.AssetLibrary.IsPortraitPreviewEnabled
            ? BuildPortraitSyncEntries(context, characters, getPortraitPreviewPathsByLayerFileName)
            : [];
        var portraitsHash = context.AssetLibrary.IsPortraitPreviewEnabled
            ? ComputeSha256Hex("portrait-dataasset-v1|" + JsonSerializer.Serialize(portraitRows, _jsonOptions))
            : string.Empty;
        var portraitsAssetPath = UnrealSyncPathPolicy.PortraitsInfoAsset;
        var portraitsAssetFilePath = AssetObjectPathToFilePath(context, portraitsAssetPath);
        var portraitsChanged =
            context.AssetLibrary.IsPortraitPreviewEnabled &&
            (forceFullSync ||
                !File.Exists(portraitsAssetFilePath) ||
                !string.Equals(syncState.PortraitsHash, portraitsHash, StringComparison.OrdinalIgnoreCase));

        var importCount = importGroups.Sum(group => group.Files.Count);
        var deleteCount = deleteGroups.Sum(group => group.Assets.Count);
        var storyTableCount = storyTables.Count;
        var totalChanged = importCount + deleteCount + storyTableCount +
            (storyBranchesChanged ? 1 : 0) +
            (voiceMapsChanged ? 1 : 0) +
            (lustrationChanged ? 1 : 0) +
            (portraitsChanged ? 1 : 0);
        var changeItems = new List<string>();
        if (importCount > 0)
        {
            changeItems.Add($"新增或更新素材：{importCount} 个");
        }
        if (deleteCount > 0)
        {
            changeItems.Add($"清理虚幻中的多余素材：{deleteCount} 个");
        }
        if (storyTableCount > 0)
        {
            changeItems.Add($"更新剧情表：{storyTableCount} 张");
        }
        if (storyBranchesChanged)
        {
            changeItems.Add($"更新剧情选项分支：{storyBranches.Sum(source => source.Routes.Count)} 条");
        }
        if (voiceMapsChanged)
        {
            changeItems.Add($"更新剧情语音映射：{voiceMaps.Sum(entry => entry.AssignedCount)} 条");
        }
        if (lustrationChanged)
        {
            changeItems.Add($"更新立绘数据：{lustrationRows.Count} 个角色");
        }
        if (portraitsChanged)
        {
            changeItems.Add($"更新小预览数据：{portraitRows.Count} 个角色");
        }

        var unchangedItems = new List<string>();
        if (importCount == 0)
        {
            unchangedItems.Add("素材文件：没有变化");
        }
        if (deleteCount == 0)
        {
            unchangedItems.Add("多余素材：无需清理");
        }
        if (storyTableCount == 0)
        {
            unchangedItems.Add("剧情表：没有变化");
        }
        if (!storyBranchesChanged)
        {
            unchangedItems.Add(storyBranches.Count > 0
                ? "剧情选项分支：没有变化"
                : "剧情选项分支：尚未配置");
        }
        if (!voiceMapsChanged)
        {
            unchangedItems.Add("剧情语音映射：没有变化");
        }
        if (!lustrationChanged)
        {
            unchangedItems.Add("立绘数据：没有变化");
        }
        if (!portraitsChanged)
        {
            unchangedItems.Add(context.AssetLibrary.IsPortraitPreviewEnabled
                ? "小预览数据：没有变化"
                : "小预览数据：未启用");
        }

        var summary = totalChanged == 0
            ? "当前内容与虚幻项目一致，无需同步。"
            : forceFullSync
                ? $"已准备全部重新同步，共处理 {totalChanged} 项：{string.Join("；", changeItems)}。"
                : $"本次同步将处理 {totalChanged} 项：{string.Join("；", changeItems)}。";

        // 变量写入计划（背景图 / BGM / 环境音三个列表）。
        // 「要不要写」不在这里做增量判断：值一样时 GALLibrary 的写入器会直接跳过，
        // CDO 那条也只是赋一次值；真正的开销在"编译蓝图"，而那只发生在真的变了的时候。
        var variablePlan = UnrealSyncVariablePlanBuilder.Build(
            backgroundPaths,
            propImagePaths,
            videoPaths,
            movieAudioPaths,
            musicPaths,
            ambientPaths,
            soundEffectPaths);

        // 显式给类型：检测那条路没有准备结果，这里要落成"空列表"而不是 null ——
        // 清单靠它决定要不要写图集段，null 会让每个调用方都加一层判空。
        IReadOnlyList<LustrationAtlasPackResult> packedAtlasGroups = atlasPreparation is null
            ? Array.Empty<LustrationAtlasPackResult>()
            : atlasPreparation.Packed;

        return new UnrealSyncChangePlan(
            importGroups,
            deleteGroups,
            storyTables,
            renames,
            variablePlan,
            storyBranchesChanged,
            storyBranches,
            storyBranchesHash,
            voiceMapsChanged,
            voiceMaps,
            voiceSubMaps,
            voiceMapsHash,
            lustrationChanged,
            lustrationRows,
            portraitsChanged,
            portraitRows,
            lustrationHash,
            portraitsHash,
            sourceHashes,
            sourceFingerprints,
            localFileFingerprints,
            directoryStamps,
            storyTableWriteAssets,
            allStoryTableAssets,
            atlasIndex,
            packedAtlasGroups,
            atlasHashes,
            forceFullSync,
            totalChanged,
            summary,
            changeItems,
            unchangedItems);
    }
}
