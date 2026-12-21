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

            var openWatch = Stopwatch.StartNew();
            // 源文件区复用这个查看器（用户 2026-12-01：「直接复用背景图那一套查看吧，
            // 只是操作层只有改名和删除」）。它做的素材专属事情要按这个开关收掉：
            // 标签条、替换、查找引用、前后翻图（都依赖素材分类与编号），
            // 留下的只有信息面板（尺寸/格式/大小/时间）+ 改名 + 删除。
            var isSourceFile = _browsingSourceFiles;
            // 项目图标在素材页里是只读展示（更换入口在项目详情的「操作」里），
            // 不能复用背景图的改名/替换/删除 —— 那会按图集编号规则改坏图标文件名。
            var isProjectIcon = _currentAssetLibrary is not null &&
                string.Equals(
                    GetImageSetFolderOf(imagePath),
                    GetProjectIconFolderPath(_currentAssetLibrary.Path),
                    StringComparison.OrdinalIgnoreCase);
            var isProtectedDefault = !isSourceFile &&
                !isProjectIcon &&
                DefaultAssetService.IsProtectedDefault(imagePath);

            _viewingBackgroundImagePath = imagePath;
            _viewingCharacterLayer = null;
            _isViewingCharacterComposite = false;
            // 背景图 / 道具图也可能有初始文件（规整或替换前存的那一版），按当前对象重算这一行。
            UpdateImageViewerRestoreButton();

            // 源文件区查看的不是图层（上面已把 _viewingCharacterLayer 置空），《编辑》整张卡片自然收起。
            UpdateBackgroundImageViewerEditCard();

            // ---- 素材页专属的操作在源文件区 / 项目图标上收起 ----
            var showMaterialActions = !isSourceFile && !isProjectIcon;
            BackgroundImageViewerTagStrip.Visibility = showMaterialActions ? Visibility.Visible : Visibility.Collapsed;
            BackgroundImageViewerReplaceButton.Visibility = showMaterialActions ? Visibility.Visible : Visibility.Collapsed;
            BackgroundImageViewerFindReferencesButton.Visibility = showMaterialActions ? Visibility.Visible : Visibility.Collapsed;
            // 前后翻图是按素材分类/编号算的，源文件区没有那套编号，收掉免得点出乱子。
            BackgroundImageViewerPreviousButton.Visibility = isSourceFile ? Visibility.Collapsed : Visibility.Visible;
            BackgroundImageViewerNextButton.Visibility = isSourceFile ? Visibility.Collapsed : Visibility.Visible;
            BackgroundImageViewerPositionText.Visibility = isSourceFile ? Visibility.Collapsed : Visibility.Visible;
            // 项目图标只读：改名/替换/删除都收掉。
            BackgroundImageViewerRenameButton.Visibility = isProjectIcon ? Visibility.Collapsed : Visibility.Visible;
            BackgroundImageViewerDeleteButton.Visibility = isProjectIcon ? Visibility.Collapsed : Visibility.Visible;

            BackgroundImageViewerTabTitleText.Text = Path.GetFileNameWithoutExtension(imagePath);
            BackgroundImageViewerTagCard.Visibility = showMaterialActions ? Visibility.Visible : Visibility.Collapsed;
            BackgroundImageViewerPreviewCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
            if (showMaterialActions)
            {
                RefreshAssetTagStrip(BackgroundImageViewerTagStrip, imagePath);
            }

            ResetBackgroundReferencesUi(IsViewingBackgroundImageFromBackgroundCategory());
            SetBackgroundImageViewerEditingEnabled(!isProtectedDefault);
            ResetBackgroundImageViewerTransform();
            ClearBackgroundImageViewerLayerImages();
            _ = LoadBackgroundViewerImageAsync(imagePath);

            // 不换页：查看器和角色详情同一种「层」，盖在卡片区上，顶部路径栏与设置始终在。
            ShowBackgroundImageViewerLayer();
            SetAssetLibraryPath(imagePath);

            // 入返回栈：关闭时弹栈回背景图/道具图片网格，并记住是哪一张（用来滚回可见位置）。
            // 前后翻图不重复压栈，只把栈顶那条换成新的。
            // ⚠️ 源文件区**不压栈**：它的层级自己管，关闭时走 FillSourceFileFolder，
            // 压进去反而会在栈里留一条永远弹不掉的记录。
            if (!isSourceFile)
            {
                PushAssetLayerEntry(
                    new AssetLibraryLayerEntry(
                        AssetLibraryLayerKind.BackgroundDetail,
                        CategoryKey: _currentAssetCategoryKey,
                        ImagePath: imagePath),
                    replaceSameKind: true);
            }

            UpdateBackgroundImageViewerNavigation();
            UpdateBackgroundImageViewerFilmstrip(imagePath);
            BackgroundImageViewerInfoPanel.Visibility = Visibility.Visible;
            _ = RefreshBackgroundImageViewerInfoAsync();
            BackgroundImageViewerPage.Focus(FocusState.Programmatic);
            AppendLog(LogKind.User, $"打开图片查看：{Path.GetFileName(imagePath)}");
            AppendLog(
                LogKind.Info,
                $"[性能] 打开图片查看：{openWatch.ElapsedMilliseconds} ms（{Path.GetFileName(imagePath)}）");
        }

        private async Task LoadBackgroundViewerImageAsync(string imagePath)
        {
            var watch = Stopwatch.StartNew();
            await ThumbnailFactory.LoadThumbnailFromFileAsync(
                BackgroundImageViewerImage,
                imagePath,
                shouldApply: () => _viewingBackgroundImagePath is { } currentPath &&
                    PathsEqual(currentPath, imagePath));
            if (_viewingBackgroundImagePath is { } current && PathsEqual(current, imagePath))
            {
                AppendLog(
                    LogKind.Info,
                    $"[性能] 图片查看加载：{watch.ElapsedMilliseconds} ms（{Path.GetFileName(imagePath)}）");
            }
        }

        /// <summary>
        /// 把查看器盖到卡片区上（不切整页）。立绘的单层/合成查看也走这里 ——
        /// 三条入口共用同一块画布，行为保持一致（2026-11-24）。
        /// </summary>
        private void ShowBackgroundImageViewerLayer()
        {
            // 打开查看器时必须退出移动模式：否则关掉查看器回来点卡片，
            // 会拿着一份旧身份去"移动"（2026-11-24 用户反馈）。
            CancelMoveBackgroundImage();
            AssetBrowserHost?.SetCardsVisible(false);
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            PortraitNormalizePage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Visible;
            UpdateAssetLibraryImportAvailability();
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
            HideBackgroundImageViewerFilmstrip();
            BackgroundImageViewerTagCard.Visibility = Visibility.Collapsed;
            ResetBackgroundReferencesUi(IsCharacterLayerAssetEditable(layerKind));
            SetSelectedCharacterLayerPath(layerKind, layerPath);
            UpdateCharacterLayerViewerTitle(layerKind, layerPath);
            SetBackgroundImageViewerEditingEnabled(true);
            UpdateCharacterLayerRestoreButton();
            UpdateCharacterRangeMappingButton();
            // 《编辑》卡片（规整 + 三个打开）和规整那行同一个判据，先算显隐再填值。
            UpdateBackgroundImageViewerEditCard();
            _ = UpdatePortraitNormalizeButtonAsync();
            ResetBackgroundImageViewerTransform();
            ClearBackgroundImageViewerLayerImages();
            _ = ThumbnailFactory.LoadThumbnailFromFileAsync(
                BackgroundImageViewerImage,
                layerPath,
                shouldApply: () => _viewingCharacterLayer is { } currentLayer &&
                    PathsEqual(currentLayer.Path, layerPath));
            _ = UpdateCharacterLayerPreviewAsync();

            ShowBackgroundImageViewerLayer();
            SetAssetLibraryPath(layerPath);
            // 查看器也是返回栈的一层：关闭/上一层统一走弹栈，不再靠 Close 里猜来源。
            PushAssetLayerEntry(new AssetLibraryLayerEntry(
                AssetLibraryLayerKind.CharacterLayerDetail,
                Character: _currentCharacter,
                LayerKind: layerKind,
                ImagePath: layerPath),
                replaceSameKind: true);
            UpdateBackgroundImageViewerNavigation();
            BackgroundImageViewerInfoPanel.Visibility = Visibility.Visible;
            BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPreviewCard.Visibility = IsCharacterLayerAssetEditable(layerKind)
                ? Visibility.Visible
                : Visibility.Collapsed;
            _ = RefreshBackgroundImageViewerInfoAsync();
            BackgroundImageViewerPage.Focus(FocusState.Programmatic);
            UpdateAssetLibraryImportAvailability();
            AppendLog(LogKind.User, $"打开{GetCharacterLayerDisplayName(layerKind)}查看：{Path.GetFileName(layerPath)}");
        }

        private async Task ShowCharacterCompositeViewerPageAsync()
        {
            if (_currentCharacter is null ||
                string.IsNullOrWhiteSpace(_selectedCharacterClothPath) ||
                !File.Exists(_selectedCharacterClothPath))
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "无法查看立绘",
                    "当前角色还没有可查看的服装图层。");
                return;
            }

            _viewingBackgroundImagePath = null;
            _viewingCharacterLayer = null;
            _isViewingCharacterComposite = true;
            HideBackgroundImageViewerFilmstrip();
            BackgroundImageViewerTagCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPreviewCard.Visibility = Visibility.Collapsed;
            ResetBackgroundReferencesUi(false);
            if (BackgroundImageViewerRestoreButton is not null)
            {
                BackgroundImageViewerRestoreButton.Visibility = Visibility.Collapsed;
            }

            // 合成预览不是"一个文件"（上面已把 _viewingCharacterLayer 置空），《编辑》整张卡片自然收起。
            UpdateBackgroundImageViewerEditCard();

            BackgroundImageViewerTabTitleText.Text = $"{_currentCharacter.Name} / 分层预览";
            SetBackgroundImageViewerEditingEnabled(false);
            ResetBackgroundImageViewerTransform();
            await LoadCharacterCompositeViewerImagesAsync();

            ShowBackgroundImageViewerLayer();
            SetAssetLibraryPath(_currentCharacter.Path);
            PushAssetLayerEntry(new AssetLibraryLayerEntry(
                AssetLibraryLayerKind.CharacterCompositeDetail,
                Character: _currentCharacter),
                replaceSameKind: true);
            UpdateBackgroundImageViewerNavigation();
            // 合成预览不是"一个文件"，右栏没有可显示的信息与引用。
            BackgroundImageViewerInfoPanel.Visibility = Visibility.Collapsed;
            BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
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
            // 右栏这几行是"整行按钮"：只读 = 压暗且不可点（而不是 IsEnabled，见 SettingRowButton 的注释）。
            BackgroundImageViewerRenameButton.IsReadOnly = !isEnabled;
            BackgroundImageViewerReplaceButton.IsReadOnly = !isEnabled;
            BackgroundImageViewerDeleteButton.IsReadOnly = !isEnabled;
            BackgroundImageViewerSetPreviewButton.IsReadOnly = !isEnabled;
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
        ///   · 图层卡片的右键菜单（还没点进去的那一张，用户 2026-12-03 要求）。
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
                $"{part.DisplayName} 的适用服装已更新。");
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
            SetSelectedCharacterLayerPath(layerKind, updatedPath);
            SetAssetLibraryPath(updatedPath);
            UpdateCharacterLayerViewerTitle(layerKind, updatedPath);
            await ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, updatedPath);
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

        private void CloseBackgroundImageViewer()
        {
            _ = CloseBackgroundImageViewerAsync();
        }

        private async Task CloseBackgroundImageViewerAsync()
        {
            CancelMoveBackgroundImage();
            _isPanningBackgroundImage = false;
            // 让还在路上的详情/引用请求作废，别把结果写回已经关掉的界面。
            _backgroundImageViewerInfoRequest++;
            _backgroundImageViewerReferencesRequest++;
            var closingLayer = _viewingCharacterLayer;
            var closingComposite = _isViewingCharacterComposite;
            var lastImagePath = _viewingBackgroundImagePath ?? closingLayer?.Path;
            var closingViewerLayer = _currentAssetLayerStackTop?.Kind is
                AssetLibraryLayerKind.BackgroundDetail or
                AssetLibraryLayerKind.CharacterLayerDetail or
                AssetLibraryLayerKind.CharacterCompositeDetail;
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
            var group = groups.FirstOrDefault(item =>
                item.IsVariantGroup &&
                item.Paths.Any(path => PathsEqual(path, currentPath)));
            var groupIndex = group is null ? -1 : FindPathIndex(group.Paths, currentPath);
            var groupLabel = group is not null && groupIndex >= 0
                ? $"{group.Key} · 第 {groupIndex + 1} / {group.Paths.Count} 张"
                : null;
            return (
                navigationPaths,
                navigationPaths.FindIndex(path => PathsEqual(path, currentPath)),
                groupLabel);
        }

        /// <summary>
        /// 查看器的前后翻页范围。
        ///
        /// 折叠模式按**卡片顺序**展开组员：同一组的多张连续排列；组末的下一张进入下一张卡，
        /// 单张自然就是“相邻的图集”（用户 2026-11-26）。这样从单张翻到组首后还能原路翻回来，
        /// 不会卡在组里。展开模式按整个目录，回到旧行为；道具图片不参与背景分组。
        /// </summary>
        private (IReadOnlyList<string> Paths, int Index, string? GroupLabel) GetBackgroundImageViewerNavigationState()
        {
            if (_viewingCharacterLayer is { } layer && _currentCharacter is not null)
            {
                return GetCharacterLayerViewerNavigationState(layer.Kind, layer.Path);
            }

            if (_viewingBackgroundImagePath is { } imagePath)
            {
                var folderPath = GetImageSetFolderOf(imagePath);
                var variantCategoryKey = GetImageSetVariantCategoryKey(imagePath);
                if (string.Equals(variantCategoryKey, "backgrounds", StringComparison.OrdinalIgnoreCase))
                {
                    var expanded = IsVariantsExpanded(variantCategoryKey);
                    if (TryGetCachedBackgroundViewerNavigation(imagePath, folderPath, expanded, out var cachedState))
                    {
                        return cachedState;
                    }

                    var backgroundPaths = ImageSetService.GetFilePaths(folderPath)
                        .Where(path => !DefaultAssetService.IsDefaultBackgroundPath(path))
                        .ToList();
                    var backgroundGroups = expanded
                        ? backgroundPaths.Select(AssetVariantGroup.Single).ToList()
                        : AssetVariantGroupingService.BuildGroups(
                            backgroundPaths,
                            path => ImageSetService.ParseFileName(path, ImageSetPrefix.Background).Remark);
                    CacheBackgroundViewerNavigation(folderPath, backgroundGroups, expanded);
                    var backgroundNavigationPaths = backgroundGroups.SelectMany(group => group.Paths).ToList();
                    return expanded
                        ? (backgroundNavigationPaths, FindPathIndex(backgroundNavigationPaths, imagePath), null)
                        : BuildVariantNavigationState(backgroundGroups, backgroundNavigationPaths, imagePath);
                }

                var imagePaths = ImageSetService.GetFilePaths(folderPath);
                if (variantCategoryKey is null || IsVariantsExpanded(variantCategoryKey))
                {
                    return (
                        imagePaths,
                        imagePaths.FindIndex(path => PathsEqual(path, imagePath)),
                        null);
                }

                var prefix = string.Equals(variantCategoryKey, "backgrounds", StringComparison.OrdinalIgnoreCase)
                    ? ImageSetPrefix.Background
                    : ImageSetPrefix.Prop;
                var groups = AssetVariantGroupingService.BuildGroups(
                    imagePaths,
                    path => ImageSetService.ParseFileName(path, prefix).Remark);
                var navigationPaths = groups.SelectMany(group => group.Paths).ToList();
                return BuildVariantNavigationState(groups, navigationPaths, imagePath);
            }

            return ([], -1, null);
        }

        private static (IReadOnlyList<string> Paths, int Index, string? GroupLabel) BuildVariantNavigationState(
            IReadOnlyList<AssetVariantGroup> groups,
            IReadOnlyList<string> navigationPaths,
            string imagePath)
        {
            var group = groups.FirstOrDefault(group =>
                group.IsVariantGroup &&
                group.Paths.Any(path => PathsEqual(path, imagePath)));
            var groupIndex = group is null ? -1 : FindPathIndex(group.Paths, imagePath);
            var groupLabel = group is not null && groupIndex >= 0
                ? $"{group.Key} · 第 {groupIndex + 1} / {group.Paths.Count} 张"
                : null;
            return (navigationPaths, FindPathIndex(navigationPaths, imagePath), groupLabel);
        }

        private string? _backgroundViewerNavigationFolder;
        private List<string>? _backgroundViewerNavigationPaths;
        private List<AssetVariantGroup>? _backgroundViewerNavigationGroups;
        private bool _backgroundViewerNavigationExpanded;

        private void CacheBackgroundViewerNavigation(
            string folderPath,
            IReadOnlyList<AssetVariantGroup> groups,
            bool expanded)
        {
            _backgroundViewerNavigationFolder = folderPath;
            _backgroundViewerNavigationGroups = groups.ToList();
            _backgroundViewerNavigationPaths = groups.SelectMany(group => group.Paths).ToList();
            _backgroundViewerNavigationExpanded = expanded;
        }

        private bool TryGetCachedBackgroundViewerNavigation(
            string imagePath,
            string folderPath,
            bool expanded,
            out (IReadOnlyList<string> Paths, int Index, string? GroupLabel) state)
        {
            state = default;
            var paths = _backgroundViewerNavigationPaths;
            if (paths is null ||
                !string.Equals(_backgroundViewerNavigationFolder, folderPath, StringComparison.OrdinalIgnoreCase) ||
                _backgroundViewerNavigationExpanded != expanded ||
                FindPathIndex(paths, imagePath) < 0)
            {
                return false;
            }

            if (expanded)
            {
                state = (paths, FindPathIndex(paths, imagePath), null);
                return true;
            }

            if (_backgroundViewerNavigationGroups is not { } groups)
            {
                return false;
            }

            state = BuildVariantNavigationState(groups, paths, imagePath);
            return true;
        }

        private IReadOnlyList<string> _backgroundFilmstripPaths = [];
        private readonly Dictionary<string, Button> _backgroundFilmstripButtons = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>背景图属于差分组时，底部胶片条列出整组成员；单张或非背景图时隐藏。</summary>
        private void UpdateBackgroundImageViewerFilmstrip(string imagePath, bool refreshThumbnails = false)
        {
            if (BackgroundImageViewerFilmstripCard is null)
            {
                return;
            }

            var group = FindBackgroundCollectionGroup(imagePath);
            if (group is null)
            {
                HideBackgroundImageViewerFilmstrip();
                return;
            }

            var sameGroup = !refreshThumbnails &&
                _backgroundFilmstripPaths.Count == group.Paths.Count &&
                _backgroundFilmstripPaths.SequenceEqual(group.Paths, StringComparer.OrdinalIgnoreCase) &&
                BackgroundImageViewerFilmstripPanel.Children.Count == group.Paths.Count;
            if (!sameGroup)
            {
                BackgroundImageViewerFilmstripPanel.Children.Clear();
                _backgroundFilmstripButtons.Clear();
                _backgroundFilmstripPaths = group.Paths.ToList();
                BackgroundImageViewerFilmstripTitleText.Text = $"{group.Key} · {group.Paths.Count} 张";

                Button? currentButton = null;
                foreach (var path in group.Paths)
                {
                    var preview = new Image
                    {
                        Width = 112,
                        Height = 63,
                        Stretch = Stretch.UniformToFill
                    };
                    _ = ThumbnailFactory.LoadThumbnailFromFileAsync(preview, path, 200);
                    var label = CardShell.CreateSubtitle(ResolveBackgroundCardTitle(path));
                    label.Width = 112;
                    label.HorizontalAlignment = HorizontalAlignment.Center;
                    var button = new Button
                    {
                        Width = 128,
                        Height = 96,
                        Padding = new Thickness(4),
                        Content = new StackPanel
                        {
                            Spacing = 4,
                            Children = { preview, label }
                        },
                        Tag = path,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        VerticalContentAlignment = VerticalAlignment.Center,
                        CornerRadius = new CornerRadius(6)
                    };
                    if (Application.Current?.Resources is { } resources &&
                        resources.TryGetValue("CardButtonStyle", out var styleObject) &&
                        styleObject is Style cardStyle)
                    {
                        button.Style = cardStyle;
                    }

                    button.Click += (_, _) =>
                    {
                        if (_viewingBackgroundImagePath is { } current && PathsEqual(current, path))
                        {
                            return;
                        }

                        ShowBackgroundImageViewerPage(path);
                    };
                    ToolTipService.SetToolTip(button, Path.GetFileNameWithoutExtension(path));
                    BackgroundImageViewerFilmstripPanel.Children.Add(button);
                    _backgroundFilmstripButtons[path] = button;
                    if (PathsEqual(path, imagePath))
                    {
                        currentButton = button;
                    }
                }

                if (currentButton is not null)
                {
                    DispatcherQueue.TryEnqueue(() => currentButton.StartBringIntoView());
                }
            }

            BackgroundImageViewerFilmstripCard.Visibility = Visibility.Visible;
            UpdateBackgroundImageViewerFilmstripSelection(imagePath);
        }

        private void UpdateBackgroundImageViewerFilmstripSelection(string imagePath)
        {
            Brush? accentBrush = Application.Current?.Resources is { } resources &&
                resources.TryGetValue("AccentFillColorDefaultBrush", out var accentObject) &&
                accentObject is Brush accent
                ? accent
                : null;
            foreach (var (path, button) in _backgroundFilmstripButtons)
            {
                var isCurrent = PathsEqual(path, imagePath);
                button.BorderThickness = new Thickness(isCurrent ? 2 : 1);
                if (isCurrent)
                {
                    if (accentBrush is not null)
                    {
                        button.BorderBrush = accentBrush;
                    }
                }
                else
                {
                    button.ClearValue(Control.BorderBrushProperty);
                }
            }
        }

        private void HideBackgroundImageViewerFilmstrip()
        {
            if (BackgroundImageViewerFilmstripCard is null)
            {
                return;
            }

            BackgroundImageViewerFilmstripCard.Visibility = Visibility.Collapsed;
            BackgroundImageViewerFilmstripPanel.Children.Clear();
            _backgroundFilmstripButtons.Clear();
            _backgroundFilmstripPaths = [];
        }

        private AssetVariantGroup? FindBackgroundCollectionGroup(string imagePath)
        {
            if (_currentAssetLibrary is null)
            {
                return null;
            }

            var folderPath = GetImageSetFolderOf(imagePath);
            if (!string.Equals(folderPath, GetBackgroundFolderPath(_currentAssetLibrary), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            IReadOnlyList<string> paths;
            if (_backgroundViewerNavigationPaths is { } cachedPaths &&
                string.Equals(_backgroundViewerNavigationFolder, folderPath, StringComparison.OrdinalIgnoreCase) &&
                FindPathIndex(cachedPaths, imagePath) >= 0)
            {
                paths = cachedPaths;
            }
            else
            {
                paths = ImageSetService.GetFilePaths(folderPath)
                    .Where(path => !DefaultAssetService.IsDefaultBackgroundPath(path))
                    .ToList();
            }

            var groups = AssetVariantGroupingService.BuildGroups(
                paths,
                path => ImageSetService.ParseFileName(path, ImageSetPrefix.Background).Remark);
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

        // 详情/引用请求的版本号：前后翻图很快时，旧请求回来不能盖掉新的。
        private int _backgroundImageViewerInfoRequest;
        private int _backgroundImageViewerReferencesRequest;
        private string? _backgroundUsageCacheLibraryPath;
        private Dictionary<int, int>? _backgroundUsageCacheCounts;
        private DateTime _backgroundUsageCacheAtUtc;
        private Task<Dictionary<int, int>>? _backgroundUsageLoadTask;
        private string? _backgroundUsageLoadLibraryPath;

        private void InvalidateBackgroundUsageCache()
        {
            _backgroundUsageCacheLibraryPath = null;
            _backgroundUsageCacheCounts = null;
            _backgroundUsageCacheAtUtc = DateTime.MinValue;
        }

        /// <summary>
        /// 统计当前项目里每个 BGindex 的引用次数，供右栏「使用频率」显示。
        /// 扫描一次后短时缓存，连续翻图不会重复读所有章节；故事数据变化后最多延迟 15 秒刷新。
        /// </summary>
        private async Task<Dictionary<int, int>?> GetBackgroundUsageCountsAsync(AssetLibraryInfo library)
        {
            if (string.Equals(_backgroundUsageCacheLibraryPath, library.Path, StringComparison.OrdinalIgnoreCase) &&
                _backgroundUsageCacheCounts is { } cached &&
                DateTime.UtcNow - _backgroundUsageCacheAtUtc < TimeSpan.FromSeconds(15))
            {
                return cached;
            }

            var task = _backgroundUsageLoadTask;
            if (task is null ||
                !string.Equals(_backgroundUsageLoadLibraryPath, library.Path, StringComparison.OrdinalIgnoreCase))
            {
                task = Task.Run(() => _storyAssetIndexSyncService.CountAssetReferences(library, "BGindex"));
                _backgroundUsageLoadTask = task;
                _backgroundUsageLoadLibraryPath = library.Path;
            }

            Dictionary<int, int> counts = [];
            try
            {
                counts = await task;
            }
            finally
            {
                if (ReferenceEquals(_backgroundUsageLoadTask, task))
                {
                    _backgroundUsageLoadTask = null;
                    _backgroundUsageLoadLibraryPath = null;
                }
            }

            if (_currentAssetLibrary is null ||
                !PathsEqual(_currentAssetLibrary.Path, library.Path) ||
                BackgroundImageViewerPage.Visibility != Visibility.Visible)
            {
                return null;
            }

            _backgroundUsageCacheLibraryPath = library.Path;
            _backgroundUsageCacheCounts = counts;
            _backgroundUsageCacheAtUtc = DateTime.UtcNow;
            return counts;
        }

        /// <summary>
        /// 右栏「文件」信息：位置、尺寸、格式、大小、修改时间、备注。
        /// 尺寸要读图片头部，异步做；读完再核对一次版本号（翻图快时会连开几次）。
        /// </summary>
        private async Task RefreshBackgroundImageViewerInfoAsync()
        {
            // 右栏那些"按当前查看对象决定在不在"的行，统一在这里重算。
            // 《编辑》卡片（规整 + 三个打开）跟着走，替换/改名/翻图之后都能自动对上。
            UpdateBackgroundImageViewerEditCard();
            UpdateImageViewerRestoreButton();
            UpdateCharacterRangeMappingButton();
            if (_viewingCharacterLayer is null && _viewingBackgroundImagePath is not null)
            {
                BackgroundImageViewerNormalizeButton.IsReadOnly = true;
                BackgroundImageViewerNormalizeButton.Value = "检查中…";
            }

            var imagePath = _viewingBackgroundImagePath ?? _viewingCharacterLayer?.Path;
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                return;
            }

            var request = ++_backgroundImageViewerInfoRequest;

            if (_browsingSourceFiles)
            {
                // 源文件区没有"第几张/共几张"的语境，也没有素材编号可解析 ——
                // 位置行留空，改名按钮走自己的文案（点它调的是源文件的重命名）。
                BackgroundImageViewerIndexRow.Value = "—";
            }
            else
            {
                var (paths, index, groupLabel) = GetBackgroundImageViewerNavigationState();
                BackgroundImageViewerIndexRow.Value = groupLabel ??
                    (index >= 0 ? $"第 {index + 1} / {paths.Count} 张" : "—");
            }

            var isBackgroundCategory = IsViewingBackgroundImageFromBackgroundCategory();
            Task<Dictionary<int, int>?>? usageTask = null;
            if (isBackgroundCategory && _currentAssetLibrary is { } usageLibrary)
            {
                BackgroundImageViewerUsageRow.Value = "统计中…";
                usageTask = GetBackgroundUsageCountsAsync(usageLibrary);
            }
            else
            {
                BackgroundImageViewerUsageRow.Value = "—";
            }

            BackgroundImageViewerFormatRow.Value = Path.GetExtension(imagePath).TrimStart('.').ToUpperInvariant();
            BackgroundImageViewerFileSizeRow.Value = "读取中…";
            BackgroundImageViewerModifiedRow.Value = "读取中…";
            BackgroundImageViewerSizeRow.Value = "读取中…";

            if (_browsingSourceFiles)
            {
                // 源文件名是画师给的原名，没有"备注"这个概念，别去解析素材命名规则
                //（解析出来也是空的，还会把按钮写成「（无备注）」）。
                BackgroundImageViewerRenameButton.Value = "点击重命名";
            }
            else
            {
                // 备注从**文件名**里解析：背景图用图集那条规则，立绘图层用图层那条（前缀不同）。
                var remark = _viewingCharacterLayer is { } layer
                    ? CharacterLayerAssetService.ParseFileName(imagePath, layer.Kind, "ALL").Remark
                    : ImageSetService.ParseFileName(imagePath).Remark;
                BackgroundImageViewerRenameButton.Value = string.IsNullOrWhiteSpace(remark) ? "（无备注）" : remark;
            }

            // 文件元数据和图片头都放到后台读，避免慢盘时在 UI 线程同步卡住。
            var metadataTask = Task.Run(() =>
            {
                try
                {
                    var info = new FileInfo(imagePath);
                    return info.Exists
                        ? (info.Length, (DateTime?)info.LastWriteTime)
                        : (0L, (DateTime?)null);
                }
                catch
                {
                    return (0L, (DateTime?)null);
                }
            });
            var pixelSizeTask = ReadImagePixelSizeAsync(imagePath);
            var (fileLength, lastWriteTime) = await metadataTask;
            var pixelSize = await pixelSizeTask;
            if (request != _backgroundImageViewerInfoRequest)
            {
                return;
            }

            BackgroundImageViewerFileSizeRow.Value = fileLength > 0 ? FormatFileSize(fileLength) : "—";
            BackgroundImageViewerModifiedRow.Value = lastWriteTime is { } modified
                ? modified.ToString("yyyy-MM-dd HH:mm")
                : "—";
            BackgroundImageViewerSizeRow.Value = pixelSize is { } size ? $"{size.Width} × {size.Height}" : "—";

            if (usageTask is not null)
            {
                Dictionary<int, int>? usageCounts = null;
                try
                {
                    usageCounts = await usageTask;
                }
                catch (Exception error)
                {
                    AppendLog(LogKind.Warning, $"统计背景图使用频率失败：{Path.GetFileName(imagePath)}", error);
                }

                if (request != _backgroundImageViewerInfoRequest)
                {
                    return;
                }

                if (usageCounts is not null &&
                    ImageSetService.GetAssetIndex(imagePath) is { } assetIndex)
                {
                    var count = usageCounts.GetValueOrDefault(assetIndex);
                    BackgroundImageViewerUsageRow.Value = count > 0 ? $"{count} 处" : "未使用";
                }
                else
                {
                    BackgroundImageViewerUsageRow.Value = "—";
                }
            }

            await UpdateImageViewerNormalizeButtonAsync(pixelSize, hasKnownSize: true);
        }

        /// <summary>只读图片头拿像素尺寸（不解全图）。读不动就返回 null，界面显示「—」。</summary>
        private static async Task<(int Width, int Height)?> ReadImagePixelSizeAsync(string imagePath)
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
        /// 右栏「引用」：这一号背景图被哪些句子用到。
        /// 只对**背景图分类**统计（道具图片不进剧情；立绘图层走的是另一套列）。
        /// 跨章节扫描可能慢，放后台线程；翻图后旧结果直接丢弃。
        /// </summary>
        private async Task RefreshBackgroundImageViewerReferencesAsync()
        {
            var request = ++_backgroundImageViewerReferencesRequest;
            BackgroundImageViewerReferencesPanel.Children.Clear();
            BackgroundImageViewerFindReferencesButton.Value = "扫描中…";
            BackgroundImageViewerFindReferencesButton.IsReadOnly = true;

            if (_currentAssetLibrary is null ||
                _viewingBackgroundImagePath is null ||
                !IsViewingBackgroundImageFromBackgroundCategory())
            {
                BackgroundImageViewerReferencesCard.Visibility = Visibility.Collapsed;
                BackgroundImageViewerFindReferencesButton.Value = "不可用";
                BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
                return;
            }

            BackgroundImageViewerReferencesCard.Visibility = Visibility.Visible;

            // ⚠️ 引用统计要的是**整个背景图目录里的 BGindex**，不是折叠组内的 1/N。
            // 折叠后组内下标会从 0 重新数；拿它去查章节会把引用指到别的图上。
            var imagePath = _viewingBackgroundImagePath!;
            var imagePaths = ImageSetService.GetFilePaths(GetImageSetFolderOf(imagePath));
            var assetIndex = imagePaths.FindIndex(path => PathsEqual(path, imagePath));
            if (assetIndex < 0)
            {
                BackgroundImageViewerReferencesSummaryRow.Value = "—";
                BackgroundImageViewerFindReferencesButton.Value = "—";
                BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
                return;
            }

            BackgroundImageViewerReferencesSummaryRow.Value = "统计中…";
            var assetLibrary = _currentAssetLibrary;
            List<StoryAssetReference> references;
            try
            {
                references = await Task.Run(() => _storyAssetIndexSyncService.CollectAssetReferences(assetLibrary, "BGindex", assetIndex));
            }
            catch (Exception ex)
            {
                if (request == _backgroundImageViewerReferencesRequest)
                {
                    BackgroundImageViewerReferencesSummaryRow.Value = "统计失败";
                    BackgroundImageViewerFindReferencesButton.Value = "统计失败";
                    BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
                }

                AppendLog(LogKind.Warning, $"统计背景图引用失败：{Path.GetFileName(_viewingBackgroundImagePath)}", ex);
                return;
            }

            if (request != _backgroundImageViewerReferencesRequest)
            {
                return;
            }

            BackgroundImageViewerReferencesSummaryRow.Value = references.Count == 0
                ? "没有章节使用"
                : $"{references.Count} 处";
            BackgroundImageViewerFindReferencesButton.Value = references.Count == 0
                ? "没有引用"
                : $"{references.Count} 处";
            BackgroundImageViewerFindReferencesButton.IsReadOnly = false;
            // 引用太多不铺满整页：只列前 50 条，剩下的给一句提示。
            const int maxReferenceButtons = 50;
            foreach (var reference in references.Take(maxReferenceButtons))
            {
                BackgroundImageViewerReferencesPanel.Children.Add(CreateAssetReferenceButton(reference));
            }

            if (references.Count > maxReferenceButtons)
            {
                BackgroundImageViewerReferencesPanel.Children.Add(new TextBlock
                {
                    Text = $"还有 {references.Count - maxReferenceButtons} 处未列出…",
                    FontSize = 12,
                    Opacity = 0.7
                });
            }
        }

        private bool IsViewingBackgroundImageFromBackgroundCategory()
        {
            if (_currentAssetLibrary is null || _viewingBackgroundImagePath is null)
            {
                return false;
            }

            return string.Equals(
                GetImageSetFolderOf(_viewingBackgroundImagePath),
                GetBackgroundFolderPath(_currentAssetLibrary),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>查看器里的图属于哪个可折叠图集分类；立绘/其他返回 null。</summary>
        private string? GetImageSetVariantCategoryKey(string imagePath)
        {
            if (_currentAssetLibrary is null)
            {
                return null;
            }

            var folderPath = GetImageSetFolderOf(imagePath);
            if (string.Equals(
                folderPath,
                GetBackgroundFolderPath(_currentAssetLibrary),
                StringComparison.OrdinalIgnoreCase))
            {
                return "backgrounds";
            }

            if (string.Equals(
                folderPath,
                GetPropImageFolderPath(_currentAssetLibrary),
                StringComparison.OrdinalIgnoreCase))
            {
                return "props";
            }

            return null;
        }

        private Button CreateAssetReferenceButton(StoryAssetReference reference)
        {
            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(new TextBlock
            {
                Text = $"{reference.ProjectName} / {reference.ChapterName}（{reference.ChapterCode}）· 第 {reference.RowIndex + 1} 句",
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(reference.Snippet))
            {
                content.Children.Add(new TextBlock
                {
                    Text = reference.Snippet,
                    FontSize = 12,
                    Opacity = 0.7,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            var button = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 6, 10, 6),
                CornerRadius = new CornerRadius(6)
            };
            button.Click += async (_, _) => await JumpToBackgroundImageReferenceAsync(reference);
            return button;
        }

        /// <summary>点引用条目 → 打开那一章并定位到那一句（跨项目时先切项目）。</summary>
        private async Task JumpToBackgroundImageReferenceAsync(StoryAssetReference reference)
        {
            try
            {
                if (_currentProject is null || !PathsEqual(_currentProject.Path, reference.Project.Path))
                {
                    _currentProject = reference.Project;
                }

                await ShowStoryEditorPageAsync(reference.Chapter);
                var targetIndex = Math.Clamp(reference.RowIndex, 0, Math.Max(0, _storyRows.Count - 1));
                NavigateToStoryRow(targetIndex, rebuildPersistentState: true);
                AppendLog(LogKind.User, $"从背景图引用跳转：{reference.ChapterCode} 第 {reference.RowIndex + 1} 句");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "跳转失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "从背景图引用跳转到剧情编辑器失败");
            }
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

        private void ShowAdjacentBackgroundImage(int direction)
        {
            if (_currentAssetLibrary is null || _viewingBackgroundImagePath is null)
            {
                return;
            }

            // 折叠模式按“折叠卡顺序 + 组员连续”翻；单张自然切到相邻图集（用户 2026-11-26）。
            // 展开模式：Get... 会返回整个目录，和旧行为一致。
            var (orderedPaths, currentIndex, _) = GetBackgroundImageViewerNavigationState();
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

        private async void BackgroundImageViewerRemarkButton_Click(object sender, RoutedEventArgs e)
        {
            // 源文件区：走自己的改名（原名原样，不加编号、不碰剧情指纹）。
            // 改完关掉查看器 —— 文件名变了，查看器标题和卡片都要重来一遍。
            if (_browsingSourceFiles && _viewingBackgroundImagePath is { } sourceRenamePath)
            {
                await RenameSourceFileAsync(sourceRenamePath);
                CloseBackgroundImageViewer();
                return;
            }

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

            var updatedPath = await RenameImageSetAssetAsync(_viewingBackgroundImagePath);
            if (string.IsNullOrWhiteSpace(updatedPath) || !File.Exists(updatedPath))
            {
                return;
            }

            _viewingBackgroundImagePath = updatedPath;
            SetAssetLibraryPath(updatedPath);
            BackgroundImageViewerTabTitleText.Text = Path.GetFileNameWithoutExtension(updatedPath);
            RefreshAssetTagStrip(BackgroundImageViewerTagStrip, updatedPath);
            await ThumbnailFactory.LoadThumbnailFromFileAsync(BackgroundImageViewerImage, updatedPath);
            // 改备注可能把这张图拆出组/并进别的组：底栏的组名与 1/N 必须立刻重算，
            // 否则会继续显示改名前的组，上一张/下一张也会按旧范围走。
            UpdateBackgroundImageViewerNavigation();
            UpdateBackgroundImageViewerFilmstrip(updatedPath, refreshThumbnails: true);
            ResetBackgroundReferencesUi(IsViewingBackgroundImageFromBackgroundCategory());
            _ = RefreshBackgroundImageViewerInfoAsync();
        }

        private async void BackgroundImageViewerReplaceButton_Click(object sender, RoutedEventArgs e)
        {
            var currentLayer = _viewingCharacterLayer;
            if (currentLayer is not null)
            {
                await ReplaceCharacterLayerAsync(currentLayer.Kind, currentLayer.Path);
                _ = RefreshBackgroundImageViewerInfoAsync();
                return;
            }

            if (_viewingBackgroundImagePath is null)
            {
                return;
            }

            var replacedPath = _viewingBackgroundImagePath;
            await ReplaceBackgroundImageAsync(replacedPath);
            if (File.Exists(replacedPath))
            {
                UpdateBackgroundImageViewerFilmstrip(replacedPath, refreshThumbnails: true);
            }

            _ = RefreshBackgroundImageViewerInfoAsync();
        }

        private async void BackgroundImageViewerDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            // 源文件区：走自己的删除（直接删磁盘文件，不重新编号、不同步剧情索引）。
            if (_browsingSourceFiles && _viewingBackgroundImagePath is { } sourceDeletePath)
            {
                await DeleteSourceFileAsync(sourceDeletePath);
                CloseBackgroundImageViewer();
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

            var orderedPaths = GetAudioNavigationPaths(_playingAudioKind);
            var currentIndex = FindPathIndex(orderedPaths, _playingMusicPath!);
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
