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
/// <para>【显示】完结型：自动显示百分比，手动显示手填值。持续更新型：阶段选中的章节
/// 显示「章节代号 · 百分比」，自动按该章的目标算，手动取该章的手动值；
/// 当前状态是人工四选一（规划 / 制作 / 完善 / 封包）。</para>
///
/// <para>【设置】弹窗分「剧情目标 / 素材目标」两组数字，按当前选中的章节或项目保存；
/// 弹窗里改数字、切章节时自动明细会实时重算（后台执行）。自动估算只读磁盘。</para>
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

    private ChapterInfo? FindStageChapter(ProjectInfo project, string? chapterCode)
    {
        if (string.IsNullOrWhiteSpace(chapterCode))
        {
            return null;
        }

        return _projectWorkspaceService.GetChapters(project)
            .FirstOrDefault(chapter =>
                string.Equals(chapter.Code, chapterCode, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>按项目当前设置（以及缓存里的自动估算结果）刷新概览的两行和悬停提示。</summary>
    private void ApplyProjectDetailCompletionRows(ProjectInfo project)
    {
        var completion = (project.Completion ?? new ProjectCompletionSettings()).Normalize();
        var evaluation = _projectCompletionCache.TryGetValue(project.Path, out var cached) ? cached : null;
        var failed = string.Equals(_projectCompletionErrorPath, project.Path, StringComparison.OrdinalIgnoreCase);
        var completionText = string.Empty;
        int? effectiveManualPercent = null;
        ChapterInfo? stageChapter = null;

        if (completion.IsOngoing)
        {
            stageChapter = FindStageChapter(project, completion.StageChapterCode);
            if (stageChapter is null)
            {
                completionText = "未选择阶段";
            }
            else
            {
                effectiveManualPercent = completion.StageManualPercents.TryGetValue(stageChapter.Code, out var stageManual)
                    ? stageManual
                    : null;
                if (completion.IsManual)
                {
                    completionText = effectiveManualPercent is int manualPercent
                        ? $"{stageChapter.Code} · {manualPercent}%（手动）"
                        : $"{stageChapter.Code} · 未设置";
                }
                else if (evaluation is not null)
                {
                    completionText = evaluation.RoundedAutoPercent is int autoPercent
                        ? $"{stageChapter.Code} · {autoPercent}%（自动）"
                        : $"{stageChapter.Code} · 暂无数据";
                }
                else
                {
                    completionText = $"{stageChapter.Code} · {(failed ? "计算失败" : "计算中…")}";
                }
            }
        }
        else if (completion.IsManual)
        {
            effectiveManualPercent = completion.ManualPercent;
            completionText = effectiveManualPercent is int manualPercent
                ? $"{manualPercent}%（手动）"
                : "未设置";
        }
        else if (evaluation is not null)
        {
            completionText = evaluation.RoundedAutoPercent is int autoPercent
                ? $"{autoPercent}%（自动）"
                : "暂无数据";
        }
        else
        {
            // 没缓存 = 要么还在后台算，要么上一次失败了。
            completionText = failed ? "计算失败" : "计算中…";
        }

        ProjectDetailCompletionRow.Value = completionText;
        ProjectDetailStatusRow.Value = ProjectCurrentStates.DisplayName(completion.CurrentState);

        ToolTipService.SetToolTip(
            ProjectDetailCompletionRow,
            BuildCompletionRowTooltip(completion, evaluation, failed, effectiveManualPercent, stageChapter));
        ToolTipService.SetToolTip(
            ProjectDetailStatusRow,
            "项目当前状态（规划 / 制作 / 完善 / 封包）。点击修改。");
    }

    private static string BuildCompletionRowTooltip(
        ProjectCompletionSettings completion,
        ProjectCompletionEvaluation? evaluation,
        bool failed,
        int? manualPercent,
        ChapterInfo? stageChapter)
    {
        if (completion.IsManual)
        {
            return manualPercent is int manual
                ? $"手动完成度 {manual}%。点击修改。"
                : "手动完成度尚未设置。点击设置。";
        }

        if (completion.IsOngoing && stageChapter is null)
        {
            return "还没有选择阶段。点击设置。";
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
        var prefix = completion.IsOngoing && stageChapter is not null ? $"{stageChapter.Name}：" : string.Empty;
        return $"{prefix}自动估算：{string.Join(" · ", parts)}。点击设置。";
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

            var chapters = _projectWorkspaceService.GetChapters(project)
                .OrderBy(chapter => chapter.Code, NaturalSortComparer.Instance)
                .ToList();
            var assetLibrary = ResolveProjectAssetLibrary(project);
            var state = BuildProjectCompletionDialogState(completion, evaluation, chapters);
            ApplyProjectCompletionDialogVisibility(state);

            var previewRequest = 0;
            async Task RefreshPreviewAsync()
            {
                if (state.SourceSwitch.IsOn)
                {
                    return;
                }

                var request = ++previewRequest;
                var previewSettings = state.CollectSettings(completion);
                state.AutoHost.Children.Clear();
                state.AutoHost.Children.Add(CreateSecondaryText("计算中…"));
                ProjectCompletionEvaluation? preview = null;
                try
                {
                    preview = await Task.Run(() =>
                        _projectCompletionService.Evaluate(project, assetLibrary, previewSettings));
                }
                catch (Exception error)
                {
                    AppendLog(LogKind.Warning, "统计项目完成度失败。", error);
                }

                if (request != previewRequest)
                {
                    return;
                }

                state.AutoHost.Children.Clear();
                state.AutoHost.Children.Add(BuildAutoEstimatePanel(preview));
            }

            state.KindSwitch.Toggled += (_, _) =>
            {
                if (state.IsSyncing)
                {
                    return;
                }

                state.SaveBoxesToState();
                state.EnsureStageSelection();
                state.LoadBoxesForCurrentControls();
                ApplyProjectCompletionDialogVisibility(state);
                _ = RefreshPreviewAsync();
            };
            state.StageBox.SelectionChanged += (_, _) =>
            {
                if (state.IsSyncing)
                {
                    return;
                }

                state.SaveBoxesToState();
                state.LoadBoxesForCurrentControls();
                _ = RefreshPreviewAsync();
            };
            state.SourceSwitch.Toggled += (_, _) =>
            {
                if (state.IsSyncing)
                {
                    return;
                }

                ApplyProjectCompletionDialogVisibility(state);
                if (!state.SourceSwitch.IsOn)
                {
                    _ = RefreshPreviewAsync();
                }
            };
            foreach (var box in state.TargetBoxes)
            {
                box.ValueChanged += (_, _) =>
                {
                    if (state.IsSyncing || state.SourceSwitch.IsOn)
                    {
                        return;
                    }

                    _ = RefreshPreviewAsync();
                };
            }

            if (!state.SourceSwitch.IsOn)
            {
                // 初始页面的估算可能对应旧设置（比如原来没选阶段）；按弹窗当前控件先对一遍。
                _ = RefreshPreviewAsync();
            }

            var confirmed = await ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                "项目完成度",
                state.Content,
                "保存",
                "取消",
                contentMaxHeight: 700);
            if (!confirmed || _currentProject is null ||
                !string.Equals(_currentProject.Path, project.Path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var updatedCompletion = state.CollectSettings(completion);
            try
            {
                var saved = _projectWorkspaceService.UpdateProjectCompletion(_currentProject, updatedCompletion);
                _projectCompletionRequest++;
                _currentProject = saved;
                ProjectDetailLastEditedRow.Value = saved.LastEditedAt.ToString("yyyy-MM-dd HH:mm");
                _projectCompletionCache.Remove(saved.Path);
                try
                {
                    var fresh = await Task.Run(() => _projectCompletionService.Evaluate(saved, assetLibrary));
                    _projectCompletionCache[saved.Path] = fresh;
                    _projectCompletionErrorPath = null;
                }
                catch (Exception error)
                {
                    _projectCompletionErrorPath = saved.Path;
                    AppendLog(LogKind.Warning, "统计项目完成度失败。", error);
                }

                ApplyProjectDetailCompletionRows(saved);
                LoadProjects();
                RequestDelayedRefresh();
                var summary = $"{ProjectDetailCompletionRow.Value} · {ProjectDetailStatusRow.Value}";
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

    private static ProjectCompletionDialogState BuildProjectCompletionDialogState(
        ProjectCompletionSettings completion,
        ProjectCompletionEvaluation? evaluation,
        IReadOnlyList<ChapterInfo> chapters)
    {
        var kindSwitch = new ToggleSwitch
        {
            OffContent = "完结型",
            OnContent = "持续更新型",
            IsOn = completion.IsOngoing
        };
        var sourceSwitch = new ToggleSwitch
        {
            OffContent = "自动估算",
            OnContent = "手动填写",
            IsOn = completion.IsManual
        };

        var stateBox = new ComboBox
        {
            MinWidth = 140,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var currentState = ProjectCurrentStates.Normalize(completion.CurrentState);
        foreach (var state in new[]
                 {
                     ProjectCurrentStates.Planning,
                     ProjectCurrentStates.Production,
                     ProjectCurrentStates.Polish,
                     ProjectCurrentStates.Packaging
                 })
        {
            var item = new ComboBoxItem
            {
                Content = ProjectCurrentStates.DisplayName(state),
                Tag = state
            };
            stateBox.Items.Add(item);
            if (string.Equals(state, currentState, StringComparison.Ordinal))
            {
                stateBox.SelectedItem = item;
            }
        }

        var stageBox = new ComboBox
        {
            PlaceholderText = "选择章节",
            MinWidth = 280
        };
        ComboBoxItem? selectedStageItem = null;
        foreach (var chapter in chapters)
        {
            var item = new ComboBoxItem
            {
                Content = chapter.Name,
                Tag = chapter.Code
            };
            ToolTipService.SetToolTip(item, chapter.Code);
            stageBox.Items.Add(item);
            if (!string.IsNullOrWhiteSpace(completion.StageChapterCode) &&
                string.Equals(chapter.Code, completion.StageChapterCode, StringComparison.OrdinalIgnoreCase))
            {
                selectedStageItem = item;
            }
        }

        stageBox.SelectedItem = selectedStageItem;
        if (completion.IsOngoing && stageBox.SelectedItem is null && chapters.Count > 0)
        {
            stageBox.SelectedIndex = 0;
        }

        var stageRow = ToolboxDialog.BuildRow("当前阶段", stageBox);
        var optionsPanel = new StackPanel { Spacing = 2 };
        optionsPanel.Children.Add(ToolboxDialog.BuildRow("项目形态", kindSwitch));
        optionsPanel.Children.Add(stageRow);
        optionsPanel.Children.Add(ToolboxDialog.BuildRow("当前状态", stateBox));
        optionsPanel.Children.Add(ToolboxDialog.BuildRow("完成度来源", sourceSwitch));

        var wordBox = CreateCompletionTargetBox(null);
        var voiceBox = CreateCompletionTargetBox(null, percent: true);
        var localizationBox = CreateCompletionTargetBox(null);
        var backgroundBox = CreateCompletionTargetBox(null);
        var characterBox = CreateCompletionTargetBox(null);
        var musicBox = CreateCompletionTargetBox(null);
        var soundEffectBox = CreateCompletionTargetBox(null);

        var storyGrid = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        storyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        storyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        storyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        storyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddGridChild(storyGrid, BuildCompletionTargetField(
            "预估字数",
            wordBox,
            "正文实际字数按此目标算达成率（不计空白）。留空或 0 = 无。"), 0, 0);
        AddGridChild(storyGrid, BuildCompletionTargetField(
            "配音目标（%）",
            voiceBox,
            "预计需要配音的正文行占全部正文行的百分比。留空或 0 = 无配音目标。"), 0, 1);
        AddGridChild(storyGrid, BuildCompletionTargetField(
            "本地化目标（条）",
            localizationBox,
            "目标译文条数（一行 × 一个语种算一条）。留空或 0 = 无。"), 1, 0);

        var assetGrid = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        assetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        assetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        assetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        assetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddGridChild(assetGrid, BuildCompletionTargetField(
            "背景图",
            backgroundBox,
            "目标背景图数量。留空或 0 = 无。"), 0, 0);
        AddGridChild(assetGrid, BuildCompletionTargetField(
            "角色",
            characterBox,
            "目标角色数量（别名不重复计）。留空或 0 = 无。"), 0, 1);
        AddGridChild(assetGrid, BuildCompletionTargetField(
            "音乐",
            musicBox,
            "目标音乐数量（BGM）。留空或 0 = 无。"), 1, 0);
        AddGridChild(assetGrid, BuildCompletionTargetField(
            "音效",
            soundEffectBox,
            "目标音效数量（环境音 + 特殊音效合计）。留空或 0 = 无。"), 1, 1);

        var manualBox = CreateCompletionTargetBox(null, percent: true);
        var manualPanel = ToolboxDialog.BuildRow("完成度（%）", manualBox);

        var autoHost = new StackPanel();
        autoHost.Children.Add(BuildAutoEstimatePanel(evaluation));

        var targetPanel = new StackPanel { Spacing = 14 };
        targetPanel.Children.Add(ToolboxDialog.BuildSection("剧情目标", storyGrid));
        targetPanel.Children.Add(ToolboxDialog.BuildSection("素材目标", assetGrid));

        var content = ToolboxDialog.BuildForm(
            optionsPanel,
            targetPanel,
            autoHost,
            manualPanel);

        var dialogState = new ProjectCompletionDialogState
        {
            Content = content,
            KindSwitch = kindSwitch,
            StateBox = stateBox,
            SourceSwitch = sourceSwitch,
            StageBox = stageBox,
            StageRow = stageRow,
            WordBox = wordBox,
            VoiceBox = voiceBox,
            LocalizationBox = localizationBox,
            BackgroundBox = backgroundBox,
            CharacterBox = characterBox,
            MusicBox = musicBox,
            SoundEffectBox = soundEffectBox,
            ManualBox = manualBox,
            ManualPanel = manualPanel,
            AutoHost = autoHost,
            TargetPanel = targetPanel,
            Chapters = chapters,
            StageTargets = new Dictionary<string, ProjectCompletionTargets>(
                completion.StageTargets,
                StringComparer.OrdinalIgnoreCase),
            StageManualPercents = new Dictionary<string, int>(
                completion.StageManualPercents,
                StringComparer.OrdinalIgnoreCase),
            ProjectTargets = completion.Targets,
            ProjectManualPercent = completion.ManualPercent
        };
        dialogState.LoadBoxesForCurrentControls();
        return dialogState;
    }

    private static void ApplyProjectCompletionDialogVisibility(ProjectCompletionDialogState state)
    {
        state.StageRow.Visibility = state.KindSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
        var manual = state.SourceSwitch.IsOn;
        state.TargetPanel.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        state.AutoHost.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        state.ManualPanel.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
    }

    private static NumberBox CreateCompletionTargetBox(int? value, bool percent = false)
    {
        var box = new NumberBox
        {
            Minimum = 0,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            PlaceholderText = "无",
            Value = ToNumberBoxValue(value),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (percent)
        {
            box.Maximum = 100;
        }

        return box;
    }

    private static FrameworkElement BuildCompletionTargetField(string label, NumberBox box, string? toolTip)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = GetThemeBrush("TextFillColorSecondaryBrush")
        });
        if (!string.IsNullOrWhiteSpace(toolTip))
        {
            ToolTipService.SetToolTip(box, toolTip);
        }

        panel.Children.Add(box);
        return panel;
    }

    private static void AddGridChild(Grid grid, FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static UIElement BuildAutoEstimatePanel(ProjectCompletionEvaluation? evaluation)
    {
        var panel = new StackPanel { Spacing = 8 };
        var heading = "自动估算";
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
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetThemeBrush("TextFillColorPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        if (evaluation is not null)
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var component in evaluation.Components)
            {
                list.Children.Add(BuildCompletionComponentRow(component));
            }

            panel.Children.Add(list);
        }

        return panel;
    }

    private static UIElement BuildCompletionComponentRow(ProjectCompletionComponent component)
    {
        var labelRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        labelRow.Children.Add(new TextBlock
        {
            Text = component.Label,
            Foreground = GetThemeBrush("TextFillColorPrimaryBrush")
        });
        labelRow.Children.Add(new TextBlock
        {
            Text = $"权重 {component.Weight}%",
            FontSize = 12,
            Foreground = GetThemeBrush("TextFillColorTertiaryBrush"),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 2)
        });

        var labelStack = new StackPanel { Spacing = 2 };
        labelStack.Children.Add(labelRow);
        labelStack.Children.Add(CreateSecondaryText(component.Detail));

        var percentText = new TextBlock
        {
            Text = component.HasData ? FormatPercent(component.Percent!.Value) : "—",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetThemeBrush("TextFillColorPrimaryBrush"),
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
            Foreground = GetThemeBrush("TextFillColorSecondaryBrush")
        };
    }

    private static Brush? GetThemeBrush(string key)
    {
        return Application.Current.Resources[key] as Brush;
    }

    private static double ToNumberBoxValue(int? value)
    {
        return value.HasValue ? value.Value : double.NaN;
    }

    private static int? ReadNumberBoxPercent(NumberBox box)
    {
        if (double.IsNaN(box.Value))
        {
            return null;
        }

        return Math.Clamp((int)Math.Round(box.Value, MidpointRounding.AwayFromZero), 0, 100);
    }

    private static int? ReadNumberBoxCount(NumberBox box)
    {
        if (double.IsNaN(box.Value))
        {
            return null;
        }

        var rounded = Math.Round(box.Value, MidpointRounding.AwayFromZero);
        if (rounded <= 0)
        {
            return null;
        }

        return rounded >= int.MaxValue ? int.MaxValue : (int)rounded;
    }

    private sealed class ProjectCompletionDialogState
    {
        public UIElement Content { get; init; } = null!;

        public ToggleSwitch KindSwitch { get; init; } = null!;

        public ComboBox StateBox { get; init; } = null!;

        public ToggleSwitch SourceSwitch { get; init; } = null!;

        public ComboBox StageBox { get; init; } = null!;

        public UIElement StageRow { get; init; } = null!;

        public NumberBox WordBox { get; init; } = null!;

        public NumberBox VoiceBox { get; init; } = null!;

        public NumberBox LocalizationBox { get; init; } = null!;

        public NumberBox BackgroundBox { get; init; } = null!;

        public NumberBox CharacterBox { get; init; } = null!;

        public NumberBox MusicBox { get; init; } = null!;

        public NumberBox SoundEffectBox { get; init; } = null!;

        public NumberBox ManualBox { get; init; } = null!;

        public UIElement ManualPanel { get; init; } = null!;

        public StackPanel AutoHost { get; init; } = null!;

        public UIElement TargetPanel { get; init; } = null!;

        public IReadOnlyList<ChapterInfo> Chapters { get; init; } = [];

        public Dictionary<string, ProjectCompletionTargets> StageTargets { get; init; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, int> StageManualPercents { get; init; } =
            new(StringComparer.OrdinalIgnoreCase);

        public ProjectCompletionTargets ProjectTargets { get; set; } = new();

        public int? ProjectManualPercent { get; set; }

        public bool ScopeOngoing { get; set; }

        public string? ScopeStageCode { get; set; }

        public bool IsSyncing { get; set; }

        public IReadOnlyList<NumberBox> TargetBoxes =>
        [
            WordBox,
            VoiceBox,
            LocalizationBox,
            BackgroundBox,
            CharacterBox,
            MusicBox,
            SoundEffectBox
        ];

        public void EnsureStageSelection()
        {
            if (KindSwitch.IsOn && StageBox.SelectedItem is null && Chapters.Count > 0)
            {
                var wasSyncing = IsSyncing;
                IsSyncing = true;
                try
                {
                    StageBox.SelectedIndex = 0;
                }
                finally
                {
                    IsSyncing = wasSyncing;
                }
            }
        }

        /// <summary>把当前输入框的值写回它所属的那一组（项目目标，或当前选中章节的目标）。</summary>
        public void SaveBoxesToState()
        {
            var targets = ReadTargetsFromBoxes();
            var manual = MainWindow.ReadNumberBoxPercent(ManualBox);
            if (ScopeOngoing)
            {
                if (string.IsNullOrWhiteSpace(ScopeStageCode))
                {
                    return;
                }

                if (targets.HasAnyTarget)
                {
                    StageTargets[ScopeStageCode] = targets;
                }
                else
                {
                    StageTargets.Remove(ScopeStageCode);
                }

                if (manual.HasValue)
                {
                    StageManualPercents[ScopeStageCode] = manual.Value;
                }
                else
                {
                    StageManualPercents.Remove(ScopeStageCode);
                }

                return;
            }

            ProjectTargets = targets;
            ProjectManualPercent = manual;
        }

        /// <summary>按当前开关与阶段选择，把对应的一组值放进输入框（切换作用域时调用）。</summary>
        public void LoadBoxesForCurrentControls()
        {
            var ongoing = KindSwitch.IsOn;
            var stageCode = ongoing ? (StageBox.SelectedItem as ComboBoxItem)?.Tag as string : null;
            var targets = ongoing
                ? (stageCode is not null && StageTargets.TryGetValue(stageCode, out var stageTargets)
                    ? stageTargets
                    : new ProjectCompletionTargets())
                : ProjectTargets;
            var manual = ongoing
                ? (stageCode is not null && StageManualPercents.TryGetValue(stageCode, out var stageManual)
                    ? stageManual
                    : (int?)null)
                : ProjectManualPercent;

            ScopeOngoing = ongoing;
            ScopeStageCode = stageCode;
            var wasSyncing = IsSyncing;
            IsSyncing = true;
            try
            {
                WriteTargetsToBoxes(targets);
                ManualBox.Value = MainWindow.ToNumberBoxValue(manual);
            }
            finally
            {
                IsSyncing = wasSyncing;
            }
        }

        public ProjectCompletionSettings CollectSettings(ProjectCompletionSettings original)
        {
            SaveBoxesToState();
            return new ProjectCompletionSettings
            {
                Kind = KindSwitch.IsOn ? ProjectCompletionKinds.Ongoing : ProjectCompletionKinds.Finite,
                Source = SourceSwitch.IsOn ? ProjectCompletionSources.Manual : ProjectCompletionSources.Auto,
                ManualPercent = ProjectManualPercent,
                CurrentState = (StateBox.SelectedItem as ComboBoxItem)?.Tag as string ?? original.CurrentState,
                StageChapterCode = (StageBox.SelectedItem as ComboBoxItem)?.Tag as string,
                Targets = ProjectTargets,
                StageTargets = new Dictionary<string, ProjectCompletionTargets>(
                    StageTargets,
                    StringComparer.OrdinalIgnoreCase),
                StageManualPercents = new Dictionary<string, int>(
                    StageManualPercents,
                    StringComparer.OrdinalIgnoreCase)
            }.Normalize();
        }

        private ProjectCompletionTargets ReadTargetsFromBoxes()
        {
            return new ProjectCompletionTargets
            {
                WordCount = MainWindow.ReadNumberBoxCount(WordBox),
                VoicePercent = MainWindow.ReadNumberBoxPercent(VoiceBox),
                LocalizationCount = MainWindow.ReadNumberBoxCount(LocalizationBox),
                BackgroundCount = MainWindow.ReadNumberBoxCount(BackgroundBox),
                CharacterCount = MainWindow.ReadNumberBoxCount(CharacterBox),
                MusicCount = MainWindow.ReadNumberBoxCount(MusicBox),
                SoundEffectCount = MainWindow.ReadNumberBoxCount(SoundEffectBox)
            }.Normalize();
        }

        private void WriteTargetsToBoxes(ProjectCompletionTargets targets)
        {
            WordBox.Value = MainWindow.ToNumberBoxValue(targets.WordCount);
            VoiceBox.Value = MainWindow.ToNumberBoxValue(targets.VoicePercent);
            LocalizationBox.Value = MainWindow.ToNumberBoxValue(targets.LocalizationCount);
            BackgroundBox.Value = MainWindow.ToNumberBoxValue(targets.BackgroundCount);
            CharacterBox.Value = MainWindow.ToNumberBoxValue(targets.CharacterCount);
            MusicBox.Value = MainWindow.ToNumberBoxValue(targets.MusicCount);
            SoundEffectBox.Value = MainWindow.ToNumberBoxValue(targets.SoundEffectCount);
        }
    }
}
