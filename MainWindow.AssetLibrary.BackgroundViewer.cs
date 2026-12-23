using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 图片查看器：打开入口、差分组胶片条（背景图/立绘图层共用）与查看器翻页缓存。
/// </summary>
public sealed partial class MainWindow
{
    private void ShowBackgroundImageViewerPage(string imagePath)
        => ShowBackgroundImageViewerPage(imagePath, fromReplay: false);

    private void ShowBackgroundImageViewerPage(string imagePath, bool fromReplay)
    {
        if (_currentAssetLibrary is null || !File.Exists(imagePath))
        {
            return;
        }

        if (!fromReplay)
        {
            BeginAssetLibraryNavigation();
        }

        var openWatch = Stopwatch.StartNew();
        // 源文件区复用这个查看器：只保留信息面板、改名和删除；
        // 标签条、替换、查找引用、前后翻图依赖素材分类与编号，按开关收起。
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
        if (!isSourceFile && !fromReplay)
        {
            PushAssetLayerEntry(
                new AssetLibraryLayerEntry(
                    AssetLibraryLayerKind.BackgroundDetail,
                    CategoryKey: _currentAssetCategoryKey,
                    ImagePath: imagePath),
                replaceSameKind: true);
        }

        UpdateBackgroundImageViewerNavigation();
        UpdateImageViewerFilmstrip(imagePath);
        BackgroundImageViewerInfoPanel.Visibility = Visibility.Visible;
        _ = RefreshBackgroundImageViewerInfoAsync();
        BackgroundImageViewerPage.Focus(FocusState.Programmatic);
        UpdateAssetLibraryImportAvailability();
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
    /// 查看器的前后翻页范围。
    ///
    /// 折叠模式按卡片顺序展开组员：同一组的多张连续排列，组末的下一张进入下一张卡；
    /// 展开模式按整个目录翻页；道具图片不参与背景分组。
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
            var variantCategoryKey = GetImageSetCategoryKey(imagePath);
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
                    FindPathIndex(imagePaths, imagePath),
                    null);
            }

            var groups = AssetVariantGroupingService.BuildGroups(
                imagePaths,
                path => ImageSetService.ParseFileName(path, ImageSetPrefix.Prop).Remark);
            var navigationPaths = groups.SelectMany(group => group.Paths).ToList();
            return BuildVariantNavigationState(groups, navigationPaths, imagePath);
        }

        return ([], -1, null);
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
            if (paths is null)
            {
                return false;
            }

            if (!string.Equals(_backgroundViewerNavigationFolder, folderPath, StringComparison.OrdinalIgnoreCase) ||
                _backgroundViewerNavigationExpanded != expanded)
            {
                return false;
            }

            var index = FindPathIndex(paths, imagePath);
            if (index < 0)
            {
                return false;
            }

        if (expanded)
        {
            state = (paths, index, null);
            return true;
        }

        if (_backgroundViewerNavigationGroups is not { } groups)
        {
            return false;
        }

        state = BuildVariantNavigationState(groups, paths, imagePath);
        return true;
    }

    private IReadOnlyList<string> _viewerFilmstripPaths = [];
    private readonly Dictionary<string, Button> _viewerFilmstripButtons = new(StringComparer.OrdinalIgnoreCase);
    private string? _viewerFilmstripMode;

    /// <summary>
    /// 当前查看对象属于差分组合时，底部胶片条列出整组成员。
    /// 背景图和立绘的服装/表情/装饰/滤镜共用这一条；单张、展开差分或组合预览时隐藏。
    /// </summary>
    private void UpdateImageViewerFilmstrip(string imagePath, bool refreshThumbnails = false)
    {
        if (ImageViewerFilmstripScrollViewer is null)
        {
            return;
        }

        IReadOnlyList<string> groupPaths;
        string modeKey;
        Action<string> openPath;
        bool isCharacterLayer;
        bool isFaceLayer;
        if (_viewingCharacterLayer is { } layer && _currentCharacter is not null)
        {
            var group = FindCharacterLayerVariantGroup(layer.Kind, imagePath);
            if (group is null)
            {
                HideImageViewerFilmstrip();
                return;
            }

            groupPaths = group.Paths;
            modeKey = $"character:{layer.Kind}";
            openPath = path => ShowCharacterLayerViewerPage(path, layer.Kind);
            isCharacterLayer = true;
            isFaceLayer = layer.Kind == CharacterLayerKind.Face;
        }
        else if (_viewingBackgroundImagePath is { } backgroundPath)
        {
            var group = FindBackgroundCollectionGroup(backgroundPath);
            if (group is null)
            {
                HideImageViewerFilmstrip();
                return;
            }

            groupPaths = group.Paths;
            modeKey = "background";
            openPath = ShowBackgroundImageViewerPage;
            isCharacterLayer = false;
            isFaceLayer = false;
        }
        else
        {
            HideImageViewerFilmstrip();
            return;
        }

        var sameGroup = !refreshThumbnails &&
            string.Equals(_viewerFilmstripMode, modeKey, StringComparison.Ordinal) &&
            _viewerFilmstripPaths.Count == groupPaths.Count &&
            _viewerFilmstripPaths.SequenceEqual(groupPaths, StringComparer.OrdinalIgnoreCase) &&
            ImageViewerFilmstripPanel.Children.Count == groupPaths.Count;
        if (!sameGroup)
        {
            ImageViewerFilmstripPanel.Children.Clear();
            _viewerFilmstripButtons.Clear();
            _viewerFilmstripPaths = groupPaths.ToList();
            _viewerFilmstripMode = modeKey;
            Style? cardStyle = null;
            if (Application.Current?.Resources is { } resources &&
                resources.TryGetValue("CardButtonStyle", out var styleObject) &&
                styleObject is Style style)
            {
                cardStyle = style;
            }

            Button? currentButton = null;
            foreach (var path in groupPaths)
            {
                UIElement preview;
                if (isFaceLayer)
                {
                    // 表情同样按不透明范围裁切，复用表情卡片的裁切规则。
                    preview = CreateFaceCropHost(path, 60, 34, 140);
                }
                else if (isCharacterLayer)
                {
                    // 立绘画布带大面积透明边；复用角色卡片的居中裁剪，避免 Image 的
                    // UniformToFill 按左上角裁掉人物。
                    var bitmap = new BitmapImage();
                    var border = new Border
                    {
                        Width = 60,
                        Height = 34,
                        Background = new ImageBrush
                        {
                            ImageSource = bitmap,
                            Stretch = Stretch.UniformToFill,
                            AlignmentX = AlignmentX.Center,
                            AlignmentY = AlignmentY.Center
                        }
                    };
                    ThumbnailFactory.LoadBitmapWhenLoaded(bitmap, border, path, 140);
                    preview = border;
                }
                else
                {
                    var image = new Image
                    {
                        Width = 60,
                        Height = 34,
                        Stretch = Stretch.UniformToFill
                    };
                    _ = ThumbnailFactory.LoadThumbnailFromFileAsync(image, path, 140);
                    preview = image;
                }

                var button = new Button
                {
                    Width = 68,
                    Height = 42,
                    Padding = new Thickness(2),
                    Content = preview,
                    Tag = path,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    CornerRadius = new CornerRadius(4)
                };
                if (cardStyle is not null)
                {
                    button.Style = cardStyle;
                }

                button.Click += (_, _) =>
                {
                    if (_viewingCharacterLayer is { } currentLayer && PathsEqual(currentLayer.Path, path))
                    {
                        return;
                    }

                    if (_viewingBackgroundImagePath is { } current && PathsEqual(current, path))
                    {
                        return;
                    }

                    openPath(path);
                };
                ToolTipService.SetToolTip(button, Path.GetFileNameWithoutExtension(path));
                ImageViewerFilmstripPanel.Children.Add(button);
                _viewerFilmstripButtons[path] = button;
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

        ImageViewerFilmstripScrollViewer.Visibility = Visibility.Visible;
        UpdateImageViewerFilmstripSelection(imagePath);
    }

    private void UpdateImageViewerFilmstripSelection(string imagePath)
    {
        Brush? accentBrush = Application.Current?.Resources is { } resources &&
            resources.TryGetValue("AccentFillColorDefaultBrush", out var accentObject) &&
            accentObject is Brush accent
            ? accent
            : null;
        foreach (var (path, button) in _viewerFilmstripButtons)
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

    private void HideImageViewerFilmstrip()
    {
        if (ImageViewerFilmstripScrollViewer is null)
        {
            return;
        }

        ImageViewerFilmstripScrollViewer.Visibility = Visibility.Collapsed;
        ImageViewerFilmstripPanel.Children.Clear();
        _viewerFilmstripButtons.Clear();
        _viewerFilmstripPaths = [];
        _viewerFilmstripMode = null;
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

        var cachedPaths = _backgroundViewerNavigationPaths;
        var hasCachedPaths = cachedPaths is not null &&
            string.Equals(_backgroundViewerNavigationFolder, folderPath, StringComparison.OrdinalIgnoreCase) &&
            FindPathIndex(cachedPaths, imagePath) >= 0;
        if (hasCachedPaths &&
            !_backgroundViewerNavigationExpanded &&
            _backgroundViewerNavigationGroups is { } cachedGroups)
        {
            return FindVariantGroup(cachedGroups, imagePath);
        }

        IReadOnlyList<string> paths = hasCachedPaths
            ? cachedPaths!
            : ImageSetService.GetFilePaths(folderPath)
                .Where(path => !DefaultAssetService.IsDefaultBackgroundPath(path))
                .ToList();
        return FindVariantGroup(
            AssetVariantGroupingService.BuildGroups(
                paths,
                path => ImageSetService.ParseFileName(path, ImageSetPrefix.Background).Remark),
            imagePath);
    }

    private void ShowAdjacentBackgroundImage(int direction)
    {
        if (_currentAssetLibrary is null || _viewingBackgroundImagePath is null)
        {
            return;
        }

        // 折叠模式按卡片顺序展开组员；展开模式返回整个目录。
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
}
