using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 「文本」分区表格里的一行。
///
/// <para>
/// 【为什么不用现成的 <see cref="ProjectTextRow"/>】那个是语音/本地化页的行模型，
/// 只带"章节 / 小节 / 行号 / 文本 / 说话人"。文本分区还要显示**备注数**和（后面的）
/// 检查问题标记，并且要能直接改文本 —— 多带两三个字段就够，没必要去动语音页那个模型：
/// 它被 3000 多行语音代码用着，改一处动全身。
/// </para>
/// </summary>
    /// <param name="ChapterCode">章节代号（<c>WHK-M1</c>）。</param>
/// <param name="ChapterName">章节中文名（悬停/详情用）。</param>
/// <param name="StableRowId">行的稳定 id（<see cref="StoryRow.StableId"/>）—— 定位认它，不认行号。</param>
/// <param name="RowName">行号列（剧情 CSV 的 Name 列）。</param>
/// <param name="Section">内部小节号（1 起）。显示时走 <see cref="Services.StorySectionDisplay"/>。</param>
/// <param name="Speaker">说话人（TalkChar），空串 = 旁白。</param>
/// <param name="Text">正文（Tesxt）。</param>
/// <param name="TodoCount">这句挂了几条 TODO 备注（0 = 没有）。</param>
/// <param name="Issues">检查器命中的问题（空 = 没问题）。P3 才填。</param>
internal sealed record TextTableRow(
    string ChapterCode,
    string ChapterName,
    string StableRowId,
    string RowName,
    int Section,
    string Speaker,
    string Text,
    int TodoCount = 0,
    IReadOnlyList<TextIssue>? Issues = null)
{
    /// <summary>表格里用来认这一行的键（跨章节也唯一）。</summary>
    public string Key => $"{ChapterCode}:{StableRowId}";

    public bool HasIssues => Issues is { Count: > 0 };
}

/// <summary>
/// 一条检查结果。P3 用；先定好形状，免得后面改表。
/// </summary>
/// <param name="Kind">问题种类（见 <see cref="TextIssueKind"/>）。</param>
/// <param name="Message">给用户看的一句话。</param>
internal sealed record TextIssue(TextIssueKind Kind, string Message);

/// <summary>
/// 检查项。每种的判据写在 <c>Services/TextTableService</c> 里，一处一份。
/// </summary>
internal enum TextIssueKind
{
    /// <summary>空文本 / 纯空白。</summary>
    Empty,

    /// <summary>全项目重复（去空白后完全相同）。</summary>
    Duplicate,

    /// <summary>太长（超出一行文本框能装下的量）。</summary>
    TooLong,

    /// <summary>首尾有多余空格。</summary>
    OuterWhitespace,

    /// <summary>同一句里全角/半角标点混用。</summary>
    MixedPunctuation,

    /// <summary>说话人在角色表里找不到。</summary>
    UnknownSpeaker,

    /// <summary>花括号不配对（函数列写坏的前兆）。</summary>
    UnbalancedBraces
}

/// <summary>搜索选项：界面上那三个勾选框直连它。</summary>
internal sealed record TextSearchOptions(
    bool MatchCase = false,
    bool WholeCell = false,
    bool UseRegex = false);

/// <summary>
/// 一处命中：哪一行、命中在正文里的位置（给高亮用）。
/// <see cref="MatchIndex"/> = -1 表示这一行是因为**说话人**对上的，不在正文里
/// （页面只把它列出来，不去加粗正文）。
/// </summary>
internal sealed record TextSearchHit(
    TextTableRow Row,
    int MatchIndex,
    int MatchLength);

/// <summary>
/// 批量替换的一条预览。**只列会被改的行**（改完文本不变的行不该出现在"将修改 N 处"里）。
/// </summary>
/// <param name="BeforeText">改之前的完整正文（预览里显示前后对照）。</param>
/// <param name="AfterText">改之后的完整正文。</param>
/// <param name="Hits">这一行命中了几处（同一行可能改多处）。</param>
internal sealed record TextReplacePlanItem(
    string ChapterCode,
    string StableRowId,
    string RowName,
    int Section,
    string Speaker,
    string BeforeText,
    string AfterText,
    int Hits);

/// <summary>替换前给某一章做的备份（撤销要用）。</summary>
internal sealed record TextReplaceBackup(ChapterInfo Chapter, FolderBackupEntry Entry);

/// <summary>一次批量替换的结果。</summary>
/// <param name="Replaced">真正改了几行。</param>
/// <param name="Backups">每章一份备份，按章排重。</param>
internal sealed record TextReplaceResult(int Replaced, IReadOnlyList<TextReplaceBackup> Backups);

/// <summary>
/// 文本分区「语音标识 / 标注」的语音视图：语种列表 + 映射 + 文件存在性 + 该不该有语音。
///
/// <para>
/// 【为什么把 Map 和 FileExists 一起交给页面】判据要和语音页共用
/// <see cref="Services.VoiceCoverageService"/>（哪一行当前语种没配、别的语种配过），
/// 页面就得能看到映射；而"文件在不在"由宿主带缓存地给 —— 分帧铺表时
/// 同一行会被问好几次，不能每次打盘。
/// </para>
/// </summary>
/// <param name="Languages">项目里已配置的语种（来自 <c>Tools/voice.settings.json</c>，已归一化）。</param>
/// <param name="Map">语音映射（行 Id → 语种 → 文件路径）。</param>
/// <param name="FileExists">路径 → 文件是否还在（宿主的缓存版）。</param>
/// <param name="IsSpeakerVoiced">
/// 这一章里这个说话人是不是"该有语音"（语音设置里勾了『有语音』的角色）。
/// 旁白、没勾的角色一律 false —— 「标注未配」只标该配的，不然整屏红叉。
/// </param>
internal sealed record TextVoiceIndicatorSource(
    IReadOnlyList<string> Languages,
    ProjectVoiceMapState Map,
    Func<string, bool> FileExists,
    Func<string, string, bool> IsSpeakerVoiced);

/// <summary>
/// 右键「设置语音」的一次请求：给哪一行、写进哪个语种。
/// <paramref name="Language"/> 为 null = 菜单没有语种分支（项目只有一种语言 / 没有语种数据），
/// 由宿主沿用原规则（标识语种 → 当前语种）。
/// </summary>
internal sealed record TextVoiceSetRequest(TextTableRow Row, string? Language);
