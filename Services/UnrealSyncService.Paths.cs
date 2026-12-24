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
        var packagePath = UnrealSyncPathPolicy.GetPackagePath(objectPath).Trim('/');
        var targetRoot = UnrealSyncPathPolicy.AssetMaterialRoot.Trim('/');
        if (packagePath.StartsWith(targetRoot + "/", StringComparison.OrdinalIgnoreCase))
        {
            var relativePath = packagePath[(targetRoot.Length + 1)..].Trim('/');
            return Path.Combine(
                context.TargetContentFolderPath,
                relativePath.Replace('/', Path.DirectorySeparatorChar) + ".uasset");
        }

        return UnrealObjectPathToContentFilePath(context, objectPath);
    }

    private static string AssetFolderPathToFilePath(UnrealSyncContext context, string folderPath)
    {
        var packagePath = folderPath.Replace('\\', '/').Trim('/');
        var targetRoot = UnrealSyncPathPolicy.AssetMaterialRoot.Trim('/');
        if (packagePath.Equals(targetRoot, StringComparison.OrdinalIgnoreCase))
        {
            return context.TargetContentFolderPath;
        }

        if (packagePath.StartsWith(targetRoot + "/", StringComparison.OrdinalIgnoreCase))
        {
            var materialRelativePath = packagePath[(targetRoot.Length + 1)..].Trim('/');
            return Path.Combine(
                context.TargetContentFolderPath,
                materialRelativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        var relativePath = packagePath.StartsWith("Game/", StringComparison.OrdinalIgnoreCase)
            ? packagePath["Game/".Length..]
            : packagePath;
        var contentRoot = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Content");
        return Path.Combine(contentRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static string? BuildAssetObjectPathFromAssetFile(UnrealSyncContext context, string assetFilePath)
    {
        var contentRoot = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Content");
        var relativePath = Path.GetRelativePath(contentRoot, assetFilePath);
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
        return $"{UnrealSyncPathPolicy.GameRoot}/{packagePath}.{assetName}";
    }

    private static string BuildAssetFolderPathFromFolder(UnrealSyncContext context, string folderPath)
    {
        var contentRoot = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Content");
        var relativePath = Path.GetRelativePath(contentRoot, folderPath);
        if (relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
        {
            return UnrealSyncPathPolicy.AssetMaterialRoot;
        }

        return $"{UnrealSyncPathPolicy.GameRoot}/{relativePath.Replace(Path.DirectorySeparatorChar, '/')}";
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

    public static string UnrealObjectPathToContentFilePath(UnrealSyncContext context, string objectPath)
    {
        var packagePath = UnrealSyncPathPolicy.GetPackagePath(objectPath);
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
        var packagePath = UnrealSyncPathPolicy.GetPackagePath(objectPath).Trim('/');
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
}
