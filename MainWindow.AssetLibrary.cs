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
        private void ShowCreateAssetLibraryPageButton_Click(object sender, RoutedEventArgs e)
        {
            ShowCreateAssetLibraryPage();
            AppendLog(LogKind.User, "打开创建素材库页面。");
        }

        private void RefreshProjectsButton_Click(object sender, RoutedEventArgs e)
        {
            PlaySelectionSound();
            LoadProjects();
            AppendLog(LogKind.User, "手动刷新项目列表。");
        }

        private void RefreshAssetLibrariesButton_Click(object sender, RoutedEventArgs e)
        {
            PlaySelectionSound();
            LoadAssetLibraries();
            AppendLog(LogKind.User, "手动刷新素材库列表。");
        }

        private void CancelCreateAssetLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            PlayNegativeSound();
            ShowAssetLibraryPage();
        }

        private async void ChooseAssetLibraryThumbnailButton_Click(object sender, RoutedEventArgs e)
        {
            PlaySelectionSound();
            var selectedPath = await PickThumbnailPathAsync();
            if (selectedPath is null)
            {
                return;
            }

            _selectedAssetLibraryThumbnailPath = selectedPath;
            CreateAssetLibraryThumbnailImage.Source = new BitmapImage(new Uri(selectedPath));
            CreateAssetLibraryThumbnailImage.Visibility = Visibility.Visible;
            CreateAssetLibraryDefaultThumbnail.Visibility = Visibility.Collapsed;
            AppendLog(LogKind.User, $"已选择素材库缩略图：{selectedPath}");
        }

        private async System.Threading.Tasks.Task<string?> PickThumbnailPathAsync()
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".bmp");
            picker.FileTypeFilter.Add(".webp");

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            var selectedFile = await picker.PickSingleFileAsync();
            return selectedFile?.Path;
        }

        private async Task<string?> PickReplacementFileAsync(IEnumerable<string> extensions, PickerLocationId startLocation)
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = startLocation
            };
            foreach (var extension in extensions)
            {
                picker.FileTypeFilter.Add(extension);
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var selectedFile = await picker.PickSingleFileAsync();
            return selectedFile?.Path;
        }

        private async Task<IReadOnlyList<string>> PickImageFilesAsync()
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };
            foreach (var extension in ImageSetService.Extensions)
            {
                picker.FileTypeFilter.Add(extension);
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var selectedFiles = await picker.PickMultipleFilesAsync();
            return selectedFiles.Select(file => file.Path).ToList();
        }

        private void CreateAssetLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            PlayPositiveSound();
            var assetLibraryName = CreateAssetLibraryNameTextBox.Text.Trim();

            try
            {
                _projectWorkspaceService.CreateAssetLibrary(
                    _projectRootPath,
                    assetLibraryName,
                    _selectedAssetLibraryThumbnailPath);
            }
            catch (IOException ex)
            {
                ShowCreateAssetLibraryError(ex.Message);
                return;
            }

            ResetCreateAssetLibraryForm();
            ShowAssetLibraryPage();
            RequestDelayedRefresh();
            AppendLog(LogKind.User, $"创建素材库：{assetLibraryName}");
        }

        private void ShowCreateAssetLibraryError(string message)
        {
            CreateAssetLibraryInfoBar.Title = "无法创建素材库";
            CreateAssetLibraryInfoBar.Message = message;
            CreateAssetLibraryInfoBar.Severity = InfoBarSeverity.Error;
            CreateAssetLibraryInfoBar.IsOpen = true;
            AppendLog(LogKind.Error, $"无法创建素材库：{message}");
        }

        private void ResetCreateAssetLibraryForm()
        {
            _selectedAssetLibraryThumbnailPath = null;
            CreateAssetLibraryNameTextBox.Text = string.Empty;
            CreateAssetLibraryInfoBar.IsOpen = false;
            CreateAssetLibraryThumbnailImage.Source = null;
            CreateAssetLibraryThumbnailImage.Visibility = Visibility.Collapsed;
            CreateAssetLibraryDefaultThumbnail.Visibility = Visibility.Visible;
        }

        private Task ImportBackgroundImagesFromPickerAsync()
            => ImportImageSetFilesFromPickerAsync(ImportBackgroundImagesAsync, "背景图");

        private Task ImportPropImagesFromPickerAsync()
            => ImportImageSetFilesFromPickerAsync(ImportPropImagesAsync, "道具图片");

        /// <summary>图集分类共用的选文件导入入口与结果提示。</summary>
        private async Task ImportImageSetFilesFromPickerAsync(
            Func<IEnumerable<string>, Task<int>> importAsync,
            string displayName)
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            PlayPositiveSound();
            var sourcePaths = await PickImageFilesAsync();
            if (sourcePaths.Count == 0)
            {
                return;
            }

            try
            {
                var importedCount = await importAsync(sourcePaths);
                ShowFloatingTip(
                    importedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    importedCount > 0 ? $"{displayName}已导入" : $"没有导入{displayName}",
                    importedCount > 0 ? $"已导入 {importedCount} 个文件。" : "选择的文件没有可导入内容。",
                    logMessage: $"导入{displayName}：{importedCount} 个文件。");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}导入失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"导入{displayName}失败。");
            }
        }

        private Task<int> ImportPropImagesAsync(IEnumerable<string> sourcePaths)
            => ImportImageSetFilesAsync(ImageSetPrefix.Prop, sourcePaths);

        private Task<int> ImportBackgroundImagesAsync(IEnumerable<string> sourcePaths)
            => ImportImageSetFilesAsync(ImageSetPrefix.Background, sourcePaths);

        private async Task<int> ImportImageSetFilesAsync(
            string prefix,
            IEnumerable<string> sourcePaths)
        {
            if (_currentAssetLibrary is not { } library)
            {
                return 0;
            }

            var folderPath = prefix == ImageSetPrefix.Prop
                ? GetPropImageFolderPath(library)
                : GetBackgroundFolderPath(library);
            _isNormalizingBackgroundImages = true;
            var importedCount = 0;
            try
            {
                importedCount = await _imageSetService.ImportFilesAsync(
                    folderPath,
                    sourcePaths,
                    ImportBackgroundImageAsPngAsync,
                    prefix);
            }
            finally
            {
                _isNormalizingBackgroundImages = false;
            }

            if (importedCount == 0)
            {
                return 0;
            }

            TouchAssetLibraryLastEditedAt(library);
            if (_currentAssetLibrary is { } current &&
                PathsEqual(current.Path, library.Path))
            {
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            }

            RequestDelayedRefresh();
            return importedCount;
        }

        private Task<int> ImportCharacterClothesAsync(IEnumerable<string> sourcePaths)
        {
            return ImportCharacterLayerAsync(
                sourcePaths,
                CharacterLayerKind.Cloth,
                string.Empty,
                () => _isNormalizingCharacterClothes = true,
                () => _isNormalizingCharacterClothes = false,
                character => character.Code);
        }

        /// <summary>图层浏览层的导入入口（路径栏 / 加号卡 / 拖入共用）。</summary>
        private async Task PickAndImportCharacterLayerAsync(CharacterLayerKind layerKind)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            PlayPositiveSound();
            var sourcePaths = await PickImageFilesAsync();
            if (sourcePaths.Count == 0)
            {
                return;
            }

            await ImportCharacterLayerFilesAsync(layerKind, sourcePaths);
        }

        /// <summary>把文件导入指定图层；调用方只负责选路径，这套分发和提示只写一份。</summary>
        private async Task<int> ImportCharacterLayerFilesAsync(
            CharacterLayerKind layerKind,
            IEnumerable<string> sourcePaths)
        {
            var displayName = GetCharacterLayerDisplayName(layerKind);
            try
            {
                var importedCount = layerKind switch
                {
                    CharacterLayerKind.Cloth => await ImportCharacterClothesAsync(sourcePaths),
                    CharacterLayerKind.Face => await ImportCharacterFacesAsync(sourcePaths),
                    CharacterLayerKind.Adorn => await ImportCharacterAdornsAsync(sourcePaths),
                    _ => 0
                };
                ShowFloatingTip(
                    importedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    importedCount > 0 ? $"{displayName}已导入" : $"没有导入{displayName}",
                    importedCount > 0 ? $"已导入 {importedCount} 个文件。" : "选择的文件没有可导入内容。",
                    logMessage: $"导入{displayName}：{importedCount} 个文件。");
                return importedCount;
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{displayName}导入失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    $"导入{displayName}失败。");
                return 0;
            }
        }

        private Task<int> ImportCharacterFacesAsync(IEnumerable<string> sourcePaths)
        {
            return ImportCharacterLayerAsync(
                sourcePaths,
                CharacterLayerKind.Face,
                string.Empty,
                () => _isNormalizingCharacterFaces = true,
                () => _isNormalizingCharacterFaces = false);
        }

        private Task<int> ImportCharacterAdornsAsync(IEnumerable<string> sourcePaths)
        {
            return ImportCharacterLayerAsync(
                sourcePaths,
                CharacterLayerKind.Adorn,
                string.Empty,
                () => _isNormalizingCharacterAdorns = true,
                () => _isNormalizingCharacterAdorns = false);
        }

        private async Task<int> ImportCharacterLayerAsync(
            IEnumerable<string> sourcePaths,
            CharacterLayerKind layerKind,
            string defaultScope,
            Action beginNormalize,
            Action endNormalize,
            Func<CharacterInfo, string?>? characterCodeSelector = null)
        {
            if (_currentCharacter is null)
            {
                return 0;
            }

            var character = _currentCharacter;
            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
            var characterCode = characterCodeSelector?.Invoke(character);
            var importedCount = 0;
            _characterLayerAssetService.EnsureAssetMap(character);
            var beforePaths = CharacterLayerAssetService.GetLayerPaths(folderPath, layerKind);
            var sourcePathList = sourcePaths.ToList();
            beginNormalize();
            try
            {
                await Task.Run(() =>
                {
                    var entries = _characterLayerAssetService.CreateImportEntries(
                        folderPath,
                        layerKind,
                        sourcePathList,
                        defaultScope,
                        out var count);
                    importedCount = count;
                    _characterLayerAssetService.RenameEntriesAndPreviewMeta(entries, layerKind, characterCode);
                });
            }
            finally
            {
                endNormalize();
            }

            var afterPaths = CharacterLayerAssetService.GetLayerPaths(folderPath, layerKind);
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
            if (importedCount > 0)
            {
                _characterLayerAssetService.EnsureAssetMap(character);
            }

            _characterLayerAssetService.SyncAssetOrder(character, layerKind);

            if (_currentCharacter is null || !PathsEqual(_currentCharacter.Path, character.Path))
            {
                return importedCount;
            }

            if (importedCount == 0)
            {
                return 0;
            }

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            ReloadCharacterDetailLayersPreservingScroll();
            RefreshCharacterLayerBrowseIfActive(layerKind);
            RequestDelayedRefresh();
            return importedCount;
        }

    }
}
