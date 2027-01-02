using System;
using System.IO;

namespace GalExcleTools.Services;

/// <summary>源文件区的目录层级、只读归档与相对路径判断。</summary>
internal static class SourceFileRules
{
    /// <summary>源文件根目录名（位于 Assets 下）。</summary>
    public const string RootFolderName = "源文件";

    /// <summary>目录深度上限（含源文件根目录）。</summary>
    public const int MaxDepth = 5;

    /// <summary>目录名是否是只读的规整前原件目录（兼容旧名）。</summary>
    public static bool IsArchiveFolderName(string name)
    {
        return string.Equals(name, WorkspacePathUtility.SourceArchiveFolderName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, WorkspacePathUtility.LegacySourceArchiveFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>相对源文件根的路径是否位于只读归档下。</summary>
    public static bool IsInsideArchive(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return false;
        }

        var separator = relativePath.IndexOf('/');
        var firstSegment = separator < 0 ? relativePath : relativePath[..separator];
        return IsArchiveFolderName(firstSegment);
    }

    /// <summary>相对路径是否是固定分类骨架（第一/二层），不能改名、移动或删除。</summary>
    public static bool IsLockedFolder(string relativePath) => SourceFileTaxonomy.IsLockedFolder(relativePath);

    /// <summary>是否是合法的文件或文件夹单层名称。</summary>
    public static bool IsValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            return false;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        return name[^1] is not '.' and not ' ';
    }

    /// <summary>绝对路径转成相对 <paramref name="root"/> 的 <c>/</c> 分隔路径；根目录本身返回空串。</summary>
    public static string GetRelativePath(string root, string fullPath)
    {
        var relative = Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/');
        return relative == "." ? string.Empty : relative;
    }

    /// <summary><paramref name="candidatePath"/> 是否就是或位于 <paramref name="rootPath"/> 之下。</summary>
    public static bool IsSameOrUnder(string candidatePath, string rootPath)
    {
        var root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
