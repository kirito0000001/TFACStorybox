using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 项目包的"包内布局"识别：别人可能把我们导出的文件夹直接右键压成 zip，
/// 那样所有条目前面会多一层根目录。导入侧要在解包前把这一层剥掉，
/// 否则 `项目-xxx/Assets/…` 会被当成未知目录。
///
/// 【怎么判】所有内容条目都以同一个首层目录开头、且那个目录**不是**工具箱自己的
/// 顶层目录（Chapters / Tools / Assets / Voice / Derived）时，才认为是多出来的根。
/// 有任何一个根级文件就不剥 —— 说明这就是工具箱导出的扁平包。
/// </summary>
internal static class PackageArchiveLayout
{
    private static readonly string[] KnownTopFolders =
    [
        "Chapters",
        "Tools",
        "Assets",
        "Voice",
        "Derived"
    ];

    /// <summary>检测包内多出来的一层根目录；没有就返回空串。</summary>
    public static string DetectRootPrefix(IReadOnlyCollection<string> relativePaths)
    {
        if (relativePaths.Count == 0)
        {
            return string.Empty;
        }

        string? candidate = null;
        foreach (var path in relativePaths)
        {
            var normalized = NormalizePath(path);
            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2)
            {
                // 根级文件：说明不是"整包套了一层目录"。
                return string.Empty;
            }

            var first = segments[0];
            if (KnownTopFolders.Contains(first, StringComparer.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            if (candidate is null)
            {
                candidate = first;
            }
            else if (!string.Equals(candidate, first, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }
        }

        return candidate ?? string.Empty;
    }

    /// <summary>剥掉检测出来的那一层根目录。</summary>
    public static string StripPrefix(string relativePath, string rootPrefix)
    {
        var normalized = NormalizePath(relativePath);
        if (string.IsNullOrEmpty(rootPrefix))
        {
            return normalized;
        }

        var prefix = rootPrefix.TrimEnd('/') + "/";
        return normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? normalized[prefix.Length..]
            : normalized;
    }

    /// <summary>包内条目名统一成"正斜杠、不带前导斜杠"。</summary>
    public static string NormalizePath(string path)
    {
        return path.Replace('\\', '/').TrimStart('/');
    }
}
