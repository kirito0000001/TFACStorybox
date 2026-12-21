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
using Microsoft.UI.Xaml.Hosting;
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
        /// <summary>
        /// 表情按不透明范围裁切后再显示：卡片、底部缩略图和查看器共用同一套范围规则，
        /// 避免 5282×4500 画布上的表情缩成一小点。
        /// </summary>
        private Canvas CreateFaceCropHost(
            string imagePath,
            double contentWidth,
            double contentHeight,
            int decodePixelWidth)
        {
            var bitmap = new BitmapImage();
            var image = new Image
            {
                Source = bitmap,
                Width = contentWidth,
                Height = contentHeight,
                Stretch = Stretch.UniformToFill
            };
            var host = new Canvas
            {
                Width = contentWidth,
                Height = contentHeight,
                Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(0, 0, contentWidth, contentHeight)
                }
            };
            Canvas.SetLeft(image, 0);
            Canvas.SetTop(image, 0);
            host.Children.Add(image);
            ThumbnailFactory.LoadBitmapWhenLoaded(bitmap, image, imagePath, decodePixelWidth);
            var cropApplied = false;
            image.Loaded += (_, _) =>
            {
                if (cropApplied)
                {
                    return;
                }

                cropApplied = true;
                _ = ApplyFaceCropAsync(image, imagePath, contentWidth, contentHeight);
            };
            return host;
        }

        private async Task ApplyFaceCropAsync(
            Image targetImage,
            string imagePath,
            double contentWidth,
            double contentHeight)
        {
            var bounds = await ReadOpaqueBoundsAsync(imagePath);
            if (bounds is not { } value ||
                value.Right <= value.Left ||
                value.Bottom <= value.Top)
            {
                return;
            }

            var (left, top, right, bottom) = ExpandFaceCropBounds(
                value.Left,
                value.Top,
                value.Right,
                value.Bottom);
            var cropWidth = Math.Max(0.001, right - left);
            var cropHeight = Math.Max(0.001, bottom - top);
            var sourceWidth = value.SourceWidth;
            var sourceHeight = value.SourceHeight;
            // 完整放下表情，不能按 max 填满，否则会把外眼角/嘴裁掉。
            var scale = Math.Min(
                contentWidth / (cropWidth * sourceWidth),
                contentHeight / (cropHeight * sourceHeight)) * 0.94;
            var cropDisplayWidth = cropWidth * sourceWidth * scale;
            var cropDisplayHeight = cropHeight * sourceHeight * scale;

            targetImage.Stretch = Stretch.Fill;
            targetImage.Width = sourceWidth * scale;
            targetImage.Height = sourceHeight * scale;
            Canvas.SetLeft(targetImage, (contentWidth - cropDisplayWidth) / 2 - left * sourceWidth * scale);
            Canvas.SetTop(targetImage, (contentHeight - cropDisplayHeight) / 2 - top * sourceHeight * scale);
        }

        private static (double Left, double Top, double Right, double Bottom) ExpandFaceCropBounds(
            double left,
            double top,
            double right,
            double bottom)
        {
            var boundsWidth = right - left;
            var boundsHeight = bottom - top;
            var padX = boundsWidth * 0.08;
            var padY = boundsHeight * 0.08;
            return (
                Math.Max(0, left - padX),
                Math.Max(0, top - padY),
                Math.Min(1, right + padX),
                Math.Min(1, bottom + padY));
        }

        private static async Task<(int SourceWidth, int SourceHeight, double Left, double Top, double Right, double Bottom)?>
            ReadOpaqueBoundsAsync(string imagePath)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(imagePath);
                using var stream = await file.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var sourceWidth = (int)decoder.PixelWidth;
                var sourceHeight = (int)decoder.PixelHeight;
                var sampleWidth = Math.Min(512, sourceWidth);
                var sampleHeight = Math.Max(1, (int)Math.Round(sourceHeight * (double)sampleWidth / sourceWidth));
                var transform = new BitmapTransform
                {
                    ScaledWidth = (uint)sampleWidth,
                    ScaledHeight = (uint)sampleHeight
                };
                var data = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.ColorManageToSRgb);
                var pixels = data.DetachPixelData();
                var stride = sampleWidth * 4;
                var minX = sampleWidth;
                var minY = sampleHeight;
                var maxX = -1;
                var maxY = -1;
                for (var y = 0; y < sampleHeight; y++)
                {
                    for (var x = 0; x < sampleWidth; x++)
                    {
                        if (pixels[y * stride + x * 4 + 3] <= 8)
                        {
                            continue;
                        }

                        minX = Math.Min(minX, x);
                        minY = Math.Min(minY, y);
                        maxX = Math.Max(maxX, x);
                        maxY = Math.Max(maxY, y);
                    }
                }

                if (maxX < minX || maxY < minY)
                {
                    return null;
                }

                return (
                    sourceWidth,
                    sourceHeight,
                    minX / (double)sampleWidth,
                    minY / (double)sampleHeight,
                    (maxX + 1) / (double)sampleWidth,
                    (maxY + 1) / (double)sampleHeight);
            }
            catch
            {
                return null;
            }
        }

    }
}
