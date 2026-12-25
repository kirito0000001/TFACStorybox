using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace GalExcleTools.Services;

internal sealed class StoryAudioPlaybackService : IDisposable
{
    private readonly MediaPlayer _player = new();
    private int _requestId;
    private volatile bool _isPlaying;
    private volatile bool _disposed;

    public StoryAudioPlaybackService(bool looping)
    {
        _player.IsLoopingEnabled = looping;
        _player.MediaEnded += (_, _) =>
        {
            if (_isPlaying && !_disposed)
            {
                _isPlaying = false;
                PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <summary>语音或其它播放器当前是否真的在出声（供音频合成器处理 BGM ducking）。</summary>
    public bool IsPlaying => _isPlaying;

    /// <summary>开始 / 暂停 / 停止 / 自然播完时触发；可能来自媒体线程，宿主需自行排回 UI 线程。</summary>
    public event EventHandler? PlaybackStateChanged;

    /// <summary>
    /// 0~1 的音量，由「音频合成器」按 主音量 × 通道 算好再塞进来。
    /// 播放器是这里私有的，所以必须由服务转发，外部拿不到 MediaPlayer。
    /// </summary>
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

        var requestId = ++_requestId;
        var file = await StorageFile.GetFileFromPathAsync(path);
        if (requestId != _requestId)
        {
            return false;
        }

        CurrentPath = path;
        _player.Source = MediaSource.CreateFromStorageFile(file);
        _player.Play();
        _isPlaying = true;
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Pause()
    {
        _requestId++;
        var wasPlaying = _isPlaying;
        _isPlaying = false;
        _player.Pause();
        if (wasPlaying && !_disposed)
        {
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Stop()
    {
        _requestId++;
        var wasPlaying = _isPlaying;
        _isPlaying = false;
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
}
