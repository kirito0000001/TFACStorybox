using System;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

public sealed partial class MainWindow
{
    private readonly MediaPlayer _videoAudioPlayer = new();
    private readonly MediaPlayer _videoPlayer = new();
    private bool _videoMediaHandlersAttached;
    private DispatcherQueueTimer? _videoAudioSyncTimer;

    private void StopVideoPlayback()
    {
        _videoDetailOpenAttempt++;
        _videoDetailRequest++;
        try
        {
            _videoPlayer.Pause();
            _videoPlayer.Source = null;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("停止视频播放失败", error);
        }

        StopVideoAudioPlayback();
        _playingVideoPath = null;
    }

    /// <summary>视频画面走 MediaPlayerElement，声音走独立 MediaPlayer；两边按播放/暂停/拖动对齐。</summary>
    private void AttachVideoMediaHandlers()
    {
        if (_videoMediaHandlersAttached)
        {
            return;
        }

        _videoMediaHandlersAttached = true;
        VideoPlayerElement.SetMediaPlayer(_videoPlayer);
        _videoPlayer.PlaybackSession.PlaybackStateChanged += (_, _) => OnVideoPlaybackStateChanged();
        _videoPlayer.SeekCompleted += (_, _) => SyncVideoAudioPosition();
        _videoPlayer.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            PauseVideoAudio();
            _videoAudioSyncTimer?.Stop();
        });

        _videoAudioSyncTimer = DispatcherQueue.CreateTimer();
        _videoAudioSyncTimer.Interval = TimeSpan.FromMilliseconds(500);
        _videoAudioSyncTimer.Tick += (_, _) => SyncVideoAudioPosition();
        ApplyMixerVolumes();
    }

    private async Task ConfigureVideoAudioPlaybackAsync(
        AssetLibraryInfo library,
        string videoPath,
        int openAttempt,
        int navigationVersion)
    {
        StopVideoAudioPlayback();
        if (!File.Exists(videoPath))
        {
            return;
        }

        var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(library), videoPath);
        if (!File.Exists(audioPath))
        {
            AppendLog(LogKind.Info, $"视频没有可同步的音轨：{Path.GetFileName(videoPath)}");
            return;
        }

        VideoProbeResult probe;
        try
        {
            probe = await GetVideoProbeAsync(library, videoPath);
        }
        catch (Exception error)
        {
            if (IsVideoLoadedFor(openAttempt, navigationVersion, library, videoPath))
            {
                AppendLog(LogKind.Warning, $"探测视频音轨失败：{Path.GetFileName(videoPath)}", error);
            }

            return;
        }

        var hasAudioStream = probe.Info.HasAudioStream;
        if (!IsVideoLoadedFor(openAttempt, navigationVersion, library, videoPath))
        {
            return;
        }

        // 视频还没规整（自己还带声音）时不要叠一条 WAV，否则会双声。
        if (hasAudioStream)
        {
            AppendLog(LogKind.Info, $"视频仍自带声音，跳过 WAV 同步：{Path.GetFileName(videoPath)}");
            return;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(audioPath);
            if (!IsVideoLoadedFor(openAttempt, navigationVersion, library, videoPath))
            {
                return;
            }

            _videoAudioPlayer.Source = MediaSource.CreateFromStorageFile(file);
            AppendLog(LogKind.Info, $"视频音轨已挂载：{file.Name}");
        }
        catch (Exception error)
        {
            if (IsVideoLoadedFor(openAttempt, navigationVersion, library, videoPath))
            {
                AppendLog(LogKind.Warning, $"挂载视频音轨失败：{Path.GetFileName(audioPath)}", error);
            }
        }
    }

    private void OnVideoPlaybackStateChanged()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(OnVideoPlaybackStateChanged);
            return;
        }

        var state = _videoPlayer.PlaybackSession.PlaybackState;
        if (state == MediaPlaybackState.Playing)
        {
            SyncVideoAudioPosition();
            if (_videoAudioPlayer.Source is not null)
            {
                try
                {
                    _videoAudioPlayer.Play();
                    _videoAudioSyncTimer?.Start();
                }
                catch (Exception error)
                {
                    ToolboxLog.Warn("同步播放视频音轨失败", error);
                }
            }
        }
        else if (state is MediaPlaybackState.Paused or MediaPlaybackState.None)
        {
            PauseVideoAudio();
            _videoAudioSyncTimer?.Stop();
        }
    }

    private void PauseVideoAudio()
    {
        try
        {
            _videoAudioPlayer.Pause();
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("暂停视频音轨失败", error);
        }
    }

    private void SyncVideoAudioPosition()
    {
        if (_videoAudioPlayer.Source is null)
        {
            return;
        }

        var videoPosition = _videoPlayer.PlaybackSession.Position;
        var audioPosition = _videoAudioPlayer.PlaybackSession.Position;
        if (Math.Abs((audioPosition - videoPosition).TotalMilliseconds) <= 80)
        {
            return;
        }

        try
        {
            _videoAudioPlayer.PlaybackSession.Position = videoPosition;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("对齐视频音轨进度失败", error);
        }
    }

    private void StopVideoAudioPlayback()
    {
        try
        {
            _videoAudioPlayer.Pause();
            _videoAudioPlayer.Source = null;
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("停止视频音轨失败", error);
        }

        _videoAudioSyncTimer?.Stop();
    }

    /// <summary>
    /// WAV 被覆盖后（音轨规整/还原）必须重新挂 Source：
    /// MediaPlayer 抓着旧文件，覆盖后它不会自己重读，表现为视频继续播但没声音。
    /// 先 Stop 再写文件，写完这里重新挂，并按原播放状态决定是否续播。
    /// </summary>
    private async Task ReattachVideoAudioAfterFileChangeAsync(
        AssetLibraryInfo library,
        string videoPath,
        bool wasPlaying)
    {
        if (!IsSameVideoDetail(
                library,
                videoPath,
                _videoDetailRequest,
                _assetLibraryNavigationVersion))
        {
            return;
        }

        await ConfigureVideoAudioPlaybackAsync(
            library,
            videoPath,
            _videoDetailOpenAttempt,
            _assetLibraryNavigationVersion);
        if (!wasPlaying ||
            _videoAudioPlayer.Source is null ||
            !IsSameVideoDetail(library, videoPath, _videoDetailRequest, _assetLibraryNavigationVersion))
        {
            return;
        }

        try
        {
            SyncVideoAudioPosition();
            _videoAudioPlayer.Play();
            _videoAudioSyncTimer?.Start();
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("重新挂载视频音轨后续播失败", error);
        }
    }

    private void RegisterVideoPlaybackLeaveHandlers()
    {
        VideoDetailPage.RegisterPropertyChangedCallback(
            UIElement.VisibilityProperty,
            (_, _) =>
            {
                if (VideoDetailPage.Visibility == Visibility.Collapsed)
                {
                    StopVideoPlayback();
                }
            });
        AssetLibraryDetailPage.RegisterPropertyChangedCallback(
            UIElement.VisibilityProperty,
            (_, _) =>
            {
                if (AssetLibraryDetailPage.Visibility == Visibility.Collapsed)
                {
                    StopVideoPlayback();
                }
            });
    }

    private bool IsVideoLoadedFor(
        int openAttempt,
        int navigationVersion,
        AssetLibraryInfo library,
        string videoPath)
    {
        return openAttempt == _videoDetailOpenAttempt &&
               navigationVersion == _assetLibraryNavigationVersion &&
               IsCurrentAssetLibrary(library) &&
               _playingVideoPath is { } playing &&
               PathsEqual(playing, videoPath);
    }
}
