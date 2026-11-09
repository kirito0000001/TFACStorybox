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

    public StoryAudioPlaybackService(bool looping)
    {
        _player.IsLoopingEnabled = looping;
    }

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
        return true;
    }

    public void Pause()
    {
        _requestId++;
        _player.Pause();
    }

    public void Stop()
    {
        _requestId++;
        _player.Pause();
        _player.Source = null;
        CurrentPath = null;
    }

    public void Dispose()
    {
        Stop();
        _player.Dispose();
    }
}
