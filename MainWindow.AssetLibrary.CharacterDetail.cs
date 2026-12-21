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
        private void ShowCharacterDetailPage(CharacterInfo character, bool replaceCurrentLayer = false)
        {
            _currentCharacter = character;
            EnsureCharacterPreviewRangeMenu();
            var cancellationToken = ResetCharacterDetailLoadCancellation();
            RefreshCharacterSettingButtons(character.Name, character.Code, character.ColorHex);
            // 别名（同一人物两个名字）：名字/代号/代表色可改，其余只读。
            ApplyCharacterLinkedState(character);
            RunCharacterDetailLoad(LoadCharacterDetailLayersAsync(character, cancellationToken));

            // 不再切页面：详情作为子面板盖在卡片区上，外层（元数据条 / 路径栏 / 状态栏）不动。
            // 这样从分类 → 立绘 → 角色 一路点下去是连续的，不会像换了个软件。
            AssetBrowserHost?.SetCardsVisible(false);
            // 路径栏指向真实角色目录（不是“名字（代号）”的展示串），
            // 否则「在资源管理器打开」会指向一个不存在的路径。
            SetAssetLibraryPath(character.Path);
            // 压栈（回放上一层时不压）。
            PushAssetLayerEntry(new AssetLibraryLayerEntry(
                AssetLibraryLayerKind.CharacterDetail,
                Character: character),
                replaceSameKind: replaceCurrentLayer);

            CharacterDetailPage.Visibility = Visibility.Visible;
            PortraitNormalizePage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            _viewingCharacterLayer = null;
            _viewingBackgroundImagePath = null;
            _isViewingCharacterComposite = false;
            UpdateAssetLibraryImportAvailability();
            if (!_suppressAssetLayerPush)
            {
                PlayCharacterDetailEntrance();
            }
            AppendLog(LogKind.User, $"打开角色详情：{character.Name}");
        }

        private async Task LoadCharacterDetailLayersAsync(CharacterInfo character, CancellationToken cancellationToken)
        {
            var watch = Stopwatch.StartNew();
            cancellationToken.ThrowIfCancellationRequested();
            // ⚠️ 别名不建自己的图层子目录：它的素材全在被绑定角色那边，
            // 在这儿建 DN_Cloth 之类的空目录会让它看着像独立角色，
            // 也容易让后续按目录判断的逻辑走岔。
            if (!character.IsLinked)
            {
                _characterWorkspaceService.EnsureCharacterSubfolders(character.Path);
            }

            var clothFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Cloth);
            var faceFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Face);
            var adornFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Adorn);
            var vfxFolderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, CharacterLayerKind.Vfx);

            var beforeClothPaths = CharacterLayerAssetService.GetLayerPaths(clothFolderPath, CharacterLayerKind.Cloth);
            var beforeFacePaths = CharacterLayerAssetService.GetLayerPaths(faceFolderPath, CharacterLayerKind.Face);
            var beforeAdornPaths = CharacterLayerAssetService.GetLayerPaths(adornFolderPath, CharacterLayerKind.Adorn);
            var beforeVfxPaths = CharacterLayerAssetService.GetLayerPaths(vfxFolderPath, CharacterLayerKind.Vfx);
            _characterLayerAssetService.EnsureAssetMap(character);
            _characterLayerAssetService.NormalizeFiles(clothFolderPath, CharacterLayerKind.Cloth, CharacterLayerAssetService.GetDefaultScope(0), character.Code);
            var clothPaths = CharacterLayerAssetService.GetLayerPaths(clothFolderPath, CharacterLayerKind.Cloth);
            var costumeCount = clothPaths.Count;
            var defaultCostumeScope = CharacterLayerAssetService.GetDefaultScope(costumeCount);
            _characterLayerAssetService.NormalizeFiles(faceFolderPath, CharacterLayerKind.Face, defaultCostumeScope);
            _characterLayerAssetService.NormalizeFiles(adornFolderPath, CharacterLayerKind.Adorn, defaultCostumeScope);
            _characterLayerAssetService.NormalizeFiles(vfxFolderPath, CharacterLayerKind.Vfx, "ALL");

            var facePaths = CharacterLayerAssetService.GetLayerPaths(faceFolderPath, CharacterLayerKind.Face);
            var adornPaths = CharacterLayerAssetService.GetLayerPaths(adornFolderPath, CharacterLayerKind.Adorn);
            var vfxPaths = CharacterLayerAssetService.GetLayerPaths(vfxFolderPath, CharacterLayerKind.Vfx);

            MigrateCharacterLayerOriginalsByPosition(CharacterLayerKind.Cloth, beforeClothPaths, clothPaths);
            MigrateCharacterLayerOriginalsByPosition(CharacterLayerKind.Face, beforeFacePaths, facePaths);
            MigrateCharacterLayerOriginalsByPosition(CharacterLayerKind.Adorn, beforeAdornPaths, adornPaths);
            MigrateAssetTagPaths(beforeClothPaths, clothPaths);
            MigrateAssetTagPaths(beforeFacePaths, facePaths);
            MigrateAssetTagPaths(beforeAdornPaths, adornPaths);
            MigrateAssetTagPaths(beforeVfxPaths, vfxPaths);
            RenameCharacterAssetsByPosition(character, CharacterLayerKind.Cloth, beforeClothPaths, clothPaths);
            RenameCharacterAssetsByPosition(character, CharacterLayerKind.Face, beforeFacePaths, facePaths);
            RenameCharacterAssetsByPosition(character, CharacterLayerKind.Adorn, beforeAdornPaths, adornPaths);
            _characterWorkspaceService.MigratePortraitCheckpoints(character, beforeClothPaths, clothPaths);
            _characterWorkspaceService.MigratePortraitCheckpoints(character, beforeFacePaths, facePaths);
            _characterWorkspaceService.MigratePortraitCheckpoints(character, beforeAdornPaths, adornPaths);
            cancellationToken.ThrowIfCancellationRequested();
            var prepareMilliseconds = watch.ElapsedMilliseconds;

            _selectedCharacterClothPath = ResolveSelectedCharacterLayerPath(_selectedCharacterClothPath, clothPaths);
            _selectedCharacterFacePath = ResolveSelectedCharacterLayerPath(_selectedCharacterFacePath, facePaths);
            _selectedCharacterAdornPath = ResolveSelectedCharacterLayerPath(_selectedCharacterAdornPath, adornPaths);
            _selectedCharacterVfxPath = ResolveSelectedCharacterLayerPath(_selectedCharacterVfxPath, vfxPaths);

            await LoadCharacterDetailLayerAsync(character, CharacterLayerKind.Cloth, cancellationToken, knownPaths: clothPaths);
            await LoadCharacterDetailLayerAsync(character, CharacterLayerKind.Face, cancellationToken, knownPaths: facePaths);
            await LoadCharacterDetailLayerAsync(character, CharacterLayerKind.Adorn, cancellationToken, knownPaths: adornPaths);
            await LoadCharacterDetailLayerAsync(character, CharacterLayerKind.Vfx, cancellationToken, knownPaths: vfxPaths);
            cancellationToken.ThrowIfCancellationRequested();
            var layersMilliseconds = watch.ElapsedMilliseconds - prepareMilliseconds;
            await UpdateCharacterLayerPreviewAsync();
            var previewMilliseconds = watch.ElapsedMilliseconds - prepareMilliseconds - layersMilliseconds;
            _ = UpdateCharacterPortraitComplianceAsync(character);
            AppendLog(
                LogKind.Info,
                $"[性能] 角色详情加载：{character.Name} {watch.ElapsedMilliseconds} ms（准备 {prepareMilliseconds} / 图层 {layersMilliseconds} / 预览 {previewMilliseconds}；服装 {clothPaths.Count} / 表情 {facePaths.Count} / 装饰 {adornPaths.Count} / 滤镜 {vfxPaths.Count}）");
        }

        private void RenameCharacterAssetsByPosition(
            CharacterInfo character,
            CharacterLayerKind layerKind,
            IReadOnlyList<string> beforePaths,
            IReadOnlyList<string> afterPaths)
        {
            var fileNameRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < Math.Min(beforePaths.Count, afterPaths.Count); index++)
            {
                var oldFileName = Path.GetFileName(beforePaths[index]);
                var newFileName = Path.GetFileName(afterPaths[index]);
                if (!string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
                {
                    fileNameRenames[oldFileName] = newFileName;
                }
            }

            _characterLayerAssetService.RenameAssets(character, layerKind, fileNameRenames);
            _characterLayerAssetService.SyncAssetOrder(character, layerKind);
        }

        private int _characterPortraitComplianceRequest;
        private int _characterPreviewRequest;

        /// <summary>
        /// 统计：当前角色的服装/表情/装饰是否都已输出为统一画布，
        /// 同时数出有多少张带初始文件 —— 有初版才让「合规状态」这一行可点。
        /// 合规判据与「规整图片」按钮一致：像素尺寸等于 5282×4500。
        ///
        /// 【可点条件】用户 2026-12-03 先要这一行可点、点了整角色还原原件，
        /// 随后补一句「如果没有可还原的话就不让点，补一下吧」。
        /// 所以：restorable == 0 时保持只读（压暗、点不动），
        /// 免得点下去只弹一句"没有初始文件可还原"。
        /// </summary>
        private async Task UpdateCharacterPortraitComplianceAsync(CharacterInfo character)
        {
            if (CharacterPortraitComplianceRow is null)
            {
                return;
            }

            // 旧角色的合规检查不能先改界面再退出，也不能顶掉当前角色的请求号。
            if (_currentCharacter is null || !PathsEqual(_currentCharacter.Path, character.Path))
            {
                return;
            }

            var request = ++_characterPortraitComplianceRequest;
            CharacterPortraitComplianceRow.Value = "检查中…";
            // 还没数清楚之前先别让人点：否则可能在统计途中点到上一次的结论。
            CharacterPortraitComplianceRow.IsReadOnly = true;

            var paths = new List<string>();
            var restorable = 0;
            foreach (var kind in new[] { CharacterLayerKind.Cloth, CharacterLayerKind.Face, CharacterLayerKind.Adorn })
            {
                foreach (var path in CharacterLayerAssetService.GetLayerPaths(character, kind))
                {
                    paths.Add(path);
                    if (HasCharacterLayerOriginal(kind, path))
                    {
                        restorable++;
                    }
                }
            }

            if (request != _characterPortraitComplianceRequest ||
                _currentCharacter is null ||
                !PathsEqual(_currentCharacter.Path, character.Path))
            {
                return;
            }

            var total = paths.Count;
            var compliant = 0;
            var unreadable = 0;
            foreach (var path in paths)
            {
                var size = await AssetImageNormalizationService.TryReadSizeAsync(path);
                if (request != _characterPortraitComplianceRequest ||
                    _currentCharacter is null ||
                    !PathsEqual(_currentCharacter.Path, character.Path))
                {
                    return;
                }

                if (size is null)
                {
                    unreadable++;
                }
                else if (size.Value.Width == PortraitCanvasSpec.Width &&
                         size.Value.Height == PortraitCanvasSpec.Height)
                {
                    compliant++;
                }
            }

            if (total == 0)
            {
                CharacterPortraitComplianceRow.Value = "没有图片";
                CharacterPortraitComplianceRow.IsReadOnly = true;
                ToolTipService.SetToolTip(
                    CharacterPortraitComplianceRow,
                    "当前角色还没有服装、表情或装饰图片。");
                return;
            }

            var needNormalize = total - compliant;
            CharacterPortraitComplianceRow.Value = needNormalize == 0
                ? "已全部合规"
                : $"{needNormalize} 张未合规";

            // 没有初版就没得还原：压暗且点不动，别让人点了才看到"没有可还原的"。
            CharacterPortraitComplianceRow.IsReadOnly = restorable == 0;

            var sizeNote = unreadable == 0
                ? $"共 {total} 张，已合规 {compliant} 张"
                : $"共 {total} 张，已合规 {compliant} 张，{unreadable} 张尺寸读取失败";
            var criteria = $"判据为 {PortraitCanvasSpec.Width}×{PortraitCanvasSpec.Height}。";
            ToolTipService.SetToolTip(
                CharacterPortraitComplianceRow,
                restorable == 0
                    ? $"{sizeNote}；{criteria}当前没有带初始文件的图层，没有可还原的内容。"
                    : $"{sizeNote}；{criteria}点这一行可把 {restorable} 张还原成规整前的初版。");
        }

        private void LoadCharacterDetailLayers(CharacterInfo character)
        {
            RunCharacterDetailLoad(LoadCharacterDetailLayersAsync(character, GetCharacterDetailLoadToken()));
        }

        private static string? ResolveSelectedCharacterLayerPath(string? selectedPath, IReadOnlyList<string> paths)
        {
            if (paths.Count == 0)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(selectedPath))
            {
                var exactMatch = paths.FirstOrDefault(path => PathsEqual(path, selectedPath));
                if (exactMatch is not null)
                {
                    return exactMatch;
                }

                var selectedName = Path.GetFileName(selectedPath);
                var nameMatch = paths.FirstOrDefault(path => string.Equals(Path.GetFileName(path), selectedName, StringComparison.OrdinalIgnoreCase));
                if (nameMatch is not null)
                {
                    return nameMatch;
                }
            }

            return paths[0];
        }

        private void ReloadCharacterDetailLayersPreservingScroll()
        {
            if (_currentCharacter is null)
            {
                return;
            }

            ReloadCharacterDetailLayersPreservingScroll(
                CharacterDetailScrollViewer.HorizontalOffset,
                CharacterDetailScrollViewer.VerticalOffset);
        }

        private void ReloadCharacterDetailLayersPreservingScroll(double horizontalOffset, double verticalOffset)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            RunCharacterDetailLoad(LoadCharacterDetailLayersAsync(_currentCharacter, GetCharacterDetailLoadToken()));
            _ = RestoreCharacterDetailScrollAsync(horizontalOffset, verticalOffset);
        }

        private async Task RestoreCharacterDetailScrollAsync(double horizontalOffset, double verticalOffset)
        {
            CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
            DispatcherQueue.TryEnqueue(() =>
            {
                CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
                DispatcherQueue.TryEnqueue(() =>
                {
                    CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
                });
            });
            await Task.Delay(60);
            CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
            await Task.Delay(160);
            CharacterDetailScrollViewer.ChangeView(horizontalOffset, verticalOffset, null, true);
        }

        private async Task LoadCharacterDetailLayerAsync(
            CharacterInfo character,
            CharacterLayerKind layerKind,
            CancellationToken cancellationToken,
            bool forcePopulateCards = false,
            IReadOnlyList<string>? knownPaths = null)
        {
            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
            if (layerKind == CharacterLayerKind.Vfx)
            {
                await LoadCharacterVfxLayerAsync(folderPath, cancellationToken, forcePopulateCards, knownPaths);
            }
            else
            {
                await LoadCharacterImageLayerAsync(
                    GetCharacterLayerGridView(layerKind),
                    folderPath,
                    layerKind,
                    cancellationToken,
                    forcePopulateCards,
                    knownPaths);
            }
        }

        private async Task LoadCharacterImageLayerAsync(
            GridView gridView,
            string folderPath,
            CharacterLayerKind layerKind,
            CancellationToken cancellationToken,
            bool forcePopulateCards = false,
            IReadOnlyList<string>? knownPaths = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folderPath);
            gridView.Items.Clear();

            IReadOnlyList<string> imagePaths = knownPaths ?? CharacterLayerAssetService.GetImagePaths(folderPath);
            cancellationToken.ThrowIfCancellationRequested();
            if (forcePopulateCards || IsCharacterLayerExpanderExpanded(layerKind))
            {
                await AddGridViewItemsInBatchesAsync(
                    gridView,
                    imagePaths,
                    imagePath => CreateCharacterImageLayerCard(imagePath, layerKind),
                    cancellationToken,
                    batchSize: 8);
            }

            cancellationToken.ThrowIfCancellationRequested();
            UpdateCharacterLayerExpanderHeader(layerKind, imagePaths.Count);
        }

        private void LoadCharacterImageLayer(GridView gridView, string folderPath, CharacterLayerKind layerKind)
        {
            RunCharacterDetailLoad(LoadCharacterImageLayerAsync(gridView, folderPath, layerKind, GetCharacterDetailLoadToken()));
        }

        private void UpdateCharacterLayerExpanderHeader(CharacterLayerKind layerKind, int count)
        {
            // 展开器已折叠（下一轮删），这里同步更新的是**按钮**上的文字。
            switch (layerKind)
            {
                case CharacterLayerKind.Cloth:
                    CharacterClothButton.Label = "服装 DN_Cloth";
                    break;
                case CharacterLayerKind.Face:
                    CharacterFaceButton.Label = "表情 FC_Face";
                    break;
                case CharacterLayerKind.Adorn:
                    CharacterAdornButton.Label = "装饰 AD_Adorn";
                    break;
                case CharacterLayerKind.Vfx:
                    CharacterVfxButton.Label = "VFX 滤镜";
                    break;
            }

            UpdateCharacterLayerButtonValue(layerKind);
        }

        /// <summary>
        /// 四个图层行都显示“当前选中的值”，不是目录数量 —— 用户看的是现在穿着哪套、哪个表情。
        /// </summary>
        private void UpdateCharacterLayerButtonValue(CharacterLayerKind layerKind)
        {
            var button = layerKind switch
            {
                CharacterLayerKind.Cloth => CharacterClothButton,
                CharacterLayerKind.Face => CharacterFaceButton,
                CharacterLayerKind.Adorn => CharacterAdornButton,
                CharacterLayerKind.Vfx => CharacterVfxButton,
                _ => null
            };
            if (button is null)
            {
                return;
            }

            var path = GetSelectedCharacterLayerPath(layerKind);
            if (string.IsNullOrWhiteSpace(path))
            {
                button.Value = "未选择";
                ToolTipService.SetToolTip(button, "当前没有选中的图层。");
                return;
            }

            var fileName = CharacterLayerAssetService.GetDisplayFileName(path, layerKind);
            button.Value = fileName;
            ToolTipService.SetToolTip(button, fileName);
        }

        private void UpdateCharacterLayerButtonValues()
        {
            UpdateCharacterLayerButtonValue(CharacterLayerKind.Cloth);
            UpdateCharacterLayerButtonValue(CharacterLayerKind.Face);
            UpdateCharacterLayerButtonValue(CharacterLayerKind.Adorn);
            UpdateCharacterLayerButtonValue(CharacterLayerKind.Vfx);
        }

        private GridView GetCharacterLayerGridView(CharacterLayerKind layerKind)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => CharacterClothGridView,
                CharacterLayerKind.Face => CharacterFaceGridView,
                CharacterLayerKind.Adorn => CharacterAdornGridView,
                CharacterLayerKind.Vfx => CharacterVfxGridView,
                _ => CharacterClothGridView
            };
        }

        private bool IsCharacterLayerExpanderExpanded(CharacterLayerKind layerKind)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => CharacterClothExpander.IsExpanded,
                CharacterLayerKind.Face => CharacterFaceExpander.IsExpanded,
                CharacterLayerKind.Adorn => CharacterAdornExpander.IsExpanded,
                CharacterLayerKind.Vfx => CharacterVfxExpander.IsExpanded,
                _ => false
            };
        }

        private void CharacterClothButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLayerBrowse(CharacterLayerKind.Cloth);

        private void CharacterFaceButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLayerBrowse(CharacterLayerKind.Face);

        private void CharacterAdornButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLayerBrowse(CharacterLayerKind.Adorn);

        private void CharacterVfxButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLayerBrowse(CharacterLayerKind.Vfx);

    }
}
