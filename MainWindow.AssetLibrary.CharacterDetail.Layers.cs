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
        /// 进入某个图层的浏览层：坐标、缩略图与差分折叠都复用背景图那套。
        /// 折叠时按备注里的 - 生成组卡；右上角设置切到「逐张」后才恢复单张右键。
        /// </summary>
        private void OpenCharacterLayerBrowse(CharacterLayerKind layerKind)
        {
            ShowCharacterLayerBrowse(layerKind, pushLayer: true);
        }

        /// <summary>
        /// 图层浏览层：进入时压栈，编辑完只重铺。
        /// 重铺走 <paramref name="pushLayer"/> = false，不能借 Open 再压一层。
        /// </summary>
        private void ShowCharacterLayerBrowse(CharacterLayerKind layerKind, bool pushLayer)
        {
            if (_currentCharacter is null || AssetBrowserHost is null)
            {
                return;
            }

            var character = _currentCharacter;
            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
            Directory.CreateDirectory(folderPath);
            CharacterLayerAssetService.CleanupTemporaryFiles(folderPath);
            var imagePaths = CharacterLayerAssetService.GetImagePaths(folderPath);
            if (pushLayer)
            {
                CancelMoveAsset();
                PushAssetLayerEntry(new AssetLibraryLayerEntry(
                    AssetLibraryLayerKind.LayerBrowse,
                    Character: character,
                    LayerKind: layerKind));
            }

            CharacterDetailPage.Visibility = Visibility.Collapsed;
            PortraitNormalizePage.Visibility = Visibility.Collapsed;
            var cardWidth = ComputeBackgroundCardWidth(AssetBrowserHost);
            var usePortraitCard = IsCharacterLayerAssetEditable(layerKind);
            var groups = usePortraitCard
                ? (IsVariantsExpanded(PortraitLayerVariantCategoryKey)
                    ? imagePaths.Select(AssetVariantGroup.Single).ToList()
                    : AssetVariantGroupingService.BuildGroups(
                        imagePaths,
                        path => CharacterLayerAssetService.ParseFileName(path, layerKind, string.Empty).Remark))
                : imagePaths.Select(AssetVariantGroup.Single).ToList();
            var cards = groups
                .Select(group => (object)(usePortraitCard
                    ? CreateCharacterPortraitLayerCard(cardWidth, group, layerKind)
                    : CreateCharacterImageLayerCard(group.CoverPath, layerKind)))
                .ToList();
            if (usePortraitCard)
            {
                ConfigureMoveAsset(
                    () => CharacterLayerAssetService.GetLayerPaths(character, layerKind).Cast<object>().ToList(),
                    items => ApplyCharacterLayerOrderAsync(layerKind, items.Cast<string>().ToList()));
            }

            AssetBrowserHost.SetCards(cards, preserveScroll: !pushLayer);
            AssetBrowserHost.SetCardsVisible(true);
            SetAssetLibraryPath(folderPath);
            UpdateAssetLibraryImportAvailability();
            if (pushLayer)
            {
                if (!_suppressAssetLayerPush)
                {
                    PlayLayerSlide(AssetBrowserHost, forward: true);
                }

                AppendLog(LogKind.User, $"查看图层：{layerKind}（{imagePaths.Count} 项）");
            }
        }

        /// <summary>当前正开着的图层浏览层；不是 LayerBrowse 或已切角色时返回 null。</summary>
        private CharacterLayerKind? GetCurrentCharacterLayerBrowseKind()
        {
            if (_currentAssetLayerStackTop is not { Kind: AssetLibraryLayerKind.LayerBrowse, LayerKind: { } layerKind } ||
                _currentCharacter is null ||
                CharacterDetailPage.Visibility == Visibility.Visible)
            {
                return null;
            }

            return IsCharacterLayerAssetEditable(layerKind) ? layerKind : null;
        }

        /// <summary>编辑完只在“还停在这一层”时重铺，别把别的页面盖掉。</summary>
        private void RefreshCharacterLayerBrowseIfActive(CharacterLayerKind layerKind)
        {
            if (BackgroundImageViewerPage.Visibility == Visibility.Visible ||
                CharacterDetailPage.Visibility == Visibility.Visible)
            {
                return;
            }

            if (_currentAssetLayerStackTop is { Kind: AssetLibraryLayerKind.LayerBrowse, LayerKind: { } currentKind } &&
                currentKind == layerKind &&
                _currentCharacter is not null)
            {
                ShowCharacterLayerBrowse(layerKind, pushLayer: false);
            }
        }

        /// <summary>
        /// 这个图层类型在当前角色下能不能改。
        ///
        /// 两个条件：类型本身可编辑（服装/表情/装饰）+ 当前角色**不是别名**。
        /// 用户 2026-12-03 的规矩：别名角色只读，「无法改变里面的任何数据，
        /// 除了代表色和名字，英文名字/中文名字」。
        ///
        /// 【为什么把别名判断并进这个方法、而不是每个调用点各加一次】
        /// 导入、替换、删除、排序、规整、范围适配、合成预览……十几个入口都调它。
        /// 只改这里，全部入口的只读约束一起生效；散开写必然漏一处，
        /// 而漏掉的那处就是绕过只读的后门。
        /// </summary>
        private bool IsCharacterLayerAssetEditable(CharacterLayerKind layerKind)
        {
            if (_currentCharacter is { IsLinked: true })
            {
                return false;
            }

            return layerKind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn;
        }

        /// <summary>立绘分类的“新建角色”卡（旧入口随旧网格删除后补回）。</summary>
        private Button CreateAddCharacterCard()
        {
            var content = new FontIcon
            {
                FontSize = 20,
                Glyph = "\uE710",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var card = CardShell.CreateFlatCard(null, content);
            card.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToolTipService.SetToolTip(card, "新建角色");
            card.Click += async (_, _) => await CreateCharacterAsync();
            return card;
        }

        /// <summary>
        /// 立绘图层卡：和背景图卡同一套外壳与标题带。
        /// 卡片仍用 1:2 竖卡把人物放大看清；5282×4500 只是素材输出画布，
        /// 不要求卡片把整张宽画布完整展示。
        /// </summary>
        private Button CreateCharacterPortraitLayerCard(
            double cardWidth,
            AssetVariantGroup group,
            CharacterLayerKind layerKind)
        {
            var imagePath = group.CoverPath;
            var isFace = layerKind == CharacterLayerKind.Face;
            var cardHeight = Math.Round(isFace ? cardWidth : cardWidth * 2);
            var contentWidth = Math.Max(1, cardWidth - 16);
            var contentHeight = Math.Max(1, cardHeight - 16);
            var titleFontSize = cardWidth < 230 ? 13 : 14;

            // 卡片只是浏览缩略图，按卡片尺寸和解码倍率取宽度；详情/合成预览仍走原分辨率。
            // 走文件流而不是 UriSource：还原/替换后路径不变，URI 缓存会残留旧图。
            var previewDecodeWidth = ResolveCharacterCardDecodeWidth(cardWidth);

            UIElement previewHost;
            if (isFace)
            {
                // 表情素材整张画布只有中间一小块，按 alpha 实际范围裁切，
                // 只影响显示，不改文件本身。
                previewHost = CreateFaceCropHost(imagePath, contentWidth, contentHeight, previewDecodeWidth);
            }
            else
            {
                var previewBitmap = new BitmapImage();
                // Image 的 UniformToFill 在 WinUI 里实际按左上角锚点裁，宽画布的立绘会只剩右边一条。
                // 用 ImageBrush 才能显式把 AlignmentX/Y 都设成 Center。
                var border = new Border
                {
                    Width = contentWidth,
                    Height = contentHeight,
                    Background = new ImageBrush
                    {
                        ImageSource = previewBitmap,
                        Stretch = Stretch.UniformToFill,
                        AlignmentX = AlignmentX.Center,
                        AlignmentY = AlignmentY.Center
                    }
                };
                previewHost = border;
                ThumbnailFactory.LoadBitmapWhenLoaded(previewBitmap, border, imagePath, previewDecodeWidth);
            }

            var content = new Grid
            {
                Width = contentWidth,
                Height = contentHeight,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(0, 0, contentWidth, contentHeight)
                }
            };
            content.Children.Add(previewHost);
            content.Children.Add(CreateBackgroundCardTitleBand(
                group,
                titleFontSize,
                CharacterLayerAssetService.GetDisplayFileName(imagePath, layerKind)));

            var warningMessage = GetCharacterLayerPortraitPreviewWarningMessage(imagePath, layerKind);
            var cardContent = warningMessage is null
                ? (UIElement)content
                : CreateWarningBadgeOverlay(content, warningMessage, topRight: true);
            var card = CardShell.CreateBackgroundCard(cardWidth, cardHeight, group, cardContent);
            card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            card.VerticalContentAlignment = VerticalAlignment.Stretch;

            if (group.IsVariantGroup && !IsVariantsExpanded(PortraitLayerVariantCategoryKey))
            {
                // 组卡只做入口：右键只有「查看差分 / 展开所有差分」，
                // 不在组卡上暴露移动/删除/替换 —— 展开后再逐张操作。
                AttachVariantCardInteractions(
                    card,
                    group,
                    path => ShowCharacterLayerViewerPage(path, layerKind),
                    PortraitLayerVariantCategoryKey);
            }
            else
            {
                AttachCharacterLayerCardInteractions(card, imagePath, layerKind);
            }

            return card;
        }

        private int ResolveCharacterCardDecodeWidth(double cardWidth)
        {
            var scale = AssetBrowserHost?.XamlRoot?.RasterizationScale ?? 2.0;
            return Math.Clamp((int)Math.Ceiling(cardWidth * 2.4 * scale), 256, 1080);
        }


        private void AttachCharacterLayerCardInteractions(
            Button card,
            string imagePath,
            CharacterLayerKind layerKind)
        {
            card.Click += async (_, _) =>
            {
                if (await TryCompleteMoveAssetAsync(imagePath))
                {
                    return;
                }

                PlaySelectionSound();
                ShowCharacterLayerViewerPage(imagePath, layerKind);
            };
            card.PointerMoved += Card_PointerMoved;
            card.ContextRequested += Card_ContextRequested;
            card.RightTapped += Card_RightTapped;
            AttachCharacterLayerContextMenu(card, imagePath, layerKind);
            ToolTipService.SetToolTip(
                card,
                CharacterLayerAssetService.GetDisplayFileName(imagePath, layerKind));
        }

        private void AttachCharacterLayerContextMenu(
            FrameworkElement card,
            string imagePath,
            CharacterLayerKind layerKind)
        {
            void EnsureContextMenu()
            {
                if (IsMovingAsset || card.ContextFlyout is not null)
                {
                    return;
                }

                card.ContextFlyout = CreateCharacterLayerMenu(imagePath, layerKind, () => card);
            }

            card.PointerEntered += (_, _) => EnsureContextMenu();
            card.GotFocus += (_, _) => EnsureContextMenu();
            card.ContextRequested += (_, args) =>
            {
                if (!args.Handled)
                {
                    EnsureContextMenu();
                }
            };
        }

        private GridViewItem CreateCharacterImageLayerCard(string imagePath, CharacterLayerKind layerKind)
        {
            TappedEventHandler? tappedHandler = async (_, args) =>
            {
                PlaySelectionSound();
                if (await TryCompleteMoveAssetAsync(imagePath))
                {
                    args.Handled = true;
                    return;
                }

                ShowCharacterLayerViewerPage(imagePath, layerKind);
                args.Handled = true;
            };
            if (!IsCharacterLayerAssetEditable(layerKind))
            {
                tappedHandler = async (_, args) =>
                {
                    PlaySelectionSound();
                    SetSelectedCharacterLayer(layerKind, imagePath);
                    await UpdateCharacterLayerPreviewAsync();
                    args.Handled = true;
                };
            }

            var content = AssetCardContentFactory.CreateImageAssetCardContent(imagePath, 178, 152, tagWithPath: true);
            var warningMessage = GetCharacterLayerPortraitPreviewWarningMessage(imagePath, layerKind);
            var cardContent = warningMessage is null
                ? content
                : CreateWarningBadgeOverlay(content, warningMessage);

            var card = AssetCardFactory.CreateCard(
                190,
                190,
                cardContent,
                imagePath,
                tappedHandler,
                 null,
                marginRight: 16,
                marginBottom: 16);
            if (IsCharacterLayerAssetEditable(layerKind))
            {
                card.PointerMoved += Card_PointerMoved;
                card.ContextRequested += Card_ContextRequested;
                card.RightTapped += Card_RightTapped;
                AttachCharacterLayerContextMenu(card, imagePath, layerKind);
            }

            return card;
        }

        private MenuFlyout CreateCharacterLayerMenu(
            string imagePath,
            CharacterLayerKind layerKind,
            Func<FrameworkElement?> getSourceCard)
        {
            var menuItems = new List<MenuFlyoutItem>
            {
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) =>
                    await RenameCharacterLayerWithDialogAsync(layerKind, imagePath)),
                GridViewItemFactory.CreateMenuItem("设置预览", async (_, _) =>
                    await SetCharacterPortraitPreviewAsync(layerKind, imagePath))
            };

            menuItems.Add(GridViewItemFactory.CreateMenuItem("移动素材", (_, _) =>
                BeginMoveAsset(imagePath, getSourceCard())));
            menuItems.Add(GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) =>
                await ReplaceCharacterLayerAsync(layerKind, imagePath)));

            // 范围适配只在表情/装饰上有意义（服装没有"适用哪些服装"这回事）。
            // 放右键里是为了不必先进查看器再点右栏 —— 用户 2026-12-03 要求。
            //
            // ⚠️ 标签就写「范围适配」四个字，不带当前配了几套 ——
            // 之前试过 `范围适配（1 套服装）`，菜单按最宽那一项撑开，整列全变宽了。
            // 想知道现状点开看即可，菜单不该为了一个按钮变形。
            if (layerKind is CharacterLayerKind.Face or CharacterLayerKind.Adorn)
            {
                menuItems.Add(GridViewItemFactory.CreateMenuItem(
                    "范围适配",
                    async (_, _) => await ShowCharacterRangeMappingDialogAsync(layerKind, imagePath)));
            }

            if (HasCharacterLayerOriginal(layerKind, imagePath))
            {
                menuItems.Add(GridViewItemFactory.CreateMenuItem("还原初始文件", async (_, _) =>
                    await RestoreCharacterLayerAsync(layerKind, imagePath)));
            }
            menuItems.Add(GridViewItemFactory.CreateMenuItem("查找引用", async (_, _) =>
            {
                ShowCharacterLayerViewerPage(imagePath, layerKind);
                await RefreshCharacterLayerReferencesAsync();
            }));
            menuItems.Add(GridViewItemFactory.CreateMenuItem("删除", async (_, _) =>
                await DeleteCharacterLayerAsync(layerKind, imagePath)));
            return GridViewItemFactory.CreateMenu(menuItems.ToArray());
        }

        private async Task LoadCharacterVfxLayerAsync(
            string folderPath,
            CancellationToken cancellationToken,
            bool forcePopulateCards = false,
            IReadOnlyList<string>? knownPaths = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folderPath);
            CharacterVfxGridView.Items.Clear();

            IReadOnlyList<string> vfxPaths = knownPaths ?? CharacterLayerAssetService.GetLayerPaths(folderPath, CharacterLayerKind.Vfx);
            cancellationToken.ThrowIfCancellationRequested();

            if (forcePopulateCards || CharacterVfxExpander.IsExpanded)
            {
                await AddGridViewItemsInBatchesAsync(
                    CharacterVfxGridView,
                    vfxPaths,
                    CreateCharacterVfxIndexCard,
                    cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            UpdateCharacterLayerExpanderHeader(CharacterLayerKind.Vfx, vfxPaths.Count);
        }

        private void LoadCharacterVfxLayer(string folderPath)
        {
            RunCharacterDetailLoad(LoadCharacterVfxLayerAsync(folderPath, GetCharacterDetailLoadToken()));
        }

        private GridViewItem CreateCharacterVfxIndexCard(string vfxPath)
        {
            return AssetCardFactory.CreateCard(
                220,
                92,
                AssetCardContentFactory.CreateIconAssetCardContent(
                    Symbol.Filter,
                    CharacterLayerAssetService.GetDisplayFileName(vfxPath, CharacterLayerKind.Vfx)),
                vfxPath,
                async (_, _) =>
                {
                    _selectedCharacterVfxPath = vfxPath;
                    UpdateCharacterLayerButtonValue(CharacterLayerKind.Vfx);
                    await UpdateCharacterLayerPreviewAsync();
                });
        }

    }
}
