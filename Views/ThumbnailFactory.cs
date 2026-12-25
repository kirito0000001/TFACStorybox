using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Graphics.Imaging;

namespace GalExcleTools.Views;

internal static class ThumbnailFactory
{
    public const string DefaultThumbnailUri = "ms-appx:///Assets/DefaultProjectThumbnail.png";

    /// <summary>
    /// 缩略图解码/读缓存的**全局**并发闸门。
    ///
    /// 以前只在背景图那条路做过 6 路并发，道具图片还是无上限地 fire-and-forget ——
    /// 把闸门放这里，所有走缩略图的分类（背景图 / 道具图片 / 以后新加的图集）共享同一个上限，
    /// 也不必每个分类各写一份并发代码。
    /// </summary>
    private static readonly SemaphoreSlim ThumbnailLoadGate = new(6);

    public static FrameworkElement CreateThumbnail(
        string? thumbnailPath,
        double width,
        double height,
        bool showAddIcon,
        int decodePixelWidth = 0,
        bool transparentBackground = false)
    {
        var grid = new Grid
        {
            Width = width,
            Height = height
        };

        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            // 带透明通道的素材（道具图、透明背景立绘）要透出卡片底色；
            // 白底会把 alpha 直接盖住，看起来像图片自带白边。
            Background = new SolidColorBrush(
                transparentBackground ? Microsoft.UI.Colors.Transparent : Microsoft.UI.Colors.White),
            BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
            BorderThickness = new Thickness(1)
        });

        if (showAddIcon)
        {
            grid.Children.Add(new TextBlock
            {
                Text = "+",
                FontSize = 84,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            return grid;
        }

        var image = new Image
        {
            Stretch = Stretch.Uniform
        };

        if (string.IsNullOrWhiteSpace(thumbnailPath) || !File.Exists(thumbnailPath))
        {
            image.Source = CreateDefaultBitmap();
        }
        else
        {
            _ = LoadThumbnailFromFileAsync(image, thumbnailPath, decodePixelWidth);
        }

        grid.Children.Add(image);
        return grid;
    }

    /// <summary>
    /// 用文件流强制重新解码到一个 <see cref="BitmapImage"/>。
    ///
    /// 立绘图层卡以前直接给 BitmapImage 设 UriSource；还原/替换后路径不变，
    /// WinUI 可能继续复用旧 URI 的解码结果，卡片就停在旧图。这里绕开 URI 缓存。
    /// </summary>
    public static async Task LoadBitmapFromFileAsync(
        BitmapImage target,
        string imagePath,
        int decodePixelWidth = 0)
    {
        try
        {
            target.UriSource = null;
            if (decodePixelWidth > 0)
            {
                target.DecodePixelWidth = decodePixelWidth;
            }

            var file = await StorageFile.GetFileFromPathAsync(imagePath);
            using var stream = await file.OpenReadAsync();
            await target.SetSourceAsync(stream);
        }
        catch
        {
            // 流解码失败才回退 URI；正常路径不会走这里。
            try
            {
                target.UriSource = new Uri(imagePath);
            }
            catch
            {
                target.UriSource = null;
            }
        }
    }

    /// <summary>
    /// 把一张图加载进 <see cref="Image"/>。
    ///
    /// <paramref name="decodePixelWidth"/> &gt; 0 时走**缩略图**这条路：
    /// 先看磁盘缓存（工作区下 <c>.GalExcleTools\Cache\ThumbnailCache</c>），命中直接读小图；
    /// 没命中就按 854 宽解码一次、顺便写一份缓存，下次打开素材库就是秒开。
    /// 传 0 保持原尺寸（看大图、立绘预览这些需要原分辨率的地方）。
    /// </summary>
    public static async Task LoadThumbnailFromFileAsync(
        Image image,
        string thumbnailPath,
        int decodePixelWidth = 0,
        Func<bool>? shouldApply = null)
    {
        // 看大图（decode 0）不排队：一次只有一张，别让 6 个缩略图把它堵在后面。
        if (decodePixelWidth <= 0)
        {
            await SetImageSourceAsync(image, thumbnailPath, 0, shouldApply);
            return;
        }

        // 缩略图共用 6 路闸门：分类里图再多，也不会一次把 CPU / IO 全占满。
        await ThumbnailLoadGate.WaitAsync();
        try
        {
            // 取缓存键要读文件大小和修改时间：放到后台，别让慢盘卡住 UI 线程。
            var (cachePath, cacheExists) = await Task.Run(() =>
            {
                var path = TryGetThumbnailCachePath(thumbnailPath);
                return (Path: path, Exists: path is not null && File.Exists(path));
            });
            if (cachePath is not null)
            {
                if (cacheExists || await TryCreateThumbnailCacheAsync(thumbnailPath, cachePath))
                {
                    // 缓存是按 854 宽存的，但卡片实际只需要 decodePixelWidth 宽：
                    // 命中缓存时也按请求宽度解码，减少内存和后续缩放的 CPU。
                    await SetImageSourceAsync(image, cachePath, decodePixelWidth, shouldApply);
                    return;
                }
            }

            await SetImageSourceAsync(image, thumbnailPath, decodePixelWidth, shouldApply);
        }
        finally
        {
            ThumbnailLoadGate.Release();
        }
    }

    /// <summary>
    /// 元素进入可视化树后再加载缩略图。用于卡片网格：首屏只解码实际显示出来的卡片，
    /// 滚出视口的卡片不会提前占用缩略图队列。
    /// </summary>
    public static void LoadThumbnailWhenLoaded(Image image, string thumbnailPath, int decodePixelWidth)
    {
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            image.Loaded -= OnLoaded;
            _ = LoadThumbnailFromFileAsync(image, thumbnailPath, decodePixelWidth);
        }

        image.Loaded += OnLoaded;
    }

    /// <summary>元素进入可视化树后再把图片解码进指定的 BitmapImage，避免一次铺卡时同时解码全部图片。</summary>
    public static void LoadBitmapWhenLoaded(
        BitmapImage target,
        FrameworkElement host,
        string imagePath,
        int decodePixelWidth)
    {
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            host.Loaded -= OnLoaded;
            _ = LoadBitmapThroughGateAsync(target, imagePath, decodePixelWidth);
        }

        host.Loaded += OnLoaded;
    }

    private static async Task LoadBitmapThroughGateAsync(
        BitmapImage target,
        string imagePath,
        int decodePixelWidth)
    {
        await ThumbnailLoadGate.WaitAsync();
        try
        {
            await LoadBitmapFromFileAsync(target, imagePath, decodePixelWidth);
        }
        finally
        {
            ThumbnailLoadGate.Release();
        }
    }

    private static async Task SetImageSourceAsync(
        Image image,
        string path,
        int decodePixelWidth,
        Func<bool>? shouldApply = null)
    {
        try
        {
            if (shouldApply is not null && !shouldApply())
            {
                return;
            }

            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            var bitmap = new BitmapImage();
            if (decodePixelWidth > 0)
            {
                bitmap.DecodePixelWidth = decodePixelWidth;
            }

            await bitmap.SetSourceAsync(stream);
            if (shouldApply is not null && !shouldApply())
            {
                return;
            }

            image.Source = bitmap;
        }
        catch
        {
            if (shouldApply is null || shouldApply())
            {
                image.Source = CreateDefaultBitmap();
            }
        }
    }

    // ---------------- 缩略图磁盘缓存 ----------------
    //
    // 键 = 源文件全路径 + 大小 + 最后写入时间 —— 源图换了/改了，键就变，旧缓存自动失效（留着不读）。
    // 缓存放工作区的工具箱私有目录，既不往素材库/项目里丢文件（避免被同步/备份当成素材），
    // 也不占系统盘的用户应用数据目录。

    public const int ThumbnailCacheWidth = 854;

    private static string? TryGetThumbnailCachePath(string sourcePath)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists)
            {
                return null;
            }

            var key = $"{sourcePath.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            return Path.Combine(AppCachePathService.ThumbnailCacheDirectory, hash[..32] + ".png");
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> TryCreateThumbnailCacheAsync(string sourcePath, string cachePath)
    {
        var tempPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var cacheFolder = Path.GetDirectoryName(cachePath);
            if (string.IsNullOrWhiteSpace(cacheFolder))
            {
                return false;
            }

            Directory.CreateDirectory(cacheFolder);
            var sourceFile = await StorageFile.GetFileFromPathAsync(sourcePath);
            using var sourceStream = await sourceFile.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(sourceStream);
            if (decoder.PixelWidth <= ThumbnailCacheWidth)
            {
                // 原图本来就不大，没必要再存一份；直接按 854 解码即可。
                return false;
            }

            var scale = (double)ThumbnailCacheWidth / decoder.PixelWidth;
            var targetHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));
            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform
                {
                    ScaledWidth = (uint)ThumbnailCacheWidth,
                    ScaledHeight = targetHeight,
                    InterpolationMode = BitmapInterpolationMode.Fant
                },
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);

            // 先完整写到同目录临时文件，再原子替换正式缓存：后台旧缓存搬迁与首屏缩略图
            // 可能同时处理同一个键，直接写正式文件会让读到半截 PNG，写入失败也会留下坏缓存。
            File.Create(tempPath).Dispose();
            var tempFile = await StorageFile.GetFileFromPathAsync(tempPath);
            using (var cacheStream = await tempFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, cacheStream);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    (uint)ThumbnailCacheWidth,
                    targetHeight,
                    96,
                    96,
                    pixelData.DetachPixelData());
                await encoder.FlushAsync();
            }

            File.Move(tempPath, cachePath, overwrite: true);
            return true;
        }
        catch
        {
            // 写不进缓存（权限/占用/格式不支持）不是错误：回落到直接解码。
            return false;
        }
        finally
        {
            AtomicFileWriter.TryDelete(tempPath);
        }
    }

    public static BitmapImage CreateDefaultBitmap()
    {
        return new BitmapImage(new Uri(DefaultThumbnailUri));
    }
}
