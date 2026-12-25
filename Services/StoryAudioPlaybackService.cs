using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace GalExcleTools.Services;

internal sealed class StoryAudioPlaybackService : IDisposable
{
    private readonly MediaPlayer _player = new();
    private int _requestId;
    private int _isPlaying;
    private volatile bool _disposed;

    public StoryAudioPlaybackService(bool looping)
    {
        _player.IsLoopingEnabled = looping;
        _player.MediaEnded += (_, _) => ReportPlaybackStopped();
        _player.MediaFailed += (_, _) => ReportPlaybackStopped();
    }

    /// <summary>当前是否处于播放状态：已请求播放，且尚未暂停、停止、结束或失败。</summary>
    public bool IsPlaying => Volatile.Read(ref _isPlaying) != 0;

    /// <summary>播放状态改变时触发；可能来自媒体线程，订阅方访问界面前需切回 UI 线程。</summary>
    public event EventHandler? PlaybackStateChanged;

    /// <summary>播放器的线性音量（0-1）。</summary>
    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0d, 1d);
    }

    public string? CurrentPath { get; private set; }

    public async Task<bool> PlayAsync(string path, bool restartCurrent = false)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            Stop();
            return false;
        }

        if (!restartCurrent &&
            !string.IsNullOrWhiteSpace(CurrentPath) &&
            FileSystemUtility.PathsEqual(CurrentPath, path) &&
            _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            return false;
        }

        var requestId = Interlocked.Increment(ref _requestId);
        var file = await StorageFile.GetFileFromPathAsync(path);
        if (requestId != Volatile.Read(ref _requestId))
        {
            return false;
        }

        CurrentPath = path;
        _player.Source = MediaSource.CreateFromStorageFile(file);
        _player.Play();
        Volatile.Write(ref _isPlaying, 1);
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Pause()
    {
        Interlocked.Increment(ref _requestId);
        var wasPlaying = Interlocked.Exchange(ref _isPlaying, 0) != 0;
        _player.Pause();
        if (wasPlaying && !_disposed)
        {
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Stop()
    {
        Interlocked.Increment(ref _requestId);
        var wasPlaying = Interlocked.Exchange(ref _isPlaying, 0) != 0;
        _player.Pause();
        _player.Source = null;
        CurrentPath = null;
        if (wasPlaying && !_disposed)
        {
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        _player.Dispose();
    }

    private void ReportPlaybackStopped()
    {
        if (Interlocked.Exchange(ref _isPlaying, 0) != 0 && !_disposed)
        {
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
