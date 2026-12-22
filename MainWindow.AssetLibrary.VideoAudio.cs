using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Playback;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private static readonly AudioLevelProfile VideoAudioLevelProfile = ProfileFor(AudioAssetKind.Music);

    private double _videoAudioLufs = double.NaN;
    private double _videoAudioPeak = double.NaN;
    private double _videoAudioLra = double.NaN;

    private void ClearVideoAudioMeasurement()
    {
        _videoAudioLufs = double.NaN;
        _videoAudioPeak = double.NaN;
        _videoAudioLra = double.NaN;
        VideoAudioLufs.Value = "—";
        VideoAudioPeak.Value = "—";
        VideoAudioLra.Value = "—";
        VideoAudioLufs.ValueForeground = null;
        VideoAudioPeak.ValueForeground = null;
        VideoAudioLra.ValueForeground = null;
        VideoAudioNormalizeButton.IsReadOnly = true;
    }

    private void ResetVideoAudioCompliance(AssetLibraryInfo library, string? audioPath, bool hasAudioStream)
    {
        ClearVideoAudioMeasurement();
        SetBgmText(VideoAudioStatusText, string.Empty);
        var hasAudio = audioPath is not null && File.Exists(audioPath);
        RefreshVideoInfoAudioText(audioPath, hasAudioStream);
        VideoAudioCheckButton.IsReadOnly = !hasAudio;
        VideoAudioNormalizeButton.IsReadOnly = true;
        // 合规操作看的是**抽出来的 WAV**，不是视频里还有没有音轨：
        // 规整之后视频本来就是静音的，但 WAV 还在，这时检查/规整必须可用。
        if (hasAudio)
        {
            VideoAudioCheckButton.Value = "未检查";
            VideoAudioNormalizeButton.Value = "待检查";
        }
        else if (!hasAudioStream)
        {
            VideoAudioCheckButton.Value = "没有音轨";
            VideoAudioNormalizeButton.Value = "没有音轨";
        }
        else
        {
            VideoAudioCheckButton.Value = "未抽取";
            VideoAudioNormalizeButton.Value = "未抽取";
        }

        RefreshVideoAudioRestoreRow(library, audioPath);
    }

    private void RefreshVideoInfoAudioText(string? audioPath, bool hasAudioStream)
    {
        VideoInfoAudio.Value = audioPath is not null && File.Exists(audioPath)
            ? $"已抽取（{FormatFileSize(new FileInfo(audioPath).Length)}）"
            : hasAudioStream ? "未抽取（点「规整格式」）" : "没有音轨";
    }

    private void RefreshVideoAudioRestoreRow(AssetLibraryInfo library, string? audioPath)
    {
        var backup = audioPath is null ? null : GetVideoAudioOriginalPath(library, audioPath);
        var canRestore = backup is not null && File.Exists(backup);
        VideoAudioRestoreButton.IsReadOnly = !canRestore;
        VideoAudioRestoreButton.Value = canRestore ? "可还原" : "无原始音轨";
    }

    /// <summary>
    /// 视频音轨的响度三件套，染色规则和 BGM 的「响度」卡完全一致：
    /// · 综合响度：容差内＝绿；比目标响＝红；比目标轻＝黄；
    /// · 真峰值：超过天花板＝红；只剩量化余量＝黄；其余不染色；
    /// · 响度范围：> 上限＝红；> 警告线＝黄。
    /// 底部状态栏写的是**响度规范推荐**（和 BGM 的 verdict 同一句）。
    /// </summary>
    private void FillVideoAudioLoudness(double lufs, double peak, double lra)
    {
        VideoAudioLufs.Value = double.IsNaN(lufs) ? "—" : $"{lufs:0.0} LUFS";
        VideoAudioPeak.Value = double.IsNaN(peak) ? "—" : $"{peak:0.0} dBTP";
        VideoAudioLra.Value = double.IsNaN(lra) ? "—" : $"{lra:0.0} LU";
        SetBgmText(VideoAudioStatusText, BuildBgmVerdict(lufs, peak, 0d));

        var success = Application.Current.Resources["SystemFillColorSuccessBrush"] as Brush;
        var critical = Application.Current.Resources["SystemFillColorCriticalBrush"] as Brush;
        var caution = Application.Current.Resources["SystemFillColorCautionBrush"] as Brush;
        var normal = Application.Current.Resources["TextFillColorPrimaryBrush"] as Brush;
        var profile = _audioLevelProfile;

        var delta = lufs - profile.TargetLufs;
        VideoAudioLufs.ValueForeground = !profile.ByLoudness
            ? normal
            : Math.Abs(delta) <= profile.LufsTolerance
                ? success
                : delta > 0
                    ? critical
                    : caution;

        VideoAudioPeak.ValueForeground = profile.ByLoudness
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

        VideoAudioLra.ValueForeground = double.IsNaN(profile.LraMaxLu)
            ? normal
            : lra > profile.LraMaxLu
                ? critical
                : lra > profile.LraWarnLu
                    ? caution
                    : normal;
    }

    private static BgmLoudnessCacheEntry? FindCachedVideoAudioLoudness(
        AssetLibraryInfo library,
        string? audioPath)
    {
        return audioPath is null
            ? null
            : new BgmLoudnessCacheService().FindFresh(
                library.Path, VideoAssetService.AudioTrackCacheKind, VideoAudioLevelProfile.TargetLufs, audioPath);
    }

    private void ApplyCachedVideoAudioCompliance(AssetLibraryInfo library, string? audioPath)
    {
        var cached = FindCachedVideoAudioLoudness(library, audioPath);
        if (cached is null)
        {
            return;
        }

        _videoAudioLufs = cached.IntegratedLufs;
        _videoAudioPeak = cached.TruePeakDb;
        _videoAudioLra = cached.LoudnessRangeLu;
        FillVideoAudioLoudness(_videoAudioLufs, _videoAudioPeak, _videoAudioLra);
        VideoAudioCheckButton.Value = $"已检查 {cached.CheckedAt:MM-dd}";
        VideoAudioNormalizeButton.Value = cached.NormalizedAt is { } normalizedAt
            ? $"已规整 {normalizedAt:MM-dd}"
            : $"目标 {VideoAudioLevelProfile.TargetText}";
        VideoAudioNormalizeButton.IsReadOnly = false;
        RefreshVideoAudioRestoreRow(library, audioPath);
    }

    private void SaveVideoAudioLoudnessCache(
        AssetLibraryInfo library,
        string audioPath,
        BgmAudioInfo info,
        VoiceLoudnessMeasurement measurement,
        DateTimeOffset? normalizedAt)
    {
        if (!File.Exists(audioPath))
        {
            return;
        }

        try
        {
            var file = new FileInfo(audioPath);
            new BgmLoudnessCacheService().Upsert(
                library.Path,
                VideoAssetService.AudioTrackCacheKind,
                VideoAudioLevelProfile.TargetLufs,
                new BgmLoudnessCacheEntry
                {
                    FileName = Path.GetFileName(audioPath),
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
                    CheckedAt = DateTimeOffset.Now,
                    NormalizedAt = normalizedAt
                });
        }
        catch (Exception error)
        {
            ToolboxLog.Warn($"保存视频音轨响度缓存失败：{audioPath}", error);
        }
    }

    private async void VideoAudioCheckButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckVideoAudioAsync();
    }

    private async Task CheckVideoAudioAsync()
    {
        var library = _currentAssetLibrary;
        var videoPath = _playingVideoPath;
        if (library is null || videoPath is null)
        {
            return;
        }

        var detailRequest = _videoDetailRequest;
        var navigationVersion = _assetLibraryNavigationVersion;
        var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(library), videoPath);
        bool IsCurrent() => IsSameVideoDetail(library, videoPath, detailRequest, navigationVersion);
        if (!File.Exists(audioPath))
        {
            if (IsCurrent())
            {
                SetBgmText(VideoAudioStatusText, "这条视频没有抽出的音轨。");
            }

            return;
        }

        var fileName = Path.GetFileName(audioPath);
        var previousCheckValue = VideoAudioCheckButton.Value;
        var previousCheckReadOnly = VideoAudioCheckButton.IsReadOnly;
        var previousNormalizeValue = VideoAudioNormalizeButton.Value;
        var previousNormalizeReadOnly = VideoAudioNormalizeButton.IsReadOnly;
        AppendLog(LogKind.User, $"检查视频音轨：{fileName}");
        SetVoiceBusyOverlay(true, "正在检查视频音轨…");
        ShowGlobalProgress("检查视频音轨", fileName);
        UpdateGlobalProgress("读取文件信息", 0, fileName);
        var progressToken = GetGlobalProgressCancellationToken();
        var completed = false;
        if (IsCurrent())
        {
            VideoAudioCheckButton.Value = "检查中…";
            VideoAudioNormalizeButton.Value = "检查中…";
        }

        try
        {
            var info = await ProbeAudioInfoAsync(audioPath, progressToken);
            UpdateGlobalProgress("分析响度", 5, fileName);
            var measurement = await MeasureBgmLoudnessAsync(
                audioPath,
                progressToken,
                info.Duration,
                ratio => UpdateGlobalProgress(
                    $"分析响度 {ratio * 100:0}%",
                    5 + Math.Clamp(ratio * 90d, 0d, 90d),
                    fileName));
            if (measurement is not { IsUsable: true })
            {
                AppendLog(LogKind.Info, $"视频音轨测不出电平：{fileName}");
                if (IsCurrent())
                {
                    ClearVideoAudioMeasurement();
                    VideoAudioCheckButton.Value = "测不出";
                    VideoAudioNormalizeButton.Value = "无法规整";
                    VideoAudioNormalizeButton.IsReadOnly = true;
                    SetBgmText(VideoAudioStatusText, "测不出电平（可能是纯静音或文件损坏）。");
                }

                CompleteGlobalProgress("测不出电平", fileName);
                completed = true;
                await HideGlobalProgressAfterDelayAsync();
                return;
            }

            var normalizedAt = FindCachedVideoAudioLoudness(library, audioPath)?.NormalizedAt;
            SaveVideoAudioLoudnessCache(library, audioPath, info, measurement, normalizedAt);
            if (IsCurrent())
            {
                _videoAudioLufs = measurement.IntegratedLufs;
                _videoAudioPeak = measurement.TruePeakDb;
                _videoAudioLra = measurement.LoudnessRangeLu;
                FillVideoAudioLoudness(_videoAudioLufs, _videoAudioPeak, _videoAudioLra);
                VideoAudioCheckButton.Value = $"已检查 {DateTime.Now:MM-dd}";
                VideoAudioNormalizeButton.Value = $"目标 {VideoAudioLevelProfile.TargetText}";
                VideoAudioNormalizeButton.IsReadOnly = false;
                RefreshVideoAudioRestoreRow(library, audioPath);
                AppendLog(LogKind.User, $"已检查视频音轨：{fileName}");
            }

            CompleteGlobalProgress(
                "检查完成",
                $"{measurement.IntegratedLufs:0.0} LUFS / {measurement.TruePeakDb:0.0} dBTP");
            completed = true;
            await HideGlobalProgressAfterDelayAsync();
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogKind.User, $"已取消检查视频音轨：{fileName}");
            if (IsCurrent())
            {
                VideoAudioCheckButton.Value = previousCheckValue;
                VideoAudioCheckButton.IsReadOnly = previousCheckReadOnly;
                VideoAudioNormalizeButton.Value = previousNormalizeValue;
                VideoAudioNormalizeButton.IsReadOnly = previousNormalizeReadOnly;
                SetBgmText(VideoAudioStatusText, "已取消检查（文件未改动）。");
            }
        }
        catch (Exception error)
        {
            if (!IsCurrent())
            {
                ToolboxLog.Warn($"检查视频音轨失败：{fileName}", error);
                return;
            }

            ClearVideoAudioMeasurement();
            VideoAudioCheckButton.Value = "检查失败";
            VideoAudioNormalizeButton.Value = "无法规整";
            VideoAudioNormalizeButton.IsReadOnly = true;
            SetBgmText(VideoAudioStatusText, $"检查失败：{error.Message}");
            AppendLog(LogKind.Warning, $"检查视频音轨失败：{fileName}", error);
        }
        finally
        {
            SetVoiceBusyOverlay(false);
            if (!completed)
            {
                HideGlobalProgress();
            }
        }
    }

    private async void VideoAudioNormalizeButton_Click(object sender, RoutedEventArgs e)
    {
        var library = _currentAssetLibrary;
        var videoPath = _playingVideoPath;
        if (library is null || videoPath is null)
        {
            return;
        }

        var detailRequest = _videoDetailRequest;
        var navigationVersion = _assetLibraryNavigationVersion;
        bool IsCurrent() => IsSameVideoDetail(library, videoPath, detailRequest, navigationVersion);
        var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(library), videoPath);
        var lufs = _videoAudioLufs;
        if (!File.Exists(audioPath) || double.IsNaN(lufs))
        {
            return;
        }

        var fileName = Path.GetFileName(audioPath);
        var previousNormalizeValue = VideoAudioNormalizeButton.Value;
        var previousNormalizeReadOnly = VideoAudioNormalizeButton.IsReadOnly;
        var backupPath = GetVideoAudioOriginalPath(library, audioPath);
        var backupExistedBefore = File.Exists(backupPath);
        var tempDir = CreateOperationTempFolder("VideoAudioNormalize");
        AppendLog(LogKind.User, $"规整视频音轨：{fileName}");
        SetVoiceBusyOverlay(true, "正在规整视频音轨…");
        ShowGlobalProgress("规整视频音轨", fileName);
        UpdateGlobalProgress("读取文件信息", 0, fileName);
        SetBgmText(VideoAudioStatusText, string.Empty);
        var progressToken = GetGlobalProgressCancellationToken();
        var completed = false;
        var contentWritten = false;
        if (IsCurrent())
        {
            VideoAudioNormalizeButton.Value = "规整中…";
            VideoAudioNormalizeButton.IsReadOnly = true;
        }

        try
        {
            var info = await ProbeAudioInfoAsync(audioPath, progressToken);
            var gain = VideoAudioLevelProfile.TargetLufs - lufs;
            var filter = "volume=" + gain.ToString("0.00", CultureInfo.InvariantCulture)
                + "dB,alimiter=limit="
                + GetLimiterLimit(VideoAudioLevelProfile).ToString("0.000", CultureInfo.InvariantCulture)
                + ":attack=12:release=50:level=false";
            UpdateGlobalProgress("写入规整结果", 5, fileName);
            var tempWav = await RunAudioFilterAsync(
                audioPath,
                filter,
                info.Duration,
                GetPcmCodec(info),
                tempDir,
                fileName,
                "规整视频音轨",
                5,
                70,
                progressToken);
            if (tempWav is null)
            {
                if (IsCurrent())
                {
                    VideoAudioNormalizeButton.Value = previousNormalizeValue;
                    VideoAudioNormalizeButton.IsReadOnly = previousNormalizeReadOnly;
                    SetBgmText(VideoAudioStatusText, "规整失败：没有产出有效文件（原音轨未改动）。");
                }

                AppendLog(LogKind.Warning, $"规整视频音轨失败：{fileName}（没有产出有效文件）");
                return;
            }

            progressToken.ThrowIfCancellationRequested();
            if (!IsCurrent())
            {
                AppendLog(LogKind.Info, $"详情已切换，取消规整视频音轨：{fileName}");
                return;
            }

            UpdateGlobalProgress("备份原始音轨", 78, fileName);
            if (!await Task.Run(() => BackupVideoAudioOriginal(library, audioPath)))
            {
                if (IsCurrent())
                {
                    VideoAudioNormalizeButton.Value = previousNormalizeValue;
                    VideoAudioNormalizeButton.IsReadOnly = previousNormalizeReadOnly;
                    SetBgmText(VideoAudioStatusText, "备份原始音轨失败，已中止（原音轨未改动）。");
                }

                AppendLog(LogKind.Warning, $"备份视频音轨原始版失败：{fileName}");
                return;
            }

            progressToken.ThrowIfCancellationRequested();
            if (!IsCurrent())
            {
                AppendLog(LogKind.Info, $"详情已切换，取消规整视频音轨：{fileName}");
                return;
            }

            UpdateGlobalProgress("写入规整结果", 82, fileName);
            // 覆盖 WAV 前先松开 MediaPlayer，否则它抓着旧文件：写完后视频继续播、声音没了。
            var wasPlaying = _videoPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            StopVideoAudioPlayback();
            await Task.Delay(80);
            if (!IsCurrent())
            {
                AppendLog(LogKind.Info, $"详情已切换，取消规整视频音轨：{fileName}");
                return;
            }

            await ReplaceFileAtomicallyAsync(tempWav, audioPath);
            contentWritten = true;
            await ReattachVideoAudioAfterFileChangeAsync(library, videoPath, wasPlaying);

            UpdateGlobalProgress("复测规整结果", 86, fileName);
            var afterInfo = await ProbeAudioInfoAsync(audioPath, progressToken);
            var normalizedAt = DateTimeOffset.Now;
            var measurement = await MeasureBgmLoudnessAsync(
                audioPath,
                progressToken,
                afterInfo.Duration,
                ratio => UpdateGlobalProgress(
                    $"复测规整结果 {ratio * 100:0}%",
                    86 + Math.Clamp(ratio * 10d, 0d, 10d),
                    fileName));
            if (measurement is { IsUsable: true })
            {
                UpdateGlobalProgress("更新记录", 98, fileName);
                SaveVideoAudioLoudnessCache(library, audioPath, afterInfo, measurement, normalizedAt);
                if (IsCurrent())
                {
                    _videoAudioLufs = measurement.IntegratedLufs;
                    _videoAudioPeak = measurement.TruePeakDb;
                    _videoAudioLra = measurement.LoudnessRangeLu;
                    FillVideoAudioLoudness(_videoAudioLufs, _videoAudioPeak, _videoAudioLra);
                    VideoAudioCheckButton.Value = $"已检查 {normalizedAt:MM-dd}";
                    VideoAudioNormalizeButton.Value = $"已规整 {normalizedAt:MM-dd}";
                    VideoAudioNormalizeButton.IsReadOnly = false;
                    RefreshVideoAudioRestoreRow(library, audioPath);
                    RefreshVideoInfoAudioText(audioPath, hasAudioStream: false);
                    AppendLog(LogKind.User, $"已规整视频音轨：{fileName}");
                }
            }
            else
            {
                if (IsCurrent())
                {
                    ClearVideoAudioMeasurement();
                    VideoAudioCheckButton.Value = "测不出";
                    VideoAudioNormalizeButton.Value = "已规整（测不出）";
                    VideoAudioNormalizeButton.IsReadOnly = true;
                    SetBgmText(VideoAudioStatusText, "已规整，但测不出电平（可能是纯静音或文件损坏）。");
                    RefreshVideoInfoAudioText(audioPath, hasAudioStream: false);
                }

                AppendLog(LogKind.Warning, $"规整后视频音轨测不出电平：{fileName}");
            }

            CompleteGlobalProgress(
                "规整完成",
                measurement is { IsUsable: true }
                    ? $"{measurement.IntegratedLufs:0.0} LUFS / {measurement.TruePeakDb:0.0} dBTP"
                    : null);
            completed = true;
            await HideGlobalProgressAfterDelayAsync();
        }
        catch (OperationCanceledException)
        {
            if (contentWritten)
            {
                if (IsCurrent())
                {
                    ClearVideoAudioMeasurement();
                    VideoAudioCheckButton.Value = "未检查";
                    VideoAudioNormalizeButton.Value = "已规整（待检查）";
                    VideoAudioNormalizeButton.IsReadOnly = true;
                    SetBgmText(VideoAudioStatusText, "已规整，但取消时复测未完成（请重新检查）。");
                    RefreshVideoAudioRestoreRow(library, audioPath);
                    RefreshVideoInfoAudioText(audioPath, hasAudioStream: false);
                }

                AppendLog(LogKind.User, $"已取消规整视频音轨的复测：{fileName}");
                return;
            }

            if (!backupExistedBefore && File.Exists(backupPath))
            {
                TryDeleteFile(backupPath);
            }

            if (IsCurrent())
            {
                VideoAudioNormalizeButton.Value = previousNormalizeValue;
                VideoAudioNormalizeButton.IsReadOnly = previousNormalizeReadOnly;
                SetBgmText(VideoAudioStatusText, "已取消规整（原音轨未改动）。");
            }

            AppendLog(LogKind.User, $"已取消规整视频音轨：{fileName}");
        }
        catch (Exception error)
        {
            if (IsCurrent())
            {
                ClearVideoAudioMeasurement();
                VideoAudioCheckButton.Value = "检查失败";
                VideoAudioNormalizeButton.Value = "规整失败";
                VideoAudioNormalizeButton.IsReadOnly = true;
                SetBgmText(VideoAudioStatusText, $"规整失败：{error.Message}");
                AppendLog(LogKind.Warning, $"规整视频音轨失败：{fileName}", error);
            }
            else
            {
                ToolboxLog.Warn($"规整视频音轨失败：{fileName}", error);
            }
        }
        finally
        {
            SetVoiceBusyOverlay(false);
            if (!completed)
            {
                HideGlobalProgress();
            }
            DeleteOperationTempFolder(tempDir, "视频音轨规整");
        }
    }

    private async void VideoAudioRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        var library = _currentAssetLibrary;
        var videoPath = _playingVideoPath;
        if (library is null || videoPath is null)
        {
            return;
        }

        var detailRequest = _videoDetailRequest;
        var navigationVersion = _assetLibraryNavigationVersion;
        bool IsCurrent() => IsSameVideoDetail(library, videoPath, detailRequest, navigationVersion);
        var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(library), videoPath);
        var backup = GetVideoAudioOriginalPath(library, audioPath);
        if (!File.Exists(backup))
        {
            return;
        }

        var confirmed = await Controls.ToolboxDialog.ConfirmAsync(
            RootGrid.XamlRoot,
            "还原视频音轨",
            $"将用规整前的原始音轨覆盖「{Path.GetFileName(audioPath)}」。",
            "还原",
            "取消");
        if (!confirmed)
        {
            return;
        }

        if (!IsCurrent() || !File.Exists(backup))
        {
            return;
        }

        AppendLog(LogKind.User, $"还原视频音轨：{Path.GetFileName(audioPath)}");
        SetVoiceBusyOverlay(true, "正在还原视频音轨…");
        try
        {
            var wasPlaying = _videoPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            StopVideoAudioPlayback();
            await Task.Delay(80);
            if (!IsCurrent())
            {
                return;
            }

            await ReplaceFileAtomicallyAsync(backup, audioPath);
            await Task.Run(() =>
            {
                TryDeleteFile(backup);
                new BgmLoudnessCacheService().Remove(
                    library.Path,
                    VideoAssetService.AudioTrackCacheKind,
                    Path.GetFileName(audioPath));
            });
            await ReattachVideoAudioAfterFileChangeAsync(library, videoPath, wasPlaying);
            if (IsCurrent())
            {
                ResetVideoAudioCompliance(library, audioPath, hasAudioStream: true);
                SetBgmText(VideoAudioStatusText, "已还原为原始音轨。");
                RefreshVideoAudioRestoreRow(library, audioPath);
                AppendLog(LogKind.User, $"已还原视频音轨：{Path.GetFileName(audioPath)}");
            }
        }
        catch (Exception error)
        {
            if (IsCurrent())
            {
                SetBgmText(VideoAudioStatusText, $"还原失败：{error.Message}");
                AppendLog(LogKind.Warning, $"还原视频音轨失败：{Path.GetFileName(audioPath)}", error);
            }
            else
            {
                ToolboxLog.Warn($"还原视频音轨失败：{Path.GetFileName(audioPath)}", error);
            }
        }
        finally
        {
            SetVoiceBusyOverlay(false);
        }
    }
}
