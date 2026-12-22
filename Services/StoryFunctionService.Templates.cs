using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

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
    public const string BackgroundTransitionFunctionTemplateId = "default-bglerp-mode";
    public const string BackgroundTransitionFunctionTemplateIndicator = "BGLerpMode";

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

        // 数值取值（2026-12-12）：值 = 代号_数字，数字由人填。
        // 必须排在"有分支 → FixedBranch"之前 —— 它本来就不该有分支表。
        if (function.BranchMode == FunctionBranchMode.Numeric)
        {
            return FunctionKind.Numeric;
        }

        // 文本取值：值 = 代号_文本（Flag_QuestStarted 这种）。
        if (function.BranchMode == FunctionBranchMode.Text)
        {
            return FunctionKind.Text;
        }

        // 开关取值：值 = 代号_ON / 代号_OFF。
        if (function.BranchMode == FunctionBranchMode.Toggle)
        {
            return FunctionKind.Toggle;
        }

        if (function.BranchMode == FunctionBranchMode.System)
        {
            return FunctionKind.System;
        }

        return function.Branches.Count > 0 || function.BranchMode == FunctionBranchMode.Fixed
            ? FunctionKind.FixedBranch
            : FunctionKind.Value;
    }

    /// <summary>
    /// 切换这条函数的**取值样式**，并把当前样式的配套数据收进
    /// <see cref="FunctionEntry.StylePayloads"/>（2026-12-12）。
    ///
    /// <para>用户口径：「切回来的时候，数据也要在」。所以这里不做"清空"，只做"搬家"：
    /// 离开分支列表时把 <see cref="FunctionEntry.Branches"/> 存进负载，
    /// 切回分支列表时再原样取回来；其它样式的负载一概不动，切多少次都不会互相覆盖。</para>
    ///
    /// <para>⚠️ 生效的仍然只有 <see cref="FunctionEntry.BranchMode"/> + <see cref="FunctionEntry.Branches"/>，
    /// 负载只是保险柜。</para>
    /// </summary>
    public static FunctionEntry SwitchValueStyle(FunctionEntry entry, FunctionBranchMode target)
    {
        var payloads = entry.StylePayloads.Select(payload => payload with { }).ToList();

        // ① 离开「分支列表」时先存一份（只有它真有负载）。
        if (entry.BranchMode == FunctionBranchMode.Fixed && entry.Branches.Count > 0)
        {
            payloads.RemoveAll(payload => string.Equals(
                payload.Style,
                nameof(FunctionBranchMode.Fixed),
                StringComparison.OrdinalIgnoreCase));
            payloads.Add(new FunctionStylePayload(
                nameof(FunctionBranchMode.Fixed),
                entry.Branches.Select(branch => branch with { }).ToList()));
        }

        // ② 进「分支列表」时取回那份并**消费掉**（它已经生效了，留着会和当前数据打架）。
        //
        // ⚠️ 顺序不能反：先按目标样式过滤负载再读，就会把要取的那份提前删掉 —— 切回来永远是空的。
        var branches = new List<FunctionBranch>();
        if (target == FunctionBranchMode.Fixed)
        {
            var storedIndex = payloads.FindIndex(payload => string.Equals(
                payload.Style,
                nameof(FunctionBranchMode.Fixed),
                StringComparison.OrdinalIgnoreCase));
            if (storedIndex >= 0)
            {
                branches = payloads[storedIndex].Branches.Select(branch => branch with { }).ToList();
                payloads.RemoveAt(storedIndex);
            }
        }

        return entry with
        {
            BranchMode = target,
            Branches = branches,
            StylePayloads = payloads,
            Kind = FunctionKind.Auto
        };
    }

    /// <summary>
    /// 把旧版单份暂存（<see cref="FunctionEntry.StashedBranches"/>）搬进
    /// <see cref="FunctionEntry.StylePayloads"/>。返回搬完的负载；旧字段由调用方置空。
    /// </summary>
    public static List<FunctionStylePayload> MigrateStashedBranches(FunctionEntry entry)
    {
        if (entry.StashedBranches is not { Count: > 0 } legacy)
        {
            return entry.StylePayloads;
        }

        if (entry.StylePayloads.Any(payload =>
                string.Equals(payload.Style, nameof(FunctionBranchMode.Fixed), StringComparison.OrdinalIgnoreCase)))
        {
            return entry.StylePayloads;
        }

        return entry.StylePayloads
            .Append(new FunctionStylePayload(nameof(FunctionBranchMode.Fixed), legacy.ToList()))
            .ToList();
    }

    /// <summary>种类 → 旧的分支模式（UI / 序列化仍然看 BranchMode，映射只此一份）。</summary>
    public static FunctionBranchMode ToBranchMode(FunctionKind kind)
    {
        return kind switch
        {
            FunctionKind.Choice or FunctionKind.ChapterJump or FunctionKind.SegmentJump or FunctionKind.System
                => FunctionBranchMode.System,
            FunctionKind.AssetIndex => FunctionBranchMode.AssetIndex,
            FunctionKind.Numeric => FunctionBranchMode.Numeric,
            FunctionKind.Text => FunctionBranchMode.Text,
            FunctionKind.Toggle => FunctionBranchMode.Toggle,
            FunctionKind.FixedBranch => FunctionBranchMode.Fixed,
            _ => FunctionBranchMode.None
        };
    }

    /// <summary>
    /// 程序语义相关的取值：BGM「开始 / 停止」、背景转场前缀。
    ///
    /// 这些值**不是**普通分支 —— 工具自己的行为（BGM 是否暂停、转场模式）依赖它们。
    /// 主代号和分支代号现在都可以改，所以只能从函数卡里现算，不能写死字面量。
    /// </summary>
    public static StoryFunctionSemantics ResolveSemantics(IReadOnlyList<FunctionEntry> functions)
    {
        var start = StoryFunctionSemantics.Default.BgmStartValue;
        var stop = StoryFunctionSemantics.Default.BgmStopValue;
        var transition = StoryFunctionSemantics.Default.TransitionIndicator;
        var video = StoryFunctionSemantics.Default.VideoIndicator;
        // 道具图开关：主代号决定取值前缀，两个都是"预览要照着显示/隐藏"的东西。
        var itemShow = StoryFunctionSemantics.Default.ItemShowIndicator;
        var itemOff = StoryFunctionSemantics.Default.ItemOffValue;
        // 特效开关：VFXON_x / VFXOFF_x —— 「持续中函数」要按这两个前缀判断谁还挂着。
        var vfxOn = StoryFunctionSemantics.Default.VfxOnIndicator;
        var vfxOff = StoryFunctionSemantics.Default.VfxOffIndicator;
        foreach (var function in functions)
        {
            if (IsItemShowFunctionTemplate(function))
            {
                itemShow = function.Indicator.Trim();
            }
            else if (IsItemOffFunctionTemplate(function))
            {
                itemOff = function.Indicator.Trim();
            }
            else if (IsVfxOnFunctionTemplate(function))
            {
                vfxOn = function.Indicator.Trim();
            }
            else if (IsVfxOffFunctionTemplate(function))
            {
                vfxOff = function.Indicator.Trim();
            }
            else if (IsBgmFunctionTemplate(function))
            {
                var indicator = function.Indicator.Trim();
                // 有 Role 时以 Role 为准；老数据里没写 Role 的才继续按 Start / Stop 代号认。
                // 否则改名后的 Begin 会和新补出来的 Start 都算“开始”，排序后的 Start 反而覆盖用户选择。
                var hasStartRole = function.Branches.Any(branch =>
                    string.Equals(branch.Role?.Trim(), FunctionBranchRoles.Start, StringComparison.OrdinalIgnoreCase));
                var hasStopRole = function.Branches.Any(branch =>
                    string.Equals(branch.Role?.Trim(), FunctionBranchRoles.Stop, StringComparison.OrdinalIgnoreCase));
                foreach (var branch in function.Branches)
                {
                    var code = branch.Code.Trim();
                    var value = $"{indicator}_{code}";
                    var role = branch.Role?.Trim() ?? string.Empty;
                    var isStart = string.Equals(role, FunctionBranchRoles.Start, StringComparison.OrdinalIgnoreCase) ||
                        (role.Length == 0 && !hasStartRole && string.Equals(code, "Start", StringComparison.OrdinalIgnoreCase));
                    var isStop = string.Equals(role, FunctionBranchRoles.Stop, StringComparison.OrdinalIgnoreCase) ||
                        (role.Length == 0 && !hasStopRole && string.Equals(code, "Stop", StringComparison.OrdinalIgnoreCase));
                    if (isStart)
                    {
                        start = value;
                    }
                    else if (isStop)
                    {
                        stop = value;
                    }
                }
            }
            else if (IsBackgroundTransitionFunctionTemplate(function))
            {
                transition = function.Indicator.Trim();
            }
            else if (string.Equals(function.Id, "default-medplay", StringComparison.OrdinalIgnoreCase))
            {
                // 「播放视频」：取值 = 代号_视频下标（视频目录的顺序就是下标）。
                video = function.Indicator.Trim();
            }
        }

        return new StoryFunctionSemantics(start, stop, transition, video, itemShow, itemOff, vfxOn, vfxOff);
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
            Branches =
            [
                // 角色固定：代号改成 Begin 也仍然是"开始"。
                new FunctionBranch("Start", "开始", FunctionBranchRoles.Start),
                new FunctionBranch("Stop", "停止", FunctionBranchRoles.Stop)
            ]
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
    /// 这四条内置卡少了任何一条，函数选择或行为约定都会缺一块，读取时自动补回。
    /// 删除它们没有意义，详情页和右键菜单据此不提供删除。
    /// </summary>
    public static bool IsRequiredBuiltInFunction(FunctionEntry function)
    {
        return IsChoiceFunctionTemplate(function) ||
            IsChapterJumpFunctionTemplate(function) ||
            IsSegmentJumpFunctionTemplate(function) ||
            IsBgmFunctionTemplate(function);
    }

    /// <summary>
    /// 同一语义只允许一张函数卡（BGM / 特效开关 / 道具开关 / 运镜 / 音效 / 视频 / 选项 / 跳转）。
    /// 主代号可改后，旧代号会空出来；新建函数时靠这个键阻止出现第二张同类卡。
    /// </summary>
    public static string? GetExclusiveFunctionRole(FunctionEntry function)
    {
        if (IsChoiceFunctionTemplate(function)) return FunctionTypeIds.Choice;
        if (IsChapterJumpFunctionTemplate(function)) return FunctionTypeIds.ChapterJump;
        if (IsSegmentJumpFunctionTemplate(function)) return FunctionTypeIds.SegmentJump;
        if (IsBgmFunctionTemplate(function)) return FunctionTypeIds.Bgm;
        if (IsVfxOnFunctionTemplate(function)) return "vfxOn";
        if (IsVfxOffFunctionTemplate(function)) return "vfxOff";
        if (IsBackgroundTransitionFunctionTemplate(function)) return "backgroundTransition";
        if (IsSoundEffectFunctionTemplate(function)) return FunctionTypeIds.Scene;
        if (IsVideoFunctionTemplate(function)) return FunctionTypeIds.Video;
        if (IsItemShowFunctionTemplate(function)) return FunctionTypeIds.ItemShow;
        if (IsItemOffFunctionTemplate(function)) return FunctionTypeIds.ItemOff;
        return IsCameraFunctionTemplate(function) ? FunctionTypeIds.Camera : null;
    }

    /// <summary>
    /// 取值方式只对“用户自定义取值形状”的函数开放。
    /// 内置语义函数（BGM / VFX / 转场 / 道具 / 运镜）的取值形态是程序约定，
    /// 改成数值或文本会让对应的取值解析、配对同步或故事交互失效。
    /// </summary>
    public static bool CanChangeValueStyle(FunctionEntry function)
    {
        if (ResolveKind(function) is FunctionKind.Choice
            or FunctionKind.ChapterJump
            or FunctionKind.SegmentJump
            or FunctionKind.AssetIndex
            or FunctionKind.System)
        {
            return false;
        }

        return !IsBgmFunctionTemplate(function) &&
            !IsVfxOnFunctionTemplate(function) &&
            !IsVfxOffFunctionTemplate(function) &&
            !IsBackgroundTransitionFunctionTemplate(function) &&
            !IsItemShowFunctionTemplate(function) &&
            !IsItemOffFunctionTemplate(function) &&
            !IsCameraFunctionTemplate(function);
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

    /// <summary>
    /// 「播放视频」内置函数：取值 = <c>代号_n</c>，n 是**视频分类的顺序下标**（和特殊音效同一套思路）。
    /// 视频有名字、会增删换序，所以分支表不落在函数卡上，取值列表永远从素材目录现取。
    /// </summary>
    public static bool IsVideoFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, "default-medplay", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator.Trim(), "MedPlay", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 「背景切换模式」内置函数：分支代号就是转场模式号（0/1/2），
    /// 名字和剧情编辑器里 tips / 转场行显示的是同一份（见 <see cref="GetBackgroundTransitionModeRemark"/>）。
    /// </summary>
    public static bool IsBackgroundTransitionFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, BackgroundTransitionFunctionTemplateId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator.Trim(), BackgroundTransitionFunctionTemplateIndicator, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 「显示道具」函数：取值 = <c>ItemShow_道具图下标</c>，下标来自**道具图片**目录
    /// （<see cref="ImageSetService.GetFilePaths"/> 的顺序，和 <c>Item00_戒指.png</c> 的编号一致）。
    ///
    /// <para>它和「运镜」一样是用户手建的普通函数，没有内置 Id，所以读取时按主代号
    /// 先把 <see cref="FunctionTypeIds.ItemShow"/> 写实进 <see cref="FunctionEntry.Type"/>；
    /// 之后认 Type，主代号改名不会丢掉道具下标解析和开关互斥。
    /// 老数据还没写 Type 时仍按 <c>ItemShow</c> 兜一次。</para>
    /// </summary>
    public static bool IsItemShowFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(
                   FunctionTypeIds.Normalize(function.Type),
                   FunctionTypeIds.ItemShow,
                   StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator.Trim(), "ItemShow", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 「关闭道具图显示」函数：取值就是主代号本身，**不带后缀**（一个开关，没有参数）。
    ///
    /// <para>它和 <see cref="IsItemShowFunctionTemplate"/> 是<b>互斥的一对</b>：
    /// 同一句里两个都写没有意义，写后面那个才是最终状态。互斥由编辑侧保证
    /// （<c>ApplyStoryItemToggleExclusion</c>），这里只负责认出它们是这一类。</para>
    /// </summary>
    public static bool IsItemOffFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(
                   FunctionTypeIds.Normalize(function.Type),
                   FunctionTypeIds.ItemOff,
                   StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator.Trim(), "ItemOFF", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 「开启指定特效」/「关闭指定特效」是**同一批特效的两个方向**（2026-12-06）。
    ///
    /// <para>⚠️ 这两张卡各自存了一份分支表，而它们描述的其实是同一份清单 ——
    /// 于是必然不同步：老数据里 <c>VFXOFF</c> 只有 9 条（缺 ChromaGlitch / WaterOnce），
    /// 备注还全是空的，用户在「关闭指定特效」里看到的就是一列裸英文代号。
    /// 现在 <c>VFXOFF</c> 的分支表**跟随** <c>VFXON</c>（见
    /// <see cref="SyncVfxOffBranches"/>），不再单独维护。</para>
    /// </summary>
    public static bool IsVfxOnFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, "default-vfx-on", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator.Trim(), "VFXON", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc cref="IsVfxOnFunctionTemplate"/>
    public static bool IsVfxOffFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(function.Id, "default-vfx-off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator.Trim(), "VFXOFF", StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- 运镜（CM）----------------
    //
    // 用户 2026-12-15 的口径：运镜基本没有复用，按**章节**分类最顺手 ——
    // 分支代号 = 章节短码 + c + 序号（M1c1 = 第一章第 1 个运镜），
    // 没有章节前缀的是「通用运镜」（KeyTime / NoCM 这种跨章控制）。
    // 剧情编辑器里只列**当前章节 + 通用**；勾「反向播放」时值后面加 B（M1c1B），
    // B 不是分支，是那个分支的反向标记 —— 这样反向不用再复制一份分支。

    /// <summary>
    /// 「运镜」函数卡：新数据按 <see cref="FunctionTypeIds.Camera"/> 认，老数据按主代号 CM 认。
    /// 读取时会先把 Type 写实，之后主代号改名既不影响章节筛选，也不影响反向值迁移。
    /// </summary>
    public static bool IsCameraFunctionTemplate(FunctionEntry function)
    {
        return string.Equals(
                   FunctionTypeIds.Normalize(function.Type),
                   FunctionTypeIds.Camera,
                   StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function.Indicator.Trim(), "CM", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 运镜「反向播放」的取值：<c>CM_M1c1B</c>。
    ///
    /// <para>末尾的 B 不是分支，是那个分支的反向标记；只有**去掉 B 之后能对上已登记分支**才算，
    /// 免得把碰巧以 B 结尾的自定义值误判成反向。</para>
    /// </summary>
    public static bool TryParseCameraReverseValue(FunctionEntry function, string functionValue, out string branchCode)
    {
        branchCode = string.Empty;
        if (!IsCameraFunctionTemplate(function))
        {
            return false;
        }

        var value = functionValue.Trim();
        var indicator = function.Indicator.Trim();
        var prefix = $"{indicator}_";
        if (indicator.Length == 0 || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = value[prefix.Length..];
        if (suffix.Length < 2 || suffix[^1] is not ('B' or 'b'))
        {
            return false;
        }

        var baseCode = suffix[..^1];
        if (!function.Branches.Any(branch =>
                string.Equals(branch.Code, baseCode, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        branchCode = baseCode;
        return true;
    }

    /// <summary>
    /// 章节短码：<c>WHK-M1-00 → M1</c>（去掉项目代号和末尾小节号）。
    /// 运镜分支的代号前缀用它，别让用户手打 —— 手打迟早和章节对不上。
    /// </summary>
    public static string GetChapterShortCode(ChapterInfo chapter, string? projectCode)
    {
        var baseCode = RemoveProjectCodePrefix(
            StoryCsvService.RemoveChapterSectionSuffix(chapter.Code),
            projectCode);
        // 项目代号没配置时 RemoveProjectCodePrefix 会原样返回（WHK-M1）：取最后一段，
        // 免得生成 WHK-M1c1 这种带项目名的代号。
        var separator = baseCode.LastIndexOf('-');
        return separator >= 0 && separator < baseCode.Length - 1 ? baseCode[(separator + 1)..] : baseCode;
    }

    /// <summary>
    /// 运镜分支的初始代号：<c>{章节短码}c{序号}</c>，序号 = 该章已有最大 + 1。
    /// **不复用空号**：删掉 M1c3 之后再建应该是 M1c4 —— 老剧情里可能还写着 M1c3。
    /// </summary>
    public static string BuildCameraBranchCode(IReadOnlyList<FunctionBranch> branches, string chapterShortCode)
    {
        var prefix = $"{chapterShortCode.Trim()}c";
        var max = 0;
        foreach (var branch in branches)
        {
            var code = branch.Code.Trim();
            if (!code.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var digits = code[prefix.Length..];
            if (digits.Length > 0 &&
                int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
                number > max)
            {
                max = number;
            }
        }

        return $"{prefix}{max + 1}";
    }

    /// <summary>
    /// 给 BGM 补开始/停止分支的语义角色。已有同名代号但没有 Role 的老数据，直接补 Role；
    /// 用户把 Start 改名成 Begin（或删掉 Start 后重建）时，只按 Role 判断缺不缺，
    /// 不会因为代号不叫 Start 就再补一条 Start 分支把用户的设置顶掉。
    /// </summary>
    public static List<FunctionBranch> EnsureBgmBranchRoles(IReadOnlyList<FunctionBranch> branches)
    {
        var result = branches.ToList();
        // 旧版本改名后会再补一条 Start/Stop 并带上同样的 Role。保留用户改名的那条，
        // 把补出来的默认代号那条的 Role 清掉，避免两条都算“开始/停止”。
        ClearShadowedRole(FunctionBranchRoles.Start, "Start");
        ClearShadowedRole(FunctionBranchRoles.Stop, "Stop");
        EnsureRole(FunctionBranchRoles.Start, "Start", "开始");
        EnsureRole(FunctionBranchRoles.Stop, "Stop", "停止");

        void ClearShadowedRole(string role, string defaultCode)
        {
            if (!result.Any(branch =>
                    string.Equals(branch.Role?.Trim(), role, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(branch.Code, defaultCode, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            for (var index = 0; index < result.Count; index++)
            {
                if (string.Equals(result[index].Role?.Trim(), role, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(result[index].Code, defaultCode, StringComparison.OrdinalIgnoreCase))
                {
                    result[index] = result[index] with { Role = string.Empty };
                }
            }
        }

        void EnsureRole(string role, string defaultCode, string defaultRemark)
        {
            if (result.Any(branch =>
                    string.Equals(branch.Role?.Trim(), role, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var legacyIndex = result.FindIndex(branch =>
                string.IsNullOrWhiteSpace(branch.Role) &&
                string.Equals(branch.Code, defaultCode, StringComparison.OrdinalIgnoreCase));
            if (legacyIndex >= 0)
            {
                result[legacyIndex] = result[legacyIndex] with { Role = role };
                return;
            }

            result.Add(new FunctionBranch(defaultCode, defaultRemark, role));
        }

        return result;
    }

    /// <summary>
    /// 把「关闭指定特效」的分支表同步成「开启指定特效」那份 —— **它只读，不单独维护**。
    ///
    /// <para>用户口径（2026-12-06）：「关闭特效的列表不允许更改，只能做只读，
    /// 因为他的列表是和开启特效的是同步的」。所以这里挂进函数目录归一化：
    /// 每次读函数表都对齐一次，用户在素材库里改了也会被覆盖回来。</para>
    /// </summary>
    /// <returns>是否改动了任何一张卡（调用方据此决定要不要写盘）。</returns>
    public static bool SyncVfxOffBranches(List<FunctionEntry> functions)
    {
        var onIndex = functions.FindIndex(IsVfxOnFunctionTemplate);
        var offIndex = functions.FindIndex(IsVfxOffFunctionTemplate);
        if (onIndex < 0 || offIndex < 0)
        {
            return false;
        }

        var source = functions[onIndex].Branches
            // 「有没有对应的关闭」= false 的分支不同步过去（2026-12-13）：
            // WaterOnce 这种一次性特效播完就没了，给 VFXOFF 里留一个同名的关闭只会让人以为能关。
            .Where(branch => branch.HasClose)
            .ToList();
        var target = functions[offIndex];
        if (source.SequenceEqual(target.Branches))
        {
            return false;
        }

        // record 的 with 复制出独立实例：别让两张卡共享同一个 List 引用。
        functions[offIndex] = target with { Branches = source.Select(branch => branch with { }).ToList() };
        return true;
    }

    /// <summary>
    /// 分支代号 → 转场模式名。只认 0/1/2 —— 别的代号不是转场模式，别硬套一个名字上去。
    /// </summary>
    public static bool TryGetTransitionBranchRemark(string code, out string remark)
    {
        if (int.TryParse(code.Trim(), out var mode) && mode is >= 0 and <= 2)
        {
            remark = GetBackgroundTransitionModeRemark(mode);
            return true;
        }

        remark = string.Empty;
        return false;
    }

    /// <summary>
    /// 给「背景切换模式」的分支补默认备注（**只补空的**，用户写过的一律不动）。
    ///
    /// 【为什么要补】内置模板里这三个分支本来就有名字（游戏入场黑屏 / 正常黑屏转场 / 背景图渐变过渡），
    /// 但老数据、以及从备份恢复出来的函数文件里备注是空的，卡片上只剩 0 / 1 / 2，
    /// 还得回剧情编辑器看 tips 才知道是哪一种（用户 2026-11-25 提的）。
    /// 这段挂在目录归一化里，每次读函数表都会跑一次，静默修好旧数据。
    /// </summary>
    public static List<FunctionBranch> FillBackgroundTransitionBranchRemarks(IReadOnlyList<FunctionBranch> branches)
    {
        return branches
            .Select(branch => string.IsNullOrWhiteSpace(branch.Remark) &&
                              TryGetTransitionBranchRemark(branch.Code, out var remark)
                ? branch with { Remark = remark }
                : branch)
            .ToList();
    }
}
