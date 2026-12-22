using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace GalExcleTools.Services;

/// <summary>
/// 素材选择弹窗里的试听：使用独立 MediaPlayer，与编辑器播放互不干扰。
/// 音乐从 1/3 处开始，环境音与特殊音效从头播放；时长在 MediaOpened 后才知道。
/// </summary>
internal sealed class AudioPreviewPlayer : IDisposable
{
    private readonly MediaPlayer _player = new() { Volume = 1 };
    private double _pendingStartFraction;
    private bool _isPlaying;

    public AudioPreviewPlayer()
    {
        _player.MediaOpened += OnMediaOpened;
        // 播完 / 播不了都算"试听结束" —— 否则 BGM 会一直压着等鼠标离开。
        _player.MediaEnded += OnPlaybackFinished;
        _player.MediaFailed += OnPlaybackFailed;
    }

    /// <summary>
    /// 试听开始（true）/ 结束（false）。编辑器那边靠它把正在放的 BGM 压低、结束后恢复。
    /// </summary>
    public event Action<bool>? PlaybackStateChanged;

    public async Task PlayAsync(string path, double startFraction)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            _pendingStartFraction = Math.Clamp(startFraction, 0, 1);
            _player.Source = MediaSource.CreateFromStorageFile(file);
            _player.Play();
            _isPlaying = true;
            PlaybackStateChanged?.Invoke(true);
        }
        catch
        {
            // 试听失败不影响选择框本身，静默即可。
        }
    }

    public void Stop()
    {
        _pendingStartFraction = 0;
        try
        {
            _player.Pause();
            _player.Source = null;
        }
        catch
        {
        }

        if (_isPlaying)
        {
            _isPlaying = false;
            PlaybackStateChanged?.Invoke(false);
        }
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        var fraction = _pendingStartFraction;
        _pendingStartFraction = 0;
        if (fraction <= 0)
        {
            return;
        }

        try
        {
            var duration = sender.PlaybackSession.NaturalDuration;
            if (duration > TimeSpan.Zero)
            {
                sender.PlaybackSession.Position =
                    TimeSpan.FromTicks((long)(duration.Ticks * fraction));
            }
        }
        catch
        {
            // 有些格式拿不到时长：那就从头播，不折腾。
        }
    }

    private void OnPlaybackFinished(MediaPlayer sender, object args)
    {
        Stop();
    }

    private void OnPlaybackFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        Stop();
    }

    public void Dispose()
    {
        try
        {
            Stop();
            _player.MediaOpened -= OnMediaOpened;
            _player.MediaEnded -= OnPlaybackFinished;
            _player.MediaFailed -= OnPlaybackFailed;
            _player.Dispose();
        }
        catch
        {
        }
    }
}
