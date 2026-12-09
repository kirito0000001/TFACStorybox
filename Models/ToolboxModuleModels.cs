namespace GalExcleTools;

internal enum ToolboxModuleKey
{
    /// <summary>项目概览 —— 左栏第一分区，未选项目时的唯一入口。</summary>
    Workbench,

    /// <summary>素材（原「素材库」）。</summary>
    AssetLibrary,

    /// <summary>剧情：章节卡 → 剧情编辑器。</summary>
    StoryEditor,

    /// <summary>
    /// 文本：全项目剧情文本的表格化工作台，用来查找和批量修改
    /// （用户 2026-12-08 定，设计见 Docs/2026-12-08-文本分区-设计.md）。
    ///
    /// 【和「剧情」的分工】剧情编辑器负责写（逐句、素材、分支、预览），
    /// 这边负责查账：一屏一章、跨章搜、直接改正文、导出。
    /// </summary>
    Text,

    /// <summary>语音：章节卡 → 按章节维护 wav 映射。</summary>
    Voice,

    /// <summary>本地化：章节卡 → 按章节维护目标语言文本。</summary>
    Localization,

    /// <summary>
    /// 源文件：按素材用途分类的原始件（psd/clip/ai/原图）。
    /// 设计见 Docs/2026-11-30-项目自包含改造-设计.md §8。
    /// </summary>
    SourceFiles,

    UnrealSync,

    /// <summary>
    /// 协作：版本管理、推送、更新与合并请求（用户 2026-12-09：
    /// 「给左分区新建一个 git 区」）。
    ///
    /// 【为什么排在「整合」之后】它管的是「做完的东西怎么汇合、怎么交给别人」，
    /// 和虚幻同步台同属收尾阶段，不是制作流程里的某一步。
    /// </summary>
    Collaboration,

    /// <summary>工具箱 —— 加工工具的集中入口（本轮留占位）。</summary>
    Toolbox,

    Settings
}

internal enum ToolboxModuleCategory
{
    Shell,
    Project,
    Asset,
    Story,
    Integration,
    Settings
}

/// <summary>
/// 左栏分组。只在界面上分组用，不参与任何数据判断。
///
/// 【为什么要显式列出来】用户 2026-11-30 定的左栏是「选项目 → 素材 → 剧情 →
/// 语音 → 本地化 → 同步」这条制作顺序，靠 Items 的排列表达。
/// 写成一个枚举而不是散在 XAML 里，是为了让「哪些项属于制作流程」
/// 这件事在代码里说得清 —— 加项时也知道该插在哪一段。
/// </summary>
internal enum ToolboxModuleGroup
{
    /// <summary>第一分区：项目概览，单独一组。</summary>
    Overview,

    /// <summary>制作流程：素材 / 剧情 / 语音 / 本地化。</summary>
    Production,

    /// <summary>整合：虚幻同步台。</summary>
    Integration,

    /// <summary>协作：版本管理、推送与合并请求（最后一个制作分组）。</summary>
    Collaboration,

    /// <summary>页脚：工具箱 / 整体设置。不参与前几组的启用判断。</summary>
    Footer
}

internal sealed record ToolboxModuleDefinition(
    ToolboxModuleKey Key,
    string Tag,
    string DisplayName,
    ToolboxModuleCategory Category,
    string Description)
{
    /// <summary>左栏分组；默认 Production，免得每加一项都要想它归哪组。</summary>
    public ToolboxModuleGroup Group { get; init; } = ToolboxModuleGroup.Production;

    /// <summary>
    /// 是否要求「已经选中项目」才能进入。
    ///
    /// true 的项在没选项目时应当**禁用**（用户 2026-11-30 明确：没选项目根本进不去）。
    /// 「项目概览」「工具箱」「整体设置」不需要项目。
    /// </summary>
    public bool RequiresProject { get; init; } = true;
}
