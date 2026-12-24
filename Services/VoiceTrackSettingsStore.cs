using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 语音音轨相关的项目级设置（<c>{项目}/Tools/voice.settings.json</c>）。
///
/// 【为什么单独一个文件，而不是塞进 story.voice-map.json】
/// 映射表是"哪一行对应哪个文件"的事实来源，改它的结构风险最大（一坏就丢语音）。
/// 音轨这类**偏好设置**另存一份，坏了顶多回到默认值，不会伤到映射。
/// </summary>
internal sealed class VoiceTrackSettings
{
    /// <summary>一个语种都没有时的兜底名，也是新项目的第一个语种。</summary>
    public const string DefaultLanguage = "默认";

    /// <summary>语种上限：再多工具栏那一排和目录都开始难用。</summary>
    public const int MaxLanguageCount = 8;

    /// <summary>
    /// 项目里的语种列表（第一个是默认语种）。
    ///
    /// 【为什么是自由命名的字符串】每个项目要的语种不一样（中文 / 日本語 / English / 粵語…），
    /// 预设一份反而要维护；这个名字同时用作 <c>Voice/&lt;章&gt;/&lt;语种&gt;/</c> 的目录名，
    /// 所以只拦文件名非法字符。
    /// </summary>
    public List<string> Languages { get; set; } = [DefaultLanguage];

    /// <summary>当前正在编辑/试听的语种。</summary>
    public string ActiveLanguage { get; set; } = DefaultLanguage;

    /// <summary>
    /// **剧情编辑器播放**用哪个语种（2026-12-12）。
    ///
    /// <para>和 <see cref="ActiveLanguage"/> 分开存：那个是"语音页正在编辑哪一列"，
    /// 切来切去是常态；剧情编辑器的试听不该被它带着走。留空 = 用默认语种
    ///（<see cref="Languages"/> 的第一个）。</para>
    /// </summary>
    public string StoryPlaybackLanguage { get; set; } = string.Empty;

    /// <summary>
    /// 拖入语音后自动试听一次。
    ///
    /// 默认开：拖进来的素材十有八九是要立刻确认"这条对不对"，
    /// 播一遍能顺手验掉装错行、录坏、静音这类问题。
    /// </summary>
    public bool PlayAfterDropImport { get; set; } = true;

    /// <summary>
    /// 规整时是否先跑一遍 UVR 降噪。
    ///
    /// 默认开：这批素材的底噪不上 UVR 基本去不掉（ffmpeg 与其它模型都试过）。
    /// 留开关是因为它**很慢**（一条 1~2 分钟），赶时间或素材本来就干净时可以关掉。
    /// </summary>
    public bool UseUvrDenoise { get; set; } = true;

    /// <summary>
    /// 每章"有语音"的说话人（角色名，来自 CSV 的 TalkChar）。
    ///
    /// ⚠️ **必须按章节分开**：同一个名字在不同章可能指的不是同一个人，
    /// 全局共用一份会把第二章的"？"当成第一章的"？"（2026-11-04 用户实测）。
    ///
    /// 勾上的角色，其台词行左侧会出现一条角色专属颜色的竖线。
    /// </summary>
    public Dictionary<string, List<string>> ChapterSpeakers { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>取某一章勾选过的说话人键。</summary>
    public IReadOnlyList<string> GetSpeakers(string chapterCode) =>
        ChapterSpeakers is not null && ChapterSpeakers.TryGetValue(chapterCode, out var list)
            ? list
            : [];

    /// <summary>覆盖某一章的勾选结果（空集合=清空这一章）。</summary>
    public void SetSpeakers(string chapterCode, IEnumerable<string> speakers)
    {
        // JSON 里可能是 null（手改坏了 / 旧版本），这里兜一下再写。
        ChapterSpeakers ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        var normalized = speakers
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (normalized.Count == 0)
        {
            ChapterSpeakers.Remove(chapterCode);
            return;
        }

        ChapterSpeakers[chapterCode] = normalized;
    }

    /// <summary>取当前语种；配置里的值不在列表里时退回第一个。</summary>
    public string GetActiveLanguage()
    {
        if (Languages is not null)
        {
            foreach (var language in Languages)
            {
                if (string.Equals(language, ActiveLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    return language;
                }
            }
        }

        return Languages is { Count: > 0 } ? Languages[0] : DefaultLanguage;
    }

    /// <summary>剧情编辑器播放语种；没设过 / 已不在列表里时退回第一个（默认语种）。</summary>
    public string GetStoryPlaybackLanguage()
    {
        if (Languages is not null)
        {
            foreach (var language in Languages)
            {
                if (string.Equals(language, StoryPlaybackLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    return language;
                }
            }
        }

        return Languages is { Count: > 0 } ? Languages[0] : DefaultLanguage;
    }

    /// <summary>
    /// 语种名清洗：去空白、拦文件名非法字符、限长。
    /// 返回 null 表示这个名字不能用（空、只有空白、或带目录分隔符之类）。
    /// </summary>
    public static string? NormalizeLanguageName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var name = raw.Trim();
        if (name.Length > 32)
        {
            return null;
        }

        // 语种名会变成目录名（Voice/<章>/<语种>/），目录非法字符必须拦掉。
        if (name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            name.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        return name;
    }

    /// <summary>加一个语种（重名或非法名返回 false）。</summary>
    public bool AddLanguage(string? raw)
    {
        var name = NormalizeLanguageName(raw);
        if (name is null)
        {
            return false;
        }

        Languages ??= new List<string>();
        if (Languages.Count >= MaxLanguageCount)
        {
            return false;
        }

        if (Languages.Any(language => string.Equals(language, name, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        Languages.Add(name);
        return true;
    }

    /// <summary>
    /// 删一个语种。至少留一个；删的是当前语种时，当前语种退回列表第一个。
    /// 返回被删掉的名字（没删成返回 null），调用方据此清理映射与文件。
    /// </summary>
    public string? RemoveLanguage(string name)
    {
        if (Languages is null || Languages.Count <= 1)
        {
            return null;
        }

        var index = Languages.FindIndex(language =>
            string.Equals(language, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return null;
        }

        var removed = Languages[index];
        Languages.RemoveAt(index);
        if (string.Equals(ActiveLanguage, removed, StringComparison.OrdinalIgnoreCase))
        {
            ActiveLanguage = Languages[0];
        }

        return removed;
    }

    /// <summary>改语种名。返回改名后的名字（没改成返回 null）。</summary>
    public string? RenameLanguage(string oldName, string? newName)
    {
        var normalized = NormalizeLanguageName(newName);
        if (normalized is null || Languages is null)
        {
            return null;
        }

        var index = Languages.FindIndex(language =>
            string.Equals(language, oldName, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return null;
        }

        if (Languages.Any(language =>
                !string.Equals(language, oldName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(language, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var wasActive = string.Equals(ActiveLanguage, Languages[index], StringComparison.OrdinalIgnoreCase);
        var wasStoryPlayback = string.Equals(StoryPlaybackLanguage, Languages[index], StringComparison.OrdinalIgnoreCase);
        Languages[index] = normalized;
        if (wasActive)
        {
            ActiveLanguage = normalized;
        }
        if (wasStoryPlayback)
        {
            StoryPlaybackLanguage = normalized;
        }

        return normalized;
    }

    public VoiceTrackSettings Normalize()
    {
        // 语种列表：去空白 / 拦非法名 / 去重 / 截断到上限，至少留一个。
        var cleaned = new List<string>();
        foreach (var raw in Languages ?? new List<string>())
        {
            var name = NormalizeLanguageName(raw);
            if (name is null ||
                cleaned.Count >= MaxLanguageCount ||
                cleaned.Any(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            cleaned.Add(name);
        }

        if (cleaned.Count == 0)
        {
            cleaned.Add(DefaultLanguage);
        }

        Languages = cleaned;

        // 当前语种必须真的在列表里，否则退回第一个。
        var active = cleaned.FirstOrDefault(language =>
            string.Equals(language, ActiveLanguage, StringComparison.OrdinalIgnoreCase));
        ActiveLanguage = active ?? cleaned[0];

        // 剧情编辑器的播放语种同样必须真的在列表里；没设过就落到默认语种（第一个）。
        var storyPlayback = cleaned.FirstOrDefault(language =>
            string.Equals(language, StoryPlaybackLanguage, StringComparison.OrdinalIgnoreCase));
        StoryPlaybackLanguage = storyPlayback ?? cleaned[0];

        var cleanedSpeakers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in ChapterSpeakers ?? new Dictionary<string, List<string>>())
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                continue;
            }

            var speakers = (pair.Value ?? new List<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (speakers.Count > 0)
            {
                cleanedSpeakers[pair.Key.Trim()] = speakers;
            }
        }

        ChapterSpeakers = cleanedSpeakers;
        return this;
    }
}

internal sealed class VoiceTrackSettingsStore
{
    private const string FileName = "voice.settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public VoiceTrackSettings Read(ProjectInfo project)
    {
        var path = GetPath(project);
        if (!File.Exists(path))
        {
            return new VoiceTrackSettings();
        }

        try
        {
            var settings = JsonSerializer.Deserialize<VoiceTrackSettings>(File.ReadAllText(path), JsonOptions);
            // 读坏了就回默认 —— 这是偏好设置，不值得为它弹窗或挡住页面。
            return (settings ?? new VoiceTrackSettings()).Normalize();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"音轨设置读取失败，按默认值处理：{path}", error);
            return new VoiceTrackSettings();
        }
    }

    public void Write(ProjectInfo project, VoiceTrackSettings settings)
    {
        var path = GetPath(project);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFileWriter.WriteAllText(path, JsonSerializer.Serialize(settings.Normalize(), JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ToolboxLog.Warn($"音轨设置保存失败：{path}", error);
        }
    }

    private static string GetPath(ProjectInfo project) =>
        Path.Combine(project.Path, WorkspacePathUtility.ToolsFolderName, FileName);
}
