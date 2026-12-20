using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools;

/// <summary>
/// 项目概览的「完成度 / 当前状态」：显示规则、自动估算的后台刷新，以及点开后的设置弹窗。
///
/// <para>【显示】完结型 + 自动：显示后台算出的百分比（或「暂无数据」/「计算中…」）；
/// 完结型 + 手动：显示手填值；持续更新型：显示「阶段名 · 进度%」或「持续更新中」。
/// 当前状态跟随形态和完成度：完结型 100% 显示「已完结」，其余「制作中」；
/// 持续更新型固定「持续更新中」。</para>
///
/// <para>【设置】点两个行里任意一行都打开同一个弹窗（见
/// <see cref="BuildProjectCompletionDialogContent"/>）。自动估算只读磁盘，整体丢后台；
/// 本次运行内按项目路径缓存，切项目 / 关详情后旧请求作废。</para>
/// </summary>
public sealed partial class MainWindow
{
    private readonly Dictionary<string, ProjectCompletionEvaluation> _projectCompletionCache =
        new(StringComparer.OrdinalIgnoreCase);

    private int _projectCompletionRequest;
    private string? _projectCompletionErrorPath;
    private bool _isProjectCompletionDialogOpen;

    /// <summary>进入项目概览时调用：先按缓存/已存设置填两行，再把自动估算丢后台刷新。</summary>
    private void StartProjectDetailCompletionStats(ProjectInfo project)
    {
        var request = ++_projectCompletionRequest;
        if (string.Equals(_projectCompletionErrorPath, project.Path, StringComparison.OrdinalIgnoreCase))
        {
            _projectCompletionErrorPath = null;
        }

        ApplyProjectDetailCompletionRows(project);
        var assetLibrary = ResolveProjectAssetLibrary(project);
        _ = LoadProjectCompletionStatsAsync(project, assetLibrary, request);
    }

    private async Task LoadProjectCompletionStatsAsync(ProjectInfo project, AssetLibraryInfo? assetLibrary, int request)
    {
        try
        {
            var evaluation = await Task.Run(() => _projectCompletionService.Evaluate(project, assetLibrary));
            if (request != _projectCompletionRequest || _currentProject is null ||
                !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _projectCompletionCache[project.Path] = evaluation;
            _projectCompletionErrorPath = null;
            ApplyProjectDetailCompletionRows(_currentProject);
        }
        catch (Exception error)
        {
            if (request != _projectCompletionRequest || _currentProject is null ||
                !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _projectCompletionCache.Remove(project.Path);
            _projectCompletionErrorPath = project.Path;
            ApplyProjectDetailCompletionRows(_currentProject);
            AppendLog(LogKind.Warning, "统计项目完成度失败。", error);
        }
    }

    /// <summary>关掉详情 / 切回列表时作废未完成的自动估算，旧结果回来不覆盖新界面。</summary>
    private void CancelProjectDetailCompletionStats()
    {
        _projectCompletionRequest++;
    }

    /// <summary>按项目当前设置（以及缓存里的自动估算结果）刷新概览的两行和悬停提示。</summary>
    private void ApplyProjectDetailCompletionRows(ProjectInfo project)
    {
        var completion = (project.Completion ?? new ProjectCompletionSettings()).Normalize();
        var evaluation = _projectCompletionCache.TryGetValue(project.Path, out var cached) ? cached : null;
        var failed = string.Equals(_projectCompletionErrorPath, project.Path, StringComparison.OrdinalIgnoreCase);

        var completionText = string.Empty;
        var statusText = "制作中";
        var isFinished = false;

        if (completion.IsOngoing)
        {
            completionText = BuildOngoingCompletionText(completion);
            statusText = "持续更新中";
        }
        else if (completion.IsManual)
        {
            completionText = completion.ManualPercent is int manualPercent
                ? $"{manualPercent}%（手动）"
                : "未设置";
            isFinished = completion.ManualPercent is >= 100;
        }
        else
        {
            if (evaluation is not null)
            {
                completionText = evaluation.RoundedAutoPercent is int autoPercent
                    ? $"{autoPercent}%（自动）"
                    : "暂无数据";
                isFinished = evaluation.RoundedAutoPercent is >= 100;
            }
            else
            {
                // 没缓存 = 要么还在后台算，要么上一次失败了。
                completionText = failed ? "计算失败" : "计算中…";
            }
        }

        if (isFinished)
        {
            statusText = "已完结";
        }

        ProjectDetailCompletionRow.Value = completionText;
        ProjectDetailStatusRow.Value = statusText;
        ProjectDetailStatusRow.ValueForeground = isFinished
            ? Application.Current.Resources["SystemFillColorSuccessBrush"] as Brush
            : null;

        ToolTipService.SetToolTip(
            ProjectDetailCompletionRow,
            BuildCompletionRowTooltip(completion, evaluation, failed));
        ToolTipService.SetToolTip(
            ProjectDetailStatusRow,
            completion.IsOngoing
                ? "持续更新型固定显示。点击设置完成度。"
                : "由完成度自动得出：100% 已完结，其余制作中。点击设置完成度。");
    }

    private static string BuildOngoingCompletionText(ProjectCompletionSettings completion)
    {
        var stageName = completion.StageName;
        if (!string.IsNullOrWhiteSpace(stageName) && completion.StagePercent is int stagePercent)
        {
            return $"{stageName} · {stagePercent}%";
        }

        if (!string.IsNullOrWhiteSpace(stageName))
        {
            return stageName;
        }

        return completion.StagePercent is int onlyPercent ? $"{onlyPercent}%" : "持续更新中";
    }

    private static string BuildCompletionRowTooltip(
        ProjectCompletionSettings completion,
        ProjectCompletionEvaluation? evaluation,
        bool failed)
    {
        if (completion.IsOngoing)
        {
            var text = BuildOngoingCompletionText(completion);
            return text == "持续更新中"
                ? "持续更新型，还没有填当前阶段。点击设置。"
                : $"持续更新型 · 当前阶段：{text}。点击修改。";
        }

        if (completion.IsManual)
        {
            return completion.ManualPercent is int manualPercent
                ? $"手动完成度 {manualPercent}%。点击修改。"
                : "手动完成度尚未设置。点击设置。";
        }

        if (failed)
        {
            return "自动估算失败，详情见日志。点击打开设置。";
        }

        if (evaluation is null)
        {
            return "自动估算中… 点击打开设置。";
        }

        var parts = evaluation.Components.Select(component =>
            $"{component.Label} {(component.HasData ? FormatPercent(component.Percent!.Value) : "无数据")}");
        return $"自动估算（按已有内容）：{string.Join(" · ", parts)}。点击设置。";
    }

    private static string FormatPercent(double value)
    {
        return $"{value.ToString("0.#", CultureInfo.InvariantCulture)}%";
    }

    private async void ProjectDetailCompletionRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectCompletionDialogAsync();
    }

    private async void ProjectDetailStatusRow_Click(object sender, RoutedEventArgs e)
    {
        await ShowProjectCompletionDialogAsync();
    }

    /// <summary>打开弹窗时如果还没算过自动值，现场等一次后台结果再开（通常已有缓存）。</summary>
    private async Task<ProjectCompletionEvaluation?> EnsureProjectCompletionEvaluationAsync(ProjectInfo project)
    {
        if (_projectCompletionCache.TryGetValue(project.Path, out var cached))
        {
            return cached;
        }

        try
        {
            var assetLibrary = ResolveProjectAssetLibrary(project);
            var evaluation = await Task.Run(() => _projectCompletionService.Evaluate(project, assetLibrary));
            _projectCompletionCache[project.Path] = evaluation;
            if (string.Equals(_projectCompletionErrorPath, project.Path, StringComparison.OrdinalIgnoreCase))
            {
                _projectCompletionErrorPath = null;
            }

            if (_currentProject is not null &&
                string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
            {
                ApplyProjectDetailCompletionRows(_currentProject);
            }

            return evaluation;
        }
        catch (Exception error)
        {
            _projectCompletionErrorPath = project.Path;
            AppendLog(LogKind.Warning, "统计项目完成度失败。", error);
            return null;
        }
    }

    private async Task ShowProjectCompletionDialogAsync()
    {
        if (_currentProject is null || _isProjectCompletionDialogOpen)
        {
            return;
        }

        PlaySelectionSound();
        var project = _currentProject;
        var completion = (project.Completion ?? new ProjectCompletionSettings()).Normalize();
        _isProjectCompletionDialogOpen = true;
        try
        {
            var evaluation = await EnsureProjectCompletionEvaluationAsync(project);
            if (_currentProject is null ||
                !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var parts = BuildProjectCompletionDialogContent(completion, evaluation);
            var confirmed = await ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                "项目完成度",
                parts.Content,
                "保存",
                "取消",
                contentMaxHeight: 640);
            if (!confirmed || _currentProject is null ||
                !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var updatedCompletion = new ProjectCompletionSettings
            {
                Kind = parts.OngoingRadio.IsChecked == true
                    ? ProjectCompletionKinds.Ongoing
                    : ProjectCompletionKinds.Finite,
                Source = parts.AutoRadio.IsChecked == true
                    ? ProjectCompletionSources.Auto
                    : ProjectCompletionSources.Manual,
                ManualPercent = ReadNumberBoxPercent(parts.ManualBox),
                StageName = string.IsNullOrWhiteSpace(parts.StageNameBox.Text)
                    ? null
                    : parts.StageNameBox.Text.Trim(),
                StagePercent = ReadNumberBoxPercent(parts.StagePercentBox),
                Note = string.IsNullOrWhiteSpace(parts.NoteBox.Text)
                    ? null
                    : parts.NoteBox.Text.Trim()
            };

            try
            {
                var saved = _projectWorkspaceService.UpdateProjectCompletion(_currentProject, updatedCompletion);
                _currentProject = saved;
                ProjectDetailLastEditedRow.Value = saved.LastEditedAt.ToString("yyyy-MM-dd HH:mm");
                ApplyProjectDetailCompletionRows(saved);
                var summary = $"{ProjectDetailCompletionRow.Value} · {ProjectDetailStatusRow.Value}";
                RequestDelayedRefresh();
                if (!saved.Completion.IsOngoing &&
                    !saved.Completion.IsManual &&
                    !_projectCompletionCache.ContainsKey(saved.Path))
                {
                    // 之前自动估算失败、现在改成自动：没有缓存就重新发起一次。
                    StartProjectDetailCompletionStats(saved);
                }

                ShowFloatingTip(InfoBarSeverity.Success, "项目完成度已更新", summary);
                AppendLog(LogKind.User, $"更新项目完成度：{saved.Name}（{summary}）");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "保存项目完成度失败",
                    "详情已写入 Log。",
                    error,
                    "保存项目完成度失败");
            }
        }
        finally
        {
            _isProjectCompletionDialogOpen = false;
        }
    }

    private static ProjectCompletionDialogParts BuildProjectCompletionDialogContent(
        ProjectCompletionSettings completion,
        ProjectCompletionEvaluation? evaluation)
    {
        var finiteRadio = new RadioButton
        {
            Content = "完结型",
            GroupName = "ProjectCompletionKind",
            IsChecked = !completion.IsOngoing
        };
        var ongoingRadio = new RadioButton
        {
            Content = "持续更新型",
            GroupName = "ProjectCompletionKind",
            IsChecked = completion.IsOngoing
        };
        var kindRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        kindRow.Children.Add(finiteRadio);
        kindRow.Children.Add(ongoingRadio);
        var kindHint = CreateSecondaryText(
            "完结型：有一个终点，做到 100% 即完结。\n持续更新型：长期更新，完成度只记录当前阶段 / 版本的进度。");

        var autoRadio = new RadioButton
        {
            Content = "自动估算",
            GroupName = "ProjectCompletionSource",
            IsChecked = !completion.IsManual
        };
        var manualRadio = new RadioButton
        {
            Content = "手动填写",
            GroupName = "ProjectCompletionSource",
            IsChecked = completion.IsManual
        };
        var sourceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        sourceRow.Children.Add(autoRadio);
        sourceRow.Children.Add(manualRadio);

        var manualBox = new NumberBox
        {
            Minimum = 0,
            Maximum = 100,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            Value = ToNumberBoxValue(completion.ManualPercent),
            Width = 120,
            PlaceholderText = "0–100"
        };
        var manualPanel = new StackPanel { Spacing = 8 };
        manualPanel.Children.Add(ToolboxDialog.BuildRow(
            "完成度（%）",
            manualBox,
            "0–100，直接显示在项目概览上。"));

        var autoPanel = BuildAutoEstimatePanel(evaluation, referenceOnly: false);
        var finiteSection = ToolboxDialog.BuildSection("完成度来源", sourceRow, autoPanel, manualPanel);

        var stageNameBox = new TextBox
        {
            Text = completion.StageName ?? string.Empty,
            PlaceholderText = "例如：EP2 / 第一章 / v0.4",
            Width = 240
        };
        var stagePercentBox = new NumberBox
        {
            Minimum = 0,
            Maximum = 100,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            Value = ToNumberBoxValue(completion.StagePercent),
            Width = 120,
            PlaceholderText = "可留空"
        };
        var ongoingSection = ToolboxDialog.BuildSection(
            "当前阶段（持续更新型）",
            ToolboxDialog.BuildRow("阶段名 / 版本", stageNameBox, "留空时完成度行显示「持续更新中」。"),
            ToolboxDialog.BuildRow("阶段进度（%）", stagePercentBox, "可留空。填了会显示在完成度行上。"),
            BuildAutoEstimatePanel(evaluation, referenceOnly: true));

        var noteBox = new TextBox
        {
            Text = completion.Note ?? string.Empty,
            PlaceholderText = "可选",
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            MinHeight = 56,
            Width = 260
        };
        var noteSection = ToolboxDialog.BuildSection(
            "备注",
            ToolboxDialog.BuildRow("备注（可选）", noteBox, "只存在项目里，方便自己记一下完成度怎么定的。"));

        var content = ToolboxDialog.BuildSectionedForm(
            ToolboxDialog.BuildSection("项目形态", kindRow, kindHint),
            finiteSection,
            ongoingSection,
            noteSection,
            CreateSecondaryText("保存后项目概览会立即刷新；当前状态随项目形态与完成度自动得出。"));

        void UpdateState()
        {
            var isOngoing = ongoingRadio.IsChecked == true;
            var isAuto = autoRadio.IsChecked == true;
            finiteSection.Visibility = isOngoing ? Visibility.Collapsed : Visibility.Visible;
            ongoingSection.Visibility = isOngoing ? Visibility.Visible : Visibility.Collapsed;
            autoPanel.Visibility = isAuto ? Visibility.Visible : Visibility.Collapsed;
            manualPanel.Visibility = isAuto ? Visibility.Collapsed : Visibility.Visible;
        }

        finiteRadio.Checked += (_, _) => UpdateState();
        ongoingRadio.Checked += (_, _) => UpdateState();
        autoRadio.Checked += (_, _) => UpdateState();
        manualRadio.Checked += (_, _) => UpdateState();
        UpdateState();

        return new ProjectCompletionDialogParts(
            content,
            ongoingRadio,
            autoRadio,
            manualRadio,
            manualBox,
            stageNameBox,
            stagePercentBox,
            noteBox);
    }

    private static UIElement BuildAutoEstimatePanel(ProjectCompletionEvaluation? evaluation, bool referenceOnly)
    {
        var panel = new StackPanel { Spacing = 8 };
        var heading = referenceOnly ? "自动估算（仅参考）" : "自动估算";
        string totalText;
        if (evaluation is null)
        {
            totalText = $"{heading}：暂不可用";
        }
        else if (evaluation.RoundedAutoPercent is int rounded)
        {
            totalText = $"{heading}：{rounded}%";
        }
        else
        {
            totalText = $"{heading}：暂无数据";
        }

        panel.Children.Add(new TextBlock
        {
            Text = totalText,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });

        if (evaluation is not null)
        {
            foreach (var component in evaluation.Components)
            {
                panel.Children.Add(BuildCompletionComponentRow(component));
            }
        }

        panel.Children.Add(CreateSecondaryText(
            "没有数据的分项不计入，权重按其余分项重新归一。自动值只看已有内容（剧情正文 / 素材引用 / 配音 / 本地化），不代表整体规划进度。"));
        return panel;
    }

    private static UIElement BuildCompletionComponentRow(ProjectCompletionComponent component)
    {
        var labelStack = new StackPanel { Spacing = 2 };
        labelStack.Children.Add(new TextBlock
        {
            Text = $"{component.Label}（权重 {component.Weight}%）",
            TextWrapping = TextWrapping.Wrap
        });
        labelStack.Children.Add(CreateSecondaryText(component.Detail));

        var percentText = new TextBlock
        {
            Text = component.HasData ? FormatPercent(component.Percent!.Value) : "—",
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 52,
            TextAlignment = TextAlignment.Right
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(labelStack);
        Grid.SetColumn(percentText, 1);
        grid.Children.Add(percentText);
        return grid;
    }

    private static TextBlock CreateSecondaryText(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
        };
    }

    private static double ToNumberBoxValue(int? percent)
    {
        return percent.HasValue ? percent.Value : double.NaN;
    }

    private static int? ReadNumberBoxPercent(NumberBox box)
    {
        if (double.IsNaN(box.Value))
        {
            return null;
        }

        return Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero), 0, 100);
    }

    private sealed record ProjectCompletionDialogParts(
        UIElement Content,
        RadioButton OngoingRadio,
        RadioButton AutoRadio,
        RadioButton ManualRadio,
        NumberBox ManualBox,
        TextBox StageNameBox,
        NumberBox StagePercentBox,
        TextBox NoteBox);
}
