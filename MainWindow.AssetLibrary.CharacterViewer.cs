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
    /// <summary>立绘图层与组合预览的查看器操作。</summary>
    public sealed partial class MainWindow
    {
        private void ShowCharacterLayerViewerPage(
            string layerPath,
            CharacterLayerKind layerKind,
            bool fromReplay = false)
        {
            if (_currentCharacter is null || !File.Exists(layerPath))
            {
                return;
            }

            if (!fromReplay)
            {
                BeginAssetLibraryNavigation();
            }

            var openWatch = Stopwatch.StartNew();
            _viewingBackgroundImagePath = null;
            _viewingCharacterLayer = new CharacterLayerViewerState(layerKind, layerPath);
            _isViewingCharacterComposite = false;
            var editable = IsCharacterLayerAssetEditable(layerKind);
            BackgroundImageViewerTagCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerTagStrip.Visibility = Visibility.Collapsed;
            BackgroundImageViewerReplaceButton.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
            BackgroundImageViewerRenameButton.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
            BackgroundImageViewerDeleteButton.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
            BackgroundImageViewerPreviousButton.Visibility = Visibility.Visible;
            BackgroundImageViewerNextButton.Visibility = Visibility.Visible;
            BackgroundImageViewerPositionText.Visibility = Visibility.Visible;
            ResetBackgroundReferencesUi(editable);
            SetSelectedCharacterLayerPath(layerKind, layerPath);
            UpdateCharacterLayerViewerTitle(layerKind, layerPath);
            SetBackgroundImageViewerEditingEnabled(editable);
            UpdateCharacterLayerRestoreButton();
            UpdateCharacterRangeMappingButton();
            // 《编辑》卡片（规整 + 三个打开）和规整那行同一个判据，先算显隐再填值。
            UpdateBackgroundImageViewerEditCard();
            _ = UpdatePortraitNormalizeButtonAsync();
            ResetBackgroundImageViewerTransform();
            ClearBackgroundImageViewerLayerImages();
            _ = LoadCharacterLayerViewerImageAsync(
                layerPath,
                layerKind,
                () => _viewingCharacterLayer is { } currentLayer &&
                    PathsEqual(currentLayer.Path, layerPath));

            ShowBackgroundImageViewerLayer();
            SetAssetLibraryPath(layerPath);
            // 查看器也是返回栈的一层：关闭/上一层统一走弹栈，不再靠 Close 里猜来源。
            if (!fromReplay)
            {
                PushAssetLayerEntry(new AssetLibraryLayerEntry(
                    AssetLibraryLayerKind.CharacterLayerDetail,
                    Character: _currentCharacter,
                    LayerKind: layerKind,
                    ImagePath: layerPath),
                    replaceSameKind: true);
            }
            UpdateBackgroundImageViewerNavigation();
            UpdateImageViewerFilmstrip(layerPath);
            BackgroundImageViewerInfoPanel.Visibility = Visibility.Visible;
            BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPreviewCard.Visibility = IsCharacterLayerAssetEditable(layerKind)
                ? Visibility.Visible
                : Visibility.Collapsed;
            _ = RefreshBackgroundImageViewerInfoAsync();
            BackgroundImageViewerPage.Focus(FocusState.Programmatic);
            UpdateAssetLibraryImportAvailability();
            AppendLog(LogKind.User, $"打开{GetCharacterLayerDisplayName(layerKind)}查看：{Path.GetFileName(layerPath)}");
            AppendLog(LogKind.Info, $"[性能] 打开立绘图层查看：{Path.GetFileName(layerPath)} {openWatch.ElapsedMilliseconds} ms");
        }

        private async Task LoadCharacterLayerViewerImageAsync(
            string layerPath,
            CharacterLayerKind layerKind,
            Func<bool>? shouldApply = null)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                if (layerKind == CharacterLayerKind.Face)
                {
                    var faceSource = await LoadFaceViewerImageSourceAsync(layerPath);
                    if (faceSource is not null)
                    {
                        if (shouldApply is null || shouldApply())
                        {
                            BackgroundImageViewerImage.Source = faceSource;
                        }

                        return;
                    }
                }

                await ThumbnailFactory.LoadThumbnailFromFileAsync(
                    BackgroundImageViewerImage,
                    layerPath,
                    shouldApply: shouldApply);
            }
            finally
            {
                AppendLog(LogKind.Info, $"[性能] 立绘图层查看加载：{Path.GetFileName(layerPath)} {watch.ElapsedMilliseconds} ms");
            }
        }

        /// <summary>
        /// 表情查看器只显示不透明范围（和表情卡片同一套裁切规则），
        /// 避免 5282×4500 画布上的表情缩成一小点。
        /// </summary>
        private async Task<ImageSource?> LoadFaceViewerImageSourceAsync(string imagePath)
        {
            var bounds = await ReadOpaqueBoundsAsync(imagePath);
            if (bounds is not { } value ||
                value.Right <= value.Left ||
                value.Bottom <= value.Top)
            {
                return null;
            }

            var (left, top, right, bottom) = ExpandFaceCropBounds(
                value.Left,
                value.Top,
                value.Right,
                value.Bottom);
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(imagePath);
                using var stream = await file.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var pixelWidth = decoder.PixelWidth;
                var pixelHeight = decoder.PixelHeight;
                var cropX = (uint)Math.Clamp(Math.Floor(left * pixelWidth), 0d, (double)pixelWidth - 1);
                var cropY = (uint)Math.Clamp(Math.Floor(top * pixelHeight), 0d, (double)pixelHeight - 1);
                var cropWidth = (uint)Math.Clamp(
                    Math.Ceiling((right - left) * pixelWidth),
                    1d,
                    (double)pixelWidth - cropX);
                var cropHeight = (uint)Math.Clamp(
                    Math.Ceiling((bottom - top) * pixelHeight),
                    1d,
                    (double)pixelHeight - cropY);
                var transform = new BitmapTransform
                {
                    Bounds = new BitmapBounds
                    {
                        X = cropX,
                        Y = cropY,
                        Width = cropWidth,
                        Height = cropHeight
                    },
                    InterpolationMode = BitmapInterpolationMode.Fant
                };
                var bitmap = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.ColorManageToSRgb);
                var source = new SoftwareBitmapSource();
                await source.SetBitmapAsync(bitmap);
                return source;
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"读取表情预览失败，退回整张画布：{imagePath}", error);
                return null;
            }
        }

        private async Task ShowCharacterCompositeViewerPageAsync(bool fromReplay = false)
        {
            if (_currentCharacter is not { } character ||
                string.IsNullOrWhiteSpace(_selectedCharacterClothPath) ||
                !File.Exists(_selectedCharacterClothPath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "无法查看立绘",
                    "当前角色还没有可查看的服装图层。");
                return;
            }

            var navigationVersion = fromReplay
                ? _assetLibraryNavigationVersion
                : BeginAssetLibraryNavigation();
            _viewingBackgroundImagePath = null;
            _viewingCharacterLayer = null;
            _isViewingCharacterComposite = true;
            HideImageViewerFilmstrip();
            BackgroundImageViewerTagCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPreviewCard.Visibility = Visibility.Collapsed;
            ResetBackgroundReferencesUi(false);
            if (BackgroundImageViewerRestoreButton is not null)
            {
                BackgroundImageViewerRestoreButton.Visibility = Visibility.Collapsed;
            }

            // 合成预览不是"一个文件"（上面已把 _viewingCharacterLayer 置空），《编辑》整张卡片自然收起。
            UpdateBackgroundImageViewerEditCard();

            BackgroundImageViewerTabTitleText.Text = $"{character.Name} / 分层预览";
            SetBackgroundImageViewerEditingEnabled(false);
            ResetBackgroundImageViewerTransform();
            await LoadCharacterCompositeViewerImagesAsync(
                () => navigationVersion == _assetLibraryNavigationVersion &&
                    _currentCharacter is not null &&
                    PathsEqual(_currentCharacter.Path, character.Path));
            if (navigationVersion != _assetLibraryNavigationVersion ||
                _currentCharacter is null ||
                !PathsEqual(_currentCharacter.Path, character.Path))
            {
                return;
            }

            ShowBackgroundImageViewerLayer();
            SetAssetLibraryPath(character.Path);
            if (!fromReplay)
            {
                PushAssetLayerEntry(new AssetLibraryLayerEntry(
                    AssetLibraryLayerKind.CharacterCompositeDetail,
                    Character: character),
                    replaceSameKind: true);
            }
            UpdateBackgroundImageViewerNavigation();
            // 合成预览不是"一个文件"，右栏没有可显示的信息与引用。
            BackgroundImageViewerInfoPanel.Visibility = Visibility.Collapsed;
            BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Focus(FocusState.Programmatic);
            AppendLog(LogKind.User, $"打开组合立绘查看：{character.Name}");
        }

        private async Task LoadCharacterCompositeViewerImagesAsync(Func<bool>? shouldApply = null)
        {
            await SetViewerLayerImageAsync(BackgroundImageViewerImage, _selectedCharacterClothPath, shouldApply);
            await SetViewerLayerImageAsync(
                BackgroundImageViewerFaceImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterFacePath) ? _selectedCharacterFacePath : null,
                shouldApply);
            await SetViewerLayerImageAsync(
                BackgroundImageViewerAdornImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterAdornPath) ? _selectedCharacterAdornPath : null,
                shouldApply);
            await SetViewerLayerImageAsync(
                BackgroundImageViewerVfxImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterVfxPath) ? _selectedCharacterVfxPath : null,
                shouldApply);
        }

        private async Task SetViewerLayerImageAsync(Image image, string? path, Func<bool>? shouldApply = null)
        {
            if (shouldApply is not null && !shouldApply())
            {
                return;
            }

            image.RenderTransform = BackgroundImageViewerTransform;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                image.Source = null;
                image.Visibility = Visibility.Collapsed;
                return;
            }

            await ThumbnailFactory.LoadThumbnailFromFileAsync(image, path, shouldApply: shouldApply);
            if (shouldApply is not null && !shouldApply())
            {
                return;
            }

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
            // 右栏这几行是"整行按钮"：只读 = 压暗且不可点（而不是 IsEnabled，见 SettingRowButton 的注释）。
            BackgroundImageViewerRenameButton.IsReadOnly = !isEnabled;
            BackgroundImageViewerReplaceButton.IsReadOnly = !isEnabled;
            BackgroundImageViewerDeleteButton.IsReadOnly = !isEnabled;
            BackgroundImageViewerSetPreviewButton.IsReadOnly = !isEnabled;
        }

        private void SetSelectedCharacterLayerPath(CharacterLayerKind layerKind, string layerPath)
        {
            SetSelectedCharacterLayerField(layerKind, layerPath);
            UpdateCharacterLayerButtonValue(layerKind);
        }

        private void UpdateCharacterLayerViewerTitle(CharacterLayerKind layerKind, string layerPath)
        {
            BackgroundImageViewerTabTitleText.Text =
                $"{GetCharacterLayerDisplayName(layerKind)} {CharacterLayerAssetService.GetDisplayFileName(layerPath, layerKind)}";
        }

        private async void BackgroundImageViewerRangeMappingButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewingCharacterLayer is not { } layer)
            {
                return;
            }

            await ShowCharacterRangeMappingDialogAsync(layer.Kind, layer.Path);
        }

        /// <summary>
        /// 打开「范围适配」对话框并保存。
        ///
        /// 【为什么抽出来】(kind, path) 参数化之后，两个入口共用同一份实现：
        ///   · 查看器右栏「预览」区的整行按钮（当前在看的这一张）；
        ///   · 图层卡片的右键菜单（还没点进去的那一张）。
        /// 不抽的话就是两份"建选项 → 弹窗 → 保存 → 刷新"，
        /// 改一处漏一处，最后两边行为不一致。
        ///
        /// 只处理表情和装饰 —— 服装没有"适用哪些服装"这回事。
        /// </summary>
        private async Task ShowCharacterRangeMappingDialogAsync(CharacterLayerKind layerKind, string layerPath)
        {
            if (_currentCharacter is null ||
                layerKind is not (CharacterLayerKind.Face or CharacterLayerKind.Adorn) ||
                !File.Exists(layerPath))
            {
                return;
            }

            var layer = new CharacterLayerViewerState(layerKind, layerPath);
            var character = _currentCharacter;
            var clothFolder = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Cloth);
            var outfits = _characterLayerAssetService.GetClothAssets(character)
                .Select(asset => new
                {
                    Asset = asset,
                    Path = Path.Combine(clothFolder, asset.FileName)
                })
                .Where(item => File.Exists(item.Path))
                .Select(item => new CharacterRangeOutfitOption(
                    item.Asset.Id,
                    item.Path,
                    CharacterLayerAssetService.GetDisplayFileName(item.Path, CharacterLayerKind.Cloth)))
                .ToList();
            var part = new CharacterRangePartOption(
                layer.Kind,
                layer.Path,
                CharacterLayerAssetService.GetDisplayFileName(layer.Path, layer.Kind));
            var content = new CharacterRangeMappingDialogContent(
                [part],
                outfits,
                selected => _characterLayerAssetService.GetPartRange(character, selected.Path, selected.Kind),
                path => ThumbnailFactory.CreateThumbnail(path, 72, 90, showAddIcon: false),
                PlaySelectionSound,
                singlePart: true);
            var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
                $"范围适配 · {part.DisplayName}",
                content.Content,
                "保存",
                "取消"));
            if (result != DialogResultKind.Primary)
            {
                return;
            }

            var selection = content.ReadSelections().FirstOrDefault();
            if (selection is null)
            {
                return;
            }

            _characterLayerAssetService.SetPartRange(
                character,
                selection.PartPath,
                selection.Kind,
                selection.AppliesToAllOutfits,
                selection.OutfitIds);
            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            UpdateCharacterRangeMappingButton();
            await UpdateCharacterLayerPreviewAsync();
            // 右键菜单里改完，卡片上的角标/标题也要跟着变。
            RefreshCharacterLayerBrowseIfActive(layerKind);
            RequestDelayedRefresh();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "范围适配已保存",
                $"{part.DisplayName} 的适用服装已更新。",
                logMessage: $"设置范围适配：{part.DisplayName}");
        }

        private void UpdateCharacterRangeMappingButton()
        {
            if (BackgroundImageViewerRangeMappingButton is null)
            {
                return;
            }

            if (_currentCharacter is null ||
                _viewingCharacterLayer is not { Kind: CharacterLayerKind.Face or CharacterLayerKind.Adorn } layer ||
                !File.Exists(layer.Path))
            {
                BackgroundImageViewerRangeMappingButton.Visibility = Visibility.Collapsed;
                return;
            }

            var range = _characterLayerAssetService.GetPartRange(_currentCharacter, layer.Path, layer.Kind);
            BackgroundImageViewerRangeMappingButton.Visibility = Visibility.Visible;
            BackgroundImageViewerRangeMappingButton.Value = range.AppliesToAllOutfits
                ? "全部服装"
                : range.OutfitIds.Count == 0
                    ? "未适配"
                    : $"{range.OutfitIds.Count} 套服装";
        }

        private async Task SetViewingCharacterLayerRemarkAsync(CharacterLayerKind layerKind, string layerPath)
        {
            var updatedPath = await RenameCharacterLayerWithDialogAsync(layerKind, layerPath);

            if (string.IsNullOrWhiteSpace(updatedPath) || !File.Exists(updatedPath))
            {
                return;
            }

            _viewingCharacterLayer = new CharacterLayerViewerState(layerKind, updatedPath);
            UpdateCurrentImageDetailLayerPath(layerPath, updatedPath);
            SetSelectedCharacterLayerPath(layerKind, updatedPath);
            SetAssetLibraryPath(updatedPath);
            UpdateCharacterLayerViewerTitle(layerKind, updatedPath);
            UpdateBackgroundImageViewerNavigation();
            UpdateImageViewerFilmstrip(updatedPath, refreshThumbnails: true);
            await LoadCharacterLayerViewerImageAsync(
                updatedPath,
                layerKind,
                () => _viewingCharacterLayer is { } current &&
                    PathsEqual(current.Path, updatedPath));
            _ = RefreshBackgroundImageViewerInfoAsync();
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

        /// <summary>
        /// 立绘图层查看器当前所在的差分组；展开差分或单张时返回 null。
        /// </summary>
        private AssetVariantGroup? FindCharacterLayerVariantGroup(CharacterLayerKind layerKind, string layerPath)
        {
            if (_currentCharacter is null || IsVariantsExpanded(PortraitLayerVariantCategoryKey))
            {
                return null;
            }

            var layerPaths = CharacterLayerAssetService.GetLayerPaths(_currentCharacter, layerKind);
            var groups = AssetVariantGroupingService.BuildGroups(
                layerPaths,
                path => CharacterLayerAssetService.ParseFileName(path, layerKind, string.Empty).Remark);
            return FindVariantGroup(groups, layerPath);
        }

        /// <summary>
        /// 立绘图层查看器的翻页范围。折叠时按组卡顺序把组员连续展开，
        /// 并把底栏写成「JK · 第 1 / 3 张」；展开后回到整个图层目录。
        /// </summary>
        private (IReadOnlyList<string> Paths, int Index, string? GroupLabel) GetCharacterLayerViewerNavigationState(
            CharacterLayerKind layerKind,
            string currentPath)
        {
            if (_currentCharacter is null)
            {
                return ([], -1, null);
            }

            var layerPaths = CharacterLayerAssetService.GetLayerPaths(_currentCharacter, layerKind);
            if (IsVariantsExpanded(PortraitLayerVariantCategoryKey))
            {
                return (layerPaths, layerPaths.FindIndex(path => PathsEqual(path, currentPath)), null);
            }

            var groups = AssetVariantGroupingService.BuildGroups(
                layerPaths,
                path => CharacterLayerAssetService.ParseFileName(path, layerKind, string.Empty).Remark);
            var navigationPaths = groups.SelectMany(group => group.Paths).ToList();
            var group = FindVariantGroup(groups, currentPath);
            var groupIndex = group is null ? -1 : FindPathIndex(group.Paths, currentPath);
            var groupLabel = group is not null && groupIndex >= 0
                ? $"{group.Key} · 第 {groupIndex + 1} / {group.Paths.Count} 张"
                : null;
            return (
                navigationPaths,
                navigationPaths.FindIndex(path => PathsEqual(path, currentPath)),
                groupLabel);
        }

        private void ShowAdjacentCharacterLayer(int direction, CharacterLayerKind layerKind, string currentPath)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            var (orderedPaths, currentIndex, _) = GetCharacterLayerViewerNavigationState(layerKind, currentPath);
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

        private async void BackgroundImageViewerSetPreviewButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCharacter is not { } character || _viewingCharacterLayer is not { } layer)
            {
                return;
            }

            try
            {
                SetSelectedCharacterLayer(layer.Kind, layer.Path);
                await UpdateCharacterLayerPreviewAsync();
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "已切换预览",
                    Path.GetFileName(layer.Path),
                    logMessage: $"预览切换到{GetCharacterLayerDisplayName(layer.Kind)}：{Path.GetFileName(layer.Path)}");
                await ReturnToCharacterPreviewAsync(character);
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "设置预览失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    error,
                    $"设置立绘预览失败：{Path.GetFileName(layer.Path)}");
            }
        }

        private async Task ReturnToCharacterPreviewAsync(CharacterInfo character)
        {
            while (_assetLayerStack.Count > 1 &&
                _assetLayerStack[^1].Kind is
                    AssetLibraryLayerKind.CharacterLayerDetail or
                    AssetLibraryLayerKind.CharacterCompositeDetail or
                    AssetLibraryLayerKind.PortraitNormalize or
                    AssetLibraryLayerKind.LayerBrowse)
            {
                _assetLayerStack.RemoveAt(_assetLayerStack.Count - 1);
            }

            var alreadyOpen = _assetLayerStack.Count > 0 &&
                _assetLayerStack[^1].Kind == AssetLibraryLayerKind.CharacterDetail;
            ShowCharacterDetailPage(character, replaceCurrentLayer: alreadyOpen);
            await Task.CompletedTask;
        }
    }
}
