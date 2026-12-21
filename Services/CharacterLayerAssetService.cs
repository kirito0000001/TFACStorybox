using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

internal sealed partial class CharacterLayerAssetService
{
    private static readonly Regex ClothNamePattern = BuildNamePattern(CharacterLayerKind.Cloth);
    private static readonly Regex FaceNamePattern = BuildNamePattern(CharacterLayerKind.Face);
    private static readonly Regex AdornNamePattern = BuildNamePattern(CharacterLayerKind.Adorn);
    private static readonly Regex VfxNamePattern = BuildNamePattern(CharacterLayerKind.Vfx);
    private static readonly Regex ClothKindPattern = new(@"^(?:.+_)?DN\d+", RegexOptions.IgnoreCase);
    private static readonly Regex FaceKindPattern = new(@"^FC\d+", RegexOptions.IgnoreCase);
    private static readonly Regex AdornKindPattern = new(@"^AD\d+", RegexOptions.IgnoreCase);
    private static readonly Regex VfxKindPattern = new(@"^VFX\d+", RegexOptions.IgnoreCase);
    private static readonly Regex ClothPreviewKeyPattern = new(@"(?:^|_)DN(?<index>\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex FacePreviewKeyPattern = new(@"^FC(?<index>\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex AdornPreviewKeyPattern = new(@"^AD(?<index>\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex ScopePattern = new(@"^DN(?<start>\d+)(?:-(?<end>\d+))?$", RegexOptions.IgnoreCase);
    private static readonly Regex ScopeTextPattern = new(@"^(ALL|DN\d+(?:-\d+)?)$", RegexOptions.IgnoreCase);

    private readonly JsonSerializerOptions _jsonOptions;
    private readonly CharacterAssetMapService _assetMapService = new();
    private string? _portraitPreviewMetaPath;
    private DateTime _portraitPreviewMetaWriteTimeUtc;
    private CharacterPortraitPreviewMeta? _portraitPreviewMetaCache;
    private readonly ConcurrentDictionary<string, PortraitPreviewMissingCacheEntry> _portraitPreviewMissingCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly record struct PortraitPreviewCacheStamp(
        DateTime PreviewMetaWriteTimeUtc,
        DateTime PreviewFolderWriteTimeUtc,
        DateTime ClothFolderWriteTimeUtc,
        DateTime FaceFolderWriteTimeUtc,
        DateTime AdornFolderWriteTimeUtc);

    private sealed record PortraitPreviewMissingCacheEntry(
        PortraitPreviewCacheStamp Stamp,
        List<string> MissingLayerNames);

    public CharacterLayerAssetService()
        : this(new JsonSerializerOptions { WriteIndented = true })
    {
    }

    public CharacterLayerAssetService(JsonSerializerOptions jsonOptions)
    {
        _jsonOptions = jsonOptions;
    }

    public List<CharacterLayerEntry> CreateImportEntries(
        string folderPath,
        CharacterLayerKind layerKind,
        IEnumerable<string> sourcePaths,
        string defaultScope,
        out int importedCount)
    {
        var validSourcePaths = sourcePaths
            .Where(IsValidImagePath)
            .ToList();

        importedCount = validSourcePaths.Count;
        if (validSourcePaths.Count == 0)
        {
            return [];
        }

        Directory.CreateDirectory(folderPath);
        var existingOrderedPaths = GetImagePaths(folderPath);
        var importedEntries = new List<CharacterLayerEntry>();

        foreach (var sourcePath in validSourcePaths)
        {
            var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
            var tempPath = Path.Combine(folderPath, $"__{GetPrefix(layerKind).ToLowerInvariant()}_import_{Guid.NewGuid():N}{extension}");
            File.Copy(sourcePath, tempPath, overwrite: true);
            importedEntries.Add(new CharacterLayerEntry(
                tempPath,
                TextUtility.SanitizeRemark(Path.GetFileNameWithoutExtension(sourcePath)),
                defaultScope));
        }

        return existingOrderedPaths
            .Select(path => ParseFileName(path, layerKind, defaultScope))
            .Concat(importedEntries)
            .ToList();
    }

    public void NormalizeFiles(
        string folderPath,
        CharacterLayerKind layerKind,
        string defaultScope,
        string? characterCode = null,
        IReadOnlyList<string>? orderedPaths = null)
    {
        Directory.CreateDirectory(folderPath);
        var sourcePaths = orderedPaths is null
            ? GetLayerPaths(folderPath, layerKind)
            : orderedPaths.ToList();

        if (sourcePaths.Count == 0)
        {
            return;
        }

        var entries = sourcePaths
            .Select(path => ParseFileName(path, layerKind, defaultScope))
            .ToList();
        RenameEntriesAndPreviewMeta(entries, layerKind, characterCode);
    }

    public void RenameEntriesAndPreviewMeta(
        IReadOnlyList<CharacterLayerEntry> entries,
        CharacterLayerKind layerKind,
        string? characterCode = null)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var folderPath = Path.GetDirectoryName(entries[0].Path)!;
        var renameMap = BuildRenameMap(entries, layerKind, characterCode);

        RenameEntries(entries, layerKind, characterCode);
        if (layerKind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn)
        {
            RemapPortraitPreviewMeta(folderPath, layerKind, renameMap);
        }
    }

    public void RenameEntries(
        IReadOnlyList<CharacterLayerEntry> entries,
        CharacterLayerKind layerKind,
        string? characterCode = null)
    {
        var renames = BuildRenames(entries, layerKind, characterCode);
        var tempRenames = new List<(string TempPath, string TargetPath)>();
        foreach (var rename in renames)
        {
            if (FileSystemUtility.PathsExactlyEqual(rename.Entry.Path, rename.TargetPath))
            {
                continue;
            }

            var tempPath = Path.Combine(Path.GetDirectoryName(rename.Entry.Path)!, $"__character_layer_rename_{Guid.NewGuid():N}{Path.GetExtension(rename.Entry.Path)}");
            File.Move(rename.Entry.Path, tempPath);
            tempRenames.Add((tempPath, rename.TargetPath));
        }

        foreach (var (tempPath, targetPath) in tempRenames)
        {
            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }

            File.Move(tempPath, targetPath);
        }
    }

    public List<CharacterLayerEntry> CreateRemarkEntries(
        string folderPath,
        string targetPath,
        CharacterLayerKind layerKind,
        string defaultScope,
        string remark)
    {
        var safeRemark = TextUtility.SanitizeRemark(remark);
        return GetImagePaths(folderPath)
            .Select(path =>
            {
                var entry = ParseFileName(path, layerKind, defaultScope);
                return FileSystemUtility.PathsExactlyEqual(path, targetPath)
                    ? entry with { Remark = safeRemark }
                    : entry;
            })
            .ToList();
    }

    public List<CharacterLayerEntry> DeleteFileAndCreateRemainingEntries(
        string filePath,
        string folderPath,
        CharacterLayerKind layerKind,
        string defaultScope)
    {
        if (File.Exists(filePath))
        {
            RecycleBinUtility.DeleteFile(filePath);
        }

        return GetImagePaths(folderPath)
            .Select(path => ParseFileName(path, layerKind, defaultScope))
            .ToList();
    }

    public int FindEntryIndex(IReadOnlyList<CharacterLayerEntry> entries, string targetPath)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            if (FileSystemUtility.PathsExactlyEqual(entries[i].Path, targetPath))
            {
                return i;
            }
        }

        return -1;
    }

    public IReadOnlyDictionary<string, string> BuildRenameMap(
        IReadOnlyList<CharacterLayerEntry> entries,
        CharacterLayerKind layerKind,
        string? characterCode = null)
    {
        return entries
            .Select((entry, index) => new
            {
                OldFileName = Path.GetFileName(entry.Path),
                NewFileName = Path.GetFileName(GetTargetPath(entries, index, layerKind, characterCode))
            })
            .Where(item => !string.Equals(item.OldFileName, item.NewFileName, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(item => item.OldFileName, item => item.NewFileName, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsCompatibleWithCloth(
        CharacterInfo character,
        string? clothPath,
        string? layerPath)
    {
        if (string.IsNullOrWhiteSpace(layerPath) || !File.Exists(layerPath))
        {
            return false;
        }

        var layerKind = GetKindFromPath(layerPath);
        if (layerKind is null or CharacterLayerKind.Cloth or CharacterLayerKind.Vfx)
        {
            return true;
        }

        return _assetMapService.IsCompatible(character, clothPath, layerPath, layerKind.Value);
    }

    // ---------------- 配置 / 范围适配 ----------------

    public void EnsureAssetMap(CharacterInfo character) =>
        _assetMapService.EnsureAssets(character);

    public IReadOnlyList<CharacterAssetRecord> GetClothAssets(CharacterInfo character) =>
        _assetMapService.GetAssets(character, CharacterLayerKind.Cloth);

    public IReadOnlyList<CharacterAssetRecord> GetPartAssets(
        CharacterInfo character,
        CharacterLayerKind layerKind) =>
        _assetMapService.GetAssets(character, layerKind);

    public CharacterPartRange GetPartRange(
        CharacterInfo character,
        string partPath,
        CharacterLayerKind layerKind) =>
        _assetMapService.GetPartRange(character, partPath, layerKind);

    public void SetPartRange(
        CharacterInfo character,
        string partPath,
        CharacterLayerKind layerKind,
        bool appliesToAllOutfits,
        IEnumerable<string> outfitIds) =>
        _assetMapService.SetPartRange(
            character,
            partPath,
            layerKind,
            appliesToAllOutfits,
            outfitIds);

    public void RenameAsset(
        CharacterInfo character,
        CharacterLayerKind layerKind,
        string oldPath,
        string newPath) =>
        _assetMapService.RenameAsset(character, layerKind, oldPath, newPath);

    public void RenameAssets(
        CharacterInfo character,
        CharacterLayerKind layerKind,
        IReadOnlyDictionary<string, string> fileNameRenames) =>
        _assetMapService.RenameAssets(character, layerKind, fileNameRenames);

    public void DeleteAsset(
        CharacterInfo character,
        CharacterLayerKind layerKind,
        string path) =>
        _assetMapService.DeleteAsset(character, layerKind, path);

    public void SyncAssetOrder(
        CharacterInfo character,
        CharacterLayerKind layerKind) =>
        _assetMapService.SyncOrder(character, layerKind);

    public static List<string> GetImagePaths(string folderPath)
    {
        if (!Directory.Exists(folderPath))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(folderPath)
            .Where(ImageSetService.IsSupportedExtension)
            .Where(path => !IsInternalTemporaryFile(path))
            .OrderBy(Path.GetFileName)
            .ToList();
    }

    /// <summary>
    /// 清理图层目录里的内部临时文件（规整输出、改名中转、导入临时文件）。
    /// 只处理带内部前缀的文件；正在被占用的文件删不掉就留到下次。
    /// </summary>
    public static void CleanupTemporaryFiles(string folderPath)
    {
        if (!Directory.Exists(folderPath))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(folderPath))
        {
            if (!IsInternalTemporaryFile(path))
            {
                continue;
            }

            try
            {
                File.Delete(path);
            }
            catch
            {
                // 文件还被 Photoshop 或改名流程占着，下次浏览再清。
            }
        }
    }

    private static bool IsInternalTemporaryFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.Contains(".ps-normalize-", StringComparison.OrdinalIgnoreCase) ||
            name.Contains(".portrait-normalize-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__character_layer_rename_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__dn_import_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__fc_import_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__ad_import_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__vfx_import_", StringComparison.OrdinalIgnoreCase);
    }

    private List<CharacterLayerRename> BuildRenames(
        IReadOnlyList<CharacterLayerEntry> entries,
        CharacterLayerKind layerKind,
        string? characterCode = null)
    {
        var renames = new List<CharacterLayerRename>();
        for (var i = 0; i < entries.Count; i++)
        {
            renames.Add(new CharacterLayerRename(entries[i], GetTargetPath(entries, i, layerKind, characterCode)));
        }

        return renames;
    }
}
