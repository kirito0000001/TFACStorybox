using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using static GalExcleTools.Services.WorkspacePathUtility;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private readonly Queue<string> _storyPreviewImageCacheOrder = new();
        private string? _storyPreviewImageCacheProjectPath;
        private readonly Dictionary<string, Task<BitmapImage>> _storyPreviewImageLoadTasks =
            new(StringComparer.OrdinalIgnoreCase);
        /// <summary>内存中保留的预览图上限。</summary>
        private const int MaxStoryPreviewImageCacheCount = 48;

        /// <summary>背景图的预览解码宽度。</summary>
        private const int StoryBackgroundPreviewDecodeWidth = 1080;
        /// <summary>立绘图层的预览解码宽度。</summary>
        private const int StoryCharacterPreviewDecodeWidth = 1280;
        /// <summary>道具图预览的最大解码宽度。</summary>
        private const int StoryItemPreviewDecodeWidth = 640;

        private async Task LoadStoryPreviewImageAsync(
            Image image,
            string imagePath,
            int decodePixelWidth,
            CancellationToken cancellationToken = default)
        {
            var hotPath = Stopwatch.StartNew();
            var joinedExistingLoad = false;
            try
            {
                var loaded = await GetCachedStoryPreviewImageAsync(imagePath, decodePixelWidth, cancellationToken);
                joinedExistingLoad = loaded.JoinedExistingLoad;
                cancellationToken.ThrowIfCancellationRequested();
                image.Source = loaded.Bitmap;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                image.Source = ThumbnailFactory.CreateDefaultBitmap();
            }
            finally
            {
                // 同图并发时只有起头的那位真的在解码（实际耗时由加载任务记）；
                // 后来的是"等已有解码"，单独记一行，免得看起来像同一张图被反复解了。
                if (joinedExistingLoad)
                {
                    LogStoryHotPath($"预览等待 {System.IO.Path.GetFileName(imagePath)}", hotPath);
                }
            }
        }

        /// <summary>
        /// 缓存键：路径 + 解码宽度 + 源文件大小 / 最后写入时间。
        ///
        /// 必须带宽度：背景按 1080 解、立绘按 1280 解，同一个字典里混着存，
        /// 不带宽度就会出现"先要 1080、后要 1280，拿到的是那张 1080 的"。
        /// 带文件元数据是为了让内存缓存在跨章保留时能自己识别"同一个路径的图被换了"。
        /// </summary>
        private static string GetStoryPreviewImageCacheKey(string imagePath, int decodePixelWidth)
        {
            try
            {
                var info = new FileInfo(imagePath);
                if (info.Exists)
                {
                    return $"{imagePath}|{decodePixelWidth}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
                }
            }
            catch (Exception)
            {
                // 图片不存在 / 路径读不到时沿用旧 key，让真正的加载路径照旧报错。
            }

            return $"{imagePath}|{decodePixelWidth}";
        }

        private async Task<(BitmapImage Bitmap, bool JoinedExistingLoad)> GetCachedStoryPreviewImageAsync(
            string imagePath,
            int decodePixelWidth,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = GetStoryPreviewImageCacheKey(imagePath, decodePixelWidth);
            if (_storyPreviewImageCache.TryGetValue(cacheKey, out var cached))
            {
                return (cached, false);
            }

            if (_storyPreviewImageLoadTasks.TryGetValue(cacheKey, out var pending))
            {
                var joined = await pending;
                cancellationToken.ThrowIfCancellationRequested();
                return (joined, true);
            }

            var loadTask = LoadAndCacheStoryPreviewImageAsync(imagePath, decodePixelWidth, cacheKey);
            _storyPreviewImageLoadTasks[cacheKey] = loadTask;
            var bitmap = await loadTask;
            cancellationToken.ThrowIfCancellationRequested();
            return (bitmap, false);
        }

        private async Task<BitmapImage> LoadAndCacheStoryPreviewImageAsync(
            string imagePath,
            int decodePixelWidth,
            string cacheKey)
        {
            var hotPath = Stopwatch.StartNew();
            var loadedFromDiskCache = false;
            var cacheFolderPath = _currentProject is null
                ? null
                : GetProjectDerivedStoryPreviewFolderPath(_currentProject);
            StoryPreviewDiskCache.NotifyPreviewLoadStarted();
            try
            {
                BitmapImage? bitmap = null;
                var diskCachePath = cacheFolderPath is null
                    ? null
                    : StoryPreviewDiskCache.TryGetExistingCachePath(
                        cacheFolderPath,
                        imagePath,
                        decodePixelWidth);
                if (diskCachePath is not null)
                {
                    bitmap = await TryLoadStoryPreviewImageFromDiskCacheAsync(diskCachePath, decodePixelWidth);
                    if (bitmap is not null)
                    {
                        loadedFromDiskCache = true;
                    }
                    else
                    {
                        // 缓存坏了就删掉，下一次回退到源图重新写一份。
                        try
                        {
                            File.Delete(diskCachePath);
                        }
                        catch
                        {
                        }
                    }
                }

                if (bitmap is null)
                {
                    var file = await StorageFile.GetFileFromPathAsync(imagePath);
                    using var stream = await file.OpenReadAsync();
                    bitmap = new BitmapImage
                    {
                        DecodePixelWidth = decodePixelWidth
                    };
                    await bitmap.SetSourceAsync(stream);
                    // 缓存写入放到后台串行队列：当前预览先显示，不要为了写缓存多等一轮编码。
                    if (cacheFolderPath is not null)
                    {
                        StoryPreviewDiskCache.QueueCreate(cacheFolderPath, imagePath, decodePixelWidth);
                    }
                }

                while (_storyPreviewImageCache.Count >= MaxStoryPreviewImageCacheCount &&
                       _storyPreviewImageCacheOrder.TryDequeue(out var oldestPath))
                {
                    _storyPreviewImageCache.Remove(oldestPath);
                }

                _storyPreviewImageCache[cacheKey] = bitmap;
                _storyPreviewImageCacheOrder.Enqueue(cacheKey);
                return bitmap;
            }
            finally
            {
                // 起的任务结束后再把占位摘掉，后续请求才能接手新一轮加载。
                _storyPreviewImageLoadTasks.Remove(cacheKey);
                StoryPreviewDiskCache.NotifyPreviewLoadFinished();
                // 实际解码只在这里记一次；磁盘缓存命中单独记一行，不按耗时阈值过滤。
                LogStoryHotPath(
                    $"{(loadedFromDiskCache ? "预览盘命中" : "解码")} {System.IO.Path.GetFileName(imagePath)}",
                    hotPath,
                    loadedFromDiskCache ? 0 : StoryHotPathLogThresholdMs);
            }
        }

        private static async Task<BitmapImage?> TryLoadStoryPreviewImageFromDiskCacheAsync(
            string cachePath,
            int decodePixelWidth)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(cachePath);
                using var stream = await file.OpenReadAsync();
                var bitmap = new BitmapImage
                {
                    DecodePixelWidth = decodePixelWidth
                };
                await bitmap.SetSourceAsync(stream);
                return bitmap;
            }
            catch
            {
                return null;
            }
        }
    }
}
