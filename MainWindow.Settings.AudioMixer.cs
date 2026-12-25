using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Media.Playback;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private const int MixerSaveDelayMilliseconds = 400;

        private sealed record MixerChannelControl(
            string Label,
            Slider Slider,
            TextBlock ValueText,
            Func<VoiceMixerSettings, double> GetVolume,
            Action<VoiceMixerSettings, double> SetVolume);

        private DispatcherQueueTimer? _mixerSaveTimer;
        private MixerChannelControl[]? _mixerControls;
        private bool _hasPendingMixerSettingsSave;
        private bool _isInitializingMixer;

        private MixerChannelControl[] MixerControls => _mixerControls ??=
        [
            new("主音量", MixerMasterSlider, MixerMasterValue, mixer => mixer.Master, (mixer, value) => mixer.Master = value),
            new("语音", MixerVoiceSlider, MixerVoiceValue, mixer => mixer.Voice, (mixer, value) => mixer.Voice = value),
            new("BGM", MixerBgmSlider, MixerBgmValue, mixer => mixer.Bgm, (mixer, value) => mixer.Bgm = value),
            new("语音播放时 BGM", MixerBgmDuringVoiceSlider, MixerBgmDuringVoiceValue, mixer => mixer.BgmDuringVoice, (mixer, value) => mixer.BgmDuringVoice = value),
            new("剧情音效", MixerSceneSeSlider, MixerSceneSeValue, mixer => mixer.SceneSe, (mixer, value) => mixer.SceneSe = value),
            new("影像", MixerMovieSlider, MixerMovieValue, mixer => mixer.Movie, (mixer, value) => mixer.Movie = value),
            new("环境音", MixerBgvNormalSlider, MixerBgvNormalValue, mixer => mixer.BgvNormal, (mixer, value) => mixer.BgvNormal = value)
        ];

        /// <summary>读取混音设置；旧存档缺少该段或显式保存为 null 时补默认值。</summary>
        private VoiceMixerSettings EnsureMixerSettings()
        {
            var settings = Settings.CurrentSettings;
            if (settings.Mixer is null)
            {
                settings.Mixer = new VoiceMixerSettings();
            }

            return settings.Mixer;
        }

        private static string FormatMixerVolume(double value) => ((int)Math.Round(value)).ToString();

        private MixerChannelControl? FindMixerChannel(Slider slider)
        {
            foreach (var channel in MixerControls)
            {
                if (ReferenceEquals(channel.Slider, slider))
                {
                    return channel;
                }
            }

            return null;
        }

        /// <summary>启动时把已保存的混音参数写入控件。</summary>
        private void InitializeMixerControls()
        {
            var mixer = EnsureMixerSettings();
            _isInitializingMixer = true;
            try
            {
                foreach (var channel in MixerControls)
                {
                    channel.Slider.Value = Math.Clamp(channel.GetVolume(mixer), 0, 100);
                    channel.ValueText.Text = FormatMixerVolume(channel.Slider.Value);
                }

                MixerKeepBgmCheckBox.IsChecked = mixer.KeepBgmDuringVoice;
            }
            finally
            {
                _isInitializingMixer = false;
            }

            ApplyMixerVolumes();
        }

        private void MixerSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isInitializingMixer ||
                sender is not Slider slider ||
                FindMixerChannel(slider) is not { } channel)
            {
                return;
            }

            var volume = Math.Round(e.NewValue);
            channel.SetVolume(EnsureMixerSettings(), volume);
            channel.ValueText.Text = FormatMixerVolume(volume);
            ApplyMixerVolumes();
            ScheduleMixerSettingsSave();
        }

        private void MixerKeepBgmCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            var keepBgm = MixerKeepBgmCheckBox.IsChecked == true;
            var mixer = EnsureMixerSettings();
            if (_isInitializingMixer || mixer.KeepBgmDuringVoice == keepBgm)
            {
                return;
            }

            mixer.KeepBgmDuringVoice = keepBgm;
            ApplyMixerVolumes();
            ScheduleMixerSettingsSave();
        }

        /// <summary>剧情语音或试听语音正在播放时，BGM 改用语音播放档位。</summary>
        private bool IsVoicePlaying =>
            _storyVoicePlayback.IsPlaying ||
            (_voicePlayingRowId is not null
             && !_voicePreviewPaused
             && !_voiceAwaitingPlayback
             && _projectVoicePreviewPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing
             && !string.Equals(_voiceCompletedRowId, _voicePlayingRowId, StringComparison.Ordinal));

        /// <summary>实际音量为百分比换算后的主音量乘以通道音量，并叠加弹窗试听时的 BGM 压低系数。</summary>
        private void ApplyMixerVolumes()
        {
            var mixer = EnsureMixerSettings();
            static double ToLinearVolume(double percent) => Math.Clamp(percent / 100d, 0d, 1d);

            var master = ToLinearVolume(mixer.Master);

            _projectVoicePreviewPlayer.Volume = master * ToLinearVolume(mixer.Voice);

            var bgmPercent = IsVoicePlaying && !mixer.KeepBgmDuringVoice
                ? mixer.BgmDuringVoice
                : mixer.Bgm;
            if (BgmPlayerElement?.MediaPlayer is { } musicPlayer)
            {
                musicPlayer.Volume = master * ToLinearVolume(bgmPercent);
            }

            var storyBgmVolume = master * ToLinearVolume(bgmPercent);
            if (_isStoryPreviewAudioDucking)
            {
                storyBgmVolume *= StoryPreviewBgmDuckingFactor;
            }

            _storyBgmPlayback.Volume = storyBgmVolume;
            _storyScenePlayback.Volume = master * ToLinearVolume(mixer.BgvNormal);
            _storySoundEffectPlayback.Volume = master * ToLinearVolume(mixer.SceneSe);
            _storyVoicePlayback.Volume = master * ToLinearVolume(mixer.Voice);
            _videoAudioPlayer.Volume = master * ToLinearVolume(mixer.Movie);
            _videoPlayer.Volume = master * ToLinearVolume(mixer.Movie);
            _storyVideoAudioPlayer.Volume = master * ToLinearVolume(mixer.Movie);
            if (_storyVideoPlayer is not null)
            {
                _storyVideoPlayer.Volume = master * ToLinearVolume(mixer.Movie);
            }
        }

        private void SetStoryPreviewAudioDucking(bool isDucking)
        {
            if (!DispatcherQueue.HasThreadAccess)
            {
                DispatcherQueue.TryEnqueue(() => SetStoryPreviewAudioDucking(isDucking));
                return;
            }

            if (_isStoryPreviewAudioDucking == isDucking)
            {
                return;
            }

            _isStoryPreviewAudioDucking = isDucking;
            ApplyMixerVolumes();
        }

        /// <summary>滑块拖动会连续触发变化事件，停止变化 400ms 后再写盘。</summary>
        private void ScheduleMixerSettingsSave()
        {
            _hasPendingMixerSettingsSave = true;
            if (_mixerSaveTimer is null)
            {
                _mixerSaveTimer = DispatcherQueue.CreateTimer();
                _mixerSaveTimer.Interval = TimeSpan.FromMilliseconds(MixerSaveDelayMilliseconds);
                _mixerSaveTimer.IsRepeating = false;
                _mixerSaveTimer.Tick += MixerSaveTimer_Tick;
            }

            _mixerSaveTimer.Stop();
            _mixerSaveTimer.Start();
        }

        private void MixerSaveTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            PersistPendingMixerSettings();
        }

        private static string DescribeMixerSettings(VoiceMixerSettings mixer)
        {
            return $"主音量 {FormatMixerVolume(mixer.Master)}%，语音 {FormatMixerVolume(mixer.Voice)}%，"
                + $"BGM {FormatMixerVolume(mixer.Bgm)}%，语音播放时 BGM {FormatMixerVolume(mixer.BgmDuringVoice)}%，"
                + $"剧情音效 {FormatMixerVolume(mixer.SceneSe)}%，影像 {FormatMixerVolume(mixer.Movie)}%，"
                + $"环境音 {FormatMixerVolume(mixer.BgvNormal)}%，"
                + $"语音播放时不降低 BGM：{(mixer.KeepBgmDuringVoice ? "开" : "关")}";
        }

        /// <summary>保存防抖中的混音参数；窗口关闭前也会调用，避免最后一次调整未落盘。</summary>
        private void PersistPendingMixerSettings()
        {
            if (!_hasPendingMixerSettingsSave)
            {
                return;
            }

            _hasPendingMixerSettingsSave = false;
            _mixerSaveTimer?.Stop();
            SaveAppSettings();
            var summary = DescribeMixerSettings(EnsureMixerSettings());
            if (Settings.LastSaveSucceeded)
            {
                AppendLog(LogKind.User, $"音频合成器：{summary}");
            }
            else
            {
                AppendLog(LogKind.Warning, $"音频合成器设置未能写入，当前运行中仍生效：{summary}");
            }
        }
    }
}
