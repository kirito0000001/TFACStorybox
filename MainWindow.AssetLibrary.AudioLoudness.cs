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

        /// <summary>
        /// 一条音频的判定口径：音乐按响度，音效与环境音按峰值。
        /// 短音效的 LUFS 会被门控吃掉（0.3 秒的钥匙声量出来 −30，听起来并不轻），
        /// 所以音效与长环境音统一用真峰值定标。
        /// </summary>
        private sealed record AudioLevelProfile(
            bool ByLoudness,
            double TargetLufs,
            double LufsTolerance,
            double TargetPeakDbtp,
            double PeakBandDbtp,
            double PeakWarnDbtp,
            double PeakMaxDbtp,
            double LraWarnLu,
            double LraMaxLu,
            double MinimumLufs,
            double NormalizeLufs,
            string TargetText)
        {
            /// <summary>
            /// 缓存的口径签名：目标一变，旧测量整份作废。
            /// 按峰值的类型（音效/环境音）只认"按峰值"这一件事 ——
            /// 换个声音种类不改测量值，不该逼着重测。
            /// </summary>
            public double Signature => ByLoudness ? TargetLufs : 100d;
        }

        private const double SoundEffectAudibilityFloorLufs = -30d;

        /// <summary>规整时把低于可听度底线的长音效补到的目标，比告警线高 2 dB 给限幅器留损耗。</summary>
        private const double SoundEffectNormalizeLufsTarget = -28d;

        /// <summary>
        /// 音效的"可听度底线"按种类区分：峰值目标不同，能接受的 LUFS 也不同。
        /// 这不是把音效统一到同一个响度，只是防止"峰值达标、整体却轻得听不见"。
        /// 返回：告警线、规整补足目标（通常比告警线高 2 dB，给限幅器留损耗）。
        /// </summary>
        private static (double WarnLufs, double NormalizeLufs) SoundEffectLoudnessFloor(
            SoundEffectCategory category) => category switch
        {
            SoundEffectCategory.Impact => (-20d, -18d),
            SoundEffectCategory.Crowd => (-26d, -24d),
            SoundEffectCategory.Movement => (-28d, -26d),
            _ => (-30d, -28d)
        };

        private static AudioLevelProfile ProfileFor(
            AudioAssetKind kind,
            SoundEffectCategory soundCategory = SoundEffectCategory.Normal)
        {
            if (kind == AudioAssetKind.SoundEffect)
            {
                var floors = SoundEffectLoudnessFloor(soundCategory);
                return BuildPeakProfile(
                    SoundEffectCategoryInfo.TargetPeakDbtp(soundCategory),
                    -0.2,
                    floors.WarnLufs,
                    floors.NormalizeLufs);
            }

            if (kind == AudioAssetKind.Ambient)
            {
                return BuildPeakProfile(-5.3, -0.7, SoundEffectAudibilityFloorLufs, SoundEffectNormalizeLufsTarget);
            }

            return new AudioLevelProfile(
                ByLoudness: true, TargetLufs: -12, LufsTolerance: 2,
                TargetPeakDbtp: -1, PeakBandDbtp: 0,
                PeakWarnDbtp: -1.3, PeakMaxDbtp: -0.7,
                LraWarnLu: 7.5, LraMaxLu: 14,
                MinimumLufs: double.NaN,
                NormalizeLufs: double.NaN,
                TargetText: "−12 LUFS");
        }

        /// <summary>
        /// 按峰值定标的口径：目标 ±3 dB 内绿，超过 max 红，其余黄。
        /// 额外带一条"可听度底线"：峰值达标但整体 LUFS 低到听不见时，检查会提示、
        /// 规整会补足到这条线；它不是目标响度，只是防"数字达标、耳朵听不见"。
        /// </summary>
        private static AudioLevelProfile BuildPeakProfile(
            double targetPeakDbtp,
            double maxPeakDbtp,
            double minimumLufs,
            double normalizeLufs) => new(
            ByLoudness: false, TargetLufs: 0, LufsTolerance: 0,
            TargetPeakDbtp: targetPeakDbtp, PeakBandDbtp: 3.0,
            PeakWarnDbtp: targetPeakDbtp + 1.5, PeakMaxDbtp: maxPeakDbtp,
            LraWarnLu: double.NaN, LraMaxLu: double.NaN,
            MinimumLufs: minimumLufs,
            NormalizeLufs: normalizeLufs,
            TargetText: $"峰值 {targetPeakDbtp:0.0} dBTP");

        /// <summary>当前这条音频的口径；换曲目时在 LoadBgmDetailAsync 里跟着 _playingAudioKind 更新。</summary>
        private AudioLevelProfile _audioLevelProfile = ProfileFor(AudioAssetKind.Music);

        /// <summary>当前音效的"声音种类"（BGM/环境音不用）。</summary>
        private SoundEffectCategory _soundEffectCategory = SoundEffectCategory.Normal;

        /// <summary>本会话里手动选择、但缓存尚无条目的声音种类；检查落盘时一并写入缓存。</summary>
        private readonly Dictionary<string, SoundEffectCategory> _soundCategoryOverrides =
            new(StringComparer.OrdinalIgnoreCase);

        private CancellationTokenSource? _bgmDetailCancellation;

        /// <summary>把这一条的格式与响度读出来填进右栏。切换曲目时取消上一次读取。</summary>
        private async Task LoadBgmDetailAsync(string path)
        {
            _bgmDetailCancellation?.Cancel();
            var cancellation = new CancellationTokenSource();
            _bgmDetailCancellation = cancellation;

            var detailWatch = Stopwatch.StartNew();
            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var kindName = AudioAssetService.GetDisplayName(kind);
            var fileName = Path.GetFileName(path);
            if (library is null)
            {
                return;
            }

            ClearBgmDetail();
            SetBgmText(BgmStatusText, "读取文件信息…");
            BgmCheckButton.IsReadOnly = true;
            BgmNormalizeButton.IsReadOnly = true;
            BgmCheckButton.Value = "读取中…";
            BgmNormalizeButton.Label = "规整这一条";
            BgmNormalizeButton.Value = "待检查";
            BgmDeleteButton.Label = "删除";
            BgmDeleteButton.Value = "不可撤销";

            try
            {
                var cacheWatch = Stopwatch.StartNew();
                var (cachedEntry, staleEntry) = await Task.Run(() => LoadLoudnessCacheState(library, kind, path));
                var cacheMilliseconds = cacheWatch.ElapsedMilliseconds;
                cancellation.Token.ThrowIfCancellationRequested();
                if (_playingMusicPath is null || !PathsEqual(_playingMusicPath, path))
                {
                    return;
                }

                var displayedEntry = cachedEntry ?? staleEntry;
                _soundEffectCategory = ResolveSoundCategory(path, displayedEntry?.SoundCategory);
                _audioLevelProfile = ProfileFor(kind, _soundEffectCategory);
                UpdateBgmCategoryRow();
                BgmCheckButton.Label = BgmCheckRowLabel();

                var probeMilliseconds = 0L;
                var skippedProbe = false;
                BgmAudioInfo info;
                if (cachedEntry is not null && TryBuildBgmAudioInfoFromCache(cachedEntry, out var cachedInfo))
                {
                    // 命中新鲜缓存：技术参数也在缓存里，不用再起一次 ffprobe（实测省 120–200 ms）。
                    info = cachedInfo;
                    skippedProbe = true;
                }
                else
                {
                    var probeWatch = Stopwatch.StartNew();
                    info = await ProbeAudioInfoAsync(path, cancellation.Token);
                    probeMilliseconds = probeWatch.ElapsedMilliseconds;
                }

                if (cancellation.IsCancellationRequested ||
                    _playingMusicPath is null ||
                    !PathsEqual(_playingMusicPath, path))
                {
                    return;
                }

                FillBgmTechnicalInfo(info);
                BgmCheckButton.IsReadOnly = false;
                BgmCheckButton.Label = BgmCheckRowLabel();
                BgmCheckButton.Value = "未检查";

                BgmRemarkButton.Label = "重命名";
                BgmRemarkButton.Value = AudioAssetService.BuildCardText(kind, path).Title;
                RefreshBgmRestoreRow(path);

                // 打开详情只读缓存，不自动测量大文件的响度；点检查时才运行 ffmpeg。
                var cached = cachedEntry;
                if (cached is not null)
                {
                    FillBgmLoudness(cached.IntegratedLufs, cached.TruePeakDb, cached.LoudnessRangeLu, cached.DurationSeconds);
                    BgmCheckButton.Label = BgmCheckRowLabel();
                    BgmCheckButton.Value = $"已检查 {cached.CheckedAt:MM-dd}";
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = cached.NormalizedAt is { } normalizedAt
                        ? $"已规整 {normalizedAt:MM-dd}"
                        : $"目标 {_audioLevelProfile.TargetText}";
                    BgmNormalizeButton.IsReadOnly = false;
                    SetBgmText(BgmStatusText, string.Empty);
                }
                else if (staleEntry is not null)
                {
                    FillBgmLoudness(
                        staleEntry.IntegratedLufs,
                        staleEntry.TruePeakDb,
                        staleEntry.LoudnessRangeLu,
                        staleEntry.DurationSeconds,
                        isStale: true);
                    SetBgmText(
                        BgmVerdictText,
                        $"文件内容已变更；以下是上次检查（{staleEntry.CheckedAt:MM-dd}）的结果，仅供参考。");
                    BgmCheckButton.Label = BgmCheckRowLabel();
                    BgmCheckButton.Value = "已变更，重新检查";
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = "先重新检查";
                    BgmNormalizeButton.IsReadOnly = true;
                    SetBgmText(BgmStatusText, "文件在检查之后被改过；重新检查会按当前内容更新记录。");
                }
                else
                {
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = "先检查";
                    BgmNormalizeButton.IsReadOnly = true;
                    SetBgmText(BgmStatusText, string.Empty);
                }

                AppendLog(
                    LogKind.Info,
                    $"[性能] 读取{kindName}详情信息：{fileName} {detailWatch.ElapsedMilliseconds} ms（缓存 {cacheMilliseconds} / 探测 {probeMilliseconds}{(skippedProbe ? "，命中缓存跳过探测" : string.Empty)}）");
            }
            catch (OperationCanceledException)
            {
                // 新请求已接管，放弃本次读取。
            }
            catch (Exception error)
            {
                if (!cancellation.IsCancellationRequested &&
                    _playingMusicPath is not null &&
                    PathsEqual(_playingMusicPath, path))
                {
                    SetBgmText(BgmStatusText, $"读取失败：{error.Message}");
                    // 探测失败后按钮不能一直是只读的，否则这一条永远没法重试。
                    BgmCheckButton.IsReadOnly = false;
                    BgmCheckButton.Label = BgmCheckRowLabel();
                    BgmCheckButton.Value = "读取失败，可重试";
                    BgmNormalizeButton.IsReadOnly = true;
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = "读取失败";
                }

                AppendLog(LogKind.Warning, $"读取音频详情失败：{fileName}", error);
            }
        }

        /// <summary>
        /// 读取打开详情所需的缓存状态：优先取与当前文件指纹匹配的新鲜条目；
        /// 取不到时按指纹对账一次，仍取不到则取同名的上次结果供过期展示。
        /// </summary>
        private (BgmLoudnessCacheEntry? Fresh, BgmLoudnessCacheEntry? Previous) LoadLoudnessCacheState(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            string path)
        {
            var fresh = FindCachedBgmLoudness(library, kind, path);
            if (fresh is null)
            {
                var folderPath = GetAudioFolderPath(library, kind);
                var recovered = BgmLoudnessCacheService.ReconcileFolder(
                    library.Path,
                    AudioAssetService.GetDisplayName(kind),
                    folderPath,
                    AudioAssetService.GetFilePaths(folderPath));
                if (recovered > 0)
                {
                    fresh = FindCachedBgmLoudness(library, kind, path);
                }
            }

            var previous = fresh is null
                ? new BgmLoudnessCacheService().FindPrevious(
                    library.Path,
                    AudioAssetService.GetDisplayName(kind),
                    path)
                : null;
            return (fresh, previous);
        }

        private void FillBgmTechnicalInfo(BgmAudioInfo info)
        {
            BgmInfoFormat.Value = info.Codec ?? "—";
            BgmInfoSampleRate.Value = info.SampleRate > 0 ? $"{info.SampleRate} Hz" : "—";
            BgmInfoBitDepth.Value = info.BitDepth > 0 ? $"{info.BitDepth} bit" : "—";
            BgmInfoChannels.Value = DescribeChannels(info.Channels);
            BgmInfoDuration.Value = info.Duration > TimeSpan.Zero ? FormatDuration(info.Duration) : "—";
            BgmInfoSize.Value = info.FileSize > 0 ? FormatFileSize(info.FileSize) : "—";
            BgmInfoBitRate.Value = info.BitRate > 0 ? $"{info.BitRate / 1000d:0} kbps" : "—";
        }

        /// <summary>
        /// 填响度三件套并按语音 DB 列的规矩染色：
        /// · 综合响度：在容差内＝绿；比目标响＝红（会盖住别人）；比目标轻＝黄（听不见但好救）；
        /// · 真峰值：超过天花板＝红；余量只剩量化带＝黄；其余不染色；
        /// · 响度范围：> 10 LU＝红；> 8 LU＝黄。
        /// 只有响度这一列会整列变绿，另两列刻意不染绿（和语音那边一致的取舍）。
        /// </summary>
        private void FillBgmLoudness(
            double lufs,
            double peak,
            double lra,
            double durationSeconds,
            bool isStale = false)
        {
            // 短音效的积分响度与 LRA 会被门控吃掉（NaN），显示为 "—"。
            BgmInfoLufs.Value = double.IsNaN(lufs) ? "—" : $"{lufs:0.0} LUFS";
            BgmInfoPeak.Value = double.IsNaN(peak) ? "—" : $"{peak:0.0} dBTP";
            BgmInfoLra.Value = double.IsNaN(lra) ? "—" : $"{lra:0.0} LU";
            SetBgmText(BgmVerdictText, isStale ? string.Empty : BuildBgmVerdict(lufs, peak, durationSeconds));

            var success = Application.Current.Resources["SystemFillColorSuccessBrush"] as Brush;
            var critical = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush;
            var caution = Application.Current.Resources["SystemFillColorCautionBrush"] as Brush;
            var normal = Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush;

            var profile = _audioLevelProfile;
            var belowAudibilityFloor = !double.IsNaN(profile.MinimumLufs) &&
                                       durationSeconds >= 1d &&
                                       lufs < profile.MinimumLufs;

            // 响度：只有按响度定标的类型参与判定；按峰值的类型只在长音效低于可听度底线时标黄。
            var delta = lufs - profile.TargetLufs;
            BgmInfoLufs.ValueForeground = !profile.ByLoudness
                ? belowAudibilityFloor ? caution : normal
                : Math.Abs(delta) <= profile.LufsTolerance
                    ? success
                    : delta > 0
                        ? critical
                        : caution;

            // 峰值：音乐守天花板（超一点红、贴边黄）；
            // 音效/环境音看"离目标多远"（±3 dB 内绿，超出一档黄，突破上限红）。
            BgmInfoPeak.ValueForeground = profile.ByLoudness
                ? peak > profile.PeakMaxDbtp
                    ? critical
                    : peak > profile.PeakWarnDbtp
                        ? caution
                        : normal
                : peak > profile.PeakMaxDbtp
                    ? critical
                    : Math.Abs(peak - profile.TargetPeakDbtp) > profile.PeakBandDbtp
                        ? caution
                        : success;

            // 响度范围：音效/环境音不判（NaN 表示这条口径没有 LRA 线）。
            BgmInfoLra.ValueForeground = double.IsNaN(profile.LraMaxLu)
                ? normal
                : lra > profile.LraMaxLu
                    ? critical
                    : lra > profile.LraWarnLu
                        ? caution
                        : normal;

            if (isStale)
            {
                // 旧结果不参与当前判定：不染绿/黄/红，免得看起来像刚检查过。
                BgmInfoLufs.ValueForeground = normal;
                BgmInfoPeak.ValueForeground = normal;
                BgmInfoLra.ValueForeground = normal;
            }
        }

        /// <summary>检查当前音频的响度与真峰值，并把结果写入缓存。</summary>
        private async void BgmCheckButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null || !File.Exists(_playingMusicPath))
            {
                return;
            }

            // 口径与归属在发起时固定：过程里切走时，缓存仍写到原类别，界面只更新仍停留在原处的详情。
            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var path = _playingMusicPath;
            var profile = _audioLevelProfile;
            var soundCategory = _soundEffectCategory;
            var detailRequest = _bgmDetailRequest;
            var displayName = AudioAssetService.GetDisplayName(kind);
            var fileName = Path.GetFileName(path);

            AppendLog(LogKind.User, $"检查{displayName}响度：{fileName}");
            SetBgmBusy(true, "正在检查…");
            ShowGlobalProgress($"检查{displayName}响度", fileName);
            UpdateGlobalProgress("读取文件信息", 0, fileName);
            var progressToken = _globalProgressCancellation?.Token ?? CancellationToken.None;
            var completed = false;
            var previousCheckLabel = BgmCheckButton.Label;
            var previousCheckValue = BgmCheckButton.Value;
            var previousNormalizeLabel = BgmNormalizeButton.Label;
            var previousNormalizeValue = BgmNormalizeButton.Value;
            var previousNormalizeIsReadOnly = BgmNormalizeButton.IsReadOnly;
            BgmCheckButton.IsReadOnly = true;
            BgmNormalizeButton.IsReadOnly = true;
            BgmCheckButton.Label = BgmCheckRowLabel(profile);
            BgmCheckButton.Value = "检查中…";

            try
            {
                var info = await ProbeAudioInfoAsync(path, progressToken);
                UpdateGlobalProgress("分析原始响度", 5, fileName);
                var measurement = await MeasureBgmLoudnessAsync(
                    path,
                    progressToken,
                    info.Duration,
                    ratio => UpdateGlobalProgress(
                        $"分析响度 {ratio * 100:0}%",
                        5 + Math.Clamp(ratio * 90d, 0d, 90d),
                        fileName));
                if (!IsMeasurementUsable(measurement, profile) || measurement is null)
                {
                    AppendLog(LogKind.Warning, $"检查{displayName}响度：{fileName} 测不出电平");
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        BgmCheckButton.Label = BgmCheckRowLabel(profile);
                        BgmCheckButton.Value = "测不出";
                        BgmNormalizeButton.Label = "规整这一条";
                        BgmNormalizeButton.Value = "无法规整";
                        BgmNormalizeButton.IsReadOnly = true;
                        BgmInfoLufs.Value = "—";
                        BgmInfoPeak.Value = "—";
                        BgmInfoLra.Value = "—";
                        SetBgmText(BgmVerdictText, string.Empty);
                        SetBgmText(BgmStatusText, "这条测不出电平（可能是纯静音或文件损坏）。");
                    }

                    CompleteGlobalProgress("测不出电平", fileName);
                    completed = true;
                    await HideGlobalProgressAfterDelayAsync();
                    return;
                }

                UpdateGlobalProgress("更新记录", 97, fileName);
                SaveBgmLoudnessCache(library, kind, profile, soundCategory, path, info, measurement);

                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    FillBgmLoudness(measurement.IntegratedLufs, measurement.TruePeakDb, measurement.LoudnessRangeLu, info.Duration.TotalSeconds);
                    BgmCheckButton.Label = BgmCheckRowLabel(profile);
                    BgmCheckButton.Value = $"已检查 {DateTime.Now:MM-dd}";
                    BgmNormalizeButton.Label = "规整这一条";
                    BgmNormalizeButton.Value = FindCachedBgmLoudness(library, kind, path)?.NormalizedAt is { } lastNormalized
                        ? $"已规整 {lastNormalized:MM-dd}"
                        : $"目标 {profile.TargetText}";
                    BgmNormalizeButton.IsReadOnly = false;
                    SetBgmText(BgmStatusText, string.Empty);
                }

                CompleteGlobalProgress(
                    "检查完成",
                    $"{measurement.IntegratedLufs:0.0} LUFS / {measurement.TruePeakDb:0.0} dBTP");
                completed = true;
                await HideGlobalProgressAfterDelayAsync();
                AppendLog(LogKind.Info,
                    $"检查{displayName}响度：{fileName} = {measurement.IntegratedLufs:0.0} LUFS / "
                    + $"{measurement.TruePeakDb:0.0} dBTP");
            }
            catch (OperationCanceledException)
            {
                AppendLog(LogKind.User, $"已取消检查{displayName}响度：{fileName}");
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(BgmStatusText, "已取消检查（文件未改动）。");
                }
            }
            catch (Exception error)
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(BgmStatusText, $"检查失败：{error.Message}");
                }

                AppendLog(LogKind.Warning, $"检查{displayName}响度失败：{fileName}", error);
            }
            finally
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    BgmCheckButton.IsReadOnly = false;
                    if (!completed)
                    {
                        BgmCheckButton.Label = previousCheckLabel;
                        BgmCheckButton.Value = previousCheckValue;
                        BgmNormalizeButton.Label = previousNormalizeLabel;
                        BgmNormalizeButton.Value = previousNormalizeValue;
                        BgmNormalizeButton.IsReadOnly = previousNormalizeIsReadOnly;
                    }
                }

                SetBgmBusy(false);
                if (!completed)
                {
                    HideGlobalProgress();
                }
            }
        }

        private BgmLoudnessCacheEntry? FindCachedBgmLoudness(string path)
        {
            return _currentAssetLibrary is null
                ? null
                : FindCachedBgmLoudness(_currentAssetLibrary, _playingAudioKind, path);
        }

        private BgmLoudnessCacheEntry? FindCachedBgmLoudness(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            string path)
        {
            var kindName = AudioAssetService.GetDisplayName(kind);
            var service = new BgmLoudnessCacheService();

            // 签名只由音频大类决定，不能用当前 profile：读取缓存发生在 profile 更新之前，
            // 沿用上一条的分类会查不到缓存。
            var signature = ProfileFor(kind).Signature;
            var entry = service.FindFresh(library.Path, kindName, signature, path);
            if (entry is not null)
            {
                return entry;
            }

            // 目标口径调整后，只要文件指纹仍匹配就沿用旧测量，展示时按当前口径重新判定。
            entry = service.FindFreshIgnoringTarget(library.Path, kindName, path);
            if (entry is not null)
            {
                AppendLog(LogKind.Info,
                    $"响度缓存口径与当前目标不同，沿用已有测量：{Path.GetFileName(path)}");
            }

            return entry;
        }

        /// <summary>新鲜缓存里已带完整技术参数时直接用它，省掉打开详情时的一次 ffprobe。</summary>
        private static bool TryBuildBgmAudioInfoFromCache(BgmLoudnessCacheEntry entry, out BgmAudioInfo info)
        {
            info = null!;
            if (string.IsNullOrWhiteSpace(entry.Codec) ||
                entry.SampleRate <= 0 ||
                entry.BitDepth <= 0 ||
                entry.Channels <= 0 ||
                entry.DurationSeconds <= 0 ||
                entry.BitRate <= 0)
            {
                return false;
            }

            info = new BgmAudioInfo(
                entry.Codec,
                entry.SampleRate,
                entry.BitDepth,
                entry.Channels,
                TimeSpan.FromSeconds(entry.DurationSeconds),
                entry.Length,
                entry.BitRate);
            return true;
        }

        private void SaveBgmLoudnessCache(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            AudioLevelProfile profile,
            SoundEffectCategory soundCategory,
            string path,
            BgmAudioInfo info,
            VoiceLoudnessMeasurement measurement,
            bool normalized = false)
        {
            if (!File.Exists(path))
            {
                return;
            }

            var file = new FileInfo(path);
            // 只做"检查"时不要把已有的规整时间抹掉：同一条文件再检查一次，
            // 它"已经规整过"这件事仍然成立；文件被换过则新鲜缓存返回 null。
            var previous = FindCachedBgmLoudness(library, kind, path);
            var kindName = AudioAssetService.GetDisplayName(kind);
            new BgmLoudnessCacheService().Upsert(
                library.Path,
                kindName,
                profile.Signature,
                new BgmLoudnessCacheEntry
                {
                    FileName = Path.GetFileName(path),
                    Length = file.Length,
                    LastWriteUtcTicks = file.LastWriteTimeUtc.Ticks,
                    Codec = info.Codec,
                    SampleRate = info.SampleRate,
                    BitDepth = info.BitDepth,
                    Channels = info.Channels,
                    DurationSeconds = info.Duration.TotalSeconds,
                    BitRate = info.BitRate,
                    IntegratedLufs = measurement.IntegratedLufs,
                    TruePeakDb = measurement.TruePeakDb,
                    LoudnessRangeLu = measurement.LoudnessRangeLu,
                    // 音效种类跟着测量一起落盘，否则下次检查完会把这个选择冲掉。
                    SoundCategory = kind == AudioAssetKind.SoundEffect
                        ? SoundEffectCategoryInfo.DisplayName(soundCategory)
                        : null,
                    NormalizedAt = normalized ? DateTimeOffset.Now : previous?.NormalizedAt,
                    CheckedAt = DateTimeOffset.Now
                });
        }

        private void ClearBgmDetail()
        {
            BgmInfoFormat.Value = "—";
            BgmInfoSampleRate.Value = "—";
            BgmInfoBitDepth.Value = "—";
            BgmInfoChannels.Value = "—";
            BgmInfoDuration.Value = "—";
            BgmInfoSize.Value = "—";
            BgmInfoBitRate.Value = "—";
            BgmInfoLufs.Value = "—";
            BgmInfoPeak.Value = "—";
            BgmInfoLra.Value = "—";
            SetBgmText(BgmVerdictText, string.Empty);

            // 颜色跟着数值一起复位，否则下一条会沿用上一条的红/绿。
            var normal = Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush;
            BgmInfoLufs.ValueForeground = normal;
            BgmInfoPeak.ValueForeground = normal;
            BgmInfoLra.ValueForeground = normal;
        }

        private static string DescribeChannels(int channels) => channels switch
        {
            <= 0 => "—",
            1 => "1（单声道）",
            2 => "2（立体声）",
            6 => "6（5.1 环绕）",
            8 => "8（7.1 环绕）",
            _ => channels.ToString(),
        };

        private string BuildBgmVerdict(double lufs, double peak, double durationSeconds)
        {
            var profile = _audioLevelProfile;

            // 音效 / 环境音：只看峰值；但长音效额外看一条可听度底线。
            if (!profile.ByLoudness)
            {
                var peakDelta = peak - profile.TargetPeakDbtp;
                var peakVerdict = Math.Abs(peakDelta) <= profile.PeakBandDbtp
                    ? $"峰值达标（目标 {profile.TargetPeakDbtp:0.0} dBTP）"
                    : peakDelta > 0
                        ? $"偏响 {peakDelta:0.0} dB，建议规整"
                        : $"偏轻 {-peakDelta:0.0} dB，建议规整";
                if (!double.IsNaN(profile.MinimumLufs) &&
                    durationSeconds >= 1d &&
                    lufs < profile.MinimumLufs)
                {
                    peakVerdict += $"；整体响度偏低（{lufs:0.0} LUFS，低于 {profile.MinimumLufs:0}），建议补响度";
                }

                return peakVerdict;
            }

            var verdicts = new List<string>();
            var delta = lufs - profile.TargetLufs;
            verdicts.Add(Math.Abs(delta) <= 1d
                ? $"响度达标（目标 {profile.TargetLufs:0} LUFS）"
                : delta > 0
                    ? $"偏响 {delta:0.0} dB，建议规整"
                    : $"偏轻 {-delta:0.0} dB，建议规整");

            if (peak > profile.PeakMaxDbtp + VoicePeakTolerance.QuantizationDb)
            {
                verdicts.Add($"真峰 {peak:0.0} dBTP 超过 {profile.PeakMaxDbtp:0} dBTP");
            }

            return string.Join("；", verdicts);
        }

        private async void BgmNormalizeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null || !File.Exists(_playingMusicPath))
            {
                return;
            }

            // 口径与归属在发起时固定：过程里切走时，缓存仍写到原类别，界面只更新仍停留在原处的详情。
            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var path = _playingMusicPath;
            var profile = _audioLevelProfile;
            var soundCategory = _soundEffectCategory;
            var detailRequest = _bgmDetailRequest;
            var displayName = AudioAssetService.GetDisplayName(kind);
            var fileName = Path.GetFileName(path);

            AppendLog(LogKind.User, $"规整{displayName}：{fileName}");
            SetBgmBusy(true, "正在规整…");
            ShowGlobalProgress($"规整{displayName}", fileName);
            UpdateGlobalProgress("读取文件信息", 0, fileName);
            var progressToken = _globalProgressCancellation?.Token ?? CancellationToken.None;
            var completed = false;
            var contentWritten = false;
            var previousCheckLabel = BgmCheckButton.Label;
            var previousCheckValue = BgmCheckButton.Value;
            var previousNormalizeLabel = BgmNormalizeButton.Label;
            var previousNormalizeValue = BgmNormalizeButton.Value;
            var previousNormalizeIsReadOnly = BgmNormalizeButton.IsReadOnly;
            BgmCheckButton.IsReadOnly = true;
            BgmNormalizeButton.IsReadOnly = true;
            BgmNormalizeButton.Label = "规整这一条";
            BgmNormalizeButton.Value = "规整中…";
            SetBgmText(BgmStatusText, string.Empty);

            string? tempFolder = null;
            try
            {
                // 规整前必须有一条可信的测量：缓存里有就用缓存，没有就现量一次。
                var info = await ProbeAudioInfoAsync(path, progressToken);
                var measurement = FindCachedBgmLoudness(library, kind, path) is { } cached
                    ? new VoiceLoudnessMeasurement(cached.IntegratedLufs, cached.TruePeakDb, cached.LoudnessRangeLu)
                    : await MeasureBgmLoudnessAsync(
                        path,
                        progressToken,
                        info.Duration,
                        ratio => UpdateGlobalProgress(
                            $"分析原始响度 {ratio * 100:0}%",
                            5 + Math.Clamp(ratio * 50d, 0d, 50d),
                            fileName));

                if (!IsMeasurementUsable(measurement, profile) || measurement is null)
                {
                    AppendLog(LogKind.Warning, $"规整{displayName}：{fileName} 测不出电平，已跳过");
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        SetBgmText(BgmStatusText, "测不出电平，已跳过（文件未改动）。");
                    }

                    return;
                }

                UpdateGlobalProgress("写入规整结果", 55, fileName);
                // 音乐按响度对齐；音效/环境音按峰值对齐（LUFS 对短音效没有意义）。
                var gain = profile.ByLoudness
                    ? profile.TargetLufs - measurement.IntegratedLufs
                    : profile.TargetPeakDbtp - measurement.TruePeakDb;

                // 峰值达标但整体低到听不见时，只按峰值算增益会变成"再压一点"，越规整越轻。
                // 长音效（>=1 秒）低于可听度底线时，至少补到这条底线；峰值仍由限幅器守住。
                var audibilityFloorApplied = false;
                var normalizeLufsFloor = profile.NormalizeLufs;
                if (!profile.ByLoudness &&
                    info.Duration.TotalSeconds >= 1d &&
                    !double.IsNaN(normalizeLufsFloor) &&
                    measurement.IntegratedLufs < profile.MinimumLufs)
                {
                    var floorGain = normalizeLufsFloor - measurement.IntegratedLufs;
                    if (floorGain > gain)
                    {
                        gain = floorGain;
                        audibilityFloorApplied = true;
                    }
                }
                // 临时文件放工作区私有临时目录：放素材目录里时它会匹配 *.wav，残留会被当成音频素材。
                tempFolder = CreateOperationTempFolder("AudioNormalize");
                var filter = "volume=" + gain.ToString("0.00", CultureInfo.InvariantCulture)
                    + "dB,alimiter=limit=" + GetLimiterLimit(profile).ToString("0.000", CultureInfo.InvariantCulture)
                    + ":attack=12:release=50:level=false";
                var tempPath = await RunAudioFilterAsync(
                    path,
                    filter,
                    info.Duration,
                    GetPcmCodec(info),
                    tempFolder,
                    fileName,
                    "写入规整结果",
                    55,
                    35,
                    progressToken);
                if (tempPath is null)
                {
                    AppendLog(LogKind.Warning, $"规整{displayName}：{fileName} 没有产出有效文件");
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        SetBgmText(BgmStatusText, "规整失败：没有产出有效文件（原文件未改动）。");
                    }

                    return;
                }

                // 播放器可能正拿着这个文件（Windows 会拒绝覆盖），先松手再写。
                // 已经切到别的曲目时不要动现在这个播放器，它放的不是本次操作的文件。
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    ReleaseBgmPlayerSource();
                }

                if (!await Task.Run(() => BackupBgmOriginal(library, kind, path)))
                {
                    // 备份失败还继续覆盖，就等于第一次规整就没有退路。
                    TryDeleteFile(tempPath);
                    AppendLog(LogKind.Warning, $"规整{displayName}：{fileName} 备份初始文件失败，已中止");
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        SetBgmText(BgmStatusText, "备份初始文件失败，已中止（原文件未改动）。");
                    }

                    return;
                }

                // 临时目录与素材库可能不在同一个盘：Copy + Delete 比直接 File.Move 稳。
                await Task.Run(() => File.Copy(tempPath, path, overwrite: true));
                contentWritten = true;
                new BgmLoudnessCacheService().Remove(library.Path, displayName, fileName);
                TryDeleteFile(tempPath);
                AppendLog(LogKind.Info,
                    $"{displayName}规整：{fileName} "
                    + $"{measurement.IntegratedLufs:0.0} LUFS / {measurement.TruePeakDb:0.0} dBTP → "
                    + $"目标 {profile.TargetText}（增益 {gain:+0.0;-0.0} dB"
                    + (audibilityFloorApplied ? $"，补可听度至 {normalizeLufsFloor:0} LUFS" : string.Empty)
                    + "）");

                UpdateGlobalProgress("复测规整结果", 90, fileName);
                // 写回后必须复量：旧数字对应的已经不是这个文件了，缓存也要跟着刷新。
                var afterInfo = await ProbeAudioInfoAsync(path, progressToken);
                var after = await MeasureBgmLoudnessAsync(
                    path,
                    progressToken,
                    afterInfo.Duration,
                        ratio => UpdateGlobalProgress(
                            $"复测规整结果 {ratio * 100:0}%",
                            90 + Math.Clamp(ratio * 9d, 0d, 9d),
                            fileName));
                if (IsMeasurementUsable(after, profile) && after is not null)
                {
                    UpdateGlobalProgress("更新记录", 99, fileName);
                    SaveBgmLoudnessCache(library, kind, profile, soundCategory, path, afterInfo, after, normalized: true);
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        FillBgmLoudness(after.IntegratedLufs, after.TruePeakDb, after.LoudnessRangeLu, afterInfo.Duration.TotalSeconds);
                        FillBgmTechnicalInfo(afterInfo);
                        BgmCheckButton.Label = BgmCheckRowLabel(profile);
                        BgmCheckButton.Value = $"已检查 {DateTime.Now:MM-dd}";
                        BgmNormalizeButton.Label = "规整这一条";
                        BgmNormalizeButton.Value = $"已规整 {DateTime.Now:MM-dd}";
                        BgmNormalizeButton.IsReadOnly = false;
                        RefreshBgmRestoreRow(path);
                    }
                }
                else
                {
                    if (IsSameBgmDetail(library, kind, path, detailRequest))
                    {
                        BgmCheckButton.Label = BgmCheckRowLabel(profile);
                        BgmCheckButton.Value = "复量失败，需重查";
                        BgmNormalizeButton.Label = "规整这一条";
                        BgmNormalizeButton.Value = "先检查";
                        BgmNormalizeButton.IsReadOnly = true;
                    }
                }

                CompleteGlobalProgress(
                    "规整完成",
                    after is { IsUsable: true } ? $"{after.IntegratedLufs:0.0} LUFS / {after.TruePeakDb:0.0} dBTP" : null);
                completed = true;
                await HideGlobalProgressAfterDelayAsync();
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    await ReloadBgmPlayerSourceAsync(path);
                }

                ShowFloatingTip(InfoBarSeverity.Success, "已规整这一条", fileName);
            }
            catch (OperationCanceledException)
            {
                AppendLog(
                    LogKind.User,
                    contentWritten
                        ? $"已取消规整{displayName}：{fileName}（新文件已写入，尚未复测）"
                        : $"已取消规整{displayName}：{fileName}（原文件未改动）");
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(
                        BgmStatusText,
                        contentWritten
                            ? "已取消规整：新文件已写入，但复测未完成，请重新检查。"
                            : "已取消规整（原文件未改动）。");
                }
            }
            catch (Exception error)
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(
                        BgmStatusText,
                        contentWritten
                            ? $"规整已写入，但后续步骤失败：{error.Message}"
                            : $"规整失败：{error.Message}");
                }

                AppendLog(LogKind.Warning, $"规整{displayName}失败：{fileName}", error);
            }
            finally
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    BgmCheckButton.IsReadOnly = false;
                    if (!completed)
                    {
                        if (contentWritten)
                        {
                            BgmCheckButton.Label = BgmCheckRowLabel(profile);
                            BgmCheckButton.Value = "需重新检查";
                            BgmNormalizeButton.Label = "规整这一条";
                            BgmNormalizeButton.Value = "先检查";
                            BgmNormalizeButton.IsReadOnly = true;
                        }
                        else
                        {
                            BgmCheckButton.Label = previousCheckLabel;
                            BgmCheckButton.Value = previousCheckValue;
                            BgmNormalizeButton.Label = previousNormalizeLabel;
                            BgmNormalizeButton.Value = previousNormalizeValue;
                            BgmNormalizeButton.IsReadOnly = previousNormalizeIsReadOnly;
                        }
                    }
                }

                SetBgmBusy(false);
                if (!completed)
                {
                    HideGlobalProgress();
                }

                DeleteOperationTempFolder(tempFolder, "音频规整");
            }
        }

        /// <summary>检查行的标签：音乐说「DB 规范」是因为按响度判；按峰值的类别说「检查峰值」。</summary>
        private string BgmCheckRowLabel()
            => BgmCheckRowLabel(_audioLevelProfile);

        private static string BgmCheckRowLabel(AudioLevelProfile profile)
            => profile.ByLoudness ? "检查DB规范" : "检查峰值";

        /// <summary>种类优先级：本次手动选过的 &gt; 缓存里存的 &gt; 普通。</summary>
        private SoundEffectCategory ResolveSoundCategory(string path, string? stored)
            => _soundCategoryOverrides.TryGetValue(path, out var picked)
                ? picked
                : SoundEffectCategoryInfo.Parse(stored);

        /// <summary>换完声音种类只局部刷新：更新口径、颜色、判定与按钮文案，避免整页重载闪烁。</summary>
        private void ApplySoundCategoryToDetail()
        {
            _audioLevelProfile = ProfileFor(_playingAudioKind, _soundEffectCategory);
            UpdateBgmCategoryRow();

            if (_playingMusicPath is null)
            {
                return;
            }

            var cached = FindCachedBgmLoudness(_playingMusicPath);
            if (cached is not null)
            {
                FillBgmLoudness(cached.IntegratedLufs, cached.TruePeakDb, cached.LoudnessRangeLu, cached.DurationSeconds);
            }

            BgmNormalizeButton.Value = cached?.NormalizedAt is { } normalizedAt
                ? $"已规整 {normalizedAt:MM-dd}"
                : $"目标 {_audioLevelProfile.TargetText}";
        }

        /// <summary>
        /// 这次测量够不够用：按响度的类型要求 LUFS 有效，按峰值的类型只要求峰值有效。
        /// 短音效的积分响度天然量不出来（门控），不能因此判成"测不出"。
        /// </summary>
        private bool IsMeasurementUsable(VoiceLoudnessMeasurement? measurement)
            => IsMeasurementUsable(measurement, _audioLevelProfile);

        private static bool IsMeasurementUsable(
            VoiceLoudnessMeasurement? measurement,
            AudioLevelProfile profile)
            => measurement is not null
               && (profile.ByLoudness ? measurement.IsUsable : measurement.HasPeak);

        /// <summary>「声音种类」只在特殊音效里出现；BGM 与环境音没有这个维度。</summary>
        private void UpdateBgmCategoryRow()
        {
            var isSoundEffect = _playingAudioKind == AudioAssetKind.SoundEffect;
            BgmCategoryButton.Visibility = isSoundEffect ? Visibility.Visible : Visibility.Collapsed;
            if (!isSoundEffect)
            {
                return;
            }

            BgmCategoryButton.Label = "声音种类";
            BgmCategoryButton.Value = SoundEffectCategoryInfo.DisplayName(_soundEffectCategory);
        }

        private async void BgmCategoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingAudioKind != AudioAssetKind.SoundEffect || _playingMusicPath is null)
            {
                return;
            }

            var names = SoundEffectCategoryInfo.All
                .Select(SoundEffectCategoryInfo.DisplayName)
                .ToList();
            var summaries = SoundEffectCategoryInfo.All
                .Select(SoundEffectCategoryInfo.Examples)
                .ToList();
            var selectedIndex = await ShowSingleChoiceListAsync(
                "声音种类",
                names,
                summaries,
                Math.Max(0, names.IndexOf(SoundEffectCategoryInfo.DisplayName(_soundEffectCategory))));
            if (selectedIndex is not int index || index >= SoundEffectCategoryInfo.All.Length)
            {
                return;
            }

            var previous = _soundEffectCategory;
            var chosen = SoundEffectCategoryInfo.All[index];
            _soundEffectCategory = chosen;

            if (_currentAssetLibrary is not null)
            {
                var kindName = AudioAssetService.GetDisplayName(_playingAudioKind);
                new BgmLoudnessCacheService().SetCategory(
                    _currentAssetLibrary.Path,
                    kindName,
                    _playingMusicPath,
                    SoundEffectCategoryInfo.DisplayName(chosen));
            }

            // 缓存里可能还没有条目（还没检查过），先记在会话里，保证立刻生效；
            // 等"检查"落盘时会连同种类一起写进缓存（SaveBgmLoudnessCache）。
            _soundCategoryOverrides[_playingMusicPath] = chosen;

            // 只改口径与文案，不整页重载 —— 重载会闪。
            ApplySoundCategoryToDetail();
            AppendLog(LogKind.User,
                $"音效种类：{Path.GetFileName(_playingMusicPath)} "
                + $"{SoundEffectCategoryInfo.DisplayName(previous)} → {SoundEffectCategoryInfo.DisplayName(chosen)}");
        }
    }
}
