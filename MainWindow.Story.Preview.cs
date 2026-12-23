using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private CancellationTokenSource? _storyPreviewRefreshCancellation;

        private void StoryEditorCanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                element.Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
                };
            }

            UpdateStoryItemImageBounds(e.NewSize.Width, e.NewSize.Height);
        }

        /// <summary>
        /// 道具图的大小上限：画布的 1/3。
        ///
        /// 道具图原图是整屏大小，预览只需能看出它出现了；MaxWidth/MaxHeight 配合 Uniform
        /// 等比收进这个范围，容器尺寸变化时重算。
        /// </summary>
        private void UpdateStoryItemImageBounds(double hostWidth, double hostHeight)
        {
            if (StoryItemImage is null || hostWidth <= 0 || hostHeight <= 0)
            {
                return;
            }

            StoryItemImage.MaxWidth = hostWidth / 3;
            StoryItemImage.MaxHeight = hostHeight / 3;
        }

        private async Task RefreshStoryPreviewAsync(bool refreshSpeakerInspector = true)
        {
            var hotPath = Stopwatch.StartNew();
            _storyPreviewRefreshCancellation?.Cancel();
            _storyPreviewRefreshCancellation?.Dispose();
            var cancellation = new CancellationTokenSource();
            _storyPreviewRefreshCancellation = cancellation;
            var cancellationToken = cancellation.Token;
            if (_storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex].Clone();
            try
            {
                // 背景、道具、立绘位和说话人的解码互不相干，一起起跑；同一 token 被下一次刷新取消后，
                // 各分支在检查点退出，不会把旧图写进新句。
                var backgroundTask = SetStoryBackgroundAsync(
                    ParseInt(row.Get("BGindex")),
                    cancellationToken);
                // 道具图：显示的**是第几张**要从前缀状态表查（有状态，不能只看本句）。
                var itemTask = SetStoryItemPreviewAsync(
                    _storyPersistentState.GetVisibleItemIndex(_storyRows, _currentStoryRowIndex),
                    cancellationToken);
                var speakerTask = SetStorySpeakerPreviewAsync(
                    row.Get("TalkChar"),
                    ParseInt(row.Get("TalkBody")),
                    ParseInt(row.Get("TalkFace")),
                    ParseInt(row.Get("TalkAdorn")),
                    ParseInt(row.Get("TalkVfx")),
                    cancellationToken);
                await Task.WhenAll(
                    backgroundTask,
                    itemTask,
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot1, 1, row, cancellationToken),
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot2, 2, row, cancellationToken),
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot3, 3, row, cancellationToken),
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot4, 4, row, cancellationToken),
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot5, 5, row, cancellationToken),
                    speakerTask);
                cancellationToken.ThrowIfCancellationRequested();
                UpdateStoryCharacterSlotLayout();
                // 检查器的其它分区由 UpdateStoryToolbarCurrentInfo 刷新；说话人分区可能在右键、
                // 快捷键等不走工具栏的路径里变化，按要求在这里补刷。换句时工具栏刚刷过，可传 false 跳过。
                if (refreshSpeakerInspector)
                {
                    UpdateStorySpeakerInspector();
                }
                _storyEditorViewModel.AssetStatusText = _currentStoryAssetLibrary is null
                    ? "当前项目未关联素材库。"
                    : $"素材库：{_currentStoryAssetLibrary.Name} | 立绘：{(ShowFullCharacterArtCheckBox?.IsChecked == true ? "完整" : "上半身")}";
                // 当前句画完后预热相邻句子的立绘。
                ScheduleStoryPreviewPreload();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }

            // 被下一次切句取消的刷新不记耗时：真实工作已经作废，记出来只会把
            // "当前这一句到底等了多久"搅乱（同时起跑的多个旧刷新会让日志虚高）。
            if (!cancellationToken.IsCancellationRequested)
            {
                LogStoryHotPath("预览刷新", hotPath);
            }
        }

        /// <summary>
        /// 刷新道具图预览。
        ///
        /// 道具图是有状态的前缀效果：要显示哪张由 <see cref="StoryPersistentStateService.GetVisibleItemIndex"/>
        /// 决定，不能只看本句 Custom。
        /// </summary>
        private async Task SetStoryItemPreviewAsync(int visibleItemIndex, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var props = _currentStoryAssetLibrary is null ? [] : GetStoryPropPaths();
            if (visibleItemIndex < 0 || visibleItemIndex >= props.Count)
            {
                StoryItemImage.Visibility = Visibility.Collapsed;
                StoryItemImage.Source = null;
                _storyItemPreviewKey = string.Empty;
                return;
            }

            var path = props[visibleItemIndex];
            // key 只在绘制成功后写入；取消时保持旧 key，让下次重试。
            if (string.Equals(_storyItemPreviewKey, path, StringComparison.OrdinalIgnoreCase) &&
                StoryItemImage.Source is not null)
            {
                return;
            }

            await LoadStoryPreviewImageAsync(StoryItemImage, path, StoryItemPreviewDecodeWidth, cancellationToken);
            // 这个刷新可能早于第一次 SizeChanged，先补算一次上限，避免按原尺寸闪一下。
            UpdateStoryItemImageBounds(StoryEditorCanvasHost.ActualWidth, StoryEditorCanvasHost.ActualHeight);
            StoryItemImage.Visibility = Visibility.Visible;
            _storyItemPreviewKey = path;
        }

        private async Task SetStoryBackgroundAsync(
            int index,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_currentStoryAssetLibrary is null)
            {
                ClearStoryBackgroundPreview();
                return;
            }

            var backgrounds = GetStoryBackgroundPaths();
            var resolvedIndex = ResolveStoryAssetIndex(index, backgrounds.Count);
            if (resolvedIndex is null)
            {
                ClearStoryBackgroundPreview();
                return;
            }

            var path = backgrounds[resolvedIndex.Value];
            if (string.Equals(_storyBackgroundPreviewKey, path, StringComparison.OrdinalIgnoreCase) &&
                StoryBackgroundImage.Source is not null)
            {
                return;
            }

            // 先画成功再记 key；中途取消时 key 不变，避免以旧图命中新 key。
            await LoadStoryPreviewImageAsync(StoryBackgroundImage, path, StoryBackgroundPreviewDecodeWidth, cancellationToken);
            _storyBackgroundPreviewKey = path;
        }

        private void ClearStoryBackgroundPreview()
        {
            if (_storyBackgroundPreviewKey == string.Empty)
            {
                return;
            }

            StoryBackgroundImage.Source = null;
            _storyBackgroundPreviewKey = string.Empty;
        }

    }
}
