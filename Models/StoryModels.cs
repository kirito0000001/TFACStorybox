using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools;

/// <summary>
/// 一个"素材索引"候选：号、显示名、（可选）预览图路径、（可选）试听音频。
/// 试听的口径：<c>AudioStartFraction</c> 0 = 从头播；音乐传 1/3，环境音/音效传 0。
/// </summary>
internal sealed record StoryAssetChoice(
    int Index,
    string Name,
    string? PreviewPath = null,
    string? AudioPath = null,
    double AudioStartFraction = 0)
{
    /// <summary>
    /// 动作行的号：「更换BGM」列表里置顶的「停止BGM」用它。
    /// 负号永远不是合法素材号（<c>StoryRowInspectorService.ResolveAssetIndex</c> 也把负号当"没有素材"）。
    /// </summary>
    public const int ActionIndex = -1;

    /// <summary>这一项是"动作行"（不是素材）：选了它要做事，不写素材号。</summary>
    public bool IsAction => Index == ActionIndex;
}

internal sealed record StoryObjectChoice(
    string Key,
    string DisplayName,
    object Value,
    IReadOnlyList<string>? PreviewPaths = null,
    /// <summary>悬停试听的音频路径（特殊音效那种"选一个值"的弹窗用）。</summary>
    string? AudioPath = null,
    /// <summary>试听起点占全曲的比例：0 = 从头播。</summary>
    double AudioStartFraction = 0);

internal sealed record StoryCharacterSlotClipboard(
    string Character,
    string Body,
    string Face,
    string Adorn,
    string Vfx);

internal sealed record StoryAssetClipboard(string FieldName, string Value);

internal sealed record StoryRowsEditResult(int RowIndex, bool Changed, IReadOnlyList<string> RemovedChoiceValues);

internal sealed record StorySectionImportResult(
    int ImportedCount,
    bool Changed,
    IReadOnlyList<StorySessionLogEntry> Logs);

internal sealed record StorySessionLogEntry(LogKind Kind, string Message);

internal sealed class StoryRow
{
    private readonly Dictionary<string, string> _cells = new(StringComparer.Ordinal);

    public string StableId { get; set; } = CreateStableId();

    /// <summary>
    /// 素材引用的**身份指纹**：列名 → 记录当时那个号指向的文件名（含扩展名）。
    ///
    /// 【它解决什么】剧情里的 BGindex / BGM / Scene 存的是**位置**（排序后列表的下标），
    /// 位置会因为"重排 / 改名 / 中间插进一张图"而变，而号本身照样能解析成一张合法图片 ——
    /// 也就是错位**看不出来**（用户 2026-10-16 报的"换序后有些背景乱了、已经没法复原"）。
    /// 记下"这一句当时要的是哪个文件"，下次打开章节就能发现"号还在、图换了"，
    /// 并按记着的名字把号修回去。
    ///
    /// 只存在章节 JSON 里（CSV 不写、游戏侧看不到），所以**不碰引擎那边的约定**。
    /// </summary>
    public Dictionary<string, string> AssetIdentities { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static string CreateStableId()
    {
        return Guid.NewGuid().ToString("N");
    }

    public string Get(string column)
    {
        return _cells.TryGetValue(column, out var value) ? value : string.Empty;
    }

    public void Set(string column, string value)
    {
        _cells[column] = value;
    }

    public StoryRow Clone()
    {
        var clone = new StoryRow();
        foreach (var pair in _cells)
        {
            clone.Set(pair.Key, pair.Value);
        }

        foreach (var pair in AssetIdentities)
        {
            clone.AssetIdentities[pair.Key] = pair.Value;
        }

        clone.StableId = StableId;

        return clone;
    }
}

internal sealed class StoryChoiceNoteState
{
    public Dictionary<string, List<string>> Choices { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public StoryChoiceNoteState Clone()
    {
        var clone = new StoryChoiceNoteState();
        foreach (var pair in Choices)
        {
            clone.Choices[pair.Key] = pair.Value.ToList();
        }

        return clone;
    }
}

internal sealed record StoryChoiceRoute(
    string ChoiceFunction,
    int OptionIndex,
    string OptionKey,
    string TargetSectionFirstRowId,
    bool ManagedByToolbox = true);

internal sealed record StoryChoiceTargetOption(
    string TargetSectionFirstRowId,
    int Section,
    string DisplayName,
    string FirstSentencePreview);

/// <summary>「检查本章」左栏工具清单的一项（2026-12-18）：标点符号 / BGM …。</summary>
internal sealed record ChapterCheckToolItem(string Key, string Name, string CountText);

/// <summary>「检查本章」右栏问题列表的一行（2026-12-18）：左句号 / 中两行 / 右徽标。</summary>
internal sealed record ChapterCheckIssueRow(
    int RowIndex,
    string RowLabel,
    string Title,
    string Detail,
    string Badge,
    double BadgeOpacity);

/// <summary>
/// 「持续中函数」的一行（2026-12-13）：开了就一直生效、直到被显式关掉的东西。
///
/// <para>目前两种：<b>特效</b>（VFXON_x 之后一直挂着，VFXOFF_x 才结束）和
/// <b>道具图</b>（ItemShow_n 之后一直显示，ItemOFF 才收起来）。</para>
///
/// <para><see cref="CloseValue"/> 是点这一行要写进 Custom 的函数值 ——
/// 点一下就等于"把关闭函数挂到本句上"。</para>
/// </summary>
internal sealed record StoryPersistingFunctionItem(
    string Kind,
    string Label,
    string Detail,
    string Tip,
    string CloseValue);

internal sealed record StoryChoiceEditorOption(
    string Text,
    string TargetSectionFirstRowId);

internal sealed record StoryChoiceEditorResult(
    IReadOnlyList<StoryChoiceEditorOption> Options);

internal sealed record StoryBranchInspectorItem(
    string OptionLabel,
    string Content,
    string SourceText);

/// <summary>
/// 本句检查器里的一个函数项。
///
/// <see cref="Value"/> 是真正写进 <c>Custom</c> 的那段（如 <c>BGM_Start</c>、<c>Scene_3</c>）；
/// <see cref="Label"/> / <see cref="State"/> 直接喂给整行按钮的两个字段（左=函数名，右=本句取值）。
/// </summary>
internal sealed record StoryFunctionRow(
    string Value,
    string Label,
    string State,
    bool IsRegistered);

/// <summary>
/// 「本句 → 说话人」分区里的一行（2026-12-04）。
///
/// <para>分区要显示的不是"一个名字"，而是**这一位现在的整套状态**：
/// 角色 / 服装 / 表情 / 滤镜 —— 和 1~5 号位一样是五列（外加只在提示里出现的装饰）。
/// 用户原话：「说话人状态指的是当前角色，服装，表情，滤镜」。</para>
/// </summary>
/// <param name="Label">左侧标签：角色 / 服装 / 表情 / 滤镜。</param>
/// <param name="State">右侧值：名字或「编号 · 名称」，空配置时写明确的状态词。</param>
/// <param name="Tip">悬停提示（文件名 / 为什么不可用）。</param>
internal sealed record StorySpeakerInspectorItem(
    string Label,
    string State,
    string Tip);

/// <summary>
/// 「本句」面板里「选项」那一组的一行 = 这一句触发的某个 Choice 下的一个分支。
///
/// <see cref="ChoiceValue"/> 记着它属于哪个 Choice 函数值（点这一行 = 去编辑那一组）；
/// <see cref="Label"/> / <see cref="Display"/> 直接喂给整行按钮（左=选项字母，右=选项文字）。
/// </summary>
internal sealed record StoryChoiceInspectorItem(
    string ChoiceValue,
    string Label,
    string Display,
    string Tip);

internal sealed record StoryCsvCompatibility(
    bool IsCompatible,
    IReadOnlyList<string> MissingColumns,
    IReadOnlyList<string> ExtraColumns);

internal sealed record StoryTableCsvEntry(string CsvPath, string AssetName, bool IsSectionCsv);

internal sealed record StorySectionCsvFile(string Path, int Section);

internal sealed record ProjectTextRow(
    string Id,
    string StableRowId,
    string ChapterCode,
    string ChapterName,
    int Section,
    string RowName,
    string Text,
    /// <summary>说话人（CSV 的 TalkChar 列）。空串表示旁白或没填。</summary>
    string Speaker);

/// <summary>
/// 文本语音映射：一行可以有多个语种，每个语种一条 wav。
///
/// 【v2 为什么把值改成字典】以前是「行 Id → 一个路径」，多语种只能在
/// 音轨号上做样子（切了音轨文件其实没变）。现在一个行 Id 对应
/// 「语种 → 路径」，切换语种就是换字典里的 key 去查。
///
/// 磁盘文件（<c>Tools/story.voice-map.json</c>）：
/// <code>
/// { "schemaVersion": 2,
///   "voices": { "WHK-M1-00#id#abc": { "默认": "Voice/WHK-M1-00/默认/Vo-01-x.wav" } } }
/// </code>
/// </summary>
internal sealed class ProjectVoiceMapState
{
    /// <summary>映射表格式版本。v2 = 一行可以有多个语种。</summary>
    public const int CurrentVersion = 2;

    public int SchemaVersion { get; set; } = CurrentVersion;

    /// <summary>行 Id → （语种 → 语音文件路径）。</summary>
    public Dictionary<string, Dictionary<string, string>> Voices { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>取某行某语种的路径；没配过返回 null。</summary>
    public string? GetPath(string rowId, string language)
    {
        return Voices is not null &&
            Voices.TryGetValue(rowId, out var byLanguage) &&
            byLanguage is not null &&
            byLanguage.TryGetValue(language, out var path) &&
            !string.IsNullOrWhiteSpace(path)
            ? path
            : null;
    }

    /// <summary>写某行某语种的路径。</summary>
    public void SetPath(string rowId, string language, string path)
    {
        // JSON 里可能是 null（手改坏了 / 旧版本），这里兜一下再写。
        Voices ??= new(StringComparer.OrdinalIgnoreCase);

        if (!Voices.TryGetValue(rowId, out var byLanguage) || byLanguage is null)
        {
            byLanguage = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Voices[rowId] = byLanguage;
        }

        byLanguage[language] = path;
    }

    /// <summary>删某行某语种的路径（语种删空时把这一行也摘掉）。</summary>
    public bool RemovePath(string rowId, string language)
    {
        if (Voices is null ||
            !Voices.TryGetValue(rowId, out var byLanguage) ||
            byLanguage is null ||
            !byLanguage.Remove(language))
        {
            return false;
        }

        if (byLanguage.Count == 0)
        {
            Voices.Remove(rowId);
        }

        return true;
    }

    /// <summary>所有已配置的条目（行 Id / 语种 / 路径）。</summary>
    public IEnumerable<(string RowId, string Language, string Path)> EnumeratePaths()
    {
        if (Voices is null)
        {
            yield break;
        }

        foreach (var pair in Voices)
        {
            if (pair.Value is null)
            {
                continue;
            }

            foreach (var inner in pair.Value)
            {
                if (!string.IsNullOrWhiteSpace(inner.Value))
                {
                    yield return (pair.Key, inner.Key, inner.Value);
                }
            }
        }
    }

    /// <summary>所有已配置的文件路径（同步 / 清理 / 重复引用判断用）。</summary>
    public IEnumerable<string> EnumerateAllPaths() =>
        EnumeratePaths().Select(entry => entry.Path);

    /// <summary>映射里出现过的语种（用来给设置里的语种列表兜底）。</summary>
    public List<string> GetMappedLanguages() =>
        EnumeratePaths()
            .Select(entry => entry.Language)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

internal sealed class ProjectLocalizationState
{
    public Dictionary<string, Dictionary<string, string>> Languages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal enum ProjectTextToolMode
{
    Voice,
    Localization
}
