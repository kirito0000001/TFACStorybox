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
        private void ShowBackgroundImageViewerPage(string imagePath)
        {
            if (_currentAssetLibrary is null || !File.Exists(imagePath))
            {
                return;
            }

            _viewingBackgroundImagePath = imagePath;
            _viewingCharacterLayer = null;
            _isViewingCharacterComposite = false;
            BackgroundImageViewerTabTitleText.Text = Path.GetFileNameWithoutExtension(imagePath);
            SetBackgroundImageViewerEditingEnabled(true);
            ResetBackgroundImageViewerTransform();
            ClearBackgroundImageViewerLayerImages();
            _ = ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, imagePath);

            // 不换页：查看器和角色详情同一种「层」，盖在卡片区上，顶部路径栏与设置始终在。
            ShowBackgroundImageViewerLayer();
            SetAssetLibraryPath(Path.GetDirectoryName(imagePath) ?? _currentAssetLibraryPath);
            SetAssetLibraryUpEnabled(true);

            // 入返回栈：关闭时弹栈回背景图/道具图片网格，并记住是哪一张（用来滚回可见位置）。
            // 前后翻图不重复压栈，只把栈顶那条换成新的。
            PushAssetLayerEntry(
                new AssetLibraryLayerEntry(
                    AssetLibraryLayerKind.BackgroundDetail,
                    CategoryKey: _currentAssetCategoryKey,
                    ImagePath: imagePath),
                replaceSameKind: true);

            UpdateBackgroundImageViewerNavigation();
            BackgroundImageViewerPage.Focus(FocusState.Programmatic);
            AppendLog(LogKind.User, $"打开图片查看：{Path.GetFileName(imagePath)}");
        }

        /// <summary>
        /// 把查看器盖到卡片区上（不切整页）。立绘的单层/合成查看也走这里 ——
        /// 三条入口共用同一块画布，行为保持一致（2026-11-24）。
        /// </summary>
        private void ShowBackgroundImageViewerLayer()
        {
            AssetBrowserHost?.SetCardsVisible(false);
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Visible;
        }

        private void ShowCharacterLayerViewerPage(string layerPath, CharacterLayerKind layerKind)
        {
            if (_currentCharacter is null || !File.Exists(layerPath))
            {
                return;
            }

            _viewingBackgroundImagePath = null;
            _viewingCharacterLayer = new CharacterLayerViewerState(layerKind, layerPath);
            _isViewingCharacterComposite = false;
            SetSelectedCharacterLayerPath(layerKind, layerPath);
            UpdateCharacterLayerViewerTitle(layerKind, layerPath);
            SetBackgroundImageViewerEditingEnabled(true);
            ResetBackgroundImageViewerTransform();
            ClearBackgroundImageViewerLayerImages();
            _ = ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, layerPath);
            _ = UpdateCharacterLayerPreviewAsync();

            ShowBackgroundImageViewerLayer();
            UpdateBackgroundImageViewerNavigation();
            BackgroundImageViewerPage.Focus(FocusState.Programmatic);
            AppendLog(LogKind.User, $"打开{GetCharacterLayerDisplayName(layerKind)}查看：{Path.GetFileName(layerPath)}");
        }

        private async void ShowCharacterCompositeViewerPage()
        {
            if (_currentCharacter is null ||
                string.IsNullOrWhiteSpace(_selectedCharacterClothPath) ||
                !File.Exists(_selectedCharacterClothPath))
            {
                CharacterDetailInfoBar.Severity = InfoBarSeverity.Warning;
                CharacterDetailInfoBar.Title = "无法查看立绘";
                CharacterDetailInfoBar.Message = "当前角色还没有可查看的服装图层。";
                CharacterDetailInfoBar.IsOpen = true;
                return;
            }

            _viewingBackgroundImagePath = null;
            _viewingCharacterLayer = null;
            _isViewingCharacterComposite = true;
            BackgroundImageViewerTabTitleText.Text = $"{_currentCharacter.Name} / 分层预览";
            SetBackgroundImageViewerEditingEnabled(false);
            ResetBackgroundImageViewerTransform();
            await LoadCharacterCompositeViewerImagesAsync();

            ShowBackgroundImageViewerLayer();
            UpdateBackgroundImageViewerNavigation();
            BackgroundImageViewerPage.Focus(FocusState.Programmatic);
            AppendLog(LogKind.User, $"打开组合立绘查看：{_currentCharacter.Name}");
        }

        private async Task LoadCharacterCompositeViewerImagesAsync()
        {
            await SetViewerLayerImageAsync(BackgroundImageViewerImage, _selectedCharacterClothPath);
            await SetViewerLayerImageAsync(
                BackgroundImageViewerFaceImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterFacePath) ? _selectedCharacterFacePath : null);
            await SetViewerLayerImageAsync(
                BackgroundImageViewerAdornImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterAdornPath) ? _selectedCharacterAdornPath : null);
            await SetViewerLayerImageAsync(
                BackgroundImageViewerVfxImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterVfxPath) ? _selectedCharacterVfxPath : null);
        }

        private async Task SetViewerLayerImageAsync(Image image, string? path)
        {
            image.RenderTransform = BackgroundImageViewerTransform;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                image.Source = null;
                image.Visibility = Visibility.Collapsed;
                return;
            }

            await ThumbnailFactory.LoadThumbnailFromFileAsync(image, path);
            image.Visibility = Visibility.Visible;
        }

        private void ClearBackgroundImageViewerLayerImages()
        {
            _ = SetViewerLayerImageAsync(BackgroundImageViewerFaceImage, null);
            _ = SetViewerLayerImageAsync(BackgroundImageViewerAdornImage, null);
            _ = SetViewerLayerImageAsync(BackgroundImageViewerVfxImage, null);
            BackgroundImageViewerImage.RenderTransform = BackgroundImageViewerTransform;
        }

        private void SetBackgroundImageViewerEditingEnabled(bool isEnabled)
        {
            BackgroundImageViewerRemarkButton.IsEnabled = isEnabled;
            BackgroundImageViewerReplaceButton.IsEnabled = isEnabled;
            BackgroundImageViewerDeleteButton.IsEnabled = isEnabled;
        }

        private void SetSelectedCharacterLayerPath(CharacterLayerKind layerKind, string layerPath)
        {
            switch (layerKind)
            {
                case CharacterLayerKind.Cloth:
                    _selectedCharacterClothPath = layerPath;
                    break;
                case CharacterLayerKind.Face:
                    _selectedCharacterFacePath = layerPath;
                    break;
                case CharacterLayerKind.Adorn:
                    _selectedCharacterAdornPath = layerPath;
                    break;
            }
        }

        private void UpdateCharacterLayerViewerTitle(CharacterLayerKind layerKind, string layerPath)
        {
            BackgroundImageViewerTabTitleText.Text = $"{GetCharacterLayerDisplayName(layerKind)} {Path.GetFileNameWithoutExtension(layerPath)}";
        }

        private async Task SetViewingCharacterLayerRemarkAsync(CharacterLayerKind layerKind, string layerPath)
        {
            var updatedPath = layerKind switch
            {
                CharacterLayerKind.Cloth => await SetCharacterClothRemarkAsync(layerPath),
                CharacterLayerKind.Face => await SetCharacterFaceRemarkAsync(layerPath),
                CharacterLayerKind.Adorn => await SetCharacterAdornRemarkAsync(layerPath),
                _ => null
            };

            if (string.IsNullOrWhiteSpace(updatedPath) || !File.Exists(updatedPath))
            {
                return;
            }

            _viewingCharacterLayer = new CharacterLayerViewerState(layerKind, updatedPath);
            SetSelectedCharacterLayerPath(layerKind, updatedPath);
            UpdateCharacterLayerViewerTitle(layerKind, updatedPath);
            await ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, updatedPath);
        }

        private async Task<bool> DeleteViewingCharacterLayerAsync(CharacterLayerKind layerKind, string layerPath)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => await DeleteCharacterClothAsync(layerPath),
                CharacterLayerKind.Face => await DeleteCharacterFaceAsync(layerPath),
                CharacterLayerKind.Adorn => await DeleteCharacterAdornAsync(layerPath),
                _ => false
            };
        }

        private void CloseBackgroundImageViewer()
        {
            _ = CloseBackgroundImageViewerAsync();
        }

        private async Task CloseBackgroundImageViewerAsync()
        {
            _isPanningBackgroundImage = false;
            var shouldReturnToCharacterDetail =
                (_viewingCharacterLayer is not null || _isViewingCharacterComposite) && _currentCharacter is not null;
            var lastImagePath = _viewingBackgroundImagePath;
            _viewingBackgroundImagePath = null;
            _viewingCharacterLayer = null;
            _isViewingCharacterComposite = false;
            BackgroundImageViewerImage.Source = null;
            ClearBackgroundImageViewerLayerImages();
            ResetBackgroundImageViewerTransform();
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;

            if (shouldReturnToCharacterDetail)
            {
                // 立绘的单层/合成查看：回角色详情（这一层不进返回栈）。
                CharacterDetailPage.Visibility = Visibility.Visible;
                CharacterPreviewSurface.Focus(FocusState.Programmatic);
                return;
            }

            // 背景图/道具图片：弹掉查看层，回到原来的网格（不是回分类卡列表）。
            if (_assetLayerStack.Count > 0 && _assetLayerStack[^1].Kind == AssetLibraryLayerKind.BackgroundDetail)
            {
                await GoBackOneAssetLayerAsync();
            }
            else if (_currentAssetLibrary is not null)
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
                    if (item is FrameworkElement element &&
                        element.Tag is string itemPath &&
                        PathsEqual(itemPath, path))
                    {
                        AssetBrowserHost.CardsHost.ScrollIntoView(item);
                        return;
                    }
                }
            });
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

        private bool HandleCharacterCompositeViewerKeyDown(KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Q:
                    _ = CycleCharacterCompositeViewerLayerAsync(CharacterLayerKind.Adorn, -1);
                    e.Handled = true;
                    return true;
                case Windows.System.VirtualKey.E:
                    _ = CycleCharacterCompositeViewerLayerAsync(CharacterLayerKind.Adorn, 1);
                    e.Handled = true;
                    return true;
                case Windows.System.VirtualKey.A:
                    _ = CycleCharacterCompositeViewerLayerAsync(CharacterLayerKind.Face, -1);
                    e.Handled = true;
                    return true;
                case Windows.System.VirtualKey.D:
                    _ = CycleCharacterCompositeViewerLayerAsync(CharacterLayerKind.Face, 1);
                    e.Handled = true;
                    return true;
                case Windows.System.VirtualKey.Z:
                    _ = CycleCharacterCompositeViewerLayerAsync(CharacterLayerKind.Cloth, -1);
                    e.Handled = true;
                    return true;
                case Windows.System.VirtualKey.C:
                    _ = CycleCharacterCompositeViewerLayerAsync(CharacterLayerKind.Cloth, 1);
                    e.Handled = true;
                    return true;
                default:
                    return false;
            }
        }

        private async Task CycleCharacterCompositeViewerLayerAsync(CharacterLayerKind layerKind, int direction)
        {
            await CycleCharacterDetailLayerAsync(layerKind, direction);
            await LoadCharacterCompositeViewerImagesAsync();
            BackgroundImageViewerPage.Focus(FocusState.Programmatic);
        }

        private void BackgroundImageViewerPage_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            PlayNegativeSound();
            CloseBackgroundImageViewer();
            e.Handled = true;
        }

        // ---------------- 底栏：上一张 / 下一张 / 缩放 ----------------

        private void BackgroundImageViewerPreviousButton_Click(object sender, RoutedEventArgs e) => ShowAdjacentViewerImage(-1);

        private void BackgroundImageViewerNextButton_Click(object sender, RoutedEventArgs e) => ShowAdjacentViewerImage(1);

        private void BackgroundImageViewerZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBackgroundImageViewer(1.1);

        private void BackgroundImageViewerZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBackgroundImageViewer(1 / 1.1);

        private void BackgroundImageViewerFitButton_Click(object sender, RoutedEventArgs e) => ResetBackgroundImageViewerTransform();

        private void ZoomBackgroundImageViewer(double factor)
        {
            SetBackgroundImageViewerScale(_backgroundImageViewerScale * factor);
        }

        private void SetBackgroundImageViewerScale(double scale)
        {
            _backgroundImageViewerScale = Math.Clamp(scale, 0.1, 8);
            var translateX = BackgroundImageViewerTransform.TranslateX;
            var translateY = BackgroundImageViewerTransform.TranslateY;
            ClampBackgroundImageTranslation(ref translateX, ref translateY);
            BackgroundImageViewerTransform.ScaleX = _backgroundImageViewerScale;
            BackgroundImageViewerTransform.ScaleY = _backgroundImageViewerScale;
            BackgroundImageViewerTransform.TranslateX = translateX;
            BackgroundImageViewerTransform.TranslateY = translateY;
            UpdateBackgroundImageViewerZoomText();
        }

        private void UpdateBackgroundImageViewerZoomText()
        {
            BackgroundImageViewerZoomText.Text = $"{Math.Round(_backgroundImageViewerScale * 100)}%";
        }

        /// <summary>
        /// 刷新底栏的"第 n / N 张"与上一张/下一张的可用状态。
        /// 背景图/道具图片按**图自己所在目录**算；立绘单层按当前图层的列表算；合成查看没有相邻项。
        /// </summary>
        private void UpdateBackgroundImageViewerNavigation()
        {
            if (_isViewingCharacterComposite)
            {
                BackgroundImageViewerPositionText.Text = string.Empty;
                BackgroundImageViewerPreviousButton.IsEnabled = false;
                BackgroundImageViewerNextButton.IsEnabled = false;
                return;
            }

            var (paths, index) = GetBackgroundImageViewerNavigationState();
            BackgroundImageViewerPositionText.Text = index >= 0
                ? $"第 {index + 1} / {paths.Count} 张"
                : string.Empty;
            BackgroundImageViewerPreviousButton.IsEnabled = index > 0;
            BackgroundImageViewerNextButton.IsEnabled = index >= 0 && index < paths.Count - 1;
        }

        private (IReadOnlyList<string> Paths, int Index) GetBackgroundImageViewerNavigationState()
        {
            if (_viewingCharacterLayer is { } layer && _currentCharacter is not null)
            {
                var layerPaths = CharacterLayerAssetService.GetLayerPaths(_currentCharacter, layer.Kind);
                return (layerPaths, layerPaths.FindIndex(path => PathsEqual(path, layer.Path)));
            }

            if (_viewingBackgroundImagePath is { } imagePath)
            {
                var imagePaths = ImageSetService.GetFilePaths(GetImageSetFolderOf(imagePath));
                return (imagePaths, imagePaths.FindIndex(path => PathsEqual(path, imagePath)));
            }

            return ([], -1);
        }

        private void BackgroundImageViewerCanvas_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(BackgroundImageViewerCanvas);
            var pointerPosition = point.Position;
            var previousScale = _backgroundImageViewerScale;
            var zoomFactor = point.Properties.MouseWheelDelta > 0 ? 1.1 : 0.9;
            _backgroundImageViewerScale = Math.Clamp(_backgroundImageViewerScale * zoomFactor, 0.1, 8);

            var actualZoomFactor = _backgroundImageViewerScale / previousScale;
            var canvasCenterX = BackgroundImageViewerCanvas.ActualWidth / 2;
            var canvasCenterY = BackgroundImageViewerCanvas.ActualHeight / 2;
            var offsetFromCenterX = pointerPosition.X - canvasCenterX - BackgroundImageViewerTransform.TranslateX;
            var offsetFromCenterY = pointerPosition.Y - canvasCenterY - BackgroundImageViewerTransform.TranslateY;
            var proposedTranslateX =
                BackgroundImageViewerTransform.TranslateX - offsetFromCenterX * (actualZoomFactor - 1);
            var proposedTranslateY =
                BackgroundImageViewerTransform.TranslateY - offsetFromCenterY * (actualZoomFactor - 1);
            ClampBackgroundImageTranslation(ref proposedTranslateX, ref proposedTranslateY);

            BackgroundImageViewerTransform.ScaleX = _backgroundImageViewerScale;
            BackgroundImageViewerTransform.ScaleY = _backgroundImageViewerScale;
            BackgroundImageViewerTransform.TranslateX = proposedTranslateX;
            BackgroundImageViewerTransform.TranslateY = proposedTranslateY;
            UpdateBackgroundImageViewerZoomText();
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

        private void ShowAdjacentBackgroundImage(int direction)
        {
            if (_currentAssetLibrary is null || _viewingBackgroundImagePath is null)
            {
                return;
            }

            // 按**正在看的那张图自己所在的目录**取邻居 —— 这样背景图和道具图片
            // 各在各的分类里前后翻，不会翻到另一个分类去。
            var orderedPaths = ImageSetService.GetFilePaths(GetImageSetFolderOf(_viewingBackgroundImagePath));
            var currentIndex = orderedPaths.FindIndex(path => PathsEqual(path, _viewingBackgroundImagePath));
            if (currentIndex < 0)
            {
                return;
            }

            var nextIndex = currentIndex + direction;
            if (nextIndex < 0 || nextIndex >= orderedPaths.Count)
            {
                return;
            }

            PlaySelectionSound();
            ShowBackgroundImageViewerPage(orderedPaths[nextIndex]);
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

        private void ShowAdjacentCharacterLayer(int direction, CharacterLayerKind layerKind, string currentPath)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            var orderedPaths = CharacterLayerAssetService.GetLayerPaths(_currentCharacter, layerKind);
            var currentIndex = orderedPaths.FindIndex(path => PathsEqual(path, currentPath));
            if (currentIndex < 0)
            {
                return;
            }

            var nextIndex = currentIndex + direction;
            if (nextIndex < 0 || nextIndex >= orderedPaths.Count)
            {
                return;
            }

            PlaySelectionSound();
            ShowCharacterLayerViewerPage(orderedPaths[nextIndex], layerKind);
        }

        private async void BackgroundImageViewerRemarkButton_Click(object sender, RoutedEventArgs e)
        {
            var currentLayer = _viewingCharacterLayer;
            if (currentLayer is not null)
            {
                await SetViewingCharacterLayerRemarkAsync(currentLayer.Kind, currentLayer.Path);
                return;
            }

            if (_viewingBackgroundImagePath is null)
            {
                return;
            }

            var updatedPath = await SetBackgroundImageRemarkAsync(_viewingBackgroundImagePath);
            if (string.IsNullOrWhiteSpace(updatedPath) || !File.Exists(updatedPath))
            {
                return;
            }

            _viewingBackgroundImagePath = updatedPath;
            BackgroundImageViewerTabTitleText.Text = Path.GetFileNameWithoutExtension(updatedPath);
            await ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, updatedPath);
        }

        private async void BackgroundImageViewerReplaceButton_Click(object sender, RoutedEventArgs e)
        {
            var currentLayer = _viewingCharacterLayer;
            if (currentLayer is not null)
            {
                await ReplaceCharacterLayerAsync(currentLayer.Kind, currentLayer.Path);
                return;
            }

            if (_viewingBackgroundImagePath is null)
            {
                return;
            }

            await ReplaceBackgroundImageAsync(_viewingBackgroundImagePath);
        }

        private async void BackgroundImageViewerDeleteButton_Click(object sender, RoutedEventArgs e)
        {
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

            var deleted = await DeleteBackgroundImageAsync(_viewingBackgroundImagePath);
            if (deleted)
            {
                CloseBackgroundImageViewer();
            }
        }

                        /// <summary>松开播放器对当前文件的占用（规整前必须做，否则写回会被 Windows 拒绝）。</summary>
                                                        private void ShowAdjacentMusic(int direction)
        {
            if (_currentAssetLibrary is null || _playingMusicPath is null)
            {
                return;
            }

            var orderedPaths = AudioAssetService.GetFilePaths(GetAudioFolderPath(_currentAssetLibrary, _playingAudioKind));
            var currentIndex = orderedPaths.FindIndex(path => PathsEqual(path, _playingMusicPath));
            if (currentIndex < 0)
            {
                return;
            }

            var nextIndex = currentIndex + direction;
            if (nextIndex < 0 || nextIndex >= orderedPaths.Count)
            {
                return;
            }

            PlaySelectionSound();
            _ = ShowBgmDetailPageAsync(orderedPaths[nextIndex], _playingAudioKind);
        }

                            }
}
