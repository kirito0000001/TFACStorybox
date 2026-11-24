using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;

namespace GalExcleTools.Views;

internal static class ThumbnailFactory
{
    public const string DefaultThumbnailUri = "ms-appx:///Assets/DefaultProjectThumbnail.png";

    public static FrameworkElement CreateThumbnail(string? thumbnailPath, double width, double height, bool showAddIcon)
    {
        var grid = new Grid
        {
            Width = width,
            Height = height
        };

        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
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
            _ = LoadThumbnailFromFileAsync(image, thumbnailPath);
        }

        grid.Children.Add(image);
        return grid;
    }

    /// <summary>
    /// 把一张图加载进 <see cref="Image"/>。
    ///
    /// <paramref name="decodePixelWidth"/> &gt; 0 时按这个宽度解码（WIC 缩着解，不展开原图）——
    /// 背景图库的实验结论：1920 宽的 PNG 全尺寸解码每张 50~95 ms，几十张就是几秒；
    /// 缩到 854 宽解码后明显轻，卡片上的观感几乎没差（用户 2026-11-24 定的口径）。
    /// 传 0 保持原尺寸（看大图、立绘预览这些需要原分辨率的地方）。
    /// </summary>
    public static async Task LoadThumbnailFromFileAsync(Image image, string thumbnailPath, int decodePixelWidth = 0)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(thumbnailPath);
            using var stream = await file.OpenReadAsync();
            var bitmap = new BitmapImage();
            if (decodePixelWidth > 0)
            {
                bitmap.DecodePixelWidth = decodePixelWidth;
            }

            await bitmap.SetSourceAsync(stream);
            image.Source = bitmap;
        }
        catch
        {
            image.Source = CreateDefaultBitmap();
        }
    }

    public static BitmapImage CreateDefaultBitmap()
    {
        return new BitmapImage(new Uri(DefaultThumbnailUri));
    }
}
