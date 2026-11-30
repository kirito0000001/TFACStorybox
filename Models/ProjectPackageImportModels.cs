using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools;

/// <summary>
/// 一个项目包被**识别**之后的样子（还没开始导）。
/// </summary>
/// <param name="Manifest">包清单；老包可能没有，这时为 null。</param>
/// <param name="Groups">按勾选项归类后的条目与体积。</param>
/// <param name="TotalBytes">包里所有条目的总字节（含未勾选的）。</param>
internal sealed record ProjectPackageInspection(
    WorkspacePackageManifest? Manifest,
    IReadOnlyList<PackageEntryGroup> Groups,
    long TotalBytes)
{
    /// <summary>这个包看起来是不是一个项目包。</summary>
    public bool LooksLikeProjectPackage =>
        Manifest is not null
            ? string.Equals(Manifest.PackageType, WorkspacePackageManifest.ProjectPackageTypeValue, StringComparison.OrdinalIgnoreCase)
            // 没有清单的老包：靠"有没有 Tools/project.meta.json"认。
            : Groups.Any(group => group.Key == PackageSelectionCatalog.ProjectDataKey && group.HasProjectMeta);
}

/// <summary>包里归到同一个勾选项的那批条目。</summary>
/// <param name="Key">对应的勾选项 key（见 <see cref="PackageSelectionCatalog"/>）。</param>
/// <param name="FileCount">条目数。</param>
/// <param name="TotalBytes">解压后总字节（zip 条目里记的是原始大小）。</param>
/// <param name="HasProjectMeta">这一组里有没有 <c>Tools/project.meta.json</c> —— 判断老包用。</param>
internal sealed record PackageEntryGroup(
    string Key,
    int FileCount,
    long TotalBytes,
    bool HasProjectMeta);

/// <summary>导入结果。</summary>
/// <param name="WrittenFiles">写进去的文件数。</param>
/// <param name="DeletedFiles">替换模式下删掉的文件数（合并模式恒为 0）。</param>
/// <param name="WasReplaceMode">这一趟是不是替换模式。</param>
/// <param name="ProjectPath">导入到的项目目录。</param>
internal sealed record ProjectPackageImportResult(
    int WrittenFiles,
    int DeletedFiles,
    bool WasReplaceMode,
    string ProjectPath)
{
    public string Summary => WasReplaceMode
        ? $"替换完成：写入（覆盖）{WrittenFiles} 个文件，删除 {DeletedFiles} 个不在包内的文件"
        : $"合并完成：写入（覆盖）{WrittenFiles} 个文件，没有删除任何东西";
}

/// <summary>导入进度。</summary>
internal sealed record ProjectPackageImportProgress(string Message, double Percent, string? Detail = null);
