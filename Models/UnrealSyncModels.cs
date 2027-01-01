using System;
using System.Collections.Generic;
using GalExcleTools.Services;
using GalExcleTools.Services.Atlas;

namespace GalExcleTools;

/// <summary>
/// 一次同步要用到的全部目标信息。
///
/// <para><b><paramref name="LustrationMode"/> 为什么在上下文里</b>：立绘清单、导入组、
/// 删除组、校验四处都要按形态分流，如果每处自己去读设置，迟早出现
/// "清单按图集生成、删除按贴图算"这种半路换口径的错。形态随上下文走一遍，
/// 一次同步内就只有一个值。</para>
/// </summary>
internal sealed record UnrealSyncContext(
    string EditorPath,
    string UnrealProjectPath,
    string TargetContentFolderPath,
    string TargetAssetRoot,
    ProjectInfo Project,
    AssetLibraryInfo AssetLibrary,
    LustrationSyncMode LustrationMode);

internal sealed record UnrealSyncProgressUpdate(string Message, double Percent)
{
    /// <summary>
    /// 脚本报的阶段名（进度 JSON 里的 <c>Stage</c>，例如 ReadManifest / UpdateVoiceMaps）。
    ///
    /// 脚本在进度 JSON 里写入的阶段名，C# 侧用来显示和执行阶段日志。
    /// </summary>
    public string Stage { get; init; } = string.Empty;

    /// <summary>已完成项数（脚本报的 <c>Completed</c>）。</summary>
    public int Completed { get; init; }

    /// <summary>总项数（脚本报的 <c>Total</c>）；0 表示这一步没有可数的项。</summary>
    public int Total { get; init; }

    /// <summary>进度细节（例如当前正在导入的文件名）；没有时为空串。</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>「3/12」这种计数文案；脚本没报总数时是空串。</summary>
    public string CountText => Total > 0 ? $"{Completed}/{Total}" : string.Empty;
}

internal sealed record UnrealProjectBinding(string? EnginePath, string? ProjectPath);

/// <summary>一个导入源文件为什么进入这一轮导入组。</summary>
internal enum UnrealSyncImportReason
{
    /// <summary>不需要导入。</summary>
    None,

    /// <summary>目标 .uasset 不存在（被清理、首次导入，或资产路径随立绘形态变化）。</summary>
    TargetMissing,

    /// <summary>源文件内容哈希与上次记录不同。</summary>
    SourceChanged,

    /// <summary>状态里没有这个对象的记录（首次同步、状态被清空或换了目标工程）。</summary>
    NoPreviousRecord,

    /// <summary>点了「全部重新同步」。</summary>
    ForceFullSync,
}

internal static class UnrealSyncImportReasonExtensions
{
    public static string ToDisplayName(this UnrealSyncImportReason reason) => reason switch
    {
        UnrealSyncImportReason.TargetMissing => "目标资产缺失",
        UnrealSyncImportReason.SourceChanged => "源文件变化",
        UnrealSyncImportReason.NoPreviousRecord => "首次同步或无记录",
        UnrealSyncImportReason.ForceFullSync => "全部重新同步",
        _ => "无变化",
    };
}

internal sealed record UnrealSyncChangePlan(
    List<UnrealSyncImportGroup> ImportGroups,
    List<UnrealSyncDeleteGroup> DeleteGroups,
    List<UnrealStoryTableSyncEntry> StoryTables,
    /// <summary>
    /// "其实是同一个素材改了名"的那些项。脚本会对它们做 rename（保留引用），
    /// 而这些**旧路径已经从删除组里摘掉了** —— 不然会被"删掉旧的"那一步清掉。
    /// </summary>
    List<UnrealSyncRenameEntry> Renames,
    UnrealSyncVariablePlan VariablePlan,
    bool StoryBranchesChanged,
    List<UnrealStoryBranchSourceSyncEntry> StoryBranches,
    string StoryBranchesHash,
    bool VoiceMapsChanged,
    /// <summary>主语言（项目语种列表的第一个）→ <c>VoiceMaps</c>。</summary>
    List<UnrealVoiceMapSyncEntry> VoiceMaps,
    /// <summary>次级语言（语种列表的第二个）→ <c>VoiceSubMaps</c>；只有一个语种时是空列表。</summary>
    List<UnrealVoiceMapSyncEntry> VoiceSubMaps,
    string VoiceMapsHash,
    bool LustrationChanged,
    List<UnrealLustrationSyncEntry> LustrationRows,
    bool PortraitsChanged,
    List<UnrealLustrationSyncEntry> PortraitRows,
    string LustrationHash,
    string PortraitsHash,
    Dictionary<string, string> SourceHashes,
    /// <summary>
    /// 目标对象路径 → 源文件轻量指纹（<c>长度|mtime</c>），与 <see cref="SourceHashes"/> 一一对应。
    /// 写进状态后，下一轮只用 stat 就能判断哪些文件不用重算哈希。
    /// </summary>
    Dictionary<string, string> SourceFingerprints,
    /// <summary>
    /// 计划依赖的本地文件路径 → 轻量指纹（<c>长度|mtime</c>）。
    ///
    /// <para>包括**导入源文件**（此时与 <see cref="SourceFingerprints"/> 是同一批，只是键换成
    /// 本地路径）和**计划依赖的元数据 JSON**（角色 / 章节 / 语音映射 / 语种）——
    /// 复用一份算好的计划之前，要能直接 stat 这些路径来确认"输入没被改过"，
    /// 而不必再枚举一遍素材库。</para>
    /// </summary>
    IReadOnlyDictionary<string, string> LocalFileFingerprints,
    /// <summary>
    /// 相关目录 → 最后写入时间（UTC ticks）：源素材的祖先目录与源分类根整棵树
    /// + 目标 Content 下各分类目录。
    ///
    /// <para>文件指纹只能发现"文件被改"，发现不了"有人新增或删掉了一个文件"——
    /// 那种情况变的是**目录**的写入时间。两者合起来才够判断"这份计划还能不能直接用"。</para>
    /// </summary>
    IReadOnlyDictionary<string, string> DirectoryStamps,
    /// <summary>
    /// 这一轮**实际要写**的剧情表资产路径（增量同步时是全部表的一个子集）。
    ///
    /// <para>写状态时用它区分"真写过的表"和"这轮跳过的表"：跳过的表**不能**把
    /// 源哈希记成已同步，否则下一轮比对永远相等，那张表就再也补不回来了。</para>
    /// </summary>
    IReadOnlyCollection<string> StoryTableWriteAssets,
    /// <summary>全部剧情表的资产路径（含这轮因"没变"而跳过的），写状态时用来认出哪些键是表。</summary>
    IReadOnlyCollection<string> AllStoryTableAssets,
    /// <summary>
    /// 图集模式的索引：源图 → 图集格子。纯图片模式下是 <see cref="LustrationAtlasIndex.Empty"/>。
    ///
    /// <para>放进计划里是因为后面三处要按同一个口径算：导入组要知道哪些源图别再单张导，
    /// 删除组要知道哪些精灵算"多余的"，清单要知道每个成员该写精灵还是贴图。
    /// 三处各自重算一遍，迟早出现"按 A 建、按 B 删"。</para>
    /// </summary>
    LustrationAtlasIndex AtlasIndex,
    /// <summary>
    /// 这一轮**真正打出来的**图集（含每格的矩形）。计划/检测阶段是空的 ——
    /// 检测不该为了看差异去跑 Pillow；只有真要同步前才打，打完才有的字段。
    /// </summary>
    IReadOnlyList<LustrationAtlasPackResult> PackedAtlases,
    /// <summary>
    /// 每份图集"成员内容"的哈希：图集名 → 哈希。写进同步状态，下一轮用它判断要不要重打。
    ///
    /// <para>为什么不用 png 自己的哈希：png 是打包产物，重打一次字节就会变
    /// （时间戳、压缩顺序），拿它当判据等于每轮都重打。</para>
    /// </summary>
    IReadOnlyDictionary<string, string> AtlasHashes,
    bool IsFullSync,
    int TotalChangedItems,
    string Summary,
    List<string> ChangeItems,
    List<string> UnchangedItems)
{
    public bool HasChanges => TotalChangedItems > 0;
}

/// <summary>一个导入组：落点 + 这一批源文件。</summary>
/// <param name="Destination">目标目录（<c>/Game/...</c>）。</param>
/// <param name="Files">源文件，**顺序即导入顺序**（同名冲突时后到的覆盖先到的）。</param>
/// <param name="SoundClassPath">
/// 导入完成后要把 <c>USoundWave.SoundClass</c> 设成谁（<c>/Game/.../BGM_Class.BGM_Class</c>）。
/// 目前只有**视频音轨**用：音轨要跟 BGM 走同一个音量分类，否则游戏里音量对不上。
/// 空 = 不设。脚本按这个字段干活，不靠目录名猜。
/// </param>
internal sealed record UnrealSyncImportGroup(
    string Destination,
    List<string> Files,
    string? SoundClassPath = null,
    IReadOnlyDictionary<string, UnrealSyncImportReason>? Reasons = null)
{
    /// <summary>这个源文件为什么进导入组；没有记录时返回 <see cref="UnrealSyncImportReason.None"/>。</summary>
    public UnrealSyncImportReason ReasonForSourceFile(string sourceFile)
    {
        if (Reasons is null)
        {
            return UnrealSyncImportReason.None;
        }

        var objectPath = UnrealSyncService.BuildAssetObjectPath(Destination, sourceFile);
        return Reasons.TryGetValue(objectPath, out var reason) ? reason : UnrealSyncImportReason.None;
    }
}

/// <summary>
/// 一条"其实是同一个素材改了名"的项。
///
/// 【为什么需要它】
/// 源文件改名时对 Unreal 资产做 rename 才能保留引用；删旧导新会打断所有旧引用。
///
/// 【怎么判出来的】
/// 不用新状态字段：state.SourceHashes 是"目标对象路径 → 源文件内容哈希"，
/// 而**文件改名内容不变**，所以新目标路径的哈希会等于某个"即将被删的旧路径"的哈希。
/// 内容改过的话哈希不同，就不算改名 —— 那种本该导新删旧，是对的。
/// </summary>
/// <param name="SourceObjectPath">旧的对象路径（<c>/Game/…/旧名.旧名</c>）。</param>
/// <param name="TargetObjectPath">新的对象路径。</param>
/// <param name="DisplayName">给人看的名字，进日志与对比表。</param>
internal sealed record UnrealSyncRenameEntry(
    string SourceObjectPath,
    string TargetObjectPath,
    string DisplayName);

internal sealed record UnrealSyncDeleteGroup(string Destination, List<string> Assets);

internal sealed record UnrealStoryTableSource(ChapterInfo Chapter, List<StoryTableCsvEntry> CsvEntries);

internal sealed record UnrealStoryTableSyncEntry(
    string CsvPath,
    string TableAsset,
    string RowStruct,
    List<string> LegacyTableAssets,
    string ChapterCode,
    int Section);

internal sealed record UnrealStoryBranchRouteSyncEntry(
    string ChoiceFunction,
    string OptionKey,
    string OptionText,
    string TargetTable,
    bool RequiresChoiceCondition);

internal sealed record UnrealStoryBranchSourceSyncEntry(
    string ManagerRow,
    string SourceTable,
    List<UnrealStoryBranchRouteSyncEntry> Routes);

internal sealed record UnrealVoiceMapSyncEntry(
    string TableAsset,
    List<string?> Waves,
    int AssignedCount);

internal sealed record UnrealLinearColor(double R, double G, double B, double A);

internal sealed record UnrealLustrationSyncEntry(
    string Key,
    string Name,
    UnrealLinearColor Color,
    List<string> Cloth,
    List<string> Face,
    List<string?> Adorn);

internal sealed record UnrealSyncResult(
    int ExitCode,
    string ManifestPath,
    string ScriptPath,
    string ProgressPath,
    string ResultPath,
    string Output,
    UnrealSyncExecutionReport? Report);

internal sealed class UnrealSyncExecutionReport
{
    public int ProtocolVersion { get; set; }

    public bool Completed { get; set; }

    public bool Success { get; set; }

    public int ImportedCount { get; set; }

    public int DeletedCount { get; set; }

    public int StoryTableCount { get; set; }

    public bool StoryBranchesUpdated { get; set; }

    public bool VoiceMapsUpdated { get; set; }

    public bool LustrationUpdated { get; set; }

    public bool PortraitsUpdated { get; set; }

    /// <summary>
    /// 图集模式下**建好并保存成功的精灵数**。
    ///
    /// <para>为什么要单独对账：立绘数组里每一格都是精灵路径，少建一只就是一个空引用，
    /// 而这种缺一格在"导入计数"里完全看不出来（导入的是图集，不是精灵）。
    /// 数量对不上就直接判未完成。</para>
    /// </summary>
    public int SpritesConfirmed { get; set; }

    /// <summary>
    /// 变量列表里**这次真的写入（或确认已是最新）**的组数。
    ///
    /// 变量写入是最容易"看起来跑了、其实没写进去"的一段：C++ UPROPERTY 走 CDO 赋值、
    /// 蓝图自建变量走 GALLBlueprintVariableWriter，两条路都可能半途失败。
    /// 脚本现在把两个计数写进结果，C# 拿它和 <c>VariablePlan.Requests.Count</c> 对账 ——
    /// 写了几组必须等于计划几组，否则不能算完整完成。
    /// </summary>
    public int VariablesWritten { get; set; }

    /// <summary>值本来就一致、GALL 写入器直接跳过的组数（也算"确认过"）。</summary>
    public int VariablesUnchanged { get; set; }

    public List<string> Errors { get; set; } = [];

    public List<string> Warnings { get; set; } = [];

    /// <summary>
    /// **执行后复扫验证**的逐项结果（脚本收尾时再扫一遍实际状态写进来的）。
    ///
    /// 为什么要它：光比计数判断不了"同步成功" —— 计数能对上、内容却可能不对。
    /// 执行完重新扫描实际状态，逐项核对计划；核对不过就拒绝写入成功状态。
    /// 这里只做 Unreal 侧那一半（工具箱侧的文件本来就在本地，窗口自己看得见）。
    /// </summary>
    public List<UnrealSyncVerificationEntry> Verification { get; set; } = [];
}

/// <summary>复扫验证里的一条：计划要它变成什么样，实际扫出来是什么样。</summary>
internal sealed class UnrealSyncVerificationEntry
{
    /// <summary>给人看的名字，例如「导入 bg_01」。失败时直接报这个。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>被核对的对象路径（<c>/Game/…</c>）。</summary>
    public string ObjectPath { get; set; } = string.Empty;

    /// <summary>计划期望它在（导入项）还是期望它不在（删除项）。</summary>
    public bool ExpectPresent { get; set; }

    /// <summary>复扫时实际在不在。</summary>
    public bool Present { get; set; }

    /// <summary>这一条过没过（<c>Present == ExpectPresent</c>）。</summary>
    public bool Ok { get; set; }
}

// UnrealSyncProgressFile 已删除：进度文件现在由
// UnrealProgressFileWatcher<UnrealSyncProgressUpdate> 直接反序列化成
// UnrealSyncProgressUpdate（Message / Percent / Stage / Completed / Total 字段名一一对应，
// 多出来的 ProtocolVersion 会被忽略）。留一份镜像类只会让人以为有两个解析口径。

internal sealed class UnrealSyncState
{
    public int StateVersion { get; set; }

    public DateTimeOffset LastSyncedAt { get; set; }

    /// <summary>
    /// 记录这些哈希属于哪个 Unreal 工程。换绑另一个工程后旧哈希不再可信，
    /// 下一轮要按新工程重新验证（读取状态时发现不一致会清空哈希与指纹）。
    /// </summary>
    public string? UnrealProjectPath { get; set; }

    public string? LustrationHash { get; set; }

    public string? PortraitsHash { get; set; }

    public string? VoiceMapsHash { get; set; }

    public string? StoryBranchesHash { get; set; }

    public string? StoryBranchesAssetHash { get; set; }

    public Dictionary<string, string> SourceHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 目标对象路径 → 源文件的**轻量指纹**（<c>长度|最后写入时间</c>）。
    ///
    /// 【为什么需要它】
    /// <see cref="SourceHashes"/> 只有内容哈希，判断文件是否变化必须把文件读一遍；
    /// 轻量指纹让"长度和修改时间都没变"的文件直接沿用旧哈希。
    ///
    /// 有了这份指纹，下一轮先 stat 一下：长度和修改时间都没变，就直接沿用上一轮的哈希，
    /// 文件根本不打开。常态同步从几十秒降到几十毫秒。
    ///
    /// 【精度边界】这是"快速通道"，不是新的真相来源：只有长度与时间戳**都**相同才敢复用。
    /// 刻意保留 <c>forceFullSync</c> 这条全量重算的路 —— 怀疑缓存时点「全部重新同步」即可。
    /// </summary>
    public Dictionary<string, string> SourceFingerprints { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 剧情表资产路径 → 上一轮**写完那张表之后** .uasset 的文件哈希。
    ///
    /// 【为什么另记一份】
    /// <see cref="SourceHashes"/> 里表的哈希是"计划时按 CSV 算的源文件哈希"，
    /// 它只回答得了"CSV 变了没有"，回答不了"表里现在装的是什么"。
    /// 而表是会被外部改的：在编辑器里点一次「重新导入」、或手工改几行，
    /// CSV 一点没变、表却回到了旧版本 —— 只看 CSV 哈希就会永远跳过，
    /// 错位再也补不回来。
    ///
    /// 这里记的是**表资产自己**的指纹：它变了，说明表被动过，必须重写。
    /// </summary>
    public Dictionary<string, string> StoryTableAssetHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 图集名 → 上一轮"成员内容"的哈希。图集模式下用它决定这一轮要不要重打。
    ///
    /// <para>没有这一份的话，只有"缓存文件在不在"能判，图集改了一张图也看不出来 ——
    /// 结果就是永远拿第一次打的那张图去切，改了素材也不生效。</para>
    ///
    /// <para>没有这个字段（空字典）时每份图集都会重打一次，慢一轮但不会错。</para>
    /// </summary>
    public Dictionary<string, string> AtlasHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
