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

        /// <summary>
        /// 本章当前语种目录的格式扫描键；目录不存在 / 没有章节时返回 null。
        /// 目录最后写入时间放进键里：外部新增 / 删除 / 改名文件后自然换键重扫。
        /// </summary>
        private string? TryGetCurrentVoiceFormatCacheKey(out string folderPath)
        {
            folderPath = string.Empty;
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return null;
            }

            folderPath = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(
                _currentProject,
                _selectedTextToolChapter.Code,
                VoiceLanguage);
            if (!Directory.Exists(folderPath))
            {
                return null;
            }

            try
            {
                var lastWriteTicks = new DirectoryInfo(folderPath).LastWriteTimeUtc.Ticks;
                return $"{folderPath}|{lastWriteTicks}|{_voiceFormatScanEpoch}";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return $"{folderPath}|{_voiceFormatScanEpoch}";
            }
        }

        /// <summary>
        /// 扫一个语音目录里有没有"格式不对"的音频（不是 wav/48k/16bit）。
        /// 只读文件头，不起进程；在后台线程调用。
        /// </summary>
        private static bool ScanNonCanonicalVoiceFiles(string folderPath, HashSet<string> lockedPaths)
        {
            try
            {
                return Directory
                    .EnumerateFiles(folderPath, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(path => ProjectVoiceAssetService.Extensions.Contains(
                        Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    .Where(path => !IsLockedPath(lockedPaths, path))
                    .Any(path => !VoiceAudioFormat.IsCanonicalWav(path));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"语音格式扫描失败，按无需转换处理：{folderPath}", error);
                return false;
            }
        }

        private async Task ScanVoiceFormatInBackgroundAsync(string key, string folderPath)
        {
            var hasNonCanonical = false;
            var lockedSnapshot = new HashSet<string>(_lockedVoiceFiles, StringComparer.OrdinalIgnoreCase);
            try
            {
                hasNonCanonical = await Task.Run(() => ScanNonCanonicalVoiceFiles(folderPath, lockedSnapshot));
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"语音格式后台扫描失败，按无需转换处理：{folderPath}", error);
                hasNonCanonical = false;
            }

            void Complete()
            {
                _voiceFormatScanInFlight.Remove(key);
                _voiceFormatScanCache[key] = hasNonCanonical;
                if (string.Equals(
                        TryGetCurrentVoiceFormatCacheKey(out _),
                        key,
                        StringComparison.OrdinalIgnoreCase))
                {
                    UpdateVoiceNormalizeButtonsState();
                }
            }

            if (DispatcherQueue.HasThreadAccess)
            {
                Complete();
            }
            else
            {
                DispatcherQueue.TryEnqueue(Complete);
            }
        }

        /// <summary>
        /// 重铺页面时把 DB 列的现场整体作废：控件引用、数字、按钮状态。
        /// 数字随即由 <see cref="PrefillVoiceLoudnessFromCache"/> 从上次手动检测的缓存里读回来
        /// —— 这里**不触发任何测量**：量不量由用户点「检查DB规范」决定。
        /// </summary>
        private void ResetVoiceLoudnessColumnState()
        {
            _voiceRowVisuals.Clear();
            _voiceDbCells.Clear();
            _voiceButtons.Clear();
            _voiceProgressBars.Clear();
            // 重建页面后旧的 Border 引用全失效，必须一起清；
            // 批量模式也退出（选中的行可能已经不存在了）。
            _voiceSelectOverlays.Clear();
            if (_voiceBatchSelectMode)
            {
                ExitVoiceBatchMode();
            }
            _voicePreviewButtons.Clear();
            _voicePlayingRowId = null;
            _voiceDropHoverRowId = null;
            _voiceCompletedRowId = null;
            SetVisibleVoiceRows([]);
            _voiceTableRenderLogPending = false;
            _voiceScrollRealizedRows = 0;
            _voiceScrollRealizedBuildMilliseconds = 0;
            _voiceRowPoolHits = 0;
            _voiceRowPoolMisses = 0;
            _voiceScrollLayoutWatch.Reset();
            _voiceScrollLayoutWatchRunning = false;
            _chapterVoiceLoudness.Clear();
            if (VoiceLoudnessNormalizeButton is not null)
            {
                // 没有数据时按钮必须是灰的：它现在只在「DB 列里真有超差项」时才亮。
                VoiceLoudnessNormalizeButton.IsEnabled = false;
            }
        }

        /// <summary>刷新一行的时长与 DB 数值；没有语音或没有有效测量时显示占位横线，染色复用 <see cref="VoiceLoudnessDisplay"/>。</summary>
        private void UpdateVoiceDbCell(VoiceDbCell cell)
        {
            var mutedBrush = ProjectTextBrush("TextFillColorTertiaryBrush");

            if (string.IsNullOrEmpty(cell.FileName) ||
                !_chapterVoiceLoudness.TryGetValue(cell.FileName, out var item))
            {
                SetVoiceDbText(cell, "—", "—", string.Empty, string.Empty, mutedBrush);
                return;
            }

            if (!item.Measurement.IsUsable)
            {
                SetVoiceDbText(
                    cell,
                    FormatVoiceDuration(item.Measurement.Duration),
                    "测不出",
                    string.Empty,
                    string.Empty,
                    mutedBrush);
                return;
            }

            SetVoiceDbText(
                cell,
                FormatVoiceDuration(item.Measurement.Duration),
                item.Measurement.IntegratedLufs.ToString("0.0", CultureInfo.InvariantCulture),
                item.Measurement.TruePeakDb.ToString("0.0", CultureInfo.InvariantCulture),
                item.Measurement.LoudnessRangeLu.ToString("0.0", CultureInfo.InvariantCulture),
                BrushForDbLoudness(item),
                BrushForDbPeak(item),
                BrushForDbRange(item));
        }

        private void SetVoiceDbText(
            VoiceDbCell cell,
            string duration,
            string loudness,
            string peak,
            string range,
            Brush? loudnessBrush,
            Brush? peakBrush = null,
            Brush? rangeBrush = null)
        {
            // 三列各有各的职责：
            // · 积分响度 —— 唯一的"绿灯"，绿=量过且合格（一列绿能看出规整到哪了）；
            // · 真峰值 / LRA —— 平时保持淡色，只在贴近上限(黄)或超标(红)时才染色。
            //   它们不给绿，否则三列全绿会稀释红色的分量。
            var idleBrush = ProjectTextBrush("TextFillColorTertiaryBrush");

            cell.DurationText.Text = duration;
            cell.DurationText.Foreground = ProjectTextBrush("TextFillColorSecondaryBrush");
            cell.LoudnessText.Text = loudness;
            cell.LoudnessText.Foreground = loudnessBrush ?? idleBrush;
            cell.PeakText.Text = peak;
            cell.PeakText.Foreground = peakBrush ?? idleBrush;
            cell.RangeText.Text = range;
            cell.RangeText.Foreground = rangeBrush ?? idleBrush;
            ToolTipService.SetToolTip(
                cell.LoudnessText,
                string.IsNullOrEmpty(peak)
                    ? "这一行还没有响度数据"
                    : $"时长 {duration} / 积分响度 {loudness} LUFS / 真峰值 {peak} dBTP / 响度范围 {range} LU");
        }

        private void UpdateVoiceDbCells()
        {
            foreach (var cell in _voiceDbCells.Values)
            {
                UpdateVoiceDbCell(cell);
            }

            UpdateVoiceNormalizeButtonsState();
        }

        /// <summary>
        /// 更新「规整语音」按钮状态：有可修复的超差项、或目录里有未锁定且格式不统一的文件时启用。
        /// 测不出、已锁定、本运行已规整过一轮仍超差的条目不计入。
        /// </summary>
        private void UpdateVoiceNormalizeButtonsState()
        {
            if (VoiceLoudnessNormalizeButton is null)
            {
                return;
            }

            // 仅统计可测量、可修复且未被锁定或跳过的条目。
            var needsFix = _chapterVoiceLoudness.Any(pair =>
                pair.Value.Measurement.IsUsable &&
                pair.Value.NeedsFix &&
                !IsVoiceFileLocked(pair.Value.SourcePath) &&
                !IsVoiceNormalizeBlocked(pair.Value.SourcePath));

            if (needsFix)
            {
                VoiceLoudnessNormalizeButton.IsEnabled = true;
                return;
            }

            // 格式不统一时也允许触发规整；扫描文件头放到后台，命中缓存直接使用。
            if (TryGetCurrentVoiceFormatCacheKey(out var folderPath) is not { } key)
            {
                VoiceLoudnessNormalizeButton.IsEnabled = false;
                return;
            }

            if (_voiceFormatScanCache.TryGetValue(key, out var hasNonCanonical))
            {
                VoiceLoudnessNormalizeButton.IsEnabled = hasNonCanonical;
                return;
            }

            VoiceLoudnessNormalizeButton.IsEnabled = false;
            if (_voiceFormatScanInFlight.Add(key))
            {
                _ = ScanVoiceFormatInBackgroundAsync(key, folderPath);
            }
        }

        /// <summary>
        /// 铺行前读取上次手动检查的响度缓存，让首屏直接显示数字；不触发新的测量。
        /// 缓存按文件名、字节数与最后写入时间判断是否仍有效。
        /// </summary>
        private void PrefillVoiceLoudnessFromCache()
        {
            if (_projectTextToolMode != ProjectTextToolMode.Voice ||
                _currentProject is null ||
                _selectedTextToolChapter is null)
            {
                return;
            }

            var project = _currentProject;
            var chapter = _selectedTextToolChapter;
            var language = VoiceLanguage;
            var folderPath = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(project, chapter.Code, language);
            var files = GetVoiceFilesInFolder(folderPath);

            // 目录列表就是这次重铺时"文件在不在"的事实来源：先把命中路径填进缓存，
            // 滚动建行时不再为每一行做 File.Exists（慢盘上会拖出明显卡顿）。
            foreach (var file in files)
            {
                _voiceFileExistenceCache[Path.GetFullPath(file)] = true;
            }

            var cacheKey = BuildVoiceLoudnessPrefillKey(project, chapter, language);
            if (cacheKey is null)
            {
                return;
            }

            if (_voiceLoudnessPrefillCache.TryGetValue(cacheKey, out var prepared))
            {
                foreach (var (name, item) in prepared)
                {
                    _chapterVoiceLoudness[name] = item;
                }

                return;
            }

            var result = ComputeVoiceLoudnessPrefill(
                project,
                chapter,
                language,
                cacheKey,
                files,
                _voiceLoudnessCacheService);
            foreach (var (name, item) in result.Items)
            {
                _chapterVoiceLoudness[name] = item;
            }
            StoreVoiceLoudnessPrefillResult(result);
        }

        private static string? BuildVoiceLoudnessPrefillKey(
            ProjectInfo project,
            ChapterInfo chapter,
            string language)
        {
            var cacheInfo = new FileInfo(
                WorkspacePathUtility.GetProjectVoiceLoudnessCachePath(project, chapter.Code, language));
            if (!cacheInfo.Exists)
            {
                return null;
            }

            var folderPath = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(project, chapter.Code, language);
            var folderTicks = Directory.Exists(folderPath)
                ? new DirectoryInfo(folderPath).LastWriteTimeUtc.Ticks
                : 0;
            return $"{project.Path}|{chapter.Code}|{language}|{cacheInfo.Length}:{cacheInfo.LastWriteTimeUtc.Ticks}|{folderTicks}";
        }

        private static VoiceLoudnessPrefillResult ComputeVoiceLoudnessPrefill(
            ProjectInfo project,
            ChapterInfo chapter,
            string language,
            string key,
            IReadOnlyList<string> files,
            VoiceLoudnessCacheService cacheService)
        {
            var preset = VoiceLoudnessPreset.GameDialogue;
            var cached = cacheService.Read(project, chapter.Code, language, preset.TargetLufs);
            if (cached is null || cached.Entries.Count == 0)
            {
                return new VoiceLoudnessPrefillResult(key, []);
            }

            var entriesByName = new Dictionary<string, VoiceLoudnessCacheEntry>(StringComparer.OrdinalIgnoreCase);
            var entriesBySignature = new Dictionary<(long Length, long Ticks), VoiceLoudnessCacheEntry>();
            foreach (var entry in cached.Entries)
            {
                entriesByName[entry.FileName] = entry;
                entriesBySignature.TryAdd((entry.Length, entry.LastWriteUtcTicks), entry);
            }

            var healedCount = 0;
            var loaded = new List<(string File, string Name, VoiceLoudnessCacheEntry Entry)>();
            var refreshedEntries = new List<VoiceLoudnessCacheEntry>(files.Count);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                var info = new FileInfo(file);
                var length = info.Length;
                var ticks = info.LastWriteTimeUtc.Ticks;

                var matchedByName = entriesByName.TryGetValue(name, out var named) &&
                    named.Matches(length, ticks)
                    ? named
                    : null;

                // 改备注会重命名工作文件，而缓存是按文件名索引的：名字对不上时
                // 再按「大小 + 修改时间」认一次（重命名不动内容，这两个值足够当身份证）。
                var hit = matchedByName ??
                    (entriesBySignature.TryGetValue((length, ticks), out var bySignature) ? bySignature : null);
                if (hit is null)
                {
                    continue;
                }

                if (matchedByName is null)
                {
                    healedCount++;
                }

                loaded.Add((file, name, hit));
                refreshedEntries.Add(VoiceLoudnessCacheEntry.FromMeasurement(
                    name,
                    length,
                    ticks,
                    hit.ToMeasurement()));
            }

            var prepared = new List<(string Name, VoiceComplianceItem Item)>(loaded.Count);
            if (loaded.Count > 0)
            {
                var report = VoiceLoudnessCompliance.Evaluate(
                    preset,
                    loaded.Select(item => (item.File, (VoiceLoudnessMeasurement?)item.Entry.ToMeasurement())).ToList());
                for (var index = 0; index < loaded.Count; index++)
                {
                    var (_, name, _) = loaded[index];
                    prepared.Add((name, report.Items[index]));
                }
            }

            if (healedCount > 0)
            {
                cacheService.Write(
                    project,
                    chapter.Code,
                    language,
                    preset.TargetLufs,
                    refreshedEntries);
                key = BuildVoiceLoudnessPrefillKey(project, chapter, language) ?? key;
            }

            return new VoiceLoudnessPrefillResult(key, prepared);
        }

        private void StoreVoiceLoudnessPrefillResult(VoiceLoudnessPrefillResult result)
        {
            if (_voiceLoudnessPrefillCache.Count > 32)
            {
                _voiceLoudnessPrefillCache.Clear();
            }

            _voiceLoudnessPrefillCache[result.Key] = result.Items;
        }

        private static Task<VoiceLoudnessPrefillResult?> StartVoiceLoudnessPrefillTask(
            ProjectInfo project,
            ChapterInfo chapter,
            string language)
        {
            return Task.Run<VoiceLoudnessPrefillResult?>(() =>
            {
                try
                {
                    var key = BuildVoiceLoudnessPrefillKey(project, chapter, language);
                    if (key is null)
                    {
                        return null;
                    }

                    var folderPath = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(
                        project, chapter.Code, language);
                    var files = GetVoiceFilesInFolder(folderPath);
                    return ComputeVoiceLoudnessPrefill(
                        project,
                        chapter,
                        language,
                        key,
                        files,
                        new VoiceLoudnessCacheService());
                }
                catch (Exception error)
                {
                    ToolboxLog.Warn("[语音] 后台预取响度缓存失败。", error);
                    return null;
                }
            });
        }

        private async Task<bool> AdoptVoiceLoudnessPrefillAsync(
            Task<VoiceLoudnessPrefillResult?> task,
            string? projectPath)
        {
            var result = await task;
            if (ProjectTextToolPage.Visibility != Visibility.Visible ||
                _currentProject is null ||
                string.IsNullOrEmpty(projectPath) ||
                !string.Equals(_currentProject.Path, projectPath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (result is not null)
            {
                StoreVoiceLoudnessPrefillResult(result);
            }

            return true;
        }

        /// <summary>
        /// 用判定层的同一套规则造一条结果，保证「列表里的颜色」与「报告里的判定」同源。
        /// Evaluate 对单条也只是纯算术，开销可以忽略。
        /// </summary>
        private static VoiceComplianceItem BuildVoiceComplianceItem(
            string filePath,
            VoiceLoudnessMeasurement? measurement,
            VoiceLoudnessPreset preset)
        {
            return VoiceLoudnessCompliance.Evaluate(preset, [(filePath, measurement)]).Items[0];
        }

        private static VoiceLoudnessCacheEntry? CreateVoiceLoudnessCacheEntry(
            string filePath,
            VoiceLoudnessMeasurement measurement)
        {
            var info = new FileInfo(filePath);
            return info.Exists
                ? VoiceLoudnessCacheEntry.FromMeasurement(
                    info.Name,
                    info.Length,
                    info.LastWriteTimeUtc.Ticks,
                    measurement)
                : null;
        }

        /// <summary>把当前章节量到的数字写进缓存。只写「文件还在、值有效」的条目。</summary>
        private void WriteVoiceLoudnessCache(IReadOnlyList<string> files, VoiceLoudnessPreset preset)
        {
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return;
            }

            var entries = new List<VoiceLoudnessCacheEntry>(files.Count);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (!_chapterVoiceLoudness.TryGetValue(name, out var item) || !item.Measurement.IsUsable)
                {
                    continue;
                }

                if (CreateVoiceLoudnessCacheEntry(file, item.Measurement) is { } entry)
                {
                    entries.Add(entry);
                }
            }

            _voiceLoudnessCacheService.Write(
                _currentProject,
                _selectedTextToolChapter.Code,
                VoiceLanguage,
                preset.TargetLufs,
                entries);
        }

        /// <summary>把一次检查结果写入 DB 列缓存，并清除上一轮“压过仍超差”的跳过记录。</summary>
        private void ApplyVoiceLoudnessReport(VoiceComplianceReport report, IReadOnlyList<string> files)
        {
            // 新一轮检查会重新给所有条目一次规整机会。
            _voiceNormalizeBlocked.Clear();

            foreach (var item in report.Items)
            {
                _chapterVoiceLoudness[item.FileName] = item;
            }

            UpdateVoiceDbCells();
            WriteVoiceLoudnessCache(files, report.Preset);
        }

        /// <summary>规整完成后写入规整后实测值；复量失败的成功条目删除测量，等待下次重新检查。</summary>
        private void ApplyVoiceNormalizeResult(VoiceNormalizeResult result)
        {
            foreach (var outcome in result.Outcomes)
            {
                if (!outcome.Succeeded)
                {
                    continue;
                }

                var name = Path.GetFileName(outcome.SourcePath);
                if (outcome.After is { IsUsable: true } after)
                {
                    _chapterVoiceLoudness[name] = BuildVoiceComplianceItem(outcome.SourcePath, after, result.Preset);
                }
                else
                {
                    _chapterVoiceLoudness.Remove(name);
                }
            }

            UpdateVoiceDbCells();
            WriteVoiceLoudnessCache(GetCurrentChapterVoiceFiles(), result.Preset);
        }

        private async void CheckVoiceLoudnessButton_Click(object sender, RoutedEventArgs e)
        {
            await CheckVoiceLoudnessWithBusyOverlayAsync();
        }

        private async Task CheckVoiceLoudnessWithBusyOverlayAsync()
        {
            if (_isVoiceLoudnessBusy)
            {
                return;
            }

            _isVoiceLoudnessBusy = true;
            SetVoiceBusyOverlay(true, "正在检查 DB 规范…");
            try
            {
                await RunVoiceLoudnessCheckAsync();
            }
            finally
            {
                SetVoiceBusyOverlay(false);
                _isVoiceLoudnessBusy = false;
            }
        }

        private async Task RunVoiceLoudnessCheckAsync()
        {
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return;
            }

            var files = GetCurrentChapterVoiceFiles();
            if (files.Count == 0)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "没有可检查的语音",
                    $"「{_selectedTextToolChapter.Code}」的语音文件夹里还没有 wav 文件。");
                return;
            }

            var ffmpegPath = await ResolveFfmpegPathAsync();
            if (ffmpegPath is null)
            {
                return;
            }

            PlaySelectionSound();
            StopProjectVoicePreview();

            var preset = VoiceLoudnessPreset.GameDialogue;
            var progress = new Progress<VoiceBatchProgress>(item =>
                UpdateGlobalProgress(
                    $"正在测量 {item.CompletedCount} / {item.TotalCount}",
                    item.OverallFraction * 100d,
                    item.FileName));

            ShowGlobalProgress("检查语音响度", $"正在测量 {files.Count} 条语音…");
            VoiceComplianceReport report;
            try
            {
                report = await _voiceBatchProcessor.MeasureAsync(
                    ffmpegPath,
                    files,
                    preset,
                    progress,
                    GetGlobalProgressCancellationToken());
            }
            catch (OperationCanceledException)
            {
                CompleteGlobalProgress("已取消", "语音响度检查已停止。");
                await HideGlobalProgressAfterDelayAsync();
                return;
            }
            catch (Exception ex)
            {
                CompleteGlobalProgress("检查失败", ex.Message);
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "语音响度检查失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "语音响度检查失败");
                await HideGlobalProgressAfterDelayAsync();
                return;
            }

            var summary = $"共 {report.TotalCount} 条：达标 {report.PassCount} · 贴边 {report.NearCount} · "
                + $"超差 {report.OffCount} · 峰值超标 {report.PeakOverCount}";
            CompleteGlobalProgress("检查完成", summary);

            // 结论直接写回 DB 列与缓存，明细通过列表颜色和日志查看。
            ApplyVoiceLoudnessReport(report, files);
            AppendLog(
                LogKind.Info,
                $"语音响度检查（{_selectedTextToolChapter.Code}）：{summary}；{DescribeConsistency(report.Consistency)}");
            await HideGlobalProgressAfterDelayAsync();

            ShowFloatingTip(
                report.NeedsFixItems.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                report.NeedsFixItems.Count > 0 ? "检查完成：有需要规整的语音" : "检查完成：全部达标",
                summary);
        }

        /// <summary>描述同类一致性（最响与最轻的差距），写入日志。</summary>
        private static string DescribeConsistency(VoiceConsistencySummary consistency)
        {
            if (consistency.Verdict == VoiceConsistencyVerdict.NotApplicable)
            {
                return "同类一致性：样本不足 2 条，算不了离散度。";
            }

            var spread = consistency.SpreadLu ?? 0d;
            var head = consistency.Verdict == VoiceConsistencyVerdict.Pass ? "通过" : "偏散";
            return $"同类一致性：{head} —— 最响与最轻相差 {spread:0.0} LU"
                + $"（上限 {consistency.ToleranceLu:0.0} LU）。"
                + $"最响 {consistency.LoudestFile}（{consistency.LoudestLufs:0.0}），"
                + $"最轻 {consistency.QuietestFile}（{consistency.QuietestLufs:0.0}）。";
        }

    }
}
