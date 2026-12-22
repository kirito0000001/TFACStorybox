using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private async Task PlayCurrentStoryVoiceFromUiAsync()
        {
            StopStoryVoicePlayback();
            if (_currentProject is null || _currentStoryChapter is null || _storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex];
            var rowKey = ProjectTextDataService.BuildStableTextRowId(
                _currentStoryChapter.Code,
                row.StableId);
            var voicePath = _projectVoiceMapState.GetPath(rowKey, StoryVoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
            {
                return;
            }

            try
            {
                await _storyVoicePlayback.PlayAsync(voicePath, restartCurrent: true);
            }
            catch (Exception ex)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "语音播放失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"故事编辑器语音播放失败：{rowKey}");
            }
        }

        private void StopStoryVoicePlayback()
        {
            _storyVoicePlayback.Stop();
        }

        /// <summary>
        /// 「本句」面板的语音行：跳到文本语音页，并定位到当前这一句。
        ///
        /// 定位只认 StableId（和语音页 → 编辑器的反向跳转同一套口径）：
        /// 行号会因插入/删除漂移，猜错行比不跳更糟。
        /// </summary>
        private async void StoryVoiceRow_Click(object sender, RoutedEventArgs e)
        {
            if (_isStoryDebugModeEnabled)
            {
                return;
            }

            try
            {
                await OpenVoiceToolForCurrentStoryRowAsync();
            }
            catch (Exception ex)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "打开语音设置失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "从剧情编辑器打开语音设置失败");
            }
        }

        private async Task OpenVoiceToolForCurrentStoryRowAsync()
        {
            if (_currentProject is null || _currentStoryChapter is null || _storyRows.Count == 0)
            {
                return;
            }

            var chapter = _currentStoryChapter;
            var stableId = _storyRows[Math.Clamp(_currentStoryRowIndex, 0, _storyRows.Count - 1)].StableId;
            if (string.IsNullOrWhiteSpace(stableId))
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "无法定位这一句",
                    "这一句还没有稳定行号，先在编辑器里改一下再试。");
                return;
            }

            // 语音页读的是 story.document.json：先把当前句落盘，否则刚改的文本 / 新行还不在表里。
            SaveCurrentStoryRow();
            _storyEditSaveTimer?.Stop();
            await _storySaveCoordinator.FlushAsync();

            // 只重载当前章节的文本行，避免为了定位把整个项目重读一遍。
            ReloadProjectTextRowsForChapter(chapter);

            // 筛选是"上一次看的范围"，留着会把目标行藏起来。
            _voiceRowFilter = VoiceRowFilter.All;
            _voiceRowFilterSpeaker = null;
            // 上一次如果停在批量模式，点这一行的语音按钮会变成"选中"而不是换文件。
            ExitVoiceBatchMode();

            _textToolStoryReturnChapter = chapter;
            _textToolStoryReturnStableId = stableId;
            _pendingVoiceLocateRowId = null;
            StopStoryEditorAudio();
            OpenProjectTextTool(ProjectTextToolMode.Voice, chapter, fromStoryEditor: true);
            // 左栏跟到「语音」由 ShowShellPage 一并处理。
            LocateProjectTextVoiceRow(stableId, chapter.Code);
        }

        private async Task PlayCurrentStoryBgmFromUiAsync()
        {
            // BGM 开始/停止的取值可能被改名（代号可改），先刷新语义取值再判。
            RefreshStoryFunctionSemantics();
            if (IsCurrentStoryFunction(StoryBgmStopValue))
            {
                _storyBgmPlaybackSuppressed = true;
                PauseStoryBgm();
                return;
            }

            if (_storyBgmPlaybackSuppressed)
            {
                return;
            }

            try
            {
                await PlayCurrentStoryBgmAsync();
            }
            catch (Exception ex)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "BGM播放失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "故事编辑器 BGM 播放失败。");
            }
        }

        private MediaPlayer? _storyVideoPlayer;
        private bool _storyVideoPlayerInitialized;
        private int _storyVideoPlaybackAttempt;
        private readonly MediaPlayer _storyVideoAudioPlayer = new() { AutoPlay = false };
        private DispatcherQueueTimer? _storyVideoAudioSyncTimer;

        /// <summary>
        /// 「播放视频」函数：取值 <c>MedPlay_n</c>，n 是**视频分类的顺序下标**。
        /// 触发时把视频盖在预览区播一次；换句 / 离开编辑器时由 <see cref="StopStoryVideoPlayback"/> 收掉。
        /// </summary>
        private async Task PlayStoryVideoFunctionsAsync(string functionValue)
        {
            if (_currentStoryAssetLibrary is null)
            {
                return;
            }

            var indicator = StoryFunctionService.ResolveVideoIndicator(GetStoryFunctions());
            foreach (var function in StoryFunctionService.SplitFunctionValues(functionValue))
            {
                if (!StoryFunctionService.TryParseVideoIndex(function, out var index, indicator))
                {
                    continue;
                }

                var paths = VideoAssetService.GetFilePaths(GetVideoFolderPath(_currentStoryAssetLibrary));
                if (index < 0 || index >= paths.Count)
                {
                    // 按约定不该出现（取值弹窗只列现有视频）；真要越界就安静跳过，不打扰切句。
                    return;
                }

                await PlayStoryVideoAsync(paths[index]);
                return; // 一句里只播第一个视频
            }
        }

        private async Task PlayStoryVideoAsync(string videoPath)
        {
            var attempt = ++_storyVideoPlaybackAttempt;
            try
            {
                EnsureStoryVideoPlayer();
                var file = await StorageFile.GetFileFromPathAsync(videoPath);
                if (attempt != _storyVideoPlaybackAttempt)
                {
                    return;
                }

                _storyVideoPlayer!.Source = MediaSource.CreateFromStorageFile(file);
                await ConfigureStoryVideoAudioAsync(videoPath, attempt);
                if (attempt != _storyVideoPlaybackAttempt)
                {
                    return;
                }

                StoryVideoOverlay.Visibility = Visibility.Visible;
                _storyVideoPlayer.Play();
                if (_storyVideoAudioPlayer.Source is not null)
                {
                    try
                    {
                        SyncStoryVideoAudioPosition();
                        _storyVideoAudioPlayer.Play();
                        _storyVideoAudioSyncTimer?.Start();
                    }
                    catch (Exception error)
                    {
                        ToolboxLog.Warn("同步播放剧情视频音轨失败", error);
                    }
                }

                ShowStoryStatus(InfoBarSeverity.Informational, "播放视频", Path.GetFileName(videoPath));
            }
            catch (Exception ex)
            {
                if (attempt != _storyVideoPlaybackAttempt)
                {
                    return;
                }

                StopStoryVideoPlayback();
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "视频播放失败",
                    Path.GetFileName(videoPath),
                    ex,
                    $"剧情编辑器视频播放失败：{videoPath}");
            }
        }

        /// <summary>
        /// 剧情预览里视频的配套音轨：规整后的视频本身没有声音，需要播「视频/音轨」下的 WAV；
        /// 视频还自带声轨时直接用视频自己的声音，避免双声。
        /// </summary>
        private async Task ConfigureStoryVideoAudioAsync(string videoPath, int attempt)
        {
            StopStoryVideoAudioPlayback();
            if (_currentStoryAssetLibrary is not { } library)
            {
                return;
            }

            var audioPath = VideoAssetService.GetAudioPath(GetVideoFolderPath(library), videoPath);
            if (!File.Exists(audioPath))
            {
                return;
            }

            VideoProbeResult probe;
            try
            {
                probe = await GetVideoProbeAsync(library, videoPath);
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"探测剧情视频音轨失败：{videoPath}", error);
                return;
            }

            if (attempt != _storyVideoPlaybackAttempt || probe.Info.HasAudioStream)
            {
                return;
            }

            try
            {
                var file = await StorageFile.GetFileFromPathAsync(audioPath);
                if (attempt != _storyVideoPlaybackAttempt)
                {
                    return;
                }

                _storyVideoAudioPlayer.Source = MediaSource.CreateFromStorageFile(file);
                ApplyMixerVolumes();
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"挂载剧情视频音轨失败：{audioPath}", error);
            }
        }

        private void StopStoryVideoAudioPlayback()
        {
            _storyVideoAudioSyncTimer?.Stop();
            try
            {
                _storyVideoAudioPlayer.Pause();
                _storyVideoAudioPlayer.Source = null;
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("停止剧情视频音轨失败", error);
            }
        }

        private void SyncStoryVideoAudioPosition()
        {
            if (_storyVideoPlayer is null || _storyVideoAudioPlayer.Source is null)
            {
                return;
            }

            var videoPosition = _storyVideoPlayer.PlaybackSession.Position;
            var audioPosition = _storyVideoAudioPlayer.PlaybackSession.Position;
            if (Math.Abs((audioPosition - videoPosition).TotalMilliseconds) <= 80)
            {
                return;
            }

            try
            {
                _storyVideoAudioPlayer.PlaybackSession.Position = videoPosition;
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("对齐剧情视频音轨进度失败", error);
            }
        }

        private void EnsureStoryVideoPlayer()
        {
            if (_storyVideoPlayerInitialized)
            {
                return;
            }

            _storyVideoPlayerInitialized = true;
            _storyVideoPlayer = new MediaPlayer { AutoPlay = false };
            _storyVideoPlayer.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(StopStoryVideoPlayback);
            _storyVideoPlayer.MediaFailed += (_, args) => DispatcherQueue.TryEnqueue(() =>
            {
                StopStoryVideoPlayback();
                ShowStoryStatus(InfoBarSeverity.Warning, "视频播放失败", args.ErrorMessage);
            });
            _storyVideoAudioPlayer.MediaFailed += (_, args) => DispatcherQueue.TryEnqueue(() =>
            {
                StopStoryVideoAudioPlayback();
                ToolboxLog.Warn($"剧情预览视频音轨播放失败：{args.ErrorMessage}");
            });
            StoryVideoPlayerElement.SetMediaPlayer(_storyVideoPlayer);
            _storyVideoAudioSyncTimer = DispatcherQueue.CreateTimer();
            _storyVideoAudioSyncTimer.Interval = TimeSpan.FromMilliseconds(500);
            _storyVideoAudioSyncTimer.Tick += (_, _) => SyncStoryVideoAudioPosition();
            ApplyMixerVolumes();
        }

        private void HideStoryVideoOverlay()
        {
            StoryVideoOverlay.Visibility = Visibility.Collapsed;
        }

        /// <summary>视频盖住了预览区，点一下提前关掉（不等它放完）—— 长视频不至于卡住编辑。</summary>
        private void StoryVideoOverlay_Tapped(object sender, TappedRoutedEventArgs e)
        {
            StopStoryVideoPlayback();
            e.Handled = true;
        }

        private void StopStoryVideoPlayback()
        {
            _storyVideoPlaybackAttempt++;
            if (_storyVideoPlayer is not null)
            {
                _storyVideoPlayer.Pause();
                _storyVideoPlayer.Source = null;
            }

            StopStoryVideoAudioPlayback();
            HideStoryVideoOverlay();
        }

        private async Task ApplyCurrentStoryRowMediaAndFunctionAsync()
        {
            if (_storyRows.Count == 0)
            {
                return;
            }

            // 换句 / 改完重放：上一句的视频先收掉，后面这句真有 MedPlay 再重新盖上来。
            StopStoryVideoPlayback();

            var functionValue = _storyRows[_currentStoryRowIndex].Get("Custom").Trim();
            foreach (var function in StoryFunctionService.SplitFunctionValues(functionValue))
            {
                if (StoryFunctionService.TryParseBackgroundTransitionMode(function, out var transitionMode))
                {
                    _storyBackgroundTransitionMode = transitionMode;
                }
            }

            _storySoundEffectPlayback.Stop();
            await PlayStorySoundEffectFunctionsAsync(functionValue);

            // 视频和"停 BGM"互不影响：先播视频，再走 BGM 分支（否则带 BGM_Stop 的句子会把视频吞掉）。
            await PlayStoryVideoFunctionsAsync(functionValue);

            if (StoryFunctionService.ContainsExactFunction(functionValue, StoryBgmStopValue))
            {
                _storyBgmPlaybackSuppressed = true;
                PauseStoryBgm();
                ShowStoryFunctionTriggeredStatus(functionValue);
                await PlayCurrentStorySceneFromUiAsync();
                return;
            }

            await PlayCurrentStoryBgmFromUiAsync();
            await PlayCurrentStorySceneFromUiAsync();
            if (!string.IsNullOrWhiteSpace(functionValue))
            {
                await PreviewStoryFunctionAsync(functionValue);
            }
        }

        private async Task PlayStorySoundEffectFunctionsAsync(string functionValue)
        {
            if (_currentStoryAssetLibrary is null)
            {
                return;
            }

            var soundEffectPaths = AudioAssetService.GetFilePaths(GetSoundEffectFolderPath(_currentStoryAssetLibrary));
            // 特殊音效函数的主代号可以改：从函数表里拿当前代号。
            var soundEffectIndicator = StoryFunctionService.ResolveSoundEffectIndicator(GetStoryFunctions());
            foreach (var function in StoryFunctionService.SplitFunctionValues(functionValue))
            {
                if (!StoryFunctionService.TryParseSoundEffectIndex(function, out var index, soundEffectIndicator))
                {
                    continue;
                }

                if (index < 0 || index >= soundEffectPaths.Count)
                {
                    ShowStoryStatus(
                        InfoBarSeverity.Warning,
                        "特殊音效未播放",
                        $"Scene 索引 {index} 没有匹配到素材，当前共有 {soundEffectPaths.Count} 个特殊音效。");
                    continue;
                }

                try
                {
                    await _storySoundEffectPlayback.PlayAsync(soundEffectPaths[index], restartCurrent: true);
                }
                catch (Exception ex)
                {
                    ShowStoryStatus(
                        InfoBarSeverity.Error,
                        "特殊音效播放失败",
                        "错误详情已复制到剪贴板，并写入 Log。",
                        ex,
                        $"故事编辑器特殊音效播放失败：Scene_{index}");
                }
            }
        }

        private async Task PreviewStoryFunctionAsync(string functionValue)
        {
            ShowStoryFunctionTriggeredStatus(functionValue);
            if (StoryFunctionService.ContainsExactFunction(functionValue, StoryBgmStartValue))
            {
                _storyBgmPlaybackSuppressed = false;
                await PlayCurrentStoryBgmFromUiAsync();
            }
        }

        private bool IsCurrentStoryFunction(string functionName)
        {
            return _storyRows.Count > 0 &&
                StoryFunctionService.ContainsExactFunction(_storyRows[_currentStoryRowIndex].Get("Custom"), functionName);
        }

        private void ShowStoryFunctionTriggeredStatus(string functionValue)
        {
            UpdateStoryFunctionInspector(functionValue);
        }

        private void ClearStoryFunctionTips()
        {
            _storyEditorViewModel.SetCurrentFunctionItems([]);
            _storyEditorViewModel.HasCurrentTransitionFunction = false;
            _storyEditorViewModel.CurrentTransitionText =
                StoryFunctionService.GetBackgroundTransitionModeDisplay(_storyBackgroundTransitionMode);
        }

        /// <summary>
        /// 刷新"函数列 + 转场"这一块（媒体播放那条路只调这个，不枚举素材目录）。
        ///
        /// 判定与文案在 <see cref="StoryRowInspectorService.BuildFunctionInspector"/>：
        /// 转场函数不展开、算"本句先应用"；没登记的函数要标出来。
        /// 这里只负责把模式落回窗口状态、把文字赋给 ViewModel。
        /// </summary>
        private void UpdateStoryFunctionInspector(string functionValue)
        {
            var functions = GetStoryFunctions();
            _storyPersistentState.Semantics = StoryFunctionService.ResolveSemantics(functions);
            var inspector = StoryRowInspectorService.BuildFunctionInspector(
                functionValue,
                functions,
                _storyBackgroundTransitionMode,
                _storyPersistentState.Semantics.TransitionIndicator,
                GetStorySoundEffectChoices(),
                GetStoryVideoChoices(),
                GetStoryItemChoices());
            _storyBackgroundTransitionMode = inspector.TransitionMode;
            _storyEditorViewModel.CurrentTransitionText = inspector.TransitionText;
            _storyEditorViewModel.HasCurrentTransitionFunction = inspector.HasTransitionFunction;
            _storyEditorViewModel.SetCurrentFunctionItems(inspector.FunctionRows);
        }

        /// <summary>
        /// 前缀状态表（BGM 有没有被 <c>BGM_Stop</c> 关掉 / 到这一句为止的转场模式）的宿主。
        ///
        /// 规则本身和缓存都在 <see cref="StoryPersistentStateService"/> 里 —— 它一行界面代码都没有，
        /// 窗口这边只剩两件事：**什么时候作废**（文档改了 / 换了章），以及把查到的值塞进播放状态。
        /// 详细口径（为什么整表算一次、为什么换句不作废）见那个 Service 的注释。
        /// </summary>
        private readonly StoryPersistentStateService _storyPersistentState = new();

        /// <summary>文档/行被改动时调用 —— 下一次需要时会整表重建。</summary>
        private void InvalidateStoryPersistentStateCache()
        {
            _storyPersistentState.Invalidate();
        }

        private void RebuildStoryPersistentFunctionState(int rowIndex)
        {
            if (_storyRows.Count == 0)
            {
                _storyBgmPlaybackSuppressed = false;
                _storyBackgroundTransitionMode = 0;
                return;
            }

            // BGM / 转场的代号可以被用户改：先把"当前函数表里的约定值"刷进去，再查前缀状态。
            RefreshStoryFunctionSemantics();
            var index = Math.Clamp(rowIndex, 0, _storyRows.Count - 1);
            _storyBgmPlaybackSuppressed = _storyPersistentState.IsBgmSuppressed(_storyRows, index);
            _storyBackgroundTransitionMode = _storyPersistentState.GetTransitionMode(_storyRows, index);
            if (_storyBgmPlaybackSuppressed)
            {
                PauseStoryBgm();
            }
        }

        /// <summary>
        /// 把函数表里"程序语义取值"（BGM 开始/停止、转场代号）刷到前缀状态服务里。
        ///
        /// BGM 的代号和分支代号现在都可以改（<c>Music_Begin</c> 这种），工具判断"BGM 开没开"
        /// 不能再靠字面量，只能问函数卡。改名后前缀状态会自动作废重算。
        /// </summary>
        private void RefreshStoryFunctionSemantics()
        {
            _storyPersistentState.Semantics = _currentStoryAssetLibrary is null
                ? StoryFunctionSemantics.Default
                : StoryFunctionService.ResolveSemantics(GetStoryFunctions());
        }

        private string StoryBgmStartValue => _storyPersistentState.Semantics.BgmStartValue;

        private string StoryBgmStopValue => _storyPersistentState.Semantics.BgmStopValue;

        private async Task PlayCurrentStoryBgmAsync()
        {
            if (_storyBgmPlaybackSuppressed || IsCurrentStoryFunction(StoryBgmStopValue))
            {
                PauseStoryBgm();
                return;
            }

            if (_currentStoryAssetLibrary is null || _storyRows.Count == 0)
            {
                StopStoryBgm();
                ShowStoryStatus(InfoBarSeverity.Warning, "BGM未播放", "当前项目没有可用的绑定素材库。");
                return;
            }

            var bgmPaths = AudioAssetService.GetFilePaths(GetMusicFolderPath(_currentStoryAssetLibrary));
            var rawIndex = ParseInt(_storyRows[_currentStoryRowIndex].Get("BGM"));
            var index = ResolveStoryAssetIndex(rawIndex, bgmPaths.Count);
            if (index is null)
            {
                StopStoryBgm();
                ShowStoryStatus(InfoBarSeverity.Warning, "BGM未播放", $"BGM 索引 {rawIndex} 没有匹配到素材。");
                return;
            }

            var bgmPath = bgmPaths[index.Value];
            if (_storyBgmPlaybackSuppressed || IsCurrentStoryFunction(StoryBgmStopValue))
            {
                PauseStoryBgm();
                return;
            }

            await _storyBgmPlayback.PlayAsync(bgmPath);
        }

        private void StopStoryBgm()
        {
            _storyBgmPlayback.Stop();
        }

        private void PauseStoryBgm()
        {
            _storyBgmPlayback.Pause();
        }

        private async Task PlayCurrentStorySceneFromUiAsync()
        {
            try
            {
                await PlayCurrentStorySceneAsync();
            }
            catch (Exception ex)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Error,
                    "环境音播放失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "故事编辑器环境音播放失败。");
            }
        }

        private async Task PlayCurrentStorySceneAsync()
        {
            if (_currentStoryAssetLibrary is null || _storyRows.Count == 0)
            {
                StopStoryScene();
                return;
            }

            var scenePaths = AudioAssetService.GetFilePaths(GetAmbientSoundFolderPath(_currentStoryAssetLibrary));
            var rawIndex = ParseInt(_storyRows[_currentStoryRowIndex].Get("Scene"));
            var index = ResolveStoryAssetIndex(rawIndex, scenePaths.Count);
            if (index is null)
            {
                StopStoryScene();
                if (rawIndex > 0 || scenePaths.Count > 0)
                {
                    ShowStoryStatus(InfoBarSeverity.Warning, "环境音未播放", $"Scene 索引 {rawIndex} 没有匹配到素材。");
                }
                return;
            }

            var scenePath = scenePaths[index.Value];
            await _storyScenePlayback.PlayAsync(scenePath);
        }

        private void StopStoryScene()
        {
            _storyScenePlayback.Stop();
        }

        private void StopStoryEditorAudio()
        {
            _storyBgmPlaybackSuppressed = false;
            StopStoryBgm();
            StopStoryScene();
            StopStoryVoicePlayback();
            _storySoundEffectPlayback.Stop();
            StopStoryVideoPlayback();
        }

        /// <summary>素材号 → 列表下标；空列表、越界或负数都算没有这个素材。</summary>
        private static int? ResolveStoryAssetIndex(int rawIndex, int assetCount)
        {
            return StoryRowInspectorService.ResolveAssetIndex(rawIndex, assetCount);
        }

    }
}
