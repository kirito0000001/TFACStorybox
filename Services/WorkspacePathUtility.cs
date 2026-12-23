using System.Collections.Generic;
using System.IO;

namespace GalExcleTools.Services;

internal static class WorkspacePathUtility
{
    /// <summary>工具箱私有目录名。公开出去是为了让各处拼路径时不必再写一份字面量。</summary>
    public const string ToolsFolderName = "Tools";
    private const string BackgroundFolderName = "背景图";

    /// <summary>
    /// 道具图片的素材库文件夹。
    ///
    /// 和背景图**同一套结构**（一个文件夹一堆 png、编号即排序、备注写在文件名里），
    /// 只是文件名前缀换成了 <see cref="ImageSetPrefix.Prop"/>。
    /// 落点是 <c>ImageS/PlotUse/ItemImage</c>（见 UnrealSyncPathPolicy）。
    /// </summary>
    private const string PropImageFolderName = "道具图片";

    /// <summary>
    /// 立绘分类的目录名。公开出去是因为「图集构建缓存」要按它定位
    /// （<c>&lt;项目&gt;/Assets/立绘/&lt;角色&gt;/tool</c>，见 <see cref="AssetExtraDataService"/>）。
    /// </summary>
    public const string CharacterCategoryFolderName = "立绘";

    private const string CharacterFolderName = CharacterCategoryFolderName;
    private const string MusicFolderName = "音乐";
    private const string AmbientSoundFolderName = "环境音";
    private const string SoundEffectFolderName = "特殊音效";
    private const string FunctionFolderName = "函数";
    private const string FunctionIndexFileName = "functions.json";
    private const string AssetMetadataFileName = "asset-metadata.json";

    /// <summary>源文件账本文件名（设计 §6.0）：记录「素材 ↔ 源文件」的归属。</summary>
    private const string SourceLedgerFileName = "source-ledger.json";

    /// <summary>打包勾选状态的记忆文件。</summary>
    private const string PackageSelectionFileName = "package-selection.json";

    /// <summary>项目级浏览位置记忆（各分区上次停在哪）。</summary>
    private const string ProjectViewStateFileName = "last-view.json";
    private const string PortraitOriginalsFolderName = "PortraitOriginals";
    private const string CharacterFilterFolderName = "角色滤镜";
    private const string CharacterFilterIndexFileName = "vfx-filters.json";
    private const string VideoFolderName = "视频";

    /// <summary>
    /// 项目图标分类的目录名（<c>&lt;项目&gt;/Assets/项目图标</c>）。
    ///
    /// 【为什么它是一个素材分类】用户 2026-11-30：「项目头图和 ICON 存放的位置，
    /// 这个也算是项目的素材」—— 它们会被打进游戏、要跟着导出走、要能在素材页看见，
    /// 那么就不该躲在 <c>Tools/</c> 里当工具私有数据。
    /// </summary>
    private const string ProjectIconFolderName = "项目图标";
    private const string ChaptersFolderName = "Chapters";
    private const string UnrealBackupsFolderName = "UnrealBackups";

    /// <summary>语音响度缓存（DB 列）的目录名。</summary>
    private const string VoiceLoudnessFolderName = "VoiceLoudness";

    /// <summary>
    /// 语音「原始版」的目录名（只读副本，永不参与同步）。
    /// 旧的 <c>AudioBackups</c>（时间戳目录，每次规整复制一整章）已废弃，目录里有历史文件可直接删。
    /// </summary>
    private const string VoiceOriginalsFolderName = "VoiceOriginals";

    // ================= 项目自包含改造：新结构 =================
    //
    // 设计见 Docs/2026-11-30-项目自包含改造-设计.md。
    //
    // 这一步（施工计划第 1 步）**只新增定义，不改任何现有调用点** ——
    // 现有 getter 全都还指向老结构（素材库目录 / 项目 Tools），
    // 保证老数据照常能打开。后续步骤再逐个把调用点搬过来。
    //
    // 分区口径（设计 §二）：
    //   Tools/    工具箱私有：不进素材枚举、不同步
    //   Assets/   素材（原素材库九个分类 + 源文件）
    //   Derived/  可丢弃的派生数据：删掉不损失任何东西
    //
    // 【硬规则】Assets/ 下每个分类的目录名仍然是
    // <see cref="AssetLibraryCategoryFolderNames"/> 那份唯一清单，只换父目录。

    /// <summary>项目自包含改造后的素材根：<c>&lt;项目&gt;/Assets</c>。</summary>
    private const string AssetsFolderName = "Assets";

    /// <summary>可丢弃派生数据的根：<c>&lt;项目&gt;/Derived</c>。</summary>
    private const string DerivedFolderName = "Derived";

    /// <summary>
    /// 上面两个目录名的公开形态。
    ///
    /// 给「手上只有一串路径、没有 ProjectInfo」的场合用（比如响度缓存服务按路径定位）。
    /// 公开而不是让各处再写一遍字面量 —— 改名时就这一处要改。
    /// </summary>
    public const string AssetsFolderNamePublic = AssetsFolderName;

    /// <summary>见 <see cref="AssetsFolderNamePublic"/>。</summary>
    public const string DerivedFolderNamePublic = DerivedFolderName;

    /// <summary>
    /// 源文件分类的目录名。
    ///
    /// 【它不是普通素材分类】它是「各种程序出来的文件 + 只有的原件」，
    /// 永远不进素材枚举、永不参与同步，和分类目录同一层只是为了让用户一眼找得到。
    /// 口径见设计 §2.2：一个素材只存一份最原始的东西
    /// （有工程文件就留工程文件，只有原件就留原件）。
    /// </summary>
    private const string SourceFileFolderName = "源文件";

    // Derived 下的子目录名。全部是「删掉不损失任何东西」的数据。

    /// <summary>加工前的单份副本，永不覆盖。<c>Derived/Originals</c>。</summary>
    private const string DerivedOriginalsFolderName = "Originals";

    /// <summary>时间戳快照，可多份、可整份删。<c>Derived/Snapshots</c>。</summary>
    private const string DerivedSnapshotsFolderName = "Snapshots";

    /// <summary>响度缓存。<c>Derived/Loudness</c>。</summary>
    private const string DerivedLoudnessFolderName = "Loudness";

    /// <summary>语音去噪标记。<c>Derived/Denoise</c>。</summary>
    private const string DerivedDenoiseFolderName = "Denoise";

    /// <summary>图集产物。<c>Derived/Atlas</c>。</summary>
    private const string DerivedAtlasFolderName = "Atlas";

    /// <summary>剧情预览图磁盘缓存。<c>Derived/StoryPreviewCache</c>。</summary>
    private const string DerivedStoryPreviewFolderName = "StoryPreviewCache";

    public static string GetFolderBackupsPath(string folderPath, string backupsFolderName)
    {
        return Path.Combine(folderPath, ToolsFolderName, backupsFolderName);
    }

    public static string GetBackupMetaPath(string backupPath)
    {
        return $"{backupPath}.meta.json";
    }

    public static string GetChaptersFolderPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ChaptersFolderName);
    }

    public static string GetProjectVoiceFolderPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, "Voice");
    }

    /// <summary>
    /// 某一章某一语种的语音目录：<c>&lt;项目&gt;/Voice/{章节}/{语种}</c>。
    ///
    /// 【为什么按语种分目录】多语种之后同一个行号在每种语言里都有一条 wav。
    /// 平铺在一个目录里，文件名要么撞、要么塞一长串语种后缀；分目录之后
    /// 「当前语种」就是一个目录，枚举 / 规整 / 同步都只碰这一份。
    /// </summary>
    public static string GetProjectChapterVoiceFolderPath(ProjectInfo project, string chapterCode, string language)
    {
        return Path.Combine(
            GetProjectVoiceFolderPath(project),
            TextUtility.SanitizeCharacterFolderName(chapterCode),
            TextUtility.SanitizeCharacterFolderName(language));
    }

    /// <summary>
    /// 角色的「资产映射表」（服装 ↔ 表情/装饰的适配关系）。
    ///
    /// <para>⚠️ 用 <see cref="CharacterInfo.ResolvedAssetPath"/> 而不是 <c>Path</c>：
    /// 别名角色的目录里只有 <c>character.json</c>，图层和这张映射表都在被绑定的那个角色下。</para>
    ///
    /// <para><b>不修会怎样</b>（2026-12-03 实测）：别名打开剧情预览时，
    /// <c>CharacterAssetMapService.IsCompatible</c> 读到一张空表 → 每个表情/装饰都判成
    /// "没有适配关系" → 预览里只剩一件服装。更糟的是它还会往别名目录里
    /// <b>写一份新的 asset-map.json</b>，等于给同一个角色建了两份索引。</para>
    /// </summary>
    public static string GetCharacterAssetMapPath(CharacterInfo character)
    {
        return Path.Combine(character.ResolvedAssetPath, "asset-map.json");
    }

    /// <summary>
    /// 立绘预览图缓存目录。
    ///
    /// <para>同样用 <see cref="CharacterInfo.ResolvedAssetPath"/>：预览图是<b>图层的派生数据</b>，
    /// 图层在哪它就该在哪。别名共用的正是本体那批图层，预览图也该共用，
    /// 否则别名目录里会长出一个空的 Log_Preview。</para>
    /// </summary>
    public static string GetCharacterPortraitPreviewFolderPath(CharacterInfo character)
    {
        return Path.Combine(character.ResolvedAssetPath, "Log_Preview");
    }

    public static string GetCharacterPortraitPreviewMetaPath(CharacterInfo character)
    {
        return Path.Combine(GetCharacterPortraitPreviewFolderPath(character), "portrait-preview.meta.json");
    }

    /// <summary>
    /// 立绘图层的「初始版」备份根目录。
    ///
    /// 【新结构】<c>&lt;项目&gt;/Derived/Originals/Portrait</c>。
    /// 老结构仍然是 <c>&lt;素材库&gt;/Tools/PortraitOriginals</c>（保持原样）。
    ///
    /// 不管哪种，它都**不在角色目录里**：角色目录里放备份会被同步/枚举当成素材。
    /// </summary>
    public static string GetCharacterLayerOriginalsRootPath(AssetLibraryInfo assetLibrary)
    {
        return assetLibrary.IsProjectScoped
            ? GetProjectSourceArchiveCategoryFolderPath(assetLibrary.ProjectPath!, CharacterFolderName)
            : Path.Combine(assetLibrary.Path, ToolsFolderName, PortraitOriginalsFolderName);
    }

    /// <summary>按项目直接取立绘原始版根（迁移动作与 Diff 用）。</summary>
    public static string GetProjectPortraitOriginalsRootPath(ProjectInfo project)
    {
        return GetProjectSourceArchiveCategoryFolderPath(project, CharacterFolderName);
    }

    public static string GetCharacterLayerOriginalsFolderPath(
        AssetLibraryInfo assetLibrary,
        CharacterInfo character,
        CharacterLayerKind layerKind)
    {
        var characterCode = TextUtility.SanitizeCharacterFolderName(character.Code);
        return Path.Combine(
            GetCharacterLayerOriginalsRootPath(assetLibrary),
            characterCode,
            CharacterLayerAssetService.GetFolderName(layerKind));
    }

    public static string GetCharacterLayerOriginalPath(
        AssetLibraryInfo assetLibrary,
        CharacterInfo character,
        CharacterLayerKind layerKind,
        string layerPath)
    {
        return Path.Combine(
            GetCharacterLayerOriginalsFolderPath(assetLibrary, character, layerKind),
            Path.GetFileName(layerPath));
    }

    // ==================== 素材分类目录：新结构优先，老结构回退 ====================
    //
    // 【这一步（施工计划第 3 步）的口径】
    // 所有「某分类的目录」都从这里出去。判据只有一个：
    //   · AssetLibraryInfo.ProjectPath 有值  → 项目自包含结构 <项目>/Assets/<分类>
    //   · 为空                              → 老结构 <素材库>/<分类>
    //
    // 这样 100 多个调用点一个都不用改，而新老数据都能正确读。
    // 第 9 步删兼容层时，只要让 ProjectPath 永远有值、再把老分支删掉即可。

    /// <summary>解析一个素材分类的实际目录（新结构优先，老结构回退）。</summary>
    private static string ResolveAssetCategoryFolder(AssetLibraryInfo assetLibrary, string categoryFolderName)
    {
        return assetLibrary.IsProjectScoped
            ? Path.Combine(assetLibrary.ProjectPath!, AssetsFolderName, categoryFolderName)
            : Path.Combine(assetLibrary.Path, categoryFolderName);
    }

    public static string GetBackgroundFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, BackgroundFolderName);
    }

    public static string GetPropImageFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, PropImageFolderName);
    }

    public static string GetMusicFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, MusicFolderName);
    }

    public static string GetAmbientSoundFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, AmbientSoundFolderName);
    }

    public static string GetSoundEffectFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, SoundEffectFolderName);
    }

    public static string GetFunctionFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, FunctionFolderName);
    }

    public static string GetFunctionIndexPath(AssetLibraryInfo assetLibrary)
    {
        return Path.Combine(GetFunctionFolderPath(assetLibrary), FunctionIndexFileName);
    }

    /// <summary>
    /// 素材的扁平标签元数据（备注 + 标签）。
    ///
    /// 新结构下它是**项目级**的 <c>&lt;项目&gt;/Tools/asset-index.json</c>
    /// （原来放在素材库的 Tools 下，合并后素材库不再是独立实体）；
    /// 老结构仍然读素材库自己的 <c>Tools/asset-metadata.json</c>。
    /// </summary>
    public static string GetAssetMetadataPath(AssetLibraryInfo assetLibrary)
    {
        return assetLibrary.IsProjectScoped
            ? GetProjectAssetIndexPath(assetLibrary.ProjectPath!)
            : Path.Combine(assetLibrary.Path, ToolsFolderName, AssetMetadataFileName);
    }

    public static string GetCharacterFilterFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, CharacterFilterFolderName);
    }

    public static string GetCharacterFilterIndexPath(AssetLibraryInfo assetLibrary)
    {
        return Path.Combine(GetCharacterFilterFolderPath(assetLibrary), CharacterFilterIndexFileName);
    }

    public static string GetCharacterFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, CharacterFolderName);
    }

    public static string GetVideoFolderPath(AssetLibraryInfo assetLibrary)
    {
        return ResolveAssetCategoryFolder(assetLibrary, VideoFolderName);
    }

    public static string GetAudioFolderPath(AssetLibraryInfo assetLibrary, AudioAssetKind kind)
    {
        return kind switch
        {
            AudioAssetKind.Music => GetMusicFolderPath(assetLibrary),
            AudioAssetKind.Ambient => GetAmbientSoundFolderPath(assetLibrary),
            AudioAssetKind.SoundEffect => GetSoundEffectFolderPath(assetLibrary),
            _ => GetMusicFolderPath(assetLibrary)
        };
    }

    /// <summary>
    /// 语音页 DB 列的缓存目录。
    ///
    /// 一章一个 json（按章节代号命名）。它是**可丢弃的派生数据** —— 删掉只会让下次进页面
    /// 重新量一遍，不影响任何项目内容；所以不放进 Voice/ 里，免得被当成素材同步出去。
    ///
    /// 【新结构】<c>&lt;项目&gt;/Derived/Loudness/Voice</c>；老结构 <c>{项目}/Tools/VoiceLoudness</c>。
    /// </summary>
    public static string GetProjectVoiceLoudnessFolderPath(ProjectInfo project)
    {
        return Directory.Exists(GetProjectDerivedFolderPath(project))
            ? Path.Combine(GetProjectDerivedLoudnessFolderPath(project), "Voice")
            : Path.Combine(project.Path, ToolsFolderName, VoiceLoudnessFolderName);
    }

    /// <summary>
    /// 某一章某一语种的响度缓存文件路径。
    ///
    /// 【为什么把语种编进文件名】缓存按文件名索引，多语种下
    /// <c>Vo-001.wav</c> 在每个语种目录里都存在 —— 共用一份缓存会互相覆盖判定。
    /// 一个语种一个文件，读写逻辑不用变。
    /// </summary>
    public static string GetProjectVoiceLoudnessCachePath(ProjectInfo project, string chapterCode, string language)
    {
        return Path.Combine(
            GetProjectVoiceLoudnessFolderPath(project),
            $"{TextUtility.SanitizeCharacterFolderName(chapterCode)}__{TextUtility.SanitizeCharacterFolderName(language)}.json");
    }

    /// <summary>
    /// 语音「原始版」的存放目录。
    ///
    /// 【新结构】<c>&lt;项目&gt;/Derived/Originals/Voice/{章节}</c>
    /// （设计 §4.5 表 #1：Originals 是单份、永不覆盖的，属于可丢弃派生区）。
    /// 老结构仍是 <c>&lt;项目&gt;/Tools/VoiceOriginals/{章节}</c>。
    ///
    /// 为什么要问「迁没迁」：这一步（第 3 步）不搬数据，
    /// 老工作区里原始版还在 Tools 下，路径必须照旧能找到 —— 否则
    /// 「还原最初版」会集体失效，而且是静默的（文件不在就当没有原始版）。
    /// </summary>
    public static string GetProjectVoiceOriginalsFolderPath(ProjectInfo project, string chapterCode, string language)
    {
        // 【2026-11-30 改】语音原始版搬进源文件分区：项目/Assets/源文件/语音。
        // 它不属于任何**素材分类**（语音在 Voice/ 下，不在 Assets 里），
        // 所以源文件区允许出现清单外的目录（分类卡会把它也列出来）。
        var root = Directory.Exists(GetProjectAssetsFolderPath(project))
            ? GetProjectSourceArchiveCategoryFolderPath(project, "语音")
            : Path.Combine(project.Path, ToolsFolderName, VoiceOriginalsFolderName);
        // 语种多一层：原始版跟工作版走同一个「章节 / 语种」结构，
        // 否则两种语言的同名 wav 会互相覆盖。
        return Path.Combine(
            root,
            TextUtility.SanitizeCharacterFolderName(chapterCode),
            TextUtility.SanitizeCharacterFolderName(language));
    }

    /// <summary>旧的语音原始版目录（迁移动作要按它找，兼容期之后删）。</summary>
    public static string GetLegacyProjectVoiceOriginalsFolderPath(ProjectInfo project, string chapterCode)
    {
        return Path.Combine(
            project.Path,
            ToolsFolderName,
            VoiceOriginalsFolderName,
            TextUtility.SanitizeCharacterFolderName(chapterCode));
    }

    /// <summary>旧的语音响度缓存目录（迁移动作要按它找，兼容期之后删）。</summary>
    public static string GetLegacyProjectVoiceLoudnessFolderPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, VoiceLoudnessFolderName);
    }

    /// <summary>
    /// 语音时间戳快照的父目录（<c>VoiceFormat</c> / <c>VoiceOrphans</c> 各一类）。
    ///
    /// 【新结构】<c>&lt;项目&gt;/Derived/Snapshots/&lt;类别&gt;</c>
    /// （设计 §4.5 表 #2/#3：快照属于「可整份删掉」的派生数据）。
    /// 【老结构】<c>&lt;项目&gt;/Tools/Backups/&lt;类别&gt;</c>。
    ///
    /// 【为什么要问】迁移把历史快照搬到了 Derived，但**新产生的快照**也必须
    /// 落到同一处，否则时间一长就有两个快照目录，用户在哪个里找都找不到全部。
    /// </summary>
    public static string GetProjectVoiceSnapshotFolderPath(ProjectInfo project, string snapshotKind)
    {
        var root = Directory.Exists(GetProjectDerivedFolderPath(project))
            ? GetProjectDerivedSnapshotsFolderPath(project)
            : Path.Combine(project.Path, ToolsFolderName, "Backups");
        return Path.Combine(root, snapshotKind);
    }

    /// <summary>
    /// 素材库的**分类文件夹名** —— 唯一清单。
    ///
    /// 【为什么要有这么一份】建目录（<c>ProjectWorkspaceService.EnsureAssetLibraryCategoryFolders</c>）
    /// 和同步时读目录（<c>ImageSetService</c> / <c>AudioAssetService</c> 那一串）必须说同一件事，
    /// 而它们原来**各写一份**：2026-10-14 新加了「道具图片」分类，读的那边加了、建的这边忘了，
    /// 于是没有道具图片的素材库一同步就炸在
    /// <c>Directory.EnumerateFiles</c> 的"找不到路径 …\道具图片"上（2026-10-16 用户报的）。
    /// 现在两边都从这儿取，加分类只改这一处。
    /// </summary>
    public static IReadOnlyList<string> AssetLibraryCategoryFolderNames { get; } =
    [
        BackgroundFolderName,
        PropImageFolderName,
        CharacterFolderName,
        MusicFolderName,
        AmbientSoundFolderName,
        SoundEffectFolderName,
        FunctionFolderName,
        CharacterFilterFolderName,
        VideoFolderName,
        ProjectIconFolderName
    ];

    /// <summary>
    /// 项目图标的目录：<c>&lt;项目&gt;/Assets/项目图标</c>（头图 + ICON 都放这里）。
    /// </summary>
    public static string GetProjectIconFolderPath(ProjectInfo project)
    {
        return GetProjectIconFolderPath(project.Path);
    }

    /// <summary>同上，手上只有项目根路径时用。</summary>
    public static string GetProjectIconFolderPath(string projectRootPath)
    {
        return Path.Combine(projectRootPath, AssetsFolderName, ProjectIconFolderName);
    }

    /// <summary>
    /// 源文件下某个**用途分类**的目录：<c>&lt;项目&gt;/Assets/源文件/背景图</c>。
    ///
    /// 【为什么和 Originals 共用】用户 2026-11-30：「那些音频/BGM 的初始文件可以搬过去了」——
    /// 「替换前的初始文件」本身就是这个素材的原始件，放在 <c>Derived/Originals</c>（可丢弃区）
    /// 等于把它当垃圾。搬进 <c>Assets/源文件/&lt;用途&gt;</c> 才符合"丢了再也做不出来"的定义，
    /// 也能被备份和导出带上。
    /// </summary>
    public static string GetProjectSourceFileCategoryFolderPath(ProjectInfo project, string categoryFolderName)
    {
        return GetProjectSourceFileCategoryFolderPath(project.Path, categoryFolderName);
    }

    /// <summary>同上，手上只有项目根路径时用。</summary>
    public static string GetProjectSourceFileCategoryFolderPath(string projectRootPath, string categoryFolderName)
    {
        return Path.Combine(
            Path.Combine(projectRootPath, AssetsFolderName, SourceFileFolderName),
            categoryFolderName);
    }

    /// <summary>
    /// 工具「规整前原件」的目录名 —— 规整 / 替换素材之前留下的原件，默认隐藏、只读。
    ///
    /// 【为什么改名】用户 2026-12-08：叫「自动归档」名不副实 —— 里面装的是
    /// **规整（缩清晰度 / 重编码 / 换格式）之前的原件**，不是泛泛的归档。
    /// 目录名和界面文案一起改；老目录由
    /// <see cref="SourceArchiveMigrationService.EnsureRenamed(ProjectInfo)"/> 搬过来。
    /// </summary>
    public const string SourceArchiveFolderName = "规整前原件";

    /// <summary>
    /// 改名**之前**的目录名。只给迁移与兼容读用：见到它就搬进
    /// <see cref="SourceArchiveFolderName"/>，源文件分区里两个名字都按"只读区"处理。
    /// </summary>
    public const string LegacySourceArchiveFolderName = "自动归档";

    /// <summary>
    /// **工具规整前原件**的分类目录：<c>&lt;项目&gt;/Assets/源文件/规整前原件/&lt;分类&gt;</c>。
    ///
    /// 【为什么和人工整理的源文件分开】用户 2026-11-30：
    /// 「这个非常对，平时默认看不到，因为这个是不允许更改的」——
    /// 人工放的是"要用的原始件"，这里放的是"工具替换前留下的旧版本"，
    /// 两者混在一起就分不清哪些能改、哪些不能动。
    ///
    /// 目录隔离而不是建清单：清单要跟磁盘同步，挪一下就对不上了（漂移）。
    /// </summary>
    public static string GetProjectSourceArchiveCategoryFolderPath(ProjectInfo project, string categoryFolderName)
    {
        return GetProjectSourceArchiveCategoryFolderPath(project.Path, categoryFolderName);
    }

    /// <summary>同上，手上只有项目根路径时用（<see cref="AssetLibraryInfo.ProjectPath"/> 那种场合）。</summary>
    public static string GetProjectSourceArchiveCategoryFolderPath(string projectRootPath, string categoryFolderName)
    {
        return Path.Combine(
            Path.Combine(projectRootPath, AssetsFolderName, SourceFileFolderName, SourceArchiveFolderName),
            categoryFolderName);
    }

    /// <summary>规整前原件的根：<c>&lt;项目&gt;/Assets/源文件/规整前原件</c>。</summary>
    public static string GetProjectSourceArchiveRootPath(ProjectInfo project)
    {
        return Path.Combine(GetProjectSourceFileFolderPath(project), SourceArchiveFolderName);
    }

    /// <summary>展开成磁盘绝对路径（给"确保目录存在"用）。</summary>
    public static IReadOnlyList<string> GetAssetLibraryCategoryFolderPaths(string assetLibraryPath)
    {
        var result = new List<string>(AssetLibraryCategoryFolderNames.Count);
        foreach (var folderName in AssetLibraryCategoryFolderNames)
        {
            result.Add(Path.Combine(assetLibraryPath, folderName));
        }

        return result;
    }

    /// <summary>
    /// 同上，但**认新结构**：素材库已归项目时，分类目录在
    /// <c>&lt;项目&gt;/Assets/&lt;分类&gt;</c>，而不是 <c>&lt;素材库&gt;/&lt;分类&gt;</c>。
    ///
    /// 【为什么必须有这个重载】旧版只吃一个路径，调用点传的是
    /// <c>assetLibrary.Path</c>。项目自包含之后那个 Path 指向**项目根**，
    /// 于是「补齐分类目录」会在项目根下建出「背景图」「音乐」等九个文件夹
    /// —— 位置全错，而且建的目录不会被任何代码读到。
    /// </summary>
    public static IReadOnlyList<string> GetAssetLibraryCategoryFolderPaths(AssetLibraryInfo assetLibrary)
    {
        var result = new List<string>(AssetLibraryCategoryFolderNames.Count);
        foreach (var folderName in AssetLibraryCategoryFolderNames)
        {
            result.Add(ResolveAssetCategoryFolder(assetLibrary, folderName));
        }

        return result;
    }

    // ==================== 新结构 getter（第 1 步只新增，不改老调用点） ====================

    /// <summary>新结构的素材根：<c>&lt;项目&gt;/Assets</c>。</summary>
    public static string GetProjectAssetsFolderPath(ProjectInfo project)
    {
        return GetProjectAssetsFolderPath(project.Path);
    }

    /// <summary>按**项目根路径**取素材根，见 <see cref="GetProjectDerivedFolderPath(string)"/> 的说明。</summary>
    public static string GetProjectAssetsFolderPath(string projectPath)
    {
        return Path.Combine(projectPath, AssetsFolderName);
    }

    /// <summary>新结构下一个素材分类的目录：<c>&lt;项目&gt;/Assets/背景图</c> 等。</summary>
    public static string GetProjectAssetCategoryFolderPath(ProjectInfo project, string categoryFolderName)
    {
        return Path.Combine(GetProjectAssetsFolderPath(project), categoryFolderName);
    }

    /// <summary>源文件目录：<c>&lt;项目&gt;/Assets/源文件</c>。不进枚举、不同步。</summary>
    public static string GetProjectSourceFileFolderPath(ProjectInfo project)
    {
        return Path.Combine(GetProjectAssetsFolderPath(project), SourceFileFolderName);
    }

    /// <summary>可丢弃派生数据的根：<c>&lt;项目&gt;/Derived</c>。</summary>
    public static string GetProjectDerivedFolderPath(ProjectInfo project)
    {
        return GetProjectDerivedFolderPath(project.Path);
    }

    /// <summary>
    /// 按**项目根路径**取 Derived 目录。
    ///
    /// 给「手上只有一串路径、没有 ProjectInfo」的场合用
    /// （例如 AssetLibraryInfo 只带着 ProjectPath 字符串）。
    /// </summary>
    public static string GetProjectDerivedFolderPath(string projectPath)
    {
        return Path.Combine(projectPath, DerivedFolderName);
    }

    /// <summary><c>&lt;项目&gt;/Derived/Originals</c> —— 加工前的单份副本。</summary>
    public static string GetProjectDerivedOriginalsFolderPath(ProjectInfo project)
    {
        return GetProjectDerivedOriginalsFolderPath(project.Path);
    }

    /// <summary>按项目根路径取 <c>Derived/Originals</c>，见上面那个重载的说明。</summary>
    public static string GetProjectDerivedOriginalsFolderPath(string projectPath)
    {
        return Path.Combine(GetProjectDerivedFolderPath(projectPath), DerivedOriginalsFolderName);
    }

    /// <summary>按项目根路径取素材索引 <c>&lt;项目&gt;/Tools/asset-index.json</c>。</summary>
    public static string GetProjectAssetIndexPath(string projectPath)
    {
        return Path.Combine(projectPath, ToolsFolderName, "asset-index.json");
    }

    /// <summary><c>&lt;项目&gt;/Derived/Snapshots</c> —— 时间戳快照。</summary>
    public static string GetProjectDerivedSnapshotsFolderPath(ProjectInfo project)
    {
        return Path.Combine(GetProjectDerivedFolderPath(project), DerivedSnapshotsFolderName);
    }

    /// <summary><c>&lt;项目&gt;/Derived/Loudness</c> —— 响度缓存。</summary>
    public static string GetProjectDerivedLoudnessFolderPath(ProjectInfo project)
    {
        return Path.Combine(GetProjectDerivedFolderPath(project), DerivedLoudnessFolderName);
    }

    /// <summary><c>&lt;项目&gt;/Derived/Denoise</c> —— 语音去噪标记。</summary>
    public static string GetProjectDerivedDenoiseFolderPath(ProjectInfo project)
    {
        return Path.Combine(GetProjectDerivedFolderPath(project), DerivedDenoiseFolderName);
    }

    /// <summary><c>&lt;项目&gt;/Derived/Atlas</c> —— 图集产物。</summary>
    public static string GetProjectDerivedAtlasFolderPath(ProjectInfo project)
    {
        return Path.Combine(GetProjectDerivedFolderPath(project), DerivedAtlasFolderName);
    }

    /// <summary><c>&lt;项目&gt;/Derived/StoryPreviewCache</c> —— 剧情编辑器预览图的磁盘缓存。</summary>
    public static string GetProjectDerivedStoryPreviewFolderPath(ProjectInfo project)
    {
        return Path.Combine(GetProjectDerivedFolderPath(project), DerivedStoryPreviewFolderName);
    }

    /// <summary>
    /// 某个分类在 <c>Derived/Originals</c> 下的原始版目录
    /// （按设计 §4.5 的表分组，不按素材分类名，因为语音不在 Assets 里）。
    /// </summary>
    public static string GetProjectDerivedOriginalCategoryPath(ProjectInfo project, string originalsCategoryName)
    {
        return Path.Combine(GetProjectDerivedOriginalsFolderPath(project), originalsCategoryName);
    }

    /// <summary>
    /// 打包勾选状态的落点：<c>&lt;项目&gt;/Tools/package-selection.json</c>。
    ///
    /// 用户 2026-11-30 定「按项目记住上次勾了什么」。放 Tools 下，
    /// 不进素材枚举也不同步 —— 它只是界面偏好。
    /// </summary>
    public static string GetProjectPackageSelectionPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, PackageSelectionFileName);
    }

    /// <summary>
    /// 项目级浏览位置：<c>&lt;项目&gt;/Tools/last-view.json</c>。
    ///
    /// 跟项目走（用户 2026-11-30：按虚幻的「编辑器设置 / 项目设置」那样分）。
    /// 里面记各分区上次停留的章节与素材分类，见 <see cref="ProjectViewState"/>。
    /// </summary>
    public static string GetProjectViewStatePath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, ProjectViewStateFileName);
    }

    /// <summary>新结构下的源文件账本：<c>&lt;项目&gt;/Tools/source-ledger.json</c>。
    /// 记录「素材 ↔ 源文件」的归属（设计 §6.0）。
    /// </summary>
    public static string GetProjectSourceLedgerPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, SourceLedgerFileName);
    }

    /// <summary>新结构下统一命名的同步状态文件。</summary>
    public static string GetProjectSyncStatePath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, "sync-state.json");
    }

    /// <summary>旧结构下的同步状态文件（迁移期兼容读）。</summary>
    public static string GetLegacyProjectSyncStatePath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, "unreal-sync-state.json");
    }

    /// <summary>新结构的素材索引（备注 + 标签），原 <c>asset-metadata.json</c>。</summary>
    public static string GetProjectAssetIndexPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, "asset-index.json");
    }

    /// <summary>旧结构的素材索引文件名（迁移期兼容读）。</summary>
    public static string GetLegacyProjectAssetIndexPath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, AssetMetadataFileName);
    }

    /// <summary>当前项目是否已经迁到新结构（由 project.meta.json 里的 SchemaVersion 决定）。</summary>
    /// <remarks>
    /// 第 1 步还不实现真正的判断逻辑，留给第 3 步的解析器用；
    /// 这里先把「老结构 = 有素材库文件夹名」这条口径记下来，
    /// 免得第 3 步各处再各写一遍。
    /// </remarks>
    public static bool IsLegacyLayout(string? assetLibraryFolderName)
    {
        return !string.IsNullOrWhiteSpace(assetLibraryFolderName);
    }

    // GetUnrealBackupFolder 已删除（2026-10-12）：同步前的回退点从 zip 备份
    // 改成了全量本地提交，UnrealBackups 这个落点不再使用。
    //
    // 2026-11-30 复核：zip 式虚幻备份在 2026-10-12 就已删干净，
    // 同步前做的是「全量本地 git 提交」（UnrealSyncGitCommitService）。
    // 用户确认保留（配合 GitHub 使用，不是备份功能），所以这里只留这段说明。

    /// <summary>
    /// 同步状态文件：<c>&lt;项目&gt;/Tools/unreal-sync-state.json</c>。
    ///
    /// 【为什么有 ProjectInfo 这个重载】原来只接受 <c>UnrealSyncContext</c>，
    /// 于是这个「纯路径工具」类被迫依赖一整套同步模型
    /// （UnrealSyncModels → UnrealSyncVariablePlan → …）。
    /// 迁移执行器只需要拼路径，不该被拖进整条同步依赖链，所以拆开。
    /// </summary>
    public static string GetUnrealSyncStatePath(ProjectInfo project)
    {
        return Path.Combine(project.Path, ToolsFolderName, "unreal-sync-state.json");
    }

    /// <summary>见上面那个重载的说明；这个保留给已有调用点。</summary>
    public static string GetUnrealSyncStatePath(UnrealSyncContext context)
    {
        return GetUnrealSyncStatePath(context.Project);
    }

    public static string ToUnrealAssetPath(string contentRootPath, string contentFolderPath)
    {
        var relativePath = Path.GetRelativePath(contentRootPath, contentFolderPath)
            .Replace('\\', '/')
            .Trim('/');
        return string.IsNullOrWhiteSpace(relativePath) || relativePath == "."
            ? "/Game"
            : $"/Game/{relativePath}";
    }
}
