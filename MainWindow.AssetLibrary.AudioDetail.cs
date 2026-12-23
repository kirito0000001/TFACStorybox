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
using GalExcleTools.Controls;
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
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>当前音频详情的请求号；每次打开新详情递增，用来丢弃晚到的旧结果。</summary>
        private int _bgmDetailRequest;

        /// <summary>打开音频详情的尝试号；每次调用递增，用来丢弃晚到的播放源加载结果。</summary>
        private int _audioDetailOpenAttempt;

        /// <summary>设置补充说明文本；空串或空白时收起，避免占位空白。</summary>
        private static void SetBgmText(TextBlock target, string? text)
        {
            target.Text = text ?? string.Empty;
            target.Visibility = string.IsNullOrWhiteSpace(text)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        /// <summary>进入剧情编辑器前停掉素材库播放器，避免与编辑器的音频同时发声。</summary>
        private void StopAssetLibraryBgmBeforeStoryEditor() => ReleaseBgmPlayerSource();

        /// <summary>打开音频详情层：播放源加载成功后再切换视图、路径与返回栈。</summary>
        private async Task ShowBgmDetailPageAsync(string path, AudioAssetKind kind, bool fromReplay = false)
        {
            if (_currentAssetLibrary is not { } library || !File.Exists(path))
            {
                return;
            }

            var openWatch = Stopwatch.StartNew();
            var navigationVersion = fromReplay
                ? _assetLibraryNavigationVersion
                : BeginAssetLibraryNavigation();
            var openAttempt = ++_audioDetailOpenAttempt;
            var displayName = AudioAssetService.GetDisplayName(kind);
            var fileName = Path.GetFileName(path);

            bool IsCurrentRequest() =>
                openAttempt == _audioDetailOpenAttempt &&
                navigationVersion == _assetLibraryNavigationVersion &&
                IsCurrentAssetLibrary(library) &&
                AssetLibraryDetailPage.Visibility == Visibility.Visible;

            var sourceWatch = Stopwatch.StartNew();
            MediaSource? source;
            try
            {
                source = await LoadBgmMediaSourceAsync(path);
            }
            catch (Exception error)
            {
                if (IsCurrentRequest())
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        $"无法打开{displayName}详情",
                        "播放器读取这个文件失败，详情页没有打开。",
                        error,
                        $"打开{displayName}详情失败：{fileName}");
                }

                return;
            }

            if (!IsCurrentRequest())
            {
                // 请求已过期（切走或打开了别的音频），丢弃结果。
                return;
            }

            var sourceMilliseconds = sourceWatch.ElapsedMilliseconds;
            if (source is null)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "找不到音频文件", fileName);
                return;
            }

            _playingMusicPath = path;
            _playingAudioKind = kind;
            _bgmDetailRequest++;
            ApplyBgmPlayerSource(source);
            AttachBgmMediaHandlers();

            var prepareWatch = Stopwatch.StartNew();
            BgmDetailTitleText.Text = Path.GetFileNameWithoutExtension(path);
            BgmDetailPathText.Text = path;
            ResetBgmReferencesUi();
            RefreshAssetTagStrip(BgmTagStrip, path);
            var prepareMilliseconds = prepareWatch.ElapsedMilliseconds;

            AssetBrowserHost?.SetCardsVisible(false);
            // 路径栏定位到文件；「在资源管理器打开」会在父目录里选中这一条。
            SetAssetLibraryPath(path);
            // 上一曲/下一曲只替换栈顶：连点之后「上一层」直接回列表，而不是一首首退。
            if (!fromReplay)
            {
                PushAssetLayerEntry(new AssetLibraryLayerEntry(
                    AssetLibraryLayerKind.AudioDetail,
                    AudioPath: path,
                    AudioKind: kind),
                    replaceSameKind: true);
            }

            BgmDetailPage.Visibility = Visibility.Visible;
            UpdateAssetLibraryImportAvailability();
            if (!_suppressAssetLayerPush && !fromReplay)
            {
                PlayLayerSlide(BgmDetailPage, forward: true);
            }

            var adjacentWatch = Stopwatch.StartNew();
            UpdateBgmAdjacentButtons();
            var adjacentMilliseconds = adjacentWatch.ElapsedMilliseconds;
            UpdateBgmPlaybackUi();
            var loadWatch = Stopwatch.StartNew();
            await LoadBgmDetailAsync(path);
            var loadMilliseconds = loadWatch.ElapsedMilliseconds;
            if (!IsCurrentRequest())
            {
                return;
            }

            AppendLog(LogKind.User, $"打开{displayName}详情：{fileName}");
            AppendLog(
                LogKind.Info,
                $"[性能] 打开{displayName}详情：{fileName} {openWatch.ElapsedMilliseconds} ms（准备 {prepareMilliseconds} / 播放源 {sourceMilliseconds} / 导航 {adjacentMilliseconds} / 信息 {loadMilliseconds}）");
        }

        /// <summary>上一曲/下一曲到边界时置灰（列表里第一条/最后一条）。</summary>
        private void UpdateBgmAdjacentButtons()
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null)
            {
                BgmPreviousButton.IsEnabled = false;
                BgmNextButton.IsEnabled = false;
                return;
            }

            var paths = GetAudioNavigationPaths(_playingAudioKind);
            var index = FindPathIndex(paths, _playingMusicPath!);
            BgmPreviousButton.IsEnabled = index > 0;
            BgmNextButton.IsEnabled = index >= 0 && index < paths.Count - 1;
        }

        /// <summary>
        /// 音频详情的上一首/下一首范围：折叠时按卡片顺序展开组员（组内连续），
        /// 展开时按整个目录。和背景图查看器同一套语义。
        /// </summary>
        private IReadOnlyList<string> GetAudioNavigationPaths(AudioAssetKind kind)
        {
            if (_currentAssetLibrary is null)
            {
                return [];
            }

            var paths = AudioAssetService.GetFilePaths(GetAudioFolderPath(_currentAssetLibrary, kind));
            if (IsVariantsExpanded(GetAudioCategoryKey(kind)))
            {
                return paths;
            }

            var groups = AssetVariantGroupingService.BuildGroups(
                paths,
                path => AudioAssetService.ParseFileName(kind, path).Remark);
            return groups.SelectMany(group => group.Paths).ToList();
        }

        /// <summary>播放状态变了（播放 / 暂停 / 自然结束）就同步按钮文案，不再只靠点击时改。</summary>
        private void AttachBgmMediaHandlers()
        {
            if (_bgmMediaHandlersAttached || BgmPlayerElement.MediaPlayer is not { } player)
            {
                return;
            }

            player.MediaEnded += (_, _) => UpdateBgmPlaybackUi();
            player.PlaybackSession.PlaybackStateChanged += (_, _) => UpdateBgmPlaybackUi();
            _bgmMediaHandlersAttached = true;
        }

        private void UpdateBgmPlaybackUi()
        {
            if (!DispatcherQueue.HasThreadAccess)
            {
                DispatcherQueue.TryEnqueue(UpdateBgmPlaybackUi);
                return;
            }

            var state = BgmPlayerElement.MediaPlayer?.PlaybackSession.PlaybackState;
            BgmPlayPauseButton.Content =
                state == Windows.Media.Playback.MediaPlaybackState.Playing ? "暂停" : "播放";
        }

        /// <summary>
        /// 离开音频详情或整个素材库页时停播。挂 Visibility 回调而不是改每个切页方法 ——
        /// 详情被收起（上一层/回分类）或父页被收起（切到工作台/设置）都会触发。
        /// </summary>
        private void RegisterBgmPlaybackLeaveHandlers()
        {
            BgmDetailPage.RegisterPropertyChangedCallback(
                UIElement.VisibilityProperty,
                (_, _) =>
                {
                    if (BgmDetailPage.Visibility == Visibility.Collapsed)
                    {
                        StopAssetLibraryBgmPlayback();
                    }
                });
            AssetLibraryDetailPage.RegisterPropertyChangedCallback(
                UIElement.VisibilityProperty,
                (_, _) =>
                {
                    if (AssetLibraryDetailPage.Visibility == Visibility.Collapsed)
                    {
                        StopAssetLibraryBgmPlayback();
                    }
                });
        }

        private void StopAssetLibraryBgmPlayback()
        {
            if (_playingMusicPath is null && BgmPlayerElement?.Source is null)
            {
                return;
            }

            ReleaseBgmPlayerSource();
            _playingMusicPath = null;
        }

        private void BgmPlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            var isPlaying = BgmPlayerElement.MediaPlayer.PlaybackSession.PlaybackState
                == Windows.Media.Playback.MediaPlaybackState.Playing;
            if (isPlaying)
            {
                BgmPlayerElement.MediaPlayer.Pause();
            }
            else
            {
                BgmPlayerElement.MediaPlayer.Play();
            }

            BgmPlayPauseButton.Content = isPlaying ? "播放" : "暂停";
            PlaySelectionSound();
            AppendLog(
                LogKind.User,
                $"{(isPlaying ? "暂停" : "播放")}音频：{Path.GetFileName(_playingMusicPath ?? string.Empty)}");
        }

        private async void BgmPreviousButton_Click(object sender, RoutedEventArgs e) => await ShowAdjacentMusicAsync(-1);

        private async void BgmNextButton_Click(object sender, RoutedEventArgs e) => await ShowAdjacentMusicAsync(1);

        private async void BgmDetailReplaceButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null)
            {
                return;
            }

            var library = _currentAssetLibrary;
            var path = _playingMusicPath;
            var kind = _playingAudioKind;
            var detailRequest = _bgmDetailRequest;
            if (!await ReplaceAudioAsync(kind, path) || !File.Exists(path))
            {
                return;
            }

            if (!IsSameBgmDetail(library, kind, path, detailRequest))
            {
                return;
            }

            await ShowBgmDetailPageAsync(path, kind);
        }

        /// <summary>重命名当前音频：双字段弹窗改文件名后重开详情，不压新层。</summary>
        private async void BgmDetailRemarkButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null)
            {
                return;
            }

            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var path = _playingMusicPath;
            var detailRequest = _bgmDetailRequest;
            ReleaseBgmPlayerSource();
            var updatedPath = await RenameAudioAsync(kind, path);
            if (string.IsNullOrWhiteSpace(updatedPath) || !File.Exists(updatedPath))
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    await ReloadBgmPlayerSourceAsync(path);
                }

                return;
            }

            if (!IsSameBgmDetail(library, kind, updatedPath, detailRequest))
            {
                return;
            }

            UpdateCurrentAudioDetailLayerPath(updatedPath, kind);
            await RefreshBgmDetailWithoutPushAsync(updatedPath, kind);
        }

        /// <summary>重开音频详情但不压新层，用于改名或后处理后的当前详情刷新。</summary>
        private async Task RefreshBgmDetailWithoutPushAsync(string path, AudioAssetKind kind)
        {
            var previousSuppress = _suppressAssetLayerPush;
            _suppressAssetLayerPush = true;
            try
            {
                await ShowBgmDetailPageAsync(path, kind);
            }
            finally
            {
                _suppressAssetLayerPush = previousSuppress;
            }
        }

        private async void BgmDetailDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null)
            {
                return;
            }

            var library = _currentAssetLibrary;
            var path = _playingMusicPath;
            var kind = _playingAudioKind;
            var navigationVersion = _assetLibraryNavigationVersion;
            var detailRequest = _bgmDetailRequest;
            // 取消确认时不打断播放；真正删除前由 DeleteAudioAsync 释放播放器。
            var deleted = await DeleteAudioAsync(kind, path);
            if (!deleted)
            {
                // 删除可能在释放播放器后失败（例如文件仍被占用）；文件还在时重开详情，
                // 避免留在已没有播放源、仍挂旧路径的页面。
                if (_playingMusicPath is null &&
                    File.Exists(path) &&
                    navigationVersion == _assetLibraryNavigationVersion &&
                    detailRequest == _bgmDetailRequest &&
                    _currentAssetLibrary is not null &&
                    PathsEqual(_currentAssetLibrary.Path, library.Path))
                {
                    await ShowBgmDetailPageAsync(path, kind);
                }

                return;
            }

            if (navigationVersion != _assetLibraryNavigationVersion ||
                detailRequest != _bgmDetailRequest ||
                _currentAssetLibrary is null ||
                !PathsEqual(_currentAssetLibrary.Path, library.Path))
            {
                return;
            }

            _playingMusicPath = null;
            await GoBackOneAssetLayerAsync();
        }

        /// <summary>停止播放并释放详情播放器对文件的占用。</summary>
        private void ReleaseBgmPlayerSource()
        {
            try
            {
                BgmPlayerElement.MediaPlayer.Pause();
                BgmPlayerElement.Source = null;
                BgmPlayPauseButton.Content = "播放";
            }
            catch (Exception error)
            {
                ToolboxLog.Warn("释放 BGM 播放器失败", error);
            }
        }

        /// <summary>用外部音频编辑器打开当前文件。</summary>
        private void BgmEditAudioButton_Click(object sender, RoutedEventArgs e)
        {
            if (_playingMusicPath is null || !File.Exists(_playingMusicPath))
            {
                return;
            }

            var editorTag = (sender as FrameworkElement)?.Tag as string;
            var editorPath = editorTag switch
            {
                "soundcraft" => SoundCraftAudioEditorPath,
                "audition" => AuditionAudioEditorPath,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(editorPath))
            {
                return;
            }

            OpenInExternalAudioEditor(_playingMusicPath, editorPath);
        }

        /// <summary>刷新「还原初始文件」这一行的可用状态与文案。</summary>
        private void RefreshBgmRestoreRow(string path)
        {
            var hasOriginal = HasBgmOriginal(path);
            BgmRestoreButton.Label = "还原初始文件";
            BgmRestoreButton.Value = hasOriginal ? "可还原" : "无初始文件";
            BgmRestoreButton.IsReadOnly = !hasOriginal;
        }

        /// <summary>用原始版覆盖当前文件，成功后删除备份。</summary>
        private async void BgmRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null)
            {
                return;
            }

            var library = _currentAssetLibrary;
            var kind = _playingAudioKind;
            var path = _playingMusicPath;
            var displayName = AudioAssetService.GetDisplayName(kind);
            var fileName = Path.GetFileName(path);
            var original = GetBgmOriginalPath(library, kind, path);
            var detailRequest = _bgmDetailRequest;
            if (!File.Exists(original))
            {
                return;
            }

            var confirmed = await ToolboxDialog.ConfirmAsync(
                RootGrid.XamlRoot,
                "还原初始文件",
                $"将用规整前的原始版覆盖「{fileName}」，当前规整结果会丢失。",
                "还原",
                "取消");
            if (!confirmed)
            {
                return;
            }

            try
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    ReleaseBgmPlayerSource();
                }

                await Task.Run(() =>
                {
                    File.Copy(original, path, overwrite: true);
                    File.Delete(original);
                });
                AppendLog(LogKind.User, $"还原{displayName}初始文件：{fileName}");

                if (!IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    return;
                }

                // 文件内容已变化，缓存条目按大小 + 修改时间自动失效，这里重新读取详情。
                await LoadBgmDetailAsync(path);
                if (!IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    return;
                }

                await ReloadBgmPlayerSourceAsync(path);
                ShowFloatingTip(InfoBarSeverity.Success, "已还原初始文件", fileName);
            }
            catch (Exception error)
            {
                if (IsSameBgmDetail(library, kind, path, detailRequest))
                {
                    SetBgmText(BgmStatusText, $"还原失败：{error.Message}");
                }

                AppendLog(LogKind.Warning, $"还原{displayName}初始文件失败：{fileName}", error);
            }
        }

        /// <summary>
        /// 把曲目绑到素材库播放器。给了 <paramref name="shouldApply"/> 时，
        /// 等 <see cref="StorageFile.GetFileFromPathAsync"/> 回来先确认请求仍有效再落源。
        /// </summary>
        private async Task<bool> ReloadBgmPlayerSourceAsync(string audioPath, Func<bool>? shouldApply = null)
        {
            var source = await LoadBgmMediaSourceAsync(audioPath);
            if (source is null || (shouldApply is not null && !shouldApply()))
            {
                return false;
            }

            ApplyBgmPlayerSource(source);
            return true;
        }

        private static async Task<MediaSource?> LoadBgmMediaSourceAsync(string audioPath)
        {
            if (!File.Exists(audioPath))
            {
                return null;
            }

            var file = await StorageFile.GetFileFromPathAsync(audioPath);
            return MediaSource.CreateFromStorageFile(file);
        }

        private void ApplyBgmPlayerSource(MediaSource source)
        {
            BgmPlayerElement.Source = source;
            BgmPlayPauseButton.Content = "播放";
        }

        /// <summary>发起操作时的音频详情是否仍停留在原处（同一素材库、类别、文件与请求号）。</summary>
        private bool IsSameBgmDetail(
            AssetLibraryInfo library,
            AudioAssetKind kind,
            string path,
            int detailRequest)
        {
            return detailRequest == _bgmDetailRequest &&
                _currentAssetLibrary is not null &&
                PathsEqual(_currentAssetLibrary.Path, library.Path) &&
                _playingAudioKind == kind &&
                _playingMusicPath is not null &&
                PathsEqual(_playingMusicPath, path);
        }

        /// <summary>音频操作复用根 Grid 上的全局忙碌遮罩。</summary>
        private void SetBgmBusy(bool busy, string message = "正在处理…")
            => SetVoiceBusyOverlay(busy, message);

        /// <summary>播放器事件只挂一次（换曲不重复挂）。</summary>
        private bool _bgmMediaHandlersAttached;

        /// <summary>在当前分类的导航范围内向前或向后切一条音频。</summary>
        private async Task ShowAdjacentMusicAsync(int direction)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null)
            {
                return;
            }

            var orderedPaths = GetAudioNavigationPaths(_playingAudioKind);
            var currentIndex = FindPathIndex(orderedPaths, _playingMusicPath!);
            if (currentIndex < 0)
            {
                return;
            }

            var nextIndex = currentIndex + direction;
            if (nextIndex < 0 || nextIndex >= orderedPaths.Count)
            {
                return;
            }

            PlaySelectionSound();
            await ShowBgmDetailPageAsync(orderedPaths[nextIndex], _playingAudioKind);
        }
    }
}
