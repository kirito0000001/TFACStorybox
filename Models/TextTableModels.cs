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
/// <param name="ChapterCode">章节代号（<c>WHK-M1-00</c>）。</param>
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

/// <summary>一处命中：哪一行、命中在正文里的位置（给高亮用）。</summary>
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
