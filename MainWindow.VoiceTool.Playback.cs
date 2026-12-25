using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>播放状态变了：确认真的出声了，才让绿条开始走。</summary>
        private void HandleVoicePlaybackStateChanged()
        {
            ApplyMixerVolumes();
            if (!_voiceAwaitingPlayback)
            {
                return;
            }

            var session = _projectVoicePreviewPlayer.PlaybackSession;
            if (session.PlaybackState != MediaPlaybackState.Playing || session.BufferingProgress < 1d)
            {
                return;
            }

            BeginVoiceProgress();
        }

        /// <summary>结束"等起播"，把绿条对齐到真实位置后开始推进。</summary>
        private void BeginVoiceProgress()
        {
            _voiceAwaitingPlayback = false;
            _voiceStartWatchdog?.Stop();
            ApplyMixerVolumes();

            // 先对齐一次：缓冲期间 Position 可能已经挪了一点，直接让绿条跳到位，
            // 而不是从 0 慢慢追（那样又会"看着比声音快"）。
            UpdateVoicePlaybackProgress();
            StartVoiceProgressTimer();
        }

        /// <summary>点下播放后开始等：状态回调没来也不能让绿条永远不走。</summary>
        private void AwaitVoicePlaybackStart()
        {
            _voiceAwaitingPlayback = true;
            // 语音开播：BGM 按「语音播放时」的档位压低（音频合成器里的 ducking）。
            ApplyMixerVolumes();
            StopVoiceProgressTimer();

            _voiceStartWatchdog ??= CreateVoiceStartWatchdog();
            _voiceStartWatchdog.Stop();
            _voiceStartWatchdog.Start();
        }

        private DispatcherQueueTimer CreateVoiceStartWatchdog()
        {
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (_voiceAwaitingPlayback)
                {
                    BeginVoiceProgress();
                }
            };
            return timer;
        }

        private void StartVoiceProgressTimer()
        {
            _voiceProgressTimer ??= CreateVoiceProgressTimer();
            _voiceProgressTimer.Stop();
            _voiceProgressTimer.Start();
        }

        private void StopVoiceProgressTimer()
        {
            _voiceProgressTimer?.Stop();
        }

        private DispatcherQueueTimer CreateVoiceProgressTimer()
        {
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(16);
            timer.IsRepeating = true;
            timer.Tick += (_, _) => UpdateVoicePlaybackProgress();
            return timer;
        }

        /// <summary>当前筛选后的可见行，顺序即显示顺序；批量拖放按此顺序落位。</summary>
        private List<ProjectTextRow> _visibleVoiceRows = [];
        private readonly Dictionary<string, ProjectTextRow> _visibleVoiceRowsById =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>更新当前可见行及其按行 Id 的索引，供菜单、拖放与定位直接查找。</summary>
        private void SetVisibleVoiceRows(List<ProjectTextRow> rows)
        {
            _visibleVoiceRows = rows;
            _visibleVoiceRowsById.Clear();
            foreach (var row in rows)
            {
                _visibleVoiceRowsById[row.Id] = row;
            }
        }

        /// <summary>拖动悬停行变化时收掉上一条悬停白条，点亮当前行。</summary>
        private void SetVoiceDropHover(string rowId)
        {
            if (string.Equals(_voiceDropHoverRowId, rowId, StringComparison.Ordinal))
            {
                return;
            }

            var previous = _voiceDropHoverRowId;
            _voiceDropHoverRowId = rowId;

            if (previous is not null)
            {
                RestoreVoiceProgressVisual(previous);
            }

            ShowVoiceProgressBar(rowId);
        }

        private void ClearVoiceDropHover(string rowId)
        {
            if (!string.Equals(_voiceDropHoverRowId, rowId, StringComparison.Ordinal))
            {
                return;
            }

            _voiceDropHoverRowId = null;
            RestoreVoiceProgressVisual(rowId);
        }

        /// <summary>把某一行恢复成"它本该有的样子"：播放中/已播过的保持，其余收掉。</summary>
        private void RestoreVoiceProgressVisual(string rowId)
        {
            if (string.Equals(_voicePlayingRowId, rowId, StringComparison.Ordinal))
            {
                return;
            }

            if (string.Equals(_voiceCompletedRowId, rowId, StringComparison.Ordinal))
            {
                if (_voiceProgressBars.TryGetValue(rowId, out var done))
                {
                    ShowCompletedVoiceProgressBar(done);
                }

                return;
            }

            HideVoiceProgressBar(rowId);
        }

        /// <summary>只保留指定行的进度条，其余行收起。</summary>
        private void HideAllVoiceProgressBarsExcept(string? keepRowId)
        {
            foreach (var pair in _voiceProgressBars)
            {
                if (string.Equals(pair.Key, keepRowId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (pair.Value.Track.Visibility == Visibility.Visible ||
                    pair.Value.Fill.Visibility == Visibility.Visible)
                {
                    HideVoiceProgressBar(pair.Key);
                }
            }
        }

        /// <summary>把指定行标记为完成：进度条满格显示；用于拖入后不自动试听的场景。</summary>
        private void MarkVoiceProgressComplete(string rowId)
        {
            _voiceCompletedRowId = rowId;
            HideAllVoiceProgressBarsExcept(rowId);

            // 行不在视口里（虚拟化回收了）时只记全局“已完成”状态，滚回来再补满格绿线。
            if (!_voiceProgressBars.TryGetValue(rowId, out var bar))
            {
                return;
            }

            ShowCompletedVoiceProgressBar(bar);
        }

        private static void ShowCompletedVoiceProgressBar(VoiceProgressBar bar)
        {
            if (bar.Track.RenderTransform is ScaleTransform trackScale)
            {
                trackScale.ScaleX = 1;
            }

            if (bar.Fill.RenderTransform is ScaleTransform fillScale)
            {
                fillScale.ScaleX = 1;
            }

            bar.Track.Opacity = 1;
            bar.Track.Visibility = Visibility.Visible;
            bar.Fill.Visibility = Visibility.Visible;
        }

        /// <summary>语音文件改名、替换或移除后同步 DB 单元格的文件名查询键。</summary>
        private void RebindVoiceDbCell(string rowId, string voicePath)
        {
            if (!_voiceDbCells.TryGetValue(rowId, out var cell))
            {
                return;
            }

            var rebound = cell with
            {
                FileName = string.IsNullOrWhiteSpace(voicePath) ? string.Empty : Path.GetFileName(voicePath)
            };

            _voiceDbCells[rowId] = rebound;
            UpdateVoiceDbCell(rebound);
        }

        private bool VoiceRowHasFile(string rowId) =>
            _projectVoiceMapState.GetPath(rowId, VoiceLanguage) is { } path &&
            !string.IsNullOrWhiteSpace(path) &&
            File.Exists(path);

        /// <summary>从头播一遍某一行（拖入后自动试听用；已经在播就先复位再重来）。</summary>
        private async Task PlayVoicePreviewFromStartAsync(ProjectTextRow row)
        {
            if (string.Equals(_voicePlayingRowId, row.Id, StringComparison.Ordinal))
            {
                ResetVoicePreviewProgress();
            }

            await ToggleProjectVoicePreviewAsync(row);
        }


        /// <summary>
        /// 按播放进度更新当前行的绿条（ScaleX = 已播 / 总长）。
        ///
        /// 用缩放而不是改 Width：不必等布局算出行宽，也不会每帧触发一次布局 ——
        /// 一屏几百行时，后者会把滚动搞卡。
        /// </summary>
        private void UpdateVoicePlaybackProgress()
        {
            if (_voicePlayingRowId is null ||
                !_voiceProgressBars.TryGetValue(_voicePlayingRowId, out var bar))
            {
                return;
            }

            var session = _projectVoicePreviewPlayer.PlaybackSession;
            var total = session.NaturalDuration;
            if (total <= TimeSpan.Zero || bar.Fill.RenderTransform is not ScaleTransform scale)
            {
                return;
            }

            var ratio = Math.Clamp(session.Position.TotalMilliseconds / total.TotalMilliseconds, 0d, 1d);
            scale.ScaleX = ratio;
        }

        /// <summary>把当前行的进度归零、按钮恢复成"播放"，并忘掉当前行。</summary>
        private void ResetVoicePreviewProgress()
        {
            if (_voicePlayingRowId is not null)
            {
                HideVoiceProgressBar(_voicePlayingRowId);
                SetVoicePreviewButtonGlyph(_voicePlayingRowId, isPlaying: false);
            }

            _voicePlayingRowId = null;
            _voicePreviewPaused = false;
            _voiceAwaitingPlayback = false;
            ApplyMixerVolumes();
            _voiceStartWatchdog?.Stop();
            StopVoiceProgressTimer();
        }

        /// <summary>
        /// 播完了：绿色填满整条、**保持可见**（等价于以前"这一行播过了"的标记），
        /// 图标切回播放，但不清 _voicePlayingRowId —— 再点一次会从头重播。
        /// </summary>
        private void CompleteVoicePreview()
        {
            if (_voicePlayingRowId is null)
            {
                return;
            }

            // 播完的那一行可能正好滚出视口被回收：全局状态照记，行重建时再画满格绿线。
            if (_voiceProgressBars.TryGetValue(_voicePlayingRowId, out var bar) &&
                bar.Fill.RenderTransform is ScaleTransform scale)
            {
                scale.ScaleX = 1;
            }

            _voiceCompletedRowId = _voicePlayingRowId;
            ApplyMixerVolumes();
            SetVoicePreviewButtonGlyph(_voicePlayingRowId, isPlaying: false);
            _voicePreviewPaused = false;
            _voiceAwaitingPlayback = false;
            _voiceStartWatchdog?.Stop();
            StopVoiceProgressTimer();
        }

        private double GetCurrentVoicePlaybackRatio()
        {
            var session = _projectVoicePreviewPlayer.PlaybackSession;
            var total = session.NaturalDuration;
            return total <= TimeSpan.Zero
                ? 0d
                : Math.Clamp(session.Position.TotalMilliseconds / total.TotalMilliseconds, 0d, 1d);
        }

        /// <summary>
        /// 行视觉重新实例化时恢复播放 / 悬停 / 已完成状态：
        /// 行滚出视口后音频仍可能在播，滚回来时按钮图标和进度条要与全局状态一致。
        /// </summary>
        private void RestoreVoiceRowPlaybackVisual(VoiceRowVisual visual)
        {
            var rowId = visual.Row.Id;
            var isPlayingRow = string.Equals(_voicePlayingRowId, rowId, StringComparison.Ordinal);
            var isCompletedRow = string.Equals(_voiceCompletedRowId, rowId, StringComparison.Ordinal);
            var isDropHoverRow = string.Equals(_voiceDropHoverRowId, rowId, StringComparison.Ordinal);

            // 按钮默认是「播放」；只有正在播且没暂停 / 没播完的那一行切到暂停图标。
            if (isPlayingRow && !_voicePreviewPaused && !isCompletedRow)
            {
                SetVoicePreviewButtonGlyph(rowId, isPlaying: true);
            }

            if (visual.ProgressTrack.RenderTransform is not ScaleTransform trackScale ||
                visual.ProgressFill.RenderTransform is not ScaleTransform fillScale)
            {
                return;
            }

            visual.ProgressTrack.Visibility = Visibility.Collapsed;
            visual.ProgressFill.Visibility = Visibility.Collapsed;
            visual.ProgressTrack.Opacity = 0;
            trackScale.ScaleX = 0;
            fillScale.ScaleX = 0;

            if (isCompletedRow)
            {
                ShowCompletedVoiceProgressBar(visual.ProgressBar);
                return;
            }

            if (isPlayingRow)
            {
                visual.ProgressTrack.Visibility = Visibility.Visible;
                visual.ProgressFill.Visibility = Visibility.Visible;
                visual.ProgressTrack.Opacity = 1;
                trackScale.ScaleX = 1;
                fillScale.ScaleX = _voiceAwaitingPlayback ? 0 : GetCurrentVoicePlaybackRatio();
                return;
            }

            if (isDropHoverRow)
            {
                visual.ProgressTrack.Visibility = Visibility.Visible;
                visual.ProgressFill.Visibility = Visibility.Visible;
                visual.ProgressTrack.Opacity = 1;
                trackScale.ScaleX = 1;
                fillScale.ScaleX = 0;
            }
        }

        private void ShowVoiceProgressBar(string rowId)
        {
            if (!_voiceProgressBars.TryGetValue(rowId, out var bar))
            {
                return;
            }

            // 已经亮着就别再播一次入场：DragOver 每秒触发几十次，
            // 每次都重播的话白条永远停在"刚开始展开"的样子，看起来像卡住。
            var wasVisible = bar.Track.Visibility == Visibility.Visible;

            // 只有从"灭"变"亮"才把绿条归零。
            // 反过来（亮着还归零）会把已完成那条绿线擦掉 —— 拖拽时那正是位置参照。
            if (!wasVisible && bar.Fill.RenderTransform is ScaleTransform scale)
            {
                scale.ScaleX = 0;
            }
            bar.Track.Visibility = Visibility.Visible;
            bar.Fill.Visibility = Visibility.Visible;

            if (!wasVisible)
            {
                PlayTrackEntrance(bar.Track);
            }
        }

        /// <summary>白条入场动画：从中心向两侧展开并渐入，约 220ms。</summary>
        private static void PlayTrackEntrance(Border track)
        {
            if (track.RenderTransform is not ScaleTransform scale)
            {
                return;
            }

            // 兜底：先把不透明度落成 1，动画没跑起来至少是可见的，不留隐形块。
            track.Opacity = 1;
            scale.ScaleX = 0;

            var duration = new Duration(TimeSpan.FromMilliseconds(220));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            var grow = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(grow, scale);
            Storyboard.SetTargetProperty(grow, "ScaleX");

            var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(fade, track);
            Storyboard.SetTargetProperty(fade, "Opacity");

            var storyboard = new Storyboard();
            storyboard.Children.Add(grow);
            storyboard.Children.Add(fade);

            try
            {
                storyboard.Begin();
            }
            catch (Exception)
            {
                scale.ScaleX = 1;
                track.Opacity = 1;
            }
        }

        private void HideVoiceProgressBar(string rowId)
        {
            if (_voiceProgressBars.TryGetValue(rowId, out var bar))
            {
                if (bar.Fill.RenderTransform is ScaleTransform scale)
                {
                    scale.ScaleX = 0;
                }

                bar.Track.Visibility = Visibility.Collapsed;
                bar.Fill.Visibility = Visibility.Collapsed;
                // 复位进场状态，下次亮出来才会再播一次动画。
                bar.Track.Opacity = 0;
                if (bar.Track.RenderTransform is ScaleTransform trackScale)
                {
                    trackScale.ScaleX = 0;
                }
            }

            // 收起时同时清除完成标记，避免后续刷新把它重新显示为已完成。
            if (string.Equals(_voiceCompletedRowId, rowId, StringComparison.Ordinal))
            {
                _voiceCompletedRowId = null;
            }
        }

        private void SetVoicePreviewButtonGlyph(string rowId, bool isPlaying)
        {
            if (_voicePreviewButtons.TryGetValue(rowId, out var button))
            {
                if (button.Content is SymbolIcon icon)
                {
                    icon.Symbol = isPlaying ? Symbol.Pause : Symbol.Play;
                }
                else
                {
                    button.Content = new SymbolIcon(isPlaying ? Symbol.Pause : Symbol.Play);
                }

                ToolTipService.SetToolTip(button, isPlaying ? "暂停" : "播放语音测试");
            }
        }

        /// <summary>试听按钮：当前行播放中则暂停，当前行暂停中则继续，其余情况换源从头播放。</summary>
        private async Task ToggleProjectVoicePreviewAsync(ProjectTextRow row)
        {
            var voicePath = _projectVoiceMapState.GetPath(row.Id, VoiceLanguage);
            if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "语音无法播放", "当前行没有可用的语音文件。");
                return;
            }

            var isSameRow = string.Equals(_voicePlayingRowId, row.Id, StringComparison.Ordinal);
            var state = _projectVoicePreviewPlayer.PlaybackSession.PlaybackState;

            if (isSameRow && state == MediaPlaybackState.Playing)
            {
                _projectVoicePreviewPlayer.Pause();
                StopVoiceProgressTimer();
                _voicePreviewPaused = true;
                SetVoicePreviewButtonGlyph(row.Id, isPlaying: false);
                ApplyMixerVolumes();
                return;
            }

            if (isSameRow && _voicePreviewPaused && state == MediaPlaybackState.Paused)
            {
                // 续播不用再等缓冲，直接接着走。
                _voiceAwaitingPlayback = false;
                _projectVoicePreviewPlayer.Play();
                StartVoiceProgressTimer();
                _voicePreviewPaused = false;
                SetVoicePreviewButtonGlyph(row.Id, isPlaying: true);
                ApplyMixerVolumes();
                return;
            }

            // 换一条：先清掉上一条的进度与图标，再装新的。
            ResetVoicePreviewProgress();

            try
            {
                var file = await StorageFile.GetFileFromPathAsync(voicePath);
                _projectVoicePreviewPlayer.Source = MediaSource.CreateFromStorageFile(file);
                _projectVoicePreviewPlayer.Play();

                // 别急着推进度：声音要解码缓冲，这段时间绿条不该动
                // （白条那 220ms 入场动画正好当加载指示）。
                AwaitVoicePlaybackStart();

                _voicePlayingRowId = row.Id;
                _voicePreviewPaused = false;
                ShowVoiceProgressBar(row.Id);
                SetVoicePreviewButtonGlyph(row.Id, isPlaying: true);
                AppendLog(LogKind.User, $"试听语音：{Path.GetFileName(voicePath)}");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "语音播放失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"试听语音失败：{Path.GetFileName(voicePath)}");
            }
        }

        private void StopProjectVoicePreview()
        {
            _projectVoicePreviewPlayer.Pause();
            _projectVoicePreviewPlayer.Source = null;
            // 停播也要把进度条和图标复位，否则那一行会永远停在"正在播"的样子。
            ResetVoicePreviewProgress();
        }

    }
}
