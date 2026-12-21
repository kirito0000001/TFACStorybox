using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>
/// 项目制作人员文档（<c>Tools/project.credits.json</c>）：主创 + 自定义职位分类与成员名单。
/// </summary>
internal sealed class ProjectCreditsDocument
{
    public int Version { get; set; } = 1;

    /// <summary>主创；项目概览的「制作人员」行优先显示它。</summary>
    public string? MainCreators { get; set; }

    /// <summary>自定义分类（职位/组别），按列表顺序展示。</summary>
    public List<ProjectCreditsSection> Sections { get; set; } = [];
}

/// <summary>制作人员里的一个分类：职位或组别标题，下面是一组成员名单。</summary>
internal sealed class ProjectCreditsSection
{
    public string Title { get; set; } = string.Empty;

    public string Names { get; set; } = string.Empty;
}
