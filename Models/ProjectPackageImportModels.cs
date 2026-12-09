using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools;

/// <summary>包里的一个文件条目：相对包根（正斜杠）与字节数。</summary>
internal sealed record PackageArchiveEntry(string RelativePath, long Length);

/// <summary>
/// 一个项目包被**识别**之后的样子（还没开始导）。
/// </summary>
/// <param name="Manifest">包清单；老包可能没有，这时为 null。</param>
/// <param name="Tree">按包内条目建的勾选树（叶子只包含包里真有的东西）。</param>
/// <param name="RootPrefix">包里多出来的那一层根目录；扁平包为空串。</param>
/// <param name="TotalBytes">包里所有内容条目的总字节。</param>
/// <param name="HasProjectMeta">包里有没有 <c>Tools/project.meta.json</c> —— 没有清单的老包靠它认。</param>
/// <param name="SkippedFileCount">布局不认识（例如直接扔在 Assets 根层）的文件数，只用于提示。</param>
internal sealed record ProjectPackageInspection(
    WorkspacePackageManifest? Manifest,
    PackageTree Tree,
    string RootPrefix,
    long TotalBytes,
    bool HasProjectMeta,
    int SkippedFileCount)
{
    /// <summary>
    /// 包里**全部**文件的相对路径（已剥掉根前缀）。
    ///
    /// 【为什么要单独存】「替换会删哪些」要拿包内全集去比，而不是拿勾选展开的结果：
    /// 勾选决定写什么，全集决定留什么。两者混用会算错要删的数量。
    /// </summary>
    public IReadOnlySet<string> PackageRelativePaths { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    /// <summary>这个包看起来是不是一个项目包。</summary>
    public bool LooksLikeProjectPackage =>
        Manifest is not null
            ? string.Equals(Manifest.PackageType, WorkspacePackageManifest.ProjectPackageTypeValue, StringComparison.OrdinalIgnoreCase)
            : HasProjectMeta;
}

/// <summary>导入结果。</summary>
/// <param name="AddedFiles">目标里原本没有、这次新写进去的文件数。</param>
/// <param name="UpdatedFiles">目标里有、但内容不同，被覆盖的文件数。</param>
/// <param name="UnchangedFiles">目标里已有且**内容完全相同**，被跳过的文件数。</param>
/// <param name="DeletedFiles">替换模式下删掉的文件数（合并模式恒为 0）。</param>
/// <param name="WasReplaceMode">这一趟是不是替换模式。</param>
/// <param name="ProjectPath">导入到的项目目录。</param>
internal sealed record ProjectPackageImportResult(
    int AddedFiles,
    int UpdatedFiles,
    int UnchangedFiles,
    int DeletedFiles,
    bool WasReplaceMode,
    string ProjectPath)
{
    /// <summary>实际写盘的文件数（新增 + 更新）。</summary>
    public int WrittenFiles => AddedFiles + UpdatedFiles;

    public string Summary
    {
        get
        {
            // 哈希判定出来的三种情况分开说：用户能一眼看出"这次到底动了什么"。
            var changed = $"新增 {AddedFiles} · 更新 {UpdatedFiles} · 未变 {UnchangedFiles}";
            return WasReplaceMode
                ? $"替换完成：{changed} · 删除 {DeletedFiles}"
                : $"合并完成：{changed}";
        }
    }
}

/// <summary>导入进度。</summary>
internal sealed record ProjectPackageImportProgress(string Message, double Percent, string? Detail = null);

/// <summary>
/// 「这个包是加密的，得先给我密钥」。
///
/// 单独一个异常类型：调用方靠它区分「包坏了」和「包加密了」——
/// 前者要报错，后者要弹密钥输入框。带 <see cref="Header"/> 是因为
/// 界面要知道该问口令还是问恢复码。
/// </summary>
internal sealed class EncryptedPackageException(string message, Services.ExportPackageHeader header)
    : Exception(message)
{
    public Services.ExportPackageHeader Header { get; } = header;
}
