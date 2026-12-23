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
                return Task.Run(() =>
                {
                    var stagingPath = CreateStagingPath(targetPngPath);
                    try
                    {
                        File.Copy(sourcePath, stagingPath, overwrite: true);
                        File.Move(stagingPath, targetPngPath, overwrite: true);
                    }
                    finally
                    {
                        TryDeleteFile(stagingPath);
                    }
                });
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

            var stagingPath = CreateStagingPath(targetPngPath);
            try
            {
                File.Create(stagingPath).Dispose();
                var targetFile = await StorageFile.GetFileFromPathAsync(stagingPath);
                using (var targetStream = await targetFile.OpenAsync(FileAccessMode.ReadWrite))
                {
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

                File.Move(stagingPath, targetPngPath, overwrite: true);
            }
            finally
            {
                TryDeleteFile(stagingPath);
            }
        }

        private static string CreateStagingPath(string targetPath)
        {
            var folderPath = Path.GetDirectoryName(targetPath)!;
            var extension = Path.GetExtension(targetPath);
            return Path.Combine(folderPath, $".staging-{Guid.NewGuid():N}{extension}.tmp");
        }

        // ---------------- 背景图卡的尺寸与缩略图 ----------------

        /// <summary>背景图目标列数：一行 5 张。</summary>
        private const int BackgroundCardColumns = 5;

        /// <summary>卡片宽度下限：窗口再窄也别把卡压成缩略图。</summary>
        private const double BackgroundCardMinWidth = 180;

        /// <summary>卡片宽度上限：宽屏上别让一张卡拉满整行。</summary>
        private const double BackgroundCardMaxWidth = 320;

        /// <summary>素材浏览器的左右内边距（Controls/AssetBrowser.xaml：Padding="2,4,16,16"）。</summary>
        private const double AssetBrowserGridHorizontalPadding = 18;

        /// <summary>道具图片卡目标列数：一行 7 张。</summary>
        private const int PropCardColumns = 7;

        /// <summary>道具卡别窄到看不清，也别在宽屏上拉得太夸张。</summary>
        private const double PropCardMinWidth = 120;

        private const double PropCardMaxWidth = 320;

        /// <summary>
        /// GridView 的实际占位比卡片自身宽：卡片 12 右边距之外，项容器还会多占约 8。
        /// 和 CardShell 注释里的 5 列扁卡实测口径一致（有效行距 = 卡宽 + 20）。
        /// </summary>
        private const double PropCardEffectiveGap = 20;

        /// <summary>最近一次背景图卡宽；布局稳定后用它判断要不要补一次尺寸修正。</summary>
        private double _lastBackgroundCardWidth = double.NaN;

        /// <summary>最近一次道具卡宽；首帧布局偏了时用它决定要不要重铺一次。</summary>
        private double _lastPropCardWidth = double.NaN;

        private bool _isRefreshingPropCards;

        private bool _isPropCardWidthRefreshQueued;

        /// <summary>改卡尺寸会再次触发 SizeChanged，借这个开关避免自己套自己。</summary>
        private bool _isResizingBackgroundCards;

        /// <summary>
        /// 换行余量：垂直滚动条占位、取整误差、GridViewItem 自身边距都会偷偷吃掉几个像素。
        /// 不扣这一截时，"刚好整除"会让第 5 张被挤到下一行。
        /// </summary>
        private const double AssetBrowserGridWrapSlack = 32;

        /// <summary>
        /// 道具图片缩略图请求的解码宽度 854；缓存命中时仍按调用方请求宽度重新解码。
        /// 背景图按卡片最大宽度 × 界面缩放比例动态计算。
        /// </summary>
        private const int ImageSetThumbnailDecodePixelWidth = 854;

        /// <summary>
        /// 背景图卡的宽度：按浏览器当前可用宽度排 5 列，再夹在 [180, 320]。
        ///
        /// 不写死尺寸：不同分辨率/缩放下可用宽度差很多，写死一个值会出现列数不一致；
        /// 按可用宽度计算才能稳定排成 5 列。
        /// </summary>
        private static double ComputeBackgroundCardWidth(Controls.AssetBrowser browser)
        {
            return ComputeImageSetCardWidth(
                browser,
                BackgroundCardColumns,
                CardShell.CardGap,
                BackgroundCardMinWidth,
                BackgroundCardMaxWidth);
        }

        /// <summary>
        /// 道具图片卡宽：和背景图同一套“可用宽度 ÷ 目标列数”，只是目标是 7 列。
        /// 道具卡本身没有 16:9 限制，高度沿用原来的 190:220。
        /// </summary>
        private static double ComputePropCardWidth(Controls.AssetBrowser browser)
        {
            return ComputeImageSetCardWidth(
                browser,
                PropCardColumns,
                PropCardEffectiveGap,
                PropCardMinWidth,
                PropCardMaxWidth);
        }

        /// <summary>按浏览器可用宽度、目标列数和卡片间距算图集卡宽，夹在给定范围内。</summary>
        private static double ComputeImageSetCardWidth(
            Controls.AssetBrowser browser,
            int columns,
            double gap,
            double minWidth,
            double maxWidth)
        {
            var available = browser.CardsHost.ActualWidth;
            if (double.IsNaN(available) || available <= 0)
            {
                // 卡片区被详情/图层页藏起来时 ActualWidth 可能是 0；外层浏览器还有真实宽度。
                available = browser.ActualWidth;
            }

            if (double.IsNaN(available) || available <= 0)
            {
                // 第一次填充时布局可能还没量出来：用常见宽度估算，下次重铺会按真实宽度算。
                available = 1120;
            }

            // 每张卡自带右边距，换行按"卡宽 + 边距"算；先扣内边距和换行余量，再按列数平均。
            var usable = available - AssetBrowserGridHorizontalPadding - AssetBrowserGridWrapSlack;
            var width = Math.Floor(usable / columns) - gap;
            return Math.Clamp(width, minWidth, maxWidth);
        }

        /// <summary>
        /// 首帧可能还没量出最终宽度；道具卡尺寸是嵌在内容里的（缩略图也按卡宽算），
        /// 不能像背景图那样只改外壳尺寸，所以宽度变了就重铺一次当前道具分类。
        /// </summary>
        private void RefreshPropCardWidthIfNeeded(Controls.AssetBrowser browser)
        {
            if (_isRefreshingPropCards ||
                _isAssetCategoryLayerOpen ||
                !string.Equals(_currentAssetCategoryKey, "props", StringComparison.OrdinalIgnoreCase) ||
                browser.TotalCardCount == 0)
            {
                return;
            }

            var width = ComputePropCardWidth(browser);
            if (!double.IsNaN(_lastPropCardWidth) &&
                Math.Abs(width - _lastPropCardWidth) < 0.5)
            {
                return;
            }

            _isRefreshingPropCards = true;
            try
            {
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            }
            finally
            {
                _isRefreshingPropCards = false;
            }
        }

        /// <summary>等下一拍布局落定再量道具卡宽；重复的 SizeChanged 只排一次。</summary>
        private void QueuePropCardWidthRefresh(Controls.AssetBrowser browser)
        {
            if (_isPropCardWidthRefreshQueued)
            {
                return;
            }

            _isPropCardWidthRefreshQueued = true;
            browser.CardsHost.DispatcherQueue.TryEnqueue(() =>
            {
                _isPropCardWidthRefreshQueued = false;
                browser.CardsHost.UpdateLayout();
                RefreshPropCardWidthIfNeeded(browser);
            });
        }

        /// <summary>
        /// 背景图网格宽度变了（首帧布局、窗口缩放、滚动条出现）时，按最终宽度把
        /// 已经铺好的卡统一改成 5 列对应的尺寸。
        ///
        /// 只改 Width/Height，不重建卡片：缩略图不用重新解码，滚动位置也不会被甩回顶部。
        /// </summary>
        private void AssetBrowserCardsHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (AssetBrowserHost is null)
            {
                return;
            }

            if (_chapterBrowserMode is not null)
            {
                QueueChapterCardWidthRefresh();
                return;
            }

            if (string.Equals(_currentAssetCategoryKey, "props", StringComparison.OrdinalIgnoreCase))
            {
                QueuePropCardWidthRefresh(AssetBrowserHost);
                return;
            }

            if (string.Equals(_currentAssetCategoryKey, "videos", StringComparison.OrdinalIgnoreCase))
            {
                QueueVideoCardWidthRefresh(AssetBrowserHost);
                return;
            }

            ResizeBackgroundCardsIfNeeded(AssetBrowserHost);
        }

        private void ResizeBackgroundCardsIfNeeded(Controls.AssetBrowser browser)
        {
            if (_isResizingBackgroundCards ||
                _isAssetCategoryLayerOpen ||
                !string.Equals(_currentAssetCategoryKey, "backgrounds", StringComparison.OrdinalIgnoreCase) ||
                browser.TotalCardCount == 0)
            {
                return;
            }

            var width = ComputeBackgroundCardWidth(browser);
            if (!double.IsNaN(_lastBackgroundCardWidth) &&
                Math.Abs(width - _lastBackgroundCardWidth) < 0.5)
            {
                return;
            }

            _lastBackgroundCardWidth = width;
            _isResizingBackgroundCards = true;
            try
            {
                browser.ResizeCards(width, Math.Round(width * 9 / 16));
            }
            finally
            {
                _isResizingBackgroundCards = false;
            }
        }

        /// <summary>
        /// 图集分类（背景图 / 道具图片）的**公共填充**。
        ///
        /// 两类没有本质区别：都是"目录里的 png 按文件名排序 → 卡片点开看图 → 右键四项 →
        /// 移动素材 → 缩略图回填"。差别只有三处：① 目录；② 卡片长什么样；
        /// ③ 排序落地后同步什么（背景图进剧情 BGindex，道具图片只重排编号）。
        /// 公共部分收成一套，各分类只传一个"造卡片"的方法。
        /// </summary>
        private void FillImageSetBrowser(
            Controls.AssetBrowser browser,
            string folderPath,
            string displayName,
            Func<IReadOnlyList<string>, List<object>> cardBuilder,
            Func<List<object>> moveItemProvider,
            Func<List<object>, Task> moveOrderApplier,
            Func<string, bool>? includePath = null)
        {
            var enumerateWatch = Stopwatch.StartNew();
            var allPaths = ImageSetService.GetFilePaths(folderPath);
            var orderedPaths = includePath is null
                ? allPaths
                : allPaths.Where(includePath).ToList();
            var enumerateMilliseconds = enumerateWatch.ElapsedMilliseconds;
            AppendLog(LogKind.Info, $"已加载{displayName}：{orderedPaths.Count} 个文件。");
            SetAssetLibraryPath(folderPath);
            ConfigureMoveAsset(moveItemProvider, moveOrderApplier);

            var buildWatch = Stopwatch.StartNew();
            var cards = cardBuilder(orderedPaths);
            var buildMilliseconds = buildWatch.ElapsedMilliseconds;
            var setCardsWatch = Stopwatch.StartNew();
            browser.SetCards(cards);
            AppendLog(
                LogKind.Info,
                $"[性能] {displayName}：读目录 {enumerateMilliseconds} ms / 建卡 {buildMilliseconds} ms / SetCards {setCardsWatch.ElapsedMilliseconds} ms（{orderedPaths.Count} 个文件，{cards.Count} 张卡）");
        }

        /// <summary>
        /// 图集卡片共用的交互：点开看图、右键四项、悬停文件名、移动模式点击/右键。
        /// 右键菜单延迟到卡片首次悬停或获得焦点时创建，避免展开大量差分时一次性建出几十个菜单。
        /// </summary>
        private void AttachImageSetCardInteractions(Button card, string path)
        {
            card.Click += async (_, _) =>
            {
                // 移动模式下：点哪张就放到哪张后面，点完自动退出；否则打开看图页。
                if (await TryCompleteMoveAssetAsync(path))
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

            void EnsureContextMenu()
            {
                if (IsMovingAsset || card.ContextFlyout is not null)
                {
                    return;
                }

                card.ContextFlyout = CreateImageSetCardMenu(card, path);
            }

            card.PointerEntered += (_, _) => EnsureContextMenu();
            card.GotFocus += (_, _) => EnsureContextMenu();
            card.ContextRequested += (_, _) => EnsureContextMenu();
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(card, Path.GetFileNameWithoutExtension(path));
        }

        private MenuFlyout CreateImageSetCardMenu(Button card, string path)
        {
            return GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameImageSetAssetAsync(path)),
                GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveAsset(path, card)),
                GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceImageSetAssetAsync(path)),
                GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteImageSetAssetAsync(path)));
        }

        /// <summary>单张图集卡的素材路径；差分组卡返回 null（组卡不延迟建单张菜单）。</summary>
        private static string? GetSingleImageSetCardPath(Button card)
        {
            return card.Tag switch
            {
                string path => path,
                AssetVariantGroup { IsVariantGroup: false } group => group.CoverPath,
                _ => null
            };
        }

        /// <summary>
        /// 背景图分类的卡片：按可用宽度排 5 列、严格 16:9、备注名压在图上
        /// （完整文件名含 BG 编号保留在 ToolTip）。
        /// 缩略图按卡片最大宽度 × 界面缩放比例 × 0.75 解码（不高于磁盘缓存宽度），
        /// 并延迟到卡片进入可视化树后再加载。
        ///
        /// 默认把备注里同一组名的差分折叠成一张卡
        /// （<c>街道-白天 / 街道-晚上</c> → 「街道」+ 右下角「2 张」）；
        /// 打开「展开所有差分」后按逐文件铺卡。
        /// </summary>
        private List<object> BuildBackgroundImageCards(Controls.AssetBrowser browser, IReadOnlyList<string> orderedPaths)
        {
            var cardWidth = ComputeBackgroundCardWidth(browser);
            _lastBackgroundCardWidth = cardWidth;
            var cardHeight = Math.Round(cardWidth * 9 / 16);
            var thumbnailDecodeWidth = ResolveBackgroundThumbnailDecodeWidth(browser);
            // 卡变窄后 16 号字会吃掉太多画面，跟着缩一档（230 是 5 列在 1080p 上的典型宽度）。
            var titleFontSize = cardWidth < 230 ? 13 : 14;

            var groups = IsVariantsExpanded("backgrounds")
                ? orderedPaths.Select(path => AssetVariantGroup.Single(path)).ToList()
                : AssetVariantGroupingService.BuildGroups(
                    orderedPaths,
                    path => ImageSetService.ParseFileName(path, ImageSetPrefix.Background).Remark);
            if (_currentAssetLibrary is not null)
            {
                CacheBackgroundViewerNavigation(
                    GetBackgroundFolderPath(_currentAssetLibrary),
                    groups,
                    IsVariantsExpanded("backgrounds"));
            }

            var cards = new List<object>();
            foreach (var group in groups)
            {
                var path = group.CoverPath;
                var preview = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };

                var content = new Grid();
                content.Children.Add(preview);
                // 名字压在图上：只显示备注名，完整文件名（含 BG 编号）保留在 ToolTip。
                content.Children.Add(CreateBackgroundCardTitleBand(
                    group,
                    titleFontSize,
                    group.IsVariantGroup ? null : ResolveBackgroundCardTitle(path)));

                // 卡片 Tag 放整个组：关闭查看器时用任意组员路径都能滚回这张卡。
                var card = CardShell.CreateBackgroundCard(cardWidth, cardHeight, group, content);
                if (IsVariantsExpanded("backgrounds") || !group.IsVariantGroup)
                {
                    // 展开模式，或本来就只有一张：都是单张素材，右键四项、移动、查看器全库翻页保持旧行为。
                    AttachImageSetCardInteractions(card, path);
                }
                else
                {
                    // 只有真正的差分组才当“组入口”：右键只给查看差分 / 展开所有差分。
                    AttachVariantCardInteractions(
                        card,
                        group,
                        ShowBackgroundImageViewerPage,
                        "backgrounds");
                }

                // 卡片先铺出来，缩略图在卡片进入可视化树后再回填（全局闸门限并发）。
                ThumbnailFactory.LoadThumbnailWhenLoaded(preview, path, thumbnailDecodeWidth);
                cards.Add(card);
            }

            return cards;
        }

        /// <summary>
        /// 背景图卡片缩略图的目标解码宽度：卡片最大显示宽度 × 当前界面缩放比例。
        /// 允许轻度模糊以换取更低的解码耗时与内存占用，结果不高于磁盘缓存宽度。
        /// 窗口启动早期 XamlRoot 可能尚未挂接，按 200% 预留足够分辨率。
        /// </summary>
        private static int ResolveBackgroundThumbnailDecodeWidth(Controls.AssetBrowser browser)
        {
            var scale = browser.XamlRoot?.RasterizationScale ?? 2.0;
            var width = (int)Math.Ceiling(
                BackgroundCardMaxWidth * scale * BackgroundThumbnailDecodeScale);
            return Math.Clamp(width, 160, ThumbnailFactory.ThumbnailCacheWidth);
        }

        /// <summary>缩略图解码宽度相对卡片最大显示宽度的比例；0.75 表示允许轻度放大显示。</summary>
        private const double BackgroundThumbnailDecodeScale = 0.75;

        /// <summary>背景图单张卡片的标题：取备注名；没有备注时退回文件名（不含扩展名）。</summary>
        private static string ResolveBackgroundCardTitle(string path)
        {
            var remark = ImageSetService.ParseFileName(path, ImageSetPrefix.Background).Remark;
            return string.IsNullOrWhiteSpace(remark)
                ? Path.GetFileNameWithoutExtension(path)
                : remark;
        }

        /// <summary>
        /// 图集/立绘图层卡片底部的标题带。差分组合在右下角多一个「N 张」角标；
        /// 普通单张不截断备注，也不加角标。
        /// </summary>
        private static Border CreateBackgroundCardTitleBand(
            AssetVariantGroup group,
            double titleFontSize,
            string? singleTitle = null)
        {
            var band = new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(8, 4, 8, 4)
            };

            if (!group.IsVariantGroup)
            {
                band.Child = CardShell.CreateTitle(
                    string.IsNullOrWhiteSpace(singleTitle)
                        ? Path.GetFileNameWithoutExtension(group.CoverPath)
                        : singleTitle,
                    null,
                    titleFontSize);
                return band;
            }

            var titleRow = new Grid();
            titleRow.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto
            });

            var title = CardShell.CreateTitle(group.Key, null, titleFontSize);
            Grid.SetColumn(title, 0);
            titleRow.Children.Add(title);

            var countBadge = new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD8, 0, 0, 0)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = $"{group.Paths.Count} 张",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
                }
            };
            Grid.SetColumn(countBadge, 1);
            countBadge.Margin = new Thickness(8, 0, 0, 0);
            titleRow.Children.Add(countBadge);

            band.Child = titleRow;
            return band;
        }

        /// <summary>
        /// 折叠模式的卡片交互：点开 = 打开组内第一张；右键只有「查看差分」和「展开所有差分」。
        /// 这里**不挂移动/替换/删除** —— 组卡代表多张素材，套单张语义会分不清操作的是哪张。
        /// 要逐张编辑，展开该分类后走原来的卡片右键。
        /// </summary>
        private void AttachVariantCardInteractions(
            Button card,
            AssetVariantGroup group,
            Action<string> openCover,
            string categoryKey)
        {
            card.Click += (_, _) =>
            {
                if (IsMovingAsset)
                {
                    CancelMoveAsset();
                    return;
                }

                PlaySelectionSound();
                openCover(group.CoverPath);
            };

            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem(
                    group.IsVariantGroup ? "查看差分" : "查看",
                    (_, _) => openCover(group.CoverPath)),
                GridViewItemFactory.CreateMenuItem(
                    "展开所有差分",
                    (_, _) => SetVariantsExpanded(categoryKey, true, group.CoverPath)));

            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
                card,
                BuildVariantCardToolTip(group));
        }

        private static string BuildVariantCardToolTip(AssetVariantGroup group)
        {
            if (!group.IsVariantGroup)
            {
                return Path.GetFileNameWithoutExtension(group.CoverPath);
            }

            var lines = group.Paths.Select(path => Path.GetFileNameWithoutExtension(path));
            return $"{group.Key} · {group.Paths.Count} 张差分{Environment.NewLine}{string.Join(Environment.NewLine, lines)}";
        }

        /// <summary>
        /// 道具图片分类的卡片：按可用宽度排 7 列，高度沿用原来的 190:220 比例。
        /// 除卡片壳外，交互、移动、缩略图策略与背景图完全同一套。
        /// </summary>
        private List<object> BuildPropImageCards(
            Controls.AssetBrowser browser,
            IReadOnlyList<string> orderedPaths)
        {
            var cardWidth = ComputePropCardWidth(browser);
            _lastPropCardWidth = cardWidth;
            var cardHeight = Math.Round(cardWidth * 220 / 190);
            var thumbnailSize = Math.Max(96, Math.Floor(cardWidth - 30));

            var groups = IsVariantsExpanded("props")
                ? orderedPaths.Select(path => AssetVariantGroup.Single(path)).ToList()
                : AssetVariantGroupingService.BuildGroups(
                    orderedPaths,
                    path => ImageSetService.ParseFileName(path, ImageSetPrefix.Prop).Remark);

            var cards = new List<object>();
            foreach (var group in groups)
            {
                if (!group.IsVariantGroup)
                {
                    var singleCard = CardShell.CreateImageCard(
                        cardWidth,
                        cardHeight,
                        group.CoverPath,
                        AssetCardContentFactory.CreateImageAssetCardContent(
                            group.CoverPath,
                            thumbnailWidth: thumbnailSize,
                            thumbnailHeight: thumbnailSize,
                            decodePixelWidth: ImageSetThumbnailDecodePixelWidth,
                            transparentBackground: true),
                        padding: 8);
                    // 单张不是组：无论分类是否展开，都保持单文件右键/移动。
                    AttachImageSetCardInteractions(singleCard, group.CoverPath);
                    cards.Add(singleCard);
                    continue;
                }

                var preview = new Image
                {
                    Width = thumbnailSize,
                    Height = thumbnailSize,
                    Stretch = Stretch.UniformToFill
                };
                _ = ThumbnailFactory.LoadThumbnailFromFileAsync(
                    preview,
                    group.CoverPath,
                    ImageSetThumbnailDecodePixelWidth);
                var content = new StackPanel
                {
                    Spacing = 4,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        preview,
                        CardShell.CreateTitle(group.Key, null, 14),
                        CardShell.CreateSubtitle($"{group.Paths.Count} 个版本")
                    }
                };
                var groupCard = CardShell.CreateImageCard(
                    cardWidth,
                    cardHeight,
                    group,
                    content,
                    padding: 8);
                AttachVariantCardInteractions(
                    groupCard,
                    group,
                    ShowBackgroundImageViewerPage,
                    "props");
                cards.Add(groupCard);
            }

            return cards;
        }

        private Task FillAssetBrowserWithBackgroundsAsync(Controls.AssetBrowser browser, AssetLibraryInfo assetLibrary)
        {
            var folderPath = GetBackgroundFolderPath(assetLibrary);
            FillImageSetBrowser(
                browser,
                folderPath,
                "背景图",
                paths => BuildBackgroundImageCards(browser, paths),
                moveItemProvider: () => ImageSetService.GetFilePaths(GetBackgroundFolderPath(assetLibrary)).Cast<object>().ToList(),
                moveOrderApplier: items => ApplyBackgroundImageOrderAsync(items.Cast<string>().ToList()),
                includePath: path => !DefaultAssetService.IsDefaultBackgroundPath(path));

            // 首帧 ActualWidth 可能还是 0/旧值；等这一轮布局落定后再校一次卡宽。
            browser.CardsHost.DispatcherQueue.TryEnqueue(() =>
            {
                if (browser.CardsHost.ActualWidth <= 0)
                {
                    browser.CardsHost.UpdateLayout();
                }

                ResizeBackgroundCardsIfNeeded(browser);
            });
            return Task.CompletedTask;
        }

        // ---------------- 拖入导入 ----------------

        /// <summary>
        /// 拖文件到卡片区：只在支持导入的分类里接受（背景图 / 道具图片 / 音频三类）。
        /// 分类层、函数、滤镜不接；立绘只在进入具体图层后接（按图层分发）。
        /// 免得松手后什么都没发生还以为是程序卡了。
        /// </summary>
        private void AssetBrowserCardsHost_DragOver(object sender, DragEventArgs e)
        {
            // 源文件分区走自己那套判断（它没有分类、也没有"分类层"这个概念，
            // 下面那个条件对它永远成立 → 不先分流的话拖过去全是禁止符）。
            if (_browsingSourceFiles)
            {
                if (!CanAcceptSourceImport() || !e.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    e.AcceptedOperation = DataPackageOperation.None;
                    return;
                }

                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "导入到当前目录";
                e.DragUIOverride.IsCaptionVisible = true;
                e.DragUIOverride.IsGlyphVisible = true;
                return;
            }

            if (_currentAssetLibrary is null ||
                _isAssetCategoryLayerOpen ||
                (GetCurrentCharacterLayerBrowseKind() is null &&
                    !IsAssetCategoryImportSupported(_currentAssetCategoryKey)) ||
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

                // 源文件区也有自己的落点：原名原样、就放在当前这一层、不碰剧情索引。
                // ⚠️ 它要排在下面那个 OnlyFiles 过滤**之前** —— 源文件要收文件夹，
                // 而素材区只要文件（拖个文件夹进素材分类本来就是无意义的）。
                if (_browsingSourceFiles)
                {
                    var sourcePaths = storageItems
                        .Select(item => item.Path)
                        .Where(path => File.Exists(path) || Directory.Exists(path))
                        .ToList();
                    if (sourcePaths.Count > 0)
                    {
                        await ImportFilesIntoSourceFolderAsync(sourcePaths);
                    }

                    return;
                }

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
