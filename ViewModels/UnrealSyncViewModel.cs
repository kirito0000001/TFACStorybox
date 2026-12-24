using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.ViewModels;

/// <summary>
/// 界面上的一行 = 一条检测项 + 它该显示成什么颜色。
///
/// 检测层整行是一颗 <see cref="GalExcleTools.Controls.SettingRowButton"/>：
/// 左边是名称（第二行是类型标识），右边是当前位置、按合规染绿 / 黄 / 红。
/// 文字全部**转发**自 <see cref="UnrealSyncCheckItem"/> —— 那边已经算好了
/// （标题 / 期望 / 说明 / 状态 / 复制什么，都写在模型里），这里只补一样模型不该有的东西：颜色。
/// </summary>
internal sealed record UnrealSyncCheckRow(UnrealSyncCheckItem Item, Brush? StatusBrush)
{
    public string DisplayName => Item.DisplayName;

    /// <summary>整行按钮的第二行：类型标识（文件夹 / 文件 / 资产 · WidgetBlueprint）。</summary>
    public string TypeLabel => Item.TypeLabel;

    /// <summary>整行按钮的右侧值：当前位置（有完整磁盘路径就给完整的）。</summary>
    public string ValueText => Item.DisplayPath;

    public bool IsCompliant => Item.IsCompliant;

    /// <summary>
    /// 悬停提示：这一行点了干什么 + 旧卡片里的细字（状态 / 建在哪 / 磁盘实况）。
    ///
    /// 【为什么不显示在行里】两行按钮放不下这些，但排查时又用得上；
    /// 按 SettingRowButton 的规矩"实现细节放 ToolTip，不放 Value"，挪到悬停里。
    /// </summary>
    public string ToolTipText
    {
        get
        {
            var lines = new List<string>();
            // 同一个问题不要在悬停里说两遍：例如引擎那一项不合规时，
            // 「顶部状态」和「检查说明」都会带上同一条失败原因。
            void AddLine(string? line)
            {
                if (!string.IsNullOrWhiteSpace(line) && !lines.Contains(line))
                {
                    lines.Add(line);
                }
            }

            AddLine(Item.ReplaceTarget switch
            {
                UnrealSyncCheckReplaceTarget.Engine => "点击更换引擎文件夹。",
                UnrealSyncCheckReplaceTarget.Project => "点击更换 .uproject。",
                _ => $"点击复制正确名称：{Item.CorrectName}",
            });
            if (!Item.IsCompliant)
            {
                AddLine(Item.StatusText);
            }

            AddLine(Item.ExpectedSummaryText);
            AddLine(Item.DetailText);

            return string.Join(Environment.NewLine, lines);
        }
    }
}

/// <summary>
/// 虚幻同步台的界面状态。
///
/// 这里只放**显示状态**：选中的东西、检测结果、变更清单、状态条与进度。
/// 真正干活的留在 <c>Services/UnrealSync</c> 与窗口分部类里 ——
/// 这个类不该知道怎么起进程、怎么调 git。
/// </summary>
internal sealed class UnrealSyncViewModel : ObservableObject
{
    private bool _runFullSyncRequested;
    private bool _expandAllChecks;
    private bool _isChecking;
    private IReadOnlyList<UnrealSyncCheckRow> _visibleCheckRows = [];
    private string _checkSummaryText = "共 0 项 / 合规 0 项";
    private string _checkFailureText = string.Empty;
    private bool _canSync;

    public bool RunFullSyncRequested
    {
        get => _runFullSyncRequested;
        set => SetProperty(ref _runFullSyncRequested, value);
    }

    // ── 检测层 ────────────────────────────────────────────────────────

    /// <summary>全部检测项（合规的也在里面 —— 「展开全部」关着时靠过滤把合规项藏起来，不是不收集）。</summary>
    public ObservableCollection<UnrealSyncCheckRow> CheckRows { get; } = [];

    /// <summary>按「展开全部」过滤之后实际显示的条目：关着就只列没过的。</summary>
    public IReadOnlyList<UnrealSyncCheckRow> VisibleCheckRows
    {
        get => _visibleCheckRows;
        private set
        {
            if (SetProperty(ref _visibleCheckRows, value))
            {
                OnPropertyChanged(nameof(CheckListVisibility));
                OnPropertyChanged(nameof(CheckEmptyVisibility));
            }
        }
    }

    /// <summary>
    /// 同步台是否正忙（差异检测或完整同步）。忙的时候配置层的「重新检测」要置灰。
    /// 以前这个属性没人设为 true，配置层的按钮其实永远不会被禁用。
    /// </summary>
    public bool IsChecking
    {
        get => _isChecking;
        set
        {
            if (SetProperty(ref _isChecking, value))
            {
                OnPropertyChanged(nameof(CheckButtonEnabled));
            }
        }
    }

    public bool CheckButtonEnabled => !IsChecking;

    /// <summary>「展开全部」。默认关 —— 通过项收起来、只列没过的；改好一个就少一条。</summary>
    public bool ExpandAllChecks
    {
        get => _expandAllChecks;
        set
        {
            if (SetProperty(ref _expandAllChecks, value))
            {
                RefreshVisibleCheckRows();
            }
        }
    }

    /// <summary>第二行的项数汇总：共 x 项 / 合规 y 项；检测本身失败时换成失败原因。</summary>
    public string CheckSummaryText
    {
        get => _checkSummaryText;
        private set => SetProperty(ref _checkSummaryText, value);
    }

    /// <summary>
    /// 能不能同步。只有 **Error 级**的不合规项会把它压成 false；
    /// Warning 不拦路。
    /// </summary>
    public bool CanSync
    {
        get => _canSync;
        private set => SetProperty(ref _canSync, value);
    }

    public Visibility CheckListVisibility =>
        VisibleCheckRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility CheckEmptyVisibility =>
        VisibleCheckRows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// 没有可见行时显示的那句话。
    ///
    /// 【为什么按情况分开说】以前不管哪种空都写「没有需要处理的项」——
    /// 检测本身失败时也这么写，等于在失败提示底下补一句“其实没什么问题”。
    /// </summary>
    public string CheckEmptyText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_checkFailureText))
            {
                return "检测没有跑起来，原因见上方汇总。";
            }

            if (CheckRows.Count == 0)
            {
                return "还没有检测结果。";
            }

            return "所有检查项都已合规。";
        }
    }

    /// <summary>
    /// 把一次检测的结果铺到界面上。
    /// </summary>
    public void ApplyCheckResult(UnrealSyncPreflightResult result)
    {
        CheckRows.Clear();
        foreach (var item in result.Items)
        {
            CheckRows.Add(new UnrealSyncCheckRow(item, ResolveStatusBrush(item)));
        }

        _checkFailureText = string.Empty;
        CanSync = result.CanSync;
        RefreshVisibleCheckRows();
    }

    /// <summary>还没检测（或检测被清掉）时把界面退回"未检测"态。</summary>
    public void ClearCheckResult(string summary)
    {
        CheckRows.Clear();
        _checkFailureText = summary;
        CanSync = false;
        RefreshVisibleCheckRows();
    }

    private void RefreshVisibleCheckRows()
    {
        VisibleCheckRows = CheckRows
            .Where(row => ExpandAllChecks || !row.IsCompliant)
            .ToArray();

        var passed = CheckRows.Count(row => row.IsCompliant);
        CheckSummaryText = string.IsNullOrWhiteSpace(_checkFailureText)
            ? $"共 {CheckRows.Count} 项 / 合规 {passed} 项"
            : _checkFailureText;
        // 行数变了，空态那句话的取法也跟着变（失败 / 没结果 / 全合规）。
        OnPropertyChanged(nameof(CheckEmptyText));
    }

    /// <summary>
    /// 状态那一列的颜色。用 WinUI 的语义色，深浅两套主题都自动有合适取值 ——
    /// 和业务日志那几个画刷同理（见 App.xaml 的 ThemeDictionaries）。
    ///
    /// 注：零境那边这一行是**固定绿色**（`TipsTextStyle`），不分合规与否。
    /// 这里分了色，因为同步台这张表的失败项是要"照着去建"的，
    /// 一眼能挑出来比读文字快。这是刻意的偏离，不是漏看。
    /// </summary>
    private static Brush? ResolveStatusBrush(UnrealSyncCheckItem item)
    {
        var key = item switch
        {
            { IsCompliant: true } => "SystemFillColorSuccessBrush",
            { Severity: UnrealSyncCheckSeverity.Warning } => "SystemFillColorCautionBrush",
            _ => "SystemFillColorCriticalBrush",
        };
        return Application.Current?.Resources[key] as Brush;
    }
}
