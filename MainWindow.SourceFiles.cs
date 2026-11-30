using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools;

/// <summary>
/// 源文件分区（设计 §8，用户 2026-11-30 晚定）。
///
/// 【它是什么】按**素材用途**分目录的原始件：`Assets/源文件/背景图/`、`/立绘/` …
/// 分类名直接复用 <see cref="AssetLibraryCategoryFolderNames"/>（和素材同一份唯一清单）。
///
/// 【为什么不做账本】用户：「那就不做对照功能了，还容易漂移」。
/// 账本要维护「素材路径 ↔ 源文件路径」，素材一重排就得跟着搬，搬漏就是错关联。
/// 不做账本 = 没有可漂移的状态。
///
/// 【为什么复用素材页那套壳】设计 §3.0：除第一分区外一律用「路径栏 + 卡片网格」。
/// 所以这里不新造页面，直接借 <c>AssetLibraryDetailPage</c>（PathBar + AssetBrowser），
/// 和章节卡页（<see cref="ShowChapterBrowser"/>）是同一个做法。
///
/// 【和素材页怎么区分】一个 <see cref="_browsingSourceFiles"/> 开关：
/// 打开时，分类点击走源文件那套填充；关掉就完全是素材页的行为。
/// 只有两处入口看它（见 <see cref="OpenAssetCategoryAsync"/> 与
/// <see cref="FillAssetBrowserWithCategories"/> 开头的分流），其余代码一行没动。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>当前是不是停在「源文件」分区。素材页/章节卡页进入时必须关掉。</summary>
    private bool _browsingSourceFiles;

    /// <summary>能内置预览的图片格式（其余走程序链接）。</summary>
    private static readonly string[] SourceImageExtensions =
    [
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff"
    ];

    /// <summary>音频格式：本轮先交给系统默认播放器，内置播放下一轮接。</summary>
    private static readonly string[] SourceAudioExtensions =
    [
        ".wav", ".mp3", ".ogg", ".flac", ".m4a", ".aac"
    ];

    /// <summary>源文件根目录的假素材库：只是为了让路径栏和浏览器有东西可用。</summary>
    private static AssetLibraryInfo BuildSourceFileLibrary(ProjectInfo project)
    {
        return new AssetLibraryInfo(
            Name: $"{project.Name} · 源文件",
            FolderName: Path.GetFileName(project.Path),
            Path: GetProjectSourceFileFolderPath(project),
            ThumbnailPath: null,
            IsPortraitPreviewEnabled: false,
            LastEditedAt: project.LastEditedAt);
    }

    /// <summary>打开源文件分区（左栏入口 → 分类卡页）。</summary>
    private void ShowSourceFilesPage()
    {
        if (_currentProject is null || AssetBrowserHost is null)
        {
            return;
        }

        // 进源文件分区：章节卡页那套状态全部作废。
        _chapterBrowserMode = null;
        _browsingSourceFiles = true;
        _workbenchReturnPage = WorkbenchReturnPage.ChapterBrowser;

        ResetAssetLayerStack();
        _currentAssetCategoryKey = null;
        _isAssetCategoryLayerOpen = true;
        // 用「源文件根目录」当这一层的库：分类卡就是从它下面列子目录。
        _currentAssetLibrary = BuildSourceFileLibrary(_currentProject);

        WorkbenchPage.Visibility = Visibility.Collapsed;
        ProjectDetailPage.Visibility = Visibility.Collapsed;
        StoryEditorPage.Visibility = Visibility.Collapsed;
        AssetLibraryPage.Visibility = Visibility.Collapsed;
        AssetLibraryDetailPage.Visibility = Visibility.Visible;
        CharacterDetailPage.Visibility = Visibility.Collapsed;
        BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
        BgmDetailPage.Visibility = Visibility.Collapsed;
        ProjectTextToolPage.Visibility = Visibility.Collapsed;
        CreateProjectPage.Visibility = Visibility.Collapsed;
        CreateAssetLibraryPage.Visibility = Visibility.Collapsed;
        SyncPanel.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;

        ShowAssetBrowserLayer();
        FillSourceFileCategories(_currentAssetLibrary);

        // 源文件不导入素材：路径栏的「导入」收掉。
        UpdateAssetLibraryImportAvailability();
        PlayPageEntrance(AssetLibraryDetailPage);
    }

    /// <summary>
    /// 源文件的分类卡层：一卡一个用途目录，显示目录里有几个文件。
    ///
    /// 【为什么不复用 BuildAssetCategoryCards】那一份是按素材语义算的
    /// （「3 个角色」「待迁移」…），套到源文件上会显示错的数量。
    /// </summary>
    private void FillSourceFileCategories(AssetLibraryInfo library)
    {
        if (AssetBrowserHost is null)
        {
            return;
        }

        SetAssetLibraryPath(library.Path);
        SetAssetLibraryUpEnabled(false);
        AssetBrowserHost.SetCardsVisible(true);

        var cards = new List<object>();

        // 分类卡宽度按卡片区可用宽度算（一行 5 个且铺满）。
        // 拿不到宽度时 ComputeFlatCardWidth 会退回默认值，不会算出 0。
        var flatCardWidth = CardShell.ComputeFlatCardWidth(
            AssetBrowserHost.CardsHost.ActualWidth,
            columns: 5);

        // 分类 = 清单内的用途目录 **+ 磁盘上实际存在的其它目录**。
        //
        // 【为什么要有后半句】有些初始文件不属于任何素材分类：
        // 语音在项目根 <c>Voice/</c> 下（不在 Assets 里），所以它的原始版落在
        // <c>源文件/语音</c>；视频的音轨落在 <c>源文件/视频/VideoAudio</c>。
        // 只列清单会有文件却看不见 —— 这个分区本质是"文件仓库"，看得见比整齐重要。
        var folderNames = new List<string>(AssetLibraryCategoryFolderNames);
        if (Directory.Exists(library.Path))
        {
            foreach (var existing in Directory.EnumerateDirectories(library.Path))
            {
                var name = Path.GetFileName(existing);
                if (!folderNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    folderNames.Add(name);
                }
            }
        }

        foreach (var folderName in folderNames)
        {
            var folderPath = Path.Combine(library.Path, folderName);
            // 递归数：立绘原始版是 立绘/角色/图层/文件 这样的多层结构，
            // 只数顶层会显示成"空"，看起来像没搬过来。
            var count = Directory.Exists(folderPath)
                ? Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories).Count()
                : 0;

            var content = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    CardShell.CreateTitle(folderName),
                    CardShell.CreateSubtitle(count == 0 ? "空" : $"{count} 个文件")
                }
            };

            // 宽度按卡片区可用宽度算：一行 5 个**且**铺满，不写死。
            var key = folderName;
            var card = CardShell.CreateFlatCard(key, content, flatCardWidth);
            card.Click += (_, _) => OpenSourceFileCategory(folderName);
            cards.Add(card);
        }

        AssetBrowserHost.SetCards(cards, preserveScroll: false);
    }

    /// <summary>进某个用途目录：压栈 + 铺文件卡。</summary>
    private void OpenSourceFileCategory(string folderName)
    {
        if (_currentAssetLibrary is null || AssetBrowserHost is null)
        {
            return;
        }

        AssetBrowserHost.ResetScroll();
        _currentAssetCategoryKey = folderName;
        _isAssetCategoryLayerOpen = false;
        PushAssetLayerEntry(new AssetLibraryLayerEntry(
            AssetLibraryLayerKind.CategoryItems,
            CategoryKey: folderName));

        ShowAssetBrowserLayer();
        FillSourceFileItems(folderName);
    }

    /// <summary>铺某个用途目录里的文件卡。</summary>
    private void FillSourceFileItems(string folderName)
    {
        if (_currentAssetLibrary is null || AssetBrowserHost is null)
        {
            return;
        }

        var folderPath = Path.Combine(_currentAssetLibrary.Path, folderName);
        SetAssetLibraryPath(folderPath);
        SetAssetLibraryUpEnabled(true);
        AssetBrowserHost.SetCardsVisible(true);

        var files = Directory.Exists(folderPath)
            ? Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

        var cards = new List<object>(files.Count);
        foreach (var file in files)
        {
            cards.Add(CreateSourceFileCard(file));
        }

        AssetBrowserHost.SetCards(cards, preserveScroll: false);

        if (files.Count == 0)
        {
            // 空目录也给一句话，不然只剩一片空白会让人以为坏了。
            AssetBrowserHost.SetCards(
                [
                    CardShell.CreateFlatCard(
                        null,
                        new StackPanel
                        {
                            Spacing = 4,
                            Children =
                            {
                                CardShell.CreateTitle($"{folderName} · 还没有源文件", null, 14),
                                CardShell.CreateSubtitle("把原始件放到这个目录里就会出现在这里")
                            }
                        })
                ]);
        }
    }

    /// <summary>
    /// 一张源文件卡：**格式徽标** + 文件名。
    ///
    /// 【为什么这么排】照 Apple HIG 的文档图标三要素（背景填充 + 中心图像 + 文字）：
    /// 图片能出缩略图就出图；出不了的（psd/clip/ai）用深底 + 大写扩展名，
    /// 让它在很小的尺寸下也认得出是什么格式。
    /// </summary>
    private Button CreateSourceFileCard(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        var isImage = SourceImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        var body = new Grid { Width = 140, Height = 140 };
        if (isImage)
        {
            var preview = new Image { Stretch = Stretch.UniformToFill };
            _ = ThumbnailFactory.LoadThumbnailFromFileAsync(preview, path, ProjectThumbnailDecodePixelWidth);
            body.Children.Add(preview);
        }
        else
        {
            // 出不了缩略图的格式：深底 + 大写扩展名。
            //
            // ⚠️ 底色**不能**直接 Application.Current.Resources["..."] 取 ——
            // WinUI 的主题画刷是按 XamlRoot 放的，Application 级字典里常常没有，
            // 那样会在运行期抛 KeyNotFound。这里逐个试，取不到就不铺底色（文字照样看得见）。
            body.Children.Add(new Border
            {
                Background = TryFindThemeBrush(
                    "ControlFillColorSecondaryBrush",
                    "LayerFillColorDefaultBrush",
                    "SolidBackgroundFillColorSecondaryBrush"),
                CornerRadius = new CornerRadius(4)
            });
            body.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(extension) ? "FILE" : extension,
                FontSize = 22,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.85
            });
        }

        var content = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                body,
                CardShell.CreateTitle(Path.GetFileNameWithoutExtension(path), null, 13)
            }
        };

        var card = CardShell.CreateImageCard(path, content);
        card.Click += async (_, _) => await OpenSourceFileAsync(path);

        card.ContextFlyout = GridViewItemFactory.CreateMenu(
            GridViewItemFactory.CreateMenuItem("打开", async (_, _) => await OpenSourceFileAsync(path)),
            GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(path)),
            GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameSourceFileAsync(path)),
            GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteSourceFileAsync(path)));

        ToolTipService.SetToolTip(card, path);
        return card;
    }

    /// <summary>
    /// 打开一个源文件。
    ///
    /// 图片走**内置预览**（设计 §8.6：我们自己就能看）；
    /// 其它格式走**程序链接** —— 目前是系统默认关联程序，
    /// 用户之后会给「扩展名 → 指定程序」的注册方法，届时只改这一个方法。
    /// </summary>
    private async Task OpenSourceFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "文件不在了", Path.GetFileName(path));
            RefreshCurrentSourceFileFolder();
            return;
        }

        if (SourceImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            await ShowProjectIconPreviewAsync(path);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
            AppendLog(LogKind.User, $"打开源文件：{Path.GetFileName(path)}"
                + (SourceAudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                    ? "（音频暂时交给系统默认播放器）"
                    : "（交给系统默认程序）"));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "打不开这个文件", "系统里没有关联的程序。", error, "打开源文件失败");
        }
    }

    private void RevealInExplorer(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                // /select, 后面不能多空格，否则资源管理器会当成路径的一部分。
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "打不开资源管理器", "详情已写入 Log。", error, "显示源文件失败");
        }
    }

    private async Task RenameSourceFileAsync(string path)
    {
        var currentName = Path.GetFileNameWithoutExtension(path);
        var input = await _dialogService.PromptTextAsync(new TextInputDialogRequest(
            "重命名源文件",
            $"当前名称：{Path.GetFileName(path)}（扩展名不变）",
            currentName));
        if (string.IsNullOrWhiteSpace(input) || string.Equals(input, currentName, StringComparison.Ordinal))
        {
            return;
        }

        if (!ValidateCardName(input, "文件名"))
        {
            return;
        }

        try
        {
            var target = Path.Combine(Path.GetDirectoryName(path)!, input + Path.GetExtension(path));
            if (File.Exists(target))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "同名文件已存在", Path.GetFileName(target));
                return;
            }

            File.Move(path, target);
            RefreshCurrentSourceFileFolder();
            ShowFloatingTip(InfoBarSeverity.Success, "已重命名", Path.GetFileName(target));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "重命名失败", "详情已写入 Log。", error, "重命名源文件失败");
        }
    }

    private async Task DeleteSourceFileAsync(string path)
    {
        var confirmed = await ShowDeleteConfirmDialogAsync(
            "删除源文件",
            $"确定删除 {Path.GetFileName(path)} 吗？这会直接删掉磁盘上的文件，不可撤销。");
        if (!confirmed)
        {
            return;
        }

        try
        {
            File.Delete(path);
            RefreshCurrentSourceFileFolder();
            ShowFloatingTip(InfoBarSeverity.Success, "源文件已删除", Path.GetFileName(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "删除失败", "详情已写入 Log。", error, "删除源文件失败");
        }
    }

    /// <summary>重铺当前用途目录（改名/删除之后）。</summary>
    private void RefreshCurrentSourceFileFolder()
    {
        if (_browsingSourceFiles && !string.IsNullOrWhiteSpace(_currentAssetCategoryKey))
        {
            FillSourceFileItems(_currentAssetCategoryKey);
        }
    }

    /// <summary>
    /// 按 key 顺序找一个主题画刷，取不到返回 null。
    ///
    /// 【为什么不用索引器】主题画刷是按 XamlRoot 分发的，Application 级资源字典里
    /// 不一定有；直接索引会在运行期抛 KeyNotFound，而不是给个 null 让你兜底。
    /// </summary>
    private static Brush? TryFindThemeBrush(params string[] keys)
    {
        if (Application.Current?.Resources is not { } resources)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (resources.TryGetValue(key, out var value) && value is Brush brush)
            {
                return brush;
            }
        }

        return null;
    }
}
