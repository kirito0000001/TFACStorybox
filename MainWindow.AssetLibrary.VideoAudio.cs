using System;
using System.IO;
using System.Threading;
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
                library.Path, "视频音轨", -12d, audioPath);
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
            : "目标 −12 LUFS";
        VideoAudioNormalizeButton.IsReadOnly = false;
        RefreshVideoAudioRestoreRow(library, audioPath);
    }

    private async Task<VoiceLoudnessMeasurement?> MeasureVideoAudioAsync(string audioPath)
    {
        var info = await ProbeAudioInfoAsync(audioPath, CancellationToken.None);
        return await MeasureBgmLoudnessAsync(audioPath, CancellationToken.None, info.Duration);
    }

    private async Task SaveVideoAudioLoudnessCacheAsync(
        AssetLibraryInfo library,
        string audioPath,
        VoiceLoudnessMeasurement measurement,
        DateTimeOffset? normalizedAt)
    {
        if (!File.Exists(audioPath))
        {
            return;
        }

        try
        {
            var info = await ProbeAudioInfoAsync(audioPath, CancellationToken.None);
            var file = new FileInfo(audioPath);
            new BgmLoudnessCacheService().Upsert(
                library.Path,
                "视频音轨",
                -12d,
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

        AppendLog(LogKind.User, $"检查视频音轨：{Path.GetFileName(audioPath)}");
        SetVoiceBusyOverlay(true, "正在检查视频音轨…");
        if (IsCurrent())
        {
            VideoAudioCheckButton.Value = "检查中…";
            VideoAudioNormalizeButton.Value = "检查中…";
        }

        try
        {
            var measurement = await MeasureVideoAudioAsync(audioPath);
            if (!IsCurrent())
            {
                return;
            }

            if (measurement is not { IsUsable: true })
            {
                ClearVideoAudioMeasurement();
                VideoAudioCheckButton.Value = "测不出";
                VideoAudioNormalizeButton.Value = "无法规整";
                VideoAudioNormalizeButton.IsReadOnly = true;
                SetBgmText(VideoAudioStatusText, "测不出电平（可能是纯静音或文件损坏）。");
                AppendLog(LogKind.Info, $"视频音轨测不出电平：{Path.GetFileName(audioPath)}");
                return;
            }

            _videoAudioLufs = measurement.IntegratedLufs;
            _videoAudioPeak = measurement.TruePeakDb;
            _videoAudioLra = measurement.LoudnessRangeLu;
            FillVideoAudioLoudness(_videoAudioLufs, _videoAudioPeak, _videoAudioLra);
            VideoAudioCheckButton.Value = $"已检查 {DateTime.Now:MM-dd}";
            VideoAudioNormalizeButton.Value = "目标 −12 LUFS";
            VideoAudioNormalizeButton.IsReadOnly = false;
            RefreshVideoAudioRestoreRow(library, audioPath);
            await SaveVideoAudioLoudnessCacheAsync(
                library,
                audioPath,
                measurement,
                FindCachedVideoAudioLoudness(library, audioPath)?.NormalizedAt);
            if (IsCurrent())
            {
                AppendLog(LogKind.User, $"已检查视频音轨：{Path.GetFileName(audioPath)}");
            }
        }
        catch (Exception error)
        {
            if (!IsCurrent())
            {
                ToolboxLog.Warn($"检查视频音轨失败：{Path.GetFileName(audioPath)}", error);
                return;
            }

            ClearVideoAudioMeasurement();
            VideoAudioCheckButton.Value = "检查失败";
            VideoAudioNormalizeButton.Value = "无法规整";
            VideoAudioNormalizeButton.IsReadOnly = true;
            SetBgmText(VideoAudioStatusText, $"检查失败：{error.Message}");
            AppendLog(LogKind.Warning, $"检查视频音轨失败：{Path.GetFileName(audioPath)}", error);
        }
        finally
        {
            SetVoiceBusyOverlay(false);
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

        var tempDir = CreateOperationTempFolder("VideoAudioNormalize");
        AppendLog(LogKind.User, $"规整视频音轨：{Path.GetFileName(audioPath)}");
        SetVoiceBusyOverlay(true, "正在规整视频音轨…");
        SetBgmText(VideoAudioStatusText, string.Empty);
        if (IsCurrent())
        {
            VideoAudioNormalizeButton.Value = "规整中…";
            VideoAudioNormalizeButton.IsReadOnly = true;
        }

        try
        {
            Directory.CreateDirectory(tempDir);
            var tempWav = Path.Combine(tempDir, Path.GetFileName(audioPath));
            var ffmpeg = ResolveFfmpegPathOrNull()
                ?? throw new InvalidOperationException("找不到 ffmpeg.exe。");
            var gain = -12d - lufs;
            var result = await RunProcessWithResultAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                 "-i", audioPath,
                 "-af", "volume=" + gain.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                     + "dB,alimiter=limit=0.89:attack=12:release=50:level=false",
                 "-ar", "48000", "-c:a", "pcm_s16le", tempWav],
                CancellationToken.None);
            if (result.ExitCode != 0 ||
                !File.Exists(tempWav) ||
                new FileInfo(tempWav).Length <= 44)
            {
                if (IsCurrent())
                {
                    VideoAudioNormalizeButton.Value = "目标 −12 LUFS";
                    VideoAudioNormalizeButton.IsReadOnly = false;
                    SetBgmText(VideoAudioStatusText, "规整失败：没有产出有效文件（原音轨未改动）。");
                }

                AppendLog(
                    LogKind.Warning,
                    $"规整视频音轨失败：{Path.GetFileName(audioPath)}（{result.StandardError.Trim()}）");
                return;
            }

            if (!IsCurrent())
            {
                AppendLog(LogKind.Info, $"详情已切换，取消规整视频音轨：{Path.GetFileName(audioPath)}");
                return;
            }

            if (!await Task.Run(() => BackupVideoAudioOriginal(library, audioPath)))
            {
                if (IsCurrent())
                {
                    VideoAudioNormalizeButton.Value = "目标 −12 LUFS";
                    VideoAudioNormalizeButton.IsReadOnly = false;
                    SetBgmText(VideoAudioStatusText, "备份原始音轨失败，已中止（原音轨未改动）。");
                }

                AppendLog(LogKind.Warning, $"备份视频音轨原始版失败：{Path.GetFileName(audioPath)}");
                return;
            }

            if (!IsCurrent())
            {
                AppendLog(LogKind.Info, $"详情已切换，取消规整视频音轨：{Path.GetFileName(audioPath)}");
                return;
            }

            // 覆盖 WAV 前先松开 MediaPlayer，否则它抓着旧文件：写完后视频继续播、声音没了。
            var wasPlaying = _videoPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            StopVideoAudioPlayback();
            await Task.Delay(80);
            if (!IsCurrent())
            {
                AppendLog(LogKind.Info, $"详情已切换，取消规整视频音轨：{Path.GetFileName(audioPath)}");
                return;
            }

            await ReplaceFileAtomicallyAsync(tempWav, audioPath);
            await ReattachVideoAudioAfterFileChangeAsync(library, videoPath, wasPlaying);

            var normalizedAt = DateTimeOffset.Now;
            var measurement = await MeasureVideoAudioAsync(audioPath);
            if (measurement is { IsUsable: true })
            {
                await SaveVideoAudioLoudnessCacheAsync(library, audioPath, measurement, normalizedAt);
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
                    AppendLog(LogKind.User, $"已规整视频音轨：{Path.GetFileName(audioPath)}");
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

                AppendLog(LogKind.Warning, $"规整后视频音轨测不出电平：{Path.GetFileName(audioPath)}");
            }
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
                AppendLog(LogKind.Warning, $"规整视频音轨失败：{Path.GetFileName(audioPath)}", error);
            }
            else
            {
                ToolboxLog.Warn($"规整视频音轨失败：{Path.GetFileName(audioPath)}", error);
            }
        }
        finally
        {
            SetVoiceBusyOverlay(false);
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
                    "视频音轨",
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
