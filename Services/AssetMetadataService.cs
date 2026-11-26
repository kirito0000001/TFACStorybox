using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

internal sealed class AssetMetadataDocument
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    [JsonPropertyName("tags")]
    public Dictionary<string, AssetTagDefinition> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("assets")]
    public Dictionary<string, List<string>> Assets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class AssetTagDefinition
{
    [JsonPropertyName("color")]
    public string Color { get; set; } = TagColorUtility.Palette[0];
}

internal sealed record AssetTagUsage(string Tag, string Color, int AssetCount);

/// <summary>
/// 素材库的扁平标签元数据（用户 2026-11-26 定）：
/// 一份 <c>Tools/asset-metadata.json</c>，键是相对素材库根的路径，不是索引。
///
/// 差分不在这里 —— 差分按文件名的 <c>-</c> 现算，不落元数据。
/// 文件没了标签条目保留，方便以后人工清理；改名/重排时用 <see cref="MigratePaths"/> 跟着搬。
/// </summary>
internal sealed class AssetMetadataService
{
    private readonly JsonSerializerOptions _jsonOptions;
    private string? _cachedLibraryPath;
    private AssetMetadataDocument? _cachedDocument;

    public AssetMetadataService()
        : this(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        })
    {
    }

    public AssetMetadataService(JsonSerializerOptions jsonOptions)
    {
        _jsonOptions = jsonOptions;
    }

    public AssetMetadataDocument Read(AssetLibraryInfo assetLibrary)
    {
        var libraryPath = Path.GetFullPath(assetLibrary.Path);
        if (_cachedDocument is not null &&
            string.Equals(_cachedLibraryPath, libraryPath, StringComparison.OrdinalIgnoreCase))
        {
            return _cachedDocument;
        }

        var metadataPath = GetAssetMetadataPath(assetLibrary);
        if (!File.Exists(metadataPath))
        {
            return Cache(libraryPath, CreateEmptyDocument());
        }

        var json = File.ReadAllText(metadataPath);
        if (string.IsNullOrWhiteSpace(json))
        {
            return Cache(libraryPath, CreateEmptyDocument());
        }

        AssetMetadataDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<AssetMetadataDocument>(json, _jsonOptions);
        }
        catch (Exception error)
        {
            throw new InvalidDataException(
                $"标签元数据读取失败：{metadataPath}。原文件没有被覆盖，先修好 JSON 再操作。",
                error);
        }

        return Cache(libraryPath, Normalize(document));
    }

    public void Write(AssetLibraryInfo assetLibrary, AssetMetadataDocument document)
    {
        var normalized = Normalize(document);
        var metadataPath = GetAssetMetadataPath(assetLibrary);
        var directory = Path.GetDirectoryName(metadataPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{metadataPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(
                tempPath,
                JsonSerializer.Serialize(normalized, _jsonOptions),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, metadataPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // 临时文件清理失败不影响主文件写入。
                }
            }
        }

        Cache(Path.GetFullPath(assetLibrary.Path), normalized);
    }

    public IReadOnlyList<string> GetTags(AssetLibraryInfo assetLibrary, string assetPath)
    {
        var key = GetAssetKey(assetLibrary, assetPath);
        var document = Read(assetLibrary);
        return document.Assets.TryGetValue(key, out var tags)
            ? tags.ToList()
            : [];
    }

    public string GetTagColor(AssetLibraryInfo assetLibrary, string tagName)
    {
        var document = Read(assetLibrary);
        var normalizedTag = NormalizeTagName(tagName);
        if (document.Tags.TryGetValue(normalizedTag, out var definition))
        {
            return definition.Color;
        }

        return TagColorUtility.GetAutoColor(normalizedTag);
    }

    public IReadOnlyList<string> GetAllTagNames(AssetLibraryInfo assetLibrary)
    {
        return Read(assetLibrary).Tags.Keys
            .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void SetTags(AssetLibraryInfo assetLibrary, string assetPath, IEnumerable<string> tagNames)
    {
        var document = Read(assetLibrary);
        var key = GetAssetKey(assetLibrary, assetPath);
        var tags = NormalizeTagNames(tagNames, document);
        if (tags.Count == 0)
        {
            document.Assets.Remove(key);
        }
        else
        {
            document.Assets[key] = tags;
        }

        Write(assetLibrary, document);
    }

    public void EnsureTag(AssetLibraryInfo assetLibrary, string tagName, string? color = null)
    {
        var document = Read(assetLibrary);
        var normalizedTag = NormalizeTagName(tagName);
        if (normalizedTag.Length == 0)
        {
            return;
        }

        if (!document.Tags.TryGetValue(normalizedTag, out var definition))
        {
            definition = new AssetTagDefinition();
            document.Tags[normalizedTag] = definition;
        }

        if (!string.IsNullOrWhiteSpace(color))
        {
            definition.Color = TagColorUtility.NormalizeColor(color, normalizedTag);
        }
        else if (string.IsNullOrWhiteSpace(definition.Color))
        {
            definition.Color = TagColorUtility.GetAutoColor(normalizedTag);
        }

        Write(assetLibrary, document);
    }

    public void SetTagColor(AssetLibraryInfo assetLibrary, string tagName, string color)
    {
        var document = Read(assetLibrary);
        var normalizedTag = NormalizeTagName(tagName);
        if (normalizedTag.Length == 0)
        {
            return;
        }

        if (!document.Tags.TryGetValue(normalizedTag, out var definition))
        {
            definition = new AssetTagDefinition();
            document.Tags[normalizedTag] = definition;
        }

        definition.Color = TagColorUtility.NormalizeColor(color, normalizedTag);
        Write(assetLibrary, document);
    }

    /// <summary>改名；目标名已存在时合并，颜色保留目标标签的。</summary>
    public void RenameTag(AssetLibraryInfo assetLibrary, string oldName, string newName)
    {
        var document = Read(assetLibrary);
        var oldTag = NormalizeTagName(oldName);
        var newTag = NormalizeTagName(newName);
        if (oldTag.Length == 0 || newTag.Length == 0 ||
            string.Equals(oldTag, newTag, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!document.Tags.TryGetValue(oldTag, out var oldDefinition))
        {
            oldDefinition = new AssetTagDefinition { Color = TagColorUtility.GetAutoColor(oldTag) };
        }

        if (!document.Tags.TryGetValue(newTag, out var newDefinition))
        {
            newDefinition = new AssetTagDefinition { Color = oldDefinition.Color };
            document.Tags[newTag] = newDefinition;
        }

        document.Tags.Remove(oldTag);
        foreach (var asset in document.Assets)
        {
            if (!asset.Value.Any(tag => string.Equals(tag, oldTag, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var updated = asset.Value
                .Select(tag => string.Equals(tag, oldTag, StringComparison.OrdinalIgnoreCase) ? newTag : tag)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            asset.Value.Clear();
            asset.Value.AddRange(updated);
        }

        Write(assetLibrary, document);
    }

    /// <summary>
    /// 把一批旧路径的标签搬到新路径。键用绝对路径传入，内部转成素材库相对路径；
    /// 目标已有标签时合并去重。没有映射的条目（已删除文件）原样保留。
    /// </summary>
    public void MigratePaths(AssetLibraryInfo assetLibrary, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0)
        {
            return;
        }

        var document = Read(assetLibrary);
        var keyRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in renames)
        {
            var oldKey = GetAssetKey(assetLibrary, pair.Key);
            var newKey = GetAssetKey(assetLibrary, pair.Value);
            if (oldKey.Length > 0 && newKey.Length > 0 &&
                !string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase))
            {
                keyRenames[oldKey] = newKey;
            }
        }

        if (keyRenames.Count == 0 ||
            !document.Assets.Keys.Any(key => keyRenames.ContainsKey(key)))
        {
            return;
        }

        var movedAssets = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in document.Assets)
        {
            var targetKey = keyRenames.TryGetValue(asset.Key, out var renamedKey)
                ? renamedKey
                : asset.Key;
            if (!movedAssets.TryGetValue(targetKey, out var tags))
            {
                tags = [];
                movedAssets[targetKey] = tags;
            }

            foreach (var tag in asset.Value)
            {
                if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                {
                    tags.Add(tag);
                }
            }
        }

        document.Assets = movedAssets;
        Write(assetLibrary, document);
    }

    public void MigratePath(AssetLibraryInfo assetLibrary, string oldPath, string newPath)
    {
        if (string.Equals(
            Path.GetFullPath(oldPath),
            Path.GetFullPath(newPath),
            StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        MigratePaths(
            assetLibrary,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [oldPath] = newPath
            });
    }

    public IReadOnlyList<AssetTagUsage> GetTagsInFolder(AssetLibraryInfo assetLibrary, string folderPath)
    {
        var document = Read(assetLibrary);
        var folderKey = GetAssetKey(assetLibrary, folderPath).TrimEnd('/') + "/";
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in document.Assets)
        {
            if (!asset.Key.StartsWith(folderKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 已丢失文件的标签条目要保留，但不该出现在“当前分类标签”里 ——
            // 否则筛选项里会多出一个点下去什么都筛不到的标签。
            var assetPath = Path.Combine(
                assetLibrary.Path,
                asset.Key.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(assetPath))
            {
                continue;
            }

            foreach (var tag in asset.Value)
            {
                counts[tag] = counts.TryGetValue(tag, out var count) ? count + 1 : 1;
            }
        }

        return counts
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new AssetTagUsage(
                pair.Key,
                document.Tags.TryGetValue(pair.Key, out var definition)
                    ? definition.Color
                    : TagColorUtility.GetAutoColor(pair.Key),
                pair.Value))
            .ToList();
    }

    public static string GetAssetKey(AssetLibraryInfo assetLibrary, string assetPath)
    {
        var relative = Path.GetRelativePath(assetLibrary.Path, assetPath)
            .Replace('\\', '/')
            .Trim();
        while (relative.StartsWith("./", StringComparison.Ordinal))
        {
            relative = relative[2..];
        }

        return relative;
    }

    private AssetMetadataDocument Cache(string libraryPath, AssetMetadataDocument document)
    {
        _cachedLibraryPath = libraryPath;
        _cachedDocument = document;
        return document;
    }

    private static AssetMetadataDocument CreateEmptyDocument() => new();

    private static AssetMetadataDocument Normalize(AssetMetadataDocument? document)
    {
        var normalized = CreateEmptyDocument();
        if (document is null)
        {
            return normalized;
        }

        var sourceTags = document.Tags ?? new Dictionary<string, AssetTagDefinition>();
        foreach (var pair in sourceTags)
        {
            var tag = NormalizeTagName(pair.Key);
            if (tag.Length == 0)
            {
                continue;
            }

            normalized.Tags[tag] = new AssetTagDefinition
            {
                Color = TagColorUtility.NormalizeColor(pair.Value?.Color, tag)
            };
        }

        var sourceAssets = document.Assets ?? new Dictionary<string, List<string>>();
        foreach (var pair in sourceAssets)
        {
            var key = NormalizeAssetKey(pair.Key);
            if (key.Length == 0)
            {
                continue;
            }

            var tags = NormalizeTagNames(pair.Value ?? new List<string>(), normalized);
            if (tags.Count > 0)
            {
                normalized.Assets[key] = tags;
            }
        }

        return normalized;
    }

    private static List<string> NormalizeTagNames(
        IEnumerable<string> tags,
        AssetMetadataDocument document)
    {
        var result = new List<string>();
        foreach (var value in tags)
        {
            var tag = NormalizeTagName(value);
            if (tag.Length == 0 || result.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(tag);
            if (!document.Tags.ContainsKey(tag))
            {
                document.Tags[tag] = new AssetTagDefinition
                {
                    Color = TagColorUtility.GetAutoColor(tag)
                };
            }
        }

        return result;
    }

    private static string NormalizeAssetKey(string? key)
    {
        var value = (key ?? string.Empty).Replace('\\', '/').Trim();
        while (value.StartsWith("./", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        return value;
    }

    private static string NormalizeTagName(string? tag)
    {
        return string.Join(
            " ",
            (tag ?? string.Empty)
                .Trim()
                .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }
}
