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

    /// <summary>游戏构图建议：竖中线、默认脚线、脚线容差带。</summary>
    public const double CenterX = 2641;
    public const double FootLine = 4340;
    public const double FootBandTop = 4237;
    public const double FootBandBottom = 4425;
}

/// <summary>
/// 参考身高档位。坐标来自游戏 PBD 的 3750×5313 画布，按 4500/5313 换算到我们的 5282×4500。
/// </summary>
internal sealed record PortraitCanvasGuidePreset(
    string Id,
    string DisplayName,
    double HeadY,
    double FootY);

internal static class PortraitCanvasGuidePresets
{
    public static IReadOnlyList<PortraitCanvasGuidePreset> All { get; } =
    [
        new("jie", "杰（高个男）", 678, 4279),
        new("yuma", "雄真（高个男）", 668, 4237),
        new("daimu", "大梦（中个男）", 855, 4316),
        new("eiya", "卫哉（中个男）", 1095, 4292),
        new("egin", "惠凪（高个女）", 1207, 4336),
        new("nayuka", "那优花（高个女）", 1204, 4318),
        new("tsukimi", "月望（高个女）", 1250, 4371),
        new("ririko", "莉々子（中个女）", 1287, 4374),
        new("miku", "美玖（中个女）", 1302, 4335),
        new("anzu", "杏珠（矮个女）", 1452, 4318)
    ];

    public static PortraitCanvasGuidePreset Default => All[4];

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
            var transform = new BitmapTransform
            {
                Bounds = new BitmapBounds
                {
                    X = boundsX,
                    Y = boundsY,
                    Width = (uint)Math.Max(1, Math.Min(decoder.PixelWidth - boundsX, Math.Ceiling(sourceW))),
                    Height = (uint)Math.Max(1, Math.Min(decoder.PixelHeight - boundsY, Math.Ceiling(sourceH)))
                },
                ScaledWidth = (uint)targetWidth,
                ScaledHeight = (uint)targetHeight,
                InterpolationMode = BitmapInterpolationMode.Fant
            };

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);
            cancellationToken.ThrowIfCancellationRequested();

            var pixels = pixelData.DetachPixelData();
            var sourceStride = targetWidth * 4;
            var targetStride = PortraitCanvasSpec.Width * 4;
            var copyWidth = Math.Min(targetWidth, PortraitCanvasSpec.Width - targetLeft);
            for (var row = 0; row < targetHeight; row++)
            {
                var targetOffset = (targetTop + row) * targetStride + targetLeft * 4;
                var sourceOffset = row * sourceStride;
                Buffer.BlockCopy(pixels, sourceOffset, canvasPixels, targetOffset, copyWidth * 4);
            }
        }

        // 目标可能就是源文件：先释放源流，再把临时 PNG 搬过去。
        sourceStream.Dispose();
        await WritePngAsync(targetPath, canvasPixels, cancellationToken);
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
