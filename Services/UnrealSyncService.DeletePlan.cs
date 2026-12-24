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
        IReadOnlyCollection<string> movieAudioPaths,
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

        // /Game/Movies 和工程共用：只删工具箱状态里记过的旧视频资产。
        var videoSet = imageSets.FirstOrDefault(set =>
            string.Equals(set.DestinationFolder, UnrealSyncPathPolicy.MoviesFolder, StringComparison.OrdinalIgnoreCase));
        if (videoSet is not null)
        {
            AddDeleteGroup(
                groups,
                context,
                UnrealSyncPathPolicy.MoviesFolder,
                videoSet.FilePaths.Select(GetExpectedImportedAssetName),
                restrictToObjectPaths: managedObjectPaths);
        }

        // 视频音轨目录由工具箱独占，按期望集合清理。
        AddDeleteGroup(
            groups,
            context,
            UnrealSyncPathPolicy.MovieAudioFolder,
            movieAudioPaths.Select(GetExpectedImportedAssetName));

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

        AddProjectVoiceDeleteGroups(groups, context, voicePaths, syncState);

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
        IReadOnlyCollection<string> voicePaths,
        UnrealSyncState syncState)
    {
        var expectedAssetPaths = voicePaths
            .Where(File.Exists)
            .Select(path => BuildAssetObjectPath(GetProjectVoiceDestinationPath(context, path), path))
            .ToList();

        // Sound/Voice 下还住着工程自己的目录（例如 Voice_Class / Voice_Meta / 角色1）。
        // 只扫「本轮有期望语音」或「同步状态记录过工具箱写过语音」的章节目录，
        // 其余子目录一律不碰。旧章节目录仍会被状态里的旧键带出来，不会越积越多。
        var voiceRoot = UnrealSyncPathPolicy.VoiceFolder.TrimEnd('/');
        var managedChapterFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assetPath in expectedAssetPaths.Concat(syncState.SourceHashes.Keys))
        {
            var packagePath = UnrealSyncPathPolicy.GetPackagePath(assetPath);
            if (!packagePath.StartsWith(voiceRoot + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relativePath = packagePath[(voiceRoot.Length + 1)..];
            var separatorIndex = relativePath.IndexOf('/');
            if (separatorIndex > 0)
            {
                managedChapterFolders.Add(relativePath[..separatorIndex]);
            }
        }

        var voiceFolderPath = AssetFolderPathToFilePath(context, UnrealSyncPathPolicy.VoiceFolder);
        if (!Directory.Exists(voiceFolderPath))
        {
            return;
        }

        foreach (var chapterFolderPath in Directory.EnumerateDirectories(voiceFolderPath))
        {
            if (!managedChapterFolders.Contains(Path.GetFileName(chapterFolderPath)))
            {
                continue;
            }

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
}
