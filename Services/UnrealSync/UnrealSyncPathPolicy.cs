using System;
using System.Collections.Generic;
using System.IO;

namespace GalExcleTools.Services;

/// <summary>
/// 虚幻同步**落点的唯一定义处**。要改落点，只改这个文件。
///
/// 【为什么单独抽出来】
/// 老代码把落点拼在 <c>UnrealSyncService</c> 的各处（<c>$"{context.TargetAssetRoot}/BackGround"</c>
/// 这种），而新工程的落点**跨了 /Game 下三个顶层目录**（AssetMaterial / BaseC / UIWidget），
/// 不再是"一个根加几个子目录"。继续用 TargetAssetRoot 拼会越拼越歪。
///
/// 【新旧落点对照】2026-10-12 按口述 + 目标工程磁盘实况核定；
/// 2026-10-14 背景图与道具图片**重新分类**（用户：「我之前的分类有点问题」）：
/// 两者都收进 <c>ImageS/PlotUse</c> 底下各占一个子目录 —— 它们都是"剧情用图"，
/// 平摊在 ImageS 下会把背景图和其它用途的图混在一起。
///
/// 数据       老落点                                        新落点
/// 背景图     {根}/BackGround                               /Game/AssetMaterial/ImageS/PlotUse/Background
/// 道具图片   （新增）                                        /Game/AssetMaterial/ImageS/PlotUse/ItemImage
/// BGM        {根}/BGM                                      /Game/AssetMaterial/Sound/BGM/PlotUse
/// 环境音     {根}/Scene_Effect                             /Game/AssetMaterial/Sound/Scene_Effect
/// 特殊音效   同环境音                                        同环境音（两者共用目录）
/// 语音       {根}/Voice/{章节}                              /Game/AssetMaterial/Sound/Voice/{章节}
/// 立绘       {根}/Lustration/{码}/{层}                      /Game/AssetMaterial/Lustration_Image/{码}/{层}
/// 小预览     {根}/Lustration/{码}/Log_Preview               /Game/AssetMaterial/LustrationPreview_Image
/// 剧情表     {根}/ExcelTexts/{分类}                         保持（ExcelTexts 下）
///
/// 另外：老代码硬性要求"目标内容夹末级必须叫 Narrative"，新工程**没有** Narrative 目录，
/// 所以那条校验连同 TargetContentFolderPath 一起退休 —— Content 根从 .uproject 推导
/// （见 <see cref="ResolveContentFolderPath"/>）。
/// </summary>
internal static class UnrealSyncPathPolicy
{
    // ────────────────────────────────────────────────────────────────
    //  /Game 下的落点
    // ────────────────────────────────────────────────────────────────

    public const string GameRoot = "/Game";

    /// <summary>
    /// 对象路径 → 包路径（去掉末尾的 <c>.资产名</c> 段）。
    /// 只在末尾那段确实和叶子名相同时才剥，避免把目录名里的点一起切掉。
    /// </summary>
    public static string GetPackagePath(string objectPath)
    {
        var text = (objectPath ?? string.Empty).Replace('\\', '/');
        var slashIndex = text.LastIndexOf('/');
        var dotIndex = text.LastIndexOf('.');
        if (dotIndex > slashIndex + 1 && dotIndex < text.Length - 1)
        {
            var leafName = text[(slashIndex + 1)..dotIndex];
            var memberName = text[(dotIndex + 1)..];
            if (string.Equals(leafName, memberName, StringComparison.OrdinalIgnoreCase))
            {
                return text[..dotIndex];
            }
        }

        return text;
    }

    /// <summary>素材总根。目标工程实况：Content/AssetMaterial/。</summary>
    public const string AssetMaterialRoot = GameRoot + "/AssetMaterial";

    /// <summary>
    /// 剧情用图的共同根：背景图和道具图片都在它底下各占一个子目录。
    ///
    /// 2026-10-14 从 <c>ImageS/Background_Image/PlotUse</c> 挪过来 ——
    /// 老的摆法把背景图平摊在 <c>ImageS</c> 下，和别的用途的图混在一起。
    /// </summary>
    public const string PlotImageRoot = AssetMaterialRoot + "/ImageS/PlotUse";

    /// <summary>背景图落点。</summary>
    public const string BackgroundFolder = PlotImageRoot + "/Background";

    /// <summary>
    /// 道具图片落点。
    ///
    /// 和背景图**同构**（一个文件夹一堆 png、序号即索引），所以整条链路照搬。
    /// 区别只有一处：道具图片**不进剧情 CSV**（用户 2026-10-14 定的）——
    /// 它现在只进素材库、只跟着同步过去，剧情那边还没有用它的地方。
    /// 以后要在剧情里用，再加列。
    /// </summary>
    public const string PropImageFolder = PlotImageRoot + "/ItemImage";

    public const string BgmFolder = AssetMaterialRoot + "/Sound/BGM/PlotUse";

    /// <summary>环境音与特殊音效**共用**这个目录（口述明确：「特殊音效和环境音位置一致」）。</summary>
    public const string SceneEffectFolder = AssetMaterialRoot + "/Sound/Scene_Effect";

    public const string VoiceFolder = AssetMaterialRoot + "/Sound/Voice";

    /// <summary>立绘图层根，下面按角色码再按图层分目录。</summary>
    /// <summary>剧情用视频：虚幻固定从 <c>Content/Movies</c> 读，资产落 <c>/Game/Movies</c>。</summary>
    public const string MoviesFolder = GameRoot + "/Movies";

    /// <summary>
    /// 视频音轨的落点：<c>/Game/Movies/Audio</c>。
    ///
    /// <para><b>为什么有独立子目录</b>：虚幻播视频时音画是分开的（<c>MediaPlayer</c> 出画面，
    /// 音轨挂 <c>MediaAudioMaps</c> 里的 <c>USoundWave</c>）。而音轨 wav 和视频是**同名**的
    /// （<c>MV00_Event.mp4</c> / <c>MV00_Event.wav</c>），导进同一个目录会互相覆盖 ——
    /// 一个 <c>FileMediaSource</c> 的包名被写成 <c>SoundWave</c>。</para>
    /// </summary>
    public const string MovieAudioFolder = MoviesFolder + "/Audio";

    /// <summary>
    /// 视频音轨要套用的音量分类（<c>USoundClass</c>）：<c>/Game/AssetMaterial/Sound/BGM/BGM_Class</c>。
    ///
    /// <para>音轨不设分类的话走主分类，音量比 BGM 大一截，进游戏就会"画面还没起来声音先炸"。
    /// 用户 2026-12-06 明确要求：「音轨同步过来时，要把 wave 的分类设置成 BGM 分类，
    /// 这样子音量大小才能对得上」。</para>
    /// </summary>
    public const string MovieAudioSoundClassAsset =
        AssetMaterialRoot + "/Sound/BGM/BGM_Class.BGM_Class";

    /// <summary>视频源文件（裸文件）的落点，相对 Content。</summary>
    public const string MoviesContentRelativePath = "Movies";

    public const string LustrationRoot = AssetMaterialRoot + "/Lustration_Image";

    /// <summary>
    /// 小预览落点。**已按目标工程磁盘实况确认（2026-12-03）：平铺，不按角色分目录。**
    ///
    /// 证据：<c>MyWhiteHairedKiller/Content/AssetMaterial/LustrationPreview_Image/</c>
    /// 根下直接是 <c>DA_LustrationPreviewInfor.uasset</c> 与
    /// <c>Preview-&lt;角色码&gt;-&lt;图层码&gt;.uasset</c>，没有角色子目录。
    /// 所以 <see cref="GetPortraitPreviewFolder"/> 对所有角色返回同一个目录；
    /// 若以后改成按角色分目录，**只改那一个方法**（删除组那边也是按它算的）。
    /// </summary>
    public const string LustrationPreviewRoot = AssetMaterialRoot + "/LustrationPreview_Image";

    /// <summary>剧情表 / 索引表所在地（保持老位置，只是根换了）。</summary>
    public const string ExcelTextsRoot = AssetMaterialRoot + "/ExcelTexts";

    // ────────────────────────────────────────────────────────────────
    //  要写变量的目标资产（ObjectPath 形态）
    // ────────────────────────────────────────────────────────────────

    /// <summary>剧情 UI 蓝图 —— 背景图列表写它的 BGMaps。WidgetBlueprint，变量是蓝图自建的。</summary>
    public const string StoryWidgetAsset = GameRoot + "/UIWidget/PlotUIs/UI_Story.UI_Story";

    /// <summary>MusicActor 蓝图 —— BGM / 环境音 / 语音的列表都写它。</summary>
    /// <remarks>父类是 GALLibrary 插件的 AMusicPlayerC，所以那几个变量是 C++ UPROPERTY。</remarks>
    public const string MusicPlayerAsset = GameRoot + "/BaseC/EXActor/MusicPlayer.MusicPlayer";

    /// <summary>立绘信息数据资产（立绘与小预览共用）。纯蓝图数据资产，父类 PrimaryDataAsset。</summary>
    public const string LustrationInfoAsset = LustrationRoot + "/DA_LustrationInfor.DA_LustrationInfor";

    /// <summary>
    /// 小预览的数据资产。
    ///
    /// 与立绘信息资产**同构**：同一个父类（<c>/Game/BaseC/ExCordLibrary/PDA_LustrationData</c>）、
    /// 同一个 <c>Infor</c> Map，只是住在 <c>LustrationPreview_Image</c> 下。
    /// （2026-10-12 新建并核实过。）
    /// </summary>
    public const string PortraitsInfoAsset =
        LustrationPreviewRoot + "/DA_LustrationPreviewInfor.DA_LustrationPreviewInfor";

    /// <summary>剧情选项分支表。</summary>
    /// <remarks>
    /// 放在 <c>ExcelTexts</c> 下（2026-10-12 定）。
    /// WHK 里的实际位置就是 <c>Content/AssetMaterial/ExcelTexts/AllRoad.uasset</c> ——
    /// 这个常量原先指向 <c>AssetMaterial/AllRoad</c>，与磁盘对不上；
    /// 定的是**改常量**而不是挪资产。
    /// </remarks>
    public const string StoryBranchTableAsset = ExcelTextsRoot + "/AllRoad.AllRoad";

    // ExsIndexMap 三件套（EffectIndexTableAsset / RowStruct / ValueColumn）2026-12-05 已删：
    // 特殊音效改成写 MusicActor 的 SPSceneMaps 列表，表本身也已被用户从工程里移除。
    // 别再把它加回"期望资产"集合 —— 那会让每次同步都去建一个已经不该存在的表。

    // ────────────────────────────────────────────────────────────────
    //  变量名（C++ UPROPERTY 的**名字**，不是 DisplayName）
    // ────────────────────────────────────────────────────────────────

    public const string MusicPlayerBgmListVariable = "BGMaps";

    public const string MusicPlayerBgmLoopStartVariable = "BGMapsLoopStart";

    public const string MusicPlayerSceneListVariable = "SceneMaps";

    /// <summary>
    /// 特殊音效列表（<c>TArray&lt;TSoftObjectPtr&lt;USoundWave&gt;&gt;</c>，MusicPlayerC.h）。
    ///
    /// <para>和环境音共用 <see cref="SceneEffectFolder"/> 目录，所以这里传的源文件也是那批
    /// <c>SE*</c>。游戏侧 <c>MusicPlayerC.cpp</c> 用 <c>SPSceneMaps[Index]</c> 按下标取，
    /// 索引来自剧情表的 <c>Scene_n</c> 函数（特殊音效）—— 所以顺序必须和素材库里一致。</para>
    /// </summary>
    public const string MusicPlayerSceneEffectListVariable = "SPSceneMaps";

    /// <summary>主语言语音映射（<c>TMap&lt;UDataTable*, FTableVoices&gt;</c>，默认语音列表）。</summary>
    public const string MusicPlayerVoiceMapVariable = "VoiceMaps";

    /// <summary>
    /// 次级语言语音映射（结构同 <see cref="MusicPlayerVoiceMapVariable"/>）。
    ///
    /// <para>项目语种列表的第二个 → 这里；只有一个语种时写空（不是复制主语言）。
    /// 配了三种以上会在建计划时直接拦住同步。</para>
    /// </summary>
    public const string MusicPlayerVoiceSubMapVariable = "VoiceSubMaps";

    public const string StoryWidgetBackgroundListVariable = "BGMaps";

    /// <summary>
    /// 道具图列表（蓝图自建变量，<c>TArray&lt;TSoftObjectPtr&lt;UTexture2D&gt;&gt;</c>）。
    ///
    /// <para>和背景图那个 <see cref="StoryWidgetBackgroundListVariable"/> 是同一套规格：
    /// 都是 <c>UI_Story</c> 上的软引用数组、都走 <c>BlueprintDefault</c> 路线、
    /// 下标都来自剧情表（背景是 <c>BGindex</c>，道具暂时还没有列在用它）。</para>
    ///
    /// <para>2026-12-05 由用户在蓝图里手工新增，原话「规格和背景图一样」——
    /// 他当时是把背景那份复制过去的，所以里面一开始全是背景图，属于正常。</para>
    /// </summary>
    public const string StoryWidgetItemImageListVariable = "ItemMaps";

    /// <summary>
    /// 视频源列表（<c>TArray&lt;MediaSource*&gt;</c> —— **硬引用**，注意别照抄软引用那套）。
    ///
    /// <para>蓝图自建变量，和背景图/道具图并排，走 <c>BlueprintDefault</c>。
    /// 元素是 <c>FileMediaSource</c>，由视频导入生成（<c>/Game/Movies</c>）。</para>
    /// </summary>
    public const string StoryWidgetMediaListVariable = "MediaMaps";

    /// <summary>
    /// 视频音轨列表（<c>TArray&lt;TSoftObjectPtr&lt;USoundWave&gt;&gt;</c>）。
    ///
    /// <para>虚幻播视频时音画分离：画面走 <c>MediaMaps</c>，声音挂这里。</para>
    /// </summary>
    public const string StoryWidgetMediaAudioListVariable = "MediaAudioMaps";

    // 刻意**不**写 AudioIndex / SceneIndex：
    // MusicPlayerC.cpp:52 `BGMaps[AudioIndex].LoadSynchronous()` 证明那两个是
    // **运行时游标**（当前在放第几首），不是给人填的素材数据。工具箱只写列表。

    // ────────────────────────────────────────────────────────────────
    //  立绘图层目录名
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 这个图层是否走立绘同步链。
    ///
    /// <see cref="CharacterLayerKind.Vfx"/> 不在链上：本地素材库有它的目录（磁盘实证立绘/{码}/VFX），
    /// 但同步只搬 Cloth / Face / Adorn 三层，立绘信息表的列也就这三层。
    /// 遍历 <see cref="CharacterLayerKind"/> 的调用方**先过这里**，别直接调
    /// <see cref="GetCharacterLayerFolderName"/> —— 那个对 Vfx 是抛异常的。
    /// </summary>
    public static bool IsSyncableCharacterLayer(CharacterLayerKind layerKind) =>
        layerKind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn;

    /// <summary>
    /// 立绘图层在 **Unreal 目标**下的目录名。
    ///
    /// ⚠️ **刻意和本地素材库不一样**，别"顺手统一"：
    ///
    ///   图层   本地素材库（磁盘实证）   Unreal 目标（磁盘实证）
    ///   服装   DN_Cloth（单数）         DN_Cloths（复数）
    ///   表情   FC_Face                 FC_Face
    ///   装饰   AD_Adorn                AD_Adorn
    ///
    /// 本地那套在 <c>CharacterLayerAssetService.GetFolderName</c>（它只服务本地布局与界面显示），
    /// 目标那套老代码硬编码在 `UnrealSyncService.cs:1546`（服装那支）与 `:1861`。
    /// 两处现在都收口到本方法。
    /// </summary>
    public static string GetCharacterLayerFolderName(CharacterLayerKind layerKind) => layerKind switch
    {
        CharacterLayerKind.Cloth => "DN_Cloths",
        CharacterLayerKind.Face => "FC_Face",
        CharacterLayerKind.Adorn => "AD_Adorn",
        _ => throw new ArgumentOutOfRangeException(
            nameof(layerKind),
            layerKind,
            $"图层 {layerKind} 没有 Unreal 目标目录。遍历枚举请先用 {nameof(IsSyncableCharacterLayer)} 过滤。"),
    };

    /// <summary>某个角色某一层的落点，例如 /Game/AssetMaterial/Lustration_Image/Qi/DN_Cloths。</summary>
    public static string GetCharacterLayerFolder(string characterCode, CharacterLayerKind layerKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterCode);
        return $"{LustrationRoot}/{characterCode}/{GetCharacterLayerFolderName(layerKind)}";
    }

    /// <summary>
    /// 小预览的落点。**平铺**（已按目标工程磁盘实况确认，见
    /// <see cref="LustrationPreviewRoot"/> 上的说明）—— 角色码只进文件名，
    /// 不参与目录。要改成按角色分目录，只改这里。
    /// </summary>
    public static string GetPortraitPreviewFolder(string characterCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterCode);
        return LustrationPreviewRoot;
    }

    // ────────────────────────────────────────────────────────────────
    //  Content 根：从 .uproject 推导（取代"手选目标内容夹"）
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 由 <c>xxx.uproject</c> 的路径推出 <c>Content</c> 目录。
    ///
    /// 取代老代码那个"让用户手选目标内容夹"的输入框。老方案配了一条硬校验
    /// 「目标同步文件夹必须命名为 Narrative，避免素材同步到错误目录」——
    /// 新工程没有 Narrative、落点又跨了三个顶层目录，选一个"目标夹"已经没有意义，
    /// 所以连同那条校验一起退休。
    /// </summary>
    public static string ResolveContentFolderPath(string unrealProjectPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unrealProjectPath);
        var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(unrealProjectPath));
        if (string.IsNullOrWhiteSpace(projectDirectory))
        {
            throw new ArgumentException("无法从 .uproject 路径推出所在目录。", nameof(unrealProjectPath));
        }

        return Path.Combine(projectDirectory, "Content");
    }

    /// <summary>
    /// **目标内容夹**的磁盘路径：<c>&lt;工程&gt;/Content/AssetMaterial</c>。
    ///
    /// 它就是 <c>UnrealSyncContext.TargetContentFolderPath</c> 该取的值，和
    /// <see cref="AssetMaterialRoot"/> 是**成对**的：
    /// <see cref="UnrealSyncService.AssetObjectPathToFilePath"/> 的做法是
    /// "剥掉 /Game/AssetMaterial、再拼到 TargetContentFolderPath 上"，
    /// 两者对不上，所有磁盘路径都会整体错位。
    ///
    /// 收在这里是因为它原先在两处各写了一遍 Replace 链（窗口的验证与保存各一处），
    /// 而它必须和 <see cref="AssetMaterialRoot"/> 保持一致 —— 只能有一份。
    /// </summary>
    public static string ResolveTargetContentFolderPath(string unrealProjectPath)
    {
        var relative = AssetMaterialRoot
            .Replace(GameRoot + "/", string.Empty, StringComparison.Ordinal)
            .Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(ResolveContentFolderPath(unrealProjectPath), relative);
    }

    // ResolveDiskPath 已删除：没有任何调用点。对象路径 → 磁盘路径现在有两条
    // 各自更具体的实现：预检用 UnrealSyncPreflightCheck.ResolveAssetDiskPath（只到 .uasset），
    // 同步状态用 UnrealSyncService.AssetObjectPathToFilePath（依赖上下文里的目标内容夹）。
    // 留一个通用版只会多一种"看起来能用、其实没人用"的换算口径。

    // ────────────────────────────────────────────────────────────────
    //  同步前要求已存在的目录
    // ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 同步前要求目标工程里**已经存在**的目录，相对 <c>Content</c>。
    ///
    /// 这条是老 <c>UnrealSyncService.ExpectedNarrativeFolders</c> 的替代品，两处不同：
    /// ① 整组换成新落点；② 改成相对 Content 的路径（Content 从 .uproject 推导）。
    ///
    /// 口径照零境第一步：**只读、只报告，绝不自动创建** ——
    /// 目录该由人在 Unreal 内容浏览器里整理，工具不该替他决定往哪塞。
    /// </summary>
    public static IReadOnlyList<string> ExpectedContentFolders { get; } =
    [
        "AssetMaterial",
        "AssetMaterial/ImageS/PlotUse/Background",
        "AssetMaterial/ImageS/PlotUse/ItemImage",
        "AssetMaterial/Sound/BGM/PlotUse",
        "AssetMaterial/Sound/Scene_Effect",
        "AssetMaterial/Sound/Voice",
        "AssetMaterial/Lustration_Image",
        "AssetMaterial/LustrationPreview_Image",
        "AssetMaterial/ExcelTexts",
        "Movies",
    ];

    // ResolveExpectedContentFolderPaths 已删除：预检直接遍历 ExpectedContentFolders
    // 自己拼磁盘路径（这样每一行还能保留"相对路径"给界面显示），没有调用点。

    /// <summary>
    /// 落点目录的**中文名**（「背景图」「道具图片」「BGM」…）。
    ///
    /// 【为什么放在这儿】落点常量和那张"新旧对照表"都在这一个文件里，中文名跟着落点走才不会漂 ——
    /// 原来同步台的对比表在 MainWindow 里**另写了一份**，于是 2026-10-14 加了道具图片之后
    /// 那边就漏了（少一个「道具图片」），同步前检测更是直接拿英文相对路径当标题。
    /// 现在两边都调这里。
    ///
    /// 【匹配规则】长前缀优先（子目录要排在父目录前面，否则 `AssetMaterial` 会把它们全吃掉）；
    /// 认不出来就退回叶子名，别把一整条 `/Game/...` 甩到标题上。
    /// </summary>
    /// <param name="destination">
    /// 两种形态都认：对象路径 <c>/Game/AssetMaterial/...</c>，
    /// 和相对 Content 的 <c>AssetMaterial/...</c>（同步前检测给的就是后者）。
    /// </param>
    public static string GetDestinationDisplayName(string destination)
    {
        var normalized = (destination ?? string.Empty).Replace('\\', '/').Trim().Trim('/');
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        var gameRootPrefix = GameRoot.TrimStart('/') + "/";
        if (normalized.StartsWith(gameRootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[gameRootPrefix.Length..];
        }

        var full = $"{GameRoot}/{normalized}";
        foreach (var (prefix, displayName) in DestinationDisplayNames)
        {
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 语音底下还有章节段：把章节号带上，比只说"剧情语音"有用。
            if (string.Equals(prefix, VoiceFolder, StringComparison.Ordinal))
            {
                var chapter = full[prefix.Length..].Trim('/');
                return chapter.Length == 0 ? displayName : $"{displayName}：{chapter}";
            }

            return displayName;
        }

        var separatorIndex = normalized.LastIndexOf('/');
        return separatorIndex >= 0 ? normalized[(separatorIndex + 1)..] : normalized;
    }

    /// <summary>落点 → 中文名。**长前缀必须排在它的父目录前面**。</summary>
    private static readonly (string Prefix, string DisplayName)[] DestinationDisplayNames =
    [
        (BackgroundFolder, "背景图"),
        (PropImageFolder, "道具图片"),
        (PlotImageRoot, "剧情用图目录"),
        (BgmFolder, "BGM"),
        (SceneEffectFolder, "环境音与特殊音效"),
        (VoiceFolder, "剧情语音"),
        (LustrationPreviewRoot, "小预览"),
        (LustrationRoot, "立绘素材"),
        (ExcelTextsRoot, "剧情表"),
        (AssetMaterialRoot, "素材总目录"),
        (MoviesFolder, "视频资源")
    ];
}
