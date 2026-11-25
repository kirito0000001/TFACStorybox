using System;
using System.Collections.Generic;

namespace GalExcleTools.Services;

/// <summary>
/// 函数的**内置模板**部分：内置函数的定义、代号常量、以及"这条函数是哪种内置"的判定。
///
/// 拆出来的原因：这一块是"规则源头"（以后每接一种新行为，多半先在这里加一条模板 + Kind），
/// 和目录读写（<c>StoryFunctionService.Catalog.cs</c> 方向）、取值解析显示混在一个 900 行文件里，
/// 改模板时很容易踩到别处的字符串匹配。
///
/// 判定顺序仍然严格照历史规则（选项 → 章节跳转 → 小节跳转 → 特殊音效 → BGM → 其余按分支形态），
/// <see cref="ResolveKind"/> 是唯一出口；别处不要再按代号硬匹配。
/// </summary>
internal static partial class StoryFunctionService
{
    public const string ChoiceFunctionCategory = "触发选项";
    public const string ChoiceFunctionTemplateId = "default-choice";
    public const string ChoiceFunctionTemplateIndicator = "自动生成当前章节小节Choice";
    public const string JumpFunctionCategory = "跳转";
    public const string ChapterJumpFunctionTemplateId = "default-into-chapter";
    public const string ChapterJumpFunctionTemplateIndicator = "IntoChapter_{章节}";
    public const string SegmentJumpFunctionTemplateId = "default-into-segment";
    public const string SegmentJumpFunctionTemplateIndicator = "IntoSegment_{小节}";
    public const string BgmFunctionTemplateId = "default-bgm-control";
    public const string BgmFunctionTemplateIndicator = "BGM_Start/BGM_Stop";

    /// <summary>
    /// 这条函数的种类。**已写实的直接用**；<see cref="FunctionKind.Auto"/>（老数据）按既有字段推断。
    ///
    /// 推断顺序就是历史规则：选项 → 章节跳转 → 小节跳转 → 特殊音效 → BGM → 其余按分支形态。
    /// 收口到这一处之后，别处不要再写 `Indicator == "Scene"` 这类判断。
    /// </summary>
    public static FunctionKind ResolveKind(FunctionEntry function)
    {
        if (function.Kind != FunctionKind.Auto)
        {
            return function.Kind;
        }

        // 新版数据带 FunctionTypeIds 的 Type：**类型优先于代号**。
        // 这条是"代号可以随便改"的关键 —— 改了代号，行为仍然按类型走。
        var typeKind = FunctionTypeIds.ToKind(function.Type);
        if (typeKind != FunctionKind.Auto)
        {
            return typeKind;
        }

        if (IsChoiceFunctionTemplate(function))
        {
            return FunctionKind.Choice;
        }

        if (IsChapterJumpFunctionTemplate(function))
        {
            return FunctionKind.ChapterJump;
        }

        if (IsSegmentJumpFunctionTemplate(function))
        {
            return FunctionKind.SegmentJump;
        }

        if (IsSoundEffectFunctionTemplate(function))
        {
            return FunctionKind.AssetIndex;
        }

        if (IsBgmFunctionTemplate(function))
        {
            return FunctionKind.FixedBranch;
        }

        if (function.BranchMode == FunctionBranchMode.AssetIndex)
        {
            return FunctionKind.AssetIndex;
        }

        if (function.BranchMode == FunctionBranchMode.System)
        {
            return FunctionKind.System;
        }

        return function.Branches.Count > 0 || function.BranchMode == FunctionBranchMode.Fixed
            ? FunctionKind.FixedBranch
            : FunctionKind.Value;
    }

    /// <summary>种类 → 旧的分支模式（UI / 序列化仍然看 BranchMode，映射只此一份）。</summary>
    public static FunctionBranchMode ToBranchMode(FunctionKind kind)
    {
        return kind switch
        {
            FunctionKind.Choice or FunctionKind.ChapterJump or FunctionKind.SegmentJump or FunctionKind.System
                => FunctionBranchMode.System,
            FunctionKind.AssetIndex => FunctionBranchMode.AssetIndex,
            FunctionKind.FixedBranch => FunctionBranchMode.Fixed,
            _ => FunctionBranchMode.None
        };
    }

    public static FunctionEntry CreateChoiceFunctionTemplate()
    {
        return new FunctionEntry(ChoiceFunctionTemplateId, "创建触发选项", ChoiceFunctionTemplateIndicator, ChoiceFunctionCategory, [], "创建一组剧情选项，具体行为由项目函数决定。") { Kind = FunctionKind.Choice, BranchMode = FunctionBranchMode.System };
    }

    public static FunctionEntry CreateChapterJumpFunctionTemplate()
    {
        return new FunctionEntry(ChapterJumpFunctionTemplateId, "跳转章节", ChapterJumpFunctionTemplateIndicator, JumpFunctionCategory, [], "跳转到指定章节。") { Kind = FunctionKind.ChapterJump, BranchMode = FunctionBranchMode.System };
    }

    public static FunctionEntry CreateSegmentJumpFunctionTemplate()
    {
        return new FunctionEntry(SegmentJumpFunctionTemplateId, "跳转小节", SegmentJumpFunctionTemplateIndicator, JumpFunctionCategory, [], "跳转到当前章节的指定小节。") { Kind = FunctionKind.SegmentJump, BranchMode = FunctionBranchMode.System };
    }

    public static FunctionEntry CreateBgmFunctionTemplate()
    {
        return new FunctionEntry(BgmFunctionTemplateId, "BGM", "BGM", "音频", [], "开始或停止当前背景音乐.")
        {
            Kind = FunctionKind.FixedBranch,
            BranchMode = FunctionBranchMode.Fixed,
            Branches = [new FunctionBranch("Start", "开始"), new FunctionBranch("Stop", "停止")]
        };
    }

    public static bool IsChoiceFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, ChoiceFunctionTemplateId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, ChoiceFunctionTemplateIndicator, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsChapterJumpFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, ChapterJumpFunctionTemplateId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, ChapterJumpFunctionTemplateIndicator, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSegmentJumpFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, SegmentJumpFunctionTemplateId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, SegmentJumpFunctionTemplateIndicator, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsBgmFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, BgmFunctionTemplateId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, "BGM", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator, BgmFunctionTemplateIndicator, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 「播放一次性特殊音效」这一条内置函数：值形如 <c>Scene_3</c>，3 是**特殊音效列表**里的下标。
    ///
    /// 为什么要单认它：它是唯一一个 <see cref="FunctionBranchMode.AssetIndex"/> 且吃"音频素材下标"的
    /// 内置函数。别的自定义函数也可能被设成 AssetIndex，但它们的下标指向什么是用户自己的事 ——
    /// 不要拿特殊音效目录去猜。
    /// </summary>
    public static bool IsSoundEffectFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, "default-scene-sfx", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator.Trim(), "Scene", StringComparison.OrdinalIgnoreCase);
    }
}
