using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 「到第 i 句为止」的几个**前缀状态**：BGM 有没有被前面的 <c>BGM_Stop</c> 关掉、
/// 当前生效的背景转场模式（<c>BGLerpMode_n</c>）、当前显示的道具图（<c>ItemShow_n</c> / <c>ItemOFF</c>）。
///
/// 【为什么要有这张表】
/// 原来每换一句都从第 0 句重扫到当前句（两个状态各扫一遍，第二个每句还要拆字符串）——
/// 那是 **O(n) 且同步跑在 UI 线程上**。连点 k 次就是 O(k²)：
/// 第 120 句时点一次要 240 次迭代 + 120 次字符串拆分，越点越卡，卡到界面不响应
///（2026-10 用户报的「快速切会卡很久」，这是第一顺位的原因）。
///
/// 这两个值都是"从第 0 句累加到当前句"的性质，所以整表算**一次**就够，
/// 之后每次换句只是查一下数组 —— O(1)。
///
/// 【什么时候失效】
/// 只在**用户改动**时失效，换句不失效：
/// - 行数变了（插入 / 删除 / 换章）→ 长度对不上，自动重建；
/// - 编辑了某一句 → <c>SaveCurrentStoryRow</c> 里显式 <see cref="Invalidate"/>；
/// - 载入新章节 → <c>LoadStoryDocument</c> 后显式 <see cref="Invalidate"/>。
/// 换句路径上一次都不失效，所以连点几百次也只建过一次表。
///
/// 【为什么从 MainWindow 搬出来】它一行界面代码都没有；搬进 Service 之后
/// 窗口分部只剩"查一下、把结果塞给播放状态"这一层。
/// </summary>
internal sealed class StoryPersistentStateService
{
    private bool[]? _bgmSuppressedByRow;
    private int[]? _transitionModeByRow;
    private int[]? _itemIndexByRow;
    private string[][]? _activeVfxByRow;
    private StoryFunctionSemantics _semantics = StoryFunctionSemantics.Default;

    /// <summary>
    /// 程序语义取值（BGM 开始/停止、转场前缀）。BGM 的代号和分支代号都可改，
    /// 所以这两个值必须由宿主在查询前注入（见 <c>MainWindow.RefreshStoryFunctionSemantics</c>）。
    /// 换了值就作废缓存 —— 判定口径变了，旧表不能再用。
    /// </summary>
    public StoryFunctionSemantics Semantics
    {
        get => _semantics;
        set
        {
            if (Equals(_semantics, value))
            {
                return;
            }

            _semantics = value;
            Invalidate();
        }
    }

    /// <summary>文档 / 行被改动时调用 —— 下一次需要时会整表重建。</summary>
    public void Invalidate()
    {
        _bgmSuppressedByRow = null;
        _transitionModeByRow = null;
        _itemIndexByRow = null;
        _activeVfxByRow = null;
    }

    /// <summary>BGM 到这一句时是不是处于“被关掉”的状态（<c>BGM_Stop</c> 之后、<c>BGM_Start</c> 之前）。</summary>
    public bool IsBgmSuppressed(IReadOnlyList<StoryRow> rows, int rowIndex)
    {
        EnsureCache(rows);
        return _bgmSuppressedByRow![ClampIndex(rows, rowIndex)];
    }

    /// <summary>到这一句为止生效的背景转场模式（0 入场黑屏 / 1 黑屏转场 / 2 渐变）。</summary>
    public int GetTransitionMode(IReadOnlyList<StoryRow> rows, int rowIndex)
    {
        EnsureCache(rows);
        return _transitionModeByRow![ClampIndex(rows, rowIndex)];
    }

    /// <summary>
    /// 到这一句为止**正在显示的道具图下标**；<c>-1</c> = 不显示。
    ///
    /// <para>和 BGM 暂停、转场模式一样是**前缀状态**：道具图一旦显示就一直挂着，
    /// 直到某一句写了 <c>ItemOFF</c> 才关掉。所以第 50 句显示的道具，
    /// 第 51 句（没写任何道具函数）仍然要显示 —— 不能只看本句的 Custom。</para>
    /// </summary>
    public int GetVisibleItemIndex(IReadOnlyList<StoryRow> rows, int rowIndex)
    {
        EnsureCache(rows);
        return _itemIndexByRow![ClampIndex(rows, rowIndex)];
    }

    /// <summary>
    /// 到这一句为止**还挂着的特效**（VFXON_x 之后、VFXOFF_x 之前一直算）。
    ///
    /// <para>和 BGM 暂停、道具图一样是前缀状态：第 5 句开的特效，第 50 句仍然挂着，
    /// 直到某一句写了对应的 VFXOFF_x。</para>
    /// </summary>
    public IReadOnlyList<string> GetActiveVfxCodes(IReadOnlyList<StoryRow> rows, int rowIndex)
    {
        EnsureCache(rows);
        return _activeVfxByRow![ClampIndex(rows, rowIndex)];
    }

    private static int ClampIndex(IReadOnlyList<StoryRow> rows, int rowIndex)
    {
        return rows.Count == 0 ? 0 : Math.Clamp(rowIndex, 0, rows.Count - 1);
    }

    private void EnsureCache(IReadOnlyList<StoryRow> rows)
    {
        if (_bgmSuppressedByRow is not null &&
            _transitionModeByRow is not null &&
            _itemIndexByRow is not null &&
            _activeVfxByRow is not null &&
            _bgmSuppressedByRow.Length == rows.Count)
        {
            return;
        }

        var suppression = new bool[rows.Count];
        var transitionMode = new int[rows.Count];
        var itemIndex = new int[rows.Count];
        var activeVfxByRow = new string[rows.Count][];
        var suppressed = false;
        var mode = 0;
        var visibleItem = -1;
        var activeVfx = new List<string>();
        for (var i = 0; i < rows.Count; i++)
        {
            // 一次遍历同时算三个状态 —— 原来那两遍扫描本来也是同一份数据。
            var functionValue = rows[i].Get("Custom");
            if (StoryFunctionService.ContainsExactFunction(functionValue, Semantics.BgmStopValue))
            {
                suppressed = true;
            }
            else if (StoryFunctionService.ContainsExactFunction(functionValue, Semantics.BgmStartValue))
            {
                suppressed = false;
            }

            foreach (var item in StoryFunctionService.SplitFunctionValues(functionValue))
            {
                if (StoryFunctionService.TryParseBackgroundTransitionMode(item, out var parsedMode, Semantics.TransitionIndicator))
                {
                    mode = parsedMode;
                }

                // 特效：开了就一直挂着，关掉才移除。按出现顺序处理（先开后关 = 最终关着）。
                var vfxCode = GetSuffixedCode(item, Semantics.VfxOnIndicator);
                if (vfxCode is not null)
                {
                    if (!activeVfx.Any(code => string.Equals(code, vfxCode, StringComparison.OrdinalIgnoreCase)))
                    {
                        activeVfx.Add(vfxCode);
                    }
                }
                else
                {
                    var closedVfx = GetSuffixedCode(item, Semantics.VfxOffIndicator);
                    if (closedVfx is not null)
                    {
                        activeVfx.RemoveAll(code => string.Equals(code, closedVfx, StringComparison.OrdinalIgnoreCase));
                    }
                }

                // 道具图：显示某一张 / 关掉。**按出现顺序**处理，后写的覆盖先写的 ——
                // 互斥由编辑侧保证，但老数据里可能两条都在，这时以最后那条为准（和引擎一致）。
                if (StoryFunctionService.TryParseItemShowIndex(item, out var parsedItem, Semantics.ItemShowIndicator))
                {
                    visibleItem = parsedItem;
                }
                else if (string.Equals(
                             item.Trim(),
                             Semantics.ItemOffValue,
                             StringComparison.OrdinalIgnoreCase))
                {
                    visibleItem = -1;
                }
            }

            suppression[i] = suppressed;
            transitionMode[i] = mode;
            itemIndex[i] = visibleItem;
            activeVfxByRow[i] = activeVfx.ToArray();
        }

        _bgmSuppressedByRow = suppression;
        _transitionModeByRow = transitionMode;
        _itemIndexByRow = itemIndex;
        _activeVfxByRow = activeVfxByRow;
    }

    /// <summary>取 <c>前缀_代号</c> 的代号部分；前缀不匹配返回 null。</summary>
    private static string? GetSuffixedCode(string functionValue, string indicator)
    {
        var value = functionValue.Trim();
        var prefix = $"{indicator.Trim()}_";
        return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && value.Length > prefix.Length
            ? value[prefix.Length..]
            : null;
    }
}
