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
    /// 素材分区上次停留的分类 key（<c>backgrounds</c> / <c>music</c> …）。
    /// 空 = 停在分类卡首页。
    /// </summary>
    public string? AssetCategoryKey { get; set; }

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
            AssetCategoryKey = AssetCategoryKey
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
               string.Equals(AssetCategoryKey, other.AssetCategoryKey, StringComparison.Ordinal);
    }
}
