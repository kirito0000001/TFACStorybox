using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace GalExcleTools.Services;

/// <summary>
/// 剧情编辑器预览图的磁盘缓存：把按 1080 / 1280 宽解出来的小图写到项目
/// <c>Derived/StoryPreviewCache</c> 里，
/// 下次打开同一张图先读缓存，避免再从 5282×4500 的原图重新解码。
///
/// <para>
/// 键和内存缓存一样带「路径 + 解码宽度 + 源文件大小 + 最后写入时间」：
/// 源图被替换或规整过，键就变了，旧缓存不会再被读到。写缓存放在后台串行队列里，
/// 既不影响当前这一帧显示，也不会一次把所有原图都重新解一遍。
/// </para>
///
/// <para>
/// 放在项目的可丢弃派生区（不进素材枚举、不打包、不备份）；每个项目超过 512 MB
/// 或 30 天未用的缓存会清掉。这是纯加速数据，删掉后下次自动重建。
/// </para>
/// </summary>
internal static class StoryPreviewDiskCache
{
    private const long MaxCacheBytes = 512L * 1024 * 1024;
    private const int RetentionDays = 30;
    private const int IdleBeforeWriteMilliseconds = 700;

    private static readonly SemaphoreSlim WriteGate = new(1, 1);
    private static readonly ConcurrentDictionary<string, byte> PendingWrites =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> MaintenanceFolders =
        new(StringComparer.OrdinalIgnoreCase);
    private static long _lastPreviewDemandTicks;
    private static int _activePreviewLoads;

    /// <summary>剧情预览开始真正取图（内存未命中）时记一笔，写完缓存再退出空闲判断。</summary>
    public static void NotifyPreviewLoadStarted()
    {
        Interlocked.Increment(ref _activePreviewLoads);
        Interlocked.Exchange(ref _lastPreviewDemandTicks, Environment.TickCount64);
    }

    public static void NotifyPreviewLoadFinished()
    {
        Interlocked.Decrement(ref _activePreviewLoads);
        Interlocked.Exchange(ref _lastPreviewDemandTicks, Environment.TickCount64);
    }

    public static string? TryGetExistingCachePath(
        string cacheFolderPath,
        string sourcePath,
        int decodePixelWidth)
    {
        // 预览正在取图：把后台缓存写入继续往后推，别在用户快速翻页时和前台解码抢 CPU。
        Interlocked.Exchange(ref _lastPreviewDemandTicks, Environment.TickCount64);
        var path = TryGetCachePath(cacheFolderPath, sourcePath, decodePixelWidth);
        return path is not null && File.Exists(path) ? path : null;
    }

    public static void QueueCreate(string cacheFolderPath, string sourcePath, int decodePixelWidth)
    {
        try
        {
            var cachePath = TryGetCachePath(cacheFolderPath, sourcePath, decodePixelWidth);
            if (cachePath is null || File.Exists(cachePath) || !PendingWrites.TryAdd(cachePath, 0))
            {
                return;
            }

            Interlocked.Exchange(ref _lastPreviewDemandTicks, Environment.TickCount64);
            _ = CreateAfterIdleAsync(cacheFolderPath, sourcePath, decodePixelWidth, cachePath);
        }
        catch
        {
            // 缓存只用于加速；任何失败都不该影响预览打开。
        }
    }

    private static async Task CreateAfterIdleAsync(
        string cacheFolderPath,
        string sourcePath,
        int decodePixelWidth,
        string cachePath)
    {
        try
        {
            // 等用户真的停下来再写：连续翻页时每个预览都会刷新这个时间，缓存排队但不动 CPU。
            while (!IsPreviewIdle())
            {
                await Task.Delay(200);
            }

            await WriteGate.WaitAsync();
            try
            {
                if (File.Exists(cachePath))
                {
                    return;
                }

                while (!IsPreviewIdle())
                {
                    await Task.Delay(200);
                }

                EnsureMaintenance(cacheFolderPath);
                var writeWatch = Stopwatch.StartNew();
                if (!await TryWriteCacheAsync(cacheFolderPath, sourcePath, decodePixelWidth, cachePath))
                {
                    return;
                }

                if (writeWatch.ElapsedMilliseconds >= 50)
                {
                    ToolboxLog.Info(
                        $"[性能] 预览盘缓存写入 {Path.GetFileName(sourcePath)}：{writeWatch.ElapsedMilliseconds} ms");
                }
            }
            finally
            {
                WriteGate.Release();
            }
        }
        catch
        {
            // 写不进缓存就继续直接解码原图，下次用到这张图再试。
        }
        finally
        {
            PendingWrites.TryRemove(cachePath, out _);
        }
    }

    private static string? TryGetCachePath(
        string cacheFolderPath,
        string sourcePath,
        int decodePixelWidth)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists)
            {
                return null;
            }

            var key = $"{sourcePath.ToLowerInvariant()}|{decodePixelWidth}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            return Path.Combine(cacheFolderPath, hash[..32] + ".png");
        }
        catch
        {
            return null;
        }
    }

    private static bool IsPreviewIdle()
    {
        return Volatile.Read(ref _activePreviewLoads) == 0 &&
            Environment.TickCount64 - Interlocked.Read(ref _lastPreviewDemandTicks) >= IdleBeforeWriteMilliseconds;
    }

    private static async Task<bool> TryWriteCacheAsync(
        string cacheFolderPath,
        string sourcePath,
        int decodePixelWidth,
        string cachePath)
    {
        var tempPath = cachePath + ".tmp";
        try
        {
            Directory.CreateDirectory(cacheFolderPath);
            var sourceFile = await StorageFile.GetFileFromPathAsync(sourcePath);
            using var sourceStream = await sourceFile.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(sourceStream);
            if (decoder.PixelWidth <= decodePixelWidth)
            {
                // 源图本身就不比预览宽，直接解码并不慢，没必要占一份缓存。
                return false;
            }

            var targetWidth = (uint)decodePixelWidth;
            var targetHeight = (uint)Math.Max(
                1,
                Math.Round(decoder.PixelHeight * ((double)targetWidth / decoder.PixelWidth)));
            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform
                {
                    ScaledWidth = targetWidth,
                    ScaledHeight = targetHeight,
                    InterpolationMode = BitmapInterpolationMode.Fant
                },
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);

            // 先写临时文件，成功后改名；中途崩溃 / 失败也不会留下半张被当成有效缓存的图。
            File.Create(tempPath).Dispose();
            var cacheFile = await StorageFile.GetFileFromPathAsync(tempPath);
            using (var cacheStream = await cacheFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, cacheStream);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    targetWidth,
                    targetHeight,
                    decoder.DpiX > 0 ? decoder.DpiX : 96,
                    decoder.DpiY > 0 ? decoder.DpiY : 96,
                    pixelData.DetachPixelData());
                await encoder.FlushAsync();
            }

            File.Move(tempPath, cachePath, overwrite: true);
            return File.Exists(cachePath);
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
            }
        }
    }

    private static void EnsureMaintenance(string cacheFolderPath)
    {
        if (!MaintenanceFolders.TryAdd(cacheFolderPath, 0))
        {
            return;
        }

        try
        {
            var folder = new DirectoryInfo(cacheFolderPath);
            if (!folder.Exists)
            {
                return;
            }

            var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
            foreach (var temp in folder.EnumerateFiles("*.tmp").ToList())
            {
                try
                {
                    if (temp.LastWriteTimeUtc < cutoff)
                    {
                        temp.Delete();
                    }
                }
                catch
                {
                }
            }

            long keptBytes = 0;
            foreach (var file in folder.EnumerateFiles("*.png").OrderByDescending(file => file.LastWriteTimeUtc).ToList())
            {
                if (file.LastWriteTimeUtc < cutoff || keptBytes + file.Length > MaxCacheBytes)
                {
                    try
                    {
                        file.Delete();
                    }
                    catch
                    {
                    }
                    continue;
                }

                keptBytes += file.Length;
            }
        }
        catch
        {
            // 清理失败不影响缓存使用。
        }
    }
}
