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

    public static bool UsesScope(CharacterLayerKind layerKind)
    {
        return layerKind is CharacterLayerKind.Adorn or CharacterLayerKind.Vfx;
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
}
