using System;

namespace GalExcleTools.Services;

/// <summary>
/// 函数类型的稳定字符串。**不要**用 <see cref="FunctionKind"/> 的数字当持久化标识：
/// 数字会随枚举顺序变化，字符串不会。每个类型在 <c>FunctionDefinitionRegistry</c> 里
/// 对应一个定义（字段锁定规则、编辑组件、取值校验）。
/// </summary>
internal static class FunctionTypeIds
{
    public const string Generic = "generic";
    public const string Bgm = "bgm";
    public const string Scene = "scene";
    public const string Video = "video";
    public const string Choice = "choice";
    public const string ChapterJump = "chapterJump";
    public const string SegmentJump = "segmentJump";
    public const string System = "system";

    public static string Resolve(FunctionEntry function)
    {
        if (!string.IsNullOrWhiteSpace(function.Type) &&
            !string.Equals(function.Type, Generic, StringComparison.OrdinalIgnoreCase))
        {
            return function.Type;
        }

        var kind = function.Kind == FunctionKind.Auto
            ? StoryFunctionService.ResolveKind(function)
            : function.Kind;
        return FromKind(kind, function);
    }

    public static string FromKind(FunctionKind kind, FunctionEntry function)
    {
        return kind switch
        {
            FunctionKind.Choice => Choice,
            FunctionKind.ChapterJump => ChapterJump,
            FunctionKind.SegmentJump => SegmentJump,
            FunctionKind.AssetIndex => StoryFunctionService.IsVideoFunctionTemplate(function) ? Video : Scene,
            FunctionKind.System => System,
            FunctionKind.FixedBranch when StoryFunctionService.IsBgmFunctionTemplate(function) => Bgm,
            _ => Generic
        };
    }

    public static string DisplayName(string type)
    {
        return type switch
        {
            Bgm => "BGM",
            Scene => "特殊音效",
            Video => "播放视频",
            Choice => "选项",
            ChapterJump => "章节跳转",
            SegmentJump => "小节跳转",
            System => "系统内置",
            _ => "普通函数"
        };
    }

    public static bool IsKnown(string type)
    {
        return type is Bgm or Scene or Video or Choice or ChapterJump or SegmentJump or System or Generic;
    }

    public static string Normalize(string? type)
    {
        return string.IsNullOrWhiteSpace(type) || !IsKnown(type)
            ? Generic
            : type.Trim();
    }

    public static FunctionKind ToKind(string type)
    {
        return type switch
        {
            Bgm => FunctionKind.FixedBranch,
            Scene => FunctionKind.AssetIndex,
            Video => FunctionKind.AssetIndex,
            Choice => FunctionKind.Choice,
            ChapterJump => FunctionKind.ChapterJump,
            SegmentJump => FunctionKind.SegmentJump,
            System => FunctionKind.System,
            _ => FunctionKind.Auto
        };
    }

    public static string KeyOf(FunctionEntry function)
    {
        return string.IsNullOrWhiteSpace(function.Id)
            ? function.Indicator
            : function.Id;
    }

    public static bool SameIdentity(FunctionEntry left, FunctionEntry right)
    {
        return string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase);
    }
}
