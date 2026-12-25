using System;
using System.Text.Json.Serialization;
using AxTools.UpdateKit;

namespace GalExcleTools;

/// <summary>
/// 「音频合成器」的通道音量（0~100，百分比）。
///
/// 口径对齐商业 GAL 的设置页（2026-11-07 参考《ライムライト・レモネード・ジャム》）：
/// 每个通道都是**独立百分比**，实际音量 = 主音量 × 通道音量。
/// 默认值也照抄他们：语音 100、BGM 50、SE（系统）50、影像 70。
/// </summary>
internal sealed class VoiceMixerSettings
{
    public double Master { get; set; } = 100;

    public double Voice { get; set; } = 100;

    public double Bgm { get; set; } = 50;

    /// <summary>语音播放时 BGM 降到的音量（游戏里的 ducking）。</summary>
    public double BgmDuringVoice { get; set; } = 50;

    /// <summary>勾上 = 语音播放时**不**降低 BGM（对应设置页那句「不降低BGM音量」）。</summary>
    public bool KeepBgmDuringVoice { get; set; }

    public double SceneSe { get; set; } = 80;

    public double SystemVoice { get; set; } = 100;

    public double Movie { get; set; } = 70;

    public double Performance { get; set; } = 100;

    public double BgvNormal { get; set; } = 70;

    public double BgvScene { get; set; } = 70;
}

/// <summary>启动完成时停在哪一页。</summary>
internal enum StartupBehavior
{
    /// <summary>恢复上次打开的项目和分区（原有行为）。</summary>
    RestoreLastSession = 0,

    /// <summary>恢复上次打开的项目，但停在项目概览。</summary>
    OpenLastProjectOverview = 1,

    /// <summary>总是先看到项目列表。</summary>
    ShowProjectList = 2
}

internal sealed class AppSettings
{
    public string? ProjectRootPath { get; set; }

    public bool NightModeEnabled { get; set; }

    /// <summary>是否显示底部工作区路径栏（保留历史值；设置页不再提供开关）。</summary>
    public bool ShowWorkspacePath { get; set; } = true;

    /// <summary>
    /// 是否显示底部输出日志面板。
    ///
    /// 日志记录本身始终开启：每条日志照常写入 runtime.log 并留在本次运行的内存队列里；
    /// 这个值只决定面板是否显示。JSON 键继续用旧名 <c>LogEnabled</c>，保证老设置可直接读入。
    /// </summary>
    [JsonPropertyName("LogEnabled")]
    public bool ShowLogPanel { get; set; } = true;

    /// <summary>
    /// 界面主题：<c>System</c> / <c>Light</c> / <c>Dark</c>。
    /// 老版本没有这个字段，读到时按 <see cref="NightModeEnabled"/> 兼容。
    /// </summary>
    public string? ThemeMode { get; set; }

    /// <summary>启动完成时停在项目列表、上次项目概览，还是完整恢复上次项目和分区。</summary>
    public StartupBehavior StartupBehavior { get; set; } = StartupBehavior.RestoreLastSession;

    /// <summary>
    /// 源文件分区里要不要显示「规整前原件」目录（设计 §9.7）。
    /// 设置页不再提供开关；保留历史配置值，默认隐藏只读旧版本目录。
    /// </summary>
    public bool ShowSourceArchive { get; set; }
    /// <summary>音频合成器各通道音量；老存档没有这一段时用默认值。</summary>
    public VoiceMixerSettings Mixer { get; set; } = new();

    public double AssetLibraryScrollSpeedMultiplier { get; set; } = 1.5;

    public double StoryTextFontSize { get; set; } = 20;

    public bool ShowFullStoryChapterLength { get; set; }

    /// <summary>剧情编辑器预览默认显示完整立绘（不勾就只显示上半身）。</summary>
    public bool ShowFullStoryCharacterArt { get; set; }

    /// <summary>剧情编辑器预览默认显示 4 号位。</summary>
    public bool ShowStoryCharacterSlot4 { get; set; }

    /// <summary>剧情编辑器预览默认显示 5 号位。</summary>
    public bool ShowStoryCharacterSlot5 { get; set; }

    /// <summary>外部音频编辑器：Audition 的 exe 路径；留空时对应菜单项提示去配置。</summary>
    public string? AudioAuditionEditorPath { get; set; }

    /// <summary>外部音频编辑器：SoundCraft 的 exe 路径。</summary>
    public string? AudioSoundCraftEditorPath { get; set; }

    /// <summary>图集打包用 Python；留空走随包解释器 / 系统 Python。</summary>
    public string? AtlasPythonPath { get; set; }

    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Stable;

    public bool UpdateAutoCheckEnabled { get; set; } = true;

    public int UpdateConnectionTimeoutSeconds { get; set; } = 60;

    public DateTimeOffset? UpdateLastCheckAt { get; set; }

    public string? UpdateLastStatus { get; set; }

    /// <summary>
    /// 立绘同步形态：<c>ImageOnly</c>（默认，一张图一张贴图）/ <c>Atlas</c>（合集打成图集、成员拆成精灵）。
    ///
    /// 【为什么存在这里、还存字符串】
    /// 它是同步策略（不属于某个项目的绑定），所以放应用设置里，切一次以后都按它走。
    /// 存字符串不存枚举数字：枚举以后加值、调顺序时，
    /// 老配置里的 "Atlas" 还认得出，存数字就会指到别的形态上。
    /// 认不出来的值一律按纯图片走（见 <see cref="LustrationSyncModeExtensions.Parse"/>）。
    /// </summary>
    public string? LustrationSyncMode { get; set; }

    /// <summary>
    /// 语音规整用的 ffmpeg.exe。留空 = 用随包副本（<c>Tools\Audio\ffmpeg\ffmpeg.exe</c>）。
    ///
    /// 配过就**只认配的那个**、不偷偷回落到随包版本 —— 否则用户「明明改了路径却没生效」，
    /// 而且不知道为什么。解析顺序的唯一实现在 <c>Services/Audio/FfmpegLocator</c>。
    /// </summary>
    public string? FFmpegPath { get; set; }

    /// <summary>
    /// **上次打开的项目**的绝对路径（机器级记忆）。
    ///
    /// 【它解决什么】以前重启后永远是空工作台，每次都要重新点一次项目卡。
    /// 现在启动时按它恢复当前项目：左栏解锁、分区1 直接显示该项目概览。
    ///
    /// 【为什么是绝对路径而不是文件夹名】工作区根可以换；存路径最直白，
    /// 找不到就当没有（静默清空，不打扰）。
    ///
    /// 【它不负责同步台的项目】同步台只跟当前打开的项目走，不再另存一个"同步台选的项目"；
    /// 项目 → 虚幻工程的绑定写在各自 <c>project.meta.json</c> 里。
    /// </summary>
    public string? LastProjectPath { get; set; }

    /// <summary>
    /// 上次停在哪个左栏分区（<c>ToolboxModuleKey</c> 的名字）。
    ///
    /// 重启后直接回到那个分区，而不是永远回到项目概览。认不出来就回项目概览。
    /// </summary>
    public string? LastModuleKey { get; set; }

    /// <summary>
    /// git 提交身份的名字（协作功能，2026-12-09）。
    ///
    /// 【为什么放应用设置】它是「这台机器上默认用谁的身份提交」，
    /// 换项目不用重填；仓库自己的 .git/config 优先，这里只是兜底。
    /// </summary>
    public string? GitUserName { get; set; }

    /// <summary>git 提交身份的邮箱，和 <see cref="GitUserName"/> 一起用。</summary>
    public string? GitUserEmail { get; set; }

    /// <summary>
    /// GitHub OAuth App 的 client_id（Device Flow 用，公开值、不是 secret）。
    ///
    /// 【为什么让用户自己填】程序不内置任何凭据；用户在 GitHub 建一个 OAuth App、
    /// 勾上 Device Flow，把 client_id 填进来即可。填一次本机记住。
    /// </summary>
    public string? GitHubOAuthClientId { get; set; }
}

internal sealed class ProjectMeta
{
    public string? ProjectName { get; set; }

    public string? ProjectCode { get; set; }

    public string? ThumbnailFileName { get; set; }

    public string? AssetLibraryName { get; set; }

    public string? AssetLibraryFolderName { get; set; }

    public string? UnrealEnginePath { get; set; }

    public string? UnrealProjectPath { get; set; }

    public DateTime LastEditedAt { get; set; }

    /// <summary>最近一次打开该项目的时间；只用于「上次打开」显示与项目列表排序，不等于修改时间。</summary>
    public DateTime? LastOpenedAt { get; set; }

    /// <summary>
    /// 小预览开关。
    ///
    /// 【为什么搬到项目里】它原来在 <c>素材库/Tools/asset-library.meta.json</c>。
    /// 项目自包含改造之后素材库不再是独立实体，这个开关若不跟着搬，
    /// 删掉素材库目录就等于把用户「启用了小预览」的选择丢了。
    /// </summary>
    public bool IsPortraitPreviewEnabled { get; set; }

    /// <summary>
    /// 结构版本。缺省 0/1 = 老结构（素材在外部素材库目录）；2 = 项目自包含。
    ///
    /// 【判断口径】代码里真正的判据是「项目里有没有 <c>Assets/</c>」——
    /// 那个目录只由迁移动作创建，比版本号更难造假。
    /// 这个字段是给人看的留痕，以及给将来的二次结构升级留位。
    /// </summary>
    public int SchemaVersion { get; set; }

    /// <summary>项目 ICON 的文件名（存 <c>Tools/</c> 下）。和 <see cref="ThumbnailFileName"/> 分开：头图是详情页大版图，ICON 是列表/标题用的小方图。</summary>
    public string? IconFileName { get; set; }

    /// <summary>项目介绍（长文本）。</summary>
    public string? Intro { get; set; }

    /// <summary>制作人员（长文本）。</summary>
    public string? Credits { get; set; }

    /// <summary>平台（长文本）。</summary>
    public string? Platform { get; set; }

    /// <summary>项目完成度设置（可选；旧项目缺省按完结型 + 自动处理）。</summary>
    public ProjectCompletionSettings? Completion { get; set; }
}

internal sealed class ChapterMeta
{
    public string? ChapterName { get; set; }

    public string? ChapterCode { get; set; }

    public string? ChapterType { get; set; }

    public DateTime LastEditedAt { get; set; }

    public int LastEditedRowIndex { get; set; }

    /// <summary>章节海报封面的文件名（存在章节文件夹里）；没设置时为空。</summary>
    public string? CoverFileName { get; set; }

    /// <summary>记住的自定义代号；代号里关掉自定义代号时这里仍保留，方便下次重新打开。</summary>
    public string? CustomCode { get; set; }
}
