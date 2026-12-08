using System;

namespace GalExcleTools;

/// <summary>
/// 项目包里的清单（包里的 <c>package-manifest.json</c>）。
///
/// 【为什么要放】这个包原本只是一份"按目录压出来的 zip"，没有任何自描述：对方拖进工具箱时，
/// 工具只能靠"目录里有没有 <c>Tools/project.meta.json</c>"去猜类型，也答不出
/// "这个包是不是被人改过、是哪一版工具导的"。清单把这几件事写清楚：
///
///   1. **这是什么包**（<see cref="PackageType"/> + <see cref="SchemaVersion"/>）；
///   2. **谁导的、什么时候导的**（工具箱版本 + 时间 + <see cref="PackageId"/>）；
///   3. **对象的身份**（名字 / 代号 / 导出时那个文件夹名）；
///   4. **规模**（文件数 / 总字节），对方一眼知道要传多大、导多久。
///
/// 【只剩项目包】2026-12-08 起导出/导入只留项目详情页那一对：
/// 素材库包（<c>TFAC.AssetLibrary</c>）与章节编辑包（<c>TFAC.ChapterEdit</c>）都已退役，
/// 清单里的"配套素材库"两个字段也一并删掉 —— 素材现在住在项目自己的 <c>Assets/</c> 里。
/// </summary>
internal sealed class WorkspacePackageManifest
{
    public const string ProjectPackageTypeValue = "TFAC.Project";

    /// <summary>清单在 zip 里的条目名。放在**第一个**条目，读取方扫一下条目表就能拿到。</summary>
    public const string FileName = "package-manifest.json";

    public int SchemaVersion { get; set; } = 1;

    /// <summary>包类型：目前只有 <see cref="ProjectPackageTypeValue"/>。</summary>
    public string PackageType { get; set; } = string.Empty;

    public string PackageId { get; set; } = string.Empty;

    public DateTimeOffset ExportedAt { get; set; }

    public string ToolVersion { get; set; } = string.Empty;

    /// <summary>项目名（给人看的那个）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>项目代号。</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>导出时那个文件夹名。</summary>
    public string FolderName { get; set; } = string.Empty;

    /// <summary>章节数。</summary>
    public int ChapterCount { get; set; }

    /// <summary>打进包里的文件数（不含清单自己）。</summary>
    public int FileCount { get; set; }

    /// <summary>这些文件的总字节。</summary>
    public long TotalBytes { get; set; }
}
