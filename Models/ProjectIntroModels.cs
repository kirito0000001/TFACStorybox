using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 项目介绍文档（<c>Tools/project.intro.json</c>）：一句话简介 + 自定义分类正文。
/// </summary>
internal sealed class ProjectIntroDocument
{
    public int Version { get; set; } = 1;

    /// <summary>一句话简介；项目概览的「项目介绍」行显示它。</summary>
    public string? Summary { get; set; }

    /// <summary>自定义分类，按列表顺序展示。</summary>
    public List<ProjectIntroSection> Sections { get; set; } = [];
}

/// <summary>项目介绍里的一个分类：用户自己起标题，正文是多行文本。</summary>
internal sealed class ProjectIntroSection
{
    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;
}
