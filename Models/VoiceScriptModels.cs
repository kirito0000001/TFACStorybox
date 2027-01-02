using System;
using System.Collections.Generic;

namespace GalExcleTools;

/// <summary>核对状态在台本 JSON 里的取值。</summary>
internal static class VoiceScriptVerifications
{
    public const string Unchecked = "unchecked";
    public const string Match = "match";
    public const string Differs = "differs";

    public static string Normalize(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is Match or Differs ? normalized : Unchecked;
    }
}

/// <summary>声源登记里的来源类型。</summary>
internal static class VoiceScriptSourceTypes
{
    public const string Unknown = "unknown";
    public const string Human = "human";
    public const string Ai = "ai";

    public static string Normalize(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is Human or Ai ? normalized : Unknown;
    }

    public static string Label(string? value) =>
        Normalize(value) switch
        {
            Human => "真人",
            Ai => "AI",
            _ => "未知"
        };
}

/// <summary>读音 / 称谓附录的条目类型。</summary>
internal static class VoiceScriptAppendixKinds
{
    public const string Pronunciation = "pronunciation";
    public const string Appellation = "appellation";

    public static string Normalize(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is Pronunciation or Appellation ? normalized : Pronunciation;
    }

    public static string Label(string? value) =>
        Normalize(value) switch
        {
            Appellation => "自称 / 称谓",
            _ => "读音 / 声调"
        };
}

/// <summary>
/// 配音台本（<c>Tools/story.voice-script.json</c>）。
///
/// <para>
/// 这里只放**人在台本里补的信息**：台本台词之外的情境/表演/读音等制作字段，以及
/// 实际录音文本和核对状态。剧情正文、目标语种译文、语音映射都不复制进来，仍以原来的
/// 项目文件为准；行键是现成的稳定行 ID，语言维度与语音映射一致。
/// </para>
/// </summary>
internal sealed class VoiceScriptDocument
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>整份台本的来源说明（例如“录制后补建”）。</summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>行 ID → 语种 → 这句台本的补充信息。</summary>
    public Dictionary<string, Dictionary<string, VoiceScriptEntry>> Lines { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 声源与授权登记：语种 → 角色分组键 → 登记信息。
    ///
    /// <para>按角色和语种登记，不按行重复。角色分组键与页面上的角色归并一致，
    /// 所以同一角色的代号 / 中文名写法共用一份登记。</para>
    /// </summary>
    public Dictionary<string, Dictionary<string, VoiceScriptCastEntry>> Cast { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>读音 / 称谓附录：语种 → 条目列表。</summary>
    public Dictionary<string, List<VoiceScriptAppendixEntry>> Appendix { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public VoiceScriptEntry? FindEntry(string rowId, string language)
    {
        if (string.IsNullOrWhiteSpace(rowId) ||
            string.IsNullOrWhiteSpace(language) ||
            Lines is null ||
            !Lines.TryGetValue(rowId, out var byLanguage) ||
            byLanguage is null)
        {
            return null;
        }

        return byLanguage.TryGetValue(language, out var entry) ? entry : null;
    }

    public void AttachEntry(string rowId, string language, VoiceScriptEntry entry)
    {
        Lines ??= new(StringComparer.OrdinalIgnoreCase);
        if (!Lines.TryGetValue(rowId, out var byLanguage) || byLanguage is null)
        {
            byLanguage = new(StringComparer.OrdinalIgnoreCase);
            Lines[rowId] = byLanguage;
        }

        byLanguage[language] = entry;
    }

    public VoiceScriptCastEntry? FindCastEntry(string language, string roleKey)
    {
        if (string.IsNullOrWhiteSpace(language) ||
            string.IsNullOrWhiteSpace(roleKey) ||
            Cast is null ||
            !Cast.TryGetValue(language, out var byRole) ||
            byRole is null)
        {
            return null;
        }

        return byRole.TryGetValue(roleKey, out var entry) ? entry : null;
    }

    public VoiceScriptCastEntry GetOrAddCastEntry(string language, string roleKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(roleKey);

        Cast ??= new(StringComparer.OrdinalIgnoreCase);
        if (!Cast.TryGetValue(language, out var byRole) || byRole is null)
        {
            byRole = new Dictionary<string, VoiceScriptCastEntry>(StringComparer.OrdinalIgnoreCase);
            Cast[language] = byRole;
        }

        if (!byRole.TryGetValue(roleKey, out var entry))
        {
            entry = new VoiceScriptCastEntry();
            byRole[roleKey] = entry;
        }

        return entry;
    }

    public void RemoveCastEntry(string language, string roleKey)
    {
        if (Cast is null ||
            string.IsNullOrWhiteSpace(language) ||
            string.IsNullOrWhiteSpace(roleKey) ||
            !Cast.TryGetValue(language, out var byRole) ||
            byRole is null ||
            !byRole.Remove(roleKey))
        {
            return;
        }

        if (byRole.Count == 0)
        {
            Cast.Remove(language);
        }
    }

    public IReadOnlyList<VoiceScriptAppendixEntry> GetAppendixEntries(string language)
    {
        if (Appendix is not null &&
            !string.IsNullOrWhiteSpace(language) &&
            Appendix.TryGetValue(language, out var entries) &&
            entries is not null)
        {
            return entries;
        }

        return [];
    }

    public List<VoiceScriptAppendixEntry> GetOrAddAppendixEntries(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);

        Appendix ??= new(StringComparer.OrdinalIgnoreCase);
        if (!Appendix.TryGetValue(language, out var entries) || entries is null)
        {
            entries = [];
            Appendix[language] = entries;
        }

        return entries;
    }
}

/// <summary>一句台词、一个语种的台本字段。</summary>
internal sealed class VoiceScriptEntry
{
    /// <summary>这句要不要算进台本。系统提示等不需要配音的行可以关掉。</summary>
    public bool IncludeInScript { get; set; } = true;

    /// <summary>场景、前情、动作或对谁说等情境提示。</summary>
    public string Context { get; set; } = string.Empty;

    /// <summary>情绪、意图、语速、音量等表演提示。</summary>
    public string Direction { get; set; } = string.Empty;

    /// <summary>难词、专名、角色称呼等的读音说明。</summary>
    public string Pronunciation { get; set; } = string.Empty;

    /// <summary>电话音、距离、环境等会影响表演的声音提示。</summary>
    public string SoundContext { get; set; } = string.Empty;

    /// <summary>这句的配音时长上限（秒）；null = 未设。</summary>
    public double? LimitSeconds { get; set; }

    /// <summary>不适合写进其他字段的备注。</summary>
    public string Notes { get; set; } = string.Empty;

    // 以下为实录与核对字段。默认只是尚未核对，不能用台词正文冒充实际录音。

    public string AsRecordedText { get; set; } = string.Empty;

    public string Verification { get; set; } = VoiceScriptVerifications.Unchecked;

    public string VerificationNote { get; set; } = string.Empty;

    /// <summary>上次核对时用来对照的台词文本。</summary>
    public string ReferenceText { get; set; } = string.Empty;

    /// <summary>上次核对时用来对照的说话人。</summary>
    public string ReferenceSpeaker { get; set; } = string.Empty;

    public DateTimeOffset? CheckedAt { get; set; }

    public string CheckedBy { get; set; } = string.Empty;
}

/// <summary>某个语种、某个角色的声源与授权登记。</summary>
internal sealed class VoiceScriptCastEntry
{
    /// <summary>来源类型，见 <see cref="VoiceScriptSourceTypes"/>。</summary>
    public string SourceType { get; set; } = VoiceScriptSourceTypes.Unknown;

    /// <summary>演员 / 配音员。</summary>
    public string Performer { get; set; } = string.Empty;

    /// <summary>工作室或供应商。</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>录制或生成日期（自由文本，允许只知道年月）。</summary>
    public string RecordedOn { get; set; } = string.Empty;

    /// <summary>授权或合同的引用。</summary>
    public string Authorization { get; set; } = string.Empty;

    public string Notes { get; set; } = string.Empty;

    public bool IsEmpty =>
        SourceType == VoiceScriptSourceTypes.Unknown &&
        string.IsNullOrWhiteSpace(Performer) &&
        string.IsNullOrWhiteSpace(Provider) &&
        string.IsNullOrWhiteSpace(RecordedOn) &&
        string.IsNullOrWhiteSpace(Authorization) &&
        string.IsNullOrWhiteSpace(Notes);
}

/// <summary>一条读音 / 称谓附录。</summary>
internal sealed class VoiceScriptAppendixEntry
{
    /// <summary>稳定条目 ID，给页面编辑定位用。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>条目类型，见 <see cref="VoiceScriptAppendixKinds"/>。</summary>
    public string Kind { get; set; } = VoiceScriptAppendixKinds.Pronunciation;

    /// <summary>被说明的词、专名或角色。</summary>
    public string Term { get; set; } = string.Empty;

    /// <summary>读音、声调或称呼写法。</summary>
    public string Reading { get; set; } = string.Empty;

    public string Note { get; set; } = string.Empty;
}
