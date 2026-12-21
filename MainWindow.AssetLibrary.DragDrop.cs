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
        private async void CharacterClothGridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            await CharacterLayerGridView_DragItemsCompleted(
                CharacterClothGridView,
                CharacterLayerKind.Cloth,
                _isNormalizingCharacterClothes,
                () => _isNormalizingCharacterClothes = true,
                () => _isNormalizingCharacterClothes = false,
                () => _draggingCharacterClothItem = null,
                "服装",
                character => character.Code);
        }

        private void CharacterClothGridView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        {
            CharacterLayerGridView_DragItemsStarting(CharacterClothGridView, e, item => _draggingCharacterClothItem = item);
        }

        private void CharacterClothGridView_DragOver(object sender, DragEventArgs e)
        {
            CharacterLayerGridView_DragOver(CharacterClothGridView, _draggingCharacterClothItem, e);
        }

        private void CharacterClothDropZone_DragEnter(object sender, DragEventArgs e)
        {
            CharacterLayerDropZone_DragEnterOrOver(_draggingCharacterClothItem, e);
        }

        private void CharacterClothDropZone_DragOver(object sender, DragEventArgs e)
        {
            CharacterLayerDropZone_DragEnterOrOver(_draggingCharacterClothItem, e);
        }

        private async void CharacterClothDropZone_Drop(object sender, DragEventArgs e)
        {
            await CharacterLayerDropZone_Drop(
                e,
                _draggingCharacterClothItem,
                () => MoveGridViewItemToEnd(CharacterClothGridView, _draggingCharacterClothItem),
                ImportCharacterClothesAsync,
                "服装");
        }

        private async void CharacterFaceGridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            await CharacterLayerGridView_DragItemsCompleted(
                CharacterFaceGridView,
                CharacterLayerKind.Face,
                _isNormalizingCharacterFaces,
                () => _isNormalizingCharacterFaces = true,
                () => _isNormalizingCharacterFaces = false,
                () => _draggingCharacterFaceItem = null,
                "表情");
        }

        private void CharacterFaceGridView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        {
            CharacterLayerGridView_DragItemsStarting(CharacterFaceGridView, e, item => _draggingCharacterFaceItem = item);
        }

        private void CharacterFaceGridView_DragOver(object sender, DragEventArgs e)
        {
            CharacterLayerGridView_DragOver(CharacterFaceGridView, _draggingCharacterFaceItem, e);
        }

        private void CharacterFaceDropZone_DragEnter(object sender, DragEventArgs e)
        {
            CharacterLayerDropZone_DragEnterOrOver(_draggingCharacterFaceItem, e);
        }

        private void CharacterFaceDropZone_DragOver(object sender, DragEventArgs e)
        {
            CharacterLayerDropZone_DragEnterOrOver(_draggingCharacterFaceItem, e);
        }

        private async void CharacterFaceDropZone_Drop(object sender, DragEventArgs e)
        {
            await CharacterLayerDropZone_Drop(
                e,
                _draggingCharacterFaceItem,
                () => MoveGridViewItemToEnd(CharacterFaceGridView, _draggingCharacterFaceItem),
                ImportCharacterFacesAsync,
                "表情");
        }

        private async void CharacterAdornGridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            await CharacterLayerGridView_DragItemsCompleted(
                CharacterAdornGridView,
                CharacterLayerKind.Adorn,
                _isNormalizingCharacterAdorns,
                () => _isNormalizingCharacterAdorns = true,
                () => _isNormalizingCharacterAdorns = false,
                () => _draggingCharacterAdornItem = null,
                "装饰");
        }

        private async Task CharacterLayerGridView_DragItemsCompleted(
            GridView gridView,
            CharacterLayerKind layerKind,
            bool isNormalizing,
            Action beginNormalize,
            Action endNormalize,
            Action clearDraggingItem,
            string logLabel,
            Func<CharacterInfo, string?>? characterCodeSelector = null)
        {
            if (_currentCharacter is null || isNormalizing)
            {
                clearDraggingItem();
                return;
            }

            var orderedPaths = GetOrderedExistingTaggedPaths(gridView);
            clearDraggingItem();
            if (orderedPaths.Count == 0)
            {
                return;
            }

            // 旧隐藏网格还保留着，但落位链统一走新事务：索引同步、原始版迁移、
            // 小预览重映射都在 ApplyCharacterLayerOrderAsync 里只写一份。
            await ApplyCharacterLayerOrderAsync(layerKind, orderedPaths);
        }

        private static void CharacterLayerDropZone_DragEnterOrOver(FrameworkElement? draggingItem, DragEventArgs e)
        {
            if (draggingItem is not null)
            {
                e.AcceptedOperation = DataPackageOperation.Move;
                e.Handled = true;
                return;
            }

            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.Handled = true;
            }
        }

        private void CharacterAdornGridView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        {
            CharacterLayerGridView_DragItemsStarting(CharacterAdornGridView, e, item => _draggingCharacterAdornItem = item);
        }

        private static void CharacterLayerGridView_DragItemsStarting(
            GridView gridView,
            DragItemsStartingEventArgs e,
            Action<FrameworkElement?> setDraggingItem)
        {
            setDraggingItem(ResolveDraggedGridViewItem(gridView, e));
        }

        private void CharacterAdornGridView_DragOver(object sender, DragEventArgs e)
        {
            CharacterLayerGridView_DragOver(CharacterAdornGridView, _draggingCharacterAdornItem, e);
        }

        private void CharacterAdornDropZone_DragEnter(object sender, DragEventArgs e)
        {
            CharacterLayerDropZone_DragEnterOrOver(_draggingCharacterAdornItem, e);
        }

        private void CharacterAdornDropZone_DragOver(object sender, DragEventArgs e)
        {
            CharacterLayerDropZone_DragEnterOrOver(_draggingCharacterAdornItem, e);
        }

        private async void CharacterAdornDropZone_Drop(object sender, DragEventArgs e)
        {
            await CharacterLayerDropZone_Drop(
                e,
                _draggingCharacterAdornItem,
                () => MoveGridViewItemToEnd(CharacterAdornGridView, _draggingCharacterAdornItem),
                ImportCharacterAdornsAsync,
                "装饰");
        }

        private async Task CharacterLayerDropZone_Drop(
            DragEventArgs e,
            FrameworkElement? draggingItem,
            Action moveDraggingItemToEnd,
            Func<IEnumerable<string>, Task<int>> importAsync,
            string logLabel)
        {
            if (draggingItem is not null)
            {
                moveDraggingItemToEnd();
                e.Handled = true;
                return;
            }

            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            e.Handled = true;
            var deferral = e.GetDeferral();
            try
            {
                var storageItems = await e.DataView.GetStorageItemsAsync();
                var droppedPaths = storageItems
                    .OfType<StorageFile>()
                    .Select(file => file.Path)
                    .Where(path => ImageSetService.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    .ToList();

                var importedCount = await importAsync(droppedPaths);
                if (importedCount > 0)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Success,
                        $"{logLabel}已导入",
                        $"已拖入导入 {importedCount} 个文件。",
                        logMessage: $"拖入导入{logLabel}：{importedCount} 个文件。");
                }
                else
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        $"没有导入{logLabel}",
                        "拖入内容中没有可导入的图片文件。",
                        logMessage: $"拖入内容中没有可导入的{logLabel}图片文件。");
                }
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{logLabel}导入失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"拖入导入{logLabel}失败。");
            }
            finally
            {
                deferral.Complete();
            }
        }

        private static void CharacterLayerGridView_DragOver(GridView gridView, FrameworkElement? draggingItem, DragEventArgs e)
        {
            if (draggingItem is null || gridView.Items.Count <= 1)
            {
                return;
            }

            e.AcceptedOperation = DataPackageOperation.Move;
            var pointerPosition = e.GetPosition(gridView);
            if (IsPointerInTrailingBlankArea(gridView, pointerPosition, draggingItem))
            {
                MoveGridViewItemToEnd(gridView, draggingItem);
            }
        }

        private void CharacterLayerGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var imagePath = GetImagePathFromCharacterLayerClickedItem(e.ClickedItem);
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                AppendLog(LogKind.Warning, $"点击立绘图层时未识别图片路径：{e.ClickedItem?.GetType().Name ?? "null"}");
                return;
            }

            PlaySelectionSound();
            if (ReferenceEquals(sender, CharacterClothGridView))
            {
                ShowCharacterLayerViewerPage(imagePath, CharacterLayerKind.Cloth);
            }
            else if (ReferenceEquals(sender, CharacterFaceGridView))
            {
                ShowCharacterLayerViewerPage(imagePath, CharacterLayerKind.Face);
            }
            else if (ReferenceEquals(sender, CharacterAdornGridView))
            {
                ShowCharacterLayerViewerPage(imagePath, CharacterLayerKind.Adorn);
            }
        }

        private static string? GetImagePathFromCharacterLayerClickedItem(object? clickedItem)
        {
            if (clickedItem is GridViewItem gridViewItem)
            {
                if (gridViewItem.Tag is string itemPath)
                {
                    return itemPath;
                }

                if (gridViewItem.Content is FrameworkElement contentElement &&
                    contentElement.Tag is string contentPath)
                {
                    return contentPath;
                }
            }

            if (clickedItem is FrameworkElement element)
            {
                if (element.Tag is string elementPath)
                {
                    return elementPath;
                }

                if (element.DataContext is GridViewItem dataItem &&
                    dataItem.Tag is string dataItemPath)
                {
                    return dataItemPath;
                }
            }

            return null;
        }

        private static bool IsPointerInTrailingBlankArea(
            GridView gridView,
            Windows.Foundation.Point pointerPosition,
            FrameworkElement draggingItem)
        {
            var visibleItems = gridView.Items
                .OfType<FrameworkElement>()
                .Where(item => !ReferenceEquals(item, draggingItem))
                .ToList();

            if (visibleItems.Count == 0)
            {
                return false;
            }

            var lastItem = visibleItems.Last();
            var lastItemOrigin = lastItem.TransformToVisual(gridView)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            var lastItemRight = lastItemOrigin.X + lastItem.ActualWidth;
            var sameRowAsLastItem =
                pointerPosition.Y >= lastItemOrigin.Y &&
                pointerPosition.Y <= lastItemOrigin.Y + lastItem.ActualHeight;

            return sameRowAsLastItem && pointerPosition.X > lastItemRight;
        }

    }
}
