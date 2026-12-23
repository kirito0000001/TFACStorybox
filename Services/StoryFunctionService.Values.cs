using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

internal static partial class StoryFunctionService
{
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
