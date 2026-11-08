using System;
using System.Collections.Generic;
using System.IO;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace GalExcleTools.Services;

internal sealed class UiSoundService : IUiSoundService, IDisposable
{
    private const string PositiveSoundPath = "D:\\INput\uFF08\u8FDB\u5165\u4E00\u4E2A\u754C\u9762\uFF09.wav";
    private const string NegativeSoundPath = "D:\\OUTput\uFF08\u9000\u51FA\u4E00\u4E2A\u754C\u9762\uFF09.wav";
    private const string SelectionSoundPath = "D:\\ListSel\uFF08\u5217\u8868\u9009\u62E9\uFF09.wav";

    private readonly Dictionary<UiSoundKind, MediaPlayer> _players = new();

    public bool IsEnabled { get; set; } = true;

    private double _volume = 1d;

    /// <summary>0~1 的全局音量（由「音频合成器」的 主音量 × 系统音效 算出来）。</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0d, 1d);
            // 已经在内存里的播放器也要跟着改，否则拖完滑块还要等下一次 Play 才生效。
            foreach (var player in _players.Values)
            {
                player.Volume = _volume;
            }
        }
    }

    public void Play(UiSoundKind kind)
    {
        if (!IsEnabled)
        {
            return;
        }

        try
        {
            var player = GetOrCreatePlayer(kind);
            if (player is null)
            {
                return;
            }

            player.Volume = Math.Clamp(Volume, 0d, 1d);
            player.PlaybackSession.Position = TimeSpan.Zero;
            player.Play();
        }
        catch
        {
            // Sound feedback should never interrupt the main workflow.
        }
    }

    public void Dispose()
    {
        foreach (var player in _players.Values)
        {
            player.Dispose();
        }

        _players.Clear();
    }

    private MediaPlayer? GetOrCreatePlayer(UiSoundKind kind)
    {
        if (_players.TryGetValue(kind, out var existingPlayer))
        {
            return existingPlayer;
        }

        var path = GetPath(kind);
        if (!File.Exists(path))
        {
            return null;
        }

        var player = new MediaPlayer
        {
            AutoPlay = false,
            Source = MediaSource.CreateFromUri(new Uri(path))
        };
        _players[kind] = player;
        return player;
    }

    private static string GetPath(UiSoundKind kind)
    {
        return kind switch
        {
            UiSoundKind.Positive => PositiveSoundPath,
            UiSoundKind.Negative => NegativeSoundPath,
            UiSoundKind.Selection => SelectionSoundPath,
            _ => SelectionSoundPath
        };
    }
}
