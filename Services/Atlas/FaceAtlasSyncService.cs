using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services.Atlas;

/// <summary>一个角色的表情图集打包结果，给同步计划用。</summary>
/// <param name="AtlasName">图集名，形如 <c>Xia_Face</c>。</param>
/// <param name="ImagePath">图集 PNG 绝对路径。</param>
/// <param name="Width">图集宽。</param>
/// <param name="Height">图集高。</param>
/// <param name="FramesByOrdinal">序号（从 1 起）→ 图集里的那一格。</param>
internal sealed record FaceAtlasInput(
    string AtlasName,
    string ImagePath,
    int Width,
    int Height,
    IReadOnlyDictionary<int, AtlasSequenceFrame> FramesByOrdinal);

/// <summary>
/// 同步之前，给每个角色的表情图层各打一张图集。
///
/// 这一步存在的理由和源工具箱的 <c>SequenceAtlasPackService</c> 一致：
/// Unreal 侧要的是「一张贴图切 N 个精灵」，而装箱是图集工具做的 ——
/// 框在哪只有它说了算。所以同步前必须先打一遍，把每格的矩形拿到手，再写进同步计划。
///
/// 三条边界：
/// <list type="bullet">
/// <item><b>只打有表情的角色。</b>没表情的跳过，不替它报错。</item>
/// <item><b>落可删缓存。</b><see cref="AtlasDestination.Cache"/>，每轮先清再打。
/// 素材可能已经改过，而图集产物无法自证对应的是哪一版素材，复用上一轮就是拿旧框切新图。</item>
/// <item><b>精灵名用图层名</b>，和导出清单里写的一致 —— 名字对不上就切不出东西。</item>
/// </list>
/// </summary>
internal sealed class FaceAtlasSyncService
{
    /// <summary>表情图集缓存目录名（落在角色目录的 <c>tool/</c> 下面）。</summary>
    public const string CacheFolderName = "AtlasCache";

    /// <summary>图集名：<c>&lt;角色代号&gt;_Face</c>。</summary>
    public static string BuildAtlasName(string characterCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterCode);
        return $"{characterCode}_Face";
    }

    /// <summary>
    /// 表情图集的缓存落点：<c>&lt;角色目录&gt;/tool/AtlasCache/&lt;角色代号&gt;_Face</c>。
    /// 是一次性的，每轮同步前清掉。
    /// </summary>
    public static string ResolveCacheDirectory(CharacterInfo character) =>
        Path.Combine(character.Path, "tool", CacheFolderName, BuildAtlasName(character.Code));

    /// <summary>
    /// 清掉表情图集缓存。清不掉只记一条，**不中止同步** —— 图集本来就会被重新生成覆盖掉。
    /// </summary>
    public static void ClearCache(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory))
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(cacheDirectory))
            {
                AtomicFileWriter.TryDelete(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AtlasLog.Warn($"表情图集缓存目录没有清干净：{cacheDirectory}", error);
        }
    }

    /// <summary>
    /// 给这些角色打表情图集。
    ///
    /// 返回按角色代号索引的结果；没有表情图层的角色不出现在结果里。
    /// </summary>
    public async Task<IReadOnlyDictionary<string, FaceAtlasInput>> PackAsync(
        IReadOnlyList<CharacterInfo> characters,
        string? configuredPythonPath = null,
        IProgress<AtlasPackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(characters);

        var result = new Dictionary<string, FaceAtlasInput>(StringComparer.OrdinalIgnoreCase);
        var packer = new AtlasFolderPackService();

        foreach (var character in characters)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var facePaths = CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Face);
            if (facePaths.Count == 0)
            {
                // 没有表情的角色不该留着上一轮的缓存 —— 那是对应「它曾经有表情」的产物。
                ClearCache(ResolveCacheDirectory(character));
                continue;
            }

            var atlasName = BuildAtlasName(character.Code);
            var cacheDirectory = ResolveCacheDirectory(character);
            ClearCache(cacheDirectory);

            // 精灵名必须和导出清单里写的完全一致，否则 Unreal 侧切出来对不上。
            var spriteNames = BuildSpriteNames(character, facePaths);
            var packedAt = DateTime.UtcNow;

            var packed = await packer.PackAsync(
                new AtlasCreateRequest(
                    Path.GetDirectoryName(facePaths[0]) ?? string.Empty,
                    cacheDirectory,
                    atlasName,
                    AtlasFolderPackService.PackMode,
                    Columns: 0,
                    Padding: 2,
                    Trim: true,
                    MaxSize: AtlasFolderPackService.DefaultMaxSize)
                {
                    SourceImages = facePaths
                },
                configuredPythonPath,
                progress,
                cancellationToken,
                spriteNameForIndex: ordinal => spriteNames.TryGetValue(ordinal - 1, out var name)
                    ? name
                    : $"{atlasName}_{ordinal:00}",
                sourceImages: facePaths);

            var manifest = AtlasSequenceManifestReader.Read(
                AtlasSequenceManifestReader.GetManifestPath(packed.OutputDirectory, atlasName),
                packedAt);
            // 宽高从帧表的 texture 段拿：那是打包器自己写出来的真实尺寸，
            // 比再读一遍 PNG 头少一次 IO，也不会和帧表打架。
            var width = manifest.Texture?.W ?? 0;
            var height = manifest.Texture?.H ?? 0;
            if (width <= 0 || height <= 0)
            {
                (width, height) = AtlasFolderPackService.ReadPngSize(packed.AtlasImagePath);
            }

            result[character.Code] = new FaceAtlasInput(
                atlasName,
                packed.AtlasImagePath,
                width,
                height,
                AtlasSequenceManifestReader.IndexByOrdinal(manifest));
        }

        return result;
    }

    /// <summary>
    /// 每个表情图层的精灵名：<c>&lt;角色代号&gt;_FC&lt;序号&gt;_&lt;备注&gt;</c>。
    /// 备注里的括号会去掉（精灵名是资产名，括号在 Unreal 里不友好）。
    /// </summary>
    public static IReadOnlyDictionary<int, string> BuildSpriteNames(
        CharacterInfo character,
        IReadOnlyList<string> facePaths)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(facePaths);

        var names = new Dictionary<int, string>(facePaths.Count);
        for (var index = 0; index < facePaths.Count; index++)
        {
            var parsed = CharacterLayerAssetService.ParseFileName(
                facePaths[index],
                CharacterLayerKind.Face,
                string.Empty);
            // 备注来自「英文（中文）」格式，括号在资产名里不友好，一起当分隔符处理。
            var remark = SanitizeSpriteToken(parsed.Remark);
            names[index] = remark.Length == 0
                ? $"{character.Code}_FC{index:00}"
                : $"{character.Code}_FC{index:00}_{remark}";
        }

        return names;
    }

    /// <summary>
    /// 把备注变成能放进资产名的一段：空白和其它符号折成下划线，
    /// 连续下划线合并，首尾下划线去掉。字母（含中日文）、数字、下划线保留。
    /// </summary>
    private static string SanitizeSpriteToken(string remark)
    {
        if (string.IsNullOrWhiteSpace(remark))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(remark.Length);
        foreach (var ch in remark.Trim())
        {
            var keep = char.IsLetterOrDigit(ch) || ch == '_' || ch == '-';
            if (keep)
            {
                builder.Append(ch);
                continue;
            }

            if (builder.Length > 0 && builder[^1] != '_')
            {
                builder.Append('_');
            }
        }

        while (builder.Length > 0 && builder[^1] == '_')
        {
            builder.Length--;
        }

        return builder.ToString();
    }
}
