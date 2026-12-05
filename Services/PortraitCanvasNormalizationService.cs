using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace GalExcleTools.Services;

/// <summary>
/// 立绘统一画布。服装、表情、装饰最终都输出成这个尺寸；所有图层共用同一个画布坐标。
/// </summary>
internal static class PortraitCanvasSpec
{
    public const int Width = 5282;
    public const int Height = 4500;

    /// <summary>角色竖中线；现在只保留这一条对齐线。</summary>
    public const double CenterX = 2641;
}

/// <summary>
/// 参考体型区域。不是具体角色身高，而是给“小学生 / 初中生 / 青少年 / 成年人 / 老年人”这种人形尺寸用的落位框。
/// 框的上下沿来自目标画布比例；横向只做宽度提示，定位依据仍是竖中线。
/// </summary>
internal sealed record PortraitCanvasGuidePreset(
    string Id,
    string DisplayName,
    double HeadTop,
    double FootBottom,
    double HeadCount);

internal sealed record PortraitNormalizeTransform(
    double Scale,
    double OffsetX,
    double OffsetY,
    string ReferencePreset);

internal static class PortraitCanvasGuidePresets
{
    /// <summary>
    /// 各体型引导框的头顶 / 脚底位置（画布坐标，脚底统一 4340）。
    ///
    /// 【头顶数值为什么这样定】用户 2026-12-05 在 Unreal 里对着实际立绘调出来的：
    /// 青少年 960、初中生 1100、小学生 1300。原来是 1050 / 1300 / 1600，
    /// 越小的体型抬得越高，结果小学生几乎整颗头都顶到画面外、身体看不见。
    /// 现在三档的留白差距从 550 收到 340（960→1100→1300），
    /// 头身比造成的差异只能靠头顶吸收（脚底是固定值），所以这个收敛是对的。
    ///
    /// ⚠️ 改这里的值会直接影响所有尚未规整的图层定位，已有 5282×4500 的文件不受影响
    /// （它们打开时走恒等变换）。
    /// </summary>
    public static IReadOnlyList<PortraitCanvasGuidePreset> All { get; } =
    [
        new("child", "小学生（5.5 头身）", 1300, 4340, 5.5),
        new("junior", "初中生（6 头身）", 1100, 4340, 6.0),
        new("teen", "青少年（6.5 头身）", 960, 4340, 6.5),
        new("adult", "成年人（7 头身）", 850, 4340, 7.0),
        new("senior", "老年人（6.5 头身）", 1100, 4340, 6.5)
    ];

    public static PortraitCanvasGuidePreset Default => All[2];

    public static PortraitCanvasGuidePreset Find(string? id)
    {
        foreach (var preset in All)
        {
            if (string.Equals(preset.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return Default;
    }
}

/// <summary>
/// 把一张图按画布坐标输出为 5282×4500 的透明 PNG。
///
/// scale/offset 定义在目标画布坐标里：
/// · 先把源图按宽度贴到 5282（保持源图比例）；
/// · Scale 是再乘一次缩放；
/// · Offset 是最终左上角在目标画布里的位置。
/// 这样服装、表情、装饰只要使用同一组参数，就能继续对齐。
/// </summary>
internal sealed class PortraitCanvasNormalizationService
{
    public async Task<(int Width, int Height)> GetImageSizeAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return ((int)decoder.PixelWidth, (int)decoder.PixelHeight);
    }

    public async Task NormalizeAsync(
        string sourcePath,
        string targetPath,
        double zoom,
        double offsetX,
        double offsetY,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("源图片不存在。", sourcePath);
        }

        var sourceFile = await StorageFile.GetFileFromPathAsync(sourcePath);
        using var sourceStream = await sourceFile.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(sourceStream);
        cancellationToken.ThrowIfCancellationRequested();

        var fitScale = (double)PortraitCanvasSpec.Width / decoder.PixelWidth;
        var totalScale = fitScale * Math.Max(0.01, zoom);
        var displayWidth = decoder.PixelWidth * totalScale;
        var displayHeight = decoder.PixelHeight * totalScale;

        var visibleLeft = Math.Max(0d, offsetX);
        var visibleTop = Math.Max(0d, offsetY);
        var visibleRight = Math.Min(PortraitCanvasSpec.Width, offsetX + displayWidth);
        var visibleBottom = Math.Min(PortraitCanvasSpec.Height, offsetY + displayHeight);
        var targetLeft = (int)Math.Round(visibleLeft);
        var targetTop = (int)Math.Round(visibleTop);
        var targetWidth = (int)Math.Round(visibleRight - visibleLeft);
        var targetHeight = (int)Math.Round(visibleBottom - visibleTop);
        targetWidth = Math.Max(0, Math.Min(targetWidth, PortraitCanvasSpec.Width - targetLeft));
        targetHeight = Math.Max(0, Math.Min(targetHeight, PortraitCanvasSpec.Height - targetTop));

        var canvasPixels = new byte[PortraitCanvasSpec.Width * PortraitCanvasSpec.Height * 4];
        if (targetWidth > 0 && targetHeight > 0)
        {
            var sourceX = Math.Clamp((visibleLeft - offsetX) / totalScale, 0, decoder.PixelWidth - 1);
            var sourceY = Math.Clamp((visibleTop - offsetY) / totalScale, 0, decoder.PixelHeight - 1);
            var sourceW = Math.Clamp(targetWidth / totalScale, 1, decoder.PixelWidth - sourceX);
            var sourceH = Math.Clamp(targetHeight / totalScale, 1, decoder.PixelHeight - sourceY);

            var boundsX = (uint)Math.Floor(sourceX);
            var boundsY = (uint)Math.Floor(sourceY);
            var boundsWidth = (uint)Math.Max(1, Math.Min(decoder.PixelWidth - boundsX, Math.Ceiling(sourceW)));
            var boundsHeight = (uint)Math.Max(1, Math.Min(decoder.PixelHeight - boundsY, Math.Ceiling(sourceH)));
            var transform = new BitmapTransform
            {
                Bounds = new BitmapBounds
                {
                    X = boundsX,
                    Y = boundsY,
                    Width = boundsWidth,
                    Height = boundsHeight
                },
                InterpolationMode = BitmapInterpolationMode.Fant
            };

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);
            cancellationToken.ThrowIfCancellationRequested();

            var pixels = EnsurePixelSize(
                pixelData.DetachPixelData(),
                targetWidth,
                targetHeight,
                (int)boundsWidth,
                (int)boundsHeight);
            var sourceStride = targetWidth * 4;
            var targetStride = PortraitCanvasSpec.Width * 4;
            var copyWidth = Math.Min(targetWidth, PortraitCanvasSpec.Width - targetLeft);
            for (var row = 0; row < targetHeight; row++)
            {
                var targetOffset = (targetTop + row) * targetStride + targetLeft * 4;
                var sourceOffset = row * sourceStride;
                System.Buffer.BlockCopy(pixels, sourceOffset, canvasPixels, targetOffset, copyWidth * 4);
            }
        }

        // 目标可能就是源文件：先释放源流，再把临时 PNG 搬过去。
        sourceStream.Dispose();
        await WritePngAsync(targetPath, canvasPixels, cancellationToken);
    }

    /// <summary>
    /// 这里只用 Bounds 取裁剪后的源像素，缩放统一由本方法按目标尺寸补齐。
    /// 这样避免 WIC 对 Bounds + ScaledWidth/Height 组合的版本差异，也避免
    /// BlockCopy 时按目标宽高读到更短的缓冲。
    /// </summary>
    private static byte[] EnsurePixelSize(
        byte[] pixels,
        int targetWidth,
        int targetHeight,
        int boundsWidth,
        int boundsHeight)
    {
        var expected = targetWidth * targetHeight * 4;
        if (pixels.Length == expected)
        {
            return pixels;
        }

        int sourceWidth;
        int sourceHeight;
        if (pixels.Length == boundsWidth * boundsHeight * 4)
        {
            sourceWidth = boundsWidth;
            sourceHeight = boundsHeight;
        }
        else if (pixels.Length % (targetWidth * 4) == 0)
        {
            sourceWidth = targetWidth;
            sourceHeight = pixels.Length / (targetWidth * 4);
        }
        else if (boundsWidth > 0 && pixels.Length % (boundsWidth * 4) == 0)
        {
            sourceWidth = boundsWidth;
            sourceHeight = pixels.Length / (sourceWidth * 4);
        }
        else
        {
            throw new InvalidOperationException(
                $"像素缓冲长度异常：{pixels.Length}，目标 {targetWidth}×{targetHeight}，Bounds {boundsWidth}×{boundsHeight}。");
        }

        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            throw new InvalidOperationException("像素缓冲尺寸异常。");
        }

        return ResizeBilinear(pixels, sourceWidth, sourceHeight, targetWidth, targetHeight);
    }

    private static byte[] ResizeBilinear(
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight)
    {
        var target = new byte[targetWidth * targetHeight * 4];
        var sourceStride = sourceWidth * 4;
        var targetStride = targetWidth * 4;

        for (var y = 0; y < targetHeight; y++)
        {
            var sourceY = (y + 0.5) * sourceHeight / targetHeight - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(sourceY), 0, sourceHeight - 1);
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var fy = Math.Clamp(sourceY - y0, 0, 1);

            for (var x = 0; x < targetWidth; x++)
            {
                var sourceX = (x + 0.5) * sourceWidth / targetWidth - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(sourceX), 0, sourceWidth - 1);
                var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var fx = Math.Clamp(sourceX - x0, 0, 1);

                var p00 = y0 * sourceStride + x0 * 4;
                var p10 = y0 * sourceStride + x1 * 4;
                var p01 = y1 * sourceStride + x0 * 4;
                var p11 = y1 * sourceStride + x1 * 4;
                var targetOffset = y * targetStride + x * 4;

                for (var channel = 0; channel < 4; channel++)
                {
                    var top = source[p00 + channel] * (1 - fx) + source[p10 + channel] * fx;
                    var bottom = source[p01 + channel] * (1 - fx) + source[p11 + channel] * fx;
                    var value = top * (1 - fy) + bottom * fy;
                    target[targetOffset + channel] = (byte)Math.Clamp((int)Math.Round(value), 0, 255);
                }
            }
        }

        return target;
    }

    private static async Task WritePngAsync(string targetPath, byte[] pixels, CancellationToken cancellationToken)
    {
        var folderPath = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("目标图片没有目录。");
        Directory.CreateDirectory(folderPath);
        var tempPath = Path.Combine(folderPath, $".portrait-normalize-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new InMemoryRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    PortraitCanvasSpec.Width,
                    PortraitCanvasSpec.Height,
                    96,
                    96,
                    pixels);
                await encoder.FlushAsync();
                cancellationToken.ThrowIfCancellationRequested();
                stream.Seek(0);
                var length = checked((int)stream.Size);
                var pngBytes = new byte[length];
                using (var reader = new DataReader(stream.GetInputStreamAt(0)))
                {
                    await reader.LoadAsync((uint)length);
                    reader.ReadBytes(pngBytes);
                }

                await File.WriteAllBytesAsync(tempPath, pngBytes, cancellationToken);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
