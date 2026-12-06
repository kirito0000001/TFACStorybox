using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 「本句检查器」要显示的东西：背景 / BGM / 环境音当前指向哪个素材、这一句有哪些函数、
/// 有没有未注册函数、当前小节的分支去向、以及转场模式。
///
/// 【为什么单独一个 Service】
/// 原来这一坨写在 <c>MainWindow.UpdateStoryToolbarCurrentInfo</c> + <c>UpdateStoryFunctionInspector</c> 里，
/// 它做的是"这一句到底算什么意思"（号越界 = 无、函数没登记要标出来、
/// 转场函数是"本句先应用"还是"沿用"），不是"控件怎么摆"。
/// 这些规则离了编辑器就没法单独跑，一个字符串拼错只能靠肉眼比对。
///
/// 现在窗口那边只剩：拿素材列表 → 调 <see cref="Build"/> → 把结果逐个赋给 ViewModel。
/// </summary>
internal sealed record StoryRowInspectorSnapshot(
    string BackgroundText,
    string BackgroundValue,
    string BgmText,
    string BgmValue,
    string SceneText,
    string SceneValue,
    string FunctionText,
    bool HasFunction,
    bool HasMultipleFunctions,
    bool HasChoices,
    IReadOnlyList<StoryFunctionRow> FunctionRows,
    IReadOnlyList<StoryBranchInspectorItem> BranchItems,
    /// <summary>这一句触发的选项（「选项」那一组；没有选项时是空表）。</summary>
    IReadOnlyList<StoryChoiceInspectorItem> ChoiceItems,
    string TransitionText,
    bool HasTransitionFunction,
    int TransitionMode,
    /// <summary>BGM 的**持续状态**：播放中 / 暂停中（前面有 BGM_Stop，还没遇到 BGM_Start）。</summary>
    string BgmStatusText,
    string BgmStatusTip,
    /// <summary>BGM 行显示的值：暂停中就直接写「暂停中」，否则是"号: 曲子名"。</summary>
    string BgmRowValue,
    /// <summary>环境音行显示的值：SoundAir 是"无音效"的固定占位素材，显示成「无音效」。</summary>
    string SceneRowValue,
    /// <summary>这一句的素材号有问题时的提示（越界 / 素材库为空）；没问题就是空串。</summary>
    string AssetWarningText);

/// <summary>只要"函数 + 转场"那一块（媒体播放那条路只关心这个，不用去枚举素材目录）。</summary>
internal sealed record StoryFunctionInspector(
    IReadOnlyList<StoryFunctionRow> FunctionRows,
    string TransitionText,
    bool HasTransitionFunction,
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
    /// <param name="itemChoices">
    /// 道具图候选（下标 + 名称）。给了的话，「显示道具」那一行显示**道具名**而不是下标
    /// （2026-12-05 接的道具图开关，和特殊音效同一套处理）。
    /// </param>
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
        var hasTransitionFunction = false;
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
                hasTransitionFunction = true;
            }

            // 「播放一次性特殊音效」：右边显示**素材名**，不显示下标（用户 2026-11-25 提的）。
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

            // 「播放视频」同理：显示视频名，不显示下标。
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

            // 「显示道具」：ItemShow_3 → 道具名（用户 2026-12-05）。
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

        // ⚠️ 文字里**不再带「本句先应用 / 沿用」前缀**（2026-12-05 用户要求）。
        //
        // 那层前缀本来就是给"只读一行文字"时区分用的；现在这一行可点击、要按它改值，
        // 前缀反而挤占了值的位置，而且右栏宽度有限 —— 只留「索引：备注」：
        //   0：游戏入场黑屏 / 1：正常黑屏转场 / 2：背景图渐变过渡
        //
        // 「本句到底有没有写这条函数」仍然完整保留在 HasTransitionFunction 里，
        // 需要区分的地方（比如状态提示）读那个字段，不要回头往文字里塞前缀。
        var transitionText = StoryFunctionService.GetBackgroundTransitionModeDisplay(transitionMode);
        return new StoryFunctionInspector(functionRows, transitionText, hasTransitionFunction, transitionMode);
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
        int section,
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
            FormatAssetValue(bgmIndex, bgmChoices),
            FormatAssetStatus("当前环境音", sceneIndex, sceneChoices),
            FormatAssetValue(sceneIndex, sceneChoices),
            string.IsNullOrWhiteSpace(custom) ? "当前函数：无" : $"当前函数：{custom}",
            !string.IsNullOrWhiteSpace(custom),
            StoryFunctionService.SplitFunctionValues(custom).Skip(1).Any(),
            choiceValues.Count > 0,
            functionInspector.FunctionRows,
            StoryBranchService.GetRoutesForSection(document, section),
            StoryBranchService.GetOptionsForChoices(document, choiceValues),
            functionInspector.TransitionText,
            functionInspector.HasTransitionFunction,
            functionInspector.TransitionMode,
            bgmSuppressed ? "暂停中" : "播放中",
            bgmSuppressed
                ? "前面的句子里有 BGM_Stop，直到遇到 BGM_Start 才恢复"
                : "当前句的 BGM 正常播放（没有被 BGM_Stop 关掉）",
            // 暂停中也要**看得见是哪首**（2026-12-06 用户：「那里被暂停中占用了」）。
            // 以前这里直接写「暂停中」，曲子号被顶掉，想在前一句提前改索引根本看不到当前是哪首。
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
