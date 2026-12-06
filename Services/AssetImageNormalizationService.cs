using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace GalExcleTools.Services;

/// <summary>
/// 图片素材（背景图 / 道具图片）的清晰度上限。
///
/// 【口径】用户 2026-12-06：「1080P 的清晰度，就按 1920 的宽度限制就行了吧，
/// 不需要全部做成比例相同的，而是清晰度优化。因为我主要的目的是为了省占用。」
///
/// 所以这里**只有一个宽度阈值**，不是"统一画布"：
/// <list type="bullet">
///   <item>宽度 &gt; 1920 → 等比缩到 1920 宽，高度跟着比例算（16:9 的 2560×1440 正好落成 1920×1080）；</item>
///   <item>宽度 ≤ 1920 → 一个字节都不动（不放大：放大不会更清晰，只会更大）。</item>
/// </list>
///
/// 不裁切、不补透明边、不强制 16:9 —— 背景图和道具图的构图不能被"规整"改掉。
/// 这和立绘那套 5282×4500 统一画布是两件事：立绘要对齐叠加，图集只对清晰度设上限。
/// </summary>
internal static class AssetImageSpec
{
    /// <summary>1080P 的宽度。高度不固定，按原图比例走。</summary>
    public const int MaxWidth = 1920;
}

/// <summary>
/// 把图片素材缩到 <see cref="AssetImageSpec.MaxWidth"/> 以内，输出 PNG。
///
/// 【为什么单独一个服务】只有两件事：读图片头、缩一次再编码。
/// 备份 / 回退 / 刷新 UI 是窗口那边的事务，不该混进来 ——
/// 立绘的 <see cref="PortraitCanvasNormalizationService"/> 也是这个分工。
/// </summary>
internal sealed class AssetImageNormalizationService
{
    /// <summary>宽度超过上限才需要规整。两个分类共用同一条判据。</summary>
    public static bool NeedsDownscale(int width) => width > AssetImageSpec.MaxWidth;

    /// <summary>目标高度：按原图比例算，至少 1 像素。</summary>
    public static int GetTargetHeight(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return height;
        }

        return Math.Max(
            1,
            (int)Math.Round((double)height * AssetImageSpec.MaxWidth / width));
    }

    /// <summary>只读图片头拿像素尺寸（不解全图）。读不动返回 null。</summary>
    public static async Task<(int Width, int Height)?> TryReadSizeAsync(string imagePath)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(imagePath);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            return ((int)decoder.PixelWidth, (int)decoder.PixelHeight);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 把一张超过宽度上限的图等比缩到 1920 宽，写成 PNG 到 <paramref name="targetPath"/>。
    /// **不碰源文件**：调用方自己决定什么时候替换（先备份、再原子替换）。
    /// </summary>
    /// <exception cref="InvalidOperationException">源图本来就在上限以内 —— 那是调用方判错了。</exception>
    public async Task<(int Width, int Height)> WriteDownscaledPngAsync(
        string sourcePath,
        string targetPath,
        CancellationToken cancellationToken = default)
    {
        var sourceFile = await StorageFile.GetFileFromPathAsync(sourcePath);
        using var sourceStream = await sourceFile.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(sourceStream);
        cancellationToken.ThrowIfCancellationRequested();

        var sourceWidth = (int)decoder.PixelWidth;
        var sourceHeight = (int)decoder.PixelHeight;
        if (!NeedsDownscale(sourceWidth))
        {
            throw new InvalidOperationException(
                $"图片宽度 {sourceWidth} 已在上限 {AssetImageSpec.MaxWidth} 以内，不该走规整。");
        }

        var targetWidth = AssetImageSpec.MaxWidth;
        var targetHeight = GetTargetHeight(sourceWidth, sourceHeight);

        // 只缩不放：Fant 是高质量下采样（双三次不够的时候也稳）。
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)targetWidth,
            ScaledHeight = (uint)targetHeight,
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        var pixelData = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Rgba8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        cancellationToken.ThrowIfCancellationRequested();

        File.Create(targetPath).Dispose();
        var targetFile = await StorageFile.GetFileFromPathAsync(targetPath);
        using var targetStream = await targetFile.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, targetStream);
        encoder.SetPixelData(
            BitmapPixelFormat.Rgba8,
            BitmapAlphaMode.Premultiplied,
            (uint)targetWidth,
            (uint)targetHeight,
            // DPI 原样带过去：有些导出图是 0，编码器不接受 0 的话会整张失败，所以兜一个 96。
            decoder.DpiX > 0 ? decoder.DpiX : 96,
            decoder.DpiY > 0 ? decoder.DpiY : 96,
            pixelData.DetachPixelData());
        await encoder.FlushAsync();
        return (targetWidth, targetHeight);
    }
}
