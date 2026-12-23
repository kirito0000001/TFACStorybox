using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 「本句检查器」要显示的东西：背景 / BGM / 环境音当前指向哪个素材、这一句有哪些函数、
/// 有没有未注册函数，以及转场模式。
///
/// 这里只计算"这一句表示什么"，不处理控件摆放；窗口拿到结果后赋给 ViewModel。
/// </summary>
internal sealed record StoryRowInspectorSnapshot(
    string BackgroundText,
    string BackgroundValue,
    string BgmText,
    string SceneText,
    bool HasFunction,
    bool HasMultipleFunctions,
    bool HasChoices,
    IReadOnlyList<StoryFunctionRow> FunctionRows,
    /// <summary>这一句触发的选项（「选项」那一组；没有选项时是空表）。</summary>
    IReadOnlyList<StoryChoiceInspectorItem> ChoiceItems,
    string TransitionText,
    int TransitionMode,
    /// <summary>BGM 行显示的值：暂停中时显示「暂停中 · 号: 曲子名」，否则只显示"号: 曲子名"。</summary>
    string BgmRowValue,
    /// <summary>环境音行显示的值：SoundAir 是"无音效"的固定占位素材，显示成「无音效」。</summary>
    string SceneRowValue,
    /// <summary>这一句的素材号有问题时的提示（越界 / 素材库为空）；没问题就是空串。</summary>
    string AssetWarningText);

/// <summary>只要"函数 + 转场"那一块的纯计算结果。</summary>
internal sealed record StoryFunctionInspector(
    IReadOnlyList<StoryFunctionRow> FunctionRows,
    string TransitionText,
    int TransitionMode);

internal static class StoryRowInspectorService
{
    /// <summary>
    /// 素材号 → 列表下标。<c>null</c> = 这一句没有可用素材（号是负的 / 越界 / 列表空）。
    /// 背景、BGM、环境音、立绘图层全用这一条口径 —— 只有一份实现，免得某处多算一格。
    /// </summary>
    public static int? ResolveAssetIndex(int rawIndex, int assetCount)
    {
        if (assetCount <= 0 || rawIndex < 0)
        {
            return null;
        }

        return rawIndex < assetCount ? rawIndex : null;
    }

    /// <summary>"当前背景图：3: 教室" 这种状态串；查不到就是 "…：无"。</summary>
    public static string FormatAssetStatus(string label, int rawIndex, IReadOnlyList<StoryAssetChoice> choices)
    {
        var resolvedIndex = ResolveAssetIndex(rawIndex, choices.Count);
        return resolvedIndex is null
            ? $"{label}：无"
            : $"{label}：{choices[resolvedIndex.Value].Index}: {choices[resolvedIndex.Value].Name}";
    }

    /// <summary>"3: 教室" 这种值串（检查器右栏那三行的显示值）；查不到是 "无"。</summary>
    public static string FormatAssetValue(int rawIndex, IReadOnlyList<StoryAssetChoice> choices)
    {
        var resolvedIndex = ResolveAssetIndex(rawIndex, choices.Count);
        return resolvedIndex is null
            ? "无"
            : $"{choices[resolvedIndex.Value].Index}: {choices[resolvedIndex.Value].Name}";
    }

    /// <summary>
    /// 函数列 → 检查器里那几条函数名（外加转场模式）。
    ///
    /// 两个容易漏的口径：
    /// - 转场函数（<c>BGLerpMode_n</c>）**不展开**，原样显示，并且算"本句先应用"；
    /// - 没在素材库函数表里登记的函数要标「（未登记函数）」—— 那多半是手写或旧数据，
    ///   同步时仍然会写进 CSV，但不该让人以为它是素材库里配好的。
    /// </summary>
    /// <param name="inheritedTransitionMode">当前句之前生效的转场模式（来自前缀状态表）。</param>
    /// <param name="transitionIndicator">转场函数当前的主代号（代号可改，不传按旧默认 BGLerpMode）。</param>
    /// <param name="soundEffectChoices">
    /// 特殊音效候选（下标 + 名称）。给了的话，「播放一次性特殊音效」那一行显示**素材名**而不是下标。
    /// </param>
    /// <param name="videoChoices">
    /// 视频候选（下标 + 名称）。同理，「播放视频」那一行显示视频名而不是下标。
    /// </param>
    /// <param name="itemChoices">道具图候选（下标 + 名称）；用于把「显示道具」显示成道具名。</param>
    public static StoryFunctionInspector BuildFunctionInspector(
        string functionValue,
        IReadOnlyList<FunctionEntry> registeredFunctions,
        int inheritedTransitionMode,
        string? transitionIndicator = null,
        IReadOnlyList<StoryAssetChoice>? soundEffectChoices = null,
        IReadOnlyList<StoryAssetChoice>? videoChoices = null,
        IReadOnlyList<StoryAssetChoice>? itemChoices = null)
    {
        var functionRows = new List<StoryFunctionRow>();
        var transitionMode = inheritedTransitionMode;
        foreach (var function in StoryFunctionService.SplitFunctionValues(functionValue))
        {
            // 右栏一行 = 整行按钮的两个字段：左函数名、右本句取值。
            // 找回所属函数卡才能翻译（BGM_Start → BGM / 开始）；查不到就原样显示并标未登记。
            var owner = registeredFunctions.FirstOrDefault(candidate =>
                StoryFunctionService.ValueBelongsTo(candidate, function));

            if (StoryFunctionService.TryParseBackgroundTransitionMode(function, out var parsedMode, transitionIndicator))
            {
                transitionMode = parsedMode;
            }

            // 特殊音效、视频和道具图显示素材名而不是下标。
            var state = owner is null
                ? "未登记"
                : StoryFunctionService.DescribeFunctionValue(owner, function);
            if (owner is not null &&
                soundEffectChoices is { Count: > 0 } &&
                StoryFunctionService.IsSoundEffectFunctionTemplate(owner) &&
                StoryFunctionService.TryParseSoundEffectIndex(function, out var soundEffectIndex, owner.Indicator))
            {
                var effect = soundEffectChoices.FirstOrDefault(item => item.Index == soundEffectIndex);
                if (effect is not null)
                {
                    state = effect.Name;
                }
            }

            // 播放视频同理：显示视频名，不显示下标。
            if (owner is not null &&
                videoChoices is { Count: > 0 } &&
                StoryFunctionService.IsVideoFunctionTemplate(owner) &&
                StoryFunctionService.TryParseVideoIndex(function, out var videoIndex, owner.Indicator))
            {
                var video = videoChoices.FirstOrDefault(item => item.Index == videoIndex);
                if (video is not null)
                {
                    state = video.Name;
                }
            }

            // 「显示道具」：ItemShow_3 → 道具名。
            // 「关闭道具图显示」没有参数，把主代号换成一句人话，别让右栏出现一个裸的 ItemOFF。
            if (owner is not null && StoryFunctionService.IsItemShowFunctionTemplate(owner))
            {
                if (itemChoices is { Count: > 0 } &&
                    StoryFunctionService.TryParseItemShowIndex(function, out var itemIndex, owner.Indicator))
                {
                    var item = itemChoices.FirstOrDefault(candidate => candidate.Index == itemIndex);
                    if (item is not null)
                    {
                        state = item.Name;
                    }
                }
            }
            else if (owner is not null && StoryFunctionService.IsItemOffFunctionTemplate(owner))
            {
                state = "关闭道具图显示";
            }

            functionRows.Add(new StoryFunctionRow(
                function,
                owner?.Name ?? function,
                state,
                owner is not null || StoryFunctionService.IsRegisteredFunctionValue(function, registeredFunctions)));
        }

        // 转场一行只显示「索引：备注」：0 游戏入场黑屏 / 1 正常黑屏转场 / 2 背景图渐变过渡。
        // 是否在本句写入了转场函数由 TransitionMode 的计算过程消费，不往文字里塞前缀。
        var transitionText = StoryFunctionService.GetBackgroundTransitionModeDisplay(transitionMode);
        return new StoryFunctionInspector(functionRows, transitionText, transitionMode);
    }

    /// <param name="inheritedTransitionMode">当前句之前生效的转场模式（来自前缀状态表）。</param>
    /// <param name="bgmSuppressed">
    /// 到这一句为止 BGM 是否被 <c>BGM_Stop</c> 关掉（同样来自前缀状态表）。
    /// 这是"持续状态"：本句的 BGM 号还在，但实际不响 —— 检查器要把它说出来。
    /// </param>
    public static StoryRowInspectorSnapshot Build(
        StoryRow row,
        IReadOnlyList<StoryAssetChoice> backgroundChoices,
        IReadOnlyList<StoryAssetChoice> bgmChoices,
        IReadOnlyList<StoryAssetChoice> sceneChoices,
        IReadOnlyList<FunctionEntry> registeredFunctions,
        IReadOnlyList<string> choiceValues,
        StoryDocument document,
        int inheritedTransitionMode,
        bool bgmSuppressed,
        string? transitionIndicator = null,
        IReadOnlyList<StoryAssetChoice>? soundEffectChoices = null,
        IReadOnlyList<StoryAssetChoice>? videoChoices = null,
        IReadOnlyList<StoryAssetChoice>? itemChoices = null)
    {
        var backgroundIndex = TextUtility.ParseInt(row.Get("BGindex"));
        var bgmIndex = TextUtility.ParseInt(row.Get("BGM"));
        var sceneIndex = TextUtility.ParseInt(row.Get("Scene"));
        var custom = row.Get("Custom").Trim();
        var functionInspector = BuildFunctionInspector(
            custom,
            registeredFunctions,
            inheritedTransitionMode,
            transitionIndicator,
            soundEffectChoices,
            videoChoices,
            itemChoices);

        return new StoryRowInspectorSnapshot(
            FormatAssetStatus("当前背景图", backgroundIndex, backgroundChoices),
            FormatAssetValue(backgroundIndex, backgroundChoices),
            FormatAssetStatus("当前BGM", bgmIndex, bgmChoices),
            FormatAssetStatus("当前环境音", sceneIndex, sceneChoices),
            !string.IsNullOrWhiteSpace(custom),
            StoryFunctionService.SplitFunctionValues(custom).Skip(1).Any(),
            choiceValues.Count > 0,
            functionInspector.FunctionRows,
            StoryBranchService.GetOptionsForChoices(document, choiceValues),
            functionInspector.TransitionText,
            functionInspector.TransitionMode,
            // 暂停中仍保留曲目信息，方便在前一句看到并修改索引。
            bgmSuppressed
                ? $"暂停中 · {FormatAssetValue(bgmIndex, bgmChoices)}"
                : FormatAssetValue(bgmIndex, bgmChoices),
            IsSilentAmbient(sceneIndex, sceneChoices) ? "无音效" : FormatAssetValue(sceneIndex, sceneChoices),
            BuildAssetWarning(backgroundIndex, backgroundChoices.Count, "背景图", "张",
                bgmIndex, bgmChoices.Count, "BGM", "首",
                sceneIndex, sceneChoices.Count, "环境音", "个"));
    }

    /// <summary>
    /// 这句环境音是不是"静音占位"。
    ///
    /// 【SoundAir 是什么】素材库里约定用一个静音素材 <c>Sc00_SoundAir</c> 表示"没有环境音"——
    /// 播放它等于什么都不放，但号仍然落在合法范围内（0 号），同步到引擎那边也一致。
    /// 所以检查器把它显示成「无音效」，比显示 "0: SoundAir" 直观。
    /// </summary>
    private static bool IsSilentAmbient(int rawIndex, IReadOnlyList<StoryAssetChoice> sceneChoices)
    {
        if (ResolveAssetIndex(rawIndex, sceneChoices.Count) is not int index)
        {
            return false;
        }

        var choice = sceneChoices[index];
        // 名字可能是备注（"无声音"）也可能是英文（"SoundAir"），两样都认；
        // 再兜一层文件路径 —— 用户把备注改掉之后，靠文件名仍然能认出来。
        if (choice.Name.Contains("SoundAir", System.StringComparison.OrdinalIgnoreCase) ||
            choice.Name.Contains("无声音", System.StringComparison.Ordinal))
        {
            return true;
        }

        return choice.AudioPath is { } audioPath &&
               System.IO.Path.GetFileNameWithoutExtension(audioPath)
                   .Contains("SoundAir", System.StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 这一句的素材号有没有问题：越界 / 素材库为空。
    /// 只报**真问题**：号在范围内时一律返回空串（每句都会走到这里，不能制造噪音）。
    /// </summary>
    private static string BuildAssetWarning(
        int backgroundIndex,
        int backgroundCount,
        string backgroundLabel,
        string backgroundUnit,
        int bgmIndex,
        int bgmCount,
        string bgmLabel,
        string bgmUnit,
        int sceneIndex,
        int sceneCount,
        string sceneLabel,
        string sceneUnit)
    {
        var warnings = new List<string>();
        AddAssetWarning(warnings, backgroundIndex, backgroundCount, backgroundLabel, backgroundUnit);
        AddAssetWarning(warnings, bgmIndex, bgmCount, bgmLabel, bgmUnit);
        AddAssetWarning(warnings, sceneIndex, sceneCount, sceneLabel, sceneUnit);
        return string.Join("；", warnings);
    }

    private static void AddAssetWarning(
        List<string> warnings,
        int rawIndex,
        int assetCount,
        string label,
        string unit)
    {
        if (assetCount == 0)
        {
            warnings.Add($"{label}：素材库里没有文件");
            return;
        }

        if (rawIndex < 0 || rawIndex >= assetCount)
        {
            warnings.Add($"{label}号 {rawIndex} 越界（共 {assetCount} {unit}）");
        }
    }
}
