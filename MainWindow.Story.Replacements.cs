using System;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools;

/// <summary>
/// 「连续更换 / 连续粘贴」这一类操作的**同一条流程**。
///
/// 五处调用（更换背景图·BGM·环境音、粘贴基础素材、更换角色、更换立绘图层、粘贴整份立绘数据）
/// 原来各写一遍「建计划 → 弹窗三选一 → 按选择压范围 → 进撤销栈 → 落地 → 范围内善后 →
/// 入保存队列 → 提示 → 刷预览」。其中两条是硬约束：
///   · 撤销快照必须在落地**之前**（不然撤不回来）；
///   · 范围内善后必须在入队**之前**（同一笔改动一起存）。
/// 抄五遍就一定有一遍抄错 —— 2026-10-16「素材栏 Ctrl+V 必崩」就是有一条路用了错误类型的计划。
///
/// 现在拆成两半：
///   · <see cref="ConfirmStoryReplacementAsync"/>：弹窗（文案各条自己给），范围只有一句时不问；
///   · <see cref="CommitStoryReplacement"/>：撤销 → 落地 → 善后 → 入队。
/// 各条自己只剩「计划怎么建 / 提示怎么写 / 还要不要顺手刷什么」。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>确认框文案：标题 / 正文 / 两个按钮文字（关掉键留空，右键 / Esc 就是取消）。</summary>
    private sealed record StoryReplacementPrompt(
        string Title,
        string Message,
        string PrimaryText,
        string SecondaryText);

    /// <summary>
    /// 问一句「整段还是只改这一句」。
    ///
    /// 返回 <c>null</c> = 用户关掉了（右键 / Esc / 右上角 X），调用方什么都不做。
    /// 范围里只有当前这一句时**一律不问** —— 那种情况下两个按钮是同一件事
    ///（用户 2026-10-16 之后的要求）。
    ///
    /// ⚠️ 关掉键（<c>CloseButtonText</c>）传空串是刻意的：按项目规范弹窗可以右键 / Esc 关闭，
    /// 不需要可视的关闭键，而且有撤回兜底。注意它和 Secondary 不是一回事 ——
    /// 以前那个「取消」按钮正是关闭键，于是弹窗上只有两个按钮、也没有「只换一张」。
    /// </summary>
    private async Task<TPlan?> ConfirmStoryReplacementAsync<TPlan>(
        TPlan plan,
        StoryReplacementPrompt prompt,
        Func<TPlan, TPlan> shrinkToCurrentRow)
        where TPlan : class, IStoryReplacementPlan
    {
        if (plan is null || plan.Count <= 1)
        {
            return plan;
        }

        var result = await _dialogService.ShowAsync(new DialogRequest(
            prompt.Title,
            prompt.Message,
            prompt.PrimaryText,
            CloseButtonText: string.Empty,
            SecondaryButtonText: prompt.SecondaryText));
        if (result is DialogResultKind.None or DialogResultKind.Cancel)
        {
            return null;
        }

        return result == DialogResultKind.Secondary ? shrinkToCurrentRow(plan) : plan;
    }

    /// <summary>
    /// 确认之后的收尾：进撤销栈 → 落地 → 范围内善后 → 入保存队列。返回真正改了几句。
    ///
    /// 顺序不能换：撤销快照必须在落地**之前**（不然撤不回来），
    /// 善后必须在入队**之前**（同一笔改动一起存，免得存下「衣服换了、表情没归位」这种中间态）。
    /// </summary>
    private int CommitStoryReplacement<TPlan>(
        TPlan plan,
        string undoDescription,
        string undoDescriptionMultiple,
        Func<TPlan, int> apply,
        Action<TPlan>? afterApply = null)
        where TPlan : class, IStoryReplacementPlan
    {
        CaptureStoryUndoState(plan.Count > 1 ? undoDescriptionMultiple : undoDescription);
        var changedCount = apply(plan);
        afterApply?.Invoke(plan);
        QueueCurrentStoryDocumentSave();
        return changedCount;
    }
}
