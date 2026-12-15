using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

internal static partial class StoryFunctionService
{
    // 内置模板（常量、Create*Template、Is*Template）与种类判定（ResolveKind / ToBranchMode）
    // 都在 StoryFunctionService.Templates.cs —— 那是"规则源头"，单独放。

    public static List<FunctionEntry> CreateDefaultFunctions()
    {
        return
        [
            CreateChoiceFunctionTemplate(),
            CreateChapterJumpFunctionTemplate(),
            CreateSegmentJumpFunctionTemplate(),
            new FunctionEntry("default-scene-sfx", "播放一次性特殊音效", "Scene", "音频", [], "播放一次特殊音效，不循环。") { Kind = FunctionKind.AssetIndex, BranchMode = FunctionBranchMode.AssetIndex },
            new FunctionEntry(BackgroundTransitionFunctionTemplateId, "背景切换模式", BackgroundTransitionFunctionTemplateIndicator, "背景", [], "设置背景图切换时使用的过渡方式。") { Kind = FunctionKind.FixedBranch, BranchMode = FunctionBranchMode.Fixed, Branches = [new("0", "游戏入场黑屏"), new("1", "正常黑屏转场"), new("2", "背景图渐变过渡")] },
            new FunctionEntry("default-vfx-on", "开启指定特效", "VFXON", "特效", [], "开启指定名称的画面特效。") { Kind = FunctionKind.FixedBranch, BranchMode = FunctionBranchMode.Fixed },
            new FunctionEntry("default-vfx-off", "关闭指定特效", "VFXOFF", "特效", [], "关闭指定名称的画面特效。") { Kind = FunctionKind.FixedBranch, BranchMode = FunctionBranchMode.Fixed },
            new FunctionEntry("default-transanim", "播放动画序列", "TransAnim", "动画", [], "播放指定索引的动画序列。") { Kind = FunctionKind.FixedBranch, BranchMode = FunctionBranchMode.Fixed },
            new FunctionEntry("default-medplay", "播放视频", "MedPlay", "视频", [], "播放指定索引的视频。") { Kind = FunctionKind.FixedBranch, BranchMode = FunctionBranchMode.Fixed },
            CreateBgmFunctionTemplate(),
            new FunctionEntry("default-title-show", "大标题显示", "TitleShowMode", "标题", [], "使用当前剧情文本显示大标题。") { Kind = FunctionKind.Value },
            new FunctionEntry("default-close-all-fx", "关闭所有特效", "CloseAllFX", "特效", [], "关闭当前所有画面特效。") { Kind = FunctionKind.Value }
        ];
    }

    public static bool EnsureBuiltInFunctionTemplates(List<FunctionEntry> functions)
    {
        var changed = false;
        changed |= RemoveLegacyBgmFunctionTemplates(functions);
        changed |= EnsureBuiltInFunctionTemplate(functions, CreateChoiceFunctionTemplate(), IsChoiceFunctionTemplate, 0);
        changed |= EnsureBuiltInFunctionTemplate(functions, CreateChapterJumpFunctionTemplate(), IsChapterJumpFunctionTemplate, 1);
        changed |= EnsureBuiltInFunctionTemplate(functions, CreateSegmentJumpFunctionTemplate(), IsSegmentJumpFunctionTemplate, 2);
        changed |= EnsureBuiltInFunctionTemplate(functions, CreateBgmFunctionTemplate(), IsBgmFunctionTemplate, 3);
        return changed;
    }

    /// <summary>
    /// 这个值是不是这个函数的取值（<c>Indicator</c> 本身，或 <c>Indicator_分支</c>）。
    ///
    /// 检查器点了某一行函数后，要靠它从函数表里找回"这一行属于哪条函数"，
    /// 才能拿那条函数的定义去算"更换取值"的候选。
    /// </summary>
    public static bool ValueBelongsTo(FunctionEntry function, string functionValue)
    {
        var value = functionValue.Trim();
        var indicator = function.Indicator.Trim();
        if (indicator.Length == 0 || value.Length == 0)
        {
            return false;
        }

        if (string.Equals(value, indicator, StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith($"{indicator}_", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return ResolveKind(function) switch
        {
            FunctionKind.Choice => Regex.IsMatch(value, @"-\d{2}-Choice\d+$", RegexOptions.IgnoreCase),
            FunctionKind.ChapterJump => value.StartsWith("IntoChapter_", StringComparison.OrdinalIgnoreCase),
            FunctionKind.SegmentJump => value.StartsWith("IntoSegment_", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    /// <summary>
    /// 把一个函数取值翻译成「本句取值」那一栏的人话（检查器右栏用）。
    ///
    /// 固定分支 → 分支备注（没有备注就用分支码）；章节跳转 → 章节代号；
    /// 小节跳转 → 第 N 小节；素材下标 → 数字。翻译不出来就原样返回 ——
    /// 至少让用户看到 `Custom` 里到底写了什么。
    /// </summary>
    public static string DescribeFunctionValue(FunctionEntry function, string functionValue)
    {
        var value = functionValue.Trim();
        var indicator = function.Indicator.Trim();
        var suffix = value.StartsWith($"{indicator}_", StringComparison.OrdinalIgnoreCase)
            ? value[(indicator.Length + 1)..]
            : value;

        switch (ResolveKind(function))
        {
            case FunctionKind.FixedBranch:
                var branch = function.Branches.FirstOrDefault(item =>
                    string.Equals(item.Code, suffix, StringComparison.OrdinalIgnoreCase));
                if (branch is not null)
                {
                    return string.IsNullOrWhiteSpace(branch.Remark) ? suffix : branch.Remark;
                }

                // 运镜反向值（CM_M1c1B）：B 不是分支，翻译成「备注（反向）」。
                if (TryParseCameraReverseValue(function, value, out var reversedCode))
                {
                    var reversed = function.Branches.FirstOrDefault(item =>
                        string.Equals(item.Code, reversedCode, StringComparison.OrdinalIgnoreCase));
                    var reversedLabel = reversed is null || string.IsNullOrWhiteSpace(reversed.Remark)
                        ? reversedCode
                        : reversed.Remark;
                    return $"{reversedLabel}（反向）";
                }

                return suffix;

            case FunctionKind.ChapterJump:
                return value.StartsWith("IntoChapter_", StringComparison.OrdinalIgnoreCase)
                    ? value["IntoChapter_".Length..]
                    : value;

            case FunctionKind.SegmentJump:
                if (value.StartsWith("IntoSegment_", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(value["IntoSegment_".Length..], out var segment))
                {
                    // IntoSegment_00 存的是 **0 基**编号，对应的内部小节号是 segment + 1。
                    // 显示统一走 StorySectionDisplay —— 否则跳转函数写"第 1 小节"、
                    // 下拉框写"第 0 小节"，同一个目标两种叫法（2026-12-12）。
                    return StorySectionDisplay.FormatName(segment + 1);
                }

                return value;

            case FunctionKind.AssetIndex:
                return int.TryParse(suffix, out var assetIndex)
                    ? assetIndex.ToString(CultureInfo.InvariantCulture)
                    : suffix;

            // 数值取值：本句取值就是那个数字（「解锁图鉴」的 1 / 2 / 3）。
            case FunctionKind.Numeric:
                return suffix;

            // 文本取值：小心别把斜杠显示进去（它已经把一条函数拆成两条了，见 IsRegisteredFunctionValue）。
            case FunctionKind.Text:
                return suffix;

            // 开关取值：ON / OFF 说成「开 / 关」。
            case FunctionKind.Toggle:
                return string.Equals(suffix, "ON", StringComparison.OrdinalIgnoreCase)
                    ? "开"
                    : string.Equals(suffix, "OFF", StringComparison.OrdinalIgnoreCase)
                        ? "关"
                        : suffix;

            default:
                return value;
        }
    }

    public static bool IsRegisteredFunctionValue(
        string functionValue,
        IReadOnlyList<FunctionEntry> functions)
    {
        var value = functionValue.Trim();
        foreach (var function in functions)
        {
            // 校验规则跟着种类走：选项 / 跳转 / 素材下标各有各的合法形状，
            // 其余按"代号本身"或"代号_分支"匹配。以后接新种类只需要在这里加一个 case。
            switch (ResolveKind(function))
            {
                case FunctionKind.Choice:
                    if (Regex.IsMatch(value, @"-\d{2}-Choice\d+$", RegexOptions.IgnoreCase))
                    {
                        return true;
                    }

                    break;
                case FunctionKind.ChapterJump:
                    if (value.StartsWith("IntoChapter_", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    break;
                case FunctionKind.SegmentJump:
                    if (value.StartsWith("IntoSegment_", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    break;
                case FunctionKind.AssetIndex:
                    if (Regex.IsMatch(
                            value,
                            $"^{Regex.Escape(function.Indicator.Trim())}_\\d+$",
                            RegexOptions.IgnoreCase))
                    {
                        return true;
                    }

                    break;

                // 数值取值：代号_数字 就是合法值，数字不做范围校验（范围由游戏侧约定）。
                case FunctionKind.Numeric:
                    if (Regex.IsMatch(
                            value,
                            $"^{Regex.Escape(function.Indicator.Trim())}_\\d+$",
                            RegexOptions.IgnoreCase))
                    {
                        return true;
                    }

                    break;

                // 开关取值：只认 代号_ON / 代号_OFF 两种。
                case FunctionKind.Toggle:
                    if (Regex.IsMatch(
                            value,
                            $"^{Regex.Escape(function.Indicator.Trim())}_(?:ON|OFF)$",
                            RegexOptions.IgnoreCase))
                    {
                        return true;
                    }

                    break;

                // 文本取值：代号_任意文本。**不含斜杠和空白** ——
                // 斜杠是 Custom 列里多个函数的分隔符，含斜杠的值读回来会被拆成两条函数。
                case FunctionKind.Text:
                    if (value.StartsWith($"{function.Indicator.Trim()}_", StringComparison.OrdinalIgnoreCase) &&
                        value.Length > function.Indicator.Trim().Length + 1 &&
                        !value.Contains('/') &&
                        !value.Any(char.IsWhiteSpace))
                    {
                        return true;
                    }

                    break;
            }

            // 这两条是**普通函数**（Kind = Value、没有分支），但取值长短和别的不同：
            //   ItemShow_3 —— 带素材下标；ItemOFF —— 就是一个开关字面量。
            // 不在这里认出来的话，检查器会把 ItemShow_3 标成「未登记」，
            // 而且 BuildCollectedFunctionEntries 会把它当成一条没见过的函数收成新卡。
            if (IsItemShowFunctionTemplate(function) &&
                TryParseItemShowIndex(value, out _, function.Indicator))
            {
                return true;
            }

            if (function.Branches.Count == 0 && string.Equals(value, function.Indicator, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (function.Branches.Any(branch => string.Equals(
                    value,
                    $"{function.Indicator}_{branch.Code}",
                    StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            // 运镜反向值（CM_M1c1B）：末尾的 B 是"反向"标记、不是分支。
            // 不在这里认出来，打开项目时会被「从剧情收集」当成新分支塞进函数卡。
            if (TryParseCameraReverseValue(function, value, out _))
            {
                return true;
            }
        }

        return false;
    }

    /// <param name="knownFunctions">
    /// 现有函数卡。给了的话，"已经登记过的取值"就不再收集成新函数 ——
    /// 主代号可以改，写死的跳过规则（BGMStart/Scene_n…）认不出改名后的写法，
    /// 只靠代号黑名单会把 <c>Music_Start</c> 收成一条重复的函数卡。
    /// </param>
    public static List<FunctionEntry> BuildCollectedFunctionEntries(
        IEnumerable<string> functionValues,
        IReadOnlyList<FunctionEntry>? knownFunctions = null)
    {
        var families = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in functionValues.Select(value => value.Trim()).Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            if (string.Equals(value, "BGMStart", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "BGMStop", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(value, @"-\d{2}-Choice\d+$", RegexOptions.IgnoreCase) ||
                value.StartsWith("IntoChapter_", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("IntoSegment_", StringComparison.OrdinalIgnoreCase) ||
                // 特殊音效：Scene_3 的 3 是**素材目录下标**，不是可编辑分支。
                // 收进分支表会变成一份"扫描当时的快照"，新导入的音效就永远不在里面（用户 2026-11-24 踩过）。
                Regex.IsMatch(value, @"^Scene_\d+$", RegexOptions.IgnoreCase) ||
                // 改名之后的写法（如 Music_Start / SFX_3）黑名单认不出来 ——
                // 只要现有函数卡已经登记过这个取值，就不用再收集成新函数。
                (knownFunctions is { Count: > 0 } && IsRegisteredFunctionValue(value, knownFunctions)))
            {
                continue;
            }

            var parts = value.Split('_', 2, StringSplitOptions.TrimEntries);
            var mainCode = parts[0];
            if (!families.TryGetValue(mainCode, out var branches))
            {
                branches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                families[mainCode] = branches;
            }
            if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
            {
                branches.Add(parts[1]);
            }
        }

        return families
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new FunctionEntry(
                Guid.NewGuid().ToString("N"),
                pair.Key,
                pair.Key,
                string.Empty,
                [],
                "从剧情项目扫描收录。")
            {
                BranchMode = pair.Value.Count == 0 ? FunctionBranchMode.None : FunctionBranchMode.Fixed,
                Kind = pair.Value.Count == 0 ? FunctionKind.Value : FunctionKind.FixedBranch,
                Branches = pair.Value.OrderBy(code => code, NaturalSortComparer.Instance)
                    .Select(code => new FunctionBranch(code, string.Empty))
                    .ToList()
            })
            .ToList();
    }

    public static List<FunctionEntry> MergeCollectedFunctionEntries(
        IEnumerable<FunctionEntry> existingEntries,
        IEnumerable<FunctionEntry> collectedEntries)
    {
        var result = NormalizeFunctionCatalogEntries(existingEntries).ToList();
        foreach (var collected in collectedEntries)
        {
            var index = result.FindIndex(entry =>
                string.Equals(entry.Indicator, collected.Indicator, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                result.Add(collected);
                continue;
            }

            var existing = result[index];
            var branches = existing.Branches.Concat(collected.Branches)
                .GroupBy(branch => branch.Code, StringComparer.OrdinalIgnoreCase)
                .Select(MergeBranchCopies)
                .OrderBy(branch => branch.Code, NaturalSortComparer.Instance)
                .ToList();
            result[index] = existing with
            {
                BranchMode = existing.BranchMode == FunctionBranchMode.AssetIndex
                    ? FunctionBranchMode.AssetIndex
                    : branches.Count > 0 ? FunctionBranchMode.Fixed : existing.BranchMode,
                Branches = branches,
                Kind = FunctionKind.Auto
            };
            result[index] = result[index] with { Kind = ResolveKind(result[index]) };
        }

        return result;
    }

    public static int CollectFunctionsFromChapters(
        AssetLibraryInfo assetLibrary,
        IEnumerable<ChapterInfo> chapters,
        StoryDocumentRepository repository,
        JsonSerializerOptions jsonOptions)
    {
        var values = new List<string>();
        foreach (var chapter in chapters)
        {
            if (!repository.Exists(chapter))
            {
                continue;
            }
            var document = repository.Load(chapter);
            values.AddRange(document.Rows.SelectMany(row => SplitFunctionValues(row.Get("Custom"))));
        }

        var existing = ReadFunctions(assetLibrary, jsonOptions);
        var merged = MergeCollectedFunctionEntries(existing, BuildCollectedFunctionEntries(values, existing));
        if (JsonSerializer.Serialize(existing, jsonOptions) == JsonSerializer.Serialize(merged, jsonOptions))
        {
            return 0;
        }

        WriteFunctions(assetLibrary, merged, jsonOptions);
        return merged.Count - existing.Count;
    }

    public static string BuildChapterJumpFunctionValue(ChapterInfo chapter, string? projectCode)
    {
        var chapterCode = RemoveProjectCodePrefix(StoryCsvService.RemoveChapterSectionSuffix(chapter.Code), projectCode);
        return $"IntoChapter_{chapterCode}";
    }

    public static string BuildSegmentJumpFunctionValue(int section)
    {
        return $"IntoSegment_{Math.Max(0, section - 1):00}";
    }

    public static List<StoryObjectChoice> CreateChapterJumpChoices(IEnumerable<ChapterInfo> chapters, string? projectCode)
    {
        return chapters
            .Select(chapter =>
            {
                var functionValue = BuildChapterJumpFunctionValue(chapter, projectCode);
                return new StoryObjectChoice(
                    chapter.Code,
                    $"{chapter.Name} / {functionValue}",
                    functionValue);
            })
            .ToList();
    }

    public static List<StoryObjectChoice> CreateSegmentJumpChoices(int sectionCount)
    {
        return Enumerable.Range(1, Math.Max(1, sectionCount))
            .Select(section =>
            {
                var functionValue = BuildSegmentJumpFunctionValue(section);
                return new StoryObjectChoice(
                    section.ToString(CultureInfo.InvariantCulture),
                    $"{StorySectionDisplay.FormatName(section)} / {functionValue}",
                    functionValue);
            })
            .ToList();
    }

    public static List<StoryObjectChoice> CreateFunctionBranchChoices(FunctionEntry function)
    {
        return CreateFunctionBranchChoices(function, function.Branches);
    }

    /// <summary>
    /// 同上，但分支表由调用方指定。
    ///
    /// <para>用于"两张卡共用一份清单"的情况：<c>VFXOFF</c> 的候选要取 <c>VFXON</c> 的分支表，
    /// 而值仍然要写成 <c>VFXOFF_{code}</c> —— 所以前缀取 <paramref name="function"/> 的代号，
    /// 清单取 <paramref name="branches"/>。</para>
    /// </summary>
    public static List<StoryObjectChoice> CreateFunctionBranchChoices(
        FunctionEntry function,
        IReadOnlyList<FunctionBranch> branches)
    {
        return branches
            .Select(branch => new StoryObjectChoice(
                branch.Code,
                string.IsNullOrWhiteSpace(branch.Remark)
                    ? branch.Code
                    : $"{branch.Remark} / {branch.Code}",
                $"{function.Indicator}_{branch.Code}"))
            .ToList();
    }

    /// <summary>函数卡那一行的摘要：系统函数只写代号，其余写「代号 · 分支数」。</summary>
    public static string BuildFunctionCatalogSummary(FunctionEntry function)
    {
        // 数值 / 文本 / 开关取值都没有分支表，写"0 分支"会让人以为配错了（2026-12-12）。
        var kind = ResolveKind(function);
        if (kind is FunctionKind.Numeric or FunctionKind.Text or FunctionKind.Toggle)
        {
            var styleName = kind switch
            {
                FunctionKind.Numeric => "数值取值",
                FunctionKind.Text => "文本取值",
                _ => "开关取值"
            };
            return $"{function.Indicator} · {styleName}";
        }

        return function.BranchMode == FunctionBranchMode.System
            ? function.Indicator
            : function.Branches.Count == 0
                ? $"{function.Indicator} · 无分支"
                : $"{function.Indicator} · {function.Branches.Count} 个分支";
    }

    public static string BuildSuggestedChoiceIndicator(string prefix, IEnumerable<FunctionEntry> functions)
    {
        var existingCount = functions.Count(function =>
            string.Equals(function.Category, ChoiceFunctionCategory, StringComparison.OrdinalIgnoreCase) &&
            function.Indicator.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return $"{prefix}{existingCount + 1}";
    }

    public static string BuildChapterSectionCode(string chapterCode, int editorSection)
    {
        return $"{StoryCsvService.RemoveChapterSectionSuffix(chapterCode)}-{Math.Max(0, editorSection - 1):00}";
    }

    public static string BuildChapterSectionChoicePrefix(string chapterCode, int editorSection, string? projectCode)
    {
        var chapterSectionCode = RemoveProjectCodePrefix(BuildChapterSectionCode(chapterCode, editorSection), projectCode);
        return $"{chapterSectionCode}-Choice";
    }

    public static string BuildNextChoiceIndicator(
        string chapterCode,
        int editorSection,
        string? projectCode,
        IEnumerable<StoryRow> rows)
    {
        var prefix = BuildChapterSectionChoicePrefix(chapterCode, editorSection, projectCode);
        var chapterBaseCode = RemoveProjectCodePrefix(
            StoryCsvService.RemoveChapterSectionSuffix(chapterCode),
            projectCode);
        var maxChoiceIndex = rows
            .SelectMany(row => SplitFunctionValues(row.Get("Custom")))
            .Select(function => TryParseChapterChoiceFunctionIndex(function, chapterBaseCode))
            .Where(index => index > 0)
            .DefaultIfEmpty(0)
            .Max();

        return $"{prefix}{maxChoiceIndex + 1}";
    }

    public static int TryParseChapterChoiceFunctionIndex(string functionValue, string chapterBaseCode)
    {
        var match = Regex.Match(
            functionValue.Trim(),
            $"^{Regex.Escape(chapterBaseCode)}-\\d{{2}}-Choice(?<index>\\d+)$",
            RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["index"].Value, out var index)
            ? index
            : 0;
    }

    public static int TryParseChoiceFunctionIndex(string functionValue, string prefix)
    {
        if (!functionValue.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return int.TryParse(functionValue[prefix.Length..].Trim(), out var index) ? index : 0;
    }

    public static IEnumerable<string> SplitFunctionValues(string functionValue)
    {
        return string.IsNullOrWhiteSpace(functionValue)
            ? []
            : functionValue.Split(
                ['/'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static bool ContainsExactFunction(string functionValue, string functionName)
    {
        return SplitFunctionValues(functionValue)
            .Any(function => string.Equals(function, functionName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 往函数列末尾追加一个函数值；**已经有了就不重复加**（返回 false，<paramref name="result"/> 原样带回）。
    ///
    /// 【只给"程序替你补函数"用】两条路径：暂停中换 BGM 时补开始函数、
    /// 在「更换BGM」里选「停止BGM」时补停止函数。
    /// 追加在末尾 —— 同句里本来有相反的那个函数时，执行顺序仍然是"先写先算"，
    /// 最终状态以最后那个为准，和用户手填一条是一回事。
    /// </summary>
    public static bool TryAppendFunctionValue(string? functionValue, string appendedValue, out string result)
    {
        result = functionValue?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(appendedValue))
        {
            return false;
        }

        if (ContainsExactFunction(result, appendedValue))
        {
            return false;
        }

        var append = appendedValue.Trim();
        result = string.IsNullOrWhiteSpace(result) ? append : $"{result}/{append}";
        return true;
    }

    public static IEnumerable<string> EnumerateFunctionDisplayNames(string functionValue)
    {
        var parts = SplitFunctionValues(functionValue).ToArray();
        if (parts.Length == 0 && !string.IsNullOrWhiteSpace(functionValue))
        {
            yield return functionValue.Trim();
            yield break;
        }

        foreach (var part in parts)
        {
            if (TryParseBackgroundTransitionMode(part, out var transitionMode))
            {
                yield return GetBackgroundTransitionModeRemark(transitionMode);
                continue;
            }

            yield return part;
        }
    }

    /// <summary>
    /// 解析背景转场取值（<c>BGLerpMode_n</c>）。<paramref name="indicator"/> 传这条函数**当前**主代号；
    /// 主代号可改，所以不能写死 "BGLerpMode"（不传时按旧默认兜底）。
    /// </summary>
    public static bool TryParseBackgroundTransitionMode(string functionValue, out int mode, string? indicator = null)
    {
        var prefix = string.IsNullOrWhiteSpace(indicator) ? "BGLerpMode" : indicator.Trim();
        var match = Regex.Match(
            functionValue.Trim(),
            $"^{Regex.Escape(prefix)}_(?<mode>\\d+)$",
            RegexOptions.IgnoreCase);
        if (match.Success && int.TryParse(match.Groups["mode"].Value, out mode))
        {
            mode = Math.Clamp(mode, 0, 2);
            return true;
        }

        mode = 0;
        return false;
    }

    /// <summary>
    /// 解析「播放视频」的取值（<c>MedPlay_2</c>）。<paramref name="indicator"/> 传这条函数当前主代号；
    /// 代号可改，不传按旧默认 "MedPlay" 兜底。
    /// </summary>
    public static bool TryParseVideoIndex(string functionValue, out int index, string? indicator = null)
    {
        index = 0;
        var prefix = string.IsNullOrWhiteSpace(indicator) ? "MedPlay" : indicator.Trim();
        var match = Regex.Match(
            functionValue.Trim(),
            $"^{Regex.Escape(prefix)}_(?<index>\\d+)$",
            RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["index"].Value, out index);
    }

    /// <summary>从函数表里找「播放视频」那条函数的当前主代号（找不到就退回 "MedPlay"）。</summary>
    public static string ResolveVideoIndicator(IReadOnlyList<FunctionEntry> functions)
    {
        foreach (var function in functions)
        {
            if (string.Equals(function.Id, "default-medplay", StringComparison.OrdinalIgnoreCase))
            {
                return function.Indicator.Trim();
            }
        }

        return "MedPlay";
    }

    /// <summary>解析「播放一次性特殊音效」的取值，如 <c>Scene_3</c> / <c>SFX_3</c>。
    /// <paramref name="indicator"/> 传这条函数**当前**的主代号 —— 代号可改，不能写死 "Scene"。
    /// 不传就按旧默认 "Scene"（只给还没掌握函数表的调用点兜底）。
    /// </summary>
    public static bool TryParseSoundEffectIndex(string functionValue, out int index, string? indicator = null)
    {
        index = 0;
        var prefix = string.IsNullOrWhiteSpace(indicator) ? "Scene" : indicator.Trim();
        var match = Regex.Match(
            functionValue.Trim(),
            $"^{Regex.Escape(prefix)}_(?<index>\\d+)$",
            RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["index"].Value, out index);
    }

    /// <summary>从函数表里找"特殊音效"那条函数的当前主代号（找不到就退回 "Scene"）。</summary>
    public static string ResolveSoundEffectIndicator(IReadOnlyList<FunctionEntry> functions)
    {
        foreach (var function in functions)
        {
            if (ResolveKind(function) == FunctionKind.AssetIndex &&
                IsSoundEffectFunctionTemplate(function))
            {
                return function.Indicator.Trim();
            }
        }

        return "Scene";
    }

    /// <summary>
    /// 解析「显示道具」的取值，如 <c>ItemShow_3</c>。
    /// <paramref name="indicator"/> 传这条函数**当前**的主代号（代号可改，不能写死）；
    /// 不传就按默认 <c>ItemShow</c>（只给还没掌握函数表的调用点兜底）。
    /// </summary>
    public static bool TryParseItemShowIndex(string functionValue, out int index, string? indicator = null)
    {
        index = 0;
        var prefix = string.IsNullOrWhiteSpace(indicator) ? "ItemShow" : indicator.Trim();
        var match = Regex.Match(
            functionValue.Trim(),
            $"^{Regex.Escape(prefix)}_(?<index>\\d+)$",
            RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["index"].Value, out index);
    }

    public static string GetBackgroundTransitionModeDisplay(int mode)
    {
        return mode switch
        {
            1 => "1：正常黑屏转场",
            2 => "2：背景图渐变过渡",
            _ => "0：游戏入场黑屏"
        };
    }

    public static string GetBackgroundTransitionModeRemark(int mode)
    {
        return mode switch
        {
            1 => "正常黑屏转场",
            2 => "背景图渐变过渡",
            _ => "游戏入场黑屏"
        };
    }

}
