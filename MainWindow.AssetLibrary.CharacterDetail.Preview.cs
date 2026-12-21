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
        private void SetSelectedCharacterLayer(CharacterLayerKind layerKind, string imagePath)
        {
            SetSelectedCharacterLayerField(layerKind, imagePath);
            UpdateCharacterLayerButtonValue(layerKind);
            if (layerKind == CharacterLayerKind.Cloth && _currentCharacter is not null)
            {
                _selectedCharacterFacePath = ResolveSelectedCharacterLayerPath(_selectedCharacterFacePath, GetCharacterDetailLayerPaths(CharacterLayerKind.Face));
                _selectedCharacterAdornPath = ResolveSelectedCharacterLayerPath(_selectedCharacterAdornPath, GetCharacterDetailLayerPaths(CharacterLayerKind.Adorn));
                _selectedCharacterVfxPath = ResolveSelectedCharacterLayerPath(_selectedCharacterVfxPath, GetCharacterDetailLayerPaths(CharacterLayerKind.Vfx));
                UpdateCharacterLayerButtonValue(CharacterLayerKind.Face);
                UpdateCharacterLayerButtonValue(CharacterLayerKind.Adorn);
                UpdateCharacterLayerButtonValue(CharacterLayerKind.Vfx);
            }
        }

        private void SetSelectedCharacterLayerField(CharacterLayerKind layerKind, string? layerPath)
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
                case CharacterLayerKind.Vfx:
                    _selectedCharacterVfxPath = layerPath;
                    break;
            }
        }

        private async Task UpdateCharacterLayerPreviewAsync()
        {
            var characterPath = _currentCharacter?.Path;
            var request = ++_characterPreviewRequest;
            bool IsCurrent() =>
                request == _characterPreviewRequest &&
                string.Equals(_currentCharacter?.Path, characterPath, StringComparison.OrdinalIgnoreCase);

            var clothTask = SetCharacterPreviewImageAsync(
                CharacterPreviewClothImage,
                _selectedCharacterClothPath,
                CharacterLayerKind.Cloth,
                IsCurrent);
            var faceTask = SetCharacterPreviewImageAsync(
                CharacterPreviewFaceImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterFacePath) ? _selectedCharacterFacePath : null,
                CharacterLayerKind.Face,
                IsCurrent);
            var adornTask = SetCharacterPreviewImageAsync(
                CharacterPreviewAdornImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterAdornPath) ? _selectedCharacterAdornPath : null,
                CharacterLayerKind.Adorn,
                IsCurrent);
            var vfxTask = SetCharacterPreviewImageAsync(
                CharacterPreviewVfxImage,
                IsCharacterLayerCompatibleWithSelectedCloth(_selectedCharacterVfxPath) ? _selectedCharacterVfxPath : null,
                CharacterLayerKind.Vfx,
                IsCurrent);
            var results = await Task.WhenAll(clothTask, faceTask, adornTask, vfxTask);
            if (!IsCurrent())
            {
                return;
            }

            var hasAnyLayer = results.Any(result => result);

            CharacterPreviewEmptyText.Visibility = hasAnyLayer ? Visibility.Collapsed : Visibility.Visible;
        }

        private void CharacterPreviewSurface_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("服装", async (_, _) => await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Cloth)),
                GridViewItemFactory.CreateMenuItem("表情", async (_, _) => await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Face)),
                GridViewItemFactory.CreateMenuItem("装饰", async (_, _) => await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Adorn)))
                .ShowAt(CharacterPreviewSurface);
            e.Handled = true;
        }

        // ---------- 预览区：滚轮缩放 / 左键拖动 / 双击复原 ----------

        private bool _previewDragging;
        private Windows.Foundation.Point _previewDragOrigin;
        private double _previewTranslateOriginX;
        private double _previewTranslateOriginY;
        private CharacterPreviewRange _characterPreviewRange = CharacterPreviewRange.Full;

        private enum CharacterPreviewRange
        {
            Full,
            Body,
            Upper,
            Head
        }

        private const double PreviewMinScale = 0.3;
        private const double PreviewMaxScale = 16.0;

        private void EnsureCharacterPreviewRangeMenu()
        {
            if (CharacterPreviewRangeRow.Flyout is not null)
            {
                return;
            }

            var menu = new MenuFlyout();
            var choices = new[]
            {
                (CharacterPreviewRange.Full, "默认"),
                (CharacterPreviewRange.Body, "全身框"),
                (CharacterPreviewRange.Upper, "上半身框"),
                (CharacterPreviewRange.Head, "头部框")
            };
            foreach (var (range, label) in choices)
            {
                var item = new MenuFlyoutItem
                {
                    Text = label,
                    Tag = range
                };
                item.Click += CharacterPreviewRangeMenuItem_Click;
                menu.Items.Add(item);
            }

            CharacterPreviewRangeRow.Flyout = menu;
            CharacterPreviewRangeRow.Value = "默认";
        }

        private void CharacterPreviewRangeMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem { Tag: CharacterPreviewRange range })
            {
                SetCharacterPreviewRange(range);
            }
        }

        private void SetCharacterPreviewRange(CharacterPreviewRange range)
        {
            _characterPreviewRange = range;
            CharacterPreviewRangeRow.Value = range switch
            {
                CharacterPreviewRange.Body => "全身框",
                CharacterPreviewRange.Upper => "上半身框",
                CharacterPreviewRange.Head => "头部框",
                _ => "默认"
            };
            ApplyCharacterPreviewRange();
            AppendLog(LogKind.User, $"角色预览范围：{CharacterPreviewRangeRow.Value}");
        }

        private void CharacterPreviewSurface_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyCharacterPreviewRange();
        }

        private void ApplyCharacterPreviewRange()
        {
            var surfaceWidth = CharacterPreviewSurface.ActualWidth;
            var surfaceHeight = CharacterPreviewSurface.ActualHeight;
            if (surfaceWidth < 1 || surfaceHeight < 1)
            {
                return;
            }

            if (_characterPreviewRange == CharacterPreviewRange.Full)
            {
                CharacterPreviewScale.ScaleX = 1;
                CharacterPreviewScale.ScaleY = 1;
                CharacterPreviewTranslate.X = 0;
                CharacterPreviewTranslate.Y = 0;
                return;
            }

            var profile = _currentCharacter is null
                ? null
                : _characterWorkspaceService.GetPortraitCanvasProfile(_currentCharacter);
            var preset = PortraitCanvasGuidePresets.Find(profile?.ReferencePreset);
            var bodyHeight = preset.FootBottom - preset.HeadTop;
            var headHeight = bodyHeight / preset.HeadCount;
            var headWidth = headHeight * 0.78;
            var torsoBottom = preset.HeadTop + bodyHeight * 0.46;
            var torsoHalf = bodyHeight * 0.16;

            var (left, top, width, height) = _characterPreviewRange switch
            {
                CharacterPreviewRange.Head => (
                    PortraitCanvasSpec.CenterX - headWidth / 2,
                    preset.HeadTop,
                    headWidth,
                    headHeight),
                CharacterPreviewRange.Upper => (
                    PortraitCanvasSpec.CenterX - torsoHalf,
                    preset.HeadTop,
                    torsoHalf * 2,
                    torsoBottom - preset.HeadTop),
                _ => (
                    PortraitCanvasSpec.CenterX - torsoHalf,
                    preset.HeadTop,
                    torsoHalf * 2,
                    preset.FootBottom - preset.HeadTop)
            };

            var targetScale = Math.Min(surfaceWidth / width, surfaceHeight / height) * 0.9;
            var baseScale = Math.Min(
                surfaceWidth / PortraitCanvasSpec.Width,
                surfaceHeight / PortraitCanvasSpec.Height);
            var relativeScale = Math.Clamp(targetScale / baseScale, PreviewMinScale, PreviewMaxScale);
            CharacterPreviewScale.ScaleX = relativeScale;
            CharacterPreviewScale.ScaleY = relativeScale;
            CharacterPreviewTranslate.X = -(left + width / 2 - PortraitCanvasSpec.CenterX) * targetScale;
            CharacterPreviewTranslate.Y = -(top + height / 2 - PortraitCanvasSpec.Height / 2d) * targetScale;
        }

        private void CharacterPreviewSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(CharacterPreviewSurface);
            if (!point.Properties.IsLeftButtonPressed)
            {
                return;
            }

            // 按住即拖动：这个区域不再有"点一下打开大图"的语义（左栏本身就是大图）。
            _previewDragging = true;
            _previewDragOrigin = point.Position;
            _previewTranslateOriginX = CharacterPreviewTranslate.X;
            _previewTranslateOriginY = CharacterPreviewTranslate.Y;

            CharacterPreviewSurface.CapturePointer(e.Pointer);
            CharacterPreviewSurface.Focus(FocusState.Programmatic);
            e.Handled = true;
        }

        private void CharacterPreviewSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_previewDragging)
            {
                return;
            }

            var position = e.GetCurrentPoint(CharacterPreviewSurface).Position;
            CharacterPreviewTranslate.X = _previewTranslateOriginX + (position.X - _previewDragOrigin.X);
            CharacterPreviewTranslate.Y = _previewTranslateOriginY + (position.Y - _previewDragOrigin.Y);
            e.Handled = true;
        }

        private void CharacterPreviewSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_previewDragging)
            {
                return;
            }

            _previewDragging = false;
            CharacterPreviewSurface.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }

        private void CharacterPreviewSurface_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            // 拖到窗口外松手时收不到 Released，靠这个兜底，否则会一直"粘"在鼠标上。
            _previewDragging = false;
        }

        private void CharacterPreviewSurface_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(CharacterPreviewSurface);
            var delta = point.Properties.MouseWheelDelta;
            if (delta == 0)
            {
                return;
            }

            // 每格 10%：一次滚动一格滚轮，手感比"每格 1.2 倍"细腻。
            var factor = delta > 0 ? 1.1 : 1 / 1.1;
            ZoomCharacterPreviewAt(point.Position, factor);
            e.Handled = true;
        }

        /// <summary>
        /// 角色详情左栏预览的鼠标锚点缩放。内容 Grid 的变换原点是 0.5,0.5，
        /// 和背景图查看器用同一套位移反推公式。
        /// </summary>
        private void ZoomCharacterPreviewAt(Windows.Foundation.Point anchor, double factor)
        {
            var previousScale = CharacterPreviewScale.ScaleX;
            var nextScale = Math.Clamp(previousScale * factor, PreviewMinScale, PreviewMaxScale);
            if (Math.Abs(nextScale - previousScale) < 0.0001)
            {
                return;
            }

            var ratio = nextScale / previousScale;
            var centerX = CharacterPreviewSurface.ActualWidth / 2;
            var centerY = CharacterPreviewSurface.ActualHeight / 2;
            var translateX = CharacterPreviewTranslate.X;
            var translateY = CharacterPreviewTranslate.Y;
            var nextTranslateX = anchor.X - centerX - (anchor.X - centerX - translateX) * ratio;
            var nextTranslateY = anchor.Y - centerY - (anchor.Y - centerY - translateY) * ratio;

            CharacterPreviewScale.ScaleX = nextScale;
            CharacterPreviewScale.ScaleY = nextScale;
            CharacterPreviewTranslate.X = nextTranslateX;
            CharacterPreviewTranslate.Y = nextTranslateY;
        }

        private void CharacterPreviewSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            ApplyCharacterPreviewRange();
            e.Handled = true;
        }

        private async void CharacterPreviewSurface_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Q:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Adorn, -1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.E:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Adorn, 1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.A:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Face, -1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.D:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Face, 1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.Z:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Cloth, -1);
                    e.Handled = true;
                    break;
                case Windows.System.VirtualKey.C:
                    await CycleCharacterDetailLayerAsync(CharacterLayerKind.Cloth, 1);
                    e.Handled = true;
                    break;
            }
        }

        private async void CharacterPreviewChooseCloth_Click(object sender, RoutedEventArgs e)
        {
            await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Cloth);
        }

        private async void CharacterPreviewChooseFace_Click(object sender, RoutedEventArgs e)
        {
            await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Face);
        }

        private async void CharacterPreviewChooseAdorn_Click(object sender, RoutedEventArgs e)
        {
            await ChooseCharacterDetailLayerAsync(CharacterLayerKind.Adorn);
        }

        private async Task ChooseCharacterDetailLayerAsync(CharacterLayerKind layerKind)
        {
            var paths = GetCharacterDetailLayerPaths(layerKind);
            if (paths.Count == 0)
            {
                AppendLog(LogKind.Warning, $"当前角色没有可选择的{GetCharacterLayerDisplayName(layerKind)}。");
                return;
            }

            var selected = await _storyDialogService.SelectPreviewChoiceAsync(
                $"选择{GetCharacterLayerDisplayName(layerKind)}",
                paths.Select((path, index) => new StoryObjectChoice(
                    index.ToString(),
                    $"{index}: {Path.GetFileNameWithoutExtension(path)}",
                    path,
                    BuildCharacterDetailLayerPreviewPaths(layerKind, path))).ToList());
            if (selected is not string selectedPath || !File.Exists(selectedPath))
            {
                return;
            }

            SetSelectedCharacterLayer(layerKind, selectedPath);
            await UpdateCharacterLayerPreviewAsync();
            var selectedIndex = paths.FindIndex(path => PathsEqual(path, selectedPath));
            ShowCharacterDetailLayerChangedStatus(layerKind, selectedIndex, selectedPath);
            CharacterPreviewSurface.Focus(FocusState.Programmatic);
        }

        private async Task CycleCharacterDetailLayerAsync(CharacterLayerKind layerKind, int direction)
        {
            var paths = GetCharacterDetailLayerPaths(layerKind);
            if (paths.Count == 0)
            {
                return;
            }

            var currentPath = GetSelectedCharacterLayerPath(layerKind);
            var currentIndex = string.IsNullOrWhiteSpace(currentPath)
                ? -1
                : paths.FindIndex(path => PathsEqual(path, currentPath));
            var nextIndex = currentIndex < 0
                ? 0
                : (currentIndex + direction + paths.Count) % paths.Count;

            SetSelectedCharacterLayer(layerKind, paths[nextIndex]);
            await UpdateCharacterLayerPreviewAsync();
            ShowCharacterDetailLayerChangedStatus(layerKind, nextIndex, paths[nextIndex]);
        }

        private IReadOnlyList<string> BuildCharacterDetailLayerPreviewPaths(CharacterLayerKind layerKind, string candidatePath)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => BuildStoryChoicePreviewPaths(
                    candidatePath,
                    _currentCharacter is not null && _characterLayerAssetService.IsCompatibleWithCloth(_currentCharacter, candidatePath, _selectedCharacterFacePath) ? _selectedCharacterFacePath : null,
                    _currentCharacter is not null && _characterLayerAssetService.IsCompatibleWithCloth(_currentCharacter, candidatePath, _selectedCharacterAdornPath) ? _selectedCharacterAdornPath : null),
                CharacterLayerKind.Face => BuildStoryChoicePreviewPaths(_selectedCharacterClothPath, candidatePath, _selectedCharacterAdornPath),
                CharacterLayerKind.Adorn => BuildStoryChoicePreviewPaths(_selectedCharacterClothPath, _selectedCharacterFacePath, candidatePath),
                CharacterLayerKind.Vfx => BuildStoryChoicePreviewPaths(_selectedCharacterClothPath, _selectedCharacterFacePath, _selectedCharacterAdornPath, candidatePath),
                _ => BuildStoryChoicePreviewPaths(candidatePath)
            };
        }

        private void ShowCharacterDetailLayerChangedStatus(CharacterLayerKind layerKind, int index, string path)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                $"已更换{GetCharacterLayerDisplayName(layerKind)}",
                $"{Path.GetFileNameWithoutExtension(path)}（索引 {Math.Max(0, index)}）",
                logMessage: $"更换{GetCharacterLayerDisplayName(layerKind)}：{Path.GetFileNameWithoutExtension(path)}（索引 {Math.Max(0, index)}）");
        }

        private void CycleCharacterDetailCharacter(int direction)
        {
            if (_currentAssetLibrary is null || _currentCharacter is null)
            {
                return;
            }

            var characters = GetCharactersForAssetLibrary(_currentAssetLibrary)
                .OrderBy(character => character.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (characters.Count == 0)
            {
                return;
            }

            var currentIndex = characters.FindIndex(character => PathsEqual(character.Path, _currentCharacter.Path));
            var nextIndex = currentIndex < 0
                ? 0
                : (currentIndex + direction + characters.Count) % characters.Count;
            ShowCharacterDetailPage(characters[nextIndex], replaceCurrentLayer: true);
        }

        private void ClearCharacterDetailPreview()
        {
            foreach (var kind in new[]
            {
                CharacterLayerKind.Cloth,
                CharacterLayerKind.Face,
                CharacterLayerKind.Adorn,
                CharacterLayerKind.Vfx
            })
            {
                SetSelectedCharacterLayerField(kind, null);
            }

            UpdateCharacterLayerButtonValues();
            _ = UpdateCharacterLayerPreviewAsync();
        }

        private List<string> GetCharacterDetailLayerPaths(CharacterLayerKind layerKind)
        {
            if (_currentCharacter is null)
            {
                return [];
            }

            var paths = CharacterLayerAssetService.GetLayerPaths(_currentCharacter, layerKind);
            if (layerKind is CharacterLayerKind.Face or CharacterLayerKind.Adorn or CharacterLayerKind.Vfx)
            {
                paths = paths
                    .Where(path => _characterLayerAssetService.IsCompatibleWithCloth(_currentCharacter, _selectedCharacterClothPath, path))
                    .ToList();
            }

            return paths;
        }

        private string? GetSelectedCharacterLayerPath(CharacterLayerKind layerKind)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => _selectedCharacterClothPath,
                CharacterLayerKind.Face => _selectedCharacterFacePath,
                CharacterLayerKind.Adorn => _selectedCharacterAdornPath,
                CharacterLayerKind.Vfx => _selectedCharacterVfxPath,
                _ => null
            };
        }

        private static string GetCharacterLayerDisplayName(CharacterLayerKind layerKind)
        {
            return layerKind switch
            {
                CharacterLayerKind.Cloth => "服装",
                CharacterLayerKind.Face => "表情",
                CharacterLayerKind.Adorn => "装饰",
                CharacterLayerKind.Vfx => "滤镜",
                _ => "图层"
            };
        }

        private bool IsCharacterLayerCompatibleWithSelectedCloth(string? layerPath)
        {
            return _currentCharacter is null
                ? false
                : _characterLayerAssetService.IsCompatibleWithCloth(_currentCharacter, _selectedCharacterClothPath, layerPath);
        }

        private readonly string?[] _characterPreviewLoadedPaths = new string?[4];
        private readonly long[] _characterPreviewLoadedLengths = new long[4];
        private readonly DateTime[] _characterPreviewLoadedWriteTimesUtc = new DateTime[4];

        private async Task<bool> SetCharacterPreviewImageAsync(
            Image image,
            string? imagePath,
            CharacterLayerKind layerKind,
            Func<bool>? shouldApply = null)
        {
            if (shouldApply is not null && !shouldApply())
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(imagePath) ||
                !File.Exists(imagePath) ||
                !ImageSetService.Extensions.Contains(Path.GetExtension(imagePath), StringComparer.OrdinalIgnoreCase))
            {
                image.Source = null;
                image.Visibility = Visibility.Collapsed;
                _characterPreviewLoadedPaths[(int)layerKind] = null;
                _characterPreviewLoadedLengths[(int)layerKind] = 0;
                _characterPreviewLoadedWriteTimesUtc[(int)layerKind] = DateTime.MinValue;
                return false;
            }

            var fileInfo = new FileInfo(imagePath);
            var length = fileInfo.Exists ? fileInfo.Length : 0;
            var writeTimeUtc = fileInfo.Exists ? fileInfo.LastWriteTimeUtc : DateTime.MinValue;
            var index = (int)layerKind;
            if (image.Source is not null &&
                string.Equals(_characterPreviewLoadedPaths[index], imagePath, StringComparison.OrdinalIgnoreCase) &&
                _characterPreviewLoadedLengths[index] == length &&
                _characterPreviewLoadedWriteTimesUtc[index] == writeTimeUtc)
            {
                image.Visibility = Visibility.Visible;
                return true;
            }

            image.Visibility = Visibility.Visible;
            await ThumbnailFactory.LoadThumbnailFromFileAsync(image, imagePath, shouldApply: shouldApply);
            if (shouldApply is not null && !shouldApply())
            {
                return false;
            }

            _characterPreviewLoadedPaths[index] = imagePath;
            _characterPreviewLoadedLengths[index] = length;
            _characterPreviewLoadedWriteTimesUtc[index] = writeTimeUtc;
            return true;
        }

    }
}
