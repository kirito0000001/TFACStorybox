using System;
using System.Collections.Generic;

namespace GalExcleTools.Services;

/// <summary>
/// 一种函数类型的详情页规则。详情页只读这张表决定“哪些行可点、哪些行隐藏”，
/// 不再在页面里写 <c>if (Indicator == "BGM")</c> 这类判断。
///
/// 【2026-11-25 收敛】类型之间**只有"有没有分支"这一处结构差异**：
/// 主函数代号对所有类型都可改、每页都只有"基础信息 / 分支"两张卡。
/// 以前这里还有 `CodeLocked` 和按类型写死的 `Hint` —— 前者全部放开后没用了，
/// 后者会让每个函数长得不一样（BGM 页多一行说明），已经删掉。
///
/// 以后要加一个真正特殊的编辑组件（比如 QTE 的步骤表），在这里加一条定义、
/// 在详情页按 <see cref="TypeId"/> 分派即可；普通函数继续共用通用行编辑器。
/// </summary>
internal sealed record FunctionDefinition(
    string TypeId,
    string DisplayName,
    bool BranchesVisible,
    bool BranchesEditable,
    bool AllLocked)
{
    public bool NameEditable => !AllLocked;

    public bool DescriptionEditable => !AllLocked;
}

internal static class FunctionDefinitionRegistry
{
    private static readonly Dictionary<string, FunctionDefinition> Definitions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [FunctionTypeIds.Generic] = new(
                FunctionTypeIds.Generic, FunctionTypeIds.DisplayName(FunctionTypeIds.Generic),
                BranchesVisible: true,
                BranchesEditable: true,
                AllLocked: false),
            [FunctionTypeIds.Bgm] = new(
                FunctionTypeIds.Bgm, FunctionTypeIds.DisplayName(FunctionTypeIds.Bgm),
                BranchesVisible: true,
                BranchesEditable: true,
                AllLocked: false),
            [FunctionTypeIds.Scene] = new(
                FunctionTypeIds.Scene, FunctionTypeIds.DisplayName(FunctionTypeIds.Scene),
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false),
            [FunctionTypeIds.Video] = new(
                FunctionTypeIds.Video, FunctionTypeIds.DisplayName(FunctionTypeIds.Video),
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false),
            [FunctionTypeIds.Choice] = new(
                FunctionTypeIds.Choice, FunctionTypeIds.DisplayName(FunctionTypeIds.Choice),
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false),
            [FunctionTypeIds.ChapterJump] = new(
                FunctionTypeIds.ChapterJump, FunctionTypeIds.DisplayName(FunctionTypeIds.ChapterJump),
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false),
            [FunctionTypeIds.SegmentJump] = new(
                FunctionTypeIds.SegmentJump, FunctionTypeIds.DisplayName(FunctionTypeIds.SegmentJump),
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false),
            [FunctionTypeIds.System] = new(
                FunctionTypeIds.System, FunctionTypeIds.DisplayName(FunctionTypeIds.System),
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: true),
            [FunctionTypeIds.ItemShow] = new(
                FunctionTypeIds.ItemShow, FunctionTypeIds.DisplayName(FunctionTypeIds.ItemShow),
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false),
            [FunctionTypeIds.ItemOff] = new(
                FunctionTypeIds.ItemOff, FunctionTypeIds.DisplayName(FunctionTypeIds.ItemOff),
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false),
            [FunctionTypeIds.Camera] = new(
                FunctionTypeIds.Camera, FunctionTypeIds.DisplayName(FunctionTypeIds.Camera),
                BranchesVisible: true,
                BranchesEditable: true,
                AllLocked: false)
        };

    public static FunctionDefinition For(string? type)
    {
        return type is not null && Definitions.TryGetValue(type, out var definition)
            ? definition
            : Definitions[FunctionTypeIds.Generic];
    }
}
