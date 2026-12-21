using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 项目发行信息文档（<c>Tools/project.release.json</c>）：
/// 类型 / 标签、预计游玩时长、语言、预计发售 / 上线日期、分级 / 内容提示、
/// 售价 / 商业模式、相关链接与系统需求。
///
/// <para>【为什么单独成文件】这些字段是发行 / 商店资料，和项目身份、项目介绍、
/// 制作人员分开存；放 <c>Tools/</c> 下会随项目包导出 / 导入一起走。</para>
/// </summary>
internal sealed class ProjectReleaseDocument
{
    public int Version { get; set; } = 1;

    /// <summary>类型 / 标签（按弹窗里的分组顺序保存，自定义排在后面）。</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>预计游玩时长（预设档位或自定义文字）。</summary>
    public string? Playtime { get; set; }

    /// <summary>支持语言（按弹窗里的分组顺序保存，自定义排在后面）。</summary>
    public List<string> Languages { get; set; } = [];

    /// <summary>预计发售 / 上线日期，<c>yyyy-MM-dd</c>；为空表示未定。</summary>
    public string? ReleaseDate { get; set; }

    /// <summary>年龄分级，例如全年龄、12+、16+、18+。</summary>
    public string? AgeRating { get; set; }

    /// <summary>内容提示标签（暴力、恐怖、性暗示等）。</summary>
    public List<string> ContentTags { get; set; } = [];

    /// <summary>商业模式，例如买断制、免费、免费 + 内购。</summary>
    public string? BusinessModel { get; set; }

    /// <summary>售价文字，例如 ¥ 38、$4.99、免费。</summary>
    public string? Price { get; set; }

    /// <summary>相关链接（官网、商店页、社媒等），按添加顺序展示。</summary>
    public List<ProjectReleaseLink> Links { get; set; } = [];

    /// <summary>最低配置文字，按行自由填写。</summary>
    public string? MinimumRequirements { get; set; }

    /// <summary>推荐配置文字，按行自由填写。</summary>
    public string? RecommendedRequirements { get; set; }
}

/// <summary>相关链接的一条：名称 + URL。</summary>
internal sealed class ProjectReleaseLink
{
    public string Title { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;
}
