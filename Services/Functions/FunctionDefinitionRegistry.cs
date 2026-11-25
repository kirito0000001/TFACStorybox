using System;
using System.Collections.Generic;

namespace GalExcleTools.Services;

/// <summary>
/// 一种函数类型的详情页规则。详情页只读这张表决定“哪些行可点、哪些行隐藏”，
/// 不再在页面里写 <c>if (Indicator == "BGM")</c> 这类判断。
///
/// 以后要加一个真正特殊的编辑组件（比如 QTE 的步骤表），在这里加一条定义、
/// 在详情页按 <see cref="TypeId"/> 分派即可；普通函数继续共用通用行编辑器。
/// </summary>
internal sealed record FunctionDefinition(
    string TypeId,
    string DisplayName,
    bool CodeLocked,
    bool BranchesVisible,
    bool BranchesEditable,
    bool AllLocked,
    string Hint)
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
                FunctionTypeIds.Generic, "普通函数",
                CodeLocked: false,
                BranchesVisible: true,
                BranchesEditable: true,
                AllLocked: false,
                Hint: string.Empty),
            [FunctionTypeIds.Bgm] = new(
                FunctionTypeIds.Bgm, "BGM",
                CodeLocked: false,
                BranchesVisible: true,
                BranchesEditable: true,
                AllLocked: false,
                Hint: "取值 = 代号_Start（开始）/ 代号_Stop（停止）；自行添加的分支需要自己去做对应功能。"),
            [FunctionTypeIds.Scene] = new(
                FunctionTypeIds.Scene, "特殊音效",
                CodeLocked: false,
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false,
                Hint: "取值 = 特殊音效目录下标（代号_n），n 随素材顺序走。"),
            [FunctionTypeIds.Choice] = new(
                FunctionTypeIds.Choice, "选项",
                CodeLocked: false,
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false,
                Hint: "取值由章节/小节自动生成，没有可编辑分支。"),
            [FunctionTypeIds.ChapterJump] = new(
                FunctionTypeIds.ChapterJump, "章节跳转",
                CodeLocked: false,
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false,
                Hint: "取值 = IntoChapter_章节代号，目标章节由剧情选择。"),
            [FunctionTypeIds.SegmentJump] = new(
                FunctionTypeIds.SegmentJump, "小节跳转",
                CodeLocked: false,
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: false,
                Hint: "取值 = IntoSegment_小节序号，目标小节由剧情选择。"),
            [FunctionTypeIds.System] = new(
                FunctionTypeIds.System, "系统内置",
                CodeLocked: false,
                BranchesVisible: false,
                BranchesEditable: false,
                AllLocked: true,
                Hint: "系统兜底函数，取值由程序维护。")
        };

    public static FunctionDefinition For(string? type)
    {
        return type is not null && Definitions.TryGetValue(type, out var definition)
            ? definition
            : Definitions[FunctionTypeIds.Generic];
    }
}
