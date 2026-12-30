using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace GalExcleTools.Services;

/// <summary>
/// 变量写入的**路线**。同一个"写变量"的动作，两种变量要走两条完全不同的路。
/// </summary>
internal enum UnrealVariableWriteRoute
{
    /// <summary>
    /// **C++ 声明的 UPROPERTY**：值写在蓝图子类的 CDO 上（Python <c>set_editor_property</c> + 保存）。
    ///
    /// 为什么这条能持久：C++ 属性的"声明"在 C++ 里，编辑器不会去重建它；
    /// 蓝图子类上的取值作为 CDO 的序列化数据存进包，重编译不会冲掉。
    /// 这条路线**已经跑通**：MusicPlayer 的 <c>VoiceMaps</c> 一直是这么写的。
    /// </summary>
    CdoProperty,

    /// <summary>
    /// **蓝图自建的变量**：必须写 <c>FBPVariableDescription::DefaultValue</c>。
    ///
    /// 只改 CDO 不稳：蓝图下次编译会用声明里的默认值重建生成类，把 CDO 上的改动盖掉。
    /// 走 GALLibrary 的 <c>UGALLBlueprintVariableWriter</c>。
    /// </summary>
    BlueprintDefault,
}

/// <summary>这条请求携带的是哪种载荷。</summary>
internal enum UnrealVariableValueKind
{
    /// <summary>资产软引用数组，用 <see cref="UnrealVariableWriteRequest.AssetObjectPaths"/>。</summary>
    AssetList,

    /// <summary>浮点数组，用 <see cref="UnrealVariableWriteRequest.Numbers"/>。</summary>
    FloatList,
}

/// <summary>引用数组在 Unreal 导出文本里的形态。</summary>
internal enum UnrealVariableReferenceKind
{
    /// <summary>软引用数组（TSoftObjectPtr）：元素是带引号的对象路径。</summary>
    SoftObject,

    /// <summary>硬引用数组（TArray&lt;UObject*&gt;）：元素是 <c>"类路径'对象路径'"</c>。</summary>
    HardObject,
}

/// <summary>
/// 一条变量写入请求。
///
/// 【为什么载荷是扁平的几个字段】
/// 几种载荷本来可以做成子类，但这份计划要**序列化进同步清单、逐条给人核对**，
/// 扁平结构在清单里最好读；分支由 <see cref="Kind"/> 决定，读哪个字段也是一眼的事。
/// </summary>
/// <param name="TargetAssetPath">目标资产的对象路径（<c>/Game/.../Asset.Asset</c>）。</param>
/// <param name="VariableName">变量名 —— **C++/蓝图的真实名字，不是 DisplayName**。</param>
/// <param name="Route">走哪条路写。</param>
/// <param name="Kind">载荷种类。</param>
/// <param name="ReferenceClassName">
/// 软引用数组：类名（<c>Texture2D</c> / <c>SoundWave</c>），用于说明与计划哈希。
/// 硬引用数组：实际对象的类路径（例如 <c>/Script/MediaAssets.FileMediaSource</c>），用于导出文本。
/// </param>
/// <param name="AssetObjectPaths">规范对象路径，**顺序即数组顺序**（游戏侧按下标取用）。</param>
/// <param name="Numbers">浮点数组的值。</param>
/// <param name="Description">给人看的说明，进日志和界面。</param>
/// <param name="ReferenceKind">引用数组在导出文本里的形态。</param>
internal sealed record UnrealVariableWriteRequest(
    string TargetAssetPath,
    string VariableName,
    UnrealVariableWriteRoute Route,
    UnrealVariableValueKind Kind,
    string ReferenceClassName,
    IReadOnlyList<string> AssetObjectPaths,
    IReadOnlyList<float> Numbers,
    string Description,
    UnrealVariableReferenceKind ReferenceKind = UnrealVariableReferenceKind.SoftObject)
{
    /// <summary>
    /// 按 <see cref="Route"/> 需要的形态产出载荷文本。
    ///
    /// <see cref="UnrealVariableWriteRoute.BlueprintDefault"/> 要的是导出文本；
    /// <see cref="UnrealVariableWriteRoute.CdoProperty"/> 那条路走 Python、
    /// 由 Python 逐个 <c>load_asset</c>，所以要的是**裸对象路径**列表 —— 这里对它返回空串，
    /// 让调用方明确地去读 <see cref="AssetObjectPaths"/>，而不是误用一段导出文本。
    /// </summary>
    public string BuildPayloadText() => Kind switch
    {
        UnrealVariableValueKind.AssetList when Route == UnrealVariableWriteRoute.BlueprintDefault =>
            ReferenceKind == UnrealVariableReferenceKind.HardObject
                ? UnrealVariableExportText.BuildHardReferenceArray(ReferenceClassName, AssetObjectPaths)
                : UnrealVariableExportText.BuildSoftReferenceArray(AssetObjectPaths),
        UnrealVariableValueKind.FloatList when Route == UnrealVariableWriteRoute.BlueprintDefault =>
            UnrealVariableExportText.BuildFloatArray(Numbers),
        _ => string.Empty,
    };
}

/// <summary>
/// 一次同步要写的全部变量。这是「写什么」的唯一清单。
/// </summary>
/// <param name="Requests">按写入顺序排好的请求。</param>
/// <param name="Hash">
/// 计划内容的哈希，用来做变更检测 —— 与上一轮一致就可以整段跳过
/// （变量写入里最重的是"编译蓝图"，能不碰就不碰）。
/// </param>
internal sealed record UnrealSyncVariablePlan(
    IReadOnlyList<UnrealVariableWriteRequest> Requests,
    string Hash);

/// <summary>
/// 由同步输入构建变量写入计划。
///
/// 【它替掉了什么】
/// 老做法是把索引/映射表写进 <c>ExcelTexts</c>（BGIndexMap 背景图、BGMap 其实是 BGM、
/// SceneIndexMap 环境音），游戏侧再查表。现在这三样改成**直接写变量列表** ——
/// 所以这里产出的是"变量请求"，不再是"表格"。
///
/// 【为什么这里没有语音】
/// 语音的 <c>VoiceMaps</c> 走的是**另一条已经跑通的路径**（清单里的 <c>VoiceMap</c> 段 +
/// 脚本里那段 CDO 写入），而且那条还额外负责"清理 ExcelTexts 下过期的章节表"。
/// 把它挪进这里只会把两套逻辑搅在一起、还得再实现一遍清理 —— 所以先不动。
/// 将来若要统一，方向是把那边整段搬过来，而不是两边各写一半。
///
/// 【特殊音效】
/// 2026-12-05 游戏侧加了 <c>SPSceneMaps</c>，所以这里会写一条"特殊音效列表"；
/// 原先还要同时写 <c>ExsIndexMap</c> 那张表，那张表已经随这次改动从变更计划和工程里删掉。
/// 所以这里就是唯一的写入点 —— 顺序取"素材库目录按名字排序后的位置"，必须和游戏侧按下标取的口径一致。
/// </summary>
internal static class UnrealSyncVariablePlanBuilder
{
    public static UnrealSyncVariablePlan Build(
        IReadOnlyCollection<string> backgroundPaths,
        IReadOnlyCollection<string> propImagePaths,
        IReadOnlyCollection<string> videoPaths,
        IReadOnlyCollection<string> movieAudioPaths,
        IReadOnlyCollection<string> musicPaths,
        IReadOnlyCollection<string> ambientPaths,
        IReadOnlyCollection<string> soundEffectPaths)
    {
        ArgumentNullException.ThrowIfNull(backgroundPaths);
        ArgumentNullException.ThrowIfNull(propImagePaths);
        ArgumentNullException.ThrowIfNull(videoPaths);
        ArgumentNullException.ThrowIfNull(movieAudioPaths);
        ArgumentNullException.ThrowIfNull(musicPaths);
        ArgumentNullException.ThrowIfNull(ambientPaths);
        ArgumentNullException.ThrowIfNull(soundEffectPaths);

        var requests = new List<UnrealVariableWriteRequest>
        {
            // 1. 背景图 → 剧情 UI 蓝图的自建变量（蓝图变量，所以走 BlueprintDefault）
            new(
                UnrealSyncPathPolicy.StoryWidgetAsset,
                UnrealSyncPathPolicy.StoryWidgetBackgroundListVariable,
                UnrealVariableWriteRoute.BlueprintDefault,
                UnrealVariableValueKind.AssetList,
                "Texture2D",
                BuildObjectPaths(UnrealSyncPathPolicy.BackgroundFolder, backgroundPaths),
                [],
                "背景图列表（剧情 UI 用它按下标取背景）"),

            // 2. 道具图 → 同一个蓝图上的另一个列表。
            //    规格和背景图完全一样（软引用数组 + BlueprintDefault），只是源目录不同。
            //    2026-12-05 用户手工加了 ItemMaps 这个变量，原话「规格和背景图一样」。
            new(
                UnrealSyncPathPolicy.StoryWidgetAsset,
                UnrealSyncPathPolicy.StoryWidgetItemImageListVariable,
                UnrealVariableWriteRoute.BlueprintDefault,
                UnrealVariableValueKind.AssetList,
                "Texture2D",
                BuildObjectPaths(UnrealSyncPathPolicy.PropImageFolder, propImagePaths),
                [],
                "道具图列表（剧情 UI 按下标取道具图）"),

            // 3. 视频源 → 同蓝图上的 MediaMaps。
            //
            // ⚠️ 这个变量是**硬引用**（TArray<MediaSource*>，PinCategory=object），
            // 不像背景/道具那样是 softobject。UE 的默认值导出形态是
            //   ("/Script/MediaAssets.FileMediaSource'/Game/…'", ...)；
            // 类路径必须填实际对象类，别把它当软引用去“顺手统一”。
            new(
                UnrealSyncPathPolicy.StoryWidgetAsset,
                UnrealSyncPathPolicy.StoryWidgetMediaListVariable,
                UnrealVariableWriteRoute.BlueprintDefault,
                UnrealVariableValueKind.AssetList,
                "/Script/MediaAssets.FileMediaSource",
                BuildObjectPaths(UnrealSyncPathPolicy.MoviesFolder, videoPaths),
                [],
                "视频源列表（剧情 UI 按下标取视频）",
                UnrealVariableReferenceKind.HardObject),

            // 4. 视频音轨 → MediaAudioMaps。
            //
            // 虚幻播视频时音画分离：画面从 MediaMaps 取 FileMediaSource，
            // 声音从这个列表取 USoundWave（同名、同序，由素材区的 视频/音轨 目录给）。
            // 落到 MovieAudioFolder 而不是 MoviesFolder —— 同名 wav 和 mp4 同目录会互相覆盖。
            new(
                UnrealSyncPathPolicy.StoryWidgetAsset,
                UnrealSyncPathPolicy.StoryWidgetMediaAudioListVariable,
                UnrealVariableWriteRoute.BlueprintDefault,
                UnrealVariableValueKind.AssetList,
                "SoundWave",
                BuildObjectPaths(UnrealSyncPathPolicy.MovieAudioFolder, movieAudioPaths),
                [],
                "视频音轨列表（与视频源同序）"),

            // 5. BGM → MusicActor 的 C++ 列表
            new(
                UnrealSyncPathPolicy.MusicPlayerAsset,
                UnrealSyncPathPolicy.MusicPlayerBgmListVariable,
                UnrealVariableWriteRoute.CdoProperty,
                UnrealVariableValueKind.AssetList,
                "SoundWave",
                BuildObjectPaths(UnrealSyncPathPolicy.BgmFolder, musicPaths),
                [],
                "BGM 列表"),

            // 6. BGM 循环起始 → 必须与上一条**等长**，全 0
            new(
                UnrealSyncPathPolicy.MusicPlayerAsset,
                UnrealSyncPathPolicy.MusicPlayerBgmLoopStartVariable,
                UnrealVariableWriteRoute.CdoProperty,
                UnrealVariableValueKind.FloatList,
                string.Empty,
                [],
                Enumerable.Repeat(0f, musicPaths.Count).ToArray(),
                "BGM 循环起始（与 BGM 列表等长，默认全 0，防止索引缺失）"),

            // 7. 环境音 → 同上的列表。
            //    注意写的是 SceneMaps（列表），**不是** SceneIndex ——
            //    后者与 AudioIndex 对称，是运行时游标（MusicPlayerC.cpp 里 BGMaps[AudioIndex] 为证）。
            new(
                UnrealSyncPathPolicy.MusicPlayerAsset,
                UnrealSyncPathPolicy.MusicPlayerSceneListVariable,
                UnrealVariableWriteRoute.CdoProperty,
                UnrealVariableValueKind.AssetList,
                "SoundWave",
                BuildObjectPaths(UnrealSyncPathPolicy.SceneEffectFolder, ambientPaths),
                [],
                "环境音列表"),

            // 8. 特殊音效 → 同目录下的另一个列表 SPSceneMaps。
            //
            // ⚠️ 这段以前**故意空着**：口述是「特殊音效和环境音位置一致，但是不需要置入变量」，
            // 所以它只走 ExsIndexMap 那张表。2026-12-05 游戏侧加了 `SPSceneMaps` 并用
            // `MusicPlayerC.cpp` 的 `SPSceneMaps[Index]` 按下标取，这条才补上。
            //
            // 索引来自剧情表的 `Scene_n` 函数，和素材库里的顺序一一对应 ——
            // 所以这里必须用**同一个** SceneEffectFolder 与同一份排好序的路径列表，
            // 不能因为"反正在一个目录里"就换个顺序。
            //
            // ExsIndexMap 那张表已经从变更计划和工程里删掉了（2026-12-05），别再加回去。
            new(
                UnrealSyncPathPolicy.MusicPlayerAsset,
                UnrealSyncPathPolicy.MusicPlayerSceneEffectListVariable,
                UnrealVariableWriteRoute.CdoProperty,
                UnrealVariableValueKind.AssetList,
                "SoundWave",
                BuildObjectPaths(UnrealSyncPathPolicy.SceneEffectFolder, soundEffectPaths),
                [],
                "特殊音效列表"),
        };

        return new UnrealSyncVariablePlan(requests, ComputeHash(requests));
    }

    /// <summary>
    /// 本地文件 → 规范对象路径（<c>/Game/.../名字.名字</c>）。
    ///
    /// 命名规则**复用老服务的实现**（<see cref="UnrealSyncService.BuildAssetObjectPath"/>）而不是
    /// 在这里重写一遍：导入端用的就是那套规则，两边一旦不一致，
    /// 变量里写的路径就会指向不存在的资产，而且是静默的。
    /// 等老服务拆开时这个方法跟着搬过来，届时只留一份。
    /// </summary>
    private static IReadOnlyList<string> BuildObjectPaths(string destinationFolder, IReadOnlyCollection<string> sourcePaths) =>
        sourcePaths.Select(path => UnrealSyncService.BuildAssetObjectPath(destinationFolder, path)).ToArray();

    private static string ComputeHash(IReadOnlyList<UnrealVariableWriteRequest> requests)
    {
        var builder = new StringBuilder("unreal-variable-plan-v3");
        foreach (var request in requests)
        {
            builder.Append('\n')
                .Append(request.TargetAssetPath).Append('|')
                .Append(request.VariableName).Append('|')
                .Append(request.Route).Append('|')
                .Append(request.Kind).Append('|')
                .Append(request.ReferenceClassName).Append('|')
                .Append(request.ReferenceKind).Append('|')
                .Append(string.Join(',', request.AssetObjectPaths)).Append('|')
                .Append(string.Join(',', request.Numbers));
        }

        return FileSystemUtility.ComputeSha256Hex(builder.ToString());
    }
}
