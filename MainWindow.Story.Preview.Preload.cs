using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private CancellationTokenSource? _storyPreviewPreloadCancellation;
        /// <summary>连续切句时取消上一轮预热；停稳一段时间后才解码相邻句的立绘。</summary>
        private static readonly TimeSpan StoryPreviewPreloadDelay = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// 当前句停稳后，把前后句及悬停位相邻图号用到的立绘预解码进内存缓存。
        /// 路径在 UI 线程先算好，异步部分只负责解码，避免排队期间切句后使用旧状态。
        /// 只预热立绘，不预热背景图，避免挤占 48 张的缓存上限。
        /// </summary>
        private void ScheduleStoryPreviewPreload()
        {
            var paths = CollectStoryPreviewPreloadPaths();
            if (paths.Count == 0)
            {
                return;
            }

            _storyPreviewPreloadCancellation?.Cancel();
            _storyPreviewPreloadCancellation?.Dispose();
            var cancellation = new CancellationTokenSource();
            _storyPreviewPreloadCancellation = cancellation;
            _ = PreloadStoryPreviewImagesAsync(paths, cancellation.Token);
        }

        private List<string> CollectStoryPreviewPreloadPaths()
        {
            var paths = new List<string>();
            if (_currentStoryAssetLibrary is null || _storyRows.Count == 0)
            {
                return paths;
            }

            foreach (var offset in new[] { 1, -1 })
            {
                var index = _currentStoryRowIndex + offset;
                if (index < 0 || index >= _storyRows.Count)
                {
                    continue;
                }

                var row = _storyRows[index];
                AddStorySlotPreviewPaths(row, "Talk", paths);
                var visibleSlots = GetVisibleStoryCharacterSlotCount();
                for (var slotIndex = 1; slotIndex <= visibleSlots; slotIndex++)
                {
                    AddStorySlotPreviewPaths(row, slotIndex.ToString(CultureInfo.InvariantCulture), paths);
                }
            }

            // 鼠标悬停位相邻图号也预热，连续快捷键切换时可直接命中缓存。
            if (_hoveredStoryCharacterSlotIndex is int hoveredSlot)
            {
                AddStorySlotNeighborPreviewPaths(_storyRows[_currentStoryRowIndex], hoveredSlot, paths);
            }

            return paths;
        }

        /// <summary>这一位当前索引 ±1 的图层路径（给"连按切换"预热用）。</summary>
        private void AddStorySlotNeighborPreviewPaths(StoryRow row, int slotIndex, List<string> paths)
        {
            var columnSuffix = slotIndex == 0 ? "Talk" : slotIndex.ToString(CultureInfo.InvariantCulture);
            var characterFieldName = slotIndex == 0 ? "TalkChar" : $"Chara{columnSuffix}";
            var character = ResolveStoryCharacter(row.Get(characterFieldName));
            if (character is null)
            {
                return;
            }

            foreach (var (layerKind, columnName) in new[]
            {
                (CharacterLayerKind.Cloth, $"Body{columnSuffix}"),
                (CharacterLayerKind.Face, $"Face{columnSuffix}"),
                (CharacterLayerKind.Adorn, $"Adorn{columnSuffix}")
            })
            {
                var currentIndex = ParseInt(row.Get(columnName));
                foreach (var delta in new[] { 1, -1 })
                {
                    // GetStoryLayerPath 自己管装饰的偏移与越界（越界返回 null）。
                    var path = GetStoryCharacterLayerPath(character, layerKind, currentIndex + delta);
                    if (IsPreviewableImagePath(path) && !paths.Contains(path!))
                    {
                        paths.Add(path!);
                    }
                }
            }
        }

        /// <summary>把这一行某一位会用到的立绘图片路径收进来（<paramref name="columnSuffix"/> 是 "Talk" 或 "1"~"5"）。</summary>
        private void AddStorySlotPreviewPaths(StoryRow row, string columnSuffix, List<string> paths)
        {
            var characterFieldName = columnSuffix == "Talk" ? "TalkChar" : $"Chara{columnSuffix}";
            var character = ResolveStoryCharacter(row.Get(characterFieldName));
            if (character is null)
            {
                return;
            }

            var candidates = new[]
            {
                GetStoryCharacterLayerPath(character, CharacterLayerKind.Cloth, ParseInt(row.Get($"Body{columnSuffix}"))),
                GetStoryCharacterLayerPath(character, CharacterLayerKind.Face, ParseInt(row.Get($"Face{columnSuffix}"))),
                GetStoryCharacterLayerPath(character, CharacterLayerKind.Adorn, ParseInt(row.Get($"Adorn{columnSuffix}")))
            };

            foreach (var path in candidates)
            {
                if (IsPreviewableImagePath(path) && !paths.Contains(path!))
                {
                    paths.Add(path!);
                }
            }
        }

        private async Task PreloadStoryPreviewImagesAsync(List<string> paths, CancellationToken cancellationToken)
        {
            try
            {
                // 停一下再开始：连续翻页时每一页都会取消上一次预加载，
                // 所以这条只在"用户停在这一句上"时才真的跑。
                await Task.Delay(StoryPreviewPreloadDelay, cancellationToken);
                foreach (var path in paths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // 预热的是立绘图层（宽度和渲染那条一致），键要带上解码宽度。
                    var cacheKey = GetStoryPreviewImageCacheKey(path, StoryCharacterPreviewDecodeWidth);
                    if (_storyPreviewImageCache.ContainsKey(cacheKey))
                    {
                        continue;
                    }

                    _ = await GetCachedStoryPreviewImageAsync(path, StoryCharacterPreviewDecodeWidth, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // 预加载纯属加速：失败就当没做，绝不冒泡到界面。
            }
        }
    }
}
