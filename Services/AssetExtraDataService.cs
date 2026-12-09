using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 素材分类里**不属于素材本身**的两类东西（2026-12-09 用户要求分开）：
///
/// <list type="bullet">
/// <item><b>图集构建缓存</b>：<c>&lt;项目&gt;/Assets/立绘/&lt;角色&gt;/tool/</c>。
/// 删了会重新生成，不进游戏；用户「一般不会勾选」，所以导出树里单独一项、默认不勾。</item>
/// <item><b>孤儿数据</b>：素材分类目录里按扩展名认不出来的文件（<c>.bak</c>、压缩包…）。
/// 用户说「是所有的，不需要做区分」—— 所以只按"这个分类认不认这个扩展名"判，
/// 不按种类分组；同一个「孤儿数据」项里平铺列出，选中后可以打开到位置再删。</item>
/// </list>
///
/// 【为什么要从素材里刨掉】它们不参与游戏、也不该跟着「素材」勾选走；
/// 导出打包、体积统计、净素材大小三处必须用同一份清单，否则数字对不上。
/// </summary>
internal sealed record AssetExtraData(
    IReadOnlyList<string> AtlasCachePaths,
    IReadOnlyList<string> OrphanFiles);

/// <summary>扫描素材分类里的缓存与孤儿数据（相对项目根、正斜杠）。</summary>
internal static class AssetExtraDataService
{
    /// <summary>图集缓存的最后一级目录名（见 CharacterLayerAtlasService.CacheFolderName 的父级）。</summary>
    private const string AtlasToolFolderName = "tool";

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tga"];

    private static readonly string[] AudioExtensions = [".wav"];

    private static readonly string[] VideoExtensions = [".mp4", ".mkv", ".mov", ".webm"];

    private static readonly string[] JsonExtensions = [".json"];

    /// <summary>扫一遍：返回图集缓存目录与孤儿文件（都是相对项目根的路径）。</summary>
    public static AssetExtraData Scan(ProjectInfo project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return Scan(project.Path);
    }

    public static AssetExtraData Scan(string projectRootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRootPath);

        var assetsRoot = WorkspacePathUtility.GetProjectAssetsFolderPath(projectRootPath);
        if (!Directory.Exists(assetsRoot))
        {
            return new AssetExtraData([], []);
        }

        var cachePaths = new List<string>();
        var orphanFiles = new List<string>();

        foreach (var categoryName in WorkspacePathUtility.AssetLibraryCategoryFolderNames)
        {
            var categoryPath = Path.Combine(assetsRoot, categoryName);
            if (!Directory.Exists(categoryPath))
            {
                continue;
            }

            // 图集缓存：立绘/<角色>/tool 整个目录单独算一份。
            if (string.Equals(categoryName, WorkspacePathUtility.CharacterCategoryFolderName, StringComparison.Ordinal))
            {
                foreach (var characterPath in Directory.EnumerateDirectories(categoryPath))
                {
                    var toolPath = Path.Combine(characterPath, AtlasToolFolderName);
                    if (Directory.Exists(toolPath))
                    {
                        cachePaths.Add(ToRelative(projectRootPath, toolPath));
                    }
                }
            }

            foreach (var filePath in Directory.EnumerateFiles(categoryPath, "*", SearchOption.AllDirectories))
            {
                // 缓存目录里的东西归缓存，不再当孤儿。
                if (cachePaths.Any(cachePath => IsUnderPath(projectRootPath, filePath, cachePath)))
                {
                    continue;
                }

                if (!IsRecognizedAsset(categoryName, filePath))
                {
                    orphanFiles.Add(ToRelative(projectRootPath, filePath));
                }
            }
        }

        cachePaths.Sort(StringComparer.OrdinalIgnoreCase);
        orphanFiles.Sort(StringComparer.OrdinalIgnoreCase);
        return new AssetExtraData(cachePaths, orphanFiles);
    }

    /// <summary>缓存 + 孤儿（相对路径）。体积统计和导出都用它把这两类刨掉。</summary>
    public static IReadOnlyList<string> GetExcludedPaths(ProjectInfo project)
    {
        var data = Scan(project);
        return data.AtlasCachePaths.Concat(data.OrphanFiles).ToList();
    }

    /// <summary>这个分类认不认这个扩展名。认不出来的就是孤儿文件。</summary>
    private static bool IsRecognizedAsset(string categoryName, string filePath)
    {
        var extension = Path.GetExtension(filePath);
        if (string.IsNullOrEmpty(extension))
        {
            return false;
        }

        extension = extension.ToLowerInvariant();

        if (string.Equals(categoryName, WorkspacePathUtility.CharacterCategoryFolderName, StringComparison.Ordinal))
        {
            // 立绘：图层 png + 角色/图集元数据 json。
            return ImageExtensions.Contains(extension) || JsonExtensions.Contains(extension);
        }

        var expected = categoryName switch
        {
            "背景图" or "道具图片" or "项目图标" => ImageExtensions,
            "音乐" or "环境音" or "特殊音效" => AudioExtensions,
            // 视频分类里除了片源，还存从视频里抽出来的音轨（同步时用）。
            "视频" => VideoExtensions.Concat(AudioExtensions).ToArray(),
            "函数" or "角色滤镜" => JsonExtensions,
            _ => null
        };

        return expected is not null && expected.Contains(extension);
    }

    private static string ToRelative(string projectRootPath, string fullPath)
    {
        return Path.GetRelativePath(projectRootPath, fullPath).Replace('\\', '/');
    }

    /// <summary><paramref name="fullPath"/> 是不是在 <paramref name="relativePath"/> 下面。</summary>
    private static bool IsUnderPath(string projectRootPath, string fullPath, string relativePath)
    {
        var root = Path.GetFullPath(Path.Combine(
                projectRootPath,
                relativePath.Replace('/', Path.DirectorySeparatorChar)))
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(fullPath).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
