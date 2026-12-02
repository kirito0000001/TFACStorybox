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
        // ShowCreateProjectPageButton_Click 已删（2026-11-30）：
        // 页头右上角那个「+」去掉了，新建项目统一走网格里那张「新建项目」卡。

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

        private void CancelCreateProjectButton_Click(object sender, RoutedEventArgs e)
        {
            PlayNegativeSound();
            ShowWorkbenchPage();
        }

        private void CancelCreateAssetLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            PlayNegativeSound();
            ShowAssetLibraryPage();
        }

        private async void ChooseProjectThumbnailButton_Click(object sender, RoutedEventArgs e)
        {
            PlaySelectionSound();
            var selectedPath = await PickThumbnailPathAsync();
            if (selectedPath is null)
            {
                return;
            }

            _selectedProjectThumbnailPath = selectedPath;
            CreateProjectThumbnailImage.Source = new BitmapImage(new Uri(selectedPath));
            CreateProjectThumbnailImage.Visibility = Visibility.Visible;
            CreateProjectDefaultThumbnail.Visibility = Visibility.Collapsed;
            AppendLog(LogKind.User, $"已选择项目缩略图：{selectedPath}");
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

        private void CreateProjectButton_Click(object sender, RoutedEventArgs e)
        {
            PlayPositiveSound();
            var projectName = CreateProjectNameTextBox.Text.Trim();
            var projectCode = CreateProjectCodeTextBox.Text.Trim();

            if (ProjectAssetLibraryComboBox.SelectedItem is not ComboBoxItem { Tag: string assetLibraryFolderName })
            {
                ShowCreateProjectError("请先创建并选择一个素材库。");
                return;
            }

            var assetLibrary = GetAssetLibraries().FirstOrDefault(library => library.FolderName == assetLibraryFolderName);
            if (assetLibrary is null)
            {
                ShowCreateProjectError("选择的素材库不存在，请刷新后重试。");
                return;
            }

            try
            {
                _projectWorkspaceService.CreateProject(
                    _projectRootPath,
                    projectName,
                    projectCode,
                    assetLibrary,
                    _selectedProjectThumbnailPath);
            }
            catch (IOException ex)
            {
                ShowCreateProjectError(ex.Message);
                return;
            }

            ResetCreateProjectForm();
            ShowWorkbenchPage();
            RequestDelayedRefresh();
            AppendLog(LogKind.User, $"创建项目：{projectName}，关联素材库：{assetLibrary.Name}");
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

        private static void EnsureAssetLibraryCategoryFolders(string assetLibraryPath)
        {
            ProjectWorkspaceService.EnsureAssetLibraryCategoryFolders(assetLibraryPath);
        }

        /// <summary>
        /// 补齐分类目录（认新结构）。
        ///
        /// 两个重载并存是刻意的：新建素材库那条路手上只有路径；
        /// 打开素材页那条路有完整的 <see cref="AssetLibraryInfo"/>，
        /// 必须用它才能判断素材在项目里还是在老素材库目录下。
        /// </summary>
        private static void EnsureAssetLibraryCategoryFolders(AssetLibraryInfo assetLibrary)
        {
            ProjectWorkspaceService.EnsureAssetLibraryCategoryFolders(assetLibrary);
        }

        private void ShowCreateProjectError(string message)
        {
            CreateProjectInfoBar.Title = "无法创建项目";
            CreateProjectInfoBar.Message = message;
            CreateProjectInfoBar.Severity = InfoBarSeverity.Error;
            CreateProjectInfoBar.IsOpen = true;
            AppendLog(LogKind.Error, $"无法创建项目：{message}");
        }

        private void ShowCreateAssetLibraryError(string message)
        {
            CreateAssetLibraryInfoBar.Title = "无法创建素材库";
            CreateAssetLibraryInfoBar.Message = message;
            CreateAssetLibraryInfoBar.Severity = InfoBarSeverity.Error;
            CreateAssetLibraryInfoBar.IsOpen = true;
            AppendLog(LogKind.Error, $"无法创建素材库：{message}");
        }

        private void ResetCreateProjectForm()
        {
            _selectedProjectThumbnailPath = null;
            CreateProjectNameTextBox.Text = string.Empty;
            CreateProjectCodeTextBox.Text = string.Empty;
            ProjectAssetLibraryComboBox.SelectedItem = null;
            CreateProjectInfoBar.IsOpen = false;
            CreateProjectThumbnailImage.Source = null;
            CreateProjectThumbnailImage.Visibility = Visibility.Collapsed;
            CreateProjectDefaultThumbnail.Visibility = Visibility.Visible;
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

        private void BackToAssetLibraryPageButton_Click(object sender, RoutedEventArgs e)
        {
            PlayNegativeSound();
            ShowAssetLibraryPage();
        }

        private async void AddBackgroundImagesButton_Click(object sender, RoutedEventArgs e) => await ImportBackgroundImagesFromPickerAsync();

        /// <summary>
        /// 「导入背景图」：路径栏的导入按钮与拖入都走这里。
        /// 原来挂在旧 Expander 的 AddBackgroundImagesButton_Click 上，Expander 退休后没有入口
        ///（2026-10-17 记录、2026-11-24 接回）。
        /// </summary>
        private async Task ImportBackgroundImagesFromPickerAsync()
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            PlayPositiveSound();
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
            if (selectedFiles.Count == 0)
            {
                return;
            }

            try
            {
                var importedCount = await ImportBackgroundImagesAsync(selectedFiles.Select(file => file.Path));
                ShowFloatingTip(
                    importedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    importedCount > 0 ? "背景图已导入" : "没有导入背景图",
                    importedCount > 0 ? $"已导入 {importedCount} 个文件。" : "选择的文件没有可导入内容。",
                    logMessage: $"导入背景图：{importedCount} 个文件。");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(InfoBarSeverity.Error, "导入背景图失败", ex.Message);
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "背景图导入失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "导入背景图失败。");
            }
        }

        /// <summary>
        /// 导入道具图片。和背景图是**同一套流程**，差别只有两处：
        /// 文件夹换成本地素材库的「道具图片」，文件名前缀换成 <see cref="ImageSetPrefix.Prop"/>。
        /// 所以 png 转换那一步（<c>ImportBackgroundImageAsPngAsync</c>）直接复用。
        /// </summary>
        private async void AddPropImagesButton_Click(object sender, RoutedEventArgs e) => await ImportPropImagesFromPickerAsync();

        /// <summary>「导入道具图片」：路径栏的导入按钮与拖入都走这里（和背景图同一套流程）。</summary>
        private async Task ImportPropImagesFromPickerAsync()
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            PlayPositiveSound();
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
            if (selectedFiles.Count == 0)
            {
                return;
            }

            try
            {
                var importedCount = await ImportPropImagesAsync(selectedFiles.Select(file => file.Path));
                ShowFloatingTip(
                    importedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    importedCount > 0 ? "道具图片已导入" : "没有导入道具图片",
                    importedCount > 0 ? $"已导入 {importedCount} 个文件。" : "选择的文件没有可导入内容。",
                    logMessage: $"导入道具图片：{importedCount} 个文件。");
            }
            catch (Exception ex)
            {
                AssetLibraryDetailStatusText.Text = $"导入道具图片失败：{ex.Message}";
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "道具图片导入失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "导入道具图片失败。");
            }
        }

        private async Task<int> ImportPropImagesAsync(IEnumerable<string> sourcePaths)
        {
            if (_currentAssetLibrary is null)
            {
                return 0;
            }

            var propFolderPath = GetPropImageFolderPath(_currentAssetLibrary);
            _isNormalizingBackgroundImages = true;
            var importedCount = 0;
            try
            {
                importedCount = await _imageSetService.ImportFilesAsync(
                    propFolderPath,
                    sourcePaths,
                    ImportBackgroundImageAsPngAsync,
                    ImageSetPrefix.Prop);
            }
            finally
            {
                _isNormalizingBackgroundImages = false;
            }

            if (importedCount == 0)
            {
                return 0;
            }

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            return importedCount;
        }

        private async Task<int> ImportBackgroundImagesAsync(IEnumerable<string> sourcePaths)
        {
            if (_currentAssetLibrary is null)
            {
                return 0;
            }

            var backgroundFolderPath = GetBackgroundFolderPath(_currentAssetLibrary);
            _isNormalizingBackgroundImages = true;
            var importedCount = 0;
            try
            {
                importedCount = await _imageSetService.ImportFilesAsync(
                    backgroundFolderPath,
                    sourcePaths,
                    ImportBackgroundImageAsPngAsync);
            }
            finally
            {
                _isNormalizingBackgroundImages = false;
            }

            if (importedCount == 0)
            {
                return 0;
            }

            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            return importedCount;
        }

        private async Task AddAudioFilesAsync(AudioAssetKind kind)
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            PlayPositiveSound();
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.MusicLibrary
            };
            foreach (var extension in AudioAssetService.ImportExtensions)
            {
                picker.FileTypeFilter.Add(extension);
            }

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var selectedFiles = await picker.PickMultipleFilesAsync();
            if (selectedFiles.Count == 0)
            {
                return;
            }

            var displayName = AudioAssetService.GetDisplayName(kind);
            try
            {
                var importedCount = await ImportAudioFilesAsync(kind, selectedFiles.Select(file => file.Path));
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

        /// <summary>
        /// 导入音频：接受 ffmpeg 能解码的多种格式（含视频音轨），统一转成 PCM WAV 再落库。
        /// 已经是 PCM WAV 的直接复制，不重新编码；转换在系统临时目录完成，不污染素材目录。
        /// </summary>
        private async Task<int> ImportAudioFilesAsync(AudioAssetKind kind, IEnumerable<string> sourcePaths)
        {
            if (_currentAssetLibrary is null)
            {
                return 0;
            }

            var validSourcePaths = sourcePaths
                .Where(AudioAssetService.IsValidImportPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (validSourcePaths.Count == 0)
            {
                return 0;
            }

            var displayName = AudioAssetService.GetDisplayName(kind);
            var tempFolder = Path.Combine(Path.GetTempPath(), "GalExcleTools", "AudioImport", Guid.NewGuid().ToString("N"));
            var convertedPaths = new List<string>();
            SetVoiceBusyOverlay(true, $"正在导入{displayName}…");
            try
            {
                Directory.CreateDirectory(tempFolder);
                for (var index = 0; index < validSourcePaths.Count; index++)
                {
                    var sourcePath = validSourcePaths[index];
                    SetVoiceBusyOverlay(true, $"正在转换 {index + 1}/{validSourcePaths.Count}：{Path.GetFileName(sourcePath)}");
                    try
                    {
                        // 临时文件用**原文件名**：ImportFiles 会把文件名当备注，
                        // 用 GUID 命名会让所有导入的音频备注变成一串随机码。
                        var targetFolder = Path.Combine(tempFolder, index.ToString());
                        Directory.CreateDirectory(targetFolder);
                        var targetPath = Path.Combine(
                            targetFolder,
                            Path.GetFileNameWithoutExtension(sourcePath) + ".wav");
                        if (await TryConvertAudioToWavAsync(sourcePath, targetPath))
                        {
                            convertedPaths.Add(targetPath);
                        }
                        else
                        {
                            AppendLog(LogKind.Warning, $"导入{displayName}：跳过无法转换的文件 {Path.GetFileName(sourcePath)}");
                        }
                    }
                    catch (Exception ex)
                    {
                        AppendLog(LogKind.Warning, $"导入{displayName}：转换失败 {Path.GetFileName(sourcePath)}", ex);
                    }
                }

                if (convertedPaths.Count == 0)
                {
                    return 0;
                }

                var folderPath = GetAudioFolderPath(_currentAssetLibrary, kind);
                SetAudioNormalizing(kind, true);
                int importedCount;
                try
                {
                    importedCount = _audioAssetService.ImportFiles(kind, folderPath, convertedPaths);
                }
                finally
                {
                    SetAudioNormalizing(kind, false);
                }

                if (importedCount == 0)
                {
                    return 0;
                }

                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
                RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                RequestDelayedRefresh();
                return importedCount;
            }
            finally
            {
                SetVoiceBusyOverlay(false);
                try
                {
                    if (Directory.Exists(tempFolder))
                    {
                        Directory.Delete(tempFolder, recursive: true);
                    }
                }
                catch (Exception cleanupError)
                {
                    ToolboxLog.Warn($"清理音频导入临时目录失败：{tempFolder}", cleanupError);
                }
            }
        }

        /// <summary>
        /// 把一个导入源转成 PCM WAV。已是 PCM WAV 直接复制；视频容器只取第一条音轨。
        /// 采样率与声道保持源样，位深 ≤16 用 s16le、其余（含浮点）用 s24le。
        /// </summary>
        private async Task<bool> TryConvertAudioToWavAsync(string sourcePath, string targetPath)
        {
            var info = await ProbeAudioInfoAsync(sourcePath, CancellationToken.None);
            var isPcmWav =
                string.Equals(Path.GetExtension(sourcePath), ".wav", StringComparison.OrdinalIgnoreCase) &&
                info.Codec is { } sourceCodec &&
                sourceCodec.StartsWith("pcm_", StringComparison.OrdinalIgnoreCase);
            if (isPcmWav)
            {
                File.Copy(sourcePath, targetPath, overwrite: true);
                return true;
            }

            var ffmpeg = ResolveFfmpegPathOrNull()
                ?? throw new InvalidOperationException("找不到 ffmpeg.exe，无法转换音频格式。");
            var targetCodec =
                info.BitDepth > 16 ||
                (info.Codec?.Contains("flt", StringComparison.OrdinalIgnoreCase) ?? false)
                    ? "pcm_s24le"
                    : "pcm_s16le";

            await RunProcessAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                 "-i", sourcePath,
                 "-map", "0:a:0", "-vn",
                 "-c:a", targetCodec,
                 targetPath],
                CancellationToken.None);
            return File.Exists(targetPath) && new FileInfo(targetPath).Length > 44;
        }

        private async void AddCharacterClothesButton_Click(object sender, RoutedEventArgs e)
        {
            await PickAndImportCharacterLayerAsync(ImportCharacterClothesAsync, "服装", "导入服装失败。");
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
        private async Task PickAndImportCharacterLayerAsync(CharacterLayerKind layerKind, string errorMessage)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            PlayPositiveSound();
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
            if (selectedFiles.Count == 0)
            {
                return;
            }

            await ImportCharacterLayerFilesAsync(
                layerKind,
                selectedFiles.Select(file => file.Path),
                errorMessage);
        }

        /// <summary>把文件导入指定图层；调用方只负责选路径，这套分发和提示只写一份。</summary>
        private async Task<int> ImportCharacterLayerFilesAsync(
            CharacterLayerKind layerKind,
            IEnumerable<string> sourcePaths,
            string errorMessage)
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
                    errorMessage);
                return 0;
            }
        }

        private async void AddCharacterFacesButton_Click(object sender, RoutedEventArgs e)
        {
            await PickAndImportCharacterLayerAsync(ImportCharacterFacesAsync, "表情", "导入表情失败。");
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

        private async void AddCharacterAdornsButton_Click(object sender, RoutedEventArgs e)
        {
            await PickAndImportCharacterLayerAsync(ImportCharacterAdornsAsync, "装饰", "导入装饰失败。");
        }

        private async Task PickAndImportCharacterLayerAsync(
            Func<IEnumerable<string>, Task<int>> importAsync,
            string logLabel,
            string errorMessage)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            PlayPositiveSound();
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
            if (selectedFiles.Count == 0)
            {
                return;
            }

            try
            {
                var importedCount = await importAsync(selectedFiles.Select(file => file.Path));
                ShowFloatingTip(
                    importedCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    importedCount > 0 ? $"{logLabel}已导入" : $"没有导入{logLabel}",
                    importedCount > 0 ? $"已导入 {importedCount} 个文件。" : "选择的文件没有可导入内容。",
                    logMessage: $"导入{logLabel}：{importedCount} 个文件。");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    $"{logLabel}导入失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    errorMessage);
            }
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

        private Task<int> ImportCharacterLayerAsync(
            IEnumerable<string> sourcePaths,
            CharacterLayerKind layerKind,
            string defaultScope,
            Action beginNormalize,
            Action endNormalize,
            Func<CharacterInfo, string?>? characterCodeSelector = null)
        {
            if (_currentCharacter is null)
            {
                return Task.FromResult(0);
            }

            var character = _currentCharacter;
            var folderPath = CharacterLayerAssetService.GetCharacterFolderPath(character, layerKind);
            var characterCode = characterCodeSelector?.Invoke(character);
            var importedCount = 0;
            _characterLayerAssetService.EnsureAssetMap(character);
            var beforePaths = CharacterLayerAssetService.GetLayerPaths(folderPath, layerKind);
            beginNormalize();
            try
            {
                var entries = _characterLayerAssetService.CreateImportEntries(
                    folderPath,
                    layerKind,
                    sourcePaths,
                    defaultScope,
                    out importedCount);
                _characterLayerAssetService.RenameEntriesAndScopeMeta(entries, layerKind, characterCode);
            }
            finally
            {
                endNormalize();
            }

            var afterPaths = CharacterLayerAssetService.GetLayerPaths(folderPath, layerKind);
            for (var index = 0; index < Math.Min(beforePaths.Count, afterPaths.Count); index++)
            {
                _characterLayerAssetService.RenameAsset(
                    character,
                    layerKind,
                    beforePaths[index],
                    afterPaths[index]);
            }

            _characterLayerAssetService.SyncAssetOrder(character, layerKind);

            if (importedCount == 0)
            {
                return Task.FromResult(0);
            }

            if (_currentAssetLibrary is not null)
            {
                TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            }

            ReloadCharacterDetailLayersPreservingScroll();
            RefreshCharacterLayerBrowseIfActive(layerKind);
            RequestDelayedRefresh();
            return Task.FromResult(importedCount);
        }

    }
}
