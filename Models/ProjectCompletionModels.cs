using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>项目形态：完结型有一个终点，持续更新型没有。</summary>
internal static class ProjectCompletionKinds
{
    public const string Finite = "finite";

    public const string Ongoing = "ongoing";
}

/// <summary>完结型项目的完成度来源。</summary>
internal static class ProjectCompletionSources
{
    public const string Auto = "auto";

    public const string Manual = "manual";
}

/// <summary>项目当前状态（人工四选一）：规划 / 制作 / 完善 / 封包。</summary>
internal static class ProjectCurrentStates
{
    public const string Planning = "planning";

    public const string Production = "production";

    public const string Polish = "polish";

    public const string Packaging = "packaging";

    public static string Normalize(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            Planning or "规划" => Planning,
            Polish or "完善" => Polish,
            Packaging or "封包" => Packaging,
            _ => Production
        };
    }

    public static string DisplayName(string? value)
    {
        return Normalize(value) switch
        {
            Planning => "规划",
            Polish => "完善",
            Packaging => "封包",
            _ => "制作"
        };
    }
}

/// <summary>
/// 项目完成度设置（存 <c>Tools/project.meta.json</c> 的 <c>Completion</c> 对象）。
///
/// <para>【为什么形态和来源分开】形态决定「完成度是什么意思」：完结型是整部作品的进度，
/// 持续更新型只是当前阶段（EP2 / 第一章）的进度。来源决定完结型那个数字从哪来：
/// 自动估算，还是自己填。两者互不影响，旧项目缺字段时按「完结型 + 自动」处理。</para>
///
/// <para>【字段全部可空/有默认值】老 meta 里没有这个对象，读出来就是默认值，不需要迁移。
/// Kind / Source 存字符串而不是枚举数字：以后加值、改顺序时老配置仍然认得出。</para>
/// </summary>
internal sealed record ProjectCompletionSettings
{
    /// <summary>完结型 / 持续更新型，见 <see cref="ProjectCompletionKinds"/>。</summary>
    public string Kind { get; init; } = ProjectCompletionKinds.Finite;

    /// <summary>完结型的来源：自动 / 手动，见 <see cref="ProjectCompletionSources"/>。</summary>
    public string Source { get; init; } = ProjectCompletionSources.Auto;

    /// <summary>完结型手动完成度（0–100；null = 还没填）。</summary>
    public int? ManualPercent { get; init; }

    /// <summary>项目当前状态：规划 / 制作 / 完善 / 封包，见 <see cref="ProjectCurrentStates"/>。</summary>
    public string CurrentState { get; init; } = ProjectCurrentStates.Production;

    /// <summary>持续更新型的当前阶段名（EP2 / 第一章 / v0.4…）。</summary>
    public string? StageName { get; init; }

    /// <summary>持续更新型的阶段进度（0–100；null = 只显示阶段名或「持续更新中」）。</summary>
    public int? StagePercent { get; init; }

    public bool IsOngoing => string.Equals(Kind, ProjectCompletionKinds.Ongoing, StringComparison.OrdinalIgnoreCase);

    public bool IsManual => string.Equals(Source, ProjectCompletionSources.Manual, StringComparison.OrdinalIgnoreCase);

    /// <summary>把读进来的值收成合法状态：认不出的形态/来源退回默认，百分比夹到 0–100，空串变 null。</summary>
    public ProjectCompletionSettings Normalize()
    {
        return new ProjectCompletionSettings
        {
            Kind = IsOngoing ? ProjectCompletionKinds.Ongoing : ProjectCompletionKinds.Finite,
            Source = IsManual ? ProjectCompletionSources.Manual : ProjectCompletionSources.Auto,
            ManualPercent = ClampPercent(ManualPercent),
            CurrentState = ProjectCurrentStates.Normalize(CurrentState),
            StageName = string.IsNullOrWhiteSpace(StageName) ? null : StageName.Trim(),
            StagePercent = ClampPercent(StagePercent)
        };
    }

    private static int? ClampPercent(int? value)
    {
        return value is null ? null : Math.Clamp(value.Value, 0, 100);
    }
}

/// <summary>自动估算的一个分项。</summary>
/// <param name="Key">稳定键：story / assets / voice / localization。</param>
/// <param name="Label">给用户看的名称。</param>
/// <param name="Weight">默认权重（百分数）。</param>
/// <param name="Percent">0–100；null = 没有可用的数据，不在综合值里参与。</param>
/// <param name="Detail">口径说明 / 实际计数，弹窗里显示在名称下面。</param>
internal sealed record ProjectCompletionComponent(
    string Key,
    string Label,
    int Weight,
    double? Percent,
    string Detail)
{
    public bool HasData => Percent.HasValue;
}

/// <summary>一次自动估算的结果：四个分项 + 按有效项归一后的综合值。</summary>
internal sealed record ProjectCompletionEvaluation(
    IReadOnlyList<ProjectCompletionComponent> Components,
    double? AutoPercent)
{
    public static ProjectCompletionEvaluation Empty { get; } = new([], null);

    /// <summary>四舍五入到整数的自动值；null = 没有任何分项有数据。</summary>
    public int? RoundedAutoPercent => AutoPercent is null
        ? null
        : (int)Math.Round(AutoPercent.Value, MidpointRounding.AwayFromZero);
}
