using System;

namespace GalExcleTools;

internal sealed record ProjectInfo(
    string Name,
    string Code,
    string FolderName,
    string Path,
    string? ThumbnailPath,
    string AssetLibraryName,
    string? AssetLibraryFolderName,
    DateTime LastEditedAt)
{
    /// <summary>
    /// 项目 ICON 的绝对路径（和头图分开）。
    ///
    /// 【为什么两个图】头图是详情页左边那张大版图（Steam 那种封面）；
    /// ICON 是以后用在列表缩略图/标题栏的小方图。两者用途不同，不能共用一个文件。
    /// 为空表示还没设过。
    /// </summary>
    public string? IconPath { get; init; }

    /// <summary>项目介绍（长文本，详情页右栏多行展示）。</summary>
    public string? Intro { get; init; }

    /// <summary>制作人员（长文本）。</summary>
    public string? Credits { get; init; }

    /// <summary>平台（长文本，例如「Windows / Android」）。</summary>
    public string? Platform { get; init; }

    /// <summary>项目完成度设置（读取时已归一化；缺省是完结型 + 自动）。</summary>
    public ProjectCompletionSettings Completion { get; init; } = new();

    /// <summary>最近一次打开项目的时间（没有记录时为 null）；与 <see cref="LastEditedAt"/> 分开。</summary>
    public DateTime? LastOpenedAt { get; init; }

    /// <summary>
    /// 读取 project.meta.json 出错时的警告（原损坏文件已由恢复服务备份）；
    /// 为空表示正常。只用于提示，不参与写回。
    /// </summary>
    public string? MetaLoadWarning { get; init; }
}

internal sealed record ChapterInfo(
    string Name,
    string Code,
    string Type,
    string Path,
    DateTime LastEditedAt,
    int LastEditedRowIndex)
{
    /// <summary>章节海报封面的绝对路径；没设过（或文件不在）时为空。章节卡按 16:9 铺满裁切。</summary>
    public string? CoverPath { get; init; }

    /// <summary>记住的自定义代号（即使代号弹窗里把自定义代号开关关掉也保留）。</summary>
    public string? CustomCode { get; init; }
}

internal sealed record ChapterEditorInput(string Name, string Code, string Type, string? CustomCode = null);

internal sealed record ChapterRenamePlan(ChapterInfo Chapter, string NewCode, string NewPath);

internal sealed record ChapterTypeOption(string Kind, string DisplayName);

internal static class ChapterKind
{
    public const string MainThread = "MainThread";
    public const string Interlude = "Interlude";
    public const string Simulation = "Simulation";
    public const string EventActivity = "EventActivity";
    public const string WorldDialog = "WorldDialog";
    public const string Minecraft = "Minecraft";
}

internal static class ChapterTypes
{
    public static readonly ChapterTypeOption[] Options =
    [
        new(ChapterKind.MainThread, "主线剧情 / Main Thread"),
        new(ChapterKind.Interlude, "间章 / Interlude"),
        new(ChapterKind.Simulation, "养成 / Simulation"),
        new(ChapterKind.EventActivity, "活动关 / Event Activity"),
        new(ChapterKind.WorldDialog, "世界对话 / World Dialog"),
        new(ChapterKind.Minecraft, "我的世界 NPC 对话 / Minecraft")
    ];
}

internal sealed record MigrationResult(int FileCount, int DirectoryCount);

internal enum LogKind
{
    Info,
    User,
    Warning,
    Error
}
