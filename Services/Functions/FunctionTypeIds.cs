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
    public const string ItemShow = "itemShow";
    public const string ItemOff = "itemOff";
    public const string Camera = "camera";

    public static string Resolve(FunctionEntry function)
    {
        var declared = function.Type?.Trim() ?? string.Empty;
        if (declared.Length > 0 &&
            !string.Equals(declared, Generic, StringComparison.OrdinalIgnoreCase))
        {
            // 已知类型统一成稳定写法；未知类型原样保留，避免旧版本把新版本的类型标识写丢。
            return IsKnown(declared) ? Normalize(declared) : declared;
        }

        // 这三类不是靠 Kind 区分的，历史数据只能按主代号认一次；读出后写实到 Type，
        // 之后主代号再改也能按 Type 认回来。
        if (StoryFunctionService.IsItemShowFunctionTemplate(function))
        {
            return ItemShow;
        }

        if (StoryFunctionService.IsItemOffFunctionTemplate(function))
        {
            return ItemOff;
        }

        if (StoryFunctionService.IsCameraFunctionTemplate(function))
        {
            return Camera;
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
        return Normalize(type) switch
        {
            Bgm => "BGM",
            Scene => "特殊音效",
            Video => "播放视频",
            Choice => "选项",
            ChapterJump => "章节跳转",
            SegmentJump => "小节跳转",
            System => "系统内置",
            ItemShow => "显示道具",
            ItemOff => "关闭道具图显示",
            Camera => "运镜",
            _ => "普通函数"
        };
    }

    public static bool IsKnown(string type)
    {
        return !string.IsNullOrWhiteSpace(type) &&
            (string.Equals(type.Trim(), Generic, StringComparison.OrdinalIgnoreCase) ||
             Normalize(type) != Generic);
    }

    public static string Normalize(string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return Generic;
        }

        return type.Trim().ToLowerInvariant() switch
        {
            "bgm" => Bgm,
            "scene" => Scene,
            "video" => Video,
            "choice" => Choice,
            "chapterjump" => ChapterJump,
            "segmentjump" => SegmentJump,
            "system" => System,
            "itemshow" => ItemShow,
            "itemoff" => ItemOff,
            "camera" => Camera,
            _ => Generic
        };
    }

    public static FunctionKind ToKind(string? type)
    {
        return Normalize(type) switch
        {
            Bgm => FunctionKind.FixedBranch,
            Scene => FunctionKind.AssetIndex,
            Video => FunctionKind.AssetIndex,
            Choice => FunctionKind.Choice,
            ChapterJump => FunctionKind.ChapterJump,
            SegmentJump => FunctionKind.SegmentJump,
            System => FunctionKind.System,
            // 道具/运镜的 Type 用来记身份，取值形态仍由 BranchMode/Kind 决定。
            _ => FunctionKind.Auto
        };
    }

}
