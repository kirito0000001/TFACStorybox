using System;
using System.Text.Json.Serialization;
using AxTools.UpdateKit;

namespace GalExcleTools;

/// <summary>音频合成器参数；各音量字段均为 0-100 的百分比。</summary>
internal sealed class VoiceMixerSettings
{
    public double Master { get; set; } = 100;

    public double Voice { get; set; } = 100;

    public double Bgm { get; set; } = 50;

    /// <summary>语音播放期间 BGM 切换到的音量档位。</summary>
    public double BgmDuringVoice { get; set; } = 50;

    /// <summary>语音播放期间保持 <see cref="Bgm"/> 档位，不切换到 <see cref="BgmDuringVoice"/>。</summary>
    public bool KeepBgmDuringVoice { get; set; }

    public double SceneSe { get; set; } = 80;

    public double Movie { get; set; } = 70;

    public double BgvNormal { get; set; } = 70;
}

/// <summary>启动后恢复到的位置。</summary>
internal enum StartupBehavior
{
    /// <summary>恢复上次打开的项目和分区。</summary>
    RestoreLastSession = 0,

    /// <summary>恢复上次打开的项目并停在项目概览。</summary>
    OpenLastProjectOverview = 1,

    /// <summary>停在项目列表。</summary>
    ShowProjectList = 2
}

internal sealed class AppSettings
{
    public string? ProjectRootPath { get; set; }

    /// <summary>旧主题字段，与 <see cref="ThemeMode"/> 配合兼容旧存档。</summary>
    public bool NightModeEnabled { get; set; }

    /// <summary>是否显示底部日志面板；日志记录始终启用。持久化键沿用旧名 <c>LogEnabled</c>。</summary>
    [JsonPropertyName("LogEnabled")]
    public bool ShowLogPanel { get; set; } = true;

    /// <summary>界面主题：<c>System</c> / <c>Light</c> / <c>Dark</c>；缺失时按 <see cref="NightModeEnabled"/> 解析。</summary>
    public string? ThemeMode { get; set; }

    /// <summary>启动后恢复到的位置。</summary>
    public StartupBehavior StartupBehavior { get; set; } = StartupBehavior.RestoreLastSession;

    /// <summary>音频合成器参数；存档缺少该段或为 null 时使用默认值。</summary>
    public VoiceMixerSettings Mixer { get; set; } = new();

    public bool ShowFullStoryChapterLength { get; set; }

    /// <summary>剧情编辑器预览是否默认显示完整立绘。</summary>
    public bool ShowFullStoryCharacterArt { get; set; }

    /// <summary>剧情编辑器预览是否默认显示 4 号位。</summary>
    public bool ShowStoryCharacterSlot4 { get; set; }

    /// <summary>剧情编辑器预览是否默认显示 5 号位。</summary>
    public bool ShowStoryCharacterSlot5 { get; set; }

    /// <summary>Adobe Audition 可执行文件路径；null 表示未配置。</summary>
    public string? AudioAuditionEditorPath { get; set; }

    /// <summary>SoundCraft 可执行文件路径；null 表示未配置。</summary>
    public string? AudioSoundCraftEditorPath { get; set; }

    /// <summary>图集打包使用的 Python 路径；null 表示自动选择随包解释器或系统 Python。</summary>
    public string? AtlasPythonPath { get; set; }

    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Stable;

    public bool UpdateAutoCheckEnabled { get; set; } = true;

    public int UpdateConnectionTimeoutSeconds { get; set; } = 60;

    public DateTimeOffset? UpdateLastCheckAt { get; set; }

    /// <summary>立绘同步形态：<c>ImageOnly</c> 或 <c>Atlas</c>；以字符串持久化，未知值按 <c>ImageOnly</c> 解析。</summary>
    public string? LustrationSyncMode { get; set; }

    /// <summary>FFmpeg 可执行文件路径；配置后仅使用该路径，null 时使用随包副本。解析逻辑见 <see cref="GalExcleTools.Services.FfmpegLocator"/>。</summary>
    public string? FFmpegPath { get; set; }

    /// <summary>上次打开的项目绝对路径；路径不存在时按未打开处理。</summary>
    public string? LastProjectPath { get; set; }

    /// <summary>上次停留的左栏分区键（<see cref="ToolboxModuleKey"/> 的名称）；未知值回退到项目概览。</summary>
    public string? LastModuleKey { get; set; }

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
