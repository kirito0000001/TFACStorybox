using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Playback;
using Windows.Storage.Pickers;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>右键「后期处理」的入口：单行走这里，转成批量接口。</summary>
        private async Task ShowVoicePostProcessDialogAsync(ProjectTextRow row)
        {
            var path = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                if (IsVoiceFileLocked(path))
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再做后期处理。");
                    return;
                }

                await ShowVoicePostProcessDialogAsync([path]);
                return;
            }

            ShowChapterStatus(InfoBarSeverity.Warning, "没有可处理的语音", "请先为这一行设置 wav 文件。");
        }

        /// <summary>
        /// 后期处理弹窗（支持一次处理多条）。
        /// 目前只有「影视化（轻度）」一项，结构留好以后加别的。
        /// </summary>
        private async Task ShowVoicePostProcessDialogAsync(IReadOnlyList<string> paths)
        {
            if (_currentProject is null)
            {
                return;
            }

            paths = paths.Where(path => !IsVoiceFileLocked(path)).ToList();
            if (paths.Count == 0)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可处理的语音", "选中的语音文件都已锁定；先解除文件锁。");
                return;
            }

            var cinematic = new CheckBox
            {
                Content = "影视化（轻度）",
                IsChecked = false,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var form = ToolboxDialog.BuildForm(
                new TextBlock
                {
                    Text = paths.Count == 1
                        ? Path.GetFileName(paths[0])
                        : $"已选中 {paths.Count} 条语音",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
                },
                cinematic,
                new TextBlock
                {
                    Text = "高通去隆隆 · 250Hz 减浑浊 · 3kHz 提贴脸 · 去齿音 · 3:1 压缩，"
                        + "输出按 -12 LUFS / -3 dBTP 限制。",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Application.Current.Resources["TextFillColorTertiaryBrush"] as Brush
                });

            if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "后期处理", form, "应用", "取消"))
            {
                return;
            }

            if (cinematic.IsChecked != true)
            {
                return;
            }

            await ApplyCinematicAsync(paths);
        }

        /// <summary>对一批文件套「影视化（轻度）」，逐条报进度。</summary>
        private async Task ApplyCinematicAsync(IReadOnlyList<string> paths)
        {
            paths = paths.Where(path => !IsVoiceFileLocked(path)).ToList();
            if (paths.Count == 0)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再做后期处理。");
                return;
            }

            var project = _currentProject;
            var chapter = _selectedTextToolChapter;
            var ffmpegPath = await ResolveFfmpegPathAsync();
            if (ffmpegPath is null || project is null || chapter is null)
            {
                return;
            }

            _voiceProgressWatch.Restart();
            ShowGlobalProgress("正在应用影视化", $"0 / {paths.Count}");
            var done = 0;
            var failed = 0;

            try
            {
                for (var index = 0; index < paths.Count; index++)
                {
                    var voicePath = paths[index];
                    ReportVoiceStep(
                        "正在应用影视化",
                        (double)index / Math.Max(1, paths.Count),
                        $"{index + 1} / {paths.Count} · {Path.GetFileName(voicePath)}");

                    var temp = voicePath + ".post.wav";
                    try
                    {
                        var startInfo = new ProcessStartInfo
                        {
                            FileName = ffmpegPath,
                            RedirectStandardError = true,
                            RedirectStandardOutput = true,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };

                        foreach (var argument in new[]
                        {
                            "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", voicePath,
                            "-af", CinematicLightFilter, "-ar", "48000", "-c:a", "pcm_s16le", temp
                        })
                        {
                            startInfo.ArgumentList.Add(argument);
                        }

                        using var process = Process.Start(startInfo);
                        if (process is null)
                        {
                            continue;
                        }

                        await process.StandardError.ReadToEndAsync();
                        await process.WaitForExitAsync();

                        if (process.ExitCode != 0 || !File.Exists(temp))
                        {
                            AtomicFileWriter.TryDelete(temp);
                            failed++;
                            AppendLog(LogKind.Warning, $"影视化失败：{Path.GetFileName(voicePath)}");
                            continue;
                        }

                        File.Move(temp, voicePath, overwrite: true);
                        done++;

                        // 换了内容：这文件已经去过噪，别让下次规整因为 mtime 变了又重跑 UVR。
                        new VoiceDenoiseCacheService().MarkDenoised(
                            project, chapter.Code, VoiceLanguage, voicePath);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        AtomicFileWriter.TryDelete(temp);
                        failed++;
                        AppendLog(LogKind.Warning, $"影视化失败：{Path.GetFileName(voicePath)}", error);
                    }
                }

                // 全部处理完再统一复量一次，DB 列才对得上。
                if (done > 0)
                {
                    InvalidateVoiceFormatScanCache();
                    var report = await _voiceBatchProcessor.MeasureAsync(
                        ffmpegPath, paths, VoiceLoudnessPreset.GameDialogue, null, CancellationToken.None);
                    ApplyVoiceLoudnessReport(report, GetCurrentChapterVoiceFiles());
                }

                CompleteGlobalProgress("影视化完成", $"{done} 条成功" + (failed > 0 ? $"，{failed} 条失败" : string.Empty));
            }
            finally
            {
                await HideGlobalProgressAfterDelayAsync();
            }

            ShowFloatingTip(
                failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                "已应用影视化",
                $"{done} 条" + (failed > 0 ? $"，{failed} 条失败（详见 Log）" : string.Empty));
        }

        // ---------- 处理期间的整页遮罩 ----------

        /// <summary>
        /// 遮罩交给 Controls/BusyOverlay 控件，这里只转发。
        /// 视觉细节（极光、声波柱、淡入淡出、首帧预热）全部封在控件里 ——
        /// 换工具箱时整份拷走就能用。
        /// </summary>
        private void SetVoiceBusyOverlay(bool busy, string message = "正在处理语音…")
        {
            if (VoiceBusyOverlay is null)
            {
                return;
            }

            if (busy)
            {
                VoiceBusyOverlay.Show(message);
            }
            else
            {
                VoiceBusyOverlay.Hide();
            }
        }

        // ---------- 批量选择 ----------

        private bool _voiceBatchSelectMode;

        private readonly HashSet<string> _voiceBatchSelection = [];

        /// <summary>每行左侧那条炫彩选择条（默认隐藏，选中时显示）。</summary>
        private readonly Dictionary<string, Border> _voiceSelectOverlays = [];

        private async void VoiceBatchSelectButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_voiceBatchSelectMode)
            {
                EnterVoiceBatchMode();
                return;
            }

            await CommitVoiceBatchAsync();
        }

        private void EnterVoiceBatchMode()
        {
            _voiceBatchSelectMode = true;
            _voiceBatchSelection.Clear();
            foreach (var overlay in _voiceSelectOverlays.Values)
            {
                overlay.Visibility = Visibility.Collapsed;
            }

            if (VoiceBatchSelectButton is not null)
            {
                VoiceBatchSelectButton.Content = "选定";
            }

            if (VoiceBatchCancelButton is not null)
            {
                VoiceBatchCancelButton.Visibility = Visibility.Visible;
            }

            ShowFloatingTip(
                InfoBarSeverity.Informational,
                "批量选择",
                "点每行的语音文件按钮即可选中/取消，选完点「选定」批量处理。");
        }

        private void ExitVoiceBatchMode()
        {
            _voiceBatchSelectMode = false;
            _voiceBatchSelection.Clear();
            foreach (var overlay in _voiceSelectOverlays.Values)
            {
                overlay.Visibility = Visibility.Collapsed;
            }

            if (VoiceBatchSelectButton is not null)
            {
                VoiceBatchSelectButton.Content = "批量选择";
            }

            if (VoiceBatchCancelButton is not null)
            {
                VoiceBatchCancelButton.Visibility = Visibility.Collapsed;
            }
        }

        private void ToggleVoiceBatchSelection(string rowId)
        {
            var nowSelected = !_voiceBatchSelection.Remove(rowId);
            if (nowSelected)
            {
                _voiceBatchSelection.Add(rowId);
            }

            if (_voiceSelectOverlays.TryGetValue(rowId, out var overlay))
            {
                PlayVoiceSelectAnimation(overlay, nowSelected);
            }
        }

        /// <summary>选择条展开 / 收起动画：ScaleY 0↔1 与透明度渐变；依赖动画需显式启用。</summary>
        private void PlayVoiceSelectAnimation(Border overlay, bool selected)
        {
            if (selected)
            {
                overlay.Visibility = Visibility.Visible;
            }

            var duration = TimeSpan.FromMilliseconds(selected ? 220 : 150);
            var storyboard = new Storyboard();

            var fade = new DoubleAnimation
            {
                To = selected ? 1 : 0,
                Duration = duration,
                EnableDependentAnimation = true,
                EasingFunction = new CubicEase
                {
                    EasingMode = selected ? EasingMode.EaseOut : EasingMode.EaseIn
                }
            };
            Storyboard.SetTarget(fade, overlay);
            Storyboard.SetTargetProperty(fade, "Opacity");

            var grow = new DoubleAnimation
            {
                To = selected ? 1 : 0,
                Duration = duration,
                EnableDependentAnimation = true,
                EasingFunction = new CubicEase
                {
                    EasingMode = selected ? EasingMode.EaseOut : EasingMode.EaseIn
                }
            };
            Storyboard.SetTarget(grow, overlay.RenderTransform);
            Storyboard.SetTargetProperty(grow, "ScaleY");

            if (!selected)
            {
                // 收完再隐藏，否则动画看不到就被 Collapsed 掉了。
                storyboard.Completed += (_, _) => overlay.Visibility = Visibility.Collapsed;
            }

            storyboard.Children.Add(fade);
            storyboard.Children.Add(grow);
            storyboard.Begin();
        }

        /// <summary>「取消批量」：逐个播收拢动画，再退出批量模式。</summary>
        private async void VoiceBatchCancelButton_Click(object sender, RoutedEventArgs e)
        {
            var selectedCount = _voiceBatchSelection.Count;
            foreach (var id in _voiceBatchSelection.ToList())
            {
                if (_voiceSelectOverlays.TryGetValue(id, out var overlay))
                {
                    PlayVoiceSelectAnimation(overlay, false);
                }
            }

            // 等动画走完再收按钮；150ms 是动画时长，多给 50ms 余量。
            await Task.Delay(200);
            ExitVoiceBatchMode();
            AppendLog(LogKind.User, $"取消批量选择（原选中 {selectedCount} 条）。");
        }

        /// <summary>点「选定」之后的处理入口：选动作 → 逐个执行。</summary>
        private async Task CommitVoiceBatchAsync()
        {
            if (_voiceBatchSelection.Count == 0)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "还没有选中任何语音", "点行里的语音文件按钮来选择。");
                return;
            }

            var choice = new RadioButtons
            {
                Items = { "还原初版", "移除", "后期处理" },
                SelectedIndex = 0,
                MaxColumns = 1
            };

            var form = ToolboxDialog.BuildForm(
                new TextBlock
                {
                    Text = $"已选中 {_voiceBatchSelection.Count} 条语音。",
                    TextWrapping = TextWrapping.Wrap
                },
                choice);

            if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "批量处理", form, "执行", "取消"))
            {
                return;
            }

            var ids = _voiceBatchSelection.ToList();
            var rows = ids
                .Select(id => _projectTextRows.FirstOrDefault(row => row.Id == id))
                .Where(row => row is not null)
                .Select(row => row!)
                .ToList();

            ExitVoiceBatchMode();

            switch (choice.SelectedIndex)
            {
                case 0:
                    var restoreRows = rows.Where(row => !IsVoiceRowLocked(row)).ToList();
                    var restoreLocked = rows.Count - restoreRows.Count;
                    // 统一确认框已询问过，批量内不再逐条确认。
                    foreach (var row in restoreRows)
                    {
                        await RestoreProjectVoiceOriginalAsync(row, skipConfirm: true);
                    }

                    RefreshProjectTextToolPage();
                    ShowFloatingTip(
                        restoreLocked > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                        "已还原",
                        $"{restoreRows.Count} 条"
                        + (restoreLocked > 0 ? $"，跳过已锁定 {restoreLocked} 条" : string.Empty));
                    if (restoreLocked > 0)
                    {
                        AppendLog(LogKind.Info, $"文件锁跳过批量还原 {restoreLocked} 条。");
                    }
                    break;

                case 1:
                    var removeRows = rows.Where(row => !IsVoiceRowLocked(row)).ToList();
                    var removeLocked = rows.Count - removeRows.Count;
                    foreach (var row in removeRows)
                    {
                        await RemoveProjectVoiceAsync(row, skipConfirm: true);
                    }

                    // 批量结束后统一刷新一次页面。
                    RefreshProjectTextToolPage();
                    ShowFloatingTip(
                        removeLocked > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                        "已移除",
                        $"{removeRows.Count} 条"
                        + (removeLocked > 0 ? $"，跳过已锁定 {removeLocked} 条" : string.Empty));
                    if (removeLocked > 0)
                    {
                        AppendLog(LogKind.Info, $"文件锁跳过批量移除 {removeLocked} 条。");
                    }
                    break;

                case 2:
                    var allPaths = rows
                        .Select(row => _projectVoiceMapState.GetPath(row.Id, VoiceLanguage))
                        .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                        .Select(path => path!)
                        .ToList();
                    var paths = allPaths.Where(path => !IsVoiceFileLocked(path)).ToList();
                    var postLocked = allPaths.Count - paths.Count;

                    if (paths.Count == 0)
                    {
                        ShowFloatingTip(
                            InfoBarSeverity.Warning,
                            "没有可处理的语音文件",
                            allPaths.Count == 0 ? "选中的行里没有 wav。" : "选中的语音文件都已锁定；先解除文件锁。");
                        break;
                    }

                    if (postLocked > 0)
                    {
                        AppendLog(LogKind.Info, $"文件锁跳过批量后期处理 {postLocked} 条。");
                    }
                    await ShowVoicePostProcessDialogAsync(paths);
                    break;
            }
        }

        /// <summary>设置弹窗里那个「清空所有音频处理」是否被点过。</summary>
        private bool _voiceResetRequested;

        /// <summary>设置弹窗底部的「危险操作」区；点击仅记录请求，保存并关闭弹窗后执行。</summary>
        private UIElement BuildVoiceResetField()
        {
            _voiceResetRequested = false;
            var critical = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush;
            var button = new Button
            {
                Content = "清空所有音频处理",
                Foreground = critical,
                BorderBrush = critical,
                BorderThickness = new Thickness(1)
            };
            button.Click += (_, _) =>
            {
                _voiceResetRequested = true;
                button.Content = "已请求 · 保存后执行";
            };

            // 和 ToolboxDialog.BuildSection 的组标题同一套样子，只是颜色换成危险色。
            var title = new TextBlock
            {
                Text = "危险操作",
                FontSize = 12,
                CharacterSpacing = 60,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = critical
            };
            var hint = new TextBlock
            {
                Text = "把语音还原到最初版并清空响度缓存。点按钮只是先记下来，点「保存」之后才开始执行。",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            };

            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(title);
            panel.Children.Add(button);
            panel.Children.Add(hint);
            return panel;
        }

        /// <summary>齿轮面板里的「一键规整全部语音」入口（语音章节卡页）。</summary>
        private async void VoiceBatchNormalizeButton_Click(object sender, RoutedEventArgs e)
        {
            // 先把齿轮弹窗收起来：批量要跑很久，弹窗挡着进度条没有意义。
            AssetLibraryPathBar?.HideSettings();
            await RunAllChaptersVoiceNormalizeAsync();
        }

        /// <summary>
        /// 一键规整所有章节 × 所有语种：统一格式与文件名、测量 DB、缓存结果，再规整超差项。
        /// 只操作底层处理器，不依赖语音页控件。
        /// </summary>
        private async Task RunAllChaptersVoiceNormalizeAsync()
        {
            if (_currentProject is null)
            {
                return;
            }

            // 这个入口从章节卡页的齿轮也能进来（不一定先进过语音页）：锁要在动手前现读一次。
            LoadVoiceFileLocks(_currentProject);

            var ffmpegPath = await ResolveFfmpegPathAsync();
            if (ffmpegPath is null)
            {
                return;
            }

            var project = _currentProject;
            var chapters = _projectWorkspaceService.GetChapters(project);
            var languages = _voiceTrackSettings.Languages.ToList();
            var preset = VoiceLoudnessPreset.GameDialogue;

            // 先收集「有文件的组」：空目录不该占一段进度。
            var groups = await Task.Run(() =>
            {
                var collected = new List<(ChapterInfo Chapter, string Language, List<string> Files)>();
                foreach (var chapter in chapters)
                {
                    foreach (var language in languages)
                    {
                        var folderPath = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(
                            project, chapter.Code, language);
                        if (!Directory.Exists(folderPath))
                        {
                            continue;
                        }

                        var files = Directory
                            .EnumerateFiles(folderPath, "*.wav", SearchOption.TopDirectoryOnly)
                            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        if (files.Count > 0)
                        {
                            collected.Add((chapter, language, files));
                        }
                    }
                }

                return collected;
            });

            if (groups.Count == 0)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "没有可规整的语音",
                    "所有章节、所有语种的语音文件夹里都还没有 wav。");
                return;
            }

            var totalFiles = groups.Sum(group => group.Files.Count);
            ShowGlobalProgress(
                "一键规整语音",
                $"{groups.Count} 组 / {totalFiles} 条：先测量，再规整超差项…");

            var token = GetGlobalProgressCancellationToken();
            var measured = 0;
            var normalized = 0;
            var convertedTotal = 0;
            var renamedTotal = 0;
            var failed = 0;
            var skipped = 0;
            var lockedSkipped = 0;
            var failures = new List<string>();

            try
            {
                for (var groupIndex = 0; groupIndex < groups.Count; groupIndex++)
                {
                    token.ThrowIfCancellationRequested();
                    var (chapter, language, files) = groups[groupIndex];
                    var groupBase = (double)groupIndex / groups.Count;
                    var groupSpan = 1d / groups.Count;

                    // ① 先统一格式再规范文件名；顺序与单章规整一致。
                    var (formatConverted, formatFailed) = await UnifyVoiceFormatsAsync(
                        chapter.Code,
                        language,
                        (index, total, fileName) => UpdateGlobalProgress(
                            $"统一格式 {chapter.Code} / {language}（{index} / {total}）",
                            (groupBase + groupSpan * 0.15 * index / Math.Max(1, total)) * 100d,
                            fileName));
                    convertedTotal += formatConverted;
                    failed += formatFailed;

                    renamedTotal += NormalizeVoiceFileNames(chapter.Code, language);

                    // 转码 / 改名之后路径变了：重新列一遍再测量。
                    var groupFolder = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(
                        project, chapter.Code, language);
                    var filesToMeasure = Directory.Exists(groupFolder)
                        ? Directory
                            .EnumerateFiles(groupFolder, "*.wav", SearchOption.TopDirectoryOnly)
                            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                            .ToList()
                        : [];
                    if (filesToMeasure.Count == 0)
                    {
                        continue;
                    }

                    // ② 测量（只读，不改文件），结果写进该章该语种的响度缓存。
                    VoiceComplianceReport report;
                    try
                    {
                        report = await _voiceBatchProcessor.MeasureAsync(
                            ffmpegPath,
                            filesToMeasure,
                            preset,
                            new Progress<VoiceBatchProgress>(item => UpdateGlobalProgress(
                                $"测量 {chapter.Code} / {language}（{item.CompletedCount} / {item.TotalCount}）",
                                (groupBase + groupSpan * (0.15 + item.OverallFraction * 0.4)) * 100d,
                                item.FileName)),
                            token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        failed += filesToMeasure.Count;
                        failures.Add($"{chapter.Code} / {language}：测量失败（{error.Message}）");
                        AppendLog(LogKind.Warning, $"一键规整：{chapter.Code} / {language} 测量失败。", error);
                        continue;
                    }

                    var entries = report.Items
                        .Where(item => item.Measurement.IsUsable)
                        .Select(item => CreateVoiceLoudnessCacheEntry(item.SourcePath, item.Measurement))
                        .Where(entry => entry is not null)
                        .Select(entry => entry!)
                        .ToList();

                    if (entries.Count > 0)
                    {
                        _voiceLoudnessCacheService.Write(
                            project, chapter.Code, language, preset.TargetLufs, entries);
                        measured += entries.Count;
                    }

                    // ② 只规整超差或峰值超标的条目。
                    var fixCandidates = report.Items
                        .Where(item => item.Measurement.IsUsable && item.NeedsFix)
                        .ToList();
                    lockedSkipped += fixCandidates.Count(item => IsVoiceFileLocked(item.SourcePath));
                    var targets = fixCandidates
                        .Where(item => !IsVoiceFileLocked(item.SourcePath))
                        .Select(item => item.SourcePath)
                        .ToList();
                    skipped += filesToMeasure.Count - fixCandidates.Count;
                    if (targets.Count == 0)
                    {
                        continue;
                    }

                    // ③ 规整前补「原始版」：没有回退点就不动手（和单章按钮同一条纪律）。
                    try
                    {
                        await Task.Run(() =>
                            _voiceOriginalArchive.EnsureOriginals(project, chapter.Code, language, targets));
                    }
                    catch (Exception error)
                    {
                        failed += targets.Count;
                        failures.Add($"{chapter.Code} / {language}：建立原始版失败（{error.Message}）");
                        AppendLog(LogKind.Warning, $"一键规整：{chapter.Code} / {language} 建立原始版失败。", error);
                        continue;
                    }

                    // ④ 规整：由 VoiceBatchProcessor 完成增益、限幅与统一规格写出。
                    VoiceNormalizeResult result;
                    try
                    {
                        result = await _voiceBatchProcessor.NormalizeAsync(
                            ffmpegPath,
                            targets,
                            preset,
                            new Progress<VoiceBatchProgress>(item => UpdateGlobalProgress(
                                $"规整 {chapter.Code} / {language}（{item.CompletedCount} / {item.TotalCount}）",
                                (groupBase + groupSpan * (0.55 + item.OverallFraction * 0.45)) * 100d,
                                item.FileName)),
                            token,
                            compressFirstFiles: null);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        failed += targets.Count;
                        failures.Add($"{chapter.Code} / {language}：规整失败（{error.Message}）");
                        AppendLog(LogKind.Warning, $"一键规整：{chapter.Code} / {language} 规整失败。", error);
                        continue;
                    }

                    normalized += result.SuccessCount;
                    failed += result.FailureCount;

                    // ⑤ 规整过的文件内容变了，缓存必须换成「规整后」的数字，
                    //    否则回到语音页 DB 列还是规整前的值。
                    var refreshed = result.Outcomes
                        .Where(outcome => outcome.Succeeded && outcome.After is { IsUsable: true })
                        .Select(outcome => CreateVoiceLoudnessCacheEntry(outcome.SourcePath, outcome.After!))
                        .Where(entry => entry is not null)
                        .Select(entry => entry!)
                        .ToList();

                    if (refreshed.Count > 0)
                    {
                        // 缓存是整份覆盖：这次没动的条目要一起带回去，别把它们的数字冲掉。
                        var merged = entries
                            .Where(entry => refreshed.All(item =>
                                !string.Equals(item.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase)))
                            .Concat(refreshed)
                            .ToList();
                        _voiceLoudnessCacheService.Write(
                            project, chapter.Code, language, preset.TargetLufs, merged);
                    }

                    foreach (var outcome in result.Outcomes.Where(item => !item.Succeeded))
                    {
                        failures.Add(
                            $"{chapter.Code} / {language} / {outcome.FileName}："
                            + (outcome.FailureReason ?? "未知原因"));
                    }
                }

                var summary = $"{groups.Count} 组 / {totalFiles} 条：统一格式 {convertedTotal} 条，"
                    + $"改名 {renamedTotal} 条，测量 {measured} 条，规整 {normalized} 条"
                    + $"，失败 {failed} 条，无需处理 {skipped} 条"
                    + (lockedSkipped > 0 ? $"，文件锁跳过 {lockedSkipped} 条" : string.Empty);
                CompleteGlobalProgress("一键规整完成", summary);
                foreach (var line in failures.Take(20))
                {
                    AppendLog(LogKind.Warning, $"一键规整失败明细：{line}");
                }

                ShowFloatingTip(
                    failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                    failed > 0 ? "一键规整完成（有失败项）" : "一键规整完成",
                    summary,
                    logMessage: $"一键规整语音：{summary}");
                await HideGlobalProgressAfterDelayAsync();
            }
            catch (OperationCanceledException)
            {
                CompleteGlobalProgress("已取消", "一键规整已停止；已处理的条目已经写回磁盘。");
                AppendLog(LogKind.User, "已取消一键规整语音。");
                await HideGlobalProgressAfterDelayAsync();
            }
            finally
            {
                // 语音页如果开着（或切回来），DB 列按新缓存重算；不重铺表格。
                InvalidateVoiceFormatScanCache();
                _voiceFileExistenceCache.Clear();
                _chapterVoiceLoudness.Clear();
                PrefillVoiceLoudnessFromCache();
                UpdateVoiceDbCells();
            }
        }

        /// <summary>把当前章、当前语种有原始版的语音还原为最初版，并清理响度与去噪缓存；锁定文件跳过。</summary>
        private async Task ResetAllVoiceProcessingAsync()
        {
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return;
            }

            var chapter = _selectedTextToolChapter;
            var archive = new VoiceOriginalArchiveService();

            // 整章还原后，之前"压过但仍不达标"的拉黑记录全部作废。
            _voiceNormalizeBlocked.Clear();
            var files = GetCurrentChapterVoiceFiles();

            var confirm = ToolboxDialog.BuildForm(
                new TextBlock
                {
                    Text = $"将把「{chapter.Code}」的 {files.Count} 条语音还原成导入时的原始版，"
                        + "并清空去噪与响度记录。这个操作不可撤销。",
                    TextWrapping = TextWrapping.Wrap
                });
            if (!await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "清空所有音频处理", confirm, "确定还原", "取消"))
            {
                return;
            }

            var restored = 0;
            var missing = 0;
            var failed = 0;
            var lockedSkipped = 0;
            var preset = VoiceLoudnessPreset.GameDialogue;
            var project = _currentProject;
            var language = VoiceLanguage;
            var lockedLoudnessEntries = new List<VoiceLoudnessCacheEntry>();
            foreach (var file in files.Where(IsVoiceFileLocked))
            {
                var name = Path.GetFileName(file);
                if (!_chapterVoiceLoudness.TryGetValue(name, out var item) || !item.Measurement.IsUsable)
                {
                    continue;
                }

                if (CreateVoiceLoudnessCacheEntry(file, item.Measurement) is { } entry)
                {
                    lockedLoudnessEntries.Add(entry);
                }
            }

            ShowGlobalProgress("还原语音", $"0 / {files.Count}");
            try
            {
                for (var index = 0; index < files.Count; index++)
                {
                    var file = files[index];
                    if (IsVoiceFileLocked(file))
                    {
                        lockedSkipped++;
                        continue;
                    }

                    UpdateGlobalProgress(
                        $"正在还原 {index + 1} / {files.Count}",
                        (double)index / Math.Max(1, files.Count) * 100d,
                        Path.GetFileName(file));

                    if (!archive.HasOriginal(project, chapter.Code, language, file))
                    {
                        missing++;
                        continue;
                    }

                    try
                    {
                        await Task.Run(() => File.Copy(
                            archive.GetOriginalPath(project, chapter.Code, language, file),
                            file,
                            overwrite: true));
                        restored++;
                    }
                    catch (Exception error)
                    {
                        failed++;
                        AppendLog(LogKind.Warning, $"还原失败：{Path.GetFileName(file)}", error);
                    }
                }

                // 还原完 = 工作文件就是最初版，还原点已经没有意义，直接清掉。
                // 顺手把"够不着"的孤儿也删了（改名/删除留下的残骸，永远不可能被还原）。
                var liveNames = files.Select(file => Path.GetFileName(file) ?? string.Empty).ToList();
                var purged = await Task.Run(() =>
                    archive.PurgeUnreachable(project, chapter.Code, language, liveNames));
                if (purged > 0)
                {
                    AppendLog(LogKind.Info, $"已清理 {purged} 个无主的原始版文件（{chapter.Code}）。");
                }

                // 缓存全清：文件内容回到最初，任何旧的测量/去噪结论都不再成立。
                // 去噪标记与响度缓存都按「章节 + 语种」分开，只清当前语种这一份。
                InvalidateVoiceFormatScanCache();
                TryDeleteFile(Path.Combine(
                    WorkspacePathUtility.GetProjectDerivedDenoiseFolderPath(project),
                    $"{chapter.Code}__{language}.json"));
                TryDeleteFile(WorkspacePathUtility.GetProjectVoiceLoudnessCachePath(
                    project, chapter.Code, language));
                _chapterVoiceLoudness.Clear();
                if (lockedLoudnessEntries.Count > 0)
                {
                    _voiceLoudnessCacheService.Write(
                        project,
                        chapter.Code,
                        language,
                        preset.TargetLufs,
                        lockedLoudnessEntries);
                }

                CompleteGlobalProgress("还原完成", $"{restored} 条已还原");
            }
            finally
            {
                await HideGlobalProgressAfterDelayAsync();
            }

            ShowFloatingTip(
                failed > 0 || missing > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                "已清空音频处理",
                $"还原 {restored} 条"
                + (missing > 0 ? $"，{missing} 条没有原始版（未动）" : string.Empty)
                + (lockedSkipped > 0 ? $"，{lockedSkipped} 条已锁定（未动）" : string.Empty)
                + (failed > 0 ? $"，{failed} 条失败（详见 Log）" : string.Empty));

            RefreshProjectTextToolPage();
        }
    }
}
