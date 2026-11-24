using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace GalExcleTools.Services;

/// <summary>
/// 素材选择弹窗里的**试听**：独立一个 MediaPlayer，和编辑器自己的 BGM / 环境音播放互不干扰。
///
/// 【口径（用户 2026-11-24）】
/// - 音乐（BGM）：从曲子 **1/3** 处开始 —— 开头多是前奏，从头听不出是哪首；
/// - 环境音、特殊音效：从头播。
/// 时长要等 MediaOpened 才知道，所以"跳到 1/3"放在打开回调里做。
///
/// 【为什么单独一个播放器】编辑器的 BGM 是"跟着当前句在放"的；试听要是借它，
/// 鼠标划过列表就会把正在听的 BGM 切走。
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
