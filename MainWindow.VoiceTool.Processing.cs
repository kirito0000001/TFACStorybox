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
        // 规整语音

        /// <summary>用 PyMSS UVR-DeNoise 给本章语音去噪，跳过已去噪且内容未变的文件。</summary>
        private async Task<(int Done, int Failed)> RunVoiceDenoiseAsync()
        {
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return (0, 0);
            }

            if (!_voiceTrackSettings.UseUvrDenoise)
            {
                return (0, 0);
            }

            var cliPath = PymssDenoiseService.LocateCli();
            var modelDir = PymssDenoiseService.LocateModelDir();
            if (cliPath is null || modelDir is null)
            {
                return (0, 0);
            }

            var chapterCode = _selectedTextToolChapter.Code;
            var cache = _voiceDenoiseCacheService;
            var files = GetCurrentChapterVoiceFiles();
            var lockedSkipped = files.Count(IsVoiceFileLocked);
            if (lockedSkipped > 0)
            {
                AppendLog(LogKind.Info, $"文件锁跳过去噪 {lockedSkipped} 个（{chapterCode}/{VoiceLanguage}）。");
            }

            var pending = files
                .Where(file => !IsVoiceFileLocked(file))
                .Where(file => !cache.IsDenoised(_currentProject, chapterCode, VoiceLanguage, file))
                .ToList();
            if (pending.Count == 0)
            {
                return (0, 0);
            }

            var ffmpegPath = await ResolveFfmpegPathAsync();
            if (ffmpegPath is null)
            {
                return (0, 0);
            }

            var service = new PymssDenoiseService();
            // 去噪的中间工作目录**必须放在工作区私有临时目录**，不能放在项目或素材目录里：
            //   · 放项目里意味着中途崩溃会留下垃圾文件；
            //   · 而且会被备份 / 导出打包进去（设计 §9.5）。
            // 用 GUID 子目录，和另外 11 处临时目录保持同一套写法。
            var workDir = AppCachePathService.GetTempSubdirectoryPath("VoiceDenoise");
            var done = 0;
            var failed = 0;
            var denoisedPaths = new List<string>();

            _voiceStepBasePercent = 10;
            _voiceStepSpanPercent = 72;

            // 整批只启动一次 pymss，避免每条都重新加载模型。
            var phaseText = "正在准备（转码）";
            var batchProgress = 0d;
            var batchDetail = $"{pending.Count} 条待处理";

            void ReportDenoise()
            {
                // 主标题只写"在干什么"，一直在变的东西全放副标题。
                // 最前面那个百分比给"这一条跑到哪"（pymss 的 tqdm 值），
                // 整体进度放后面 —— 条内的数字跳得快，才看得出它没卡。
                ReportVoiceStep(
                    phaseText,
                    batchProgress,
                    $"{batchDetail} · 总 {batchProgress * 100:0}%");
            }

            ReportDenoise();
            // 无论成功失败都清理本次临时工作目录。
            PymssDenoiseService.DenoiseBatchResult batch;
            try
            {
                batch = await service.DenoiseBatchAsync(
                    cliPath, modelDir, ffmpegPath, pending, workDir,
                    (value, detail) =>
                    {
                        batchProgress = Math.Clamp(value, 0d, 1d);
                        batchDetail = detail;
                        ReportDenoise();
                    },
                    phase =>
                    {
                        phaseText = phase;
                        ReportDenoise();
                    },
                    GetGlobalProgressCancellationToken());
            }
            finally
            {
                // 复用立绘规整那边同一个清理写法（临时目录清理失败不影响主流程）。
                DeleteRollbackFolder(workDir);
            }

            foreach (var file in batch.Succeeded)
            {
                cache.MarkDenoised(_currentProject, chapterCode, VoiceLanguage, file);
                denoisedPaths.Add(file);
                done++;
            }

            foreach (var (file, reason) in batch.Failed)
            {
                failed++;
                AppendLog(LogKind.Warning, $"去噪失败：{Path.GetFileName(file)}（{reason}）");
            }

            if (denoisedPaths.Count > 0)
            {
                InvalidateVoiceFormatScanCache();
            // 内容变了，必须复量，后续响度规整才有依据。
                var report = await _voiceBatchProcessor.MeasureAsync(
                    ffmpegPath, denoisedPaths, VoiceLoudnessPreset.GameDialogue, null,
                    GetGlobalProgressCancellationToken());
                ApplyVoiceLoudnessReport(report, GetCurrentChapterVoiceFiles());
            }

            return (done, failed);
        }

        /// <summary>把指定章节与语种中非 wav / 48 kHz / 16 bit 的音频转为统一规格，返回转换数与失败数。</summary>
        private async Task<(int Converted, int Failed)> UnifyVoiceFormatsAsync(
            string? chapterCodeOverride = null,
            string? languageOverride = null,
            Action<int, int, string>? reportProgress = null)
        {
            if (_currentProject is null)
            {
                return (0, 0);
            }

            var chapterCode = chapterCodeOverride ?? _selectedTextToolChapter?.Code;
            if (string.IsNullOrWhiteSpace(chapterCode))
            {
                return (0, 0);
            }

            var language = languageOverride ?? VoiceLanguage;
            var folder = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(_currentProject, chapterCode, language);
            if (!Directory.Exists(folder))
            {
                return (0, 0);
            }

            // 只扫顶层：Originals / 备份都在别的目录，别把它们当成待转换素材。
            var candidates = new List<string>();
            var lockedSkipped = 0;
            foreach (var path in Directory
                         .EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
                         .Where(path => ProjectVoiceAssetService.Extensions.Contains(
                             Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)))
            {
                if (IsVoiceFileLocked(path))
                {
                    if (!VoiceAudioFormat.IsCanonicalWav(path))
                    {
                        lockedSkipped++;
                    }
                    continue;
                }

                if (!VoiceAudioFormat.IsCanonicalWav(path))
                {
                    candidates.Add(path);
                }
            }

            if (lockedSkipped > 0)
            {
                AppendLog(LogKind.Info, $"文件锁跳过统一规格 {lockedSkipped} 个（{chapterCode}/{language}）。");
            }

            if (candidates.Count == 0)
            {
                return (0, 0);
            }

            var ffmpegPath = await ResolveFfmpegPathAsync();
            if (ffmpegPath is null)
            {
                return (0, 0);
            }

            var backupFolder = Path.Combine(
                WorkspacePathUtility.GetProjectVoiceSnapshotFolderPath(_currentProject, "VoiceFormat"),
                // 目录名带语种：批量规整同章多语种时，同一秒的时间戳会撞在一起。
                $"{chapterCode}-{language}-{DateTime.Now:yyyyMMdd-HHmmss}");

            _voiceStepBasePercent = 82;
            _voiceStepSpanPercent = 6;

            var converted = 0;
            var failed = 0;
            var convertedIndex = 0;
            foreach (var file in candidates)
            {
                convertedIndex++;
                if (reportProgress is not null)
                {
                    reportProgress(convertedIndex, candidates.Count, Path.GetFileName(file));
                }
                else
                {
                    ReportVoiceStep(
                        "正在统一格式",
                        (double)(convertedIndex - 1) / Math.Max(1, candidates.Count),
                        $"{convertedIndex} / {candidates.Count} · {(double)(convertedIndex - 1) / Math.Max(1, candidates.Count) * 100:0}% · {Path.GetFileName(file)}");
                }

                if (await ConvertVoiceFileToCanonicalAsync(file, backupFolder, ffmpegPath))
                {
                    converted++;
                }
                else
                {
                    failed++;
                }
            }

            if (converted > 0 && reportProgress is null)
            {
                // 缓存按「大小 + 修改时间」判新鲜度，本来也会失效；
                // 这里显式重写一次，免得磁盘上留着一份"内容已经变了"的数字。
                // 批量路径（reportProgress 非空）由调用方在测量后整份重写。
                WriteVoiceLoudnessCache(GetCurrentChapterVoiceFiles(), VoiceLoudnessPreset.GameDialogue);
            }

            if (converted > 0 || failed > 0)
            {
                InvalidateVoiceFormatScanCache();
            }

            return (converted, failed);
        }

        /// <summary>备份并转换单条语音为统一规格（WAV / 48 kHz / 16 bit）；失败时清理临时文件并返回 false。</summary>
        private async Task<bool> ConvertVoiceFileToCanonicalAsync(
            string filePath,
            string backupFolder,
            string ffmpegPath)
        {
            var name = Path.GetFileName(filePath);
            var tempPath = filePath + ".converting.wav";
            try
            {
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(backupFolder);
                    File.Copy(filePath, Path.Combine(backupFolder, name), overwrite: true);
                    VoiceAudioFormat.Convert(ffmpegPath, filePath, tempPath, out _);
                    File.Move(tempPath, filePath, overwrite: true);
                });

                // 重采样对积分响度影响很小，保留现有测量值，缓存按新文件大小与时间重建。
                return true;
            }
            catch (Exception error)
            {
                AtomicFileWriter.TryDelete(tempPath);
                AppendLog(LogKind.Warning, $"统一规格失败：{name}", error);
                return false;
            }
        }

        private async void NormalizeVoiceLoudnessButton_Click(object sender, RoutedEventArgs e)
        {
            await NormalizeVoiceLoudnessWithBusyOverlayAsync();
        }

        private async Task NormalizeVoiceLoudnessWithBusyOverlayAsync()
        {
            if (_isVoiceLoudnessBusy)
            {
                return;
            }

            _isVoiceLoudnessBusy = true;
            SetVoiceBusyOverlay(true, "正在规整语音…");
            try
            {
                await RunVoiceLoudnessNormalizeAsync();
            }
            catch (OperationCanceledException)
            {
                // 取消可能发生在去噪阶段 —— 那一段在原来的 try 之外，
                // 没人接这个异常，浮条就永远停在「正在取消…」。
                CompleteGlobalProgress("已取消", "语音规整已停止；已完成的条目已写回磁盘。");
                await HideGlobalProgressAfterDelayAsync();
            }
            finally
            {
                SetVoiceBusyOverlay(false);
                _isVoiceLoudnessBusy = false;
            }
        }

        private async Task RunVoiceLoudnessNormalizeAsync()
        {
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return;
            }

            // 先清理未被任何行引用的孤儿文件，移到备份目录而不是直接删除。
            var orphanCount = CleanupOrphanVoiceFiles(out var orphanBackupFolder);
            if (orphanCount > 0)
            {
                AppendLog(LogKind.Info, $"已清理 {orphanCount} 个多余语音文件，备份在：{orphanBackupFolder}");
            }

            // 统一音频规格放在响度规整之前；只有格式变化时才写入，测量值随缓存刷新。
            _voiceProgressWatch.Restart();
            ShowGlobalProgress("语音规整", "准备中…");

            var (formatConverted, formatFailed) = await UnifyVoiceFormatsAsync();
            if (formatConverted > 0 || formatFailed > 0)
            {
                AppendLog(
                    LogKind.Info,
                    $"统一音频规格：转换 {formatConverted} 条，失败 {formatFailed} 条。");
            }

            // 先规范文件名（非法字符替换为 _），再进入响度规整。
            var renamedCount = NormalizeVoiceFileNames();
            if (renamedCount > 0)
            {
                AppendLog(LogKind.Info, $"已规范 {renamedCount} 个语音文件名（Unreal 非法字符 → _）。");
            }

            var allFiles = GetCurrentChapterVoiceFiles();

            // 清理没有对应工作文件的原始版。
            var code = _selectedTextToolChapter.Code;
            var purgedOriginals = new VoiceOriginalArchiveService().PurgeUnreachable(
                _currentProject,
                code,
                VoiceLanguage,
                allFiles.Select(file => Path.GetFileName(file) ?? string.Empty).ToList());
            if (purgedOriginals > 0)
            {
                AppendLog(LogKind.Info, $"清理了 {purgedOriginals} 个无主的语音原始版（{code}）。");
            }

            if (allFiles.Count == 0)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "没有可规整的语音",
                    $"「{_selectedTextToolChapter.Code}」的语音文件夹里还没有 wav 文件。");
                return;
            }

            // 只规整 DB 列判定为需要修复的条目；达标、未测量、已锁定与已跳过的不动。
            var targets = new List<string>();
            var skippedCompliant = 0;
            var skippedUnmeasured = 0;
            var skippedBlocked = 0;
            var skippedLocked = 0;
            foreach (var file in allFiles)
            {
                if (IsVoiceFileLocked(file))
                {
                    skippedLocked++;
                    continue;
                }

                var fileName = Path.GetFileName(file);
                if (_chapterVoiceLoudness.TryGetValue(fileName, out var item) &&
                    item.Measurement.IsUsable)
                {
                    if (!item.NeedsFix)
                    {
                        skippedCompliant++;
                        continue;
                    }

                    // 本次运行里已规整一轮仍未达标的条目不再重复处理。
                    if (IsVoiceNormalizeBlocked(file))
                    {
                        skippedBlocked++;
                        continue;
                    }

                    targets.Add(file);

                    // 统一走 volume + alimiter，压缩由限幅器决定。
                }
                else
                {
                    // 没测过 / 测不出：一律不碰。
                    skippedUnmeasured++;
                }
            }

            if (targets.Count == 0)
            {
                if (formatConverted > 0)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Success,
                        "格式已统一",
                        $"统一了 {formatConverted} 个文件的格式；响度上没有需要规整的条目。");
                    await HideGlobalProgressAfterDelayAsync();
                    return;
                }

                ShowFloatingTip(
                    skippedBlocked > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                    skippedBlocked > 0 ? "没有可再规整的语音" : "没有需要规整的语音",
                    $"{allFiles.Count} 条里没有可规整的超差项（达标 {skippedCompliant} 条"
                    + (skippedUnmeasured > 0 ? $"，未检查 {skippedUnmeasured} 条" : string.Empty)
                    + (skippedLocked > 0 ? $"，已锁定 {skippedLocked} 条" : string.Empty)
                    + (skippedBlocked > 0
                        ? $"，{skippedBlocked} 条已压过一轮仍到不了目标 —— 需要回 DAW 重做素材"
                        : string.Empty)
                    + "）。先点「检查DB规范」再回来。");
                await HideGlobalProgressAfterDelayAsync();
                return;
            }

            var ffmpegPath = await ResolveFfmpegPathAsync();
            if (ffmpegPath is null)
            {
                return;
            }

            var preset = VoiceLoudnessPreset.GameDialogue;
            var chapterCode = _selectedTextToolChapter.Code;

            // 已有原始版兜底，规整前不再弹确认框。
            StopProjectVoicePreview();

            // 只给本轮要改的文件补存唯一一份原始版；已有原始版不覆盖，补存失败则中止。
            int createdOriginals;
            try
            {
                var project = _currentProject;
                var language = VoiceLanguage;
                createdOriginals = await Task.Run(() =>
                    _voiceOriginalArchive.EnsureOriginals(project, chapterCode, language, targets));
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "没能建立语音原始版备份",
                    "没有备份就不开始规整。错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "建立语音原始版失败");
                return;
            }

            if (createdOriginals > 0)
            {
                AppendLog(
                    LogKind.Info,
                    $"为 {createdOriginals} 条语音补存了原始版（{chapterCode}）——"
                    + $"存量语音第一次规整前的兜底，之后一直复用这一份。");
            }

            _voiceStepBasePercent = 90;
            _voiceStepSpanPercent = 10;
            var progress = new Progress<VoiceBatchProgress>(item =>
                ReportVoiceStep(
                    "正在修响度",
                    item.OverallFraction,
                    $"{item.CompletedCount} / {item.TotalCount} · {item.FileName}"));
            VoiceNormalizeResult result;
            try
            {
                // 不做整章备份：回退由「原始版」制度负责（每个文件固定一份最初副本）。
                result = await _voiceBatchProcessor.NormalizeAsync(
                    ffmpegPath,
                    targets,
                    preset,
                    progress,
                    GetGlobalProgressCancellationToken(),
                    compressFirstFiles: null);
            }
            catch (OperationCanceledException)
            {
                CompleteGlobalProgress("已取消", "语音规整已停止；已处理完的条目已写回磁盘。");
                await HideGlobalProgressAfterDelayAsync();
                return;
            }
            catch (Exception ex)
            {
                CompleteGlobalProgress("规整失败", ex.Message);
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "语音规整失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "语音规整失败");
                await HideGlobalProgressAfterDelayAsync();
                return;
            }

            // 汇总被跳过的条目类型，便于确认哪些文件没有处理。
            var skipParts = new List<string>();
            if (skippedCompliant > 0)
            {
                skipParts.Add($"{skippedCompliant} 条已达标");
            }

            if (skippedUnmeasured > 0)
            {
                skipParts.Add($"{skippedUnmeasured} 条未检查");
            }

            if (skippedBlocked > 0)
            {
                // 已规整一轮仍不达标，只能重做素材。
                skipParts.Add($"{skippedBlocked} 条压过一轮仍未达标（需重做素材）");
            }
            if (skippedLocked > 0)
            {
                skipParts.Add($"{skippedLocked} 条已锁定");
            }

            var skipNote = skipParts.Count == 0
                ? string.Empty
                : $"（未处理：{string.Join("、", skipParts)}）";

            // 就地更新 DB 列，不重铺页面以保持滚动位置。
            ApplyVoiceNormalizeResult(result);
            InvalidateVoiceFormatScanCache();

            // 去噪放在响度规整之后，避免把去噪后的动态再次压平；开关在语音设置里。
            var (denoised, denoiseFailed) = await RunVoiceDenoiseAsync();

            var summary = (orphanCount > 0 ? $"清理 {orphanCount} 个多余文件；" : string.Empty)
                + (renamedCount > 0 ? $"已规范 {renamedCount} 个文件名；" : string.Empty)
                + (denoised > 0 ? $"去噪 {denoised} 条；" : string.Empty)
                + (denoiseFailed > 0 ? $"去噪失败 {denoiseFailed} 条；" : string.Empty)
                + (formatConverted > 0 ? $"统一 {formatConverted} 个文件格式；" : string.Empty)
                + $"成功 {result.SuccessCount} / {result.Outcomes.Count} 条"
                + (result.FailureCount > 0 ? $"，失败 {result.FailureCount} 条" : string.Empty)
                + (formatFailed > 0 ? $"，{formatFailed} 条格式转换失败（详见 Log）" : string.Empty)
                + skipNote;
            CompleteGlobalProgress("规整完成", summary);
            AppendLog(LogKind.Info, $"规整语音（{chapterCode}）：{summary}");


            // 本轮规整后仍超差的条目记入跳过集合，避免反复执行无效规整。
            foreach (var outcome in result.Outcomes.Where(item => item.Succeeded))
            {
                var name = Path.GetFileName(outcome.SourcePath);
                if (_chapterVoiceLoudness.TryGetValue(name, out var entry) &&
                    entry.Measurement.IsUsable &&
                    entry.NeedsFix)
                {
                    SetVoiceNormalizeBlocked(outcome.SourcePath, true);
                }
            }

            await HideGlobalProgressAfterDelayAsync();

            if (result.FailureCount == 0)
            {
                // 全成功只留一条浮条；有失败才弹窗 —— 那几行失败原因必须能逐条读到。
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "规整完成",
                    result.StillOffCount > 0
                        ? $"{summary}；其中 {result.StillOffCount} 条受峰值天花板限制未到目标（详见 DB 列）。"
                        : summary);
                return;
            }

            AppendLog(LogKind.User, $"语音规整完成（有失败项）：{summary}");
            await _dialogService.ShowContentAsync(new ContentDialogRequest(
                "语音规整完成",
                BuildVoiceNormalizeResultView(result, chapterCode, skipNote),
                string.Empty,
                "关闭",
                DefaultButton: ContentDialogButton.Close,
                ConfigureDialog: dialog => dialog.MaxWidth = 760));
        }

        private UIElement BuildVoiceNormalizeResultView(VoiceNormalizeResult result, string chapterCode, string skipNote)
        {
            var root = new StackPanel
            {
                Spacing = 10,
                MinWidth = 620
            };

            root.Children.Add(new TextBlock
            {
                Text = $"成功 {result.SuccessCount} 条，失败 {result.FailureCount} 条。"
                    + (result.StillOffCount > 0
                        ? $"其中 {result.StillOffCount} 条规整后仍未进容差（多半是被峰值天花板卡住）。"
                        : string.Empty)
                    + (string.IsNullOrEmpty(skipNote) ? string.Empty : skipNote),
                TextWrapping = TextWrapping.Wrap
            });

            // 不再有「每次一个时间戳目录」的备份；这里只说清「最初版还在哪」。
            if (_currentProject is not null)
            {
                root.Children.Add(new TextBlock
                {
                    Text = $"原始版仍保存在：{WorkspacePathUtility.GetProjectVoiceOriginalsFolderPath(_currentProject, chapterCode, VoiceLanguage)}"
                        + "（只保留最初那一份，之后规整不会再复制）",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
                });
            }

            if (result.FailedItems.Count > 0)
            {
                var list = new StackPanel { Spacing = 4 };
                foreach (var item in result.FailedItems)
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = $"{item.FileName}：{item.FailureReason}",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush
                    });
                }

                root.Children.Add(new TextBlock
                {
                    Text = "失败的条目（原文件未改动）：",
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                });
                root.Children.Add(new ScrollViewer
                {
                    Height = 180,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = list
                });
            }

            root.Children.Add(new TextBlock
            {
                Text = "规整只改响度与峰值，不改文件名、不改目录，因此语音映射与同步清单都不受影响。",
                TextWrapping = TextWrapping.Wrap,
                Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style
            });

            return root;
        }

        /// <summary>把语音文件名中的 Unreal 非法字符替换为 <c>_</c>，返回改名数量；复用同步层的命名清洗规则。</summary>
        private int NormalizeVoiceFileNames(string? chapterCodeOverride = null, string? languageOverride = null)
        {
            if (_currentProject is null)
            {
                return 0;
            }

            var chapterCode = chapterCodeOverride ?? _selectedTextToolChapter?.Code;
            if (string.IsNullOrWhiteSpace(chapterCode))
            {
                return 0;
            }

            var language = languageOverride ?? VoiceLanguage;
            var folderPath = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(_currentProject, chapterCode, language);
            if (!Directory.Exists(folderPath))
            {
                return 0;
            }

            // 批量路径不能走 GetCurrentChapterVoiceFiles()（那是"当前章 + 当前语种"），
            // 这里按传进来的章 / 语种自己列。
            var files = Directory
                .EnumerateFiles(folderPath, "*.wav", SearchOption.TopDirectoryOnly)
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ToList();

            var renamed = 0;
            var lockedSkipped = 0;
            foreach (var file in files)
            {
                var oldName = Path.GetFileName(file);
                var stem = Path.GetFileNameWithoutExtension(oldName);
                var safeStem = UnrealSyncService.NormalizeImportedAssetName(stem);
                if (string.Equals(stem, safeStem, StringComparison.Ordinal))
                {
                    continue;
                }

                if (IsVoiceFileLocked(file))
                {
                    lockedSkipped++;
                    continue;
                }

                var folder = Path.GetDirectoryName(file)!;
                var targetPath = Path.Combine(folder, safeStem + Path.GetExtension(file));
                if (string.Equals(targetPath, file, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(targetPath))
                {
                    AppendLog(LogKind.Warning, $"语音改名跳过（目标已存在）：{oldName} → {Path.GetFileName(targetPath)}");
                    continue;
                }

                try
                {
                    File.Move(file, targetPath);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    AppendLog(LogKind.Warning, $"语音改名失败：{oldName}", error);
                    continue;
                }

                // 四处都得跟着换：映射（重启后靠它）、缓存键、原始版、页面按钮。
                UpdateVoiceMapPath(file, targetPath);
                if (string.Equals(
                        chapterCode,
                        _selectedTextToolChapter?.Code,
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(language, VoiceLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    CarryVoiceLoudnessToRenamedFile(file, targetPath, keepOldNameForOtherRows: false);
                }
                // 原始版是按工作文件名存的 —— 改名不跟着搬，以后「还原最初版」
                // 会按新名字去找一个不存在的文件（静默失效）。失败只记日志。
                _voiceOriginalArchive.RenameOriginal(_currentProject, chapterCode, language, file, targetPath);
                _voiceDenoiseCacheService.RenameDenoised(
                    _currentProject, chapterCode, language, file, targetPath);
                AppendLog(LogKind.Info, $"语音改名：{oldName} → {Path.GetFileName(targetPath)}");
                renamed++;
            }

            if (renamed == 0)
            {
                if (lockedSkipped > 0)
                {
                    AppendLog(LogKind.Info, $"文件锁跳过重命名 {lockedSkipped} 个（{chapterCode}/{language}）。");
                }
                return 0;
            }

            _projectTextDataService.WriteVoiceMap(_currentProject, _projectVoiceMapState);

            // 按钮文字就地换（刷新整页会把滚动位置打回顶部）。
            foreach (var (rowId, mappedLanguage, voicePath) in _projectVoiceMapState.EnumeratePaths())
            {
                // 按钮上显示的是**当前语种**的文件名，别的语种改了名不该动它。
                if (!string.Equals(mappedLanguage, language, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (_voiceButtons.TryGetValue(rowId, out var button))
                {
                    UpdateProjectVoiceButton(button, voicePath);
                }
                if (_voicePreviewButtons.TryGetValue(rowId, out var previewButton))
                {
                    UpdateProjectVoicePreviewButton(previewButton, voicePath);
                }
            }

            // 改名不改格式，但目录时间戳键会换；顺手清掉旧的扫描结果。
            InvalidateVoiceFormatScanCache();
            if (lockedSkipped > 0)
            {
                AppendLog(LogKind.Info, $"文件锁跳过重命名 {lockedSkipped} 个（{chapterCode}/{language}）。");
            }
            return renamed;
        }

        /// <summary>
        /// 把当前章、当前语种目录中未被任何行引用的 wav 移入备份目录，返回移动数量。
        /// 按全路径或文件名任一命中即视为被引用。
        /// </summary>
        private int CleanupOrphanVoiceFiles(out string backupFolder)
        {
            backupFolder = string.Empty;
            if (_currentProject is null || _selectedTextToolChapter is null)
            {
                return 0;
            }

            var chapterFolder = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(
                _currentProject, _selectedTextToolChapter.Code, VoiceLanguage);
            if (!Directory.Exists(chapterFolder))
            {
                return 0;
            }

            var referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var referencedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, language, mappedPath) in _projectVoiceMapState.EnumeratePaths())
            {
                // 只跟当前语种比：别的语种的同名文件在这台机器上是另一条语音。
                if (!string.Equals(language, VoiceLanguage, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(mappedPath))
                {
                    continue;
                }

                referencedNames.Add(Path.GetFileName(mappedPath));
                try
                {
                    referencedPaths.Add(Path.GetFullPath(mappedPath));
                }
                catch (Exception)
                {
                    // 路径畸形就只靠文件名兜底，不影响继续扫别的。
                }
            }

            var orphans = Directory
                .EnumerateFiles(chapterFolder, "*.wav", SearchOption.TopDirectoryOnly)
                .Where(file =>
                {
                    var name = Path.GetFileName(file);
                    if (referencedNames.Contains(name))
                    {
                        return false;
                    }

                    try
                    {
                        return !referencedPaths.Contains(Path.GetFullPath(file));
                    }
                    catch (Exception)
                    {
                        // 判断不了就当它被引用 —— 不删。
                        return false;
                    }
                })
                .ToList();

            if (orphans.Count == 0)
            {
                return 0;
            }

            // 备份目录：{项目}/Tools/Backups/VoiceOrphans/{章节}-{时间戳}/
            backupFolder = Path.Combine(
                WorkspacePathUtility.GetProjectVoiceSnapshotFolderPath(_currentProject, "VoiceOrphans"),
                $"{_selectedTextToolChapter.Code}-{DateTime.Now:yyyyMMdd-HHmmss}");

            var moved = 0;
            var lockedSkipped = 0;
            foreach (var orphan in orphans)
            {
                if (IsVoiceFileLocked(orphan))
                {
                    lockedSkipped++;
                    continue;
                }

                try
                {
                    Directory.CreateDirectory(backupFolder);
                    File.Move(orphan, Path.Combine(backupFolder, Path.GetFileName(orphan)));
                    AppendLog(LogKind.Info, $"清理多余语音：{Path.GetFileName(orphan)} → {backupFolder}");
                    moved++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    AppendLog(LogKind.Warning, $"清理多余语音失败：{Path.GetFileName(orphan)}", error);
                }
            }

            if (moved > 0)
            {
                InvalidateVoiceFormatScanCache();
            }
            if (lockedSkipped > 0)
            {
                AppendLog(LogKind.Info, $"文件锁跳过清理孤儿文件 {lockedSkipped} 个（{_selectedTextToolChapter.Code}/{VoiceLanguage}）。");
            }

            return moved;
        }

    }
}
