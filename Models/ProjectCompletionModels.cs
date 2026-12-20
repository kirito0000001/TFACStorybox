using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>项目形态：完结型有一个终点，持续更新型没有。</summary>
internal static class ProjectCompletionKinds
{
    public const string Finite = "finite";

    public const string Ongoing = "ongoing";
}

/// <summary>完成度来源：自动估算或手动填写。</summary>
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
/// 自动完成度用的一组目标数字。
///
/// <para>【零/负数 = 无】所有目标都是「可空」：没填（或填 0）表示这一项不参与计算；
/// 不做事先的默认值，避免把没规划的项目算成 0%。</para>
///
/// <para>【配音是百分比】<see cref="VoicePercent"/> 是「正文行里预计有多少比例要配音」，
/// 不是句数（句数没人预估得准）；实际覆盖率 / 目标占比 就是这一项的达成率。</para>
/// </summary>
internal sealed record ProjectCompletionTargets
{
    /// <summary>预估正文总字数（完结型）或本章字数（持续更新型）。</summary>
    public int? WordCount { get; init; }

    /// <summary>预计配音行占正文行数的百分比（1–100；空 = 不做配音）。</summary>
    public int? VoicePercent { get; init; }

    /// <summary>目标本地化条数（一条 = 一行正文 × 一个语种）。</summary>
    public int? LocalizationCount { get; init; }

    public int? BackgroundCount { get; init; }

    public int? CharacterCount { get; init; }

    public int? MusicCount { get; init; }

    /// <summary>音效目标：环境音 + 特殊音效合计。</summary>
    public int? SoundEffectCount { get; init; }

    public bool HasAnyTarget =>
        WordCount is not null ||
        VoicePercent is not null ||
        LocalizationCount is not null ||
        BackgroundCount is not null ||
        CharacterCount is not null ||
        MusicCount is not null ||
        SoundEffectCount is not null;

    public ProjectCompletionTargets Normalize()
    {
        return new ProjectCompletionTargets
        {
            WordCount = NormalizeCount(WordCount),
            VoicePercent = NormalizePercent(VoicePercent),
            LocalizationCount = NormalizeCount(LocalizationCount),
            BackgroundCount = NormalizeCount(BackgroundCount),
            CharacterCount = NormalizeCount(CharacterCount),
            MusicCount = NormalizeCount(MusicCount),
            SoundEffectCount = NormalizeCount(SoundEffectCount)
        };
    }

    private static int? NormalizeCount(int? value)
    {
        return value is > 0 ? value.Value : null;
    }

    private static int? NormalizePercent(int? value)
    {
        return value is > 0 ? Math.Clamp(value.Value, 1, 100) : null;
    }
}

/// <summary>
/// 项目完成度设置（存 <c>Tools/project.meta.json</c> 的 <c>Completion</c> 对象）。
///
/// <para>【完结型】用 <see cref="Targets"/> 与 <see cref="ManualPercent"/> 这一套。
/// 【持续更新型】阶段是选中的章节；每章各自一套目标存在 <see cref="StageTargets"/>，
/// 各自的手动完成度存在 <see cref="StageManualPercents"/>。不同章节并发制作时互不覆盖。</para>
///
/// <para>【字段全部可空/有默认值】老 meta 里没有这个对象时按默认值处理，不需要迁移。
/// 形态 / 来源 / 当前状态存字符串而不是枚举数字：以后加值、改顺序时老配置仍然认得出。</para>
/// </summary>
internal sealed record ProjectCompletionSettings
{
    public string Kind { get; init; } = ProjectCompletionKinds.Finite;

    public string Source { get; init; } = ProjectCompletionSources.Auto;

    /// <summary>完结型的手动完成度（0–100；null = 还没填）。</summary>
    public int? ManualPercent { get; init; }

    public string CurrentState { get; init; } = ProjectCurrentStates.Production;

    /// <summary>持续更新型的当前阶段章代码；null = 还没选阶段。</summary>
    public string? StageChapterCode { get; init; }

    /// <summary>完结型的目标数字；持续更新型的目标都按章节存在 <see cref="StageTargets"/>。</summary>
    public ProjectCompletionTargets Targets { get; init; } = new();

    /// <summary>持续更新型：章节代码 → 该章自己的目标。</summary>
    public Dictionary<string, ProjectCompletionTargets> StageTargets { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>持续更新型：章节代码 → 该章自己的手动完成度。</summary>
    public Dictionary<string, int> StageManualPercents { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    public bool IsOngoing => string.Equals(Kind, ProjectCompletionKinds.Ongoing, StringComparison.OrdinalIgnoreCase);

    public bool IsManual => string.Equals(Source, ProjectCompletionSources.Manual, StringComparison.OrdinalIgnoreCase);

    /// <summary>把读进来的值收成合法状态：认不出的值退回默认，百分比夹到 0–100，空串变 null。</summary>
    public ProjectCompletionSettings Normalize()
    {
        return new ProjectCompletionSettings
        {
            Kind = IsOngoing ? ProjectCompletionKinds.Ongoing : ProjectCompletionKinds.Finite,
            Source = IsManual ? ProjectCompletionSources.Manual : ProjectCompletionSources.Auto,
            ManualPercent = ClampPercent(ManualPercent),
            CurrentState = ProjectCurrentStates.Normalize(CurrentState),
            StageChapterCode = string.IsNullOrWhiteSpace(StageChapterCode) ? null : StageChapterCode.Trim(),
            Targets = (Targets ?? new ProjectCompletionTargets()).Normalize(),
            StageTargets = NormalizeStageTargets(),
            StageManualPercents = NormalizeStageManualPercents()
        };
    }

    private Dictionary<string, ProjectCompletionTargets> NormalizeStageTargets()
    {
        var result = new Dictionary<string, ProjectCompletionTargets>(StringComparer.OrdinalIgnoreCase);
        if (StageTargets is null)
        {
            return result;
        }

        foreach (var pair in StageTargets)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
            {
                continue;
            }

            var normalized = pair.Value.Normalize();
            if (normalized.HasAnyTarget)
            {
                result[pair.Key.Trim()] = normalized;
            }
        }

        return result;
    }

    private Dictionary<string, int> NormalizeStageManualPercents()
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (StageManualPercents is null)
        {
            return result;
        }

        foreach (var pair in StageManualPercents)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                continue;
            }

            result[pair.Key.Trim()] = Math.Clamp(pair.Value, 0, 100);
        }

        return result;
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
/// <param name="Percent">0–100；null = 没有设置目标或没有可用数据，不参与综合值。</param>
/// <param name="Detail">实际计数 / 目标，弹窗里显示在名称下面。</param>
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
