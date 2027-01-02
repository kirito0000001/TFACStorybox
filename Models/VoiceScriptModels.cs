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
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>整份台本的来源说明（例如“录制后补建”）。</summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>行 ID → 语种 → 这句台本的补充信息。</summary>
    public Dictionary<string, Dictionary<string, VoiceScriptEntry>> Lines { get; set; } =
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
