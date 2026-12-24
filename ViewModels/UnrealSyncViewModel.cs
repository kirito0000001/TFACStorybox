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

    /// <summary>整行按钮的右侧值：当前位置（.uproject / 目录 / 对象路径）。</summary>
    public string ValueText => Item.ExpectedPath;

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
            var action = Item.ReplaceTarget switch
            {
                UnrealSyncCheckReplaceTarget.Engine => "点击更换 Unreal 编辑器。",
                UnrealSyncCheckReplaceTarget.Project => "点击更换 .uproject。",
                _ => $"点击复制正确名称：{Item.CorrectName}",
            };

            var lines = new List<string> { action };
            if (!Item.IsCompliant)
            {
                lines.Add(Item.StatusText);
            }

            if (!string.IsNullOrWhiteSpace(Item.ExpectedSummaryText))
            {
                lines.Add(Item.ExpectedSummaryText);
            }

            if (!string.IsNullOrWhiteSpace(Item.DetailText))
            {
                lines.Add(Item.DetailText);
            }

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
    private bool _hidePassedChecks;
    private bool _isChecking;
    private IReadOnlyList<UnrealSyncCheckRow> _visibleCheckRows = [];
    private string _checkSummaryText = "尚未检测。点「开始检测」会检查引擎、工程、落点目录与目标资产。";
    private bool _canSync;
    private string _checkHeaderText = "同步前检测";

    public bool RunFullSyncRequested
    {
        get => _runFullSyncRequested;
        set => SetProperty(ref _runFullSyncRequested, value);
    }

    // ── 检测层 ────────────────────────────────────────────────────────

    /// <summary>全部检测项（合规的也在里面 —— 「只看没过的」靠过滤显示，不是靠不收集）。</summary>
    public ObservableCollection<UnrealSyncCheckRow> CheckRows { get; } = [];

    /// <summary>按「只看没过的」过滤之后实际显示的条目。</summary>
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

    /// <summary>检测是否正在跑（跑的时候按钮要置灰）。</summary>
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

    /// <summary>「只看没过的」。默认关 —— 全看一遍才知道工程是不是齐的。</summary>
    public bool HidePassedChecks
    {
        get => _hidePassedChecks;
        set
        {
            if (SetProperty(ref _hidePassedChecks, value))
            {
                RefreshVisibleCheckRows();
            }
        }
    }

    /// <summary>检测区标题，例如「同步前检测 · 合规 12 / 14」。</summary>
    public string CheckHeaderText
    {
        get => _checkHeaderText;
        private set => SetProperty(ref _checkHeaderText, value);
    }

    /// <summary>一句话汇总。</summary>
    public string CheckSummaryText
    {
        get => _checkSummaryText;
        private set => SetProperty(ref _checkSummaryText, value);
    }

    /// <summary>
    /// 能不能同步。只有 **Error 级**的不合规项会把它压成 false；
    /// Warning（例如"这个工程不在 git 仓库里"）不拦路。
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
    /// 把一次检测的结果铺到界面上。
    /// </summary>
    public void ApplyCheckResult(UnrealSyncPreflightResult result)
    {
        CheckRows.Clear();
        foreach (var item in result.Items)
        {
            CheckRows.Add(new UnrealSyncCheckRow(item, ResolveStatusBrush(item)));
        }

        CheckSummaryText = result.SummaryText;
        CanSync = result.CanSync;
        RefreshVisibleCheckRows();
    }

    /// <summary>还没检测（或检测被清掉）时把界面退回"未检测"态。</summary>
    public void ClearCheckResult(string summary)
    {
        CheckRows.Clear();
        CheckSummaryText = summary;
        CanSync = false;
        RefreshVisibleCheckRows();
    }

    private void RefreshVisibleCheckRows()
    {
        VisibleCheckRows = CheckRows
            .Where(row => !HidePassedChecks || !row.IsCompliant)
            .ToArray();

        var passed = CheckRows.Count(row => row.IsCompliant);
        CheckHeaderText = CheckRows.Count == 0
            ? "同步前检测"
            : $"同步前检测 · 合规 {passed} / {CheckRows.Count}";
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
