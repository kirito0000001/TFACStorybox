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
    /// <summary>图片查看器的公共画布、缩放平移、翻页分发与文件操作。</summary>
    public sealed partial class MainWindow
    {
        /// <summary>
        /// 把查看器盖到卡片区上（不切整页）。立绘的单层/合成查看也走这里 ——
        /// 三条入口共用同一块画布，行为保持一致。
        /// </summary>
        private void ShowBackgroundImageViewerLayer()
        {
            // 打开查看器时必须退出移动模式：否则关掉查看器回来点卡片，
            // 会拿着一份旧身份去移动。
            CancelMoveAsset();
            AssetBrowserHost?.SetCardsVisible(false);
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            PortraitNormalizePage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Visible;
            UpdateAssetLibraryImportAvailability();
        }

        private async void CloseBackgroundImageViewer()
        {
            try
            {
                await CloseBackgroundImageViewerAsync();
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "关闭图片查看失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    "关闭图片查看失败。");
            }
        }

        private bool _isClosingBackgroundImageViewer;

        private async Task CloseBackgroundImageViewerAsync()
        {
            if (_isClosingBackgroundImageViewer)
            {
                return;
            }

            _isClosingBackgroundImageViewer = true;
            try
            {
                await CloseBackgroundImageViewerCoreAsync();
            }
            finally
            {
                _isClosingBackgroundImageViewer = false;
            }
        }

        private async Task CloseBackgroundImageViewerCoreAsync()
        {
            CancelMoveAsset();
            _isPanningBackgroundImage = false;
            // 让还在路上的详情/引用请求作废，别把结果写回已经关掉的界面。
            _backgroundImageViewerInfoRequest++;
            _backgroundImageViewerReferencesRequest++;
            var closingLayer = _viewingCharacterLayer;
            var closingComposite = _isViewingCharacterComposite;
            var lastImagePath = _viewingBackgroundImagePath ?? closingLayer?.Path;
            var closingLabel = closingComposite
                ? "分层预览"
                : string.IsNullOrWhiteSpace(lastImagePath)
                    ? "图片"
                    : Path.GetFileName(lastImagePath);
            var closingViewerLayer = _currentAssetLayerStackTop?.Kind is
                AssetLibraryLayerKind.BackgroundDetail or
                AssetLibraryLayerKind.CharacterLayerDetail or
                AssetLibraryLayerKind.CharacterCompositeDetail;
            AppendLog(LogKind.User, $"关闭图片查看：{closingLabel}");
            _viewingBackgroundImagePath = null;
            _viewingCharacterLayer = null;
            _isViewingCharacterComposite = false;
            BackgroundImageViewerImage.Source = null;
            ClearBackgroundImageViewerLayerImages();
            ResetBackgroundImageViewerTransform();
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;

            // 源文件区：查看器只是盖在它自己的网格上，关掉就直接重铺那个目录。
            // 不能走下面的素材层栈（那一套是"分类 → 素材"的层级，源文件区没有）。
            if (_browsingSourceFiles)
            {
                AssetBrowserHost?.SetCardsVisible(true);
                FillSourceFileFolder();
                UpdateSourceBrowserPathBar();
                UpdateAssetLibraryImportAvailability();
                return;
            }

            // 查看器本身在返回栈里，关闭 = 弹一层。背景、立绘单层、立绘合成同一条路。
            if (closingViewerLayer)
            {
                await GoBackOneAssetLayerAsync();
                if (!string.IsNullOrWhiteSpace(lastImagePath))
                {
                    ScrollAssetBrowserCardIntoView(lastImagePath);
                }

                return;
            }

            // 兜底：老状态没有查看器栈项时，仍按角色详情收。
            if ((closingLayer is not null || closingComposite) && _currentCharacter is not null)
            {
                CharacterDetailPage.Visibility = Visibility.Visible;
                SetAssetLibraryPath(_currentCharacter.Path);
                UpdateAssetLibraryImportAvailability();
                CharacterPreviewSurface.Focus(FocusState.Programmatic);
                return;
            }

            if (_currentAssetLibrary is not null)
            {
                FillAssetBrowserWithCategories(_currentAssetLibrary);
            }

            // 回到网格后把刚才那张滚回可见位置（重铺后顺序可能变，记路径比记像素偏移稳）。
            if (!string.IsNullOrWhiteSpace(lastImagePath))
            {
                ScrollAssetBrowserCardIntoView(lastImagePath);
            }
        }

        /// <summary>在素材网格里找到指定路径的卡片并滚到可见处（布局要等一帧，所以排队执行）。</summary>
        private void ScrollAssetBrowserCardIntoView(string path)
        {
            if (AssetBrowserHost is null)
            {
                return;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                foreach (var item in AssetBrowserHost.CardsHost.Items)
                {
                    // 折叠模式的卡片 Tag 是整个差分组；展开模式才是单张路径。
                    // 两种都要能按“正在看的那张图”定位 —— 否则从组内第二张关回来会滚不到组卡。
                    if (item is FrameworkElement element &&
                        CardTagMatchesPath(element.Tag, path))
                    {
                        AssetBrowserHost.CardsHost.ScrollIntoView(item);
                        return;
                    }
                }
            });
        }

        private static bool CardTagMatchesPath(object? tag, string path)
        {
            return tag switch
            {
                string itemPath => PathsEqual(itemPath, path),
                AssetVariantGroup group => group.Paths.Any(itemPath => PathsEqual(itemPath, path)),
                _ => false
            };
        }

        private void BackgroundImageViewerPage_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                CloseBackgroundImageViewer();
                e.Handled = true;
                return;
            }

            if (_isViewingCharacterComposite && HandleCharacterCompositeViewerKeyDown(e))
            {
                return;
            }

            if (e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.NumberPad4 ||
                e.Key == Windows.System.VirtualKey.A)
            {
                ShowAdjacentViewerImage(-1);
                e.Handled = true;
                return;
            }

            if (e.Key is Windows.System.VirtualKey.Right or Windows.System.VirtualKey.NumberPad6 ||
                e.Key == Windows.System.VirtualKey.D)
            {
                ShowAdjacentViewerImage(1);
                e.Handled = true;
            }
        }

        private void BackgroundImageViewerPage_EscapeInvoked(
            KeyboardAccelerator sender,
            KeyboardAcceleratorInvokedEventArgs args)
        {
            args.Handled = true;
            CloseBackgroundImageViewer();
        }

        private void BackgroundImageViewerPage_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            PlayNegativeSound();
            CloseBackgroundImageViewer();
            e.Handled = true;
        }

        // ---------------- 底栏：上一张 / 下一张 / 胶片条 / 缩放 ----------------

        private void BackgroundImageViewerPreviousButton_Click(object sender, RoutedEventArgs e) => ShowAdjacentViewerImage(-1);

        private void BackgroundImageViewerNextButton_Click(object sender, RoutedEventArgs e) => ShowAdjacentViewerImage(1);

        private void BackgroundImageViewerZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBackgroundImageViewer(1.1);

        private void BackgroundImageViewerZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBackgroundImageViewer(1 / 1.1);

        private void BackgroundImageViewerFitButton_Click(object sender, RoutedEventArgs e) => ResetBackgroundImageViewerTransform();

        private void ZoomBackgroundImageViewer(double factor)
        {
            // 按钮缩放以画布中心为锚点；滚轮缩放走鼠标锚点。
            ZoomBackgroundImageViewerAt(
                new Windows.Foundation.Point(
                    BackgroundImageViewerCanvas.ActualWidth / 2,
                    BackgroundImageViewerCanvas.ActualHeight / 2),
                factor);
        }

        /// <summary>
        /// 以画布坐标里的 <paramref name="anchor"/> 为固定点缩放。
        /// 图片的 RenderTransformOrigin 是中心，所以给 CompositeTransform 反推一个新位移：
        /// 缩放前后，锚点下面的图片像素保持不动。
        /// </summary>
        private void ZoomBackgroundImageViewerAt(Windows.Foundation.Point anchor, double factor)
        {
            var previousScale = _backgroundImageViewerScale;
            var nextScale = Math.Clamp(previousScale * factor, 0.1, 32);
            if (Math.Abs(nextScale - previousScale) < 0.0001)
            {
                return;
            }

            var ratio = nextScale / previousScale;
            var centerX = BackgroundImageViewerCanvas.ActualWidth / 2;
            var centerY = BackgroundImageViewerCanvas.ActualHeight / 2;
            var translateX = BackgroundImageViewerTransform.TranslateX;
            var translateY = BackgroundImageViewerTransform.TranslateY;

            // P = C + (P-C-t)*ratio + t'  =>  t' = P-C - (P-C-t)*ratio
            var nextTranslateX = anchor.X - centerX - (anchor.X - centerX - translateX) * ratio;
            var nextTranslateY = anchor.Y - centerY - (anchor.Y - centerY - translateY) * ratio;

            // 滚轮缩放时不做 clamp：否则靠近图片边缘时会被拉回中心，锚点就会漂移。
            // 拖动时仍然 clamp，避免图片被拖到完全离开视口。
            _backgroundImageViewerScale = nextScale;
            BackgroundImageViewerTransform.ScaleX = nextScale;
            BackgroundImageViewerTransform.ScaleY = nextScale;
            BackgroundImageViewerTransform.TranslateX = nextTranslateX;
            BackgroundImageViewerTransform.TranslateY = nextTranslateY;
            UpdateBackgroundImageViewerZoomText();
        }

        private void UpdateBackgroundImageViewerZoomText()
        {
            BackgroundImageViewerZoomText.Text = $"{Math.Round(_backgroundImageViewerScale * 100)}%";
        }

        /// <summary>
        /// 刷新底栏的"第 n / N 张"与上一张/下一张的可用状态。
        /// 背景图折叠时按**组内**算；展开模式、道具图片按整个目录算；立绘单层按当前图层列表算；
        /// 合成查看没有相邻项。
        /// </summary>
        private void UpdateBackgroundImageViewerNavigation()
        {
            // 源文件区没有"分类/编号"那套翻页语境，按钮也已经收掉了，这里直接跳过。
            if (_browsingSourceFiles)
            {
                BackgroundImageViewerPositionText.Text = string.Empty;
                return;
            }

            if (_isViewingCharacterComposite)
            {
                BackgroundImageViewerPositionText.Text = string.Empty;
                BackgroundImageViewerPreviousButton.IsEnabled = false;
                BackgroundImageViewerNextButton.IsEnabled = false;
                return;
            }

            var (paths, index, groupLabel) = GetBackgroundImageViewerNavigationState();
            BackgroundImageViewerPositionText.Text = groupLabel ??
                (index >= 0 ? $"第 {index + 1} / {paths.Count} 张" : string.Empty);
            BackgroundImageViewerPreviousButton.IsEnabled = index > 0;
            BackgroundImageViewerNextButton.IsEnabled = index >= 0 && index < paths.Count - 1;
        }

        private static (IReadOnlyList<string> Paths, int Index, string? GroupLabel) BuildVariantNavigationState(
            IReadOnlyList<AssetVariantGroup> groups,
            IReadOnlyList<string> navigationPaths,
            string imagePath)
        {
            var group = FindVariantGroup(groups, imagePath);
            var groupIndex = group is null ? -1 : FindPathIndex(group.Paths, imagePath);
            var groupLabel = group is not null && groupIndex >= 0
                ? $"{group.Key} · 第 {groupIndex + 1} / {group.Paths.Count} 张"
                : null;
            return (navigationPaths, FindPathIndex(navigationPaths, imagePath), groupLabel);
        }

        private static AssetVariantGroup? FindVariantGroup(
            IEnumerable<AssetVariantGroup> groups,
            string imagePath)
        {
            return groups.FirstOrDefault(group =>
                group.IsVariantGroup &&
                group.Paths.Any(path => PathsEqual(path, imagePath)));
        }

        private static int FindPathIndex(IReadOnlyList<string> paths, string path)
        {
            for (var index = 0; index < paths.Count; index++)
            {
                if (PathsEqual(paths[index], path))
                {
                    return index;
                }
            }

            return -1;
        }

        private bool IsViewingBackgroundImageFromBackgroundCategory()
        {
            return _viewingBackgroundImagePath is { } imagePath &&
                string.Equals(GetImageSetCategoryKey(imagePath), "backgrounds", StringComparison.OrdinalIgnoreCase);
        }

        private void BackgroundImageViewerCanvas_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(BackgroundImageViewerCanvas);
            var zoomFactor = point.Properties.MouseWheelDelta > 0 ? 1.1 : 1 / 1.1;
            ZoomBackgroundImageViewerAt(point.Position, zoomFactor);
            e.Handled = true;
        }

        private void BackgroundImageViewerCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(BackgroundImageViewerCanvas);
            if (!point.Properties.IsLeftButtonPressed)
            {
                return;
            }

            _isPanningBackgroundImage = true;
            _lastBackgroundImagePointerPosition = point.Position;
            BackgroundImageViewerCanvas.CapturePointer(e.Pointer);
            e.Handled = true;
        }

        private void BackgroundImageViewerCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_isPanningBackgroundImage)
            {
                return;
            }

            var point = e.GetCurrentPoint(BackgroundImageViewerCanvas);
            var deltaX = point.Position.X - _lastBackgroundImagePointerPosition.X;
            var deltaY = point.Position.Y - _lastBackgroundImagePointerPosition.Y;
            var proposedX = BackgroundImageViewerTransform.TranslateX + deltaX;
            var proposedY = BackgroundImageViewerTransform.TranslateY + deltaY;
            ClampBackgroundImageTranslation(ref proposedX, ref proposedY);
            BackgroundImageViewerTransform.TranslateX = proposedX;
            BackgroundImageViewerTransform.TranslateY = proposedY;
            _lastBackgroundImagePointerPosition = point.Position;
            e.Handled = true;
        }

        private void BackgroundImageViewerCanvas_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            ResetBackgroundImageViewerTransform();
            e.Handled = true;
        }

        private void BackgroundImageViewerCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            EndBackgroundImagePan(e);
        }

        private void BackgroundImageViewerCanvas_PointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            EndBackgroundImagePan(e);
        }

        private void BackgroundImageViewerCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            _isPanningBackgroundImage = false;
        }

        private void EndBackgroundImagePan(PointerRoutedEventArgs e)
        {
            _isPanningBackgroundImage = false;
            BackgroundImageViewerCanvas.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }

        private void ResetBackgroundImageViewerTransform()
        {
            _backgroundImageViewerScale = 1;
            BackgroundImageViewerTransform.ScaleX = 1;
            BackgroundImageViewerTransform.ScaleY = 1;
            BackgroundImageViewerTransform.TranslateX = 0;
            BackgroundImageViewerTransform.TranslateY = 0;
            UpdateBackgroundImageViewerZoomText();
        }

        private void ClampBackgroundImageTranslation(ref double translateX, ref double translateY)
        {
            var viewerWidth = Math.Max(BackgroundImageViewerCanvas.ActualWidth, 1);
            var viewerHeight = Math.Max(BackgroundImageViewerCanvas.ActualHeight, 1);
            var imageWidth = BackgroundImageViewerImage.ActualWidth * _backgroundImageViewerScale;
            var imageHeight = BackgroundImageViewerImage.ActualHeight * _backgroundImageViewerScale;
            var horizontalAllowance = Math.Max(viewerWidth * 0.35, imageWidth * 0.35);
            var verticalAllowance = Math.Max(viewerHeight * 0.35, imageHeight * 0.35);

            translateX = Math.Clamp(translateX, -horizontalAllowance, horizontalAllowance);
            translateY = Math.Clamp(translateY, -verticalAllowance, verticalAllowance);
        }

        private void ShowAdjacentViewerImage(int direction)
        {
            if (_viewingCharacterLayer is not null)
            {
                ShowAdjacentCharacterLayer(direction, _viewingCharacterLayer.Kind, _viewingCharacterLayer.Path);
            }
            else
            {
                ShowAdjacentBackgroundImage(direction);
            }
        }

        private async void BackgroundImageViewerRemarkButton_Click(object sender, RoutedEventArgs e)
        {
            // 源文件区：走自己的改名（原名原样，不加编号、不碰剧情指纹）。
            // 改完关掉查看器 —— 文件名变了，查看器标题和卡片都要重来一遍。
            if (_browsingSourceFiles && _viewingBackgroundImagePath is { } sourceRenamePath)
            {
                if (await RenameSourceFileAsync(sourceRenamePath))
                {
                    CloseBackgroundImageViewer();
                }

                return;
            }

            var currentLayer = _viewingCharacterLayer;
            if (currentLayer is not null)
            {
                await SetViewingCharacterLayerRemarkAsync(currentLayer.Kind, currentLayer.Path);
                return;
            }

            if (_viewingBackgroundImagePath is not { } previousPath)
            {
                return;
            }

            var updatedPath = await RenameImageSetAssetAsync(previousPath);
            if (string.IsNullOrWhiteSpace(updatedPath) || !File.Exists(updatedPath))
            {
                return;
            }

            _viewingBackgroundImagePath = updatedPath;
            UpdateCurrentImageDetailLayerPath(previousPath, updatedPath);
            SetAssetLibraryPath(updatedPath);
            BackgroundImageViewerTabTitleText.Text = Path.GetFileNameWithoutExtension(updatedPath);
            RefreshAssetTagStrip(BackgroundImageViewerTagStrip, updatedPath);
            await ThumbnailFactory.LoadThumbnailFromFileAsync(
                BackgroundImageViewerImage,
                updatedPath,
                shouldApply: () => _viewingBackgroundImagePath is { } current &&
                    PathsEqual(current, updatedPath));
            // 改备注可能把这张图拆出组/并进别的组：底栏的组名与 1/N 必须立刻重算，
            // 否则会继续显示改名前的组，上一张/下一张也会按旧范围走。
            UpdateBackgroundImageViewerNavigation();
            UpdateImageViewerFilmstrip(updatedPath, refreshThumbnails: true);
            ResetBackgroundReferencesUi(IsViewingBackgroundImageFromBackgroundCategory());
            _ = RefreshBackgroundImageViewerInfoAsync();
        }

        private async void BackgroundImageViewerReplaceButton_Click(object sender, RoutedEventArgs e)
        {
            var currentLayer = _viewingCharacterLayer;
            if (currentLayer is not null)
            {
                if (await ReplaceCharacterLayerAsync(currentLayer.Kind, currentLayer.Path))
                {
                    UpdateImageViewerFilmstrip(currentLayer.Path, refreshThumbnails: true);
                }

                _ = RefreshBackgroundImageViewerInfoAsync();
                return;
            }

            if (_viewingBackgroundImagePath is null)
            {
                return;
            }

            var replacedPath = _viewingBackgroundImagePath;
            await ReplaceImageSetAssetAsync(replacedPath);
            if (File.Exists(replacedPath))
            {
                UpdateImageViewerFilmstrip(replacedPath, refreshThumbnails: true);
            }

            _ = RefreshBackgroundImageViewerInfoAsync();
        }

        private async void BackgroundImageViewerDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            // 源文件区：走自己的删除（直接删磁盘文件，不重新编号、不同步剧情索引）。
            if (_browsingSourceFiles && _viewingBackgroundImagePath is { } sourceDeletePath)
            {
                if (await DeleteSourceFileAsync(sourceDeletePath))
                {
                    CloseBackgroundImageViewer();
                }

                return;
            }

            var currentLayer = _viewingCharacterLayer;
            if (currentLayer is not null)
            {
                var deletedLayer = await DeleteViewingCharacterLayerAsync(currentLayer.Kind, currentLayer.Path);
                if (deletedLayer)
                {
                    CloseBackgroundImageViewer();
                }

                return;
            }

            if (_viewingBackgroundImagePath is null)
            {
                return;
            }

            var deleted = await DeleteImageSetAssetAsync(_viewingBackgroundImagePath);
            if (deleted)
            {
                CloseBackgroundImageViewer();
            }
        }
    }
}
