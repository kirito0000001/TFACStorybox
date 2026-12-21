using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

internal sealed class CharacterLayerAssetService
{
    private static readonly Regex ClothNamePattern = BuildNamePattern(CharacterLayerKind.Cloth);
    private static readonly Regex FaceNamePattern = BuildNamePattern(CharacterLayerKind.Face);
    private static readonly Regex AdornNamePattern = BuildNamePattern(CharacterLayerKind.Adorn);
    private static readonly Regex VfxNamePattern = BuildNamePattern(CharacterLayerKind.Vfx);
    private static readonly Regex ClothIndexPattern = BuildIndexPattern(CharacterLayerKind.Cloth);
    private static readonly Regex FaceIndexPattern = BuildIndexPattern(CharacterLayerKind.Face);
    private static readonly Regex AdornIndexPattern = BuildIndexPattern(CharacterLayerKind.Adorn);
    private static readonly Regex VfxIndexPattern = BuildIndexPattern(CharacterLayerKind.Vfx);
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
        RenameEntriesAndScopeMeta(entries, layerKind, characterCode);
    }

    public void RenameEntriesAndScopeMeta(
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

    public CharacterLayerScopeMeta ReadScopeMeta(string folderPath, CharacterLayerKind layerKind)
    {
        var metaPath = GetScopeMetaPath(folderPath, layerKind);
        if (string.IsNullOrWhiteSpace(metaPath) || !File.Exists(metaPath))
        {
            return new CharacterLayerScopeMeta();
        }

        try
        {
            return JsonSerializer.Deserialize<CharacterLayerScopeMeta>(File.ReadAllText(metaPath)) ?? new CharacterLayerScopeMeta();
        }
        catch
        {
            return new CharacterLayerScopeMeta();
        }
    }

    public void WriteScopeMeta(string folderPath, CharacterLayerKind layerKind, CharacterLayerScopeMeta meta)
    {
        var metaPath = GetScopeMetaPath(folderPath, layerKind);
        if (string.IsNullOrWhiteSpace(metaPath))
        {
            return;
        }

        Directory.CreateDirectory(folderPath);
        File.WriteAllText(metaPath, JsonSerializer.Serialize(meta, _jsonOptions));
    }

    public void SaveScopeEntry(
        string folderPath,
        CharacterLayerKind layerKind,
        string fileName,
        CharacterLayerScopeEntry entry)
    {
        var meta = ReadScopeMeta(folderPath, layerKind);
        meta.Entries[fileName] = entry;
        WriteScopeMeta(folderPath, layerKind, meta);
    }

    public void RemoveScopeEntry(string folderPath, CharacterLayerKind layerKind, string fileName)
    {
        var meta = ReadScopeMeta(folderPath, layerKind);
        if (meta.Entries.Remove(fileName))
        {
            WriteScopeMeta(folderPath, layerKind, meta);
        }
    }

    /// <summary>
    /// 服装替换/删除后把表情与装饰的可用范围里的旧哈希迁到新哈希。
    ///
    /// 范围是按**服装内容哈希**记的（这样重命名、重排都不会失效），所以替换服装文件
    /// 必须同步改哈希；不迁的话，所有「只适用于这套衣服」的表情和装饰会集体失效。
    /// <paramref name="newHash"/> 为空表示这一套服装被删了，只移除旧哈希。
    /// 返回本次改动的条目数。
    /// </summary>
    public int MigrateCostumeHash(CharacterInfo character, string oldHash, string? newHash)
    {
        if (string.IsNullOrWhiteSpace(oldHash))
        {
            return 0;
        }

        var changedCount = 0;
        foreach (var layerKind in new[] { CharacterLayerKind.Face, CharacterLayerKind.Adorn })
        {
            var folderPath = GetCharacterFolderPath(character, layerKind);
            var meta = ReadScopeMeta(folderPath, layerKind);
            var changed = false;
            foreach (var entry in meta.Entries.Values)
            {
                var removed = entry.CostumeHashes.RemoveAll(
                    hash => string.Equals(hash, oldHash, StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(newHash) &&
                    !entry.CostumeHashes.Contains(newHash, StringComparer.OrdinalIgnoreCase))
                {
                    entry.CostumeHashes.Add(newHash);
                }

                changed = true;
                changedCount++;
            }

            if (changed)
            {
                WriteScopeMeta(folderPath, layerKind, meta);
            }
        }

        return changedCount;
    }

    public void RemapScopeMeta(
        string folderPath,
        CharacterLayerKind layerKind,
        IReadOnlyDictionary<string, string> renameMap)
    {
        if (renameMap.Count == 0)
        {
            return;
        }

        var meta = ReadScopeMeta(folderPath, layerKind);
        if (meta.Entries.Count == 0)
        {
            return;
        }

        var updatedEntries = new Dictionary<string, CharacterLayerScopeEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fileName, entry) in meta.Entries)
        {
            var targetFileName = renameMap.TryGetValue(fileName, out var renamedFileName)
                ? renamedFileName
                : fileName;
            updatedEntries[targetFileName] = entry;
        }

        meta.Entries = updatedEntries;
        WriteScopeMeta(folderPath, layerKind, meta);
    }

    public CharacterPortraitPreviewMeta ReadPortraitPreviewMeta(CharacterInfo character)
    {
        var metaPath = WorkspacePathUtility.GetCharacterPortraitPreviewMetaPath(character);
        if (!File.Exists(metaPath))
        {
            return new CharacterPortraitPreviewMeta();
        }

        try
        {
            return JsonSerializer.Deserialize<CharacterPortraitPreviewMeta>(File.ReadAllText(metaPath)) ?? new CharacterPortraitPreviewMeta();
        }
        catch
        {
            return new CharacterPortraitPreviewMeta();
        }
    }

    private CharacterPortraitPreviewMeta ReadPortraitPreviewMetaCached(CharacterInfo character)
    {
        var metaPath = WorkspacePathUtility.GetCharacterPortraitPreviewMetaPath(character);
        if (!File.Exists(metaPath))
        {
            _portraitPreviewMetaPath = metaPath;
            _portraitPreviewMetaWriteTimeUtc = DateTime.MinValue;
            _portraitPreviewMetaCache = null;
            return new CharacterPortraitPreviewMeta();
        }

        var writeTimeUtc = File.GetLastWriteTimeUtc(metaPath);
        if (_portraitPreviewMetaCache is { } cached &&
            string.Equals(_portraitPreviewMetaPath, metaPath, StringComparison.OrdinalIgnoreCase) &&
            _portraitPreviewMetaWriteTimeUtc == writeTimeUtc)
        {
            return cached;
        }

        var meta = ReadPortraitPreviewMeta(character);
        _portraitPreviewMetaPath = metaPath;
        _portraitPreviewMetaWriteTimeUtc = writeTimeUtc;
        _portraitPreviewMetaCache = meta;
        return meta;
    }

    public void WritePortraitPreviewMeta(CharacterInfo character, CharacterPortraitPreviewMeta meta)
    {
        var folderPath = WorkspacePathUtility.GetCharacterPortraitPreviewFolderPath(character);
        Directory.CreateDirectory(folderPath);
        File.WriteAllText(WorkspacePathUtility.GetCharacterPortraitPreviewMetaPath(character), JsonSerializer.Serialize(meta, _jsonOptions));
        _portraitPreviewMetaPath = null;
        _portraitPreviewMetaWriteTimeUtc = DateTime.MinValue;
        _portraitPreviewMetaCache = null;
    }

    public string? ResolvePortraitPreviewPath(CharacterInfo character, string layerFileName)
    {
        var meta = ReadPortraitPreviewMetaCached(character);
        return ResolvePortraitPreviewPath(character, meta, layerFileName);
    }

    public void SetPortraitPreview(CharacterInfo character, string layerFileName, string sourcePath)
    {
        if (!IsValidImagePath(sourcePath))
        {
            throw new IOException($"Unsupported preview image: {Path.GetFileName(sourcePath)}");
        }

        var previewFolderPath = WorkspacePathUtility.GetCharacterPortraitPreviewFolderPath(character);
        Directory.CreateDirectory(previewFolderPath);
        var layerKey = GetPortraitPreviewLayerKey(layerFileName);
        if (layerKey is null)
        {
            throw new IOException($"Unsupported preview layer: {layerFileName}");
        }

        var previewFileName = BuildPortraitPreviewFileName(character, layerKey, sourcePath);
        var previewPath = Path.Combine(previewFolderPath, previewFileName);
        if (!FileSystemUtility.PathsExactlyEqual(sourcePath, previewPath))
        {
            File.Copy(sourcePath, previewPath, overwrite: true);
        }

        var meta = ReadPortraitPreviewMeta(character);
        var oldPreviewFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in GetPortraitPreviewMatchingKeys(meta, layerKey, layerFileName))
        {
            if (meta.Entries.TryGetValue(key, out var existingEntry) &&
                !string.IsNullOrWhiteSpace(existingEntry.PreviewFileName) &&
                !string.Equals(existingEntry.PreviewFileName, previewFileName, StringComparison.OrdinalIgnoreCase))
            {
                oldPreviewFileNames.Add(existingEntry.PreviewFileName);
            }

            meta.Entries.Remove(key);
        }

        meta.Entries[layerKey] = new CharacterPortraitPreviewEntry { PreviewFileName = previewFileName };
        foreach (var oldPreviewFileName in oldPreviewFileNames)
        {
            DeletePortraitPreviewFileIfUnreferenced(previewFolderPath, meta, oldPreviewFileName);
        }

        WritePortraitPreviewMeta(character, meta);
    }

    public void RemovePortraitPreview(CharacterInfo character, string layerFileName)
    {
        var previewFolderPath = WorkspacePathUtility.GetCharacterPortraitPreviewFolderPath(character);
        var meta = ReadPortraitPreviewMeta(character);
        var layerKey = GetPortraitPreviewLayerKey(layerFileName);
        var previewFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removed = false;
        foreach (var key in GetPortraitPreviewMatchingKeys(meta, layerKey, layerFileName))
        {
            if (meta.Entries.TryGetValue(key, out var entry) && !string.IsNullOrWhiteSpace(entry.PreviewFileName))
            {
                previewFileNames.Add(entry.PreviewFileName);
            }

            removed |= meta.Entries.Remove(key);
        }

        if (!removed)
        {
            return;
        }

        foreach (var previewFileName in previewFileNames)
        {
            DeletePortraitPreviewFileIfUnreferenced(previewFolderPath, meta, previewFileName);
        }

        WritePortraitPreviewMeta(character, meta);
    }

    public List<string> GetMissingPortraitPreviewLayerNames(CharacterInfo character)
    {
        var result = new List<string>();
        var meta = ReadPortraitPreviewMetaCached(character);
        foreach (var layerKind in new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn })
        {
            foreach (var layerPath in GetLayerPaths(character, layerKind))
            {
                var fileName = Path.GetFileName(layerPath);
                if (ResolvePortraitPreviewPath(character, meta, fileName) is null)
                {
                    result.Add(fileName);
                }
            }
        }

        return result;
    }

    public IReadOnlyDictionary<string, string> GetPortraitPreviewPathsByLayerFileName(CharacterInfo character)
    {
        var meta = ReadPortraitPreviewMetaCached(character);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layerKind in new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn })
        {
            foreach (var layerPath in GetLayerPaths(character, layerKind))
            {
                var fileName = Path.GetFileName(layerPath);
                var previewPath = ResolvePortraitPreviewPath(character, meta, fileName);
                if (previewPath is not null)
                {
                    result[fileName] = previewPath;
                }
            }
        }

        return result;
    }

    public void CleanupPortraitPreviewMeta(CharacterInfo character)
    {
        var previewFolderPath = WorkspacePathUtility.GetCharacterPortraitPreviewFolderPath(character);
        Directory.CreateDirectory(previewFolderPath);
        var validLayersByKey = new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn }
            .SelectMany(layerKind => GetLayerPaths(character, layerKind))
            .Select(Path.GetFileName)
            .Where(fileName => !string.IsNullOrWhiteSpace(fileName))
            .Cast<string>()
            .Select(fileName => new { FileName = fileName, Key = GetPortraitPreviewLayerKey(fileName) })
            .Where(item => item.Key is not null)
            .GroupBy(item => item.Key!, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToDictionary(item => item.Key!, item => item.FileName, StringComparer.OrdinalIgnoreCase);
        var meta = ReadPortraitPreviewMeta(character);
        var cleanedEntries = new Dictionary<string, CharacterPortraitPreviewEntry>(StringComparer.OrdinalIgnoreCase);
        var referencedPreviewFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (layerKey, layerFileName) in validLayersByKey)
        {
            if (!TryGetPortraitPreviewEntry(meta, layerKey, layerFileName, out var entry) ||
                string.IsNullOrWhiteSpace(entry.PreviewFileName))
            {
                continue;
            }

            var previewPath = Path.Combine(previewFolderPath, entry.PreviewFileName);
            if (!File.Exists(previewPath))
            {
                continue;
            }

            cleanedEntries[layerKey] = entry;
            referencedPreviewFiles.Add(entry.PreviewFileName);
        }

        var changed = !ArePortraitPreviewEntriesEqual(meta.Entries, cleanedEntries);
        meta.Entries = cleanedEntries;
        foreach (var previewPath in GetImagePaths(previewFolderPath))
        {
            if (!referencedPreviewFiles.Contains(Path.GetFileName(previewPath)))
            {
                File.Delete(previewPath);
                changed = true;
            }
        }

        if (changed)
        {
            WritePortraitPreviewMeta(character, meta);
        }
    }

    private void RemapPortraitPreviewMeta(
        string layerFolderPath,
        CharacterLayerKind layerKind,
        IReadOnlyDictionary<string, string> renameMap)
    {
        if (renameMap.Count == 0)
        {
            return;
        }

        var characterPath = Directory.GetParent(layerFolderPath)?.FullName;
        if (string.IsNullOrWhiteSpace(characterPath))
        {
            return;
        }

        var character = new CharacterInfo(string.Empty, string.Empty, string.Empty, characterPath);
        var meta = ReadPortraitPreviewMeta(character);
        if (meta.Entries.Count == 0)
        {
            return;
        }

        var keyRenameMap = renameMap
            .Select(item => new
            {
                OldKey = GetPortraitPreviewLayerKey(item.Key),
                NewKey = GetPortraitPreviewLayerKey(item.Value)
            })
            .Where(item => item.OldKey is not null && item.NewKey is not null)
            .Where(item => !string.Equals(item.OldKey, item.NewKey, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(item => item.OldKey!, item => item.NewKey!, StringComparer.OrdinalIgnoreCase);
        var updatedEntries = new Dictionary<string, CharacterPortraitPreviewEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fileName, entry) in meta.Entries)
        {
            var layerKey = GetPortraitPreviewLayerKey(fileName);
            var targetKey = fileName;
            if (layerKey is not null && keyRenameMap.TryGetValue(layerKey, out var renamedKey))
            {
                targetKey = renamedKey;
            }
            else if (renameMap.TryGetValue(fileName, out var renamedFileName))
            {
                targetKey = GetPortraitPreviewLayerKey(renamedFileName) ?? renamedFileName;
            }
            else if (layerKey is not null && layerKind == GetKindFromLayerKey(layerKey))
            {
                targetKey = layerKey;
            }

            updatedEntries[targetKey] = entry;
        }

        meta.Entries = updatedEntries;
        WritePortraitPreviewMeta(character, meta);
    }

    public bool IsCompatibleWithCloth(
        CharacterInfo character,
        string? clothPath,
        string? layerPath,
        Func<string, string> computeFileHash)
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

    public bool IsScopeMetaCompatibleWithCloth(
        CharacterInfo character,
        string? clothPath,
        string layerPath,
        CharacterLayerKind layerKind,
        Func<string, string> computeFileHash)
    {
        return _assetMapService.IsCompatible(character, clothPath, layerPath, layerKind);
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
    /// 清理旧版本直接写在图层目录里的临时文件（PS 规整输出、改名中转）。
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
            name.StartsWith("__character_layer_rename_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__dn_import_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__fc_import_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__ad_import_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("__vfx_import_", StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> GetLayerPaths(CharacterInfo character, CharacterLayerKind layerKind)
    {
        return GetLayerPaths(GetCharacterFolderPath(character, layerKind), layerKind);
    }

    public static string? GetStoryLayerPath(CharacterInfo character, CharacterLayerKind layerKind, int index)
    {
        return GetStoryLayerPath(GetLayerPaths(character, layerKind), layerKind, index);
    }

    /// <summary>
    /// 从**已经取好的**路径列表里取下标对应的一张。
    ///
    /// <para>一次预览刷新要用到同一层的"路径"和"显示名"两样东西，分开调
    /// <see cref="GetStoryLayerPath"/> / <see cref="GetStoryLayerDisplayName"/> 会把同一个目录枚举两遍。
    /// 预览是每次编辑、每次切句都刷的，这里省下来的就是实打实的磁盘 IO。</para>
    /// </summary>
    public static string? GetStoryLayerPath(
        IReadOnlyList<string> paths,
        CharacterLayerKind layerKind,
        int index)
    {
        var lookupIndex = ToLayerLookupIndex(layerKind, index);
        if (lookupIndex is null || lookupIndex.Value >= paths.Count)
        {
            return null;
        }

        return paths[lookupIndex.Value];
    }

    /// <summary>
    /// 剧情下标 → 素材文件下标。**装饰 1 起（0 = 无装饰），其余层 0 起。**
    ///
    /// <para>这条差异只在这里写一次：越界 / 无装饰返回 <c>null</c>，
    /// 其余路径（取路径、取显示名）都从这里走，免得三处各写一遍
    /// <c>index - 1</c> 然后有一处写错。</para>
    /// </summary>
    private static int? ToLayerLookupIndex(CharacterLayerKind layerKind, int index)
    {
        if (index < 0)
        {
            return null;
        }

        if (layerKind != CharacterLayerKind.Adorn)
        {
            return index;
        }

        return index == 0 ? null : index - 1;
    }

    /// <summary>
    /// 剧情里「第几个」对应的素材显示名（立绘顶部标签 / 右栏状态行共用一份口径）。
    ///
    /// <para>无装饰 / 索引越界 / 这一层根本没素材，统一返回 <c>null</c>
    /// —— 调用方据此决定"这一行不显示"，不用自己再判一遍。</para>
    /// </summary>
    public static string? GetStoryLayerDisplayName(CharacterInfo character, CharacterLayerKind layerKind, int index)
    {
        return GetStoryLayerDisplayName(GetLayerPaths(character, layerKind), layerKind, index);
    }

    /// <summary>同上，但复用调用方已经取好的路径列表（省一次目录枚举）。</summary>
    public static string? GetStoryLayerDisplayName(
        IReadOnlyList<string> paths,
        CharacterLayerKind layerKind,
        int index)
    {
        var lookupIndex = ToLayerLookupIndex(layerKind, index);
        if (lookupIndex is null || lookupIndex.Value >= paths.Count)
        {
            return null;
        }

        // 装饰的 _ALL / _DN00~03 是可用范围标记，显示时去掉（和素材卡片标题一致）。
        return GetDisplayFileName(paths[lookupIndex.Value], layerKind);
    }

    public static List<string> GetLayerPaths(string folderPath, CharacterLayerKind layerKind)
    {
        if (!Directory.Exists(folderPath))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(folderPath)
            .Where(path => layerKind == CharacterLayerKind.Vfx || ImageSetService.IsSupportedExtension(path))
            .Where(path => !IsInternalTemporaryFile(path))
            .OrderBy(Path.GetFileName)
            .ToList();
    }

    /// <summary>
    /// 卡片标题用的文件名：装饰/VFX 的 _ALL、_DN00-DN03 是可用范围标记，
    /// 显示时去掉；磁盘文件名和范围元数据保持不变。
    /// </summary>
    public static string GetDisplayFileName(string layerPath, CharacterLayerKind layerKind)
    {
        var fileName = Path.GetFileNameWithoutExtension(layerPath);
        if (!UsesScope(layerKind))
        {
            return fileName;
        }

        var entry = ParseFileName(layerPath, layerKind, string.Empty);
        if (string.IsNullOrWhiteSpace(entry.Scope))
        {
            return fileName;
        }

        var suffix = "_" + entry.Scope;
        return fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^suffix.Length]
            : fileName;
    }

    public static CharacterLayerEntry ParseFileName(
        string layerPath,
        CharacterLayerKind layerKind,
        string defaultScope)
    {
        var name = Path.GetFileNameWithoutExtension(layerPath);
        var match = GetNamePattern(layerKind).Match(name);
        if (!match.Success)
        {
            return new CharacterLayerEntry(layerPath, TextUtility.SanitizeRemark(name), defaultScope);
        }

        var tail = match.Groups["tail"].Value;
        if (string.IsNullOrWhiteSpace(tail))
        {
            return new CharacterLayerEntry(layerPath, string.Empty, defaultScope);
        }

        if (IsScope(tail))
        {
            return new CharacterLayerEntry(layerPath, string.Empty, NormalizeScope(tail));
        }

        var lastSeparatorIndex = tail.LastIndexOf('_');
        if (lastSeparatorIndex > 0)
        {
            var maybeScope = tail[(lastSeparatorIndex + 1)..];
            if (IsScope(maybeScope))
            {
                return new CharacterLayerEntry(
                    layerPath,
                    TextUtility.SanitizeRemark(tail[..lastSeparatorIndex]),
                    NormalizeScope(maybeScope));
            }
        }

        if (!UsesScope(layerKind))
        {
            return new CharacterLayerEntry(layerPath, TextUtility.SanitizeRemark(tail), string.Empty);
        }

        return new CharacterLayerEntry(layerPath, TextUtility.SanitizeRemark(tail), defaultScope);
    }

    public static string BuildFileName(
        string indexName,
        string remark,
        string scope,
        CharacterLayerKind layerKind,
        string extension,
        string? characterCode = null)
    {
        var safeRemark = TextUtility.SanitizeRemark(remark);

        // 服装/表情/装饰统一格式：编号_备注.ext。
        // 角色代号已经在目录名里，不再重复塞进文件名。
        return string.IsNullOrWhiteSpace(safeRemark)
            ? $"{indexName}{extension}"
            : $"{indexName}_{safeRemark}{extension}";
    }

    public static string GetTargetPath(
        IReadOnlyList<CharacterLayerEntry> entries,
        int index,
        CharacterLayerKind layerKind,
        string? characterCode = null)
    {
        var entry = entries[index];
        var digitCount = Math.Max(2, (entries.Count - 1).ToString().Length);
        var indexName = $"{GetPrefix(layerKind)}{index.ToString().PadLeft(digitCount, '0')}";
        var fileName = BuildFileName(
            indexName,
            entry.Remark,
            entry.Scope,
            layerKind,
            Path.GetExtension(entry.Path).ToLowerInvariant(),
            characterCode);
        return Path.Combine(Path.GetDirectoryName(entry.Path)!, fileName);
    }

    public static string GetDefaultScope(int costumeCount)
    {
        if (costumeCount <= 0)
        {
            return "ALL";
        }

        var lastIndex = costumeCount - 1;
        var digitCount = Math.Max(2, lastIndex.ToString().Length);
        var startText = 0.ToString().PadLeft(digitCount, '0');
        if (costumeCount == 1)
        {
            return $"DN{startText}";
        }

        var endText = lastIndex.ToString().PadLeft(digitCount, '0');
        return $"DN{startText}-{endText}";
    }

    public static string NormalizeScope(string scope)
    {
        var trimmed = scope.Trim().ToUpperInvariant();
        if (trimmed == "ALL")
        {
            return "ALL";
        }

        var match = ScopePattern.Match(trimmed);
        if (!match.Success)
        {
            return "ALL";
        }

        var start = int.Parse(match.Groups["start"].Value);
        var endText = match.Groups["end"].Value;
        var digitCount = Math.Max(2, Math.Max(match.Groups["start"].Value.Length, endText.Length));
        var startText = start.ToString().PadLeft(digitCount, '0');
        if (string.IsNullOrWhiteSpace(endText))
        {
            return $"DN{startText}";
        }

        var end = int.Parse(endText);
        var endTextPadded = end.ToString().PadLeft(digitCount, '0');
        return $"DN{startText}-{endTextPadded}";
    }

    public static bool IsScope(string scope)
    {
        return ScopeTextPattern.IsMatch(scope.Trim());
    }

    public static bool IsScopeMatchingCostume(string scope, int costumeIndex)
    {
        var normalized = NormalizeScope(scope);
        if (normalized == "ALL")
        {
            return true;
        }

        var match = ScopePattern.Match(normalized);
        if (!match.Success)
        {
            return true;
        }

        var start = int.Parse(match.Groups["start"].Value);
        var end = string.IsNullOrWhiteSpace(match.Groups["end"].Value)
            ? start
            : int.Parse(match.Groups["end"].Value);
        return costumeIndex >= Math.Min(start, end) && costumeIndex <= Math.Max(start, end);
    }

    public static int? GetIndex(string? layerPath, CharacterLayerKind expectedKind)
    {
        if (string.IsNullOrWhiteSpace(layerPath))
        {
            return null;
        }

        var match = GetIndexPattern(expectedKind).Match(Path.GetFileNameWithoutExtension(layerPath));
        return match.Success ? int.Parse(match.Groups["index"].Value) : null;
    }

    public static CharacterLayerKind? GetKindFromPath(string layerPath)
    {
        var name = Path.GetFileNameWithoutExtension(layerPath);
        if (ClothKindPattern.IsMatch(name))
        {
            return CharacterLayerKind.Cloth;
        }

        if (FaceKindPattern.IsMatch(name))
        {
            return CharacterLayerKind.Face;
        }

        if (AdornKindPattern.IsMatch(name))
        {
            return CharacterLayerKind.Adorn;
        }

        if (VfxKindPattern.IsMatch(name))
        {
            return CharacterLayerKind.Vfx;
        }

        return null;
    }

    public static string GetPrefix(CharacterLayerKind layerKind)
    {
        return layerKind switch
        {
            CharacterLayerKind.Cloth => "DN",
            CharacterLayerKind.Face => "FC",
            CharacterLayerKind.Adorn => "AD",
            CharacterLayerKind.Vfx => "VFX",
            _ => "LY"
        };
    }

    private static Regex BuildNamePattern(CharacterLayerKind layerKind)
    {
        var prefix = Regex.Escape(GetPrefix(layerKind));
        var prefixPattern = layerKind == CharacterLayerKind.Cloth
            ? $"(?:.+_)?{prefix}\\d+"
            : $"{prefix}\\d+";
        return new Regex($"^{prefixPattern}(?:_(?<tail>.+))?$", RegexOptions.IgnoreCase);
    }

    private static Regex BuildIndexPattern(CharacterLayerKind layerKind)
    {
        var prefix = Regex.Escape(GetPrefix(layerKind));
        var pattern = layerKind == CharacterLayerKind.Cloth
            ? $"^(?:.+_)?{prefix}(?<index>\\d+)"
            : $"^{prefix}(?<index>\\d+)";
        return new Regex(pattern, RegexOptions.IgnoreCase);
    }

    private static Regex GetNamePattern(CharacterLayerKind layerKind)
    {
        return layerKind switch
        {
            CharacterLayerKind.Cloth => ClothNamePattern,
            CharacterLayerKind.Face => FaceNamePattern,
            CharacterLayerKind.Adorn => AdornNamePattern,
            CharacterLayerKind.Vfx => VfxNamePattern,
            _ => throw new ArgumentOutOfRangeException(nameof(layerKind))
        };
    }

    private static Regex GetIndexPattern(CharacterLayerKind layerKind)
    {
        return layerKind switch
        {
            CharacterLayerKind.Cloth => ClothIndexPattern,
            CharacterLayerKind.Face => FaceIndexPattern,
            CharacterLayerKind.Adorn => AdornIndexPattern,
            CharacterLayerKind.Vfx => VfxIndexPattern,
            _ => throw new ArgumentOutOfRangeException(nameof(layerKind))
        };
    }

    public static string? GetPortraitPreviewLayerKey(string? layerFileName)
    {
        if (string.IsNullOrWhiteSpace(layerFileName))
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(layerFileName);
        var match = ClothPreviewKeyPattern.Match(name);
        if (match.Success)
        {
            return $"DN{match.Groups["index"].Value}";
        }

        match = FacePreviewKeyPattern.Match(name);
        if (match.Success)
        {
            return $"FC{match.Groups["index"].Value}";
        }

        match = AdornPreviewKeyPattern.Match(name);
        return match.Success ? $"AD{match.Groups["index"].Value}" : null;
    }

    private static CharacterLayerKind? GetKindFromLayerKey(string layerKey)
    {
        if (layerKey.StartsWith("DN", StringComparison.OrdinalIgnoreCase))
        {
            return CharacterLayerKind.Cloth;
        }

        if (layerKey.StartsWith("FC", StringComparison.OrdinalIgnoreCase))
        {
            return CharacterLayerKind.Face;
        }

        if (layerKey.StartsWith("AD", StringComparison.OrdinalIgnoreCase))
        {
            return CharacterLayerKind.Adorn;
        }

        return null;
    }

    private static IEnumerable<string> GetPortraitPreviewMetaKeys(string? layerKey, string layerFileName)
    {
        if (!string.IsNullOrWhiteSpace(layerKey))
        {
            yield return layerKey;
        }

        if (string.IsNullOrWhiteSpace(layerKey) ||
            !string.Equals(layerKey, layerFileName, StringComparison.OrdinalIgnoreCase))
        {
            yield return layerFileName;
        }
    }

    private static bool TryGetPortraitPreviewEntry(
        CharacterPortraitPreviewMeta meta,
        string? layerKey,
        string layerFileName,
        out CharacterPortraitPreviewEntry entry)
    {
        foreach (var key in GetPortraitPreviewMetaKeys(layerKey, layerFileName))
        {
            if (meta.Entries.TryGetValue(key, out entry!))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(layerKey))
        {
            foreach (var (key, value) in meta.Entries)
            {
                if (string.Equals(GetPortraitPreviewLayerKey(key), layerKey, StringComparison.OrdinalIgnoreCase))
                {
                    entry = value;
                    return true;
                }
            }
        }

        entry = new CharacterPortraitPreviewEntry();
        return false;
    }

    private static IReadOnlyCollection<string> GetPortraitPreviewMatchingKeys(
        CharacterPortraitPreviewMeta meta,
        string? layerKey,
        string layerFileName)
    {
        var keys = new HashSet<string>(GetPortraitPreviewMetaKeys(layerKey, layerFileName), StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(layerKey))
        {
            foreach (var key in meta.Entries.Keys)
            {
                if (string.Equals(GetPortraitPreviewLayerKey(key), layerKey, StringComparison.OrdinalIgnoreCase))
                {
                    keys.Add(key);
                }
            }
        }

        return keys;
    }

    private static string? ResolvePortraitPreviewPath(
        CharacterInfo character,
        CharacterPortraitPreviewMeta meta,
        string layerFileName)
    {
        var layerKey = GetPortraitPreviewLayerKey(layerFileName);
        if (!TryGetPortraitPreviewEntry(meta, layerKey, layerFileName, out var entry) ||
            string.IsNullOrWhiteSpace(entry.PreviewFileName))
        {
            return null;
        }

        var path = Path.Combine(WorkspacePathUtility.GetCharacterPortraitPreviewFolderPath(character), entry.PreviewFileName);
        return File.Exists(path) ? path : null;
    }

    private static void DeletePortraitPreviewFileIfUnreferenced(
        string previewFolderPath,
        CharacterPortraitPreviewMeta meta,
        string previewFileName)
    {
        if (meta.Entries.Values.Any(entry =>
                string.Equals(entry.PreviewFileName, previewFileName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var previewPath = Path.Combine(previewFolderPath, previewFileName);
        if (File.Exists(previewPath))
        {
            File.Delete(previewPath);
        }
    }

    private static bool ArePortraitPreviewEntriesEqual(
        IReadOnlyDictionary<string, CharacterPortraitPreviewEntry> first,
        IReadOnlyDictionary<string, CharacterPortraitPreviewEntry> second)
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        foreach (var (key, value) in first)
        {
            if (!second.TryGetValue(key, out var otherValue) ||
                !string.Equals(value.PreviewFileName, otherValue.PreviewFileName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static bool UsesScope(CharacterLayerKind layerKind)
    {
        return layerKind is CharacterLayerKind.Adorn or CharacterLayerKind.Vfx;
    }

    public static bool UsesScopeMeta(CharacterLayerKind layerKind)
    {
        return layerKind is CharacterLayerKind.Face or CharacterLayerKind.Adorn;
    }

    public static string? GetScopeMetaPath(string folderPath, CharacterLayerKind layerKind)
    {
        return layerKind switch
        {
            CharacterLayerKind.Face => WorkspacePathUtility.GetCharacterFaceScopeMetaPath(folderPath),
            CharacterLayerKind.Adorn => WorkspacePathUtility.GetCharacterAdornScopeMetaPath(folderPath),
            _ => null
        };
    }

    public static string GetFolderName(CharacterLayerKind layerKind)
    {
        return layerKind switch
        {
            CharacterLayerKind.Cloth => "DN_Cloth",
            CharacterLayerKind.Face => "FC_Face",
            CharacterLayerKind.Adorn => "AD_Adorn",
            CharacterLayerKind.Vfx => "VFX",
            _ => "DN_Cloth"
        };
    }

    public static string BuildPortraitPreviewFileName(CharacterInfo character, string layerKey, string sourcePath)
    {
        var characterCode = TextUtility.SanitizeCharacterFolderName(character.Code);
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        return $"Preview-{characterCode}-{layerKey}{extension}";
    }

    public static string GetCharacterFolderPath(CharacterInfo character, CharacterLayerKind layerKind)
    {
        // 用 **ResolvedAssetPath** 而不是 Path：别名角色（同一人物两个名字）
        // 自己的目录里只有 character.json，素材全部放在被绑定的那个角色下。
        // 这是唯一需要改的地方 —— 其它所有读图层的代码都经过这里，
        // 所以别名天然共用同一套服装/表情/装饰，不需要任何同步逻辑。
        return Path.Combine(character.ResolvedAssetPath, GetFolderName(layerKind));
    }

    public static bool IsValidImagePath(string path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
            File.Exists(path) &&
            ImageSetService.IsSupportedExtension(path);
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
