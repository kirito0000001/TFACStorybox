using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// 右键「检查规范」：只检查当前行的这一条语音（统一格式 + DB 规范），
        /// 不合规时询问是否规整这一条；锁定文件只检查、不规整。
        /// </summary>
        private async Task CheckVoiceFileComplianceAsync(ProjectTextRow row)
        {
            if (_currentProject is null || _selectedTextToolChapter is null || _isVoiceLoudnessBusy)
            {
                return;
            }

            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可检查的语音", "这一行还没有有效的语音文件。");
                return;
            }

            var fileName = Path.GetFileName(voicePath);
            var extensionIsWav = string.Equals(Path.GetExtension(voicePath), ".wav", StringComparison.OrdinalIgnoreCase);
            var formatOk = extensionIsWav && VoiceAudioFormat.IsCanonicalWav(voicePath);
            var ffmpegPath = await ResolveFfmpegPathAsync();
            if (ffmpegPath is null)
            {
                return;
            }

            var preset = VoiceLoudnessPreset.GameDialogue;
            VoiceComplianceItem item;
            _isVoiceLoudnessBusy = true;
            SetVoiceBusyOverlay(true, "正在检查规范…");
            try
            {
                StopProjectVoicePreview();
                var report = await _voiceBatchProcessor.MeasureAsync(
                    ffmpegPath,
                    [voicePath],
                    preset,
                    null,
                    CancellationToken.None);
                item = report.Items[0];
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "检查规范失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"检查语音规范失败：{fileName}");
                return;
            }
            finally
            {
                SetVoiceBusyOverlay(false);
                _isVoiceLoudnessBusy = false;
            }

            _chapterVoiceLoudness[item.FileName] = item;
            SetVoiceNormalizeBlocked(voicePath, false);
            UpdateVoiceDbCells();
            WriteVoiceLoudnessCache(GetCurrentChapterVoiceFiles(), preset);

            var isLocked = IsVoiceFileLocked(voicePath);
            var formatNeedsFix = !formatOk;
            var loudnessNeedsFix = item.Measurement.IsUsable && item.NeedsFix;
            var canNormalize = !isLocked && extensionIsWav && (formatNeedsFix || loudnessNeedsFix);
            var formatText = GetVoiceFormatCheckText(extensionIsWav, formatOk);
            var loudnessText = item.Measurement.IsUsable
                ? $"{item.VerdictText}（{FormatVoiceComplianceMetrics(item)}）"
                : "测不出";

            if (formatOk && item.Measurement.IsUsable && !item.NeedsFix)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "检查规范：符合",
                    $"格式合规；响度 {item.VerdictText}（{FormatVoiceComplianceMetrics(item)}）",
                    logMessage: $"检查语音规范：{fileName}：{formatText}，响度 {loudnessText}");
                return;
            }

            AppendLog(
                LogKind.User,
                $"检查语音规范：{fileName}：{formatText}，响度 {loudnessText}。{preset.Summary}");
            var content = BuildVoiceSingleCheckContent(
                fileName,
                formatOk,
                extensionIsWav,
                item,
                preset,
                isLocked,
                canNormalize);
            if (canNormalize)
            {
                if (await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "检查规范", content, "规整", "取消"))
                {
                    await NormalizeSingleVoiceFileAsync(
                        voicePath,
                        ffmpegPath,
                        formatNeedsFix,
                        loudnessNeedsFix);
                }

                return;
            }

            await ToolboxDialog.ShowAsync(RootGrid.XamlRoot, "检查规范", content);
        }

        /// <summary>规整当前这一条语音：按需补原始版、统一格式并规整响度，不改动其它语音。</summary>
        private async Task NormalizeSingleVoiceFileAsync(
            string voicePath,
            string ffmpegPath,
            bool formatNeedsFix,
            bool loudnessNeedsFix)
        {
            if (_currentProject is not { } project ||
                _selectedTextToolChapter is not { } chapter ||
                _isVoiceLoudnessBusy)
            {
                return;
            }

            if (IsVoiceFileLocked(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "语音文件已锁定", "先解除文件锁，再规整这条语音。");
                return;
            }

            if (!string.Equals(Path.GetExtension(voicePath), ".wav", StringComparison.OrdinalIgnoreCase))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "无法就地规整", "这条语音不是 .wav 文件，请重新设置语音。");
                return;
            }

            if (!File.Exists(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有可规整的语音", "语音文件已经不在了。");
                return;
            }

            formatNeedsFix = formatNeedsFix || !VoiceAudioFormat.IsCanonicalWav(voicePath);
            if (!formatNeedsFix && !loudnessNeedsFix)
            {
                ShowFloatingTip(InfoBarSeverity.Informational, "无需规整", "这条语音已经符合规范。");
                return;
            }

            var fileName = Path.GetFileName(voicePath);
            var chapterCode = chapter.Code;
            var language = VoiceLanguage;
            var preset = VoiceLoudnessPreset.GameDialogue;

            _isVoiceLoudnessBusy = true;
            SetVoiceBusyOverlay(true, "正在规整这条语音…");
            try
            {
                StopProjectVoicePreview();

                if (loudnessNeedsFix)
                {
                    int createdOriginals;
                    try
                    {
                        createdOriginals = await Task.Run(() =>
                            _voiceOriginalArchive.EnsureOriginals(
                                project,
                                chapterCode,
                                language,
                                [voicePath]));
                    }
                    catch (Exception error)
                    {
                        ShowFloatingTip(
                            InfoBarSeverity.Error,
                            "没能建立语音原始版备份",
                            "没有备份就不开始规整。错误详情已复制到剪贴板，并写入 Log。",
                            error,
                            $"建立语音原始版失败：{fileName}");
                        return;
                    }

                    if (createdOriginals > 0)
                    {
                        AppendLog(
                            LogKind.Info,
                            $"为 {fileName} 补存了原始版（{chapterCode}/{language}）。");
                    }
                }

                var converted = false;
                if (formatNeedsFix)
                {
                    SetVoiceBusyOverlay(true, "正在统一格式…");
                    var backupFolder = Path.Combine(
                        WorkspacePathUtility.GetProjectVoiceSnapshotFolderPath(project, "VoiceFormat"),
                        $"{chapterCode}-{language}-{DateTime.Now:yyyyMMdd-HHmmss}");
                    if (!await ConvertVoiceFileToCanonicalAsync(voicePath, backupFolder, ffmpegPath))
                    {
                        ShowFloatingTip(
                            InfoBarSeverity.Error,
                            "统一语音格式失败",
                            "错误详情已写入 Log。");
                        return;
                    }

                    converted = true;
                    WriteVoiceLoudnessCache(GetCurrentChapterVoiceFiles(), preset);
                    InvalidateVoiceFormatScanCache();
                    UpdateVoiceDbCells();
                }

                VoiceNormalizeResult? result = null;
                if (loudnessNeedsFix)
                {
                    SetVoiceBusyOverlay(true, "正在规整响度…");
                    try
                    {
                        result = await _voiceBatchProcessor.NormalizeAsync(
                            ffmpegPath,
                            [voicePath],
                            preset,
                            null,
                            CancellationToken.None,
                            compressFirstFiles: null);
                    }
                    catch (Exception error)
                    {
                        ShowFloatingTip(
                            InfoBarSeverity.Error,
                            "语音响度规整失败",
                            "错误详情已复制到剪贴板，并写入 Log。",
                            error,
                            $"规整语音失败：{fileName}");
                        return;
                    }

                    ApplyVoiceNormalizeResult(result);
                    InvalidateVoiceFormatScanCache();
                    UpdateVoiceNormalizeButtonsState();
                    if (result.Outcomes.Count > 0 &&
                        result.Outcomes[0].Succeeded &&
                        _chapterVoiceLoudness.TryGetValue(fileName, out var updated) &&
                        updated.Measurement.IsUsable &&
                        updated.NeedsFix)
                    {
                        SetVoiceNormalizeBlocked(voicePath, true);
                    }
                }

                var parts = new List<string>();
                if (converted)
                {
                    parts.Add("格式已统一");
                }

                var failed = false;
                if (result is not null)
                {
                    var outcome = result.Outcomes.Count > 0 ? result.Outcomes[0] : null;
                    if (outcome is { Succeeded: true })
                    {
                        parts.Add(result.StillOffCount > 0
                            ? "响度已规整，但仍未进容差（可能受峰值限制）"
                            : "响度已规整");
                    }
                    else
                    {
                        failed = true;
                        parts.Add($"响度规整失败：{outcome?.FailureReason ?? "未知原因"}");
                    }
                }

                var message = string.Join("；", parts) + "。";
                ShowFloatingTip(
                    failed ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                    failed ? "规整未完成" : "规整完成",
                    message,
                    logMessage: $"规整单条语音：{fileName}：{message}");
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "语音规整失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"规整单条语音失败：{fileName}");
            }
            finally
            {
                SetVoiceBusyOverlay(false);
                _isVoiceLoudnessBusy = false;
            }
        }

        private static string GetVoiceFormatCheckText(bool extensionIsWav, bool formatOk) =>
            !extensionIsWav
                ? "格式：不是 .wav 文件（无法就地规整）"
                : formatOk
                    ? "格式：符合统一规格（WAV / 48 kHz / 16 bit）"
                    : "格式：需要统一为 WAV / 48 kHz / 16 bit";

        private static string FormatVoiceComplianceMetrics(VoiceComplianceItem item)
        {
            var measurement = item.Measurement;
            var text = $"{measurement.IntegratedLufs:0.0} LUFS / 真峰值 {measurement.TruePeakDb:0.0} dBTP / LRA {measurement.LoudnessRangeLu:0.0} LU";
            return measurement.Duration is { } duration
                ? $"{text} / 时长 {VoiceLoudnessDisplay.FormatDuration(duration)}"
                : text;
        }

        private static UIElement BuildVoiceSingleCheckContent(
            string fileName,
            bool formatOk,
            bool extensionIsWav,
            VoiceComplianceItem item,
            VoiceLoudnessPreset preset,
            bool isLocked,
            bool canNormalize)
        {
            var muted = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush;
            var caution = Application.Current.Resources["SystemFillColorCautionBrush"] as Brush;
            var panel = new StackPanel
            {
                Spacing = 8,
                MinWidth = 420,
                MaxWidth = 560
            };

            panel.Children.Add(new TextBlock
            {
                Text = fileName,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(new TextBlock
            {
                Text = GetVoiceFormatCheckText(extensionIsWav, formatOk),
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(new TextBlock
            {
                Text = item.Measurement.IsUsable
                    ? $"响度：{item.VerdictText}（{FormatVoiceComplianceMetrics(item)}）"
                    : "响度：测不出（文件可能损坏或为空）",
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(new TextBlock
            {
                Text = preset.Summary,
                FontSize = 12,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap,
                Foreground = muted
            });

            var formatNeedsFix = !formatOk;
            var loudnessNeedsFix = item.Measurement.IsUsable && item.NeedsFix;
            if (canNormalize)
            {
                var actions = formatNeedsFix && loudnessNeedsFix
                    ? "统一格式并规整响度"
                    : formatNeedsFix
                        ? "统一格式"
                        : "规整响度";
                panel.Children.Add(new TextBlock
                {
                    Text = "是否规整这条语音？",
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                });
                panel.Children.Add(new TextBlock
                {
                    Text = $"只会处理这一条：{actions}；其它语音不受影响。",
                    FontSize = 12,
                    Opacity = 0.72,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = muted
                });
                if (!item.Measurement.IsUsable)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "响度当前测不出，本次只能先统一格式；转换后可再次检查规范。",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = caution
                    });
                }
            }
            else if (!extensionIsWav)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "请先把这一行重新设置为 .wav 语音。",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = caution
                });
            }
            else if (isLocked && (formatNeedsFix || loudnessNeedsFix))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "文件已锁定：先解除文件锁，才能规整这条语音。",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = caution
                });
            }
            else if (formatOk && !item.Measurement.IsUsable)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "响度测不出，无法判断规范；请检查文件是否损坏或为空。",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = caution
                });
            }

            return panel;
        }
    }
}
