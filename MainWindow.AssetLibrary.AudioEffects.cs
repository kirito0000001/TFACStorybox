using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {

        /// <summary>声效模拟预设：写入前备份初始文件，处理后删除旧响度缓存。</summary>
        private sealed record AudioEffectPreset(
            string Group,
            string Label,
            string Summary,
            string FilterTemplate);

        /// <summary>
        /// 声效模拟预设。空间类用 aecho，回忆类用低通/高通 + 短尾，变声类用
        /// asetrate + atempo（这个 ffmpeg 没编 rubberband）。{rate125}/{rate085}
        /// 会在应用时按源采样率替换；限幅器统一在末尾追加。
        /// </summary>
        private static readonly IReadOnlyList<AudioEffectPreset> AudioEffectPresets =
        [
            new("空间", "近场反射", "24 ms，很紧的墙面反射，适合脚步、布料。", "aecho=0.85:0.9:24:0.22"),
            new("空间", "房间回声", "60 ms，普通小房间，最通用。", "aecho=0.8:0.88:60:0.35"),
            new("空间", "大厅回声", "160 / 320 ms 两次反射，适合大厅、空旷场景。", "aecho=0.8:0.88:160|320:0.38|0.2"),
            new("空间", "隧道回声", "90 / 180 / 360 ms 多次拖尾，适合隧道、走廊。", "aecho=0.8:0.9:90|180|360:0.4|0.25|0.12"),
            new("空间", "拍击延迟", "90 ms 单次短反射，人声更贴墙。", "aecho=0.9:0.9:90:0.18"),
            new("空间", "教堂长尾", "300 / 600 ms 长反射，适合回忆、空灵段落。", "aecho=0.8:0.9:300|600:0.3|0.15"),
            new("回忆", "回忆模糊", "低通 2.2 kHz + 180 Hz 以下切掉，再垫一层短尾。", "lowpass=f=2200,highpass=f=180,aecho=0.8:0.9:140|280:0.3|0.18"),
            new("回忆", "旧磁带", "高频压到 3.5 kHz，留一点 40 ms 反射。", "lowpass=f=3500,highpass=f=120,aecho=0.9:0.9:40:0.12"),
            new("场景", "水下", "低通 700 Hz + 轻微颤动 + 短尾，闷且晃。", "lowpass=f=700,highpass=f=80,vibrato=f=3.5:d=0.25,aecho=0.8:0.9:80:0.2"),
            new("场景", "电话 / 广播", "350–3200 Hz 带通，窄而薄。", "highpass=f=350,lowpass=f=3200,volume=0.9"),
            new("场景", "破喇叭", "500–4000 Hz 带通 + 软削波，粗糙失真。", "highpass=f=500,lowpass=f=4000,asoftclip=type=tanh"),
            new("变声", "夹子音", "升调约 25%，保持原时长；会连共振峰一起变。", "asetrate={rate125},atempo=0.8333,aresample=48000"),
            new("变声", "低音", "降调约 15%，保持原时长。", "asetrate={rate085},atempo=1.1765,aresample=48000"),
            new("变声", "幽灵双声", "双延迟合唱 + 短尾，声音发虚。", "chorus=0.6:0.9:50|60:0.4|0.32:0.25|0.3:0.5|0.5,aecho=0.8:0.9:120:0.2"),
            new("变声", "8-bit", "8 bit 量化 + lo-fi 混合。", "acrusher=bits=8:mix=0.6:mode=log")
        ];

        /// <summary>单选列表弹窗：列表直接展开，底部说明当前项。返回选中下标，取消返回 null。</summary>
        private async Task<int?> ShowSingleChoiceListAsync(
            string title,
            IReadOnlyList<string> options,
            IReadOnlyList<string> summaries,
            int selectedIndex)
        {
            var list = new ListView
            {
                ItemsSource = options,
                SelectionMode = ListViewSelectionMode.Single,
                SelectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, options.Count - 1)),
                MinWidth = 420,
                MaxHeight = 380,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var summary = new TextBlock
            {
                Text = summaries.Count == 0
                    ? string.Empty
                    : summaries[Math.Clamp(selectedIndex, 0, summaries.Count - 1)],
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTipService.SetToolTip(summary, summary.Text);
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedIndex >= 0 && list.SelectedIndex < summaries.Count)
                {
                    summary.Text = summaries[list.SelectedIndex];
                    ToolTipService.SetToolTip(summary, summary.Text);
                }
            };

            var applied = await ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                title,
                ToolboxDialog.BuildForm(list, summary),
                "确定",
                "取消");
            return applied && list.SelectedIndex >= 0 ? list.SelectedIndex : null;
        }

        private async Task<AudioEffectPreset?> PickAudioEffectPresetAsync()
        {
            var names = AudioEffectPresets
                .Select(preset => $"{preset.Group} · {preset.Label}")
                .ToList();
            var summaries = AudioEffectPresets
                .Select(preset => preset.Summary)
                .ToList();
            var defaultIndex = Math.Max(0, AudioEffectPresets
                .Select((preset, index) => (preset, index))
                .FirstOrDefault(item => item.preset.Label == "房间回声").index);
            var selectedIndex = await ShowSingleChoiceListAsync(
                "声效模拟", names, summaries, defaultIndex);
            return selectedIndex is { } index && index < AudioEffectPresets.Count
                ? AudioEffectPresets[index]
                : null;
        }

        private async void BgmEchoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null || !File.Exists(_playingMusicPath))
            {
                return;
            }

            var preset = await PickAudioEffectPresetAsync();
            if (preset is null)
            {
                return;
            }

            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var path = _playingMusicPath;
            var profile = _audioLevelProfile;
            var detailRequest = _bgmDetailRequest;
            var displayName = AudioAssetService.GetDisplayName(kind);
            var fileName = Path.GetFileName(path);
            var tempFolder = CreateOperationTempFolder("AudioPostProcess");
            AppendLog(LogKind.User, $"开始音频后处理（{preset.Label}）：{fileName}");
            SetBgmBusy(true, $"正在应用{preset.Label}…");
            ShowGlobalProgress("音频后处理", fileName);
            UpdateGlobalProgress("读取文件信息", 0, fileName);
            var progressToken = _globalProgressCancellation?.Token ?? CancellationToken.None;
            BgmEchoButton.IsReadOnly = true;
            try
            {
                var info = await ProbeAudioInfoAsync(path, progressToken);

                // 回声/变声都可能把峰值顶高：按当前口径的峰值目标压住，避免新增削波。
                var filterSpec = preset.FilterTemplate
                    .Replace("{rate125}", Math.Round(info.SampleRate * 1.25)
                        .ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    .Replace("{rate085}", Math.Round(info.SampleRate * 0.85)
                        .ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                var filter = filterSpec
                    + ",alimiter=limit="
                    + GetLimiterLimit(profile).ToString("0.000", CultureInfo.InvariantCulture)
                    + ":attack=5:release=50:level=false";

                UpdateGlobalProgress("写入后处理结果", 25, fileName);
                var tempPath = await RunAudioFilterAsync(
                    path,
                    filter,
                    info.Duration,
                    GetPcmCodec(info),
                    tempFolder,
                    fileName,
                    "写入后处理结果",
                    25,
                    55,
                    progressToken);
                if (tempPath is null)
                {
                    AppendLog(LogKind.Warning, $"音频后处理（{preset.Label}）：{fileName} 没有产出有效文件");
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        SetBgmText(BgmStatusText, "后处理失败：没有产出有效文件（原文件未改动）。");
                    }

                    CompleteGlobalProgress("后处理失败", fileName);
                    return;
                }

                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    ReleaseBgmPlayerSource();
                }

                if (!await Task.Run(() => BackupBgmOriginal(library, kind, path)))
                {
                    AppendLog(LogKind.Warning, $"音频后处理（{preset.Label}）：{fileName} 备份初始文件失败，已中止");
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        SetBgmText(BgmStatusText, "备份初始文件失败，已中止（原文件未改动）。");
                    }

                    CompleteGlobalProgress("备份失败", fileName);
                    return;
                }

                await Task.Run(() => File.Copy(tempPath, path, overwrite: true));
                new BgmLoudnessCacheService().Remove(library.Path, displayName, fileName);
                AppendLog(LogKind.User, $"音频后处理完成（{preset.Label}）：{fileName}");

                TouchAssetLibraryLastEditedAt(library);
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
                CompleteGlobalProgress("后处理完成", fileName);

                if (!IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    return;
                }

                // 重开详情页把卡片区重新藏回去，并读取新文件的内容与响度状态。
                await RefreshBgmDetailWithoutPushAsync(path, kind);
                if (IsSameBgmDetail(library, kind, path, _bgmDetailRequest))
                {
                    SetBgmText(BgmStatusText, $"已添加{preset.Label}；内容变了，建议重新检查响度。");
                }
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "音频后处理失败",
                    fileName,
                    error,
                    $"音频后处理失败：{fileName}");
                CompleteGlobalProgress("后处理失败", fileName);
            }
            finally
            {
                BgmEchoButton.IsReadOnly = false;
                SetBgmBusy(false);
                await HideGlobalProgressAfterDelayAsync();
                DeleteOperationTempFolder(tempFolder, "音频后处理");
            }
        }
    }
}
