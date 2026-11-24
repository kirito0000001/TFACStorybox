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
        private static Style CreateDestructivePrimaryButtonStyle()
        {
            var style = new Style(typeof(Button))
            {
                BasedOn = Application.Current.Resources["AccentButtonStyle"] as Style
            };
            style.Setters.Add(new Setter(Button.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.IndianRed)));
            style.Setters.Add(new Setter(Button.ForegroundProperty, new SolidColorBrush(Microsoft.UI.Colors.White)));
            return style;
        }

        private async Task NormalizeBackgroundImagesAsync(string backgroundFolderPath, IReadOnlyList<string>? orderedPaths = null)
        {
            var convertedCount = await _imageSetService.NormalizeFilesAsync(
                backgroundFolderPath,
                ConvertImageToPngAsync,
                orderedPaths);
            if (convertedCount > 0)
            {
                AppendLog(LogKind.Info, $"已转换 JPG/JPEG/WebP 背景图为 png：{convertedCount} 个。");
            }
        }

        private static Task ImportBackgroundImageAsPngAsync(string sourcePath, string targetPngPath)
        {
            var extension = Path.GetExtension(sourcePath);
            if (string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(sourcePath, targetPngPath, overwrite: true);
                return Task.CompletedTask;
            }

            return ConvertImageToPngAsync(sourcePath, targetPngPath);
        }

        private static async Task ConvertImageToPngAsync(string sourcePath, string targetPngPath)
        {
            var sourceFile = await StorageFile.GetFileFromPathAsync(sourcePath);
            using var sourceStream = await sourceFile.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(sourceStream);
            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Rgba8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);

            File.Create(targetPngPath).Dispose();
            var targetFile = await StorageFile.GetFileFromPathAsync(targetPngPath);
            using var targetStream = await targetFile.OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, targetStream);
            encoder.SetPixelData(
                BitmapPixelFormat.Rgba8,
                BitmapAlphaMode.Premultiplied,
                decoder.PixelWidth,
                decoder.PixelHeight,
                decoder.DpiX,
                decoder.DpiY,
                pixelData.DetachPixelData());
            await encoder.FlushAsync();
        }

        // ---------------- 背景图卡的尺寸与缩略图 ----------------

        /// <summary>背景图目标列数：用户 2026-11-24「标准电脑屏幕一行放下 5 个」。</summary>
        private const int BackgroundCardColumns = 5;

        /// <summary>卡片宽度下限：窗口再窄也别把卡压成缩略图。</summary>
        private const double BackgroundCardMinWidth = 180;

        /// <summary>卡片宽度上限：宽屏上别让一张卡拉满整行。</summary>
        private const double BackgroundCardMaxWidth = 320;

        /// <summary>素材浏览器的左右内边距（Controls/AssetBrowser.xaml：Padding="2,4,16,16"）。</summary>
        private const double AssetBrowserGridHorizontalPadding = 18;

        /// <summary>
        /// 换行余量：垂直滚动条占位、取整误差、GridViewItem 自身边距都会偷偷吃掉几个像素。
        /// 不扣这一截时，"刚好整除"会让第 5 张被挤到下一行（2026-11-24 用户截图就是这个：
        /// 算出来 272、5×(272+12)=1420 正好等于可用宽度，结果仍排 4 列）。
        /// </summary>
        private const double AssetBrowserGridWrapSlack = 32;

        /// <summary>
        /// 缩略图解码宽度。用户 2026-11-24 定的口径是 854×480：
        /// 卡再大也不糊，又不用按原图（1920 宽）解码 —— 实测全尺寸解码每张 50~95 ms，
        /// 几十张就是几秒，缩到 854 明显轻。
        /// </summary>
        private const int BackgroundThumbnailDecodePixelWidth = 854;

        /// <summary>同时解码几路。PNG 解码吃 CPU，太多会和滚动抢；6 路是观感与耗时的折中。</summary>
        private const int BackgroundThumbnailConcurrency = 6;

        /// <summary>
        /// 背景图卡的宽度：按浏览器当前可用宽度排 5 列，再夹在 [180, 320]。
        ///
        /// 为什么不再写死尺寸：用户 2026-11-24「让标准电脑屏幕一行放下 5 个」——
        /// 不同分辨率/缩放下可用宽度差很多，写死一个值会出现"1080p@100% 排 7 列、
        /// 2K@175% 只剩 4 列"。按宽度算才能真的 5 列。
        /// </summary>
        private static double ComputeBackgroundCardWidth(Controls.AssetBrowser browser)
        {
            var available = browser.CardsHost.ActualWidth;
            if (double.IsNaN(available) || available <= 0)
            {
                // 第一次填充时布局可能还没量出来：用一个常见宽度兜底，下次重铺会按真实宽度算。
                available = 1120;
            }

            // 每张卡自带 12 的右边距，换行是按"卡宽 + 边距"算的 —— 先扣掉内边距和换行余量，
            // 再按 5 列平均。余量不能省：刚好整除时第 5 张会落到下一行。
            var usable = available - AssetBrowserGridHorizontalPadding - AssetBrowserGridWrapSlack;
            var width = Math.Floor(usable / BackgroundCardColumns) - CardShell.CardGap;
            return Math.Clamp(width, BackgroundCardMinWidth, BackgroundCardMaxWidth);
        }

        /// <summary>
        /// 并发回填缩略图：限 6 路，单张失败由 <see cref="ThumbnailFactory"/> 自己兜底（换成默认图），
        /// 这里不让异常冒出去 —— 一张图失败不该影响整个分类。
        /// </summary>
        private static async Task LoadBackgroundThumbnailsAsync(IReadOnlyList<(Image Image, string Path)> loads)
        {
            using var gate = new SemaphoreSlim(BackgroundThumbnailConcurrency);
            var tasks = new List<Task>(loads.Count);
            foreach (var (image, path) in loads)
            {
                tasks.Add(LoadOneAsync(image, path));
            }

            await Task.WhenAll(tasks);

            async Task LoadOneAsync(Image image, string path)
            {
                await gate.WaitAsync();
                try
                {
                    await ThumbnailFactory.LoadThumbnailFromFileAsync(image, path, BackgroundThumbnailDecodePixelWidth);
                }
                finally
                {
                    gate.Release();
                }
            }
        }

        /// <summary>
        /// 把一个分类的素材填进新的浏览器骨架（Controls.AssetBrowser）。
        ///
        /// 用户 2026-10-17：素材页骨架照隔壁零境换。这一步**先只填背景图、只读展示** ——
        /// 不接拖拽重排、也不删旧的 Expander 界面，先看观感。
        ///
        /// 用户 2026-11-24：卡太大、一行只放 4 张 —— 改成**按可用宽度排 5 列**（严格 16:9），
        /// 缩略图按 854 宽解码 + 6 路并发；卡片先铺出来、图后到，
        /// 不再像以前那样逐张 await 把整个目录解码完才显示。
        /// </summary>
        private Task FillAssetBrowserWithBackgroundsAsync(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
        {
            var folderPath = GetBackgroundFolderPath(assetLibrary);
            var orderedPaths = ImageSetService.GetFilePaths(folderPath);
            // 这行日志原来在旧网格的填充方法里（那个方法已退休），挪过来免得用户熟悉的日志消失。
            AppendLog(LogKind.Info, $"已加载背景图：{orderedPaths.Count} 个文件。");
            // 不设大标题：零境那页只有路径栏（页名/库名在外层已经有了，再来一遍是重复）。
            SetAssetLibraryPath(folderPath);
            SetAssetLibraryUpEnabled(true);
            // 和其余分类的填充方法保持一致：从查看器返回时卡片区可能还是隐藏的。
            browser.SetCardsVisible(true);

            var cardWidth = ComputeBackgroundCardWidth(browser);
            var cardHeight = Math.Round(cardWidth * 9 / 16);
            // 卡变窄后 16 号字会吃掉太多画面，跟着缩一档（230 是 5 列在 1080p 上的典型宽度）。
            var titleFontSize = cardWidth < 230 ? 13 : 14;

            var cards = new List<object>();
            var thumbnailLoads = new List<(Image Image, string Path)>();
            foreach (var path in orderedPaths)
            {
                var preview = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };

                var content = new Grid();
                content.Children.Add(preview);
                // 名字压在图上：卡片只有 16:9 那一块，留白条比让文字挤掉画面划算。
                content.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Padding = new Thickness(8, 4, 8, 4),
                    Child = CardShell.CreateTitle(Path.GetFileNameWithoutExtension(path), null, titleFontSize)
                });

                var card = CardShell.CreateBackgroundCard(cardWidth, cardHeight, path, content);
                // 交互与旧卡**同一批方法**（查看器/改备注/替换/删除都按"文件自己所在目录"找分类，
                // 所以背景图与道具图片通用）：点击看图、右键三项、悬停看文件名。
                card.Click += async (_, _) =>
                {
                    // 移动模式下：点哪张就放到哪张后面（用户口径），点完自动退出；否则照旧打开看图页。
                    if (await TryCompleteMoveBackgroundImageAsync(path))
                    {
                        return;
                    }

                    PlaySelectionSound();
                    ShowBackgroundImageViewerPage(path);
                };
                card.PointerMoved += Card_PointerMoved;
                // 移动模式下右键 = 取消：ContextRequested 拦菜单，RightTapped 保底（见 MoveAsset.cs）。
                card.ContextRequested += Card_ContextRequested;
                card.RightTapped += Card_RightTapped;
                card.ContextFlyout = GridViewItemFactory.CreateMenu(
                    GridViewItemFactory.CreateMenuItem("设置备注", async (_, _) => await SetBackgroundImageRemarkAsync(path)),
                    GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveBackgroundImage(path, card)),
                    GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceBackgroundImageAsync(path)),
                    GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteBackgroundImageAsync(path)));
                Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(card, Path.GetFileNameWithoutExtension(path));
                cards.Add(card);
                thumbnailLoads.Add((preview, path));
            }

            browser.SetCards(cards);
            // 先让卡片出现，缩略图在后台并发回填（以前是逐张 await，进分类要等整目录解码完）。
            _ = LoadBackgroundThumbnailsAsync(thumbnailLoads);
            return Task.CompletedTask;
        }

        // ---------------- 拖入导入 ----------------

        /// <summary>
        /// 拖文件到卡片区：只在支持导入的分类里接受（背景图 / 道具图片 / 音频三类）。
        /// 分类层、函数、滤镜、立绘一律不接受 —— 免得松手后什么都没发生还以为是程序卡了。
        /// </summary>
        private void AssetBrowserCardsHost_DragOver(object sender, DragEventArgs e)
        {
            if (_currentAssetLibrary is null ||
                _isAssetCategoryLayerOpen ||
                !IsAssetCategoryImportSupported(_currentAssetCategoryKey) ||
                !e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.None;
                return;
            }

            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "导入到当前分类";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = true;
        }

        private async void AssetBrowserCardsHost_Drop(object sender, DragEventArgs e)
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            var deferral = e.GetDeferral();
            try
            {
                var storageItems = await e.DataView.GetStorageItemsAsync();
                var paths = storageItems
                    .OfType<StorageFile>()
                    .Select(file => file.Path)
                    .Where(File.Exists)
                    .ToList();
                if (paths.Count == 0)
                {
                    return;
                }

                await ImportFilesIntoCurrentAssetCategoryAsync(paths);
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "导入失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "拖入素材导入失败");
            }
            finally
            {
                deferral.Complete();
            }
        }

    }
}
