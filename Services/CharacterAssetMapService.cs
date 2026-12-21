using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 角色级资产清单与「部件 → 服装」适配映射。
///
/// 服装是主实体，表情/装饰通过稳定的服装 ID 关联；文件名只用于定位文件。
/// 清单是唯一真值，不读取文件名里的 _ALL/_DN 后缀。
/// </summary>
internal sealed class CharacterAssetMapService
{
    private readonly Dictionary<string, CharacterAssetMap> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ensuredPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public CharacterAssetMap GetOrCreate(CharacterInfo character)
    {
        var path = WorkspacePathUtility.GetCharacterAssetMapPath(character);
        if (_cache.TryGetValue(path, out var cached))
        {
            if (!_ensuredPaths.Contains(path))
            {
                if (EnsureAssetsCore(character, cached))
                {
                    Save(character, cached);
                }

                _ensuredPaths.Add(path);
            }

            return cached;
        }

        var map = Load(character);
        _cache[path] = map;
        if (EnsureAssetsCore(character, map))
        {
            Save(character, map);
        }

        _ensuredPaths.Add(path);
        return map;
    }

    public void EnsureAssets(CharacterInfo character)
    {
        var map = GetOrCreate(character);
        if (EnsureAssetsCore(character, map))
        {
            Save(character, map);
        }

        _ensuredPaths.Add(WorkspacePathUtility.GetCharacterAssetMapPath(character));
    }

    public IReadOnlyList<CharacterAssetRecord> GetAssets(
        CharacterInfo character,
        CharacterLayerKind kind)
    {
        var map = GetOrCreate(character);
        if (EnsureAssetsCore(character, map))
        {
            Save(character, map);
        }

        return map.Assets
            .Where(asset => asset.Kind == kind)
            .OrderBy(asset => asset.Order)
            .ThenBy(asset => asset.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public CharacterPartRange GetPartRange(
        CharacterInfo character,
        string partPath,
        CharacterLayerKind kind)
    {
        var map = GetOrCreate(character);
        var part = FindByFileName(map, kind, Path.GetFileName(partPath));
        if (part is null)
        {
            return new CharacterPartRange(string.Empty, true, []);
        }

        var outfitIds = map.PartOutfits
            .Where(link => string.Equals(link.PartId, part.Id, StringComparison.OrdinalIgnoreCase))
            .Select(link => link.OutfitId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new CharacterPartRange(part.Id, part.AppliesToAllOutfits, outfitIds);
    }

    public void SetPartRange(
        CharacterInfo character,
        string partPath,
        CharacterLayerKind kind,
        bool appliesToAllOutfits,
        IEnumerable<string> outfitIds)
    {
        var map = GetOrCreate(character);
        var part = FindByFileName(map, kind, Path.GetFileName(partPath));
        if (part is null)
        {
            return;
        }

        var validOutfitIds = map.Assets
            .Where(asset => asset.Kind == CharacterLayerKind.Cloth)
            .Select(asset => asset.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        part.AppliesToAllOutfits = appliesToAllOutfits;
        map.PartOutfits.RemoveAll(link =>
            string.Equals(link.PartId, part.Id, StringComparison.OrdinalIgnoreCase));
        if (!appliesToAllOutfits)
        {
            foreach (var outfitId in outfitIds
                .Where(id => validOutfitIds.Contains(id))
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                map.PartOutfits.Add(new CharacterPartOutfitLink
                {
                    PartId = part.Id,
                    OutfitId = outfitId
                });
            }
        }

        Save(character, map);
    }

    public bool IsCompatible(
        CharacterInfo character,
        string? clothPath,
        string partPath,
        CharacterLayerKind kind)
    {
        if (string.IsNullOrWhiteSpace(clothPath) || !File.Exists(clothPath))
        {
            return true;
        }

        var map = GetOrCreate(character);
        var outfit = FindByFileName(map, CharacterLayerKind.Cloth, Path.GetFileName(clothPath));
        var part = FindByFileName(map, kind, Path.GetFileName(partPath));
        if (outfit is null || part is null)
        {
            // 不猜文件名，也不默认放行：未登记的资产没有适配关系。
            return false;
        }

        if (part.AppliesToAllOutfits)
        {
            return true;
        }

        return map.PartOutfits.Any(link =>
            string.Equals(link.PartId, part.Id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(link.OutfitId, outfit.Id, StringComparison.OrdinalIgnoreCase));
    }

    public void RenameAsset(
        CharacterInfo character,
        CharacterLayerKind kind,
        string oldPath,
        string newPath)
    {
        var oldFileName = Path.GetFileName(oldPath);
        var newFileName = Path.GetFileName(newPath);
        if (string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var map = GetOrCreate(character);
        var asset = FindByFileName(map, kind, oldFileName);
        if (asset is null)
        {
            return;
        }

        var occupied = FindByFileName(map, kind, newFileName);
        if (occupied is not null && !string.Equals(occupied.Id, asset.Id, StringComparison.OrdinalIgnoreCase))
        {
            RemoveAsset(map, occupied);
        }

        asset.FileName = newFileName;
        Save(character, map);
    }

    /// <summary>
    /// 批量改名：先按旧文件名建立完整映射再一次性写回，避免交换编号时先改的那条把后一条的记录当成占用项删掉。
    /// </summary>
    public void RenameAssets(
        CharacterInfo character,
        CharacterLayerKind kind,
        IReadOnlyDictionary<string, string> fileNameRenames)
    {
        if (fileNameRenames.Count == 0)
        {
            return;
        }

        var map = GetOrCreate(character);
        var sourceFileNames = fileNameRenames.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targetFileNames = fileNameRenames.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = false;

        foreach (var asset in map.Assets
            .Where(asset => asset.Kind == kind &&
                targetFileNames.Contains(asset.FileName) &&
                !sourceFileNames.Contains(asset.FileName))
            .ToList())
        {
            RemoveAsset(map, asset);
            changed = true;
        }

        foreach (var asset in map.Assets.Where(asset => asset.Kind == kind))
        {
            if (!fileNameRenames.TryGetValue(asset.FileName, out var newFileName) ||
                string.Equals(asset.FileName, newFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            asset.FileName = newFileName;
            changed = true;
        }

        if (changed)
        {
            Save(character, map);
        }
    }

    public void DeleteAsset(CharacterInfo character, CharacterLayerKind kind, string path)
    {
        var map = GetOrCreate(character);
        var asset = FindByFileName(map, kind, Path.GetFileName(path));
        if (asset is null)
        {
            return;
        }

        RemoveAsset(map, asset);
        Save(character, map);
    }

    public void SyncOrder(CharacterInfo character, CharacterLayerKind kind)
    {
        var map = GetOrCreate(character);
        var paths = CharacterLayerAssetService.GetLayerPaths(character, kind);
        var changed = false;
        for (var index = 0; index < paths.Count; index++)
        {
            var asset = FindByFileName(map, kind, Path.GetFileName(paths[index]));
            if (asset is not null && asset.Order != index)
            {
                asset.Order = index;
                changed = true;
            }
        }

        if (changed)
        {
            Save(character, map);
        }
    }

    private CharacterAssetMap Load(CharacterInfo character)
    {
        var path = WorkspacePathUtility.GetCharacterAssetMapPath(character);
        if (_cache.TryGetValue(path, out var cached))
        {
            return cached;
        }

        CharacterAssetMap map;
        try
        {
            map = File.Exists(path)
                ? JsonSerializer.Deserialize<CharacterAssetMap>(File.ReadAllText(path), _jsonOptions) ?? new CharacterAssetMap()
                : new CharacterAssetMap();
        }
        catch
        {
            map = new CharacterAssetMap();
        }

        map.Assets ??= [];
        map.PartOutfits ??= [];
        _cache[path] = map;
        return map;
    }

    private void Save(CharacterInfo character, CharacterAssetMap map)
    {
        var path = WorkspacePathUtility.GetCharacterAssetMapPath(character);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(map, _jsonOptions));
        File.Move(tempPath, path, overwrite: true);
        _cache[path] = map;
    }

    private static bool EnsureAssetsCore(CharacterInfo character, CharacterAssetMap map)
    {
        var changed = false;
        foreach (var kind in new[]
        {
            CharacterLayerKind.Cloth,
            CharacterLayerKind.Face,
            CharacterLayerKind.Adorn
        })
        {
            var paths = CharacterLayerAssetService.GetLayerPaths(character, kind);
            for (var index = 0; index < paths.Count; index++)
            {
                var fileName = Path.GetFileName(paths[index]);
                var asset = FindByFileName(map, kind, fileName);
                if (asset is null)
                {
                    map.Assets.Add(new CharacterAssetRecord
                    {
                        Id = CreateId(kind),
                        Kind = kind,
                        FileName = fileName,
                        Order = index,
                        AppliesToAllOutfits = true
                    });
                    changed = true;
                }
                else if (asset.Order != index)
                {
                    asset.Order = index;
                    changed = true;
                }
            }
        }

        return changed;
    }

    private static CharacterAssetRecord? FindByFileName(
        CharacterAssetMap map,
        CharacterLayerKind kind,
        string fileName)
    {
        return map.Assets.FirstOrDefault(asset =>
            asset.Kind == kind &&
            string.Equals(asset.FileName, fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static void RemoveAsset(CharacterAssetMap map, CharacterAssetRecord asset)
    {
        map.Assets.Remove(asset);
        map.PartOutfits.RemoveAll(link =>
            string.Equals(link.PartId, asset.Id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(link.OutfitId, asset.Id, StringComparison.OrdinalIgnoreCase));
    }

    private static string CreateId(CharacterLayerKind kind)
    {
        var prefix = kind switch
        {
            CharacterLayerKind.Cloth => "cloth",
            CharacterLayerKind.Face => "face",
            CharacterLayerKind.Adorn => "adorn",
            _ => "part"
        };
        return $"{prefix}_{Guid.NewGuid():N}";
    }
}
