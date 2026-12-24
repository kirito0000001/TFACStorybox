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

internal sealed class UnrealSyncService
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

    // 这里原来有一份 ExpectedNarrativeFolders（BackGround / BGM / ExcelTexts / Lustration /
    // Scene_Effect / Voice），已删 —— 落点整组换到 UnrealSyncPathPolicy.ExpectedContentFolders，
    // 而且那份是**相对 Content** 的路径（Content 由 .uproject 推导，不再手选目标夹）。
    // 与之配套的那条「目标同步文件夹必须命名为 Narrative」的硬校验也一并退休。

    private readonly JsonSerializerOptions _jsonOptions;
    private readonly StoryCsvService _storyCsvService;
    private readonly StoryDocumentRepository _storyDocumentRepository;

    /// <summary>同步一次的超时。老实现里这个 30 分钟写死在等待循环里。</summary>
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

    public List<UnrealLustrationSyncEntry> BuildLustrationSyncEntries(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        LustrationAtlasIndex atlasIndex)
    {
        // ⚠️ 这里收的是**全量角色**（含别名）：别名必须有自己的行 ——
        // 游戏里 TalkChar = 别名代号 要查得到。行的 Key/Name/Color 用别名自己的；
        // 贴图引用由 GetLustrationLayerDestinationPath → EffectiveAssetCode 指到本体目录。
        // 文件清单那边相反（BuildImportGroups 用 ForAssetScan 剔别名），两件事别混。
        //
        // 图集模式下同一个入口会自动换成精灵：atlasIndex 是"源图 → 格子"的翻译层，
        // 数组的位置和顺序一个都不动，所以别名行的下标照样对得上本体那套精灵。
        return characters
            .Select(character =>
            {
                var clothDestination = GetLustrationLayerDestinationPath(context, character, CharacterLayerKind.Cloth);
                var faceDestination = GetLustrationLayerDestinationPath(context, character, CharacterLayerKind.Face);
                var adornDestination = GetLustrationLayerDestinationPath(context, character, CharacterLayerKind.Adorn);
                var clothRefs = GetCharacterLayerImportPaths(character, CharacterLayerKind.Cloth)
                    .Select(path => atlasIndex.BuildAssetObjectPath(path, clothDestination))
                    .ToList();
                var faceRefs = GetCharacterLayerImportPaths(character, CharacterLayerKind.Face)
                    .Select(path => atlasIndex.BuildAssetObjectPath(path, faceDestination))
                    .ToList();
                var adornRefs = new List<string?> { null };
                adornRefs.AddRange(GetCharacterLayerImportPaths(character, CharacterLayerKind.Adorn)
                    .Select(path => (string?)atlasIndex.BuildAssetObjectPath(path, adornDestination)));
                var color = ParseColor(character.ColorHex, Windows.UI.Color.FromArgb(255, 217, 232, 255));

                return new UnrealLustrationSyncEntry(
                    character.Code,
                    character.Name,
                    new UnrealLinearColor(color.R / 255d, color.G / 255d, color.B / 255d, color.A / 255d),
                    clothRefs,
                    faceRefs,
                    adornRefs);
            })
            .ToList();
    }

    public List<UnrealLustrationSyncEntry> BuildPortraitSyncEntries(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        Func<CharacterInfo, IReadOnlyDictionary<string, string>> getPortraitPreviewPathsByLayerFileName)
    {
        // 同上：别名要有自己的预览信息行。预览图本身是本体那份 ——
        // GetPortraitPreviewPathsByLayerFileName 内部走 ResolvedAssetPath，
        // 平铺目录里不会为别名多出一套 Preview-* 文件。
        return characters
            .Select(character =>
            {
                var previewPaths = getPortraitPreviewPathsByLayerFileName(character);
                var destination = GetPortraitPreviewDestinationPath(context, character);
                var clothRefs = GetCharacterLayerImportPaths(character, CharacterLayerKind.Cloth)
                    .Select(path => BuildPortraitPreviewAssetReference(destination, previewPaths, path))
                    .Where(reference => reference is not null)
                    .Cast<string>()
                    .ToList();
                var faceRefs = GetCharacterLayerImportPaths(character, CharacterLayerKind.Face)
                    .Select(path => BuildPortraitPreviewAssetReference(destination, previewPaths, path))
                    .Where(reference => reference is not null)
                    .Cast<string>()
                    .ToList();
                var adornRefs = new List<string?> { null };
                adornRefs.AddRange(GetCharacterLayerImportPaths(character, CharacterLayerKind.Adorn)
                    .Select(path => BuildPortraitPreviewAssetReference(destination, previewPaths, path)));
                var color = ParseColor(character.ColorHex, Windows.UI.Color.FromArgb(255, 217, 232, 255));

                return new UnrealLustrationSyncEntry(
                    character.Code,
                    character.Name,
                    new UnrealLinearColor(color.R / 255d, color.G / 255d, color.B / 255d, color.A / 255d),
                    clothRefs,
                    faceRefs,
                    adornRefs);
            })
            .ToList();
    }

    public List<UnrealSyncImportGroup> BuildImportGroups(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        IReadOnlyList<ImageSetSyncInput> imageSets,
        IReadOnlyCollection<string> musicPaths,
        IReadOnlyCollection<string> ambientPaths,
        IReadOnlyCollection<string> soundEffectPaths,
        IReadOnlyCollection<string> voicePaths,
        IReadOnlyCollection<string> movieAudioPaths,
        LustrationAtlasIndex atlasIndex)
    {
        var groups = new List<UnrealSyncImportGroup>();
        // 图集分类逐个建导入组 —— 背景图、道具图片、以及以后任何一个都走这里。
        // 加分类**不用改这个函数**：多造一个 ImageSetSyncInput 就行。
        foreach (var imageSet in imageSets)
        {
            AddImportGroup(groups, imageSet.DestinationFolder, imageSet.FilePaths);
        }

        AddImportGroup(groups, UnrealSyncPathPolicy.BgmFolder, musicPaths);
        AddImportGroup(groups, UnrealSyncPathPolicy.SceneEffectFolder, ambientPaths.Concat(soundEffectPaths).ToList());
        AddProjectVoiceImportGroups(groups, context, voicePaths);

        // 视频音轨：单独一个子目录。
        // ⚠️ 不能和视频同目录 —— 视频资产叫 MV00_Event，音轨 wav 也叫 MV00_Event，
        // 导进同一个目录就是同名覆盖（一个 FileMediaSource 变成 SoundWave）。
        AddImportGroup(
            groups,
            UnrealSyncPathPolicy.MovieAudioFolder,
            movieAudioPaths,
            // 音轨的音量分类必须跟 BGM 一致；脚本按这个字段设置，不按目录名猜。
            UnrealSyncPathPolicy.MovieAudioSoundClassAsset);

        // 图层导入只按**本体**走：别名和本体的 ResolvedAssetPath 是同一个目录，
        // 遍历别名会把同一批文件再列一遍（AddImportGroup 虽然会按 destination 合并，
        // 但每个别名仍要扫一次图层目录；素材多、别名多时是纯浪费）。
        // 立绘信息行仍然用全量角色，见 BuildLustrationSyncEntries —— 两件事的口径不同。
        foreach (var character in StoryCharacterAvailabilityService.ForAssetScan(characters))
        {
            AddLustrationLayerImportGroup(groups, context, character, CharacterLayerKind.Cloth, atlasIndex);
            AddLustrationLayerImportGroup(groups, context, character, CharacterLayerKind.Face, atlasIndex);
            AddLustrationLayerImportGroup(groups, context, character, CharacterLayerKind.Adorn, atlasIndex);
        }

        // 图集本身也要导 —— 它是一张真正的 png，精灵只是"引用它的取图区域"。
        // 放在图层循环后面：同一个角色目录下，先有贴图（图集）再有引用它的精灵，
        // 执行顺序上不会出现"精灵指向一个还不存在的贴图"。
        AddLustrationAtlasImportGroups(groups, atlasIndex);

        return groups;
    }

    /// <summary>
    /// 某一层图层的导入组。
    ///
    /// <para><b>图集模式下要把成员剔掉</b>：它们已经在那张图集里了，再单张导一份
    /// 就是凭空多出一个没人用的贴图，而且下一轮删除组会把它当"多余的"删掉 ——
    /// 于是每轮都在"导入再删除"，白干一次还污染状态。</para>
    /// </summary>
    private static void AddLustrationLayerImportGroup(
        List<UnrealSyncImportGroup> groups,
        UnrealSyncContext context,
        CharacterInfo character,
        CharacterLayerKind layerKind,
        LustrationAtlasIndex atlasIndex)
    {
        var destination = GetLustrationLayerDestinationPath(context, character, layerKind);
        IReadOnlyList<string> files = GetCharacterLayerImportPaths(character, layerKind);
        if (!atlasIndex.IsEmpty)
        {
            files = files.Where(path => !atlasIndex.IsAtlasSource(path)).ToList();
        }

        AddImportGroup(groups, destination, files);
    }

    /// <summary>
    /// 图集贴图的导入组：一个角色一个目录（<c>&lt;角色&gt;/Atlas</c>）。
    ///
    /// <para>只收**文件真的在**的：打包失败或缓存被清掉时，
    /// 把不存在的路径塞进导入任务只会让 Unreal 那边报一个跟原因无关的错。</para>
    /// </summary>
    private static void AddLustrationAtlasImportGroups(
        List<UnrealSyncImportGroup> groups,
        LustrationAtlasIndex atlasIndex)
    {
        if (atlasIndex.IsEmpty)
        {
            return;
        }

        var byDestination = atlasIndex.Groups
            .Where(group => File.Exists(group.AtlasImagePath))
            .GroupBy(
                group => LustrationAtlasPaths.GetAtlasFolder(group.CharacterCode),
                StringComparer.OrdinalIgnoreCase);
        foreach (var group in byDestination)
        {
            AddImportGroup(
                groups,
                group.Key,
                group.Select(item => item.AtlasImagePath)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList());
        }
    }

    /// <summary>
    /// 当前该用哪份图集索引：纯图片模式给空索引，图集模式现场建。
    ///
    /// <para>现场建是**只读磁盘**的（读图层目录和分组结果），没有打包那么贵，
    /// 所以"检测差异"这条只读线路也可以放心调它。</para>
    /// </summary>
    public LustrationAtlasIndex BuildLustrationAtlasIndex(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters)
    {
        return context.LustrationMode == LustrationSyncMode.Atlas
            ? LustrationAtlasIndexBuilder.Build(characters)
            : LustrationAtlasIndex.Empty;
    }

    /// <summary>
    /// 每份图集"成员内容"的哈希：图集名 → 哈希。
    ///
    /// <para>成员排序后再包一层：同一批成员换个遍历顺序不该算变，
    /// 但少一张、多一张、改一张都必须算变。</para>
    /// </summary>
    private static Dictionary<string, string> ComputeAtlasMemberHashes(LustrationAtlasIndex atlasIndex)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in atlasIndex.Groups)
        {
            var builder = new StringBuilder();
            foreach (var path in group.SourcePaths.OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            {
                builder.Append(path).Append('|');
                builder.Append(File.Exists(path) ? ComputeFileHash(path) : "missing");
                builder.Append('\n');
            }

            result[group.AtlasName] = ComputeSha256Hex(builder.ToString());
        }

        return result;
    }

    /// <summary>
    /// 同步前把图集打到缓存里，返回"索引 + 这轮打了什么 + 成员哈希"。
    ///
    /// <para><b>为什么先打包再建计划</b>：导入组要列图集 png，只有打完才有文件；
    /// 而"哪些要打"又要看上一轮的成员哈希。所以顺序固定是：
    /// 建索引 → 比哈希 → 补打变了的 → 再建计划。</para>
    ///
    /// <para>纯图片模式直接返回空：这条分支上不该有任何 Pillow 开销。</para>
    ///
    /// <para><b>装不进一页的合集会让步</b>：图集是把多张贴图并成一张的优化，不是正确性前提。
    /// 一组立绘大到一页放不下时，把这些合集从索引里摘掉、让它们按普通贴图同步，
    /// 并把原因带回去给界面记一条警告 —— 比让整次同步失败合理得多。</para>
    /// </summary>
    public async Task<LustrationAtlasPreparation> PrepareLustrationAtlasesAsync(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        string? configuredPythonPath,
        IProgress<AtlasPackProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (context.LustrationMode != LustrationSyncMode.Atlas)
        {
            return LustrationAtlasPreparation.Empty;
        }

        var atlasIndex = LustrationAtlasIndexBuilder.Build(characters);
        if (atlasIndex.IsEmpty)
        {
            return LustrationAtlasPreparation.Empty;
        }

        var memberHashes = ComputeAtlasMemberHashes(atlasIndex);
        var state = ReadState(context);

        // 要重打的有两类：缓存产物不在了（手删、换机器），
        // 或者成员内容跟上一轮同步记下来的哈希不一样。
        var dirty = atlasIndex.Groups
            .Where(group =>
                LustrationAtlasPacker.NeedsRepack(group) ||
                !state.AtlasHashes.TryGetValue(group.AtlasName, out var previousHash) ||
                !string.Equals(previousHash, memberHashes[group.AtlasName], StringComparison.OrdinalIgnoreCase))
            .ToList();

        var outcome = dirty.Count == 0
            ? new LustrationAtlasPackOutcome(
                Array.Empty<LustrationAtlasPackResult>(),
                Array.Empty<LustrationAtlasSkip>())
            : await LustrationAtlasPacker.PackAsync(dirty, configuredPythonPath, progress, cancellationToken);

        if (outcome.Skipped.Count == 0)
        {
            return new LustrationAtlasPreparation(atlasIndex, outcome.Packed, memberHashes, outcome.Skipped);
        }

        // 被跳过的合集要从索引里摘掉：它们的成员要退回普通贴图，
        // 否则计划会认为"这些图属于图集"而不再单张导入 —— 结果是数组里指向不存在的精灵。
        var skippedNames = outcome.Skipped
            .Select(item => item.AtlasName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var effectiveIndex = LustrationAtlasIndexBuilder.Build(characters, skippedNames);
        var effectiveHashes = memberHashes
            .Where(pair => !skippedNames.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

        return new LustrationAtlasPreparation(effectiveIndex, outcome.Packed, effectiveHashes, outcome.Skipped);
    }

    public List<UnrealSyncImportGroup> BuildPortraitPreviewImportGroups(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        Func<CharacterInfo, IReadOnlyDictionary<string, string>> getPortraitPreviewPathsByLayerFileName)
    {
        var groups = new List<UnrealSyncImportGroup>();
        // 预览图同理：别名读到的就是本体那份（ResolvedAssetPath），只扫本体一次；
        // 数据行那边（BuildPortraitSyncEntries）仍然用全量角色，别名要有自己的行。
        foreach (var character in StoryCharacterAvailabilityService.ForAssetScan(characters))
        {
            var previewPaths = getPortraitPreviewPathsByLayerFileName(character).Values.ToList();
            AddImportGroup(groups, GetPortraitPreviewDestinationPath(context, character), previewPaths);
        }

        return groups;
    }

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

    // WriteLustrationInfoCsv 已删除：立绘信息早就改成写 DA_LustrationInfor 的
    // Infor Map（见 BuildLustrationSyncEntries + 脚本里的 UpdateLustration 段），
    // 没有任何调用点还会生成那张 CSV。留着它等于留一条"看起来还在用"的旧路径。
    // 它专用的两个字面量助手（ToArrayLiteral / ToLinearColorLiteral）也一起删了。

    public void WriteManifest(
        UnrealSyncContext context,
        UnrealSyncChangePlan changePlan,
        string manifestPath,
        string progressPath,
        string resultPath)
    {
        var manifest = new
        {
            ProtocolVersion = 1,
            // 资产名里**会被 Unreal 换成下划线**的那些字符。
            //
            // 为什么要把这条规则带进清单：脚本要按它算"这个素材该落到哪个包"，
            // 而 Unreal 的导入器也按它清洗文件名 —— 两边必须**同一条规则**，
            // 否则"我算的期望路径"和"它实际建出来的资产"对不上，
            // 复扫就会把成功的导入报成失败（假红）。
            //
            // 2026-10-13 实测：源文件名叫 Vo-012-.不要.wav，Unreal 把那个点换成了下划线
            // （Vo-012-_不要），而脚本没换 —— 55 项语音全部"验证没通过"，
            // 于是整次同步被判成"未完整完成"，连同步状态都不写，
            // 下一次检测又是"全部都有差异"。一环扣一环，起点就是这一个点。
            //
            // 规则**只在这边维护一份**（旧版就是这么做的：C# 算好名字放进清单，
            // 脚本直接照用）。这里选择把字符集带过去，而不是把成品名字一个个塞进清单，
            // 是因为清单里的结构（每组一个目录 + 一串文件）更紧凑，不值得为它改结构。
            ImportNameInvalidChars = InvalidUnrealObjectNameCharacters,
            // 视频扩展名由清单带给脚本，复制到 Content/Movies 时不再另维护一份。
            VideoExtensions = VideoAssetService.Extensions,
            ProgressPath = progressPath,
            ResultPath = resultPath,
            // 资产类型清单的落点：和进度 / 结果那几个文件同一个目录（Saved/GalExcleTools）。
            // 脚本会把这次涉及到的资产**当时的类名**写进去，给"同步前检测"用 ——
            // 类型必须是问 Unreal 要来的，不是从文件里猜的（零境也是这个路子）。
            AssetTypesPath = Path.Combine(
                Path.GetDirectoryName(resultPath) ?? string.Empty,
                UnrealAssetTypeManifest.FileName),
            GeneratedAt = DateTimeOffset.Now,
            ToolProject = new
            {
                context.Project.Name,
                context.Project.Code,
                context.Project.Path
            },
            UnrealProjectPath = context.UnrealProjectPath,
            TargetRoot = UnrealSyncPathPolicy.AssetMaterialRoot,
            LustrationInfo = new
            {
                DataAsset = UnrealSyncPathPolicy.LustrationInfoAsset,
                MapProperty = "Infor",
                ShouldUpdate = changePlan.LustrationChanged,
                Rows = changePlan.LustrationChanged ? changePlan.LustrationRows : []
            },
            // 图集精灵：只在**真打过图集**时才有内容（检测阶段没打包，这一段是空的）。
            // 脚本读不到就整段跳过 —— 不用在脚本里到处判"这次是不是图集模式"。
            LustrationAtlas = BuildLustrationAtlasManifestPayload(changePlan),
            PortraitsInfo = new
            {
                DataAsset = UnrealSyncPathPolicy.PortraitsInfoAsset,
                MapProperty = "Infor",
                ShouldUpdate = changePlan.PortraitsChanged,
                Rows = changePlan.PortraitsChanged ? changePlan.PortraitRows : []
            },
            StoryTables = changePlan.StoryTables,
            // 素材改名：脚本会对它们做 rename（**保留引用**），而不是"删旧 + 导新"。
            // 旧路径已经从 DeleteGroups 里摘掉了，所以不会出现"改名又删除"两条矛盾的行。
            Renames = changePlan.Renames.Select(entry => new
            {
                entry.SourceObjectPath,
                entry.TargetObjectPath,
                entry.DisplayName
            }),
            // 变量列表写入（背景图 / BGM / 环境音）。C# 侧只声明"写什么"，
            // 具体怎么落由脚本按每条请求的 Route 决定（见 UnrealVariableWriteRoute）。
            Variables = changePlan.VariablePlan.Requests.Select(request => new
            {
                request.TargetAssetPath,
                request.VariableName,
                Route = request.Route.ToString(),
                Kind = request.Kind.ToString(),
                request.ReferenceClassName,
                request.AssetObjectPaths,
                request.Numbers,
                ExportText = request.BuildPayloadText(),
                request.Description
            }),
            StoryBranches = new
            {
                DataTable = StoryBranchDataTableAssetPath,
                ShouldUpdate = changePlan.StoryBranchesChanged,
                Sources = changePlan.StoryBranchesChanged ? changePlan.StoryBranches : []
            },
            // ⚠️ 这一段现在只描述**一个** map：主语言 → VoiceMaps。
            // 虚幻侧 2026-12-12 加了 VoiceSubMaps（次级语音列表），结构完全相同；
            // 补全时这里要变成"两个 map 各带一份 Entries"，
            // 脚本那边也要成对写、成对清理、成对校验。详见 BuildVoiceMapSyncEntries 的注释。
            // 两个槽位成对下发：主语言 → VoiceMaps，次级语言 → VoiceSubMaps。
            // 只有一个语种时 SubEntries 是空数组 —— 脚本会把次槽里的托管表清掉（留空），
            // 而不是复制一份主语言。
            VoiceMap = new
            {
                BlueprintAsset = MusicPlayerBlueprintAssetPath,
                MapProperty = UnrealSyncPathPolicy.MusicPlayerVoiceMapVariable,
                SubMapProperty = UnrealSyncPathPolicy.MusicPlayerVoiceSubMapVariable,
                ManagedTableRoot = UnrealSyncPathPolicy.ExcelTextsRoot + "/",
                ShouldUpdate = changePlan.VoiceMapsChanged,
                Entries = changePlan.VoiceMapsChanged ? changePlan.VoiceMaps : [],
                SubEntries = changePlan.VoiceMapsChanged ? changePlan.VoiceSubMaps : []
            },
            // ⚠️ 这里原来还有一份 Filters（角色滤镜配置）。脚本从来没读过它 ——
            // 滤镜是素材库侧预览用的数据，不进 Unreal；带进清单只会让清单看起来
            // "还有一份没被消费的配置"。删掉，别留死载荷。
            // 组的 SoundClassPath 是“导入后要把 SoundClass 设成谁”（目前只有视频音轨用）。
            // 交给脚本在导入完成后设置 —— 音量分类不对，游戏里的音量就对不上。
            Imports = changePlan.ImportGroups.Select(group => new
            {
                group.Destination,
                group.Files,
                // 键名用 SoundClass（脚本读的就是这个），源头是 SoundClassPath。
                SoundClass = group.SoundClassPath
            }),
            Deletes = changePlan.DeleteGroups
        };

        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, _jsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// 清单里的 <c>LustrationAtlas</c> 段：脚本拿它建精灵。
    ///
    /// <para>只收**这一轮真打出来的**图集：矩形是打包产物的一部分，没打包就没有矩形，
    /// 也就无从建精灵。检测阶段这个列表是空的，脚本看到空段直接跳过 ——
    /// 这正是"检测不碰 Pillow"那条决定的自然结果。</para>
    ///
    /// <para>字段名用 PascalCase，和清单里其它段一致（<c>Imports</c> / <c>Deletes</c> 都是）。</para>
    /// </summary>
    private static object BuildLustrationAtlasManifestPayload(UnrealSyncChangePlan changePlan)
    {
        var groups = changePlan.PackedAtlases
            .Select(item => new
            {
                item.Group.CharacterCode,
                Kind = item.Group.Kind.ToString(),
                item.Group.AtlasName,
                item.Group.AtlasObjectPath,
                SpriteFolder = item.Group.SpriteFolderPath,
                // 图集贴图尺寸：脚本要拿它填 source_texture_dimension。
                // 从帧表带出去，别在 Unreal 侧现问 —— Texture2D 上没有可读的尺寸属性。
                AtlasWidth = item.Result.TextureSize?.W ?? 0,
                AtlasHeight = item.Result.TextureSize?.H ?? 0,
                Frames = item.Result.FramesByOrdinal
                    .OrderBy(pair => pair.Key)
                    .Select(pair => BuildLustrationAtlasFramePayload(item.Group, pair.Key, pair.Value))
                    .ToList()
            })
            .ToList();

        return new { Groups = groups };
    }

    /// <summary>
    /// 一格精灵的载荷。
    ///
    /// <para><b>裁剪信息必须一起带</b>：图集默认会裁掉透明边，只给矩形的话每一帧都会
    /// 被贴到画布左上角，整组立绘会跳位。这几个字段和 Paper2D 精灵表导入器用的是
    /// 同一套语义（<c>spriteSourceSize</c> / <c>sourceSize</c>）。</para>
    /// </summary>
    private static object BuildLustrationAtlasFramePayload(
        LustrationAtlasGroup group,
        int ordinal,
        AtlasSequenceFrame frame)
    {
        var rect = frame.Frame ?? new AtlasRect();
        var spriteSourceSize = frame.SpriteSourceSize ?? rect;
        var sourceSize = frame.SourceSize ?? new AtlasReportSize { W = rect.W, H = rect.H };

        return new
        {
            Index = ordinal,
            // 精灵名以索引为准：清单里的名字和图集格子必须同一个来源，
            // 帧表里的 Name 只用来兜底（正常情况下两者一致）。
            Name = group.SpriteNames.TryGetValue(ordinal, out var spriteName) ? spriteName : frame.Name,
            SpriteObjectPath = group.GetSpriteObjectPath(ordinal) ?? string.Empty,
            Rect = new { rect.X, rect.Y, rect.W, rect.H },
            frame.Rotated,
            frame.Trimmed,
            SpriteSourceSize = new { spriteSourceSize.X, spriteSourceSize.Y, spriteSourceSize.W, spriteSourceSize.H },
            SourceSize = new { sourceSize.W, sourceSize.H }
        };
    }

    public void WritePythonScript(string scriptPath, string manifestPath)
    {
        var normalizedManifestPath = manifestPath.Replace("\\", "/");
        var script = $$"""
            import json
            import os
            import shutil
            import sys
            import time
            import unreal

            manifest_path = r"{{normalizedManifestPath}}"
            with open(manifest_path, "r", encoding="utf-8-sig") as manifest_file:
                manifest = json.load(manifest_file)

            protocol_version = int(manifest.get("ProtocolVersion", 1))
            progress_path = manifest.get("ProgressPath")
            result_path = manifest.get("ResultPath")
            asset_types_path = manifest.get("AssetTypesPath")
            target_root = manifest.get("TargetRoot", "/Game")
            imports = manifest.get("Imports", [])
            deletes = manifest.get("Deletes", [])
            renames = manifest.get("Renames", []) or []
            tasks = []
            errors = []
            warnings = []
            # 复扫验证的逐项结果。在这里先开好，是因为 write_result 会读它 ——
            # 而 write_result 定义得比填充它的那段早（Python 里读的是调用时的值，没问题，
            # 但先声明一下更清楚）。
            verification = []
            # 参与复扫的改名项（旧包路径 / 新包路径）。**成功、跳过、失败都收进来** ——
            # C# 那边按计划里的改名数核对验证条数，少收一条就会把整次同步判成未完成；
            # 而"旧路径已经不在"这种跳过是不是正常，只有复扫看新路径在不在才判得准。
            renamed_packages = []
            # 这次保存过的资产。清理前要用它刷新资产注册表的依赖图 ——
            # 不然刚改写过的 AllRoad / MusicPlayer 还挂着旧依赖，旧表会被误判成"仍被引用"。
            saved_asset_paths = set()
            imported_count = 0
            deleted_count = 0
            story_table_count = 0
            story_branches_updated = False
            voice_maps_updated = False
            lustration_updated = False
            portraits_updated = False
            # 图集模式下**建好并保存成功**的精灵数。C# 拿它和计划里的格数对账 ——
            # 一只精灵失败就说明立绘数组里会有一格是空引用，不能算同步完成。
            sprites_confirmed = 0

            def atomic_write_json(path, payload):
                if not path:
                    return
                folder = os.path.dirname(path)
                if folder:
                    os.makedirs(folder, exist_ok=True)
                temporary_path = path + ".tmp"
                with open(temporary_path, "w", encoding="utf-8") as output_file:
                    json.dump(payload, output_file, ensure_ascii=False, indent=2)
                    output_file.flush()
                    os.fsync(output_file.fileno())
                for attempt in range(40):
                    try:
                        os.replace(temporary_path, path)
                        return
                    except PermissionError:
                        if attempt == 39:
                            raise
                        time.sleep(0.05)

            def write_progress(stage, message, percent, completed=0, total=0):
                atomic_write_json(progress_path, {
                    "ProtocolVersion": protocol_version,
                    "Stage": stage,
                    "Message": message,
                    "Percent": float(percent),
                    "Completed": int(completed),
                    "Total": int(total)
                })

            # 逐项循环专用的节流版进度：write_progress 每次都要 fsync + os.replace，
            # 导入 / 删除几百个素材时逐项写盘会白花很多时间，而界面只需要"大概每
            # 0.25 秒动一下"。阶段切换和"最后一项"仍然必写 —— 否则进度条会停在倒数第二格。
            _last_progress_write = 0.0
            _last_progress_stage = ""

            def write_progress_throttled(stage, message, percent, completed=0, total=0):
                global _last_progress_write, _last_progress_stage
                now = time.monotonic()
                stage_changed = stage != _last_progress_stage
                finished = total > 0 and completed >= total
                if not stage_changed and not finished and now - _last_progress_write < 0.25:
                    return
                _last_progress_write = now
                _last_progress_stage = stage
                write_progress(stage, message, percent, completed, total)

            def add_warning(message):
                warnings.append(str(message))
                unreal.log_warning(str(message))

            def add_error(message):
                errors.append(str(message))
                unreal.log_error(str(message))

            def save_loaded_asset_with_retry(asset, asset_path):
                last_error = None
                for attempt in range(4):
                    try:
                        if unreal.EditorAssetLibrary.save_loaded_asset(asset, only_if_is_dirty=False):
                            saved_asset_paths.add(str(asset_path).split(".", 1)[0])
                            return True
                        last_error = "save_loaded_asset returned false"
                    except Exception as exc:
                        last_error = str(exc)
                    if attempt < 3:
                        unreal.log_warning("GalExcleTools retrying asset save ({}/4): {}".format(attempt + 2, asset_path))
                        time.sleep(1.0)
                add_error("GalExcleTools failed to save asset {}: {}".format(asset_path, last_error))
                return False

            def save_asset_path_with_retry(asset_path):
                asset = unreal.EditorAssetLibrary.load_asset(asset_path)
                if not asset:
                    add_error("GalExcleTools could not load imported asset for save: {}".format(asset_path))
                    return False
                return save_loaded_asset_with_retry(asset, asset_path)

            def write_result(completed):
                atomic_write_json(result_path, {
                    "ProtocolVersion": protocol_version,
                    "Completed": bool(completed),
                    "Success": bool(completed and not errors),
                    "ImportedCount": imported_count,
                    "DeletedCount": deleted_count,
                    "StoryTableCount": story_table_count,
                    "StoryBranchesUpdated": story_branches_updated,
                    "VoiceMapsUpdated": voice_maps_updated,
                    "LustrationUpdated": lustration_updated,
                    "PortraitsUpdated": portraits_updated,
                    # 图集模式下建好并保存的精灵数。C# 拿它和计划里的格数对账：
                    # 少一只就说明数组里有一格会是空引用，不能判成功。
                    "SpritesConfirmed": sprites_confirmed,
                    # 变量写入的确认数。C# 那边拿它和计划里的请求数对账 ——
                    # "写了几组"必须等于"计划几组"，否则这次同步不能算完整完成。
                    # （以前这两个数只写进日志，判成败时看不到。）
                    "VariablesWritten": variables_written,
                    "VariablesUnchanged": variables_unchanged,
                    "Errors": errors,
                    "Warnings": warnings,
                    # 执行后复扫的逐项结果。C# 那边拿它判成败 ——
                    # 计数对得上但内容是错的，就是靠这一段拦住的。
                    "Verification": verification
                })

            class SyncBlocked(Exception):
                # 同步被**环境条件**拦住（例如编辑器正在 PIE）。
                # 不是代码故障：不记 "unexpected sync failure"，但结果必须写失败 ——
                # 不写的话 C# 那边会一直等到超时才报"没有结果文件"，比直接说原因糟得多。
                pass

            def editor_is_playing():
                # 编辑器在跑 PIE 吗？
                # 播放中引擎拒绝改/保存资产（UE 日志里刷的是
                # "The Editor is currently in a play mode."），同步必然白跑一遍：
                # 导入任务提交了、资产没落盘、73 张表 load/create 全失败、复扫 23 项全红。
                # 先用 PIE 世界列表判；那个接口取不到时退到编辑器的 game world。
                try:
                    return bool(unreal.EditorLevelLibrary.get_pie_worlds(False))
                except Exception:
                    pass
                try:
                    subsystem = unreal.get_editor_subsystem(unreal.UnrealEditorSubsystem)
                    return subsystem is not None and subsystem.get_game_world() is not None
                except Exception:
                    return False

            def sync_excepthook(exception_type, exception_value, exception_traceback):
                if exception_type is not SyncBlocked:
                    add_error("GalExcleTools unexpected sync failure: {}".format(exception_value))
                try:
                    write_result(False)
                    write_progress("Failed", "Unreal 同步执行失败", 100)
                finally:
                    sys.__excepthook__(exception_type, exception_value, exception_traceback)

            sys.excepthook = sync_excepthook
            write_progress("ReadManifest", "Unreal 已读取同步清单", 60)

            # ⚠️ 编辑器正在 PIE → 直接停，不要往下执行任何一步（2026-12-18 实战）。
            # 那天用户边跑游戏边点同步：23 个导入全"成功"但复扫 23 项全失败、
            # 保存目录失败、73 张表全失败、99 条错误 —— 根子就一条：
            # 播放中引擎根本不让改资产。与其刷 99 条含混报错，不如这里说清楚然后停。
            if editor_is_playing():
                add_error(
                    "编辑器正在运行（PIE）：播放中引擎不允许修改/保存资产。"
                    "请先停止运行再同步。本次同步没有执行任何导入、建表或删除。")
                raise SyncBlocked()

            # ── 素材改名 ────────────────────────────────────────────────
            # **必须排在导入之前**。导入目标就是改名目标（同一个源文件的新名字）：
            # 先改名、再导入，等于"把旧资产挪到新路径，然后把新内容写进去"——
            # 资产的**身份（GUID）不变**，Unreal 里引用它的地方就不受影响。
            # 反过来先导入的话，新路径上已经有资产了，rename 会直接失败。
            #
            # 老做法是"删旧 + 导新"：那会新建一个资产，**引用旧资产的地方全断**。
            # （零境那边专门有一个 OP_RENAME 处理这件事，判别靠"同一个 stableId
            #   现在指向了不同的对象路径"；这边靠"新路径的源哈希 == 某个待删旧路径的源哈希"。）
            if renames:
                write_progress("RenameAssets", "正在改名（保留引用）", 61)
            for rename_entry in renames:
                rename_source = (rename_entry.get("SourceObjectPath") or "").split(".", 1)[0]
                rename_target = (rename_entry.get("TargetObjectPath") or "").split(".", 1)[0]
                rename_display = rename_entry.get("DisplayName") or rename_source
                if not rename_source or not rename_target:
                    continue
                try:
                    if not unreal.EditorAssetLibrary.does_asset_exist(rename_source):
                        # 旧资产已经不在（比如上一轮就改过了）—— 先别当失败，也别直接走，
                        # 交给复扫判：新路径在 = 上一轮确实改过（Ok），不在 = 真丢了（失败）。
                        unreal.log("GalExcleTools rename skipped, source missing: {}".format(rename_source))
                        renamed_packages.append((rename_display, rename_source, rename_target))
                        continue
                    rename_folder = rename_target.rsplit("/", 1)[0]
                    if not unreal.EditorAssetLibrary.does_directory_exist(rename_folder):
                        unreal.EditorAssetLibrary.make_directory(rename_folder)
                    if not unreal.EditorAssetLibrary.rename_asset(rename_source, rename_target):
                        add_error("GalExcleTools 改名失败：{} -> {}".format(rename_source, rename_target))
                        renamed_packages.append((rename_display, rename_source, rename_target))
                        continue
                    renamed_packages.append((rename_display, rename_source, rename_target))
                    unreal.log("GalExcleTools renamed: {} -> {}".format(rename_source, rename_target))
                except Exception as rename_error:
                    add_error("GalExcleTools 改名失败 {} -> {}：{}".format(rename_source, rename_target, rename_error))
                    renamed_packages.append((rename_display, rename_source, rename_target))

            def asset_path_to_disk_file(asset_path):
                # /Game/A/B.C  →  <工程>/Content/A/B.uasset
                #
                # 为什么要落到"磁盘上的文件"这一层：删除这件事上有**三个口径**，
                # 而它们并不一致（2026-10-13 读引擎源码 + 实地核对磁盘查清的）：
                #   - EditorAssetLibrary.delete_asset  内部是 ObjectTools::ForceDeleteObjects，
                #     返回值是"处理了几个对象"，**不代表文件没了**；
                #   - EditorAssetLibrary.does_asset_exist 查的是**资产注册表**；
                #   - 磁盘上的 .uasset 才是最终事实。
                # 实测：动作返回 True、注册表说存在、磁盘上也确实还在。
                # 所以删除之后要**以磁盘为准**再确认一次。
                try:
                    package = str(asset_path).split(".")[0]
                    if not package.startswith("/Game/"):
                        return ""
                    relative = package[len("/Game/"):]
                    return os.path.join(
                        unreal.Paths.project_content_dir(),
                        relative.replace("/", os.sep) + ".uasset")
                except Exception:
                    return ""

            def asset_file_exists(asset_path):
                disk_file = asset_path_to_disk_file(asset_path)
                return bool(disk_file) and os.path.exists(disk_file)

            # 清掉「多余的」素材：**只删磁盘文件**，不调 EditorAssetLibrary.delete_asset。
            #
            # 【为什么不用 delete_asset】2026-11-03 排查结论，有引擎源码为证：
            #   · UEditorAssetSubsystem::DeleteAsset 无条件调 ObjectTools::ForceDeleteObjects
            #     （EditorAssetSubsystem.cpp:793-806），后者会 ForceReplaceReferences(nullptr, …)；
            #     那个分支在"不限定搜索范围"时**遍历内存里的全部对象**并逐个 Serialize
            #     （ObjectTools.cpp:1345-1370 → FindReferencersArchive.cpp:57）。
            #   · 实测：扫到工程里一个带坏 delegate 的 UFunction 时
            #     EXCEPTION_ACCESS_VIOLATION（UStruct::IsChildOf ← FDelegateProperty::Serialize），
            #     **整个编辑器崩掉**，同步也因此被判成失败。
            #   · 内容浏览器里手动删不会崩：它走 FAssetDeleteModel，先算引用，
            #     没引用就直接删（ObjectTools.cpp:3422，bPerformReferenceCheck=False），
            #     根本不做全库扫描。Python 侧没暴露这条轻路径。
            #
            # 【所以这里】查引用 → 删文件 → 由调用方以磁盘复核。
            # find_package_referencers_for_asset 查的是注册表依赖信息，不触发全库序列化；
            # 有引用就不删 —— 只删文件不会像 ForceDelete 那样把引用置空，硬删就是把别人弄坏。
            #
            # 返回值用字符串而不是 bool，因为调用方要区分三种情况：
            #   "deleted" 真删掉了 / "skipped" 有引用、主动跳过 / "absent" 本来就不在 / "failed" 出错。
            # 只有 "failed" 才算这次清理没做到；"skipped" 下次同步会再试，不该判整次同步失败。
            def purge_extra_asset(asset_path):
                if not asset_path:
                    return "absent"
                try:
                    disk_file = asset_path_to_disk_file(asset_path)
                    if not disk_file or not os.path.exists(disk_file):
                        # 文件本来就不在（上一轮删过/被手工删了）：当已完成，不报错。
                        return "absent"

                    try:
                        # load_assets_to_confirm=False：只查注册表，不去加载资产。
                        referencers = unreal.EditorAssetLibrary.find_package_referencers_for_asset(
                            asset_path, False) or []
                    except Exception as exc:
                        add_warning("GalExcleTools 查不到 {} 的引用方（按无引用处理）：{}".format(asset_path, exc))
                        referencers = []

                    if referencers:
                        # ⚠️ 引用方自己可能**本轮已经被删掉了**。
                        # 图集贴图就是这种：它被 Atlas/Frames 里的精灵引用，而精灵按顺序
                        # 先一步删完；但资产注册表里那条依赖要等 GC 才消失，于是图集贴图
                        # 永远被当成"还被引用着"，怎么同步都删不掉（2026-12-04 实测）。
                        # 所以这里只认**磁盘上还在**的引用方；都不在了就继续删。
                        alive_referencers = [
                            str(item) for item in referencers if asset_file_exists(item)]
                        if alive_referencers:
                            add_warning(
                                "GalExcleTools 跳过删除 {}：它还被 {} 个对象引用着（{}）。".format(
                                    asset_path, len(alive_referencers),
                                    "；".join(alive_referencers[:3])))
                            return "skipped"
                        unreal.log(
                            "GalExcleTools referencers already deleted, continue purge: {}".format(asset_path))

                    def try_editor_delete_for_locked_story_table():
                        # 最后再试 Unreal 自己的删除 API。它能处理还 loaded 的包（页签会被关掉），
                        # 但走 ForceDeleteObjects，会做一次全库对象扫描 —— 工程里如果有坏
                        # UFunction，可能把编辑器带崩。只对 ExcelTexts 下的旧剧情表开这个口子；
                        # 其它素材仍然保持"有引用就跳过"的保守策略。
                        if not str(asset_path).startswith(str(target_root) + "/ExcelTexts/"):
                            return False
                        try:
                            if (unreal.EditorAssetLibrary.delete_asset(asset_path) and
                                    not asset_file_exists(asset_path)):
                                unreal.log(
                                    "GalExcleTools deleted locked story table via editor API: {}".format(asset_path))
                                return True
                        except Exception as delete_error:
                            add_warning("GalExcleTools 用编辑器删除 API 删旧表失败 {}：{}".format(
                                asset_path, delete_error))
                        return False

                    try:
                        os.remove(disk_file)
                    except OSError as remove_error:
                        # WinError 32：文件被占用。旧 DataTable 还开着页签时，
                        # 包在内存里，文件句柄就没释放 —— 先卸载再删。
                        if getattr(remove_error, "winerror", None) != 32:
                            raise
                        unloaded = False
                        try:
                            # UE 5.8 的 EditorAssetLibrary 上没有 unload_asset（老版本才有），
                            # 所以先问一句有没有，没有就直接走下面"让编辑器自己删"那条。
                            unload_fn = getattr(unreal.EditorAssetLibrary, "unload_asset", None)
                            loaded_asset = unreal.EditorAssetLibrary.load_asset(asset_path)
                            if unload_fn is not None and loaded_asset:
                                unloaded = bool(unload_fn(loaded_asset))
                                if unloaded:
                                    unreal.SystemLibrary.collect_garbage()
                                    time.sleep(0.2)
                        except Exception as unload_error:
                            add_warning("GalExcleTools 卸载旧资产失败 {}：{}".format(asset_path, unload_error))
                        if not unloaded:
                            if try_editor_delete_for_locked_story_table():
                                return "deleted"
                            # 文件句柄还捏在编辑器手里（页签开着 / 正在预览）：
                            # **不判失败**。清理是收尾动作，卡住它等于让整次同步白跑；
                            # 记成跳过，关掉页签后下一轮同步会再删。
                            add_warning(
                                "GalExcleTools 旧资产被编辑器占用，本次跳过清理（关掉它的页签后重跑会删）：{}"
                                .format(asset_path))
                            return "skipped"
                        try:
                            os.remove(disk_file)
                        except OSError as retry_error:
                            if try_editor_delete_for_locked_story_table():
                                return "deleted"
                            add_error(
                                "GalExcleTools 旧资产卸载后仍删不掉（可能还被编辑器占用）：{}：{}".format(
                                    asset_path, retry_error))
                            return "failed"
                    unreal.log("GalExcleTools purged extra asset file: {}".format(disk_file))
                    return "deleted"
                except Exception as exc:
                    add_error("GalExcleTools failed to purge extra asset {}: {}".format(asset_path, exc))
                return "failed"

            write_progress("PrepareImports", "正在准备素材导入任务", 62)
            task_targets = []
            task_sound_classes = []

            # 资产名的清洗规则，从清单里带过来（见 C# 那边 ImportNameInvalidChars 的注释）。
            # **这边不自己维护一份** —— 两份就会走岔，走岔就是假红。
            # 那个 join：清单给的是字符串，join 字符串正好原样返回；
            # 万一将来改成数组也照样能用。两种形态都收下。
            import_name_invalid_chars = "".join(manifest.get("ImportNameInvalidChars") or "")

            def sanitize_asset_name(value):
                normalized = "".join(
                    "_" if (character.isspace() or character in import_name_invalid_chars) else character
                    for character in value)
                return normalized or "Asset"

            # 视频：源文件固定复制到 Content/Movies（虚幻的固定目录），uasset 导入 /Game/Movies。
            video_extensions = tuple(manifest["VideoExtensions"])
            movies_dir = os.path.join(unreal.Paths.project_content_dir(), "Movies")
            video_source_names = set()

            for group in imports:
                destination = group.get("Destination")
                files = group.get("Files", [])
                if not destination:
                    continue
                # 这一组的资产导入后要把 SoundClass 设成谁（空 = 不设）。
                group_sound_class = group.get("SoundClass") or ""
                unreal.EditorAssetLibrary.make_directory(destination)
                for filename in files:
                    if not filename or not os.path.exists(filename):
                        add_error("GalExcleTools missing source file: {}".format(filename))
                        continue
                    import_filename = filename
                    if os.path.splitext(filename)[1].lower() in video_extensions:
                        os.makedirs(movies_dir, exist_ok=True)
                        import_filename = os.path.join(movies_dir, os.path.basename(filename))
                        shutil.copy2(filename, import_filename)
                        video_source_names.add(os.path.basename(filename))
                    asset_name = sanitize_asset_name(os.path.splitext(os.path.basename(import_filename))[0])
                    task = unreal.AssetImportTask()
                    task.set_editor_property("filename", import_filename)
                    task.set_editor_property("destination_path", destination)
                    task.set_editor_property("automated", True)
                    task.set_editor_property("replace_existing", True)
                    # ⚠️ 刻意**不设** replace_existing_settings：设了它，重复导入会把资产上的
                    # 设置重置成导入器默认值 —— 连人在 Unreal 里调过的压缩 / 采样一起抹掉。
                    # 这是"同步"不是"重建"：源文件换了就换内容，别动人家调好的参数。
                    # （零境那边是设了的，因为它的语义是"让 Unreal 与工具箱完全一致"；
                    #   这边是"把素材库推过去"，取舍不同。2026-10-12 想清楚的，不是漏写。）
                    try:
                        # ⚠️ **导入阶段一个都不写盘。**
                        #
                        # 以前这里是 save=True，再加上每个导入完还调一次
                        # save_asset_path_with_retry —— 等于"导一个写一次盘"。
                        # 368 个素材就是 368 次落盘，几分钟起步，而且进度条一格一格爬。
                        # 现在改成：全部导完之后统一存一次（见下面的"一次性保存"）。
                        # 2026-10-13 用户要求的：「先全部写入，最后再触发保存」。
                        task.set_editor_property("save", False)
                    except Exception:
                        pass
                    tasks.append(task)
                    # 记下"它应该落到哪个包"：导入完成后要拿它复扫验证，
                    # 而且导入不回填 imported_object_paths 时也要靠它兜底。
                    task_targets.append(("导入 {}".format(asset_name), "{}/{}".format(destination, asset_name)))
                    task_sound_classes.append(group_sound_class)

            write_progress("PrepareImports", "素材导入任务准备完成", 64, len(tasks), len(tasks))
            if tasks:
                asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
                write_progress("ImportAssets", "正在导入素材（{} 个，一次提交给引擎）".format(len(tasks)), 65, 0, len(tasks))

                # ⚠️ **一次性把全部任务交给引擎**，不要一个任务调一次。
                #
                # import_asset_tasks 收的就是**列表**。一个任务调一次的话，Unreal 每趟都要
                # 走一遍完整的编辑器事务 / 资产注册 / 通知流程 —— 几百个素材就是几百趟。
                # 用户 2026-10-13 的原话：「虚幻引擎的保存都是一次就全部保存完了，
                # 我看着像是一个一个写入，然后再一个一个保存」。
                # 上一版只把"保存"合成了批量，导入还是一次一个 —— 那一半没改到。
                #
                # 逐项报错的能力没有丢：任务对象仍然是**单个**的，导入完照样能一项项
                # 读 imported_object_paths 来核对是哪条没成 —— 只是"执行"合并成了一次。
                #
                # 兜底：整批失败就退回逐个。那样慢，但能指出到底是哪个文件 ——
                # 批量导入的代价正是"一个坏文件可能带倒一整批"，所以这条退路必须留着。
                try:
                    asset_tools.import_asset_tasks(tasks)
                except Exception as exc:
                    add_warning("GalExcleTools 整批导入失败，退回逐个导入：{}".format(exc))
                    for task in tasks:
                        try:
                            asset_tools.import_asset_tasks([task])
                        except Exception as item_exc:
                            add_error("GalExcleTools failed to import source {}: {}".format(
                                task.get_editor_property("filename"), item_exc))

                # 逐项核对：这一步只是"读结果"，不动编辑器，所以再细也不费时间。
                for task_index, task in enumerate(tasks):
                    imported_paths = []
                    try:
                        imported_paths.extend(task.get_editor_property("imported_object_paths") or [])
                    except Exception:
                        pass
                    if not imported_paths:
                        # 兜底：有些导入（或某些引擎版本）不回填 imported_object_paths，
                        # 但资产其实已经落盘了。再问一句"目标资产在不在"，
                        # 免得把成功的导入报成失败 —— 那是假红。
                        # （零境那边也是这么兜的：imported_paths 为空时再看 does_asset_exist。）
                        fallback_package = task_targets[task_index][1]
                        if unreal.EditorAssetLibrary.does_asset_exist(fallback_package):
                            imported_paths = [fallback_package]
                        else:
                            add_error("GalExcleTools import produced no asset: {}".format(task.get_editor_property("filename")))
                    if imported_paths:
                        imported_count += 1
                        # 视频资产要指向 Content/Movies 里的裸文件（相对 Content 的路径），
                        # 而不是素材库路径 —— 否则打包后找不到源文件。
                        for imported_path in imported_paths:
                            try:
                                imported_asset = unreal.EditorAssetLibrary.load_asset(imported_path)
                                if imported_asset and isinstance(imported_asset, unreal.FileMediaSource):
                                    movie_file_name = os.path.basename(task.get_editor_property("filename"))
                                    # ⚠️ 必须带 "./" 前缀。UFileMediaSource.FilePath 是相对 Content 的路径，
                                    # UE 认的是 "./Movies/xxx.mp4"；写成 "Movies/xxx.mp4" 编辑器里看着差不多，
                                    # 播放时却打不开（用户 2026-12-06 报的「媒体打开失败」）。
                                    imported_asset.set_editor_property("file_path", "./Movies/" + movie_file_name)
                                # 视频音轨：音量分类必须是 BGM，否则游戏里音量级别和 BGM 对不上。
                                # 分类由清单给（ImportGroup.SoundClassPath），脚本不认目录名。
                                sound_class_path = task_sound_classes[task_index] if task_index < len(task_sound_classes) else ""
                                if imported_asset and sound_class_path and isinstance(imported_asset, unreal.SoundWave):
                                    sound_class = unreal.EditorAssetLibrary.load_asset(sound_class_path)
                                    applied = False
                                    if sound_class:
                                        # 属性名在版本间叫法不一，挨个试；这里**不能**用下面那个
                                        # set_first_editor_property —— 它定义在导入段之后，调用会 NameError。
                                        for prop_name in ("sound_class", "SoundClass"):
                                            try:
                                                imported_asset.set_editor_property(prop_name, sound_class)
                                                applied = True
                                                break
                                            except Exception:
                                                continue
                                    if applied:
                                        unreal.log("GalExcleTools 音轨分类设为 {}：{}".format(sound_class_path, imported_path))
                                    else:
                                        add_warning("GalExcleTools 设置音轨分类失败 {}：{}".format(imported_path, sound_class_path))
                            except Exception as movie_exc:
                                add_warning("GalExcleTools 设置视频路径失败 {}：{}".format(imported_path, movie_exc))
                    # 这里以前会 for 一遍 imported_paths 逐个 save_asset_path_with_retry。
                    # 那和任务上的 save 是重复的（两边都在写盘），已经一起去掉了 ——
                    # 写盘统一挪到全部导入之后，只做一次。
                    write_progress_throttled("ImportAssets", "正在导入并保存素材", 65 + 15.0 * (task_index + 1) / len(tasks), task_index + 1, len(tasks))

                # 视频裸文件不做自动清理：增量同步时 manifest 只带"这次要导的"文件，
                # 按它清理会把没变的 MV 文件误删。旧文件留着不影响播放，等全量同步/手工处理。

                # ── 一次性保存 ────────────────────────────────────────────────
                # 「先全部写入，最后再触发保存」：导入阶段只往内存里放，
                # 全部放完之后统一落盘一次。
                #
                # only_if_is_dirty=True 是关键：只写**脏了的**包。
                # 于是这一步的代价跟"这次改了多少"成正比，而不是跟工程多大成正比 ——
                # 没动过的素材一个字节都不会重写。
                #
                # 保存失败**必须报出来**：导入的东西这时还只在内存里，
                # 存不下去就等于没导（关掉编辑器就没了）。
                if tasks:
                    save_root = manifest.get("TargetRoot") or "/Game"
                    try:
                        saved = unreal.EditorAssetLibrary.save_directory(save_root, only_if_is_dirty=True, recursive=True)
                        if not saved:
                            add_error("GalExcleTools 统一保存素材失败：{}".format(save_root))
                    except Exception as exc:
                        add_error("GalExcleTools 统一保存素材时出错：{} —— {}".format(save_root, exc))
            else:
                write_progress("ImportAssets", "本次没有需要导入的素材", 80)

            # ── 视频路径校正（每轮都跑，幂等）────────────────────────────
            # 增量同步不会重导没变的视频，所以"导入时设对"只对**新导的**有效；
            # 已经在库里的老资产要在这里统一纠一次，否则那三个永远打不开。
            # 判据只看 FileMediaSource 的 file_path，和"有没有导入"无关。
            try:
                corrected_movies = 0
                movie_assets = unreal.EditorAssetLibrary.list_assets(
                    "/Game/Movies", recursive=False, include_folder=False)
                for movie_asset_path in movie_assets:
                    movie_asset = unreal.EditorAssetLibrary.load_asset(movie_asset_path)
                    if not isinstance(movie_asset, unreal.FileMediaSource):
                        continue
                    current_path = ""
                    try:
                        current_path = str(movie_asset.get_editor_property("file_path") or "")
                    except Exception:
                        pass
                    extension = os.path.splitext(current_path)[1] or ".mp4"
                    expected_path = "./Movies/" + os.path.basename(movie_asset_path.split(".")[0]) + extension
                    if current_path != expected_path:
                        movie_asset.set_editor_property("file_path", expected_path)
                        corrected_movies += 1
                        unreal.log("GalExcleTools 视频路径修正：{}  {} -> {}".format(
                            movie_asset_path, current_path, expected_path))
                if corrected_movies > 0:
                    unreal.EditorAssetLibrary.save_directory("/Game/Movies", only_if_is_dirty=True, recursive=True)
            except Exception as movie_fix_exc:
                add_warning("GalExcleTools 校正视频路径失败：{}".format(movie_fix_exc))

            def set_first_editor_property(obj, property_names, value):
                for property_name in property_names:
                    try:
                        obj.set_editor_property(property_name, value)
                        return True
                    except Exception:
                        pass
                return False

            def get_first_editor_property(obj, property_names):
                if not obj:
                    return None
                for property_name in property_names:
                    try:
                        return obj.get_editor_property(property_name)
                    except Exception:
                        pass
                return None

            def get_map_value_by_string_key(source_map, key):
                if not source_map:
                    return None
                string_key = str(key)
                try:
                    value = source_map.get(string_key)
                    if value is not None:
                        return value
                except Exception:
                    pass
                try:
                    return source_map[string_key]
                except Exception:
                    pass
                try:
                    for existing_key, existing_value in source_map.items():
                        if str(existing_key) == string_key:
                            return existing_value
                except Exception:
                    pass
                return None

            def load_asset_or_none(asset_path):
                if not asset_path:
                    return None
                try:
                    return unreal.EditorAssetLibrary.load_asset(asset_path)
                except Exception as exc:
                    unreal.log_warning("GalExcleTools failed to load asset reference {}: {}".format(asset_path, exc))
                    return None

            def load_asset_array(asset_paths):
                result = []
                for asset_path in asset_paths or []:
                    result.append(load_asset_or_none(asset_path))
                return result

            def split_asset_object_path(asset_object_path):
                package_path = asset_object_path.split(".")[0]
                asset_name = package_path.rsplit("/", 1)[-1]
                destination_path = package_path.rsplit("/", 1)[0]
                return destination_path, asset_name

            def load_row_struct(row_struct_path):
                if not row_struct_path:
                    return None
                try:
                    row_struct = unreal.load_object(None, row_struct_path)
                    if row_struct:
                        unreal.log("GalExcleTools story row struct ready: {}".format(row_struct_path))
                    else:
                        unreal.log_warning("GalExcleTools story row struct missing: {}".format(row_struct_path))
                    return row_struct
                except Exception as exc:
                    unreal.log_warning("GalExcleTools failed to load story row struct {}: {}".format(row_struct_path, exc))
                    return None

            def create_data_table_asset(table_asset_path, row_struct):
                if not row_struct:
                    return None
                destination_path, asset_name = split_asset_object_path(table_asset_path)
                unreal.EditorAssetLibrary.make_directory(destination_path)
                try:
                    factory = unreal.DataTableFactory()
                    if not set_first_editor_property(factory, ["struct", "row_struct", "Struct", "RowStruct"], row_struct):
                        unreal.log_warning("GalExcleTools could not assign row struct before creating data table: {}".format(table_asset_path))
                    data_table = unreal.AssetToolsHelpers.get_asset_tools().create_asset(
                        asset_name,
                        destination_path,
                        unreal.DataTable,
                        factory)
                    if data_table:
                        unreal.log("GalExcleTools created story data table: {}".format(table_asset_path))
                    return data_table
                except Exception as exc:
                    unreal.log_warning("GalExcleTools failed to create story data table {}: {}".format(table_asset_path, exc))
                    return None

            def ensure_story_data_table(table_asset_path, row_struct_path):
                data_table = unreal.EditorAssetLibrary.load_asset(table_asset_path)
                if data_table:
                    return data_table, load_row_struct(row_struct_path)
                row_struct = load_row_struct(row_struct_path)
                data_table = create_data_table_asset(table_asset_path, row_struct)
                return data_table, row_struct

            story_tables = manifest.get("StoryTables", [])
            total_tables = len(story_tables)
            completed_tables = 0
            legacy_assets_to_delete = []
            write_progress("UpdateTables", "正在更新剧情表", 82, 0, total_tables)
            for story_table in story_tables:
                table_asset_path = story_table.get("TableAsset")
                csv_path = story_table.get("CsvPath")
                row_struct_path = story_table.get("RowStruct")
                if not table_asset_path or not csv_path:
                    add_error("GalExcleTools story table entry is incomplete: {}".format(story_table))
                    continue
                for legacy_asset_path in story_table.get("LegacyTableAssets", []) or []:
                    if legacy_asset_path and legacy_asset_path != table_asset_path and unreal.EditorAssetLibrary.does_asset_exist(legacy_asset_path):
                        legacy_assets_to_delete.append(legacy_asset_path)
                data_table, row_struct = ensure_story_data_table(table_asset_path, row_struct_path)
                if data_table:
                    try:
                        ok = unreal.DataTableFunctionLibrary.fill_data_table_from_csv_file(data_table, csv_path, row_struct)
                    except TypeError:
                        ok = unreal.DataTableFunctionLibrary.fill_data_table_from_csv_file(data_table, csv_path)
                    if ok:
                        if save_loaded_asset_with_retry(data_table, table_asset_path):
                            unreal.log("GalExcleTools updated story data table: {}".format(table_asset_path))
                            story_table_count += 1
                    else:
                        add_error("GalExcleTools failed to update story data table: {}".format(table_asset_path))
                else:
                    add_error("GalExcleTools could not create or load story data table: {}".format(table_asset_path))
                completed_tables += 1
                write_progress("UpdateTables", "正在更新剧情表", 82 + (8.0 * completed_tables / max(total_tables, 1)), completed_tables, total_tables)

            def normalize_data_table_path(value):
                text = str(value or "")
                if "'" in text:
                    parts = text.split("'")
                    if len(parts) >= 2:
                        text = parts[1]
                return text.strip('"').split(".")[0]

            def data_table_reference(asset_path):
                return "/Script/Engine.DataTable'{}'".format(asset_path)

            def escape_unreal_string(value):
                return str(value or "").replace("\\", "\\\\").replace('"', '\\"')

            def build_story_branch_value(routes):
                entries = []
                for route in routes:
                    target_table = escape_unreal_string(route.get("TargetTable"))
                    option_key = escape_unreal_string(route.get("OptionKey"))
                    if route.get("RequiresChoiceCondition"):
                        entries.append(
                            '(TargetStory="{}",Judjes=((PropName="StoryJudge",JudjeType=Equal,TargetValue="{}")),ConditionType=All,CompleteCount=0)'.format(
                                data_table_reference(target_table),
                                option_key))
                    else:
                        entries.append(
                            '(TargetStory="{}",Judjes=(),ConditionType=All,CompleteCount=0)'.format(
                                data_table_reference(target_table)))
                return "(StoryOnSetMaps=({}))".format(",".join(entries)) if entries else "(StoryOnSetMaps=)"

            def find_manager_row(rows, manager_row):
                for row in rows:
                    if str(row.get("Name", "")).lower() == str(manager_row).lower():
                        return row
                row = dict(Name=manager_row, StoryOnSetTables=dict())
                rows.append(row)
                return row

            def collect_route_texts(value):
                # 把一个单元格的值里所有文本抠出来，**不管它被包成什么形状**。
                #
                # 为什么不能直接 str(value) 再数字符串：
                # export_data_table_to_json_string 给回来的是**结构化 JSON**，
                # 那个结构字段在 Python 里是个 dict（或是 dict 的 list），
                # str() 出来是 {'StoryOnSetMaps': [...]} 这种 repr ——
                # 用的是单引号加冒号，跟写进去的 Unreal 文本格式（TargetStory="..."）
                # **长得完全不一样**，于是数出来永远是 0。
                #
                # 2026-10-13 实测：AllRoad route count mismatch ... expected=3 actual=0
                # 就是这么来的 —— 不是没写进去，是**读的方式不对**。
                #
                # ⚠️ 这段刻意用 # 注释而不是 Python 的文档字符串：
                # 三引号独占一行时，会被 C# 原始字符串当成**结束标记**，
                # 下面整段就变成 C# 代码了 —— 编译必炸。
                texts = []
                if isinstance(value, str):
                    texts.append(value)
                elif isinstance(value, dict):
                    for key, item in value.items():
                        # ⚠️ **键也要收** —— 这一次就是漏在这儿。
                        #
                        # 复扫要数的 "TargetStory" 是 JSON 里的**键名**，不是值：
                        #     {"TargetStory": "...", "Judjes": [...], "CompleteType": ...}
                        # 只收值的话它永远不会出现在文本里，于是永远数出 0 ——
                        # 明明数据写进去了，却报"expected=3 actual=0"。
                        #
                        # 2026-10-13 实测的实际值长这样（键一个都没有）：
                        #     /Script/Engine.DataTable'.../WHK-M2-01.WHK-M2-01' StoryJudge Equal A All 0
                        # 值全在，就是没有 TargetStory —— 一眼就能看出是"收漏了键"。
                        texts.append(str(key))
                        texts.extend(collect_route_texts(item))
                elif isinstance(value, (list, tuple)):
                    for item in value:
                        texts.extend(collect_route_texts(item))
                elif value is not None:
                    texts.append(str(value))
                return texts

            def verify_story_branches(data_table, sources):
                try:
                    rows = json.loads(unreal.DataTableFunctionLibrary.export_data_table_to_json_string(data_table))
                except Exception as exc:
                    add_error("GalExcleTools could not export AllRoad for verification: {}".format(exc))
                    return False
                for source in sources:
                    manager_row = find_manager_row(rows, source.get("ManagerRow"))
                    story_map = manager_row.get("StoryOnSetTables") or {}
                    source_path = normalize_data_table_path(source.get("SourceTable"))
                    matched_value = None
                    for existing_key, existing_value in story_map.items():
                        if normalize_data_table_path(existing_key) == source_path:
                            matched_value = existing_value
                            break
                    if matched_value is None:
                        add_error("GalExcleTools AllRoad verification missed source table: {}".format(source_path))
                        return False
                    # 把值里所有文本摊平了再数。**两种形状都认**：
                    # 结构化 JSON（dict/list）和 Unreal 文本（字符串）——
                    # 前者是 export 给回来的真身，后者是脚本自己写进去的样子。
                    matched_text = " ".join(collect_route_texts(matched_value))
                    routes = source.get("Routes", [])
                    expected_route_count = len(routes)
                    # ⚠️ 数**裸词** TargetStory —— 一种写法覆盖全部三种形状：
                    #   JSON 的键名        → TargetStory
                    #   Unreal 的文本格式  → TargetStory="..."
                    #   摊平之后的拼接文本 → TargetStory（前后是空格）
                    # 之前分别数 "TargetStory=" 和 "\"TargetStory\"" 两种，结果**都匹配不上**：
                    # 摊平时是用空格拼的，引号和等号早在摊平那一步就没了。
                    # 2026-10-13 实测的实际值：
                    #     StoryOnSetMaps TargetStory /Script/.../WHK-M2-01.WHK-M2-01' Judjes PropName ...
                    # ——TargetStory 明明白白在那儿，只是不带等号也不带引号。
                    actual_route_count = matched_text.count("TargetStory")
                    if actual_route_count != expected_route_count:
                        add_error("GalExcleTools AllRoad route count mismatch for {}: expected={} actual={} 实际值：{}".format(
                            source_path, expected_route_count, actual_route_count, matched_text[:200]))
                        return False
                    for route in routes:
                        target_path = normalize_data_table_path(route.get("TargetTable"))
                        option_key = str(route.get("OptionKey") or "")
                        has_expected_condition = (not route.get("RequiresChoiceCondition") or
                                                  option_key in matched_text)
                        if target_path not in matched_text or not has_expected_condition:
                            add_error("GalExcleTools AllRoad verification missed route {} -> {} 实际值：{}".format(
                                option_key, target_path, matched_text[:200]))
                            return False
                return True

            story_branch_info = manifest.get("StoryBranches", {})
            if story_branch_info.get("ShouldUpdate"):
                write_progress("UpdateStoryBranches", "正在更新剧情选项分支", 90)
                all_road_path = story_branch_info.get("DataTable")
                sources = story_branch_info.get("Sources", [])
                all_road = unreal.EditorAssetLibrary.load_asset(all_road_path) if all_road_path else None
                if not all_road:
                    add_error("GalExcleTools could not load AllRoad data table: {}".format(all_road_path))
                else:
                    try:
                        rows = json.loads(unreal.DataTableFunctionLibrary.export_data_table_to_json_string(all_road))

                        # 先按 manager 行把**本次要写的来源**归好组。
                        expected_by_manager = {}
                        for source in sources:
                            manager_name = str(source.get("ManagerRow") or "")
                            expected_by_manager.setdefault(manager_name, []).append(source)

                        # 工具箱管的章节表在这底下。只有落在这里面的旧条目才算"我的"，
                        # 才允许被这次重建清掉 —— 见下面那段注释。
                        managed_story_root = normalize_data_table_path(
                            "{}/ExcelTexts/MainStory".format(target_root))

                        for manager_name, manager_sources in expected_by_manager.items():
                            manager_row = find_manager_row(rows, manager_name)
                            existing_map = manager_row.get("StoryOnSetTables") or {}

                            # ⚠️ **重建**，不是逐条替换。
                            #
                            # 旧写法是"把键与本次来源同路径的那条删掉，再写新的"——
                            # 而章节表**改名过**（M1-1 → WHK-M1）之后旧键根本对不上，
                            # 于是一条都删不掉，新章节只能追加在末尾。
                            # 用户看到的就是：M1 那一格里有 M1-1 / M1-2 / M1-3 / WHK-M1，
                            # **新的第一章排到了第四位**。2026-10-13 实测。
                            #
                            # 注意：那段旧写法在最初版里**就是这样**（00e9ed3），不是谁改坏的 ——
                            # 它的前提是章节表名字稳定；名字一改，它就只剩追加。
                            #
                            # 重建的两条边界：
                            # 1. 只清**落在工具箱的章节表目录里**的旧条目 ——
                            #    指向别处的条目不是工具箱放的，一律原样留着；
                            # 2. 新条目的顺序跟着本次的 sources 走，
                            #    不再有"追加到最后"这回事。
                            rebuilt_story_map = {
                                key: value
                                for key, value in existing_map.items()
                                if not normalize_data_table_path(key).startswith(managed_story_root)
                            }
                            for source in manager_sources:
                                rebuilt_story_map[data_table_reference(source.get("SourceTable"))] = \
                                    build_story_branch_value(source.get("Routes", []))
                            manager_row["StoryOnSetTables"] = rebuilt_story_map

                        updated_json = json.dumps(rows, ensure_ascii=False)
                        ok = unreal.DataTableFunctionLibrary.fill_data_table_from_json_string(all_road, updated_json)
                        if not ok:
                            add_error("GalExcleTools failed to update AllRoad from merged branch JSON")
                        elif verify_story_branches(all_road, sources) and save_loaded_asset_with_retry(all_road, all_road_path):
                            reloaded_all_road = unreal.EditorAssetLibrary.load_asset(all_road_path)
                            story_branches_updated = bool(reloaded_all_road and verify_story_branches(reloaded_all_road, sources))
                            if story_branches_updated:
                                unreal.log("GalExcleTools updated and verified AllRoad story branches")
                    except Exception as exc:
                        add_error("GalExcleTools failed to update AllRoad story branches: {}".format(exc))

            def get_object_path(asset):
                if not asset:
                    return ""
                try:
                    return str(asset.get_path_name())
                except Exception:
                    return str(asset)

            def get_map_value_by_object_path(source_map, object_path):
                if not source_map:
                    return None
                normalized_path = str(object_path).split(".")[0]
                try:
                    for existing_key, existing_value in source_map.items():
                        if get_object_path(existing_key).split(".")[0] == normalized_path:
                            return existing_value
                except Exception:
                    pass
                return None

            def verify_voice_map(source_map, entries, managed_table_root):
                expected_paths = set(str(entry.get("TableAsset", "")).split(".")[0] for entry in entries)
                try:
                    managed_paths = set(
                        get_object_path(key).split(".")[0]
                        for key in source_map.keys()
                        if get_object_path(key).startswith(managed_table_root))
                except Exception:
                    return False
                if managed_paths != expected_paths:
                    return False
                for entry in entries:
                    table_asset_path = entry.get("TableAsset")
                    table_voices = get_map_value_by_object_path(source_map, table_asset_path)
                    actual_waves = get_first_editor_property(table_voices, ["TableWaves", "table_waves"])
                    expected_waves = entry.get("Waves", []) or []
                    if actual_waves is None or len(actual_waves) != len(expected_waves):
                        return False
                    for actual_wave, expected_wave in zip(actual_waves, expected_waves):
                        if not expected_wave:
                            if actual_wave:
                                return False
                        elif get_object_path(actual_wave).split(".")[0] != str(expected_wave).split(".")[0]:
                            return False
                return True

            # 两个槽位成对写：主语言 → VoiceMaps，次级语言 → VoiceSubMaps。
            # 语种和槽位的对应由 C# 侧定死（语种列表第一个 / 第二个），脚本只按清单写，
            # 不自己猜语言。只有一个语种时 SubEntries 是空数组 —— 这里会把次槽清空，
            # 而不是复制一份主语言。
            voice_map_info = manifest.get("VoiceMap", {})
            should_update_voice_maps = voice_map_info.get("ShouldUpdate", False)
            write_progress("UpdateVoiceMaps", "正在更新剧情语音映射", 91)
            if should_update_voice_maps:
                blueprint_asset_path = voice_map_info.get("BlueprintAsset")
                managed_table_root = voice_map_info.get("ManagedTableRoot", target_root + "/ExcelTexts/")
                blueprint_asset = unreal.EditorAssetLibrary.load_asset(blueprint_asset_path) if blueprint_asset_path else None
                generated_class = None
                if blueprint_asset_path:
                    try:
                        generated_class = unreal.EditorAssetLibrary.load_blueprint_class(blueprint_asset_path.split(".")[0])
                    except Exception:
                        generated_class = None
                if generated_class is None and blueprint_asset is not None:
                    try:
                        generated_class = blueprint_asset.generated_class()
                    except Exception:
                        generated_class = None
                class_default_object = unreal.get_default_object(generated_class) if generated_class else None

                def apply_voice_map(map_property, voice_map_entries):
                    # 写一个 map：保留托管目录之外的工程自有表 → 逐表灌 TableWaves →
                    # 保存 → 回读校验。**两个 map 各跑一遍**，所以这里的清理和校验
                    # 都不能依赖"另一个 map 已经写过了"。
                    existing_voice_map = get_first_editor_property(
                        class_default_object, [map_property, map_property.lower()]) or {}
                    merged_voice_map = {}
                    try:
                        for existing_table, existing_value in existing_voice_map.items():
                            if not get_object_path(existing_table).startswith(managed_table_root):
                                merged_voice_map[existing_table] = existing_value
                    except Exception as exc:
                        add_error("GalExcleTools could not read existing MusicPlayer {}: {}".format(map_property, exc))
                        return False

                    valid = not errors
                    for entry in voice_map_entries:
                        table_asset_path = entry.get("TableAsset")
                        data_table = unreal.EditorAssetLibrary.load_asset(table_asset_path) if table_asset_path else None
                        if not data_table:
                            add_error("GalExcleTools could not load voice DataTable: {}".format(table_asset_path))
                            valid = False
                            continue
                        loaded_waves = []
                        for wave_path in entry.get("Waves", []) or []:
                            if not wave_path:
                                loaded_waves.append(None)
                                continue
                            wave_asset = unreal.EditorAssetLibrary.load_asset(wave_path)
                            if not wave_asset:
                                add_error("GalExcleTools could not load voice SoundWave: {}".format(wave_path))
                                valid = False
                            loaded_waves.append(wave_asset)
                        table_voices = unreal.TableVoices()
                        if not set_first_editor_property(table_voices, ["TableWaves", "table_waves"], loaded_waves):
                            add_error("GalExcleTools could not set TableVoices.TableWaves for {}".format(table_asset_path))
                            valid = False
                        merged_voice_map[data_table] = table_voices

                    if not valid:
                        return False

                    try:
                        class_default_object.modify()
                    except Exception:
                        pass
                    if not set_first_editor_property(
                            class_default_object, [map_property, map_property.lower()], merged_voice_map):
                        add_error("GalExcleTools could not set MusicPlayer voice-map property '{}'".format(map_property))
                        return False
                    if not save_loaded_asset_with_retry(blueprint_asset, blueprint_asset_path):
                        return False
                    saved_voice_map = get_first_editor_property(
                        class_default_object, [map_property, map_property.lower()]) or {}
                    if not verify_voice_map(saved_voice_map, voice_map_entries, managed_table_root):
                        add_error("GalExcleTools MusicPlayer {} verification failed after save: {}".format(
                            map_property, blueprint_asset_path))
                        return False
                    unreal.log("GalExcleTools updated MusicPlayer {}: tables={} waves={}".format(
                        map_property,
                        len(voice_map_entries),
                        sum(int(entry.get("AssignedCount", 0)) for entry in voice_map_entries)))
                    return True

                if not blueprint_asset or not class_default_object:
                    add_error("GalExcleTools could not load MusicPlayer blueprint defaults: {}".format(blueprint_asset_path))
                else:
                    primary_ok = apply_voice_map(
                        voice_map_info.get("MapProperty", "VoiceMaps"),
                        voice_map_info.get("Entries", []) or [])
                    sub_property = voice_map_info.get("SubMapProperty") or ""
                    sub_ok = True
                    if sub_property:
                        sub_ok = apply_voice_map(sub_property, voice_map_info.get("SubEntries", []) or [])
                    voice_maps_updated = primary_ok and sub_ok

            # ── 变量列表写入 ────────────────────────────────────────────
            # 背景图 / BGM / 环境音改成**直接写变量列表**，不再走 ExcelTexts 的索引表。
            # 两条路线由 C# 侧决定（UnrealVariableWriteRoute）：
            #   CdoProperty      —— C++ 声明的 UPROPERTY，写蓝图子类的 CDO；Python 直接能做，
            #                       手法和上面 VoiceMaps 那段一致（那条已经跑通）。
            #   BlueprintDefault —— 蓝图自建的变量，必须写 FBPVariableDescription::DefaultValue。
            #                       脚本层做不可靠（蓝图下次编译会把 CDO 改动盖回去），
            #                       所以调 GALLibrary 里那个 C++ 写入器。
            # 脚本内的百分比要**单调递增**：界面把它当执行段的子进度用，
            # 往回走会让进度条倒退。当前顺序：
            #   变量 92 → 立绘 93 → 小预览 94 → 资产类型 96 → 删除 97-98 → 复扫 99 → 100
            write_progress("UpdateVariables", "正在写入素材变量列表", 92)
            variable_requests = manifest.get("Variables", []) or []
            variables_written = 0
            variables_unchanged = 0
            for variable_request in variable_requests:
                variable_asset_path = variable_request.get("TargetAssetPath") or ""
                variable_name = variable_request.get("VariableName") or ""
                variable_route = variable_request.get("Route") or ""
                if not variable_asset_path or not variable_name:
                    # 清单里缺字段是 C# 侧计划的 bug，不能静默跳过 ——
                    # 跳过会让"写入数对不上"变成一条没有上下文的失败。
                    add_error("GalExcleTools 变量写入：请求缺少目标资产或变量名 {}".format(variable_request))
                    continue

                if variable_route == "BlueprintDefault":
                    variable_writer = getattr(unreal, "GALLBlueprintVariableWriter", None)
                    if variable_writer is None:
                        add_error("GalExcleTools 找不到 GALLBlueprintVariableWriter，无法写蓝图变量 {}（确认 GALLibrary 插件已编译）".format(variable_name))
                        continue
                    try:
                        writer_result = variable_writer.ensure_blueprint_variable_default(
                            variable_asset_path,
                            variable_name,
                            variable_request.get("ExportText") or "")
                    except Exception as exc:
                        add_error("GalExcleTools 写蓝图变量 {} 失败：{}".format(variable_name, exc))
                        continue
                    # C++ 那边返回 JSON 字符串；这里只做粗判，细节整条留在日志里给人看。
                    compact_result = str(writer_result).replace(" ", "")
                    if '"ok":true' in compact_result:
                        if '"changed":true' in compact_result:
                            variables_written += 1
                        else:
                            variables_unchanged += 1
                        unreal.log("GalExcleTools 变量 {}：{}".format(variable_name, writer_result))
                    else:
                        add_error("GalExcleTools 写蓝图变量 {} 返回失败：{}".format(variable_name, writer_result))
                    continue

                variable_asset = unreal.EditorAssetLibrary.load_asset(variable_asset_path)
                variable_class = None
                try:
                    variable_class = unreal.EditorAssetLibrary.load_blueprint_class(variable_asset_path.split(".")[0])
                except Exception:
                    variable_class = None
                if variable_class is None and variable_asset is not None:
                    try:
                        variable_class = variable_asset.generated_class()
                    except Exception:
                        variable_class = None
                variable_cdo = unreal.get_default_object(variable_class) if variable_class else None
                if not variable_asset or not variable_cdo:
                    add_error("GalExcleTools 变量写入：载入蓝图失败 {}".format(variable_asset_path))
                    continue

                variable_kind = variable_request.get("Kind") or ""
                if variable_kind == "AssetList":
                    loaded_assets = []
                    list_valid = True
                    for asset_object_path in variable_request.get("AssetObjectPaths", []) or []:
                        loaded_asset = unreal.EditorAssetLibrary.load_asset(asset_object_path)
                        if not loaded_asset:
                            add_error("GalExcleTools 变量写入：找不到资产 {}".format(asset_object_path))
                            list_valid = False
                        loaded_assets.append(loaded_asset)
                    if not list_valid:
                        continue
                    new_variable_value = loaded_assets
                elif variable_kind == "FloatList":
                    new_variable_value = [float(number) for number in (variable_request.get("Numbers", []) or [])]
                else:
                    add_error("GalExcleTools 变量写入：不认识的载荷类型 {}".format(variable_kind))
                    continue

                try:
                    variable_cdo.modify()
                except Exception:
                    pass
                if not set_first_editor_property(variable_cdo, [variable_name, variable_name.lower()], new_variable_value):
                    add_error("GalExcleTools 变量写入：设置 {} 失败（{}）".format(variable_name, variable_asset_path))
                    continue
                if save_loaded_asset_with_retry(variable_asset, variable_asset_path):
                    variables_written += 1
                    unreal.log("GalExcleTools 变量 {} 已写入 {}".format(variable_name, variable_asset_path))
                else:
                    add_error("GalExcleTools 变量写入：保存失败 {}".format(variable_asset_path))
            unreal.log("GalExcleTools 变量写入完成：写入 {} 项，未变 {} 项".format(variables_written, variables_unchanged))

            def build_lustration_struct(row, existing_item=None):
                # Keep Unreal-side Vfx data intact. The tool owns imported texture
                # layers, but VFX materials are configured manually in the data asset.
                item = existing_item if existing_item is not None else unreal.LustrationStruct()
                color = row.get("Color") or {}
                linear_color = unreal.LinearColor(
                    float(color.get("R", 0.0)),
                    float(color.get("G", 0.0)),
                    float(color.get("B", 0.0)),
                    float(color.get("A", 1.0)))
                set_first_editor_property(item, ["Name", "name"], row.get("Name", ""))
                set_first_editor_property(item, ["Color", "color"], linear_color)
                set_first_editor_property(item, ["Cloth", "cloth"], load_asset_array(row.get("Cloth", [])))
                set_first_editor_property(item, ["Face", "face"], load_asset_array(row.get("Face", [])))
                set_first_editor_property(item, ["Adorn", "adorn"], load_asset_array(row.get("Adorn", [])))
                return item

            # ── 图集精灵 ─────────────────────────────────────────────
            # 清单里的 LustrationAtlas 只在**真打过图集**时才有内容。
            # 必须在 UpdateLustration 之前跑：立绘行里存的是精灵路径，
            # 精灵还没建出来时 load_asset 拿到的是 None，写进数据资产就是空引用。
            def set_sprite_property(target, candidates, value, label):
                # 属性名别赌。Paper2D 这几个字段在版本之间叫法变过
                # （trimmed_in_source_image / b_trimmed_in_source_image），
                # 挨个试，全都不存在才记一条警告 —— 不拦路，但要说出来。
                for candidate in candidates:
                    try:
                        target.set_editor_property(candidate, value)
                        return True
                    except Exception:
                        continue
                add_warning("GalExcleTools 精灵属性 {} 写不进去（{}，试过：{}）".format(
                    label, target.get_path_name(), ", ".join(candidates)))
                return False

            # 图集精灵的类。裁边之后要靠它记「内容在画布里的归一化矩形」，
            # 没重编译 GALLibrary 时这个类不存在 —— 那种情况下面会警告并退回普通精灵。
            gal_sprite_class = getattr(unreal, "GALPaperSprite", None)

            def ensure_paper_sprite(sprite_name, folder):
                # 已存在就复用：重复同步时精灵名不变，重建一只只会白丢原来的引用。
                path = folder + "/" + sprite_name
                if unreal.EditorAssetLibrary.does_asset_exist(path):
                    existing = unreal.load_asset(path)
                    if gal_sprite_class is not None and isinstance(existing, gal_sprite_class):
                        return existing
                    if gal_sprite_class is None:
                        # 插件没重编译：普通精灵还能显示，但摆不回原位置（没有 atlas_rect）。
                        add_warning(
                            "GalExcleTools 找不到 GALPaperSprite（GALLibrary 未重编译？）："
                            "本次按普通精灵写入，图集位置无法还原。")
                        return existing
                    # 旧版本建的是普通 UPaperSprite：它没有 atlas_rect，直接复用会一直缺数据。
                    # 精灵是派生资产，删掉重建是安全的（素材本体不动）。
                    unreal.EditorAssetLibrary.delete_loaded_asset(existing)
                    if unreal.EditorAssetLibrary.does_asset_exist(path):
                        # 删不掉通常是还被数据资产引用着（上一次同步留下的引用）。
                        # 抛给调用方统一报错，别在这儿返回 None 让上层再猜一次。
                        raise RuntimeError(
                            "旧精灵删不掉（可能仍被数据资产引用）：{}。"
                            "请重跑一次同步，或手动删除该目录下的 Frames 后重试。".format(path))
                asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
                sprite_class = gal_sprite_class or unreal.PaperSprite
                return asset_tools.create_asset(
                    sprite_name, folder, sprite_class, unreal.PaperSpriteFactory())

            def apply_lustration_atlas():
                global sprites_confirmed
                groups = (manifest.get("LustrationAtlas") or {}).get("Groups") or []
                if not groups:
                    return
                write_progress("LustrationAtlas", "正在按图集生成精灵", 92)
                for entry in groups:
                    atlas_name = entry.get("AtlasName") or ""
                    atlas_path = entry.get("AtlasObjectPath") or ""
                    folder = entry.get("SpriteFolder") or ""
                    frames = entry.get("Frames") or []
                    texture = unreal.EditorAssetLibrary.load_asset(atlas_path) if atlas_path else None
                    if not texture:
                        add_error("GalExcleTools 图集贴图在引擎里找不到：{}".format(atlas_path or atlas_name))
                        continue
                    # 尺寸优先用清单里带的（打包器自己写进帧表的，最准）。
                    # UE 5.8 的 Texture2D 上没有 imported_size 这个反射属性，
                    # get_editor_property 会直接抛；退一步问 blueprint_get_size，
                    # 再不行就先跳过 source_texture_dimension（它只是精灵的缩放提示，
                    # 不影响取图区域和位置）。
                    texture_width = int(entry.get("AtlasWidth") or 0)
                    texture_height = int(entry.get("AtlasHeight") or 0)
                    if texture_width <= 0 or texture_height <= 0:
                        try:
                            texture_width = int(texture.blueprint_get_size_x())
                            texture_height = int(texture.blueprint_get_size_y())
                        except Exception:
                            texture_width = 0
                            texture_height = 0
                        if texture_width <= 0 or texture_height <= 0:
                            add_warning(
                                "GalExcleTools 图集贴图尺寸未知：{}（精灵会缺 source_texture_dimension，不影响显示）"
                                .format(atlas_path))
                    for frame in frames:
                        sprite_name = frame.get("Name") or ""
                        sprite_path = frame.get("SpriteObjectPath") or ""
                        rect = frame.get("Rect") or {}
                        if not sprite_name or not sprite_path:
                            add_error("GalExcleTools 图集帧缺少精灵名或路径（{}）".format(atlas_name))
                            continue
                        try:
                            sprite = ensure_paper_sprite(sprite_name, folder)
                        except Exception as exc:
                            add_error("GalExcleTools 精灵创建失败：{} —— {}".format(sprite_path, exc))
                            continue
                        if not sprite:
                            add_error("GalExcleTools 精灵创建失败：{}".format(sprite_path))
                            continue
                        try:
                            # 顺序有讲究：先把贴图指过去、再写区域。
                            # 反过来的话那次 source_texture 赋值会因为区域还是 0
                            # 而被当成"新精灵"，把区域重置成整张贴图。
                            sprite.set_editor_property("source_texture", texture)
                            sprite.set_editor_property("source_uv", unreal.Vector2D(
                                float(rect.get("X", 0)), float(rect.get("Y", 0))))
                            sprite.set_editor_property("source_dimension", unreal.Vector2D(
                                float(rect.get("W", 0)), float(rect.get("H", 0))))
                        except Exception as exc:
                            add_error("GalExcleTools 精灵取图区域写不进去：{} —— {}".format(sprite_path, exc))
                            continue
                        # 下面这几项只在编辑器数据里，写一次就会触发重建（几何 / 包围盒 / 锚点），
                        # 并在结束时把值烘进 BakedSource* —— 打包后 GetSlateAtlasData 读的就是那份。
                        # 贴图尺寸未知时跳过这一项：它只是"缩放提示"，不影响取图区域。
                        if texture_width > 0 and texture_height > 0:
                            set_sprite_property(
                                sprite, ["source_texture_dimension"],
                                unreal.Vector2D(float(texture_width), float(texture_height)),
                                "source_texture_dimension")
                        # 裁剪信息必须一起写：图集默认会裁掉透明边，只给矩形的话每一格
                        # 都会被贴到画布左上角，整组立绘的位置会跳。
                        source_size = frame.get("SpriteSourceSize") or rect
                        set_sprite_property(
                            sprite, ["trimmed_in_source_image", "b_trimmed_in_source_image"],
                            bool(frame.get("Trimmed")), "trimmed")
                        set_sprite_property(
                            sprite, ["origin_in_source_image_before_trimming", "origin_in_source_image"],
                            unreal.Vector2D(
                                float(source_size.get("X", 0)), float(source_size.get("Y", 0))),
                            "trim origin")
                        set_sprite_property(
                            sprite, ["source_image_dimension_before_trimming", "source_image_dimension"],
                            unreal.Vector2D(
                                float(source_size.get("W", 0)), float(source_size.get("H", 0))),
                            "trim source dimension")
                        set_sprite_property(
                            sprite, ["rotated_in_source_image", "b_rotated_in_source_image"],
                            bool(frame.get("Rotated")), "rotated")
                        # 内容框（归一化 0..1）：UI 拿它设锚点，把这一格摆回原画布的位置。
                        #   left/top      = 裁边偏移 / 画布尺寸
                        #   right/bottom  = (裁边偏移 + 格子尺寸) / 画布尺寸
                        # 不裁边时偏移是 0、格子就是画布 → 自然退化成 (0,0,1,1)。
                        canvas_size = frame.get("SourceSize") or {}
                        canvas_width = float(canvas_size.get("W") or 0)
                        canvas_height = float(canvas_size.get("H") or 0)
                        if gal_sprite_class is not None and canvas_width > 0 and canvas_height > 0:
                            content = frame.get("SpriteSourceSize") or rect
                            left = float(content.get("X") or 0) / canvas_width
                            top = float(content.get("Y") or 0) / canvas_height
                            right = left + float(rect.get("W") or 0) / canvas_width
                            bottom = top + float(rect.get("H") or 0) / canvas_height
                            set_sprite_property(
                                sprite, ["atlas_rect"],
                                unreal.Vector4(left, top, right, bottom), "atlas_rect")
                        # 精灵是**独立包**：不显式保存，离线 commandlet 退出后不落盘，
                        # 数据资产里就会挂着一批磁盘上不存在的资产。
                        if not save_asset_path_with_retry(sprite_path):
                            continue
                        sprites_confirmed += 1
                unreal.log("GalExcleTools atlas sprites confirmed: {}".format(sprites_confirmed))

            apply_lustration_atlas()

            lustration_info = manifest.get("LustrationInfo", {})
            write_progress("UpdateLustration", "正在更新立绘数据", 93)
            data_asset_path = lustration_info.get("DataAsset")
            map_property = lustration_info.get("MapProperty", "Infor")
            lustration_rows = lustration_info.get("Rows", [])
            should_update_lustration = lustration_info.get("ShouldUpdate", bool(lustration_rows))
            if data_asset_path and should_update_lustration:
                data_asset = unreal.EditorAssetLibrary.load_asset(data_asset_path)
                if data_asset:
                    existing_lustration_map = get_first_editor_property(data_asset, [map_property, map_property.lower(), "Infor", "infor"]) or {}
                    lustration_map = {}
                    for row in lustration_rows:
                        key = row.get("Key")
                        if not key:
                            continue
                        existing_item = get_map_value_by_string_key(existing_lustration_map, key)
                        lustration_map[str(key)] = build_lustration_struct(row, existing_item)
                    try:
                        data_asset.modify()
                    except Exception:
                        pass
                    if set_first_editor_property(data_asset, [map_property, map_property.lower(), "Infor", "infor"], lustration_map):
                        if save_loaded_asset_with_retry(data_asset, data_asset_path):
                            unreal.log("GalExcleTools updated lustration data asset: {} rows={}".format(data_asset_path, len(lustration_map)))
                            lustration_updated = True
                    else:
                        add_error("GalExcleTools could not set lustration map property '{}' on {}".format(map_property, data_asset_path))
                else:
                    add_error("GalExcleTools could not load lustration data asset: {}".format(data_asset_path))

            portraits_info = manifest.get("PortraitsInfo", {})
            write_progress("UpdatePortraits", "正在更新小预览数据", 94)
            portraits_data_asset_path = portraits_info.get("DataAsset")
            portraits_map_property = portraits_info.get("MapProperty", "Infor")
            portrait_rows = portraits_info.get("Rows", [])
            should_update_portraits = portraits_info.get("ShouldUpdate", bool(portrait_rows))
            if portraits_data_asset_path and should_update_portraits:
                portraits_data_asset = unreal.EditorAssetLibrary.load_asset(portraits_data_asset_path)
                if portraits_data_asset:
                    portraits_map = {}
                    for row in portrait_rows:
                        key = row.get("Key")
                        if not key:
                            continue
                        portraits_map[str(key)] = build_lustration_struct(row, None)
                    try:
                        portraits_data_asset.modify()
                    except Exception:
                        pass
                    if set_first_editor_property(portraits_data_asset, [portraits_map_property, portraits_map_property.lower(), "Infor", "infor"], portraits_map):
                        if save_loaded_asset_with_retry(portraits_data_asset, portraits_data_asset_path):
                            unreal.log("GalExcleTools updated portrait data asset: {} rows={}".format(portraits_data_asset_path, len(portraits_map)))
                            portraits_updated = True
                    else:
                        add_error("GalExcleTools could not set portrait map property '{}' on {}".format(portraits_map_property, portraits_data_asset_path))
                else:
                    add_error("GalExcleTools could not load portrait data asset: {}".format(portraits_data_asset_path))

            # ── 清理多余素材（**只在前面没出错时才做**）──────────────────
            #
            # 这些素材之所以"用不上了"，是因为前面几步把引用（变量列表、数据表）
            # 改指向了新的东西 —— **前提是改成功了**。
            # 要是写变量 / 写表失败了，那些引用**还指着这些素材**，
            # 这时候删掉就是"引用全丢"。
            #
            # 2026-10-13 实测：写蓝图变量 BGMaps 返回失败，而删除照跑，
            # 于是 19 个文件被清掉、蓝图引用全断（靠同步前的提交才恢复回来）。
            #
            # 顺带说明：删除**范围**本身是对的 —— 素材文件夹里不能有别的，
            # 旧素材的引用一旦改掉就是垃圾，留着才乱。要防的是"没改成就删"，
            # 不是"删得太多"。
            pending_deletes = []
            for group in deletes:
                pending_deletes.extend(group.get("Assets", []) or [])
            pending_deletes.extend(legacy_assets_to_delete)

            if pending_deletes and errors:
                # 有失败项就不删：宁可留一堆旧素材（下次同步会再清一遍），
                # 也不要删掉还被引用着的东西 —— 后者不可逆。
                add_warning(
                    "GalExcleTools 跳过清理多余素材：本次有失败项（{} 条），"
                    "现在删可能删掉还被引用着的资产；待清理项共 {} 个。".format(
                        len(errors), len(pending_deletes)))
                pending_deletes = []

            # ⚠️ **把"这次刚写进去的"从待删名单里摘掉** —— 这一步是零境那边用血的教训换来的。
            #
            # 它的原话（sync_character_sequences.py 的 _cleanup_old_assets）：
            #   「比价必须忽略大小写。……逐字节比会把自己刚建好的资产判成"该清掉的旧资产"：
            #     实测 2026-09-22，特效层新建的图集贴图 / 3 只精灵 / Flipbook 被整批 force delete」
            # 它的做法就是先把这次的新路径归一化成小写集合，再从待删里剔掉。
            #
            # 这边 2026-10-13 踩的是同一个坑：Dn_* 那批立绘层贴图**这次刚导入**（18:31:27），
            # 紧接着删除阶段就判它们是"多余" —— 名字比对差一个大小写或归一化就够了。
            # 后果不只是白删：删完引用就断了，而复扫还会说"删除后文件仍在"
            # （包被加载着，ForceDeleteObjects 卸载不掉，文件就留在盘上）。
            #
            # 判据用**这次真正导进去的包路径**（task_targets 里那一串），归一化成小写再比。
            just_written = set()
            for entry in task_targets:
                package = str(entry[1] or "").split(".")[0].lower()
                if package:
                    just_written.add(package)
            # 被这条安全过滤摘掉的路径。复扫时要为它们补一条 Ok=True 的记录：
            # C# 那边按"计划里的删除数"核对验证条数，少一条会把整次同步判成未完成。
            skipped_just_written_paths = []
            if just_written and pending_deletes:
                kept = []
                skipped_just_written = 0
                for asset_path in pending_deletes:
                    if str(asset_path).split(".")[0].lower() in just_written:
                        skipped_just_written += 1
                        skipped_just_written_paths.append(asset_path)
                        continue
                    kept.append(asset_path)
                if skipped_just_written:
                    add_warning(
                        "GalExcleTools 待清理里有 {} 个是这次刚导入的，已从删除名单里摘掉"
                        "（不然会自己删掉自己刚写的东西）。".format(skipped_just_written))
                pending_deletes = kept

            # ── 删除**挪到脚本最后**（2026-11-03）──────────────────────────
            #
            # 顺序：导入 → 写变量/表 → 保存 → 记录资产类型 → **才删文件**。
            # 只有"所有保存都做完之后再删"，才不会出现"刚删掉、某个脏包又被保存写回来"。
            #
            # 原来这里是"先删、再 save_directory"——那个顺序是反的，而且那一步 save
            # 从来没解决过任何问题：save 不会删文件，只会把内存里的脏包写下去。
            # 真正让 2026-10-13 那批"38 个删不掉"消失的，是后来加的 os.remove 兜底。
            #
            # 真正的删除在下面 [PURGE] 段。

            # ── 资产类型清单 ────────────────────────────────────────────
            # 把这次涉及到的资产**当时的类名**写下来，给"同步前检测"用。
            #
            # 为什么非要问 Unreal：光看文件认不出蓝图化的数据资产
            # （它们报的类名是 Blueprint，不是 DataAsset），更认不出 PaperZD 那种细类名。
            # 检测那张表的价值全在"标红的就真要去处理"，所以类型必须是**问来的**。
            # 这一段不额外花时间 —— 脚本本来就在 Unreal 里跑着。
            write_progress("WriteAssetTypes", "正在记录资产类型", 96)
            type_paths = []
            for variable_request in manifest.get("Variables", []) or []:
                type_paths.append(variable_request.get("TargetAssetPath") or "")
            for section_key in ("LustrationInfo", "PortraitsInfo"):
                type_paths.append((manifest.get(section_key) or {}).get("DataAsset") or "")
            type_paths.append((manifest.get("VoiceMap") or {}).get("BlueprintAsset") or "")
            type_paths.append((manifest.get("StoryBranches") or {}).get("DataTable") or "")
            for entry in manifest.get("StoryTables", []) or []:
                type_paths.append(entry.get("TableAsset") or "")

            def describe_asset_class(object_path):
                # 返回类名（"Blueprint" / "WidgetBlueprint" / "DataTable"…）；
                # 读不到就返回空串 —— 空串在 C# 那边一律当"不判"，绝不判失败。
                try:
                    asset_data = unreal.EditorAssetLibrary.find_asset_data(object_path)
                    if not asset_data.is_valid:
                        return ""
                    class_path = asset_data.get_editor_property("asset_class_path")
                    # TopLevelAssetPath 在 5.1+ 有 asset_name；老版本只能从字符串里抠。
                    try:
                        value = class_path.get_editor_property("asset_name")
                    except Exception:
                        text = str(class_path)
                        marker = text.rfind('"')
                        start = text.rfind('"', 0, marker)
                        value = text[start + 1:marker] if start >= 0 and marker > start else text
                    # ⚠️ 必须把字面量 "None" 干掉。Python 里 get_editor_property 拿不到
                    # 某个字段时返回的是 None，而 str(None) 是 "None" —— 那个字符串
                    # 到了 C# 那边会被当成一个真实的类名，于是判成"类型不对"（假红）。
                    if value is None or str(value) in ("", "None"):
                        return ""
                    return str(value)
                except Exception as exc:
                    unreal.log_warning("GalExcleTools 读资产类型失败 {}：{}".format(object_path, exc))
                    return ""

            type_entries = []
            seen_type_paths = set()
            for object_path in type_paths:
                if not object_path or object_path in seen_type_paths:
                    continue
                seen_type_paths.add(object_path)
                type_entries.append({
                    "objectPath": object_path,
                    "assetClass": describe_asset_class(object_path)
                })

            if asset_types_path:
                try:
                    atomic_write_json(asset_types_path, type_entries)
                except Exception as exc:
                    # 写不了清单不影响同步本身 —— 检测那边会退回"不判类型"。
                    add_warning("GalExcleTools 写资产类型清单失败：{}".format(exc))

            # ── [PURGE] 清理多余素材：只删磁盘文件，放在所有保存之后 ──────────
            #
            # 位置是刻意的（2026-11-03）：导入 → 写设置 → 保存 → 记录类型 → **才删**。
            # 这一段之后到写结果之间**不能再有任何保存动作** —— 否则刚删掉的文件
            # 会被某个脏包保存时又写回来（那不是"复活机制"，就是"保存会写文件"）。
            #
            # 删除方式见 purge_extra_asset 的注释：不走 delete_asset（会全库扫描并崩编辑器）。
            #
            # 先把这次保存过的引用方资产在资产注册表里刷新一遍。
            # `purge_extra_asset` 判“还被谁引用”用的是注册表的依赖图，而不是重新序列化资产；
            # AllRoad / MusicPlayer 刚被改写并保存，注册表里可能还留着上一版的依赖（旧表）——
            # 于是旧表明明已经没人用了，还会被当成“被引用着”跳过删除
            # （2026-11-10 用户报的：同步后 WHK-M1 / WHK-M7 还在）。
            refresh_files = []
            for saved_asset_path in saved_asset_paths:
                disk_file = asset_path_to_disk_file(saved_asset_path)
                if disk_file and os.path.exists(disk_file):
                    refresh_files.append(disk_file)
            if pending_deletes and refresh_files:
                try:
                    registry = unreal.AssetRegistryHelpers.get_asset_registry()
                    registry.scan_files_synchronous(refresh_files, True)
                    registry.wait_for_completion()
                    unreal.log("GalExcleTools refreshed asset registry for {} saved asset(s) before cleanup".format(
                        len(refresh_files)))
                except Exception as exc:
                    add_warning("GalExcleTools 刷新资产注册表失败（旧引用可能还在，清理会跳过）：{}".format(exc))

            write_progress("DeleteAssets", "正在清理虚幻中的多余素材", 97, 0, len(pending_deletes))
            still_present = []
            skipped_purges = []
            if pending_deletes:
                purge_roots = set()
                for delete_index, asset_path in enumerate(pending_deletes):
                    status = purge_extra_asset(asset_path)

                    package_dir = str(asset_path).split(".")[0].rsplit("/", 1)[0]
                    if package_dir:
                        purge_roots.add(package_dir)

                    # 以**磁盘**为准复核：动作说成功不算数，文件没了才算。
                    if status == "deleted" and not asset_file_exists(asset_path):
                        deleted_count += 1
                    elif status == "skipped":
                        skipped_purges.append(asset_path)
                    elif asset_file_exists(asset_path):
                        still_present.append(asset_path)

                    write_progress_throttled("DeleteAssets", "正在清理虚幻中的多余素材",
                                   97 + (1.0 * (delete_index + 1) / max(len(pending_deletes), 1)),
                                   delete_index + 1, len(pending_deletes))

                # 让注册表跟上磁盘：不然 does_asset_exist 还是 true、内容浏览器里
                # 会留一批"点开报错"的空条目，下次检测也会把它们当成还在。
                if purge_roots:
                    try:
                        unreal.AssetRegistryHelpers.get_asset_registry().scan_paths_synchronous(
                            sorted(purge_roots), True)
                        unreal.log("GalExcleTools asset registry rescanned: {}".format(sorted(purge_roots)))
                    except Exception as exc:
                        add_warning(
                            "GalExcleTools 清理后重扫资产注册表失败（重启编辑器即可恢复一致）：{}".format(exc))

                if skipped_purges:
                    add_warning("GalExcleTools 有 {} 个多余素材仍被引用或编辑器占用着，本次没删（下次同步会再试）：{}".format(
                        len(skipped_purges), "；".join(skipped_purges[:5])))

                if still_present:
                    add_warning("GalExcleTools 有 {} 个多余素材删不掉（可能被占用或没有写权限），"
                                "共 {} 个待删：{}".format(
                                    len(still_present), len(pending_deletes),
                                    "；".join(still_present[:5])))

            # ── 执行后复扫验证 ──────────────────────────────────────────
            # 光靠计数判断不了"同步成功"：计数能对上、内容却是错的完全可能
            # （导入了 27 个文件，但不是那 27 个）。
            # 所以执行完**再扫一遍实际状态**，逐项核对计划里的每一条 ——
            # 该在的在不在、该没的是不是真没了。
            # 这一层是零境那边最值得学的：它专门有个 UnrealBridgeVerificationService 干这个，
            # 而且核对不过就**拒绝写入成功状态**（下面 errors 非空 → Success=false）。
            write_progress("Verify", "正在复扫验证同步结果", 99)
            for display_name, package_path in task_targets:
                present = bool(unreal.EditorAssetLibrary.does_asset_exist(package_path))
                # ObjectPath 与 C# 的 SourceHashes 用同一口径（包路径 + .资产名）：
                # C# 拿复扫失败的路径从状态里剔除，写成短包名会永远对不上。
                object_path = "{}.{}".format(package_path, package_path.rsplit("/", 1)[-1])
                verification.append({
                    "DisplayName": display_name,
                    "ObjectPath": object_path,
                    "ExpectPresent": True,
                    "Present": present,
                    "Ok": present
                })
                if not present:
                    add_error("GalExcleTools 复扫验证未通过：{} 不在 {}".format(display_name, package_path))

            for asset_path in pending_deletes:
                if asset_path in skipped_purges:
                    # 被引用着、这次**主动没删**的：不是失败，别在这里判红。
                    # 但**必须留一条 Ok=True 的记录** —— C# 按"计划里的删除数"核对
                    # 验证条数，少一条就会把整次同步判成"未完整完成"。
                    # （2026-11-03 的约定本来就是"skipped 不参与判定"，这里让条数也对得上。）
                    still_there = asset_file_exists(asset_path)
                    verification.append({
                        "DisplayName": "跳过清理 {}".format(asset_path.rsplit("/", 1)[-1]),
                        "ObjectPath": asset_path,
                        "ExpectPresent": True,
                        "Present": still_there,
                        "Ok": True
                    })
                    continue

                # **以磁盘为准**：does_asset_exist 查的是资产注册表，而删除这件事上
                # 注册表、动作返回值、磁盘三方口径并不一致（见 asset_path_to_disk_file
                # 那段注释）。文件没了才算删掉 —— 而删文件这件事上面那一步已经做过了。
                still_there = asset_file_exists(asset_path)
                verification.append({
                    "DisplayName": "清理 {}".format(asset_path.rsplit("/", 1)[-1]),
                    "ObjectPath": asset_path,
                    "ExpectPresent": False,
                    "Present": still_there,
                    "Ok": not still_there
                })
                if still_there:
                    add_error("GalExcleTools 复扫验证未通过：{} 删除后文件仍在磁盘上".format(asset_path))

            # 这次刚导入、因而从清理名单里摘掉的：它们在导入阶段已经有一条验证记录，
            # 但 C# 的"计划验证条数"把删除组里的它们也算了一份 —— 这里补一条 Ok=True
            # 的"跳过清理"记录，把条数补齐，别让安全过滤变成假失败。
            for asset_path in skipped_just_written_paths:
                verification.append({
                    "DisplayName": "跳过清理（本次刚导入） {}".format(asset_path.rsplit("/", 1)[-1]),
                    "ObjectPath": asset_path,
                    "ExpectPresent": True,
                    "Present": asset_file_exists(asset_path),
                    "Ok": True
                })

            # 改名：旧路径必须没了、新路径必须在了 —— 两条都要查，
            # 只查一条的话"改到一半"（旧没了新也没有）会被当成功。
            for rename_display, rename_source, rename_target in renamed_packages:
                source_still_there = bool(unreal.EditorAssetLibrary.does_asset_exist(rename_source))
                target_present = bool(unreal.EditorAssetLibrary.does_asset_exist(rename_target))
                verification.append({
                    "DisplayName": "改名 {}".format(rename_display),
                    "ObjectPath": "{}.{}".format(rename_target, rename_target.rsplit("/", 1)[-1]),
                    "ExpectPresent": True,
                    "Present": target_present and not source_still_there,
                    "Ok": target_present and not source_still_there
                })
                if not (target_present and not source_still_there):
                    add_error("GalExcleTools 复扫验证未通过：改名 {} 之后旧路径 {} 或新路径 {} 不对".format(
                        rename_display, rename_source, rename_target))

            failed_verifications = [item for item in verification if not item["Ok"]]
            unreal.log("GalExcleTools verification: {} item(s), {} failed".format(
                len(verification), len(failed_verifications)))

            write_result(True)
            write_progress("Completed", "Unreal 同步已完成" if not errors else "Unreal 同步完成，但存在失败项", 100)
            unreal.log("GalExcleTools sync finished. Imported task count: {}, deleted extra asset count: {}".format(len(tasks), deleted_count))
            """;

        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// 跑一次同步。
    ///
    /// 【为什么改成 async】进程编排交给了 <see cref="UnrealSyncProcessRunner"/> ——
    /// 那套修掉了老实现里的三个坑：取消时进程杀不掉（取消落在 Task.Delay 里直接掀掉循环，
    /// 循环顶部那句 Kill 永远轮不到，编辑器成孤儿占着工程锁）、子进程输出没固定 UTF-8
    /// （中文日志必然乱码，偏偏只在出错时被人看）、拿退出码判成败（commandlet 只要工程里
    /// 别处有编译错误就返回非 0）。
    ///
    /// 【在线 / 离线】本项目选的是"**只给同步这条链路走在线**"（2026-10-12 定的选项 C）：
    /// 编辑器开着时走 Python 远程执行、快约十倍；连不上才退回离线冷启。
    /// 选路与回退都在 <see cref="UnrealPythonTaskExecutionService"/> 里，
    /// 这里只把"没匹配到在线"和"在线失败退回"两种情况转成给别人看的话（两个回调）。
    /// </summary>
    /// <summary>
    /// 进程输出只留末尾这一段。
    ///
    /// 留**末尾**而不是开头：报错时要的是"最后发生了什么"（脚本抛的异常、编辑器崩在哪），
    /// 开头那几十行都是插件加载、日志初始化之类，对定位没多大用。
    /// </summary>
    private static string TrimProcessOutput(string? output, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return "（进程没有任何输出 —— 这一条本身就是线索：它可能根本没启动起来）";
        }

        return output.Length <= maxLength
            ? output
            : $"…（前文已省略 {output.Length - maxLength} 个字符）…{Environment.NewLine}{output[^maxLength..]}";
    }

    public async Task<UnrealSyncResult> RunAsync(
        UnrealSyncContext context,
        UnrealSyncChangePlan changePlan,
        IProgress<UnrealSyncProgressUpdate>? progress = null,
        Action<string>? onUsedOffline = null,
        Action<string>? onOfflineFallback = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var savedFolder = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Saved", "GalExcleTools");
        Directory.CreateDirectory(savedFolder);
        var manifestPath = Path.Combine(savedFolder, "gal-sync-manifest.json");
        var scriptPath = Path.Combine(savedFolder, "gal_sync_import.py");
        var progressPath = Path.Combine(savedFolder, "gal-sync-progress.json");
        var resultPath = Path.Combine(savedFolder, "gal-sync-result.json");

        // 上一轮的进度/结果文件先清掉。删不掉不是致命错误 —— 判成败看的是
        // 「结果文件是不是这一轮写的」（下面 verdict 里的 IsFreshOutput），那才是兜底。
        UnrealSyncProcessRunner.TryClearStaleFile(progressPath);
        UnrealSyncProcessRunner.TryClearStaleFile(resultPath);

        // 这三条是 **C# 侧的准备段**，统一带 Stage=prepare，让界面把它们放进
        // Prepare 那一段（见 UnrealSyncProgressPlan）。以前它们分别是 40/48/55，
        // 而窗口把收到的一切都当 Execute 段的子进度 —— 于是进度条会在"写清单"
        // 这一瞬间从提交完的 ~44% 直接跳到 ~66%，看起来像跳过了整个准备阶段。
        progress?.Report(new UnrealSyncProgressUpdate("正在写入同步清单...", 0)
        {
            Stage = UnrealSyncProgressPlan.Prepare
        });
        WriteManifest(context, changePlan, manifestPath, progressPath, resultPath);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new UnrealSyncProgressUpdate("正在写入 Unreal Python 脚本...", 40)
        {
            Stage = UnrealSyncProgressPlan.Prepare
        });
        WritePythonScript(scriptPath, manifestPath);
        cancellationToken.ThrowIfCancellationRequested();

        // 离线的启动参数：冷启一个无头编辑器跑同一份脚本（这条路一直有，
        // 也是唯一一条"编辑器没开"时能走的路）。
        var offlineStartInfo = new ProcessStartInfo
        {
            FileName = context.EditorPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        offlineStartInfo.ArgumentList.Add(context.UnrealProjectPath);
        // ⚠️ 用 `-run=pythonscript -script=<路径>`，**不是** `-ExecutePythonScript=<路径>`。
        //
        // 后者是"编辑器启动选项"，在 UnrealEditor-Cmd 这条无头路径下不一定被处理 ——
        // 表现就是"进程跑完了、脚本根本没执行、所以没写结果文件"，
        // 然后被"结果文件新鲜度"那条判成败的规则判成失败。现象绕得很，不好往回推。
        //
        // 2026-10-13 实测撞上，去零境那边对了一眼才发现命令形式不同
        // （它一直是 `-run=pythonscript -script=...`，还多一个 `-nosound`）。
        offlineStartInfo.ArgumentList.Add("-run=pythonscript");
        offlineStartInfo.ArgumentList.Add($"-script={scriptPath}");
        offlineStartInfo.ArgumentList.Add("-unattended");
        offlineStartInfo.ArgumentList.Add("-nosplash");
        offlineStartInfo.ArgumentList.Add("-nosound");
        offlineStartInfo.ArgumentList.Add("-nop4");

        var launch = _taskExecutionService.BuildLaunch(
            context.EditorPath,
            context.UnrealProjectPath,
            scriptPath,
            Path.Combine(savedFolder, "gal-sync-remote-job.json"),
            offlineStartInfo);

        progress?.Report(new UnrealSyncProgressUpdate(
            launch.UsesRunningEditor
                ? "正在通过运行中的编辑器执行（在线）..."
                : "正在启动 Unreal Editor 命令进程（离线，较慢）...",
            80)
        {
            // 构造启动参数的收尾，仍属于"准备"；随后脚本自己从 60 开始报执行进度。
            Stage = UnrealSyncProgressPlan.Prepare
        });

        var processResult = await UnrealPythonTaskExecutionService.RunWithOfflineFallbackAsync(
            launch,
            offlineStartInfo,
            startInfo => UnrealSyncProcessRunner.RunAsync(
                startInfo,
                progressPath,
                progress,
                _jsonOptions,
                UnrealSyncTimeout,
                "无法启动 Unreal Editor。",
                "Unreal Editor 同步超过 30 分钟，已终止进程。",
                // 判成败看**结果文件是不是这一轮写的**，不看退出码：
                // 退出码非 0 可能只是工程里别处有编译错误，与本轮成不成无关；
                // 而脚本走到最后一定会 write_result（见脚本末尾），
                // 所以"结果不新鲜"就等于"它没跑完"。
                //
                // ⚠️ 失败时**必须把进程输出一起带上**。
                // 2026-10-13 实测：这里只报了一句"没有写出结果"，而唯一能说明
                // "编辑器为什么没跑起来"的就是那段 stdout/stderr —— 结果它被扔了，
                // 于是只能靠猜。verdict 拿得到 result，就没有理由不带。
                verdict: result => UnrealSyncProcessRunner.IsFreshOutput(resultPath, result.StartedAtUtc)
                    ? null
                    : $"Unreal 没有写出这一轮的同步结果（结果文件缺失，或仍是上一轮留下的）。"
                      + $"\r\n退出码：{result.ExitCode}；用时：{(result.StartedAtUtc == default ? "未知" : (DateTime.UtcNow - result.StartedAtUtc).ToString(@"mm\:ss"))}"
                      + $"\r\n结果文件：{resultPath}"
                      + $"\r\n—— Unreal 进程输出 ——\r\n{TrimProcessOutput(result.Output, 3000)}",
                cancellationToken: cancellationToken),
            onNoOnlineEditor: onUsedOffline,
            onOfflineFallback: onOfflineFallback).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        // 脚本已经报了 100，这里只是 C# 在收尾（读结果文件 / 日志）。百分比也给 100，
        // 否则归一化之后会从 100% 倒退回 87.5% —— 那正是"进度条忽然往回走"的来源。
        progress?.Report(new UnrealSyncProgressUpdate("正在收集 Unreal 同步结果...", 100)
        {
            Stage = "Collect"
        });
        var output = processResult.Output + ReadLatestLogSnippet(context);
        var report = ReadExecutionReport(resultPath);
        return new UnrealSyncResult(processResult.ExitCode, manifestPath, scriptPath, progressPath, resultPath, output, report);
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
        var importGroups = allImportGroups
            .Select(group => new UnrealSyncImportGroup(
                group.Destination,
                forceFullSync
                    ? group.Files.ToList()
                    : group.Files
                        .Where(path => SourceFileNeedsImport(context, group.Destination, path, syncState, sourceHashes))
                        .ToList()))
            .Where(group => group.Files.Count > 0)
            .ToList();

        var deleteGroups = BuildDeleteGroups(
            context,
            characters,
            imageSets,
            musicPaths,
            ambientPaths,
            soundEffectPaths,
            voicePaths,
            allStoryTables,
            getPortraitPreviewPathsByLayerFileName,
            syncState,
            atlasIndex);

        // 删除范围的规矩（2026-10-13 定下来的，两句话）：
        //
        //   1. **工具箱独占的子目录** → 清空（"素材文件夹里不能有别的"）。
        //      背景图 ImageS/Background_Image/PlotUse、BGM Sound/BGM/PlotUse、
        //      语音 Sound/Voice/<章节>/、ExcelTexts —— 这些目录里只有工具箱的东西。
        //
        //   2. **和工程共用的目录** → 只删**工具箱自己写过的那些**（名单来自同步状态）。
        //      Sound/Scene_Effect 就是这一类：里面同时住着工程自己的
        //      MetaScene / Scene_Class，整目录清一次就把它俩清掉了。
        //
        // 落点搬进 Sound/ 之后，"路径在工具箱的落点里"不再等于"这个目录归工具箱" ——
        // 这是这次弄丢六个文件的根子。判断依据要落到"目录里除了工具箱的还有没有别人的"。
        //
        // 补一条相关的：**引用还没改好就删** 是另一个坑（写 BGMaps 失败、删除照跑，
        // 于是引用全断）。那道闸门加在脚本里 —— 删之前先看有没有失败项，不在这一层。

        // ── 素材改名：能改名就不要"删旧 + 导新" ──────────────────────
        //
        // 源文件改了名，老做法是"旧资产进删除组被删掉 + 新资产再导入一遍"——
        // 那会把 Unreal 里**所有引用旧资产的地方全部打断**。
        // 改名的正确做法是保留引用（零境那边专门有一个 OP_RENAME 干这个）。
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

        // 素材索引表（ExsIndexMap）2026-12-05 随 SPSceneMaps 一起退休：
        // 特殊音效改成写变量列表，那张表已经从工程里删掉，这里不再生成、不再导入。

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
        var storyBranchesChanged = storyBranches.Count > 0 &&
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
        var voiceMapsChanged =
            allStoryTables.Count > 0 &&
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

    // BuildAssetIndexTableSyncEntries / ComputeAssetIndexTablesHash 已删（2026-12-05）：
    // ExsIndexMap 是最后一张素材索引表，特殊音效改成写 MusicActor 的 SPSceneMaps 列表后
    // 这张表也从工程里删了。别再把它加回来 —— 每次同步都会去建一个不该存在的表。


    public static List<string> GetCharacterLayerImportPaths(CharacterInfo character, CharacterLayerKind layerKind)
    {
        return CharacterLayerAssetService.GetLayerPaths(character, layerKind);
    }

    public static string GetLustrationLayerDestinationPath(
        UnrealSyncContext context,
        CharacterInfo character,
        CharacterLayerKind layerKind)
    {
        // 图层目录名的映射收口到 UnrealSyncPathPolicy.GetCharacterLayerFolderName 一处。
        //
        // 这里原来写的是：服装硬编码 "DN_Cloths"、其余走 CharacterLayerAssetService.GetFolderName。
        // 而那个 GetFolderName 是**本地素材库**那套（服装叫 DN_Cloth，单数），
        // 和目标不是同一套名字 —— 两边混用迟早出事，现在明确分开：
        // 本地布局用 GetFolderName，Unreal 目标用 PathPolicy。
        //
        // ⚠️ 用 **EffectiveAssetCode** 而不是 character.Code：
        // 别名角色的贴图就放在本体目录里（它们共用同一批文件），
        // 拿别名代号建目录会让同一张图被导入两份，Unreal 里凭空多一套资产。
        return UnrealSyncPathPolicy.GetCharacterLayerFolder(EffectiveAssetCode(character), layerKind);
    }

    /// <summary>
    /// 别名（<see cref="CharacterInfo.IsLinked"/>）返回被绑定的本体代号，其余返回自己的代号。
    /// 别名共用本体的贴图，目录也只能有一个。
    ///
    /// <para><b>别和"数据行的代号"混为一谈</b>：立绘信息表里别名<b>有自己的行</b>
    /// （第一列就是别名自己的 Code/Name/Color，游戏里 <c>TalkChar = QiTwilight</c>
    /// 要查得到），只是那一行里的贴图引用指到 <c>Qi/</c> 目录下。
    /// 行用 <c>character.Code</c>，目录用 <c>EffectiveAssetCode</c> —— 两个口径分开是这功能的要点。</para>
    ///
    /// <para><b>internal 而不是 private</b>：图集模式下精灵的落点也要用同一个口径
    /// （见 <c>LustrationAtlasPaths</c>）。这套"目录用哪个代号"的规则只能有一份实现，
    /// 复制一份出去迟早有一边忘了改。</para>
    /// </summary>
    internal static string EffectiveAssetCode(CharacterInfo character)
    {
        return string.IsNullOrWhiteSpace(character.LinkedToCode)
            ? character.Code
            : character.LinkedToCode;
    }

    public static string GetPortraitPreviewDestinationPath(UnrealSyncContext context, CharacterInfo character)
    {
        // 现在是**平铺**目录，传哪个代号结果都一样；但仍然按 EffectiveAssetCode 取 ——
        // 以后若 UnrealSyncPathPolicy.GetPortraitPreviewFolder 改成按角色分目录，
        // 别名也会跟着落到本体目录，不会凭空多出一套预览资产。
        return UnrealSyncPathPolicy.GetPortraitPreviewFolder(EffectiveAssetCode(character));
    }

    private static string? BuildPortraitPreviewAssetReference(
        string destinationPath,
        IReadOnlyDictionary<string, string> previewPathsByLayerFileName,
        string layerPath)
    {
        return previewPathsByLayerFileName.TryGetValue(Path.GetFileName(layerPath), out var previewPath) && File.Exists(previewPath)
            ? BuildTextureReference(destinationPath, previewPath)
            : null;
    }

    public static string BuildTextureReference(string destinationPath, string sourcePath)
    {
        var assetName = NormalizeImportedAssetName(Path.GetFileNameWithoutExtension(sourcePath));
        return $"Texture2D'{destinationPath}/{assetName}.{assetName}'";
    }

    public static string BuildSoundWaveReference(string destinationPath, string sourcePath)
    {
        var assetName = NormalizeImportedAssetName(Path.GetFileNameWithoutExtension(sourcePath));
        return $"SoundWave'{destinationPath}/{assetName}.{assetName}'";
    }

    public static string GetProjectVoiceDestinationPath(UnrealSyncContext context, string voicePath)
    {
        var voiceRootPath = GetProjectVoiceFolderPath(context.Project);
        var relativeFolder = GetProjectVoiceRelativeFolder(voiceRootPath, voicePath);
        if (string.IsNullOrWhiteSpace(relativeFolder))
        {
            return UnrealSyncPathPolicy.VoiceFolder;
        }

        var segments = relativeFolder
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Where(segment => !string.IsNullOrWhiteSpace(segment))
            .ToArray();
        if (segments.Length == 0)
        {
            return UnrealSyncPathPolicy.VoiceFolder;
        }

        segments[0] = SanitizeUnrealAssetName(StoryCsvService.RemoveChapterSectionSuffix(segments[0]));
        return $"{UnrealSyncPathPolicy.VoiceFolder}/{string.Join("/", segments)}";
    }

    public static string BuildAssetObjectPath(string destinationPath, string sourcePath)
    {
        var assetName = NormalizeImportedAssetName(Path.GetFileNameWithoutExtension(sourcePath));
        return $"{destinationPath}/{assetName}.{assetName}";
    }

    public static string? ResolveEditorExecutable(string enginePath)
    {
        if (string.IsNullOrWhiteSpace(enginePath))
        {
            return null;
        }

        if (File.Exists(enginePath))
        {
            var fileName = Path.GetFileName(enginePath);
            if (fileName.Equals("UnrealEditor-Cmd.exe", StringComparison.OrdinalIgnoreCase))
            {
                return enginePath;
            }

            if (fileName.Equals("UnrealEditor.exe", StringComparison.OrdinalIgnoreCase))
            {
                var cmdPath = Path.Combine(Path.GetDirectoryName(enginePath)!, "UnrealEditor-Cmd.exe");
                return File.Exists(cmdPath) ? cmdPath : enginePath;
            }

            return null;
        }

        var binPath = Path.Combine(enginePath, "Engine", "Binaries", "Win64");
        var cmdCandidate = Path.Combine(binPath, "UnrealEditor-Cmd.exe");
        if (File.Exists(cmdCandidate))
        {
            return cmdCandidate;
        }

        var editorCandidate = Path.Combine(binPath, "UnrealEditor.exe");
        return File.Exists(editorCandidate) ? editorCandidate : null;
    }

    public static int CountAssets(string folderPath)
    {
        return Directory.Exists(folderPath)
            ? Directory.EnumerateFiles(folderPath, "*.uasset", SearchOption.TopDirectoryOnly).Count()
            : 0;
    }

    public static int CountAssetsRecursive(string folderPath)
    {
        return Directory.Exists(folderPath)
            ? Directory.EnumerateFiles(folderPath, "*.uasset", SearchOption.AllDirectories).Count()
            : 0;
    }

    /// <summary>
    /// 对象路径 → 磁盘上的 <c>.uasset</c> 路径。
    ///
    /// <para><b>两套根</b>：<c>/Game/AssetMaterial/…</c> 落在 <see cref="UnrealSyncContext.TargetContentFolderPath"/>
    /// （= <c>Content/AssetMaterial</c>）；其余 <c>/Game/…</c>（例如 <c>/Game/Movies</c>）
    /// 落在 <c>Content</c> 根下。</para>
    ///
    /// <para>⚠️ 以前所有路径都拼到 AssetMaterial 底下，于是 <c>/Game/Movies/MV00_Event</c>
    /// 变成 <c>Content/AssetMaterial/Game/Movies/MV00_Event.uasset</c> —— 永远不存在。
    /// 结果三个过场视频每轮同步都被判成"目标缺失"重新导入一遍（354 MB 重导 + 包被刷新），
    /// 用户 2026-12-06 报的「每次同步都刷新这三个视频」就是它。</para>
    /// </summary>
    public static string AssetObjectPathToFilePath(UnrealSyncContext context, string objectPath)
    {
        var packagePath = objectPath.Split('.')[0].Trim('/');
        var targetRoot = UnrealSyncPathPolicy.AssetMaterialRoot.Trim('/');
        if (packagePath.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
        {
            var relativePath = packagePath[targetRoot.Length..].Trim('/');
            return Path.Combine(
                context.TargetContentFolderPath,
                relativePath.Replace('/', Path.DirectorySeparatorChar) + ".uasset");
        }

        return UnrealObjectPathToContentFilePath(context, objectPath);
    }

    private static string AssetFolderPathToFilePath(UnrealSyncContext context, string folderPath)
    {
        var targetRoot = UnrealSyncPathPolicy.AssetMaterialRoot.Trim('/');
        var relativePath = folderPath.Trim('/').StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase)
            ? folderPath.Trim('/')[targetRoot.Length..].Trim('/')
            : folderPath.Trim('/');

        return Path.Combine(context.TargetContentFolderPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static string? BuildAssetObjectPathFromAssetFile(UnrealSyncContext context, string assetFilePath)
    {
        var relativePath = Path.GetRelativePath(context.TargetContentFolderPath, assetFilePath);
        if (relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
        {
            return null;
        }

        var packagePath = Path.ChangeExtension(relativePath, null)?.Replace(Path.DirectorySeparatorChar, '/');
        if (string.IsNullOrWhiteSpace(packagePath))
        {
            return null;
        }

        var assetName = Path.GetFileNameWithoutExtension(assetFilePath);
        return $"{UnrealSyncPathPolicy.AssetMaterialRoot.TrimEnd('/')}/{packagePath}.{assetName}";
    }

    private static string BuildAssetFolderPathFromFolder(UnrealSyncContext context, string folderPath)
    {
        var relativePath = Path.GetRelativePath(context.TargetContentFolderPath, folderPath);
        if (relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
        {
            return UnrealSyncPathPolicy.AssetMaterialRoot;
        }

        return $"{UnrealSyncPathPolicy.AssetMaterialRoot.TrimEnd('/')}/{relativePath.Replace(Path.DirectorySeparatorChar, '/')}";
    }

    public UnrealSyncState ReadState(UnrealSyncContext context)
    {
        var path = GetUnrealSyncStatePath(context);
        if (!File.Exists(path))
        {
            return new UnrealSyncState();
        }

        try
        {
            var state = JsonSerializer.Deserialize<UnrealSyncState>(File.ReadAllText(path)) ?? new UnrealSyncState();
            // JSON 反序列化出来的字典用的是默认比较器（区分大小写），
            // 与模型里声明的 OrdinalIgnoreCase 不一致；对象路径、图集名都要求大小写不敏感。
            // 老状态里缺少的字段在这里一并补成空表：读取方不再各自判空。
            state.SourceHashes = EnsureCaseInsensitiveMap(state.SourceHashes);
            state.SourceFingerprints = EnsureCaseInsensitiveMap(state.SourceFingerprints);
            state.StoryTableAssetHashes = EnsureCaseInsensitiveMap(state.StoryTableAssetHashes);
            state.AtlasHashes = EnsureCaseInsensitiveMap(state.AtlasHashes);
            return state;
        }
        catch (IOException error)
        {
            throw new IOException($"读取同步状态失败：{path}", error);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"同步状态文件内容损坏：{path}", error);
        }
    }

    private static Dictionary<string, string> EnsureCaseInsensitiveMap(Dictionary<string, string>? source)
    {
        if (source is not null && ReferenceEquals(source.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            return source;
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source is not null)
        {
            foreach (var (key, value) in source)
            {
                map[key] = value;
            }
        }

        return map;
    }

    /// <summary>
    /// 记下"同步到哪了"。
    ///
    /// ⚠️ **部分成功也要记** —— 这是这份状态最要紧的一条语义。
    ///
    /// 以前只有整次全部成功才写（看调用点那个 if），而那意味着：只要有一项没过，
    /// 下次就把**全部**重新导一遍。用户 2026-10-13 的原话是「每次都要全量导入」——
    /// 368 个素材每次重导几分钟，而其中绝大多数上一次就已经导好了。
    ///
    /// 所以现在按「这次确实成功了的」来记：
    /// - **导入**：只记复扫里 Ok 的那些，failedImportObjectPaths 里的排除掉；
    /// - **数据表**：只有本次表数量对得上时才记（tablesComplete），否则保留旧值下次重来；
    /// - **那几个整段哈希**（立绘 / 预览 / 索引表 / 语音映射 / 剧情分支）：
    ///   只有整次成功才更新 —— 它们对应的是"改一处、整段重写"的操作，
    ///   做一半就记下来会让失败的那段**永远补不上**。
    /// - **旧键**：只有整次成功才清掉。失败 / 取消时脚本会跳过删除，旧键（已不在当前源里的
    ///   资产路径）还要留着当"清理白名单"和改名识别的依据。
    ///
    /// 一句话：**成功的别重做，失败的别漏掉。**
    /// </summary>
    public void WriteState(
        UnrealSyncContext context,
        UnrealSyncChangePlan changePlan,
        IReadOnlyCollection<string>? failedImportObjectPaths = null,
        bool tablesComplete = true,
        bool wholeRunSucceeded = true)
    {
        var statePath = GetUnrealSyncStatePath(context);
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        var state = ReadState(context);
        state.StateVersion = CurrentUnrealSyncStateVersion;
        state.LastSyncedAt = DateTimeOffset.Now;

        if (wholeRunSucceeded)
        {
            state.LustrationHash = changePlan.LustrationHash;
            // 图集成员哈希跟着立绘那一段一起写：它们描述的是同一件事
            // （"这一轮的立绘素材长什么样"），分开更新会出现
            // "内容哈希是新的、图集哈希还是旧的"，下一轮就白白重打一次。
            state.AtlasHashes = changePlan.AtlasHashes.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.OrdinalIgnoreCase);
            state.PortraitsHash = changePlan.PortraitsHash;
            state.VoiceMapsHash = changePlan.VoiceMapsHash;
            state.StoryBranchesHash = changePlan.StoryBranchesHash;
            var storyBranchAssetPath = UnrealObjectPathToContentFilePath(context, StoryBranchDataTableAssetPath);
            state.StoryBranchesAssetHash = File.Exists(storyBranchAssetPath)
                ? ComputeFileHash(storyBranchAssetPath)
                : string.Empty;
        }
        // 整段哈希不更新时**保持旧值**（ReadState 已经把旧状态读回来了）——
        // 下次检测会发现它们还是"变了"，于是那几段会重来一遍。这正是我们要的。

        // 哪些不记：这次复扫明确失败了的导入。
        var failed = failedImportObjectPaths is null || failedImportObjectPaths.Count == 0
            ? null
            : new HashSet<string>(failedImportObjectPaths, StringComparer.OrdinalIgnoreCase);
        // ⚠️ 这些项在第一轮里被跳过之后，**绝不能再从 changePlan.SourceHashes 里补回来**。
        // 旧实现有一段对所有非表键的 TryAdd，把刚判失败的导入又签成了"已同步"；
        // 下一轮看到目标存在、哈希又相等，就永久漏导了（2026-12-24 审计确认）。

        // 数据表没全过时，把表那几条也排除掉（它们的键就是表的资产路径）。
        HashSet<string>? incompleteTables = null;
        if (!tablesComplete && changePlan.StoryTables.Count > 0)
        {
            incompleteTables = new HashSet<string>(
                changePlan.StoryTables.Select(table => table.TableAsset),
                StringComparer.OrdinalIgnoreCase);
        }

        var writtenSourceHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var allStoryTableKeys = new HashSet<string>(changePlan.AllStoryTableAssets, StringComparer.OrdinalIgnoreCase);
        var writtenStoryTableKeys = new HashSet<string>(changePlan.StoryTableWriteAssets, StringComparer.OrdinalIgnoreCase);
        foreach (var (objectPath, hash) in changePlan.SourceHashes)
        {
            if (failed?.Contains(objectPath) == true || incompleteTables?.Contains(objectPath) == true)
            {
                continue;
            }

            // 剧情表：**只有这一轮真写过才记账**。
            //
            // 以前这里不分写没写，把计划时算好的源哈希整体覆盖进状态 —— 于是"没写的表"
            // 也被签成了已同步。下一轮 SourceFileNeedsAssetUpdate 拿状态里的哈希和
            // 当前 CSV 一比，永远相等，那张表从此再也不会被写。
            // 2026-12-04 那张 WHK-M1-00：367 行里 208 行的背景索引对不上，起因就是这个。
            //
            // ⚠️ 但"这轮跳过的表"**不能删掉旧记录** —— 只能不更新。
            // 删掉等于把它降级成"从来没同步过"，下一轮必然全量重写；
            // 而它一旦写了，刚才写过的那批又因为被跳过被删账……
            // 两边对调，每同步一次就无谓重写一半的表（2026-12-05 实测：73 张里
            // 36 写、37 跳过，下一轮正好翻个个儿）。
            // 正确语义就一条：**这一轮没写的，一切都保持原样。**
            if (allStoryTableKeys.Contains(objectPath) && !writtenStoryTableKeys.Contains(objectPath))
            {
                continue;
            }

            writtenSourceHashes[objectPath] = hash;
        }

        foreach (var tableAsset in changePlan.AllStoryTableAssets)
        {
            if (writtenStoryTableKeys.Contains(tableAsset))
            {
                continue;
            }

            if (state.SourceHashes.TryGetValue(tableAsset, out var keptHash) && !string.IsNullOrWhiteSpace(keptHash))
            {
                writtenSourceHashes[tableAsset] = keptHash;
            }
        }

        if (!wholeRunSucceeded || !tablesComplete)
        {
            // 失败 / 取消 / 崩溃时，脚本会整段跳过删除（见内嵌脚本的 pending_deletes 闸门），
            // 改名也可能只做了一部分。此时把旧状态里「这份计划已经没有」的键也带过来：
            //   · Scene_Effect 的清理白名单来自 SourceHashes.Keys，丢了旧键就永远认不出
            //     那些历史托管的文件，它们只能永久留在工程里；
            //   · 改名识别要拿旧路径的哈希去和新文件比，丢了旧键，下一次改名就会退化成
            //     「删旧 + 导新」，Unreal 里的引用全断。
            // 等某次真的全量成功后再按当前计划收口（上面的赋值会自然清掉这些旧键）。
            foreach (var (objectPath, hash) in state.SourceHashes)
            {
                writtenSourceHashes.TryAdd(objectPath, hash);
            }
        }

        state.SourceHashes = writtenSourceHashes;

        // 指纹跟着哈希走：只有被记账的那些才留指纹（失败 / 没写的下一轮重算，不猜）。
        var writtenFingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var objectPath in writtenSourceHashes.Keys)
        {
            if (changePlan.SourceFingerprints.TryGetValue(objectPath, out var fingerprint) &&
                !string.IsNullOrWhiteSpace(fingerprint))
            {
                writtenFingerprints[objectPath] = fingerprint;
            }
        }

        if (!wholeRunSucceeded || !tablesComplete)
        {
            // 被保留下来的旧键也要带上旧指纹；否则以后源文件回来时会因为没有指纹而白重算一遍。
            foreach (var (objectPath, fingerprint) in state.SourceFingerprints)
            {
                if (writtenSourceHashes.ContainsKey(objectPath) &&
                    !string.IsNullOrWhiteSpace(fingerprint))
                {
                    writtenFingerprints.TryAdd(objectPath, fingerprint);
                }
            }
        }

        state.SourceFingerprints = writtenFingerprints;

        // 表资产的指纹：只在这一轮真把表写完时更新。
        // 没写完就记账，下次比对会以为"表是新的"，等于又给自己签了一张空头支票。
        if (wholeRunSucceeded && tablesComplete)
        {
            state.StoryTableAssetHashes ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tableAsset in changePlan.StoryTableWriteAssets)
            {
                var tableFilePath = AssetObjectPathToFilePath(context, tableAsset);
                if (File.Exists(tableFilePath))
                {
                    state.StoryTableAssetHashes[tableAsset] = ComputeFileHash(tableFilePath);
                }
            }
        }
        // 状态是下一轮「哪些已同步」的唯一依据：写一半崩溃会让整个素材库回落成全量重导。
        AtomicFileWriter.WriteAllText(statePath, JsonSerializer.Serialize(state, _jsonOptions));
    }

    /// <summary>
    /// 同步**没走完**（崩溃 / 取消）时，按磁盘证据把「这一轮确实写进去了的」记进状态。
    ///
    /// 为什么需要它：正常路径靠结果文件里的复扫报告判定成功项；可编辑器一崩，
    /// 结果文件根本没有，WriteState 那段就执行不到 —— 这一轮已经导好的东西全部作废，
    /// 下次检测又原样重来一遍（2026-11-03 实测：状态停在 10/16，之后每次失败都从零开始）。
    ///
    /// 判据只有一条：**目标 .uasset 的修改时间不早于这次运行开始**。
    /// 不用「文件存在」—— 存在只能说明历史上导过，不能说明这一轮导成功。
    /// 留 3 秒余量，避开时间戳精度与启动耗时。
    ///
    /// 返回记下的条数，供日志说明。
    /// </summary>
    public int RecordImportsWrittenSince(
        UnrealSyncContext context,
        UnrealSyncChangePlan changePlan,
        DateTime startedAtUtc)
    {
        var threshold = startedAtUtc.AddSeconds(-3);
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in changePlan.ImportGroups)
        {
            foreach (var file in group.Files)
            {
                planned.Add(BuildAssetObjectPath(group.Destination, file));
            }
        }

        foreach (var table in changePlan.StoryTables)
        {
            if (!string.IsNullOrWhiteSpace(table.TableAsset))
            {
                planned.Add(table.TableAsset);
            }
        }

        if (planned.Count == 0)
        {
            return 0;
        }

        var written = new List<string>();
        var notWritten = new List<string>();
        foreach (var objectPath in planned)
        {
            var filePath = AssetObjectPathToFilePath(context, objectPath);
            var wasWrittenThisRun =
                File.Exists(filePath) && File.GetLastWriteTimeUtc(filePath) >= threshold;
            (wasWrittenThisRun ? written : notWritten).Add(objectPath);
        }

        if (written.Count == 0)
        {
            return 0;
        }

        // tablesComplete 传 true：表的成败已经逐张体现在 notWritten 里，
        // 别再让 WriteState 用「整段作废」那条粗规则把它们一次性全丢掉。
        WriteState(context, changePlan, notWritten, tablesComplete: true, wholeRunSucceeded: false);
        return written.Count;
    }

    private static void AddImportGroup(
        List<UnrealSyncImportGroup> groups,
        string destination,
        IReadOnlyCollection<string> files,
        string? soundClassPath = null)
    {
        if (files.Count == 0)
        {
            return;
        }

        // ⚠️ 同一个目标目录**只能有一组**。
        //
        // 别名和本体现在算出来是同一个 destination（见 EffectiveAssetCode），
        // 如果各加一组，同一批文件会在清单里出现两次：
        // 导入脚本逐个导一遍（Unreal 侧报"已存在"或重复导入）、
        // 导入计数翻倍、复扫时同一路径被验两次。
        // 这里合并 —— 同一个目录的源文件取并集去重，顺序仍按文件名。
        var existing = groups.FirstOrDefault(group =>
            string.Equals(group.Destination, destination, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            groups.Add(new UnrealSyncImportGroup(destination, files.OrderBy(Path.GetFileName).ToList(), soundClassPath));
            return;
        }

        var merged = existing.Files
            .Concat(files)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        groups[groups.IndexOf(existing)] = existing with { Files = merged };
    }

    private static void AddProjectVoiceImportGroups(
        List<UnrealSyncImportGroup> groups,
        UnrealSyncContext context,
        IReadOnlyCollection<string> voicePaths)
    {
        foreach (var group in voicePaths
            .Where(File.Exists)
            .GroupBy(path => GetProjectVoiceDestinationPath(context, path), StringComparer.OrdinalIgnoreCase))
        {
            AddImportGroup(groups, group.Key, group.ToList());
        }
    }

    /// <summary>
    /// 找出"其实是同一个素材改了名"的项 —— 新目标路径的源哈希，等于某个待删旧路径的源哈希。
    ///
    /// 【判据的两个前提】
    /// 1. **文件改名内容不变**，所以哈希相同；内容改过的话哈希不同，就不算改名
    ///    （那种本该导新删旧，是对的）。
    /// 2. **目标路径上还没有资产** —— 已经有的那是"覆盖"，不是"改名"。
    ///    改名的前提是旧资产还在（下面查了磁盘），两者不会同时成立。
    ///
    /// 【为什么不新增状态字段】
    /// <c>state.SourceHashes</c> 已经是"目标对象路径 → 源文件内容哈希"，
    /// 而这一轮的 <paramref name="sourceHashes"/> 是同一个口径的新值 —— 两下一比就够了。
    /// 多存一份"源文件 → 目标路径"的映射当然更直接，但那要改状态文件结构、
    /// 还得处理老状态没有那个字段的情况；用哈希比是零成本的。
    /// </summary>
    private List<UnrealSyncRenameEntry> BuildUnrealSyncRenameEntries(
        UnrealSyncContext context,
        IReadOnlyList<UnrealSyncImportGroup> allImportGroups,
        IReadOnlyList<UnrealSyncDeleteGroup> deleteGroups,
        IReadOnlyDictionary<string, string> sourceHashes,
        UnrealSyncState syncState)
    {
        if (syncState.SourceHashes.Count == 0 || deleteGroups.Count == 0)
        {
            return [];
        }

        // 待删的旧路径 → 它当初的源哈希。只有"磁盘上确实还有这个 .uasset"的才是候选 ——
        // 已经没了的没什么可改名的。
        var deleteCandidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in deleteGroups)
        {
            foreach (var assetPath in group.Assets)
            {
                if (string.IsNullOrWhiteSpace(assetPath) ||
                    !syncState.SourceHashes.TryGetValue(assetPath, out var oldHash) ||
                    string.IsNullOrWhiteSpace(oldHash))
                {
                    continue;
                }

                if (File.Exists(AssetObjectPathToFilePath(context, assetPath)))
                {
                    deleteCandidates[assetPath] = oldHash;
                }
            }
        }

        if (deleteCandidates.Count == 0)
        {
            return [];
        }

        var renames = new List<UnrealSyncRenameEntry>();
        var claimedOldPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in allImportGroups)
        {
            foreach (var filePath in group.Files)
            {
                var targetObjectPath = BuildAssetObjectPath(group.Destination, filePath);

                // 目标已经有了 → 那是覆盖，不是改名。
                if (File.Exists(AssetObjectPathToFilePath(context, targetObjectPath)))
                {
                    continue;
                }

                if (!sourceHashes.TryGetValue(targetObjectPath, out var newHash) ||
                    string.IsNullOrWhiteSpace(newHash))
                {
                    continue;
                }

                // 一对一：一个旧路径只能被认领一次（两个源文件内容碰巧一样时，
                // 不限制就会让第二个也去改同一个旧资产）。
                var oldPath = deleteCandidates
                    .Where(pair => !claimedOldPaths.Contains(pair.Key) &&
                                   string.Equals(pair.Value, newHash, StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Key)
                    .FirstOrDefault();
                if (string.IsNullOrWhiteSpace(oldPath))
                {
                    continue;
                }

                claimedOldPaths.Add(oldPath);
                var oldName = Path.GetFileName(oldPath).Split('.')[0];
                renames.Add(new UnrealSyncRenameEntry(
                    oldPath,
                    targetObjectPath,
                    $"{oldName} → {Path.GetFileNameWithoutExtension(filePath)}"));
            }
        }

        return renames;
    }

    private List<UnrealSyncDeleteGroup> BuildDeleteGroups(
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        IReadOnlyList<ImageSetSyncInput> imageSets,
        IReadOnlyCollection<string> musicPaths,
        IReadOnlyCollection<string> ambientPaths,
        IReadOnlyCollection<string> soundEffectPaths,
        IReadOnlyCollection<string> voicePaths,
        IReadOnlyList<UnrealStoryTableSyncEntry> storyTables,
        Func<CharacterInfo, IReadOnlyDictionary<string, string>> getPortraitPreviewPathsByLayerFileName,
        UnrealSyncState syncState,
        LustrationAtlasIndex atlasIndex)
    {
        var groups = new List<UnrealSyncDeleteGroup>();
        // 「上一次同步时工具箱写下去的那些」—— 给和工程共用的目录当白名单用。
        var managedObjectPaths = syncState.SourceHashes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 图集分类：和导入组同一个循环，一一对应。
        // 它们的落点都是工具箱独占的子目录，所以直接清空"不在期望集合里的"。
        foreach (var imageSet in imageSets)
        {
            // /Game/Movies 可能还放着工程自己的视频资产：不能按"工具箱期望集合"整目录清理。
            if (string.Equals(imageSet.DestinationFolder, UnrealSyncPathPolicy.MoviesFolder, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AddDeleteGroup(
                groups,
                context,
                imageSet.DestinationFolder,
                imageSet.FilePaths.Select(GetExpectedImportedAssetName));
        }

        AddDeleteGroup(groups, context, UnrealSyncPathPolicy.BgmFolder, musicPaths.Select(GetExpectedImportedAssetName));

        // ⚠️ 场景音效的目录**和工程共用**：`Sound/Scene_Effect` 里除了工具箱导进去的
        // Sc*/SE*，还住着工程自己的 MetaScene / Scene_Class。
        // 所以这里不能"清空不在期望集合里的"，只能删**工具箱自己写过的那些**。
        // 2026-10-13 实测：整目录清一次就把那两个工程资产清掉了（已从提交还原）。
        //
        // 判断"这个目录归谁"不能只看路径 —— 落点搬进 `Sound/` 就意味着一部分目录是共用的。
        AddDeleteGroup(
            groups,
            context,
            UnrealSyncPathPolicy.SceneEffectFolder,
            ambientPaths.Concat(soundEffectPaths).Select(GetExpectedImportedAssetName),
            restrictToObjectPaths: managedObjectPaths);

        AddProjectVoiceDeleteGroups(groups, context, voicePaths);

        var expectedExcelTextAssets = storyTables
            .Select(entry => entry.TableAsset)
            .Concat(new[]
            {
                // ⚠️ 剧情选项分支表**必须列进来**：这个删除组是 recursive 的，
                // 凡是 ExcelTexts 下不在期望集合里的资产都会被删。
                // （2026-10-13：常量与落点已经对齐 —— StoryBranchDataTableAssetPath
                //   现在就是 ExcelTexts/AllRoad。这条保留是**结构上的保底**：
                //   以后常量万一再和落点走岔，至少不会顺手把它删掉。）
                StoryBranchDataTableAssetPath
            });
        AddDeleteGroupByExpectedAssets(groups, context, UnrealSyncPathPolicy.ExcelTextsRoot, expectedExcelTextAssets, recursive: true);

        // ⚠️ 这里原来用的名字是 **DA_Portraits** —— 那是旧布局的叫法。
        // 新布局里立绘信息就是 DA_LustrationInfor 一个，预览那个叫
        // DA_LustrationPreviewInfor 且**不在这个目录**（它在 LustrationPreview_Image）。
        // 所以这个"期望集合"里只该有 DA_LustrationInfor；
        // 挂着个不存在的旧名字看着无害，其实是在掩盖"这里没跟上落点变化"这件事。
        // 2026-10-13 对的这一遍。
        var expectedLustrationRootAssets = new[] { "DA_LustrationInfor" };
        AddDeleteGroup(groups, context, $"{UnrealSyncPathPolicy.LustrationRoot}", expectedLustrationRootAssets);
        AddLustrationLayerDeleteGroups(groups, context, characters, atlasIndex);
        AddLustrationAtlasDeleteGroups(groups, context, atlasIndex);
        if (context.AssetLibrary.IsPortraitPreviewEnabled)
        {
            AddPortraitPreviewDeleteGroups(groups, context, characters, getPortraitPreviewPathsByLayerFileName);
        }

        return groups;
    }

    private static void AddProjectVoiceDeleteGroups(
        List<UnrealSyncDeleteGroup> groups,
        UnrealSyncContext context,
        IReadOnlyCollection<string> voicePaths)
    {
        var expectedAssetPaths = voicePaths
            .Where(File.Exists)
            .Select(path => BuildAssetObjectPath(GetProjectVoiceDestinationPath(context, path), path))
            .ToList();

        // ⚠️ **逐章清，不是把 Sound/Voice 整个递归清一遍。**
        //
        // 为什么：`Sound/Voice` 底下**同时住着工程自己的东西** ——
        // Voice_Class / Voice_Meta / 角色1 / 角色2。整目录递归会把它们一起清掉。
        // 2026-10-13 实测就是这么弄丢的（六个文件已从提交还原）。
        //
        // 而工具箱的东西都在**章节子目录**里（`Sound/Voice/WHK-M1/…`）——
        // 扫到那一层就正好：既能把几百条历史语音清干净（用户要的就是这个），
        // 又碰不到散在 Sound/Voice 根下的那几个。
        //
        // 顺带：章节改名/删除后留下的**旧章节目录**照样会被扫到（因为我们遍历的是
        // 磁盘上的子目录，不是"这次要导的章"），所以历史残留不会越积越多。
        var voiceFolderPath = AssetFolderPathToFilePath(context, UnrealSyncPathPolicy.VoiceFolder);
        if (!Directory.Exists(voiceFolderPath))
        {
            return;
        }

        foreach (var chapterFolderPath in Directory.EnumerateDirectories(voiceFolderPath))
        {
            var chapterFolder = BuildAssetFolderPathFromFolder(context, chapterFolderPath);
            if (string.IsNullOrWhiteSpace(chapterFolder))
            {
                continue;
            }

            var expectedInChapter = expectedAssetPaths
                .Where(path => path.StartsWith(chapterFolder + "/", StringComparison.OrdinalIgnoreCase))
                .ToList();
            AddDeleteGroupByExpectedAssets(groups, context, chapterFolder, expectedInChapter, recursive: true);
        }
    }

    private static string GetProjectVoiceRelativeFolder(string voiceRootPath, string voicePath)
    {
        if (string.IsNullOrWhiteSpace(voiceRootPath) || !File.Exists(voicePath))
        {
            return string.Empty;
        }

        var relativePath = Path.GetRelativePath(voiceRootPath, voicePath);
        if (relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
        {
            return string.Empty;
        }

        return Path.GetDirectoryName(relativePath) ?? string.Empty;
    }

    private static void AddLustrationLayerDeleteGroups(
        List<UnrealSyncDeleteGroup> groups,
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        LustrationAtlasIndex atlasIndex)
    {
        var expectedByDestination = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var character in characters)
        {
            AddExpectedLustrationLayerAssets(expectedByDestination, context, character, CharacterLayerKind.Cloth, atlasIndex);
            AddExpectedLustrationLayerAssets(expectedByDestination, context, character, CharacterLayerKind.Face, atlasIndex);
            AddExpectedLustrationLayerAssets(expectedByDestination, context, character, CharacterLayerKind.Adorn, atlasIndex);
        }

        var lustrationFolderPath = AssetFolderPathToFilePath(context, $"{UnrealSyncPathPolicy.LustrationRoot}");
        if (!Directory.Exists(lustrationFolderPath))
        {
            return;
        }

        var managedLayerFolders = new HashSet<string>(
            Enum.GetValues<CharacterLayerKind>()
                .Where(UnrealSyncPathPolicy.IsSyncableCharacterLayer)
                .Select(UnrealSyncPathPolicy.GetCharacterLayerFolderName),
            StringComparer.OrdinalIgnoreCase);
        var extrasByDestination = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var assetFilePath in Directory.EnumerateFiles(lustrationFolderPath, "*.uasset", SearchOption.AllDirectories))
        {
            var layerFolderPath = Path.GetDirectoryName(assetFilePath);
            if (string.IsNullOrWhiteSpace(layerFolderPath) || !managedLayerFolders.Contains(Path.GetFileName(layerFolderPath)))
            {
                continue;
            }

            var destination = BuildAssetFolderPathFromFolder(context, layerFolderPath);
            var assetName = Path.GetFileNameWithoutExtension(assetFilePath);
            if (expectedByDestination.TryGetValue(destination, out var expectedNames) && expectedNames.Contains(assetName))
            {
                continue;
            }

            var assetPath = BuildAssetObjectPathFromAssetFile(context, assetFilePath);
            if (assetPath is null)
            {
                continue;
            }

            if (!extrasByDestination.TryGetValue(destination, out var extras))
            {
                extras = [];
                extrasByDestination[destination] = extras;
            }

            extras.Add(assetPath);
        }

        foreach (var (destination, extras) in extrasByDestination)
        {
            groups.Add(new UnrealSyncDeleteGroup(
                destination,
                extras.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList()));
        }
    }

    private static void AddExpectedLustrationLayerAssets(
        Dictionary<string, HashSet<string>> expectedByDestination,
        UnrealSyncContext context,
        CharacterInfo character,
        CharacterLayerKind layerKind,
        LustrationAtlasIndex atlasIndex)
    {
        var destination = GetLustrationLayerDestinationPath(context, character, layerKind);
        if (!expectedByDestination.TryGetValue(destination, out var expectedNames))
        {
            expectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            expectedByDestination[destination] = expectedNames;
        }

        // 图集模式下成员图不在这一层了（它们在图集里），所以期望集合里不能出现它们 ——
        // 列进去的话，上一轮以单张贴图形式存在的那些会永远被当成"该在的还没在"，
        // 而实际上它们早该被删掉。
        foreach (var assetName in GetCharacterLayerImportPaths(character, layerKind)
                     .Where(path => !atlasIndex.IsAtlasSource(path))
                     .Select(GetExpectedImportedAssetName))
        {
            expectedNames.Add(assetName);
        }
    }

    /// <summary>
    /// 图集 / 精灵的删除组。
    ///
    /// <para><b>顺序有讲究</b>：先加 <c>Atlas/Frames</c>、再加 <c>Atlas</c>。
    /// 删除组是按加入顺序执行的，反过来的话先删图集贴图、精灵还挂着它，
    /// 中间会有一段时间精灵指向一张不存在的贴图（编译/预览都可能报错）。
    /// 精灵先删，引用先断，再删贴图。</para>
    ///
    /// <para><b>为什么按磁盘扫、不按索引遍历</b>：索引只知道"现在该有什么"，
    /// 不知道"以前留下过什么"。切回纯图片模式、删掉一个合集、角色被删除，
    /// 这三种情况都只剩磁盘上的目录能看出来。</para>
    /// </summary>
    private static void AddLustrationAtlasDeleteGroups(
        List<UnrealSyncDeleteGroup> groups,
        UnrealSyncContext context,
        LustrationAtlasIndex atlasIndex)
    {
        var lustrationFolderPath = AssetFolderPathToFilePath(context, UnrealSyncPathPolicy.LustrationRoot);
        if (!Directory.Exists(lustrationFolderPath))
        {
            return;
        }

        // 代号 → 期望的图集名 / 精灵名。纯图片模式下这两张表都是空的，
        // 于是下面扫到的每一份图集产物都会被清掉 —— 这正是切形态想要的。
        var expectedAtlasNamesByCode = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var expectedSpriteNamesByCode = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in atlasIndex.Groups)
        {
            if (!expectedAtlasNamesByCode.TryGetValue(group.CharacterCode, out var atlasNames))
            {
                atlasNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                expectedAtlasNamesByCode[group.CharacterCode] = atlasNames;
            }

            atlasNames.Add(group.AtlasName);

            if (!expectedSpriteNamesByCode.TryGetValue(group.CharacterCode, out var spriteNames))
            {
                spriteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                expectedSpriteNamesByCode[group.CharacterCode] = spriteNames;
            }

            foreach (var spriteName in group.SpriteNames.Values)
            {
                spriteNames.Add(spriteName);
            }
        }

        foreach (var atlasFolderPath in Directory.EnumerateDirectories(lustrationFolderPath, "Atlas", SearchOption.AllDirectories))
        {
            var characterCode = Directory.GetParent(atlasFolderPath)?.Name;
            if (string.IsNullOrWhiteSpace(characterCode))
            {
                continue;
            }

            // 先精灵、后图集：引用从叶子往上断。拿不到期望集合（这个角色已经不该有图集了）
            // 就传空集合 —— 空集合的含义就是"这一层全清掉"，正好是切换形态时想要的。
            AddDeleteGroup(
                groups,
                context,
                LustrationAtlasPaths.GetSpriteFolder(characterCode),
                expectedSpriteNamesByCode.GetValueOrDefault(characterCode, EmptyExpectedAssetNames));
            AddDeleteGroup(
                groups,
                context,
                LustrationAtlasPaths.GetAtlasFolder(characterCode),
                expectedAtlasNamesByCode.GetValueOrDefault(characterCode, EmptyExpectedAssetNames));
        }
    }

    private static void AddPortraitPreviewDeleteGroups(
        List<UnrealSyncDeleteGroup> groups,
        UnrealSyncContext context,
        IReadOnlyList<CharacterInfo> characters,
        Func<CharacterInfo, IReadOnlyDictionary<string, string>> getPortraitPreviewPathsByLayerFileName)
    {
        // ⚠️ 预览现在是**一个平铺目录**（LustrationPreview_Image 下直接放），
        // 不是按角色分子目录。所以这里必须**一次性**为整个目录建一个删除组，
        // 期望集合是「所有角色的预览 + 那个数据资产」。
        //
        // 原来写成"按角色各建一个"，而 destination 对所有角色是同一个 ——
        // 于是第一个角色的那一份就把别人的预览、以及数据资产
        // DA_LustrationPreviewInfor 全当成"多余的"删掉。
        // 2026-10-13 实测就是这么把它弄丢的（已从快照恢复）。
        // 先按**本体**收一遍：别名读到的预览就是本体那份（ResolvedAssetPath），
        // 再扫一遍只会把同样的名字重复加进 HashSet，顺带多跑一次 meta 清理。
        var assetScanCharacters = StoryCharacterAvailabilityService.ForAssetScan(characters);
        var previewAssetNames = assetScanCharacters
            .SelectMany(character => getPortraitPreviewPathsByLayerFileName(character).Values)
            .Select(GetExpectedImportedAssetName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 数据资产跟预览图放在同一个目录里，必须一起列进期望集合 ——
        // 不列进去，它就会被自己那个"清理多余素材"的步骤删掉。
        previewAssetNames.Add("DA_LustrationPreviewInfor");
        if (characters.Count > 0)
        {
            AddDeleteGroup(
                groups,
                context,
                GetPortraitPreviewDestinationPath(context, characters[0]),
                previewAssetNames);
        }

        var lustrationFolderPath = AssetFolderPathToFilePath(context, $"{UnrealSyncPathPolicy.LustrationRoot}");
        if (!Directory.Exists(lustrationFolderPath))
        {
            return;
        }

        // ⚠️ 活跃集合只该有**本体代号**：Unreal 里的角色目录是按 EffectiveAssetCode
        // 建的（别名指到本体），所以别名代号下面出现 Log_Preview 只可能是历史遗留目录，
        // 不能因为它“有代号”就保下来。孤儿别名同理 —— 它的目标已经不在了，目录也该清。
        var activeCharacterCodes = assetScanCharacters
            .Select(character => character.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var logPreviewFolderPath in Directory.EnumerateDirectories(lustrationFolderPath, "Log_Preview", SearchOption.AllDirectories))
        {
            var characterFolderName = Directory.GetParent(logPreviewFolderPath)?.Name;
            if (!string.IsNullOrWhiteSpace(characterFolderName) && activeCharacterCodes.Contains(characterFolderName))
            {
                continue;
            }

            var destination = BuildAssetFolderPathFromFolder(context, logPreviewFolderPath);
            var extras = Directory
                .EnumerateFiles(logPreviewFolderPath, "*.uasset", SearchOption.TopDirectoryOnly)
                .Select(path => BuildAssetObjectPathFromAssetFile(context, path))
                .Where(assetPath => assetPath is not null)
                .Cast<string>()
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (extras.Count > 0)
            {
                groups.Add(new UnrealSyncDeleteGroup(destination, extras));
            }
        }
    }

    private static void AddDeleteGroup(
        List<UnrealSyncDeleteGroup> groups,
        UnrealSyncContext context,
        string destination,
        IEnumerable<string> expectedAssetNames,
        bool recursive = false,
        IReadOnlySet<string>? restrictToObjectPaths = null)
    {
        var folderPath = AssetFolderPathToFilePath(context, destination);
        if (!Directory.Exists(folderPath))
        {
            return;
        }

        var expected = new HashSet<string>(expectedAssetNames.Where(name => !string.IsNullOrWhiteSpace(name)), StringComparer.OrdinalIgnoreCase);
        var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var extras = Directory
            .EnumerateFiles(folderPath, "*.uasset", searchOption)
            .Select(path => BuildAssetObjectPathFromAssetFile(context, path))
            .Where(assetPath => assetPath is not null)
            .Cast<string>()
            .Where(assetPath => !expected.Contains(GetAssetNameFromObjectPath(assetPath)))
            // ⚠️ restrictToObjectPaths：**只有在这个名单里的才删**。
            //
            // 给「和工程共用」的目录用（`Sound/Scene_Effect` 里同时住着工具箱的 Sc*/SE*
            // 和工程自己的 MetaScene / Scene_Class）。名单来自同步状态 ——
            // 记的是**上一次同步时工具箱确实写下去的那些**。
            //
            // 2026-10-13 实测：整目录清一次，那两个工程资产就被清掉了（已从提交还原）。
            // 判断"这个目录归谁"不能只看路径 —— 落点在 Sound/ 底下就意味着共用。
            .Where(assetPath => restrictToObjectPaths is null || restrictToObjectPaths.Contains(assetPath))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (extras.Count > 0)
        {
            groups.Add(new UnrealSyncDeleteGroup(destination, extras));
        }
    }

    private static void AddDeleteGroupByExpectedAssets(
        List<UnrealSyncDeleteGroup> groups,
        UnrealSyncContext context,
        string destination,
        IEnumerable<string> expectedAssetPaths,
        bool recursive = false)
    {
        var folderPath = AssetFolderPathToFilePath(context, destination);
        if (!Directory.Exists(folderPath))
        {
            return;
        }

        var expected = new HashSet<string>(expectedAssetPaths.Where(path => !string.IsNullOrWhiteSpace(path)), StringComparer.OrdinalIgnoreCase);
        var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var extras = Directory
            .EnumerateFiles(folderPath, "*.uasset", searchOption)
            .Select(path => BuildAssetObjectPathFromAssetFile(context, path))
            .Where(assetPath => assetPath is not null)
            .Cast<string>()
            .Where(assetPath => !expected.Contains(assetPath))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (extras.Count > 0)
        {
            groups.Add(new UnrealSyncDeleteGroup(destination, extras));
        }
    }

    private static bool SourceFileNeedsImport(
        UnrealSyncContext context,
        string destinationPath,
        string sourcePath,
        UnrealSyncState state,
        IReadOnlyDictionary<string, string> sourceHashes)
    {
        var objectPath = BuildAssetObjectPath(destinationPath, sourcePath);
        var legacyObjectPath = BuildLegacyAssetObjectPath(destinationPath, sourcePath);
        var assetFilePath = AssetObjectPathToFilePath(context, objectPath);
        var alternativeAssetFilePath = BuildImportedAssetFilePath(context, destinationPath, sourcePath);
        return SourceFileNeedsAnyAssetUpdate(objectPath, legacyObjectPath, state, sourceHashes, assetFilePath, alternativeAssetFilePath);
    }

    private static bool SourceFileNeedsAssetUpdate(
        UnrealSyncContext context,
        string sourcePath,
        string objectPath,
        UnrealSyncState state,
        IReadOnlyDictionary<string, string> sourceHashes)
    {
        return SourceFileNeedsAnyAssetUpdate(objectPath, null, state, sourceHashes, AssetObjectPathToFilePath(context, objectPath));
    }

    private static bool SourceFileNeedsAnyAssetUpdate(
        string objectPath,
        string? legacyObjectPath,
        UnrealSyncState state,
        IReadOnlyDictionary<string, string> sourceHashes,
        params string[] assetFilePaths)
    {
        var existingAssetPath = assetFilePaths.FirstOrDefault(File.Exists);
        if (existingAssetPath is null)
        {
            return true;
        }

        if (!sourceHashes.TryGetValue(objectPath, out var currentHash))
        {
            return true;
        }

        var hasPreviousHash = state.SourceHashes.TryGetValue(objectPath, out var previousHash);
        if (!hasPreviousHash && !string.IsNullOrWhiteSpace(legacyObjectPath))
        {
            hasPreviousHash = state.SourceHashes.TryGetValue(legacyObjectPath, out previousHash);
        }

        return !hasPreviousHash || !string.Equals(currentHash, previousHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 收一份"目录 → 最后写入时间"的快照：源素材的祖先目录 + 源分类根整棵目录树
    /// + 目标 Content 下各分类目录。
    ///
    /// <para>文件指纹发现不了"新增 / 删除了一个文件"，那种变化只会动**目录**的写入时间。
    /// 但只看"有源文件的那一层"也不够：新加一个 **空目录** 时父目录会变，新文件落进
    /// 一个本来为空的目录时只有那一层目录会变。所以这里既记祖先、也把已知源根整棵树收进来。
    /// 两份快照合起来，才能回答"这份算好的计划还能不能直接用"。</para>
    /// </summary>
    private static Dictionary<string, string> CollectDirectoryStamps(
        UnrealSyncContext context,
        IEnumerable<string> sourceFilePaths)
    {
        var stamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 源文件所在目录 → 一路往上到卷根。只记「有源文件的那一层」不够：
        // 新加一个目录（例如 Voice/新章节/中文/）时，它自己的 mtime 还不在快照里，
        // 有变化的只有父目录。
        foreach (var sourcePath in sourceFilePaths)
        {
            var directory = Path.GetDirectoryName(sourcePath);
            while (!string.IsNullOrWhiteSpace(directory))
            {
                // 同一个祖先会被上千个文件各走到一次，已经量过就别重复 stat。
                if (!stamps.ContainsKey(directory))
                {
                    stamps[directory] = DescribeDirectoryStamp(directory);
                }

                var parent = Path.GetDirectoryName(directory);
                if (string.IsNullOrWhiteSpace(parent) ||
                    string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                directory = parent;
            }
        }

        // 已知的素材源根：整棵目录树都进快照。这样连「空目录里新增文件」也能发现
        // —— 新增文件只改那一层目录的 mtime，它的父目录不会变。
        foreach (var root in GetPlanSourceDirectoryRoots(context).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            stamps[root] = DescribeDirectoryStamp(root);
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            {
                stamps[directory] = DescribeDirectoryStamp(directory);
            }
        }

        if (Directory.Exists(context.TargetContentFolderPath))
        {
            foreach (var directory in Directory.EnumerateDirectories(
                context.TargetContentFolderPath,
                "*",
                SearchOption.AllDirectories))
            {
                stamps[directory] = DescribeDirectoryStamp(directory);
            }
        }

        return stamps;
    }

    /// <summary>
    /// 会影响同步计划、但不属于「导入素材」的源根。
    ///
    /// <para>只覆盖会进计划的目录：素材分类、立绘（含图层与预览）、章节、项目语音。
    /// 「源文件」「函数」「项目图标」这些同步脚本不读，不把它们算进来，免得白清缓存。</para>
    /// </summary>
    private static IEnumerable<string> GetPlanSourceDirectoryRoots(UnrealSyncContext context)
    {
        var assetLibrary = context.AssetLibrary;
        yield return GetBackgroundFolderPath(assetLibrary);
        yield return GetPropImageFolderPath(assetLibrary);
        yield return GetMusicFolderPath(assetLibrary);
        yield return GetAmbientSoundFolderPath(assetLibrary);
        yield return GetSoundEffectFolderPath(assetLibrary);
        yield return GetVideoFolderPath(assetLibrary);
        yield return GetCharacterFolderPath(assetLibrary);
        yield return GetChaptersFolderPath(context.Project);
        yield return GetProjectVoiceFolderPath(context.Project);
    }

    private static string DescribeDirectoryStamp(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.GetLastWriteTimeUtc(directory).Ticks.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 计划还依赖一批**不是导入素材**的 JSON：角色名 / 颜色、章节的 story.document、
    /// 语音映射、语种列表。它们改了不会动任何素材文件，
    /// 也就不会出现在 ComputeSourceHashes 里；不把它们纳进指纹，复用的计划就会漏掉这些改动。
    /// </summary>
    private static void AddPlanMetadataFingerprints(
        UnrealSyncContext context,
        Dictionary<string, string> localFingerprints)
    {
        AddJsonTreeFingerprints(localFingerprints, GetChaptersFolderPath(context.Project));
        AddJsonTreeFingerprints(localFingerprints, GetCharacterFolderPath(context.AssetLibrary));

        var projectTools = Path.Combine(context.Project.Path, ToolsFolderName);
        AddFileFingerprint(localFingerprints, Path.Combine(projectTools, "story.voice-map.json"));
        AddFileFingerprint(localFingerprints, Path.Combine(projectTools, "voice.settings.json"));
        // ⚠️ 刻意**不**收 project.meta.json / asset-library.meta.json：同步台每次点检测 /
        // 同步都会重写一次 project.meta.json（哪怕内容没变，LastEditedAt 也会变），
        // 收进来会让复用永远不成立。它里面会影响计划的那几个字段（项目代号、小预览开关）
        // 由窗口的复用钥匙 BuildReusablePlanKey 从内存里的 Project / AssetLibrary 比对。
    }

    /// <summary>把一棵目录树里的 JSON 都记进指纹（角色 / 章节里的元数据文件）。</summary>
    private static void AddJsonTreeFingerprints(Dictionary<string, string> fingerprints, string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return;
        }

        foreach (var filePath in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            fingerprints[filePath] = DescribeSourceFingerprint(filePath);
        }
    }

    /// <summary>
    /// 记一个文件指纹。**文件不存在也记一笔空串** —— 计划建立时没有、之后才出现的文件
    /// 同样会让计划过期（例如第一次配置语种）。
    /// </summary>
    private static void AddFileFingerprint(Dictionary<string, string> fingerprints, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        fingerprints[filePath] = DescribeSourceFingerprint(filePath);
    }

    /// <summary>
    /// 上一次算好的计划现在还能不能直接用。
    ///
    /// <para><b>这是唯一决定"要不要重算"的判据，必须保守</b>：任何一个源文件 / 计划依赖的
    /// 元数据文件的长度或时间戳变了、任何一个相关目录的写入时间变了，就返回 false 走完整重算。
    /// 反向的代价（多算一次计划）是一两秒，正向错了的代价是"按过期的计划去删改资产"，
    /// 两者不对等 —— 所以这里只允许"确定没变"才复用。</para>
    /// </summary>
    public static bool IsPlanReusable(UnrealSyncChangePlan plan)
    {
        foreach (var (path, fingerprint) in plan.LocalFileFingerprints)
        {
            if (!string.Equals(DescribeSourceFingerprint(path), fingerprint, StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (var (directory, stamp) in plan.DirectoryStamps)
        {
            if (!string.Equals(DescribeDirectoryStamp(directory), stamp, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return plan.LocalFileFingerprints.Count > 0;
    }

    /// <summary>
    /// 剧情表**资产本身**被人动过没有。
    ///
    /// <para>CSV 改没改归 <see cref="SourceFileNeedsAssetUpdate"/> 管，这里只管另一头：
    /// 表可能在编辑器里点过「重新导入」、手工改过几行、或者被别的版本覆盖过 ——
    /// 那种时候 CSV 一个字都没变，只看源哈希会一直跳过，而表里的索引早就不是 CSV 那份了。</para>
    ///
    /// <para>没有指纹（老状态 / 新加的表）一律当成"被动过"：宁可多写一次，
    /// 也不要让一张对不上的表冒充已经同步过。</para>
    /// </summary>
    private static bool StoryTableAssetChanged(
        UnrealSyncContext context,
        string tableAsset,
        UnrealSyncState state)
    {
        var tableFilePath = AssetObjectPathToFilePath(context, tableAsset);
        if (!File.Exists(tableFilePath))
        {
            return true;
        }

        if (!state.StoryTableAssetHashes.TryGetValue(tableAsset, out var previousHash) ||
            string.IsNullOrWhiteSpace(previousHash))
        {
            return true;
        }

        return !string.Equals(ComputeFileHash(tableFilePath), previousHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 算"目标对象路径 → 源文件内容哈希"，顺带产出轻量指纹。
    ///
    /// <para><b>增量</b>：长度和最后写入时间都与上一轮相同，就直接沿用上一轮的哈希 ——
    /// 文件根本不用打开。这个素材库一次要过 1012 个文件 / 2.9 GB，全量 SHA256 实测
    /// 4 路并行 39 秒、8 路 24 秒，而一次「检测 + 同步」要跑两遍；UE 侧真正干活只要 3 秒。
    /// 加上指纹之后，常态同步在这一步只剩 1012 次 stat。</para>
    ///
    /// <para><b>什么时候不走缓存</b>：没有旧哈希、没有旧指纹、长度或时间戳变了、
    /// 或这是全量同步（<c>forceFullSync</c>）—— 都老老实实读文件重算。</para>
    /// </summary>
    private Dictionary<string, string> ComputeSourceHashes(
        IReadOnlyList<UnrealSyncImportGroup> importGroups,
        IReadOnlyList<UnrealStoryTableSyncEntry> storyTables,
        UnrealSyncState state,
        bool forceFullSync,
        out Dictionary<string, string> fingerprints,
        out Dictionary<string, string> localFingerprints)
    {
        // 先把"哪些源文件要算、算完记到哪个对象路径"列出来，再统一跑。
        // 顺序固定（导入组的顺序 + 剧情表顺序），最后按这个顺序回填字典 ——
        // 这样状态文件里的键顺序不会因为并行完成的先后而抖动。
        var work = new List<(string ObjectPath, string SourcePath)>();
        foreach (var group in importGroups)
        {
            foreach (var sourcePath in group.Files.Where(File.Exists))
            {
                work.Add((BuildAssetObjectPath(group.Destination, sourcePath), sourcePath));
            }
        }

        foreach (var table in storyTables.Where(table => File.Exists(table.CsvPath)))
        {
            work.Add((table.TableAsset, table.CsvPath));
        }

        fingerprints = new Dictionary<string, string>(work.Count, StringComparer.OrdinalIgnoreCase);
        localFingerprints = new Dictionary<string, string>(work.Count, StringComparer.OrdinalIgnoreCase);
        if (work.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var hashes = new Dictionary<string, string>(work.Count, StringComparer.OrdinalIgnoreCase);
        var pending = new List<(string ObjectPath, string SourcePath)>(work.Count);
        foreach (var item in work)
        {
            var fingerprint = DescribeSourceFingerprint(item.SourcePath);
            fingerprints[item.ObjectPath] = fingerprint;
            localFingerprints[item.SourcePath] = fingerprint;

            // 快速通道：指纹没变 = 文件没动过，内容哈希直接沿用。
            // forceFullSync 时整条通道关掉 ——「全部重新同步」的语义就是不信任何缓存。
            if (!forceFullSync &&
                fingerprint.Length > 0 &&
                state.SourceFingerprints.TryGetValue(item.ObjectPath, out var previousFingerprint) &&
                string.Equals(previousFingerprint, fingerprint, StringComparison.Ordinal) &&
                state.SourceHashes.TryGetValue(item.ObjectPath, out var previousHash) &&
                !string.IsNullOrWhiteSpace(previousHash))
            {
                hashes[item.ObjectPath] = previousHash;
                continue;
            }

            pending.Add(item);
        }

        if (pending.Count > 0)
        {
            // ⚠️ 有上限的并行，不是"有多少核开多少"：
            // 这一步一半的瓶颈在磁盘 I/O，线程开太多在机械盘 / 网络盘上只会互相抢；
            // SHA-256 本身又是纯 CPU。上限取 8：同一批文件实测 4 路 39 秒、
            // 8 路 24 秒（这块盘约 120 MB/s，8 路刚好吃满）；再加收益就没了。
            var computed = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(
                pending,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8) },
                item => computed[item.ObjectPath] = ComputeFileSha256Hex(item.SourcePath));

            // 按 work 的顺序回填：JSON 里字典的键顺序跟这里一致，
            // 状态文件不会因为并行完成次序不同而每次写出不同的排列。
            foreach (var item in pending)
            {
                if (computed.TryGetValue(item.ObjectPath, out var hash))
                {
                    hashes[item.ObjectPath] = hash;
                }
            }
        }

        return hashes;
    }

    /// <summary>
    /// 源文件的轻量指纹：<c>长度|最后写入时间(UTC ticks)</c>。
    ///
    /// <para>读不到（被占用 / 刚被删）就返回空串 —— 空串永远不命中缓存，等于强制重算。</para>
    /// </summary>
    private static string DescribeSourceFingerprint(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return string.Empty;
            }

            return string.Concat(
                info.Length.ToString(CultureInfo.InvariantCulture),
                "|",
                info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static string ComputeFileSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string BuildImportedAssetFilePath(UnrealSyncContext context, string destinationPath, string sourcePath)
    {
        var targetRoot = UnrealSyncPathPolicy.AssetMaterialRoot.Trim('/');
        var relativeDestination = destinationPath.Trim('/').StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase)
            ? destinationPath.Trim('/')[targetRoot.Length..].Trim('/')
            : destinationPath.Trim('/');
        var assetName = NormalizeImportedAssetName(Path.GetFileNameWithoutExtension(sourcePath));
        return Path.Combine(
            context.TargetContentFolderPath,
            relativeDestination.Replace('/', Path.DirectorySeparatorChar),
            assetName + ".uasset");
    }

    public static string UnrealObjectPathToContentFilePath(UnrealSyncContext context, string objectPath)
    {
        var packagePath = objectPath.Split('.')[0].Replace('\\', '/');
        var relativePath = packagePath.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)
            ? packagePath["/Game/".Length..]
            : packagePath.Trim('/');
        var contentRoot = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Content");
        return Path.Combine(contentRoot, relativePath.Replace('/', Path.DirectorySeparatorChar) + ".uasset");
    }

    private static string GetExpectedImportedAssetName(string sourcePath)
    {
        return NormalizeImportedAssetName(Path.GetFileNameWithoutExtension(sourcePath));
    }

    private static string GetAssetNameFromObjectPath(string objectPath)
    {
        var packagePath = objectPath.Split('.')[0].Trim('/');
        return packagePath.Split('/').Last();
    }

    /// <summary>
    /// 把名字里 Unreal 不接受的字符（以及空白）换成 <c>_</c>。**全项目唯一的一份规则**。
    ///
    /// 导入时用它生成资产名；语音页的「规整语音」也用它把源文件名洗干净 ——
    /// 两边必须同一套，否则会出现"文件名以为改好了、导入时又被改成别的"。
    /// </summary>
    public static string NormalizeImportedAssetName(string assetName)
    {
        var normalized = new string(assetName
            .Select(character => char.IsWhiteSpace(character) || InvalidUnrealObjectNameCharacters.Contains(character)
                ? '_'
                : character)
            .ToArray());
        return string.IsNullOrWhiteSpace(normalized) ? "Asset" : normalized;
    }

    private static string BuildLegacyAssetObjectPath(string destinationPath, string sourcePath)
    {
        var assetName = Path.GetFileNameWithoutExtension(sourcePath);
        return $"{destinationPath}/{assetName}.{assetName}";
    }

    // ReadProgressUpdate 已删除：进度文件现在由 UnrealSyncProcessRunner 的
    // UnrealProgressFileWatcher 统一读（它还按写入时间去重），这里那份是旧实现，
    // 没有任何调用点。

    private UnrealSyncExecutionReport? ReadExecutionReport(string resultPath)
    {
        try
        {
            return File.Exists(resultPath)
                ? JsonSerializer.Deserialize<UnrealSyncExecutionReport>(ReadSharedText(resultPath), _jsonOptions)
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadSharedText(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // KillUnrealSyncProcess 已删除：取消/超时时的杀进程树收口在
    // UnrealSyncProcessRunner.RunAsync 的 catch 里（那里连读取任务收尾也一起做了），
    // 这个旧助手没有任何调用点。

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
                if (sectionFile.Section > 1 && File.Exists(sectionFile.Path))
                {
                    File.Delete(sectionFile.Path);
                }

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

    private static string ReadLatestLogSnippet(UnrealSyncContext context)
    {
        try
        {
            var logsFolder = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Saved", "Logs");
            if (!Directory.Exists(logsFolder))
            {
                return string.Empty;
            }

            var latestLogPath = Directory
                .EnumerateFiles(logsFolder, "*.log", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (latestLogPath is null)
            {
                return string.Empty;
            }

            var lines = File
                .ReadLines(latestLogPath, Encoding.UTF8)
                .Where(line =>
                    line.Contains("GalExcleTools", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("LogCSVImportFactory", StringComparison.OrdinalIgnoreCase))
                .TakeLast(200)
                .ToList();
            return lines.Count == 0
                ? string.Empty
                : $"\n[Unreal 日志确认：{latestLogPath}]\n{string.Join('\n', lines)}";
        }
        catch
        {
            return string.Empty;
        }
    }

    // ToArrayLiteral / ToLinearColorLiteral 已删除：它们只服务上面那条
    // 已经不存在的立绘 CSV 路径；立绘现在走 DataAsset 的 Infor Map。
}
