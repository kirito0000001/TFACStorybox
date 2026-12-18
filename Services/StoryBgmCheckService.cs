using System;
using System.Collections.Generic;
using System.Globalization;

namespace GalExcleTools.Services;

/// <summary>一条 BGM 合规问题（2026-12-18）。</summary>
/// <param name="RowIndex">0 起的行号（界面显示 +1）。</param>
/// <param name="Kind">问题种类。</param>
/// <param name="Detail">具体说明（含曲名）。</param>
/// <param name="CanFix">能不能被「一键合规」自动改。</param>
internal sealed record StoryBgmCheckIssue(
    int RowIndex,
    string Kind,
    string Detail,
    bool CanFix)
{
    public string DisplayText =>
        $"第 {RowIndex + 1} 句 · {Kind}{(CanFix ? string.Empty : "（需手动）")} · {Detail}";
}

/// <summary>
/// 剧情 BGM 排法的合规检查（2026-12-18）。
///
/// <para>背景（前几轮定下来的口径）：BGM 索引逐句存；真正起播由 <c>BGM_Start</c> 触发；
/// <c>BGM_Stop</c> 优先于索引播放，把 BGM 挂起（暂停）。</para>
///
/// <list type="number">
/// <item><b>开始那一句才改索引</b>：<c>BGM_Start</c> 行与上一行索引不同 →
/// 引擎到开始那一下先用上一句的旧曲起播，过一秒才切到新曲
/// （“在 BGMStart 的前一个文本就把索引改过去”）。</item>
/// <item><b>暂停中改了索引</b>：<c>BGM_Stop</c> 之后、<c>BGM_Start</c> 之前有行与上一行不同 →
/// 暂停期间换索引容易让虚幻同时播两条 BGM
/// （“从停止的 BGM 切换后，把上一个也切至对应的 BGM”）。
/// 工具改 BGM 时会把上一句一起改，所以合规数据里暂停段要么全段同值、
/// 要么变化就发生在 Stop 那行。</item>
/// <item><b>BGM_Start 前没有处于暂停</b>：多余的开始函数（只报告，不自动改）。</item>
/// <item><b>BGM 索引越界</b>（只报告，不自动改）。</item>
/// </list>
///
/// <para>修法统一是：把这一句的 BGM 索引抄到**上一句**。<see cref="ApplyFixes"/> 从后往前一趟，
/// 改完上一句后紧接着就会轮到它自己判，所以连锁会自动一路推到 Stop 那行
/// （最后整个暂停段的索引都等于恢复时要播的那首）。</para>
/// </summary>
internal static class StoryBgmCheckService
{
    /// <summary>扫一遍：只报问题、不改内容。</summary>
    public static List<StoryBgmCheckIssue> Scan(
        IReadOnlyList<StoryRow> rows,
        StoryFunctionSemantics semantics,
        IReadOnlyList<StoryAssetChoice> bgmChoices)
    {
        var issues = new List<StoryBgmCheckIssue>();
        // 上一句处理完后的状态：是否处于暂停中（和 StoryPersistentStateService 同一套状态机）。
        var suppressedBefore = false;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var custom = row.Get("Custom");
            var hasStop = StoryFunctionService.ContainsExactFunction(custom, semantics.BgmStopValue);
            var hasStart = StoryFunctionService.ContainsExactFunction(custom, semantics.BgmStartValue);
            // 同句同时有 Stop / Start 时按 Stop 优先（和 StoryPersistentStateService 一致）。
            var isResume = hasStart && !hasStop;
            var bgm = ParseBgmIndex(row);
            var previousBgm = index > 0 ? ParseBgmIndex(rows[index - 1]) : bgm;

            if (bgmChoices.Count > 0 && (bgm < 0 || bgm >= bgmChoices.Count))
            {
                issues.Add(new StoryBgmCheckIssue(
                    index,
                    "BGM 索引越界",
                    $"索引 {bgm} 超出 BGM 列表（共 {bgmChoices.Count} 首）。",
                    CanFix: false));
            }

            if (index > 0 && bgm != previousBgm)
            {
                if (isResume && suppressedBefore)
                {
                    issues.Add(new StoryBgmCheckIssue(
                        index,
                        "BGM_Start 当句才改索引",
                        $"这一句才把 BGM 改成 {DescribeBgm(bgm, bgmChoices)}，上一句还是 {DescribeBgm(previousBgm, bgmChoices)}。",
                        CanFix: true));
                }
                else if (suppressedBefore && !isResume && !hasStop)
                {
                    issues.Add(new StoryBgmCheckIssue(
                        index,
                        "暂停中改了索引",
                        $"暂停中这一句从 {DescribeBgm(previousBgm, bgmChoices)} 变成 {DescribeBgm(bgm, bgmChoices)}，上一句没有一起改。",
                        CanFix: true));
                }
            }

            if (isResume && !suppressedBefore)
            {
                issues.Add(new StoryBgmCheckIssue(
                    index,
                    "BGM_Start 前面没有处于暂停",
                    "这一句有开始函数，但前面没有生效中的 BGM_Stop（没有暂停可恢复）。",
                    CanFix: false));
            }

            if (hasStop)
            {
                suppressedBefore = true;
            }
            else if (hasStart)
            {
                suppressedBefore = false;
            }
        }

        return issues;
    }

    /// <summary>
    /// 把可修的问题一次改完：把变化行（开始句 / 暂停中变化句）的 BGM 索引抄到上一句。
    ///
    /// <para>从后往前一趟：改完 <c>i - 1</c> 后紧接着轮到 <c>i - 1</c> 自己判定，
    /// 于是变化点会一路前移到 Stop 那一句（Stop 句的“上一句状态”是播放中，链到此为止）。</para>
    ///
    /// <para>⚠️ 只改 <c>BGM</c> 列，不碰函数 / 其他列。返回真的被改动的行数。</para>
    /// </summary>
    public static int ApplyFixes(
        IList<StoryRow> rows,
        StoryFunctionSemantics semantics)
    {
        if (rows.Count < 2)
        {
            return 0;
        }

        // 「上一句结束时是否暂停中」只取决于 Custom 里的函数，和 BGM 值无关 —— 先算好，改值时不用重算。
        var suppressedBefore = new bool[rows.Count];
        var suppressed = false;
        for (var index = 0; index < rows.Count; index++)
        {
            suppressedBefore[index] = suppressed;
            var custom = rows[index].Get("Custom");
            if (StoryFunctionService.ContainsExactFunction(custom, semantics.BgmStopValue))
            {
                suppressed = true;
            }
            else if (StoryFunctionService.ContainsExactFunction(custom, semantics.BgmStartValue))
            {
                suppressed = false;
            }
        }

        var fixedCount = 0;
        for (var index = rows.Count - 1; index >= 1; index--)
        {
            // 只处理「开始句」和「暂停中的变化句」；Stop 句本身是允许发生变化的（Stop 优先于索引播放）。
            if (!suppressedBefore[index])
            {
                continue;
            }

            if (StoryFunctionService.ContainsExactFunction(rows[index].Get("Custom"), semantics.BgmStopValue))
            {
                continue;
            }

            var bgm = ParseBgmIndex(rows[index]);
            if (bgm == ParseBgmIndex(rows[index - 1]))
            {
                continue;
            }

            rows[index - 1].Set("BGM", bgm.ToString(CultureInfo.InvariantCulture));
            fixedCount++;
        }

        return fixedCount;
    }

    private static int ParseBgmIndex(StoryRow row)
    {
        var text = row.Get("BGM").Trim();
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
            ? index
            : 0;
    }

    private static string DescribeBgm(int index, IReadOnlyList<StoryAssetChoice> choices)
    {
        foreach (var choice in choices)
        {
            if (choice.Index == index)
            {
                return $"{index}: {choice.Name}";
            }
        }

        return index.ToString(CultureInfo.InvariantCulture);
    }
}
