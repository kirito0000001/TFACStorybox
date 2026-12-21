using System;
using Microsoft.UI.Dispatching;

namespace GalExcleTools.Controls;

/// <summary>
/// 自动保存弹窗的文本输入防抖器（默认 400 ms，只执行最后一次）。
///
/// <para>【适用场景】弹窗里逐字符触发的自由文本输入（标题/正文/售价/URL/系统需求等）：
/// 每次输入已经更新内存文档，用本类延迟落盘；下拉、勾选、按钮等离散操作仍然立即保存。
/// 离开弹窗前必须调用 <see cref="Flush"/> 把尚未触发的保存补上。</para>
///
/// <para>【为什么不是所有保存都防抖】勾选/下拉/增删条目这类操作本来就不会高频触发，
/// 立即保存才能马上更新概览行和失败提示；长文本输入每键写整个 JSON 会卡磁盘和 UI。</para>
/// </summary>
internal sealed class AutosaveDebouncer : IDisposable
{
    private readonly Action _save;
    private readonly DispatcherQueueTimer _timer;
    private bool _pending;

    public AutosaveDebouncer(
        DispatcherQueue dispatcher,
        Action save,
        int delayMilliseconds = 400)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(save);
        _save = save;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(50, delayMilliseconds));
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) =>
        {
            if (!_pending)
            {
                return;
            }

            _pending = false;
            _save();
        };
    }

    /// <summary>是否还有尚未落盘的输入。</summary>
    public bool HasPending => _pending;

    /// <summary>记一次待保存并重新开始计时；连续输入只会在停顿后保存一次。</summary>
    public void Schedule()
    {
        _pending = true;
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>取消待保存（调用方已经马上执行了一次包含最新内存状态的保存）。</summary>
    public void CancelPending()
    {
        _timer.Stop();
        _pending = false;
    }

    /// <summary>立刻补一次待保存（关弹窗前调用）；没有待保存时什么都不做。</summary>
    public void Flush()
    {
        if (!_pending)
        {
            return;
        }

        _timer.Stop();
        _pending = false;
        _save();
    }

    public void Dispose()
    {
        _timer.Stop();
        _pending = false;
    }
}
