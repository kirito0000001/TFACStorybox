using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools;

/// <summary>
/// 一个项目里「上次停在哪」的记录（<c>&lt;项目&gt;/Tools/last-view.json</c>）。
///
/// 【为什么是项目级，不是应用级】用户 2026-11-30 定的口径：
/// 「跟项目走，虚幻也有编辑器设置和项目设置两种」。
/// 这些值全都在描述**这个项目里**的位置（章节代号、分类 key），
/// 放到应用级会在多个项目之间互相串。
///
/// 【跟 chapter.meta.json 的分工】
/// <c>chapter.meta.json</c> 记的是「**某一章**编辑到第几行」—— 那是章节自己的属性；
/// 这里记的是「**整个项目**上次停在哪个分区的哪一章」，是浏览位置。
/// 两者不要混。
/// </summary>
internal sealed class ProjectViewState
{
    /// <summary>结构版本，留作以后加字段时迁移用。</summary>
    public int Version { get; set; } = 1;

    /// <summary>剧情分区上次打开的章节代号。</summary>
    public string? StoryChapterCode { get; set; }

    /// <summary>语音分区上次打开的章节代号。</summary>
    public string? VoiceChapterCode { get; set; }

    /// <summary>语音页上次的筛选范围（<c>VoiceRowFilter</c> 枚举名）；null / 空 = 全部行。</summary>
    public string? VoiceFilter { get; set; }

    /// <summary>语音页按说话人筛选时的归一化说话人键；仅 <see cref="VoiceFilter"/> 为 Speaker 时有意义。</summary>
    public string? VoiceFilterSpeaker { get; set; }

    /// <summary>语音页上次停在的纵向滚动位置（像素）；0 = 顶部。</summary>
    public double VoiceScrollOffset { get; set; }

    /// <summary>本地化分区上次打开的章节代号。</summary>
    public string? LocalizationChapterCode { get; set; }

    /// <summary>本地化上次选的语种。</summary>
    public string? LocalizationLanguage { get; set; }

    /// <summary>
    /// 剧情 / 语音 / 本地化 三个分区各自停在哪一层（用户 2026-12-01）。
    ///
    /// <para>
    /// 【为什么光有 <see cref="StoryChapterCode"/> 不够】那个字段只记"哪一章"，
    /// 记不出"用户是停在章节选择页，还是已经进到那一章的详情里"。
    /// 于是点左栏时只能猜：猜"有记录就进详情"，就会把停在章节选择页的人也送进详情
    ///（用户：「我返回章节选择页然后再去其他分区，回来后就应该是章节选择页」）。
    /// </para>
    /// <para>
    /// 【值】false / 不写 = 停在**章节选择页**（分区首页）；true = 停在**章节详情**里。
    /// 和素材的层栈同一个思路：记的是"层"，不是"哪一条"。
    /// </para>
    /// </summary>
    public bool StoryInDetail { get; set; }

    /// <summary>语音分区是否停在章节详情（语义同 <see cref="StoryInDetail"/>）。</summary>
    public bool VoiceInDetail { get; set; }

    /// <summary>
    /// 配音台本页上次是在哪一章打开的。只有 <see cref="VoiceScriptOpen"/> 为 true 时
    /// 才表示停在台本页；否则只是上次打开过的章节。
    /// </summary>
    public string? VoiceScriptChapterCode { get; set; }

    /// <summary>
    /// 语音分区是否停在配音台本页。该页不占左栏，所以必须单独记一层；
    /// 它优先于 <see cref="VoiceInDetail"/>（语音文本页），进语音别的页面时要清掉。
    /// </summary>
    public bool VoiceScriptOpen { get; set; }

    /// <summary>本地化分区是否停在章节详情（语义同 <see cref="StoryInDetail"/>）。</summary>
    public bool LocalizationInDetail { get; set; }

    /// <summary>
    /// 素材分区上次停留的**整条层栈**（分类 → 角色详情 → 图层浏览 …）。
    ///
    /// <para>
    /// 【这是素材位置的**唯一**真相】以前另有一个 AssetCategoryKey 只记"进过哪个分类"，
    /// 两个字段描述同一件事，于是出现"栈说在根、key 说在背景图"的分裂状态
    ///（用户 2026-12-05：「点进背景图后离开分区再回来就到根页面了」）。
    /// 现在分类信息只随 <c>CategoryItems</c> 这一层走，不再单存一个 key。
    /// </para>
    /// <para>
    /// 【存的是描述，不是对象】只留"能重新打开它"的最小信息：层类型 + 角色代号 +
    /// 图层种类 + 相对路径。路径一律**相对项目根**存，换机器、挪项目都还对得上。
    /// 恢复时解析不出来（角色被删、文件没了）就把整条栈截到还能用的最后一层。
    /// </para>
    /// </summary>
    public List<AssetLayerState> AssetLayers { get; set; } = [];

    /// <summary>
    /// 源文件分区上次停留的目录，**相对 <c>Assets/源文件</c>**，用 <c>/</c> 分隔。
    /// 空 = 停在根目录。
    ///
    /// <para>
    /// 【为什么记相对路径】绝对路径在换机器、挪项目之后就不对了；
    /// 而 <c>图像/背景</c> 这种相对路径两边都对得上，找不到就当根目录。
    /// </para>
    /// <para>
    /// 【为什么现在才加】源文件分区 2026-11-30 建起来时就没接这条记忆
    ///（其它分区都有：剧情记章节、素材记分类），于是每次进分区都从根目录开始翻。
    /// 2026-12-03 用户：「各个页面的记录功能又丢了，我每次都得从根目录开始翻」。
    /// 实测 <c>last-view.json</c> 里确实没有这一项 —— 不是丢了，是从来没写过。
    /// </para>
    /// </summary>
    public string? SourceFolderPath { get; set; }

    /// <summary>复制一份，避免调用方拿到内部引用后随手改。</summary>
    public ProjectViewState Clone()
    {
        return new ProjectViewState
        {
            Version = Version,
            StoryChapterCode = StoryChapterCode,
            VoiceChapterCode = VoiceChapterCode,
            VoiceFilter = VoiceFilter,
            VoiceFilterSpeaker = VoiceFilterSpeaker,
            VoiceScrollOffset = VoiceScrollOffset,
            LocalizationChapterCode = LocalizationChapterCode,
            LocalizationLanguage = LocalizationLanguage,
            SourceFolderPath = SourceFolderPath,
            AssetLayers = AssetLayers.Select(layer => layer with { }).ToList(),
            StoryInDetail = StoryInDetail,
            VoiceInDetail = VoiceInDetail,
            VoiceScriptChapterCode = VoiceScriptChapterCode,
            VoiceScriptOpen = VoiceScriptOpen,
            LocalizationInDetail = LocalizationInDetail
        };
    }

    /// <summary>两份内容是否等价（用来避免无谓的写盘）。</summary>
    public bool ContentEquals(ProjectViewState? other)
    {
        if (other is null)
        {
            return false;
        }

        return string.Equals(StoryChapterCode, other.StoryChapterCode, StringComparison.Ordinal) &&
               string.Equals(VoiceChapterCode, other.VoiceChapterCode, StringComparison.Ordinal) &&
               string.Equals(VoiceFilter, other.VoiceFilter, StringComparison.Ordinal) &&
               string.Equals(VoiceFilterSpeaker, other.VoiceFilterSpeaker, StringComparison.OrdinalIgnoreCase) &&
               VoiceScrollOffset.Equals(other.VoiceScrollOffset) &&
               string.Equals(LocalizationChapterCode, other.LocalizationChapterCode, StringComparison.Ordinal) &&
               string.Equals(LocalizationLanguage, other.LocalizationLanguage, StringComparison.Ordinal) &&
               string.Equals(SourceFolderPath, other.SourceFolderPath, StringComparison.Ordinal) &&
               LayerListsEqual(AssetLayers, other.AssetLayers) &&
               StoryInDetail == other.StoryInDetail &&
               VoiceInDetail == other.VoiceInDetail &&
               string.Equals(VoiceScriptChapterCode, other.VoiceScriptChapterCode, StringComparison.Ordinal) &&
               VoiceScriptOpen == other.VoiceScriptOpen &&
               LocalizationInDetail == other.LocalizationInDetail;
    }

    /// <summary>层栈逐项比。record 的 == 是按值比，所以直接 SequenceEqual 就够。</summary>
    private static bool LayerListsEqual(List<AssetLayerState>? left, List<AssetLayerState>? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.SequenceEqual(right);
    }
}

/// <summary>
/// 素材层栈里的一层的**可存描述**。
///
/// <para>
/// 【为什么不用 <c>AssetLibraryLayerEntry</c> 直接序列化】那是运行期的 record，
/// 里面挂着 <c>CharacterInfo</c> / 枚举 / 绝对路径 —— 存进 json 又长又脆
///（换机器路径全废）。这里只留"重新打开它需要的最小信息"：
/// 层类型 + 角色代号 + 图层种类 + 相对路径。
/// </para>
/// </summary>
internal sealed record AssetLayerState(
    string Kind,
    string? CategoryKey = null,
    string? CharacterCode = null,
    int? LayerKind = null,
    string? RelativePath = null,
    string? FunctionId = null,
    int? AudioKind = null,
    bool IsNewFunction = false);
