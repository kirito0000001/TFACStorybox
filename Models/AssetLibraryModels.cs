using System;
using System.Collections.Generic;
using GalExcleTools.Services;

namespace GalExcleTools;

internal sealed record AssetLibraryInfo(
    string Name,
    string FolderName,
    string Path,
    string? ThumbnailPath,
    bool IsPortraitPreviewEnabled,
    DateTime LastEditedAt)
{
    /// <summary>
    /// 这个素材库**归属的项目**路径（项目自包含改造）。
    ///
    /// 【为什么放在这里，而不是另开一个参数到处传】
    /// 全项目有 100 多处用 <c>GetBackgroundFolderPath(assetLibrary)</c> 这类 getter
    /// 拼素材路径。要切换到新结构 <c>&lt;项目&gt;/Assets/&lt;分类&gt;</c>，
    /// 逐个调用点改是 100 多处改动；把「我属于哪个项目」挂在这个对象上，
    /// 让 getter 自己决定走新结构还是老结构，**调用点一个都不用动**。
    ///
    /// 为空 = 老结构（独立素材库目录），此时 getter 行为与改造前完全一致。
    /// 由 <see cref="Services.ProjectWorkspaceService"/> 在解析项目关联库时填上。
    /// </summary>
    public string? ProjectPath { get; init; }

    /// <summary>
    /// 是否已经迁到项目自包含结构（<c>&lt;项目&gt;/Assets</c>）。
    /// 只看 <see cref="ProjectPath"/> 够了 —— 有归属项目就走新结构。
    /// </summary>
    public bool IsProjectScoped => !string.IsNullOrWhiteSpace(ProjectPath);

    /// <summary>
    /// 派生数据（响度缓存、原始版等）的落点依据。
    ///
    /// 【为什么要它】这些目录一直落在「素材库<em>上一级</em>的 Tools 下」
    /// （<c>Path.Combine(library.Path, "..", "Tools", ...)</c>），
    /// 同一个工作区根下第二个库会串在一起 —— 老问题，一直没修。
    /// 迁到项目自包含之后它们该进 <c>&lt;项目&gt;/Derived</c>。
    ///
    /// 这里给出一个**统一的根**，让各处不要再自己拼 <c>".."</c>：
    ///   · 已迁移 → <c>&lt;项目&gt;/Derived</c>
    ///   · 未迁移 → <c>&lt;素材库&gt;/../Tools</c>（保持旧行为，一个字符都不变）
    /// </summary>
    public string DerivedDataRoot =>
        IsProjectScoped
            ? System.IO.Path.Combine(ProjectPath!, "Derived")
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, "..", "Tools"));
}

/// <summary>
/// 一个"图集"条目 —— 背景图和道具图片**共用**这个类型。
///
/// <paramref name="Prefix"/> 是这个分类的文件名前缀：背景图 <c>BG</c>、道具图片 <c>Item</c>。
/// 编号和备注都拼在文件名里（<c>BG00_洗澡中心.png</c>），**没有单独的索引文件** ——
/// 所以"这个条目属于哪个分类"只能靠前缀认，它必须跟着条目走
/// （重排逻辑就是照它生成新名字的）。默认值让老调用点一个字都不用改。
/// </summary>
internal sealed record ImageSetEntry(string Path, string Remark, string Prefix = ImageSetPrefix.Background);

internal sealed record ImageSetRename(ImageSetEntry Entry, string TargetPath);

/// <summary>
/// 各分类的**文件名前缀**。加新分类时在这里加一个常量，别处不用动。
///
/// ⚠️ 这些前缀会变成虚幻里的**资产名**（<c>BG00_备注.uasset</c>），
/// 也决定本地文件怎么排序 —— 定完再改就要连带挪资产，所以定之前想清楚。
/// </summary>
internal static class ImageSetPrefix
{
    /// <summary>背景图：<c>BG00_备注.png</c>。它同时是剧情 CSV 里 <c>BGindex</c> 取值的来源。</summary>
    public const string Background = "BG";

    /// <summary>道具图片：<c>Item00_备注.png</c>（和落点目录名 ItemImage 对得上）。</summary>
    public const string Prop = "Item";

    /// <summary>
    /// 全部前缀。给"认不出这个条目属于哪个分类"的场合按顺序试。
    ///
    /// 加新分类时**这里也要加一个** —— 忘了加的话，那个分类的文件会被当成
    /// 默认分类（背景图）来解析，备注就认不出来了。
    /// </summary>
    public static readonly string[] All = [Background, Prop];
}

internal enum AudioAssetKind
{
    Music,
    Ambient,
    SoundEffect
}

internal sealed record MusicEntry(string Path, string Remark);

internal sealed record MusicRename(MusicEntry Entry, string TargetPath);

internal sealed class FunctionIndex
{
    public int SchemaVersion { get; set; }

    public List<FunctionEntry> Entries { get; set; } = [];
}

internal enum FunctionBranchMode
{
    None,
    Fixed,
    AssetIndex,
    System,

    /// <summary>
    /// 数值取值：值 = <c>代号_数字</c>，数字由用户在剧情编辑器里**直接输入**（2026-12-12）。
    ///
    /// <para>存在的理由：像「解锁图鉴」这种函数的合法值本身就是一串编号（1、2、3…），
    /// 在素材库里给每个编号建一条分支纯属白做 —— 用的时候还得跑回来加一条、再回剧情填。
    /// 标成数值之后，剧情编辑器选这条函数时会直接让你敲数字。</para>
    ///
    /// <para>和 <see cref="AssetIndex"/> 的区别只在"数字从哪来"：那个来自素材目录的下标，
    /// 这个由人随便填，工具不去校验范围。</para>
    /// </summary>
    Numeric,

    /// <summary>
    /// 文本取值：值 = <c>代号_文本</c>，文本由用户在剧情编辑器里直接输入（2026-12-12）。
    ///
    /// <para>给"值是一串英文/编号"的函数用（<c>Flag_QuestStarted</c> 这种）。
    /// 和 <see cref="Numeric"/> 一样不校验内容，只禁止斜杠和空白 —— 斜杠是
    /// <c>Custom</c> 列里多个函数之间的分隔符，写进去会把一条函数拆成两条。</para>
    /// </summary>
    Text,

    /// <summary>
    /// 开关取值：值 = <c>代号_ON</c> / <c>代号_OFF</c>（2026-12-12）。
    ///
    /// <para>给"开/关"这类二值函数用。和 <see cref="None"/> 的区别：
    /// <see cref="None"/> 的值就是代号本身（写了 = 开，不写 = 不做），
    /// 这个则是**明确写出来**开还是关，两个方向都能出现在 <c>Custom</c> 里。</para>
    /// </summary>
    Toggle
}

/// <summary>
/// 分支上的**固定角色**：与分支代号无关，代号/备注可以随便改，角色不动。
///
/// 【为什么要它】BGM 的「开始 / 停止」这两个分支是**程序语义**（决定 BGM 开没开），
/// 以前靠代号字面量 <c>BGM_Start</c> / <c>BGM_Stop</c> 认。主代号和分支代号都允许改了之后，
/// 字面量认不出来，就必须有一个跟"名字"解耦的标记 —— 就是这里。
/// 自定义分支没有角色（空串），它们的行为由用户在游戏侧自己实现。
/// </summary>
internal static class FunctionBranchRoles
{
    public const string Start = "start";
    public const string Stop = "stop";
}

/// <param name="Role">程序语义角色（见 <see cref="FunctionBranchRoles"/>）；普通分支为空串。</param>
internal sealed record FunctionBranch(string Code, string Remark, string Role = "")
{
    /// <summary>
    /// 这条分支**有没有对应的关闭**（默认有）。
    ///
    /// <para>用户 2026-12-13：「特效的 WaterOnce 是一次性特效，没有 VFXOFF 的对应触发，
    /// 所以函数的列表分支要加一个开关，用来判断是否有对应的关闭」。</para>
    ///
    /// <para>影响两处：<c>VFXOFF</c> 的分支表只同步 <c>HasClose</c> 的那些；
    /// 「持续中函数」不列一次性的特效（它们没有"等着被关掉"这一说）。
    /// 存成属性而不是构造参数：老函数文件里没有这个字段时按 <c>true</c> 读，
    /// 不需要迁移，也不影响 <c>new FunctionBranch(code, remark)</c> 这种写法。</para>
    /// </summary>
    public bool HasClose { get; init; } = true;
}

/// <summary>
/// 某一种**取值样式**的配套数据（2026-12-12）。
///
/// <para><see cref="Style"/> 存的是 <see cref="FunctionBranchMode"/> 的名字
/// （<c>"Fixed"</c> / <c>"Numeric"</c> …），存字符串而不是枚举数字 —— 以后调整枚举顺序
/// 不至于把已经写出去的函数文件读错。</para>
///
/// <para>目前只有「分支列表」有负载（<see cref="Branches"/>），其余样式留空；
/// 以后要加（比如素材下标记住上次选的目录）就在这里加字段。</para>
/// </summary>
internal sealed record FunctionStylePayload(string Style, List<FunctionBranch> Branches);

/// <summary>
/// 程序语义取值：BGM 的「开始 / 停止」取值、背景转场的代号前缀。
/// 这些是工具行为依赖的约定值，主代号/分支代号可改之后必须现算（见 <c>StoryFunctionService.ResolveSemantics</c>）。
/// </summary>
internal sealed record StoryFunctionSemantics(
    string BgmStartValue,
    string BgmStopValue,
    string TransitionIndicator,
    string VideoIndicator,
    string ItemShowIndicator,
    string ItemOffValue,
    string VfxOnIndicator,
    string VfxOffIndicator)
{
    public static StoryFunctionSemantics Default { get; } =
        new("BGM_Start", "BGM_Stop", "BGLerpMode", "MedPlay", "ItemShow", "ItemOFF", "VFXON", "VFXOFF");
}

/// <summary>
/// 函数的**语义种类**：它决定"取值长什么样、从哪来、怎么校验"，是这一层的唯一真源。
///
/// 【为什么要它】以前全靠 Id / 代号字符串匹配散在各处判定 ——
/// 「特殊音效」认代号 Scene、「BGM」认 BGM、「选项」认后缀正则……
/// 每接一个新行为都要再回想一遍这些隐藏规则。现在归一化时把种类**写进函数卡**，
/// 其余逻辑一律按 Kind 分发；老数据没存 Kind 的，用 <see cref="StoryFunctionService.ResolveKind"/>
/// 按既有字段推断一次，读入后立刻写实。
/// </summary>
internal enum FunctionKind
{
    /// <summary>老数据没有 Kind：按既有字段推断（只在读入时出现，归一化后会写实）。</summary>
    Auto = 0,

    /// <summary>无分支：代号本身就是取值（如 CloseAllFX）。</summary>
    Value = 1,

    /// <summary>固定分支：取值 = 代号_分支码（如 BGM_Start、BGLerpMode_2）。</summary>
    FixedBranch = 2,

    /// <summary>素材下标：取值 = 代号_n，n 是素材目录下标（特殊音效 Scene_3）。</summary>
    AssetIndex = 3,

    /// <summary>选项：取值指向选项定义（…-01-Choice1），不在这条函数的分支表里。</summary>
    Choice = 4,

    /// <summary>章节跳转：IntoChapter_章节代号。</summary>
    ChapterJump = 5,

    /// <summary>小节跳转：IntoSegment_xx。</summary>
    SegmentJump = 6,

    /// <summary>系统内置：取值由程序维护（目前用作兜底，表示"不要当普通分支处理"）。</summary>
    System = 7,

    /// <summary>数值取值：值 = 代号_数字，数字在剧情编辑器里直接输入（见 <see cref="FunctionBranchMode.Numeric"/>）。</summary>
    Numeric = 8,

    /// <summary>文本取值：值 = 代号_文本，文本在剧情编辑器里直接输入（见 <see cref="FunctionBranchMode.Text"/>）。</summary>
    Text = 9,

    /// <summary>开关取值：值 = 代号_ON / 代号_OFF（见 <see cref="FunctionBranchMode.Toggle"/>）。</summary>
    Toggle = 10
}

internal sealed record FunctionEntry(
    string Id,
    string Name,
    string Indicator,
    string Category,
    List<string> ChoiceNotes,
    string Description = "")
{
    public FunctionBranchMode BranchMode { get; init; }

    public List<FunctionBranch> Branches { get; init; } = [];

    /// <summary>
    /// **各种取值样式各自的数据**（2026-12-12）。切换取值方式时互不覆盖，切回来原样还原。
    ///
    /// <para>为什么要有它：一条函数的取值方式可以在「分支列表 / 数值 / 文本 / 无」之间来回切，
    /// 而每种方式需要的配套数据不一样 —— 目前只有分支列表需要（枚举分支），其余没有负载。
    /// 以前切到数值就把分支表清空、数据就没了；现在清空之前先存到这里。</para>
    ///
    /// <para>⚠️ 这只是一份"保险柜"，**不参与任何取值判定** —— 真正生效的仍然是
    /// <see cref="BranchMode"/> + <see cref="Branches"/>。读的地方不要从这里取。</para>
    /// </summary>
    public List<FunctionStylePayload> StylePayloads { get; init; } = [];

    /// <summary>
    /// 旧的单份暂存（2026-12-12 加、当天被 <see cref="StylePayloads"/> 取代）。
    /// 只为读回已经写出去的旧数据；归一化时会被搬进 <see cref="StylePayloads"/> 并清空。
    /// </summary>
    public List<FunctionBranch>? StashedBranches { get; init; }

    /// <summary>语义种类；<see cref="FunctionKind.Auto"/> = 老数据，读入时推断后再写实。</summary>
    public FunctionKind Kind { get; init; }

    /// <summary>
    /// 函数类型的稳定字符串（<c>bgm</c> / <c>scene</c> / <c>choice</c> / …）。
    /// 详情页靠它选择对应的编辑组件；老数据为空时读入推断后写实。
    /// </summary>
    public string Type { get; init; } = string.Empty;

    /// <summary>函数卡的手动顺序（越小越前）；用户自己把常用函数排在前面。</summary>
    public int Order { get; init; }
}

internal sealed record FunctionEditorInput(
    string Name,
    string MainCode,
    string Description,
    FunctionBranchMode BranchMode,
    List<FunctionBranch> Branches);

internal sealed class CharacterFilterIndex
{
    public List<CharacterFilterEntry> Entries { get; set; } = [];
}

internal sealed record CharacterFilterEntry(string Id, string Remark);

/// <summary>
/// 一个角色。<paramref name="Path"/> 是**角色自己的目录**（存 character.json）。
///
/// <paramref name="AssetPath"/> 是**素材实际所在的目录**：
/// 普通角色两者相同；别名角色（<paramref name="LinkedToCode"/> 非空）的
/// AssetPath 指向被绑定的那个角色，图层/规整/预览全部读那边。
///
/// 【为什么分成两个路径】别名要有自己的名字和代号（剧情里是不同的 TalkChar 值），
/// 所以得有自己的一席之地；但素材不能复制两份，否则改一处要同步两处。
/// 读素材一律用 <paramref name="AssetPath"/>，读写 meta 一律用 <paramref name="Path"/>。
/// </summary>
internal sealed record CharacterInfo(
    string Name,
    string Code,
    string ColorHex,
    string Path,
    string? LinkedToCode = null,
    string? AssetPath = null)
{
    /// <summary>素材目录：别名指向被绑定角色，普通角色就是自己。</summary>
    public string ResolvedAssetPath => string.IsNullOrWhiteSpace(AssetPath) ? Path : AssetPath;

    /// <summary>是不是别名（只读角色）。</summary>
    public bool IsLinked => !string.IsNullOrWhiteSpace(LinkedToCode);
}

internal sealed record CharacterEditorInput(string Name, string Code, string ColorHex);

internal enum CharacterLayerKind
{
    Cloth,
    Face,
    Adorn,
    Vfx
}

internal sealed record CharacterLayerEntry(string Path, string Remark, string Scope);

internal sealed record CharacterLayerRename(CharacterLayerEntry Entry, string TargetPath);

internal sealed record CharacterLayerViewerState(CharacterLayerKind Kind, string Path);

internal sealed record StoryCharacterLayerSpec(CharacterLayerKind Kind, string FieldPrefix, string DisplayName);

internal sealed class CharacterLayerScopeMeta
{
    public Dictionary<string, CharacterLayerScopeEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class CharacterPortraitPreviewMeta
{
    public Dictionary<string, CharacterPortraitPreviewEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class CharacterPortraitPreviewEntry
{
    public string? PreviewFileName { get; set; }
}

internal sealed class CharacterLayerScopeEntry
{
    public bool UseAllCostumes { get; set; } = true;

    public List<string> CostumeHashes { get; set; } = [];
}

/// <summary>
/// 角色资产清单：服装、表情、装饰的稳定身份，以及部件→服装的适配关联。
/// 文件名只用于找文件，不参与身份和适配判断。
/// </summary>
internal sealed class CharacterAssetMap
{
    public List<CharacterAssetRecord> Assets { get; set; } = [];

    public List<CharacterPartOutfitLink> PartOutfits { get; set; } = [];
}

internal sealed class CharacterAssetRecord
{
    public string Id { get; set; } = string.Empty;

    public CharacterLayerKind Kind { get; set; }

    public string FileName { get; set; } = string.Empty;

    public int Order { get; set; }

    /// <summary>仅表情/装饰使用：true 表示对全部服装（含以后新增的）生效。</summary>
    public bool AppliesToAllOutfits { get; set; } = true;
}

internal sealed class CharacterPartOutfitLink
{
    public string PartId { get; set; } = string.Empty;

    public string OutfitId { get; set; } = string.Empty;
}

internal sealed record CharacterPartRange(string PartId, bool AppliesToAllOutfits, IReadOnlyList<string> OutfitIds);

internal sealed class CharacterMeta
{
    public string? Name { get; set; }

    public string? Code { get; set; }

    public string? ColorHex { get; set; }

    /// <summary>
    /// 绑定的角色代号（英文名）。非空 = 这个角色是"别名"，共用被绑定角色的全部素材。
    ///
    /// 【为什么要有这个】用户 2026-12-03：「有些角色是有两个名字的」——
    /// 同一个人的两个名字（本名 / 化名、真名 / 假名）在剧情里是不同的 TalkChar 值，
    /// 但立绘、表情、装饰完全是同一套。复制一份素材既占空间又要同步两处，
    /// 所以别名只存自己的名字/代号/代表色，素材一律指向被绑定的那个角色。
    ///
    /// 【只读】别名除了 Name / Code / ColorHex 三样，其它都不能改（图层、规整、替换、删除都禁用）。
    /// 判断入口见 CharacterWorkspaceService.IsCharacterLinked。
    /// </summary>
    public string? LinkedToCode { get; set; }

    /// <summary>
    /// 立绘统一画布变换。服装、表情、装饰共用这一组参数；
    /// 没有写过时代表还没规整过。
    /// </summary>
    public CharacterPortraitCanvasProfile? PortraitCanvas { get; set; }

    /// <summary>
    /// 规整编辑器里按「保存标签坐标」留下的检查点，按图层相对路径存。
    /// 和应用后的 PortraitCanvas 分开，避免把未应用的调整当成正式变换。
    /// </summary>
    public Dictionary<string, CharacterPortraitCheckpoint>? PortraitCheckpoints { get; set; }
}

internal sealed class CharacterPortraitCanvasProfile
{
    /// <summary>在“源图先按宽度贴到 5282”的基础上的额外缩放。</summary>
    public double Scale { get; set; } = 1;

    public double OffsetX { get; set; }

    public double OffsetY { get; set; }

    public string ReferencePreset { get; set; } = PortraitCanvasGuidePresets.Default.Id;
}

internal sealed class CharacterPortraitCheckpoint
{
    public double Scale { get; set; } = 1;

    public double OffsetX { get; set; }

    public double OffsetY { get; set; }

    public string ReferencePreset { get; set; } = PortraitCanvasGuidePresets.Default.Id;

    public DateTime SavedAt { get; set; }
}

internal sealed class AssetLibraryMeta
{
    public string? AssetLibraryName { get; set; }

    public string? ThumbnailFileName { get; set; }

    public bool IsPortraitPreviewEnabled { get; set; }

    public DateTime LastEditedAt { get; set; }
}
