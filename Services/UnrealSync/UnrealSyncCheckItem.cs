using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>提醒：能同步，但结果可能不是你要的。</summary>
internal enum UnrealSyncCheckSeverity
{
    /// <summary>拦路：这一项不过，同步按钮是灰的。</summary>
    Error,

    /// <summary>提醒：能同步，但结果可能不是你要的。</summary>
    Warning,
}

/// <summary>
/// 这一项如果"可更换"，换的是什么。
///
/// 检测层现在整行都是按钮：引擎 / 工程点一下是重选引擎文件夹 / .uproject
/// （不是"去 Unreal 里建一个"能解决的），
/// 其余各项（目录、资产）按零境的做法，点一下把正确名字复制走，去 Unreal 里建。
/// </summary>
internal enum UnrealSyncCheckReplaceTarget
{
    /// <summary>不可更换：点一下复制正确名称。</summary>
    None,

    /// <summary>换引擎（选引擎文件夹；老绑定里写 UnrealEditor.exe / UnrealEditor-Cmd.exe 也认）。</summary>
    Engine,

    /// <summary>换工程（选 .uproject）。</summary>
    Project,
}

/// <summary>
/// 这一项查的是什么。**只影响"合规时那句话怎么说"** ——
/// 目录说"目录已经存在。"、资产报类型、文件说"已找到。"，
/// 三类混着用同一句话读起来会很别扭。
/// </summary>
internal enum UnrealSyncCheckKind
{
    /// <summary>目录。</summary>
    Directory,

    /// <summary>资产（.uasset），有类型可言。</summary>
    Asset,

    /// <summary>普通文件（引擎可执行、.uproject、.git 之类）。</summary>
    File,
}

/// <summary>
/// 一条检测项。字段与派生属性都照零境的 <c>UnrealPublishFoundationCheckItem</c> 来。
///
/// 【为什么四个字段都要留着】
/// 我上一版把「期望路径 / 实际路径 / 期望类型 / 实际类型」压成了「路径 + 一句说明」，
/// 理由是"合规时期望等于实际、显示两遍很啰嗦"。那个理由只在**目录**这一类上成立：
/// 资产那一类恰恰要靠类型说话 ——「期望 WidgetBlueprint，实际是 Blueprint」，
/// 这条信息一压就没了，而它正是最难查的那类错。
///
/// 【显示逻辑为什么写在模型里】
/// 界面上那颗整行按钮的文字（名称 / 类型 / 位置）、点一下干什么、以及 ToolTip 里的细节，
/// 都是从这几个字段**派生**出来的。放在模型里，界面就只是绑定，不用在 XAML 或 VM 里各算一遍。
/// </summary>
/// <param name="DisplayName">给人看的名字，例如「角色 Item」「背景图目录」。</param>
/// <param name="ExpectedPath">它**应该**在哪：磁盘路径，或 <c>/Game/...</c> 对象路径。</param>
/// <param name="ActualPath">实际找到在哪；没找到就是空串。</param>
/// <param name="IsCompliant">合不合规。</param>
/// <param name="Problem">不合规的原因（「类型不对」「缺少 CharVoice」）；合规时为空串。</param>
/// <param name="ExpectedType">期望的资产类型（Blueprint / WidgetBlueprint / DataTable…）；目录类为空。</param>
/// <param name="ActualType">从磁盘读到的类型；**读不到就是空串，一律当"不判"**。</param>
/// <param name="Severity">不合规时算拦路还是提醒。</param>
/// <param name="ReplaceTarget">可更换时换什么；见 <see cref="UnrealSyncCheckReplaceTarget"/>。</param>
/// <param name="Kind">查的是目录 / 资产 / 文件；见 <see cref="UnrealSyncCheckKind"/>。</param>
/// <param name="DetailOverride">
/// 覆盖说明那句话（旧卡片的第三行，现在挂在 ToolTip 上）。空着就走 <see cref="DetailText"/> 的默认算法 ——
/// **只有"默认算法说不出那件事"的时候才用它**。
/// （第一个用它的是引擎那一项：你选引擎文件夹时，工具实际用的是
/// Engine/Binaries/Win64 下的 UnrealEditor-Cmd.exe，这件事默认算法表达不出来。）
/// </param>
/// <param name="FullPath">
/// 给人看的**完整磁盘路径**（右侧值）。目录 / 资产在 ExpectedPath 里存的是相对路径或
/// <c>/Game</c> 对象路径，拼不出完整路径，所以由检测那边算好塞进来；
/// 其余项（引擎、.uproject、Content 等）ExpectedPath 本身已经是完整路径，空着即可。
/// </param>
/// <param name="TypeLabelOverride">
/// 覆盖第二行的类型标识。默认按 <see cref="Kind"/> 走（文件夹 / 文件 / 资产 · X）；
/// 引擎（EXE）、工程（uproject）、蓝图（蓝图）这几项要和默认说法不一样，就传这个。
/// </param>
internal sealed record UnrealSyncCheckItem(
    string DisplayName,
    string ExpectedPath,
    string ActualPath,
    bool IsCompliant,
    string Problem = "",
    string ExpectedType = "",
    string ActualType = "",
    UnrealSyncCheckSeverity Severity = UnrealSyncCheckSeverity.Error,
    UnrealSyncCheckReplaceTarget ReplaceTarget = UnrealSyncCheckReplaceTarget.None,
    UnrealSyncCheckKind Kind = UnrealSyncCheckKind.Directory,
    string DetailOverride = "",
    string FullPath = "",
    string TypeLabelOverride = "")
{
    /// <summary>右侧那两个字。不合规时直接显示原因，比"不合规"三个字有用。</summary>
    public string StatusText =>
        IsCompliant ? "合规" : string.IsNullOrWhiteSpace(Problem) ? "不合规" : Problem;

    /// <summary>
    /// 整行按钮右侧显示的位置：有完整磁盘路径就用它，否则退回 <see cref="ExpectedPath"/>。
    ///
    /// 【为什么给完整路径】同步台的横向空间够，素材总目录 / 背景图这些原本只写相对路径，
    /// 看的人还得自己拼上工程目录；现在直接给 <c>D:\...\Content\...</c>。
    /// </summary>
    public string DisplayPath => string.IsNullOrWhiteSpace(FullPath) ? ExpectedPath : FullPath;

    /// <summary>
    /// 整行按钮的第二行：**类型标识**（文件夹 / 文件 / 资产 · WidgetBlueprint）。
    ///
    /// 【为什么给文件夹也写】以前只有资产在第二行带了「类型 X」，文件夹那行只写了路径，
    /// 看上去像"文件夹没类型"。这里把三类都点名，用户一眼知道这是要建目录还是建资产。
    /// 资产用**期望类型**（Unreal 报的类名），实际类型对不上时右侧值会染红。
    /// </summary>
    public string TypeLabel => !string.IsNullOrWhiteSpace(TypeLabelOverride)
        ? TypeLabelOverride
        : Kind switch
        {
            UnrealSyncCheckKind.Asset => string.IsNullOrWhiteSpace(ExpectedType)
                ? "资产"
                : $"资产 · {ExpectedType}",
            UnrealSyncCheckKind.File => "文件",
            _ => "文件夹",
        };

    /// <summary>
    /// **复制用的「正确名称」** —— 这是整张卡点击后复制的东西。
    ///
    /// 它不是路径，是**叶子名字**：从
    /// <c>/Game/GameActor2D/Misaka/Misaka_AnimBP.Misaka_AnimBP</c>
    /// 里取 <c>Misaka_AnimBP</c>（再把包内名那段 <c>.Misaka_AnimBP</c> 去掉）。
    ///
    /// 因为用户拿它是去 Unreal 里**新建**资产 —— 新建对话框里填的就是这个名字，
    /// 路径由他所在的那个目录决定。复制一整条路径粘进去是建不出来的
    /// （我第一版就是复制路径，等于这个功能白做）。
    /// </summary>
    public string CorrectName
    {
        get
        {
            var leaf = ExpectedPath.TrimEnd('/').Split('/').LastOrDefault() ?? string.Empty;
            var dotIndex = leaf.IndexOf('.', StringComparison.Ordinal);
            return dotIndex > 0 ? leaf[..dotIndex] : leaf;
        }
    }

    /// <summary>
    /// 它**建在哪个文件夹**。
    ///
    /// 为什么要单独拆出来：对象路径 <c>/Game/A/B/C.C</c> 里包名和资产名是重复的，
    /// 连成一串 <c>…/ExcelTexts/ExsIndexMap.ExsIndexMap</c> 看起来就像
    /// "ExcelTexts 下有个 ExsIndexMap 文件夹，里面装着 ExsIndexMap" —— **很容易看错**。
    /// 2026-10-12 实测：人就是照那行理解的，结果在 ExcelTexts 下多建了一层
    /// ExIndexMap 文件夹，然后对着"资产不存在"发愣。
    ///
    /// 所以界面上要把"文件夹"和"名字"分开写，而不是把对象路径原样甩出去。
    /// 目录类没有"名字"，返回它自己的路径。
    /// </summary>
    public string FolderPath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ExpectedPath))
            {
                return string.Empty;
            }

            var text = ExpectedPath.Replace('\\', '/').TrimEnd('/');
            if (Kind != UnrealSyncCheckKind.Asset)
            {
                return text;
            }

            // 去掉包内名那段（最后一个点之后），再去掉资产名那一段，剩下的就是文件夹。
            var dotIndex = text.IndexOf('.', StringComparison.Ordinal);
            if (dotIndex > 0)
            {
                text = text[..dotIndex];
            }

            var slashIndex = text.LastIndexOf('/');
            return slashIndex > 0 ? text[..slashIndex] : string.Empty;
        }
    }

    /// <summary>
    /// 悬停提示里的期望摘要（原卡片的第二行）。
    ///
    /// 资产类**必须拆成"建在 / 名称"** —— 直接甩对象路径就是上面
    /// <see cref="FolderPath"/> 说的那个坑。目录和文件照原样显示路径就够了。
    /// 期望类型按需附在后面，规则见实现里那段注释（合规时 DetailText 已经报了类型，不重复）。
    /// </summary>
    public string ExpectedSummaryText
    {
        get
        {
            if (Kind != UnrealSyncCheckKind.Asset)
            {
                return ExpectedPath;
            }

            var folder = FolderPath;
            var summary = string.IsNullOrWhiteSpace(folder)
                ? $"名称 {CorrectName}"
                : $"建在 {folder} · 名称 {CorrectName}";
            // 期望类型只在**DetailText 没说类型**的时候才跟在后面：
            //   · 合规且类型读到了 → DetailText 就是「资产类型：X」，再说一遍是重复（用户 2026-10-16 指出的）；
            //   · 不合规（尤其"类型不对"）→ DetailText 报的是**实际**类型，期望值必须留在这儿，
            //     否则最难看懂的那类错（期望 WidgetBlueprint / 实际 Blueprint）就没有对照了。
            if (IsCompliant && !string.IsNullOrWhiteSpace(ActualType))
            {
                return summary;
            }

            return string.IsNullOrWhiteSpace(ExpectedType) ? summary : $"{summary} · 类型 {ExpectedType}";
        }
    }

    /// <summary>
    /// 悬停提示里的说明（原卡片的第三行）：**查到了什么**（合规）或**哪里不对**（不合规）。
    ///
    /// 合规的资产报类型、合规的目录报"目录已经存在。"、合规的文件报"已找到。" ——
    /// 资产那句让你一眼看出"它确实是我要的那种资产"，另外两句只是确认在。
    /// 读不到类型时退成"资产已经存在。"，不会显示成一句空话。
    /// </summary>
    public string DetailText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(DetailOverride))
            {
                return DetailOverride;
            }

            if (IsCompliant)
            {
                return Kind switch
                {
                    UnrealSyncCheckKind.Directory => "目录已经存在。",
                    UnrealSyncCheckKind.File => "已找到。",
                    _ => string.IsNullOrWhiteSpace(ActualType) ? "资产已经存在。" : $"资产类型：{ActualType}",
                };
            }

            if (string.IsNullOrWhiteSpace(ActualPath))
            {
                // 按类别说人话：引擎那一项原来也跟着说"未找到对应目录或资产"，
                // 可它既不是目录也不是资产，读起来很别扭。
                return Kind switch
                {
                    UnrealSyncCheckKind.File => "没找到这个文件。",
                    UnrealSyncCheckKind.Asset => "未找到对应资产。",
                    _ => "未找到对应目录。",
                };
            }

            return string.IsNullOrWhiteSpace(ActualType)
                ? $"当前位于：{ActualPath}"
                : $"当前位于：{ActualPath}；类型：{ActualType}";
        }
    }
}

/// <summary>同步台配置（预检）的结果。</summary>
internal sealed record UnrealSyncPreflightResult(
    bool CanSync,
    IReadOnlyList<UnrealSyncCheckItem> Items);
