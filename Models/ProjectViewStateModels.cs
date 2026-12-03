using System;
using System.Collections.Generic;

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
    /// 和素材的 <see cref="AssetCategoryKey"/> 同一个思路：记的是"层"，不是"哪一条"。
    /// </para>
    /// </summary>
    public bool StoryInDetail { get; set; }

    /// <summary>语音分区是否停在章节详情（语义同 <see cref="StoryInDetail"/>）。</summary>
    public bool VoiceInDetail { get; set; }

    /// <summary>本地化分区是否停在章节详情（语义同 <see cref="StoryInDetail"/>）。</summary>
    public bool LocalizationInDetail { get; set; }

    /// <summary>
    /// 素材分区上次停留的分类 key（<c>backgrounds</c> / <c>music</c> …）。
    /// 空 = 停在分类卡首页。
    /// </summary>
    public string? AssetCategoryKey { get; set; }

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
    /// 实测 <c>last-view.json</c> 里确实只有 <c>AssetCategoryKey</c>，没有这个——
    /// 不是丢了，是从来没写过。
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
            LocalizationChapterCode = LocalizationChapterCode,
            LocalizationLanguage = LocalizationLanguage,
            AssetCategoryKey = AssetCategoryKey,
            SourceFolderPath = SourceFolderPath,
            StoryInDetail = StoryInDetail,
            VoiceInDetail = VoiceInDetail,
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
               string.Equals(LocalizationChapterCode, other.LocalizationChapterCode, StringComparison.Ordinal) &&
               string.Equals(LocalizationLanguage, other.LocalizationLanguage, StringComparison.Ordinal) &&
               string.Equals(AssetCategoryKey, other.AssetCategoryKey, StringComparison.Ordinal) &&
               string.Equals(SourceFolderPath, other.SourceFolderPath, StringComparison.Ordinal) &&
               StoryInDetail == other.StoryInDetail &&
               VoiceInDetail == other.VoiceInDetail &&
               LocalizationInDetail == other.LocalizationInDetail;
    }
}
