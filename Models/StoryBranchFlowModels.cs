using System.Collections.Generic;

namespace GalExcleTools;

internal enum StoryBranchSectionKind
{
    Sequential,
    Choice,
    Branch,
    Common,
    Custom,
    Terminal
}

internal sealed record StoryBranchFlowOption(
    string ChoiceFunction,
    int OptionIndex,
    string OptionKey,
    string Text,
    int? ExplicitTargetSection,
    int? EffectiveTargetSection,
    bool UsesInferredCommon);

internal sealed record StoryBranchSectionFlow(
    int Section,
    string FirstRowId,
    string FirstSentencePreview,
    StoryBranchSectionKind Kind,
    int? DefaultTargetSection,
    List<StoryBranchFlowOption> Options);

internal sealed record StoryChapterBranchFlow(
    List<StoryBranchSectionFlow> Sections,
    List<string> Issues,
    /// <summary>
    /// 找不到触发行的选项组的全部选项（2026-12-08）。
    ///
    /// <para>这些组还在 <c>ChoiceNotes</c> 里，但正文已经没有任何一句写它们的 Choice 函数了
    /// —— 多半是删小节 / 删行时把触发行一起删掉了。以前它们只会变成一条 issues 文案，
    /// **界面上完全看不到、也改不了**；现在单独接过来，在树末尾挂成"未找到触发行"分组。</para>
    /// </summary>
    List<StoryBranchFlowOption> OrphanOptions);
