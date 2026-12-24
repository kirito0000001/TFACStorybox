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
            ThrowOnDuplicateImportedAssetNames(destination, files);
            groups.Add(new UnrealSyncImportGroup(destination, files.OrderBy(Path.GetFileName).ToList(), soundClassPath));
            return;
        }

        var merged = existing.Files
            .Concat(files)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        ThrowOnDuplicateImportedAssetNames(destination, merged);
        groups[groups.IndexOf(existing)] = existing with { Files = merged };
    }

    /// <summary>
    /// 同一目标目录下，归一化后同名的两个源文件会落到同一个对象路径：
    /// 哈希互相覆盖、变量数组出现重复项，最终资产内容由导入顺序决定。
    /// 这不是能靠重试自愈的情况，直接阻断并让用户改名。
    /// </summary>
    private static void ThrowOnDuplicateImportedAssetNames(string destination, IReadOnlyCollection<string> files)
    {
        var collisions = files
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .GroupBy(GetExpectedImportedAssetName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1);
        foreach (var collision in collisions)
        {
            var sourceNames = collision
                .Select(Path.GetFileName)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
            throw new UnrealSyncBlockedException(
                $"目标目录 {destination} 下有两个源文件会生成同名的 Unreal 资产「{collision.Key}」："
                + $"{string.Join("、", sourceNames)}。请先改名其中一个再同步。");
        }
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
}
