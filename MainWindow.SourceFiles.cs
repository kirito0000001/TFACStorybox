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

            var key = folderName;
            var card = CardShell.CreateFlatCard(key, content);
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
    /// 一张源文件卡：**通用扁卡** + 右上角一行「• 格式」，格式用专属颜色。
    ///
    /// 【为什么不用带图卡】原来复用了 190×220 的图卡，非图片文件没有缩略图，
    /// 只能在中间摆一个大写的扩展名 —— 格式成了主角、文件名被挤没，
    /// 用户「好抽象」「占空间」。
    ///
    /// 【为什么只染文字、不铺底色】用户明确：只有文字的覆盖，颜色给文字，
    /// 盖一块色块反而难看。所以角标就是一个彩色 TextBlock，没有背景没有边框。
    /// </summary>
    private Button CreateSourceFileCard(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrEmpty(extension))
        {
            extension = "FILE";
        }

        long size = 0;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (IOException)
        {
            // 文件刚好被删/占用：大小留空，不为它让整张卡失败。
        }

        // 右边留出角标的位置，否则长文件名会从角标底下穿过去。
        var textStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 56, 0),
            Children =
            {
                CardShell.CreateTitle(Path.GetFileNameWithoutExtension(path), null, 14),
                CardShell.CreateSubtitle(size > 0 ? FileSystemUtility.FormatFileSize(size) : "—")
            }
        };

        var badge = new TextBlock
        {
            Text = $"• {extension}",
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(GetSourceFormatColor(extension)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        };

        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        content.Children.Add(textStack);
        content.Children.Add(badge);

        var card = CardShell.CreateFlatCard(path, content);
        // ⚠️ 卡片的样式默认 HorizontalContentAlignment=Left，内容格只会和文字一样宽，
        // 角标的 Right/Top 就变成"文字右边/内容上边"，而不是卡片右上角（2026-11-30 用户截图）。
        // 必须把内容撑满，角标才是真的贴右上角。
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;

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
    /// 格式 → 角标颜色。同类归一个色系，认色比认字快。
    ///
    /// 颜色只用在这里（一行小字），不染卡片底色 —— 用户 2026-11-30 明确。
    /// 取的是 ColorUtility 里那套十六进制解析，别在别处另造一套。
    /// </summary>
    private static Windows.UI.Color GetSourceFormatColor(string extension)
    {
        // 兜底：和次级文字同色系的中性灰，认不出来也不突兀。
        var fallback = ColorUtility.ParseColor("#8C8C8C", Microsoft.UI.Colors.Gray);

        return extension switch
        {
            // 音频
            "WAV" or "MP3" or "OGG" or "FLAC" or "M4A" or "AAC"
                => ColorUtility.ParseColor("#5BC08A", fallback),
            // 位图
            "PNG" or "JPG" or "JPEG" or "WEBP" or "BMP" or "GIF" or "TGA" or "TIF" or "TIFF"
                => ColorUtility.ParseColor("#4FB3D9", fallback),
            // 分层工程
            "PSD" or "PSB" => ColorUtility.ParseColor("#5B8DEF", fallback),
            "CLIP" => ColorUtility.ParseColor("#A97BE0", fallback),
            // 矢量
            "AI" or "SVG" or "EPS" => ColorUtility.ParseColor("#E0A25B", fallback),
            // 文档
            "PDF" or "DOC" or "DOCX" or "TXT" or "MD"
                => ColorUtility.ParseColor("#D98C8C", fallback),
            // 视频 / 压缩包
            "MP4" or "MOV" or "AVI" or "MKV"
                => ColorUtility.ParseColor("#7FC26B", fallback),
            "ZIP" or "RAR" or "7Z" => ColorUtility.ParseColor("#B0A36B", fallback),
            _ => fallback
        };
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

}
