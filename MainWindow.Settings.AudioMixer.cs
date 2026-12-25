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
        private DispatcherQueueTimer? _mixerSaveTimer;
        private bool _hasPendingMixerSettingsSave;

        /// <summary>
        /// 取混音设置。老存档里没有这一段（或显式写了 null）时补一个默认值 ——
        /// CurrentSettings.Mixer 是非空属性，这里集中兜底，调用处就不必各自判空。
        /// </summary>
        private VoiceMixerSettings GetOrCreateMixer()
        {
            var settings = Settings.CurrentSettings;
            if (settings.Mixer is null)
            {
                settings.Mixer = new VoiceMixerSettings();
            }

            return settings.Mixer;
        }



        // ---------------------------------------------------------------------
        // 音频合成器：主音量 × 各有效播放通道；只保留真的接到播放器的滑块
        // ---------------------------------------------------------------------

        /// <summary>启动时把设置里的合成器档位灌进界面一次。</summary>
        private void InitializeMixerControls()
        {
            var mixer = GetOrCreateMixer();

            void Apply(double value, Slider slider, TextBlock label)
            {
                slider.Value = Math.Clamp(value, 0, 100);
                label.Text = ((int)Math.Round(slider.Value)).ToString();
            }

            Apply(mixer.Master, MixerMasterSlider, MixerMasterValue);
            Apply(mixer.Voice, MixerVoiceSlider, MixerVoiceValue);
            Apply(mixer.Bgm, MixerBgmSlider, MixerBgmValue);
            Apply(mixer.BgmDuringVoice, MixerBgmDuringVoiceSlider, MixerBgmDuringVoiceValue);
            Apply(mixer.SceneSe, MixerSceneSeSlider, MixerSceneSeValue);
            Apply(mixer.Movie, MixerMovieSlider, MixerMovieValue);
            Apply(mixer.BgvNormal, MixerBgvNormalSlider, MixerBgvNormalValue);

            MixerKeepBgmCheckBox.IsChecked = mixer.KeepBgmDuringVoice;
            ApplyMixerVolumes();
        }

        private void MixerSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (sender is not Slider slider || slider.Tag is not string key)
            {
                return;
            }

            var percent = Math.Round(e.NewValue);
            var mixer = GetOrCreateMixer();

            switch (key)
            {
                case "Master": mixer.Master = percent; break;
                case "Voice": mixer.Voice = percent; break;
                case "Bgm": mixer.Bgm = percent; break;
                case "BgmDuringVoice": mixer.BgmDuringVoice = percent; break;
                case "SceneSe": mixer.SceneSe = percent; break;
                case "Movie": mixer.Movie = percent; break;
                case "BgvNormal": mixer.BgvNormal = percent; break;
                default: return;
            }

            UpdateMixerValueLabel(key, percent);
            ApplyMixerVolumes();
            ScheduleMixerSettingsSave();
        }

        private void MixerKeepBgmCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            GetOrCreateMixer().KeepBgmDuringVoice = MixerKeepBgmCheckBox.IsChecked == true;
            ApplyMixerVolumes();
            ScheduleMixerSettingsSave();
        }

        private void UpdateMixerValueLabel(string key, double percent)
        {
            var text = ((int)percent).ToString();
            switch (key)
            {
                case "Master": MixerMasterValue.Text = text; break;
                case "Voice": MixerVoiceValue.Text = text; break;
                case "Bgm": MixerBgmValue.Text = text; break;
                case "BgmDuringVoice": MixerBgmDuringVoiceValue.Text = text; break;
                case "SceneSe": MixerSceneSeValue.Text = text; break;
                case "Movie": MixerMovieValue.Text = text; break;
                case "BgvNormal": MixerBgvNormalValue.Text = text; break;
            }
        }

        /// <summary>当前是否真的有语音在播（剧情台词或试听），决定 BGM 是否进 ducking 档位。</summary>
        private bool IsVoiceAudible =>
            _storyVoicePlayback.IsPlaying ||
            (_voicePlayingRowId is not null
             && !_voicePreviewPaused
             && !_voiceAwaitingPlayback
             && _projectVoicePreviewPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing
             && !string.Equals(_voiceCompletedRowId, _voicePlayingRowId, StringComparison.Ordinal));

        /// <summary>
        /// 把百分比算成 0~1 的媒体音量。**主音量是乘数**，各通道再乘一次 ——
        /// 这样"主音量拉到 0 全部静音"和"单独调 BGM"同时成立。
        /// </summary>
        private void ApplyMixerVolumes()
        {
            var mixer = GetOrCreateMixer();
            static double P(double percent) => Math.Clamp(percent / 100d, 0d, 1d);

            var master = P(mixer.Master);

            _projectVoicePreviewPlayer.Volume = master * P(mixer.Voice);

            var bgmPercent = IsVoiceAudible && !mixer.KeepBgmDuringVoice
                ? mixer.BgmDuringVoice
                : mixer.Bgm;
            if (BgmPlayerElement?.MediaPlayer is { } musicPlayer)
            {
                musicPlayer.Volume = master * P(bgmPercent);
            }

            // 剧情编辑器的四路音频（BGM / 环境音 / 音效 / 语音）各自对到混音器通道，
            // 这样在编辑器里切分区、播 BGM 就能直接试出音量是否合适。
            var storyBgmVolume = master * P(bgmPercent);
            if (_isStoryPreviewAudioDucking)
            {
                // 正在弹窗里试听素材：BGM 压到 40%，不压住试听那首。
                storyBgmVolume *= StoryPreviewBgmDuckingFactor;
            }

            _storyBgmPlayback.Volume = storyBgmVolume;
            _storyScenePlayback.Volume = master * P(mixer.BgvNormal);
            _storySoundEffectPlayback.Volume = master * P(mixer.SceneSe);
            _storyVoicePlayback.Volume = master * P(mixer.Voice);
            _videoAudioPlayer.Volume = master * P(mixer.Movie);
            _videoPlayer.Volume = master * P(mixer.Movie);
            _storyVideoAudioPlayer.Volume = master * P(mixer.Movie);
            if (_storyVideoPlayer is not null)
            {
                _storyVideoPlayer.Volume = master * P(mixer.Movie);
            }
        }

        /// <summary>
        /// 选择弹窗开始 / 结束试听时调用：把编辑器 BGM 压低 / 恢复。
        /// 音量统一由 <see cref="ApplyMixerVolumes"/> 算，这里只改状态再让它重算一遍。
        /// </summary>
        private void SetStoryPreviewAudioDucking(bool ducking)
        {
            // MediaPlayer 的事件不一定在 UI 线程上回调；这里要改 MediaPlayer 音量、
            // 会连带碰 UI 相关服务，所以统一排回 UI 线程（幂等，重复进来会被状态拦掉）。
            if (!DispatcherQueue.HasThreadAccess)
            {
                DispatcherQueue.TryEnqueue(() => SetStoryPreviewAudioDucking(ducking));
                return;
            }

            if (_isStoryPreviewAudioDucking == ducking)
            {
                return;
            }

            _isStoryPreviewAudioDucking = ducking;
            ApplyMixerVolumes();
        }

        /// <summary>
        /// 滑块的 ValueChanged 会连发几十次，写盘必须防抖 ——
        /// 否则拖一次音量条就是几十次 JSON 落盘。
        /// </summary>
        private void ScheduleMixerSettingsSave()
        {
            _hasPendingMixerSettingsSave = true;
            _mixerSaveTimer ??= DispatcherQueue.CreateTimer();
            _mixerSaveTimer.Interval = TimeSpan.FromMilliseconds(400);
            _mixerSaveTimer.IsRepeating = false;
            _mixerSaveTimer.Tick -= MixerSaveTimer_Tick;
            _mixerSaveTimer.Tick += MixerSaveTimer_Tick;
            _mixerSaveTimer.Stop();
            _mixerSaveTimer.Start();
        }

        private void MixerSaveTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            PersistPendingMixerSettings();
        }

        /// <summary>音频合成器滑块的防抖落盘；窗口关闭前也走这里，避免最后一次拖动丢在 400ms 防抖窗口里。</summary>
        private void PersistPendingMixerSettings()
        {
            if (!_hasPendingMixerSettingsSave)
            {
                return;
            }

            _hasPendingMixerSettingsSave = false;
            _mixerSaveTimer?.Stop();
            try
            {
                SaveAppSettings();
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                AppendLog(LogKind.Warning, "保存音频合成器设置失败，本次更改可能只在当前运行中有效。", error);
            }
        }
    }
}
