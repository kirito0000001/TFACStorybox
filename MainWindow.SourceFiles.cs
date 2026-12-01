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
/// 源文件分区（设计 §8 / §9，用户 2026-11-30 定）。
///
/// 【它是什么】项目的原始材料仓库：`Assets/源文件/` 下按 7 大类 + 固定二层组织，
/// 第三层起用户自己建文件夹，最多 5 层。
///
/// 【不做账本】用户：「只要是在素材库的一律都算作使用」——
/// 不追踪使用状态、不建清单。重复问题交给「查重」（手动、按内容哈希比）。
///
/// 【为什么复用素材页那套壳】设计 §3.0：除第一分区外一律用「路径栏 + 卡片网格」。
/// 所以借 <c>AssetLibraryDetailPage</c>（PathBar + AssetBrowser），
/// 但**目录导航自己维护**（`_sourceRelativePath` + 层级）——
/// 素材那套两层层栈不支持任意深度。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>当前是不是停在「源文件」分区。素材页/章节卡页进入时必须关掉。</summary>
    private bool _browsingSourceFiles;

    /// <summary>当前目录，相对 <c>Assets/源文件</c>；空串 = 根。</summary>
    private string _sourceRelativePath = string.Empty;

    /// <summary>目录深度上限：**含第一层**（外部实践建议 4~5 层封顶）。</summary>
    private const int SourceFileMaxDepth = 5;

    /// <summary>
    /// 固定结构：7 大类 + 各自的固定二层（设计 §9.2 / §9.3）。
    ///
    /// 【为什么固定】用户：「二层也要固定好，真正可以自由发挥的只有层末尾」——
    /// 固定二层等于一张"该有的东西"清单，哪格是空的就说明项目还缺它。
    ///
    /// 【立绘为什么没有二层】用户：「立绘直接收录源文件，不需要二层，
    /// 因为分层其实和素材功能重复了」—— 分层结构在素材区已经有了，
    /// 源文件这边再按阶段分一遍是重复。所以立绘的文件直接放在 `立绘/` 下。
    /// </summary>
    private static readonly (string Name, string[] Children)[] SourceFileTaxonomy =
    [
        ("图像与影像", ["背景", "事件CG", "道具图", "参考图", "视频"]),
        ("立绘", []),
        ("音频", ["BGM", "环境音", "音效", "语音", "试音"]),
        ("界面与包装", ["UI", "Logo与标题", "项目ICON", "宣传与发行"]),
        ("文档与设定", ["企划与设计", "剧本", "设定", "对照表", "合同与授权"]),
        ("工程与备份", ["程序源码", "配置与数据", "字体", "插件与工具", "虚幻工程备份"]),
        ("暂存", ["收件箱"])
    ];

    /// <summary>工具自动归档的目录名（替换前的版本）。默认隐藏，见设计 §9.7。</summary>
    private const string SourceArchiveFolderName = "自动归档";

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

    /// <summary>源文件根目录。</summary>
    private string SourceFileRoot => GetProjectSourceFileFolderPath(_currentProject!);

    /// <summary>当前目录的绝对路径。</summary>
    private string SourceFileCurrentPath =>
        string.IsNullOrEmpty(_sourceRelativePath)
            ? SourceFileRoot
            : Path.Combine(SourceFileRoot, _sourceRelativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>当前目录的层级（根 = 1）。</summary>
    private int SourceFileCurrentDepth =>
        string.IsNullOrEmpty(_sourceRelativePath) ? 1 : _sourceRelativePath.Split('/').Length + 1;

    /// <summary>源文件根目录的假素材库：只是为了让路径栏和浏览器有东西可用。</summary>
    private AssetLibraryInfo BuildSourceFileLibrary(ProjectInfo project)
    {
        return new AssetLibraryInfo(
            Name: $"{project.Name} · 源文件",
            FolderName: Path.GetFileName(project.Path),
            Path: GetProjectSourceFileFolderPath(project),
            ThumbnailPath: null,
            IsPortraitPreviewEnabled: false,
            LastEditedAt: project.LastEditedAt);
    }

    /// <summary>打开源文件分区（左栏入口 → 根目录）。</summary>
    private void ShowSourceFilesPage()
    {
        if (_currentProject is null || AssetBrowserHost is null)
        {
            return;
        }

        _chapterBrowserMode = null;
        _browsingSourceFiles = true;
        _workbenchReturnPage = WorkbenchReturnPage.ChapterBrowser;
        _sourceRelativePath = string.Empty;

        ResetAssetLayerStack();
        _currentAssetCategoryKey = null;
        _isAssetCategoryLayerOpen = true;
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
        // 路径栏事件只挂一次；源文件页不走素材分类填充，所以这里自己挂。
        EnsureAssetBrowserHandlers();
        FillSourceFileFolder();

        // 源文件不导入素材：路径栏的「导入」收掉。
        UpdateAssetLibraryImportAvailability();
        PlayPageEntrance(AssetLibraryDetailPage);
    }

    /// <summary>
    /// 铺当前目录：文件夹卡在前、文件卡在后（设计 §9.8）。
    ///
    /// 第一次进根目录时会按 <see cref="SourceFileTaxonomy"/> 把固定结构补出来，
    /// 这样"哪些格子是空的"一眼可见 —— 那就是它还缺的东西。
    /// </summary>
    private void FillSourceFileFolder()
    {
        if (_currentAssetLibrary is null || AssetBrowserHost is null)
        {
            return;
        }

        EnsureSourceFileTaxonomyFolders();

        var currentPath = SourceFileCurrentPath;
        if (!Directory.Exists(currentPath))
        {
            Directory.CreateDirectory(currentPath);
        }

        SetAssetLibraryPathCore(currentPath);
        // 「上一层」在根目录禁用。
        SetAssetLibraryUpEnabled(!string.IsNullOrEmpty(_sourceRelativePath));
        AssetBrowserHost.SetCardsVisible(true);
        AssetBrowserHost.ResetScroll();

        var cards = new List<object>();

        // ---- 文件夹在前 ----
        foreach (var directory in Directory.EnumerateDirectories(currentPath)
                     .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(directory);
            if (IsSourceFolderHidden(name, IsSourceArchiveVisible))
            {
                continue;
            }

            cards.Add(CreateSourceFolderCard(name, directory));
        }

        // ---- 文件在后 ----
        foreach (var file in Directory.EnumerateFiles(currentPath)
                     .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            cards.Add(CreateSourceFileCard(file));
        }

        if (cards.Count == 0)
        {
            cards.Add(CardShell.CreateFlatCard(
                null,
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        CardShell.CreateTitle("这个目录还是空的", null, 14),
                        CardShell.CreateSubtitle("把原始件放进来，或者在这里新建文件夹")
                    }
                }));
        }

        // 新建入口放在最后一张，和项目列表的「新建项目」卡同一个套路 ——
        // 比藏进右键菜单好找。到深度上限就不出现（不是禁用，是根本不给建）。
        if (SourceFileCurrentDepth < SourceFileMaxDepth && !IsInsideArchive(currentPath))
        {
            cards.Add(CreateSourceNewFolderCard());
        }

        AssetBrowserHost.SetCards(cards, preserveScroll: false);
    }

    /// <summary>
    /// 按固定结构补目录。只建**固定的那两层**，自由层不碰。
    ///
    /// 幂等：已经存在就跳过，所以每次进分区都能安全调用。
    /// </summary>
    private void EnsureSourceFileTaxonomyFolders()
    {
        try
        {
            var root = SourceFileRoot;
            Directory.CreateDirectory(root);
            foreach (var (name, children) in SourceFileTaxonomy)
            {
                var categoryPath = Path.Combine(root, name);
                Directory.CreateDirectory(categoryPath);
                foreach (var child in children)
                {
                    Directory.CreateDirectory(Path.Combine(categoryPath, child));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppendLog(LogKind.Warning, "创建源文件目录结构失败。", error);
        }
    }

    /// <summary>这张文件夹卡要不要隐藏（自动归档默认不可见）。</summary>
    private static bool IsSourceFolderHidden(string folderName, bool showArchive)
    {
        return string.Equals(folderName, SourceArchiveFolderName, StringComparison.OrdinalIgnoreCase)
               && !showArchive;
    }

    /// <summary>自动归档是否可见（设计 §9.7：默认藏，整体设置里能打开）。</summary>
    private bool IsSourceArchiveVisible => _appSettings.ShowSourceArchive;

    /// <summary>这个路径是不是在「自动归档」里 —— 里面的东西**只读**。</summary>
    private bool IsInsideArchive(string path)
    {
        if (_currentProject is null)
        {
            return false;
        }

        var archiveRoot = GetProjectSourceArchiveRootPath(_currentProject)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(archiveRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>路径栏显示「面包屑」，但「打开文件夹」要拿真实绝对路径。</summary>
    private void SetAssetLibraryPathCore(string absolutePath)
    {
        AssetLibraryPathBar?.SetPath(BuildSourceBreadcrumb());
        AssetLibraryPathBar?.SetOpenFolderToolTip("在资源管理器中打开文件夹");
        _currentAssetLibraryPath = absolutePath;
    }

    /// <summary>面包屑：`源文件 / 音频 / BGM`（根目录只有 `源文件`）。</summary>
    private string BuildSourceBreadcrumb()
    {
        if (string.IsNullOrEmpty(_sourceRelativePath))
        {
            return "源文件";
        }

        return "源文件 / " + _sourceRelativePath.Replace("/", " / ");
    }

    /// <summary>「新建文件夹」入口卡：和项目列表的「新建项目」卡同一个形状。</summary>
    private Button CreateSourceNewFolderCard()
    {
        var content = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon
                {
                    Glyph = "\uE8F4", // 新建文件夹
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                CardShell.CreateSubtitle("新建文件夹")
            }
        };

        var card = CardShell.CreateFlatCard(null, content);
        card.HorizontalContentAlignment = HorizontalAlignment.Center;
        card.VerticalContentAlignment = VerticalAlignment.Center;
        card.Click += async (_, _) => await CreateSourceFolderAsync();
        ToolTipService.SetToolTip(card, "在当前目录新建一个文件夹");
        return card;
    }

    /// <summary>进入某个子目录。</summary>
    private void EnterSourceFolder(string folderName)    {
        var next = string.IsNullOrEmpty(_sourceRelativePath)
            ? folderName
            : $"{_sourceRelativePath}/{folderName}";

        _sourceRelativePath = next;
        // 🔎 临时诊断（2026-12-01）：确认"进目录"到底有没有生效。
        AppendLog(LogKind.Info, $"[诊断] 进入源文件目录：'{_sourceRelativePath}'（深度 {SourceFileCurrentDepth}）");
        FillSourceFileFolder();
    }

    /// <summary>返回上一级；已在根目录时回项目概览。</summary>
    private void LeaveSourceFolderOrPage()
    {
        // 🔎 临时诊断（2026-12-01，定位"每一层返回都跳详情页"）：定完就删。
        AppendLog(
            LogKind.Info,
            $"[诊断] 源文件返回：browsing={_browsingSourceFiles} 相对路径='{_sourceRelativePath}' 深度={SourceFileCurrentDepth}");

        if (string.IsNullOrEmpty(_sourceRelativePath))
        {
            _browsingSourceFiles = false;
            // 左栏选中项要跟着换：否则页面上是项目概览、左栏还高亮着「源文件」，
            // 再点「源文件」也不会触发 SelectionChanged（已经是选中态）——
            // 看起来就像"点了没反应"（2026-12-01 用户报返回异常时一并修）。
            SelectShellNavigationItemByModule(ToolboxModuleKey.Workbench);
            if (_currentProject is not null)
            {
                ShowProjectDetailPage(_projectWorkspaceService.ReadProjectInfo(_currentProject.Path));
            }

            return;
        }

        var slash = _sourceRelativePath.LastIndexOf('/');
        _sourceRelativePath = slash < 0 ? string.Empty : _sourceRelativePath[..slash];
        FillSourceFileFolder();
    }

    /// <summary>文件夹卡：图标 + 名字 + 内含项数（只数当前层，避免大目录卡顿）。</summary>
    private Button CreateSourceFolderCard(string name, string directoryPath)
    {
        var childCount = 0;
        try
        {
            childCount = Directory.EnumerateFileSystemEntries(directoryPath).Count();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 目录读不了：数量显示 0，不打断整张网格。
        }

        var content = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 48, 0),
            Children =
            {
                CardShell.CreateTitle(name, null, 14),
                CardShell.CreateSubtitle(childCount == 0 ? "空" : $"{childCount} 项")
            }
        };
        content.Children.Add(text);
        content.Children.Add(new FontIcon
        {
            Glyph = "\uE8B7", // 文件夹
            FontSize = 14,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var card = CardShell.CreateFlatCard(directoryPath, content);
        // 和文件卡同一个道理：内容要撑满，右上角那块才是卡片右上角。
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        card.Click += (_, _) => EnterSourceFolder(name);

        // 自动归档里的目录同样只读：能进、能定位，不能改名/移动/删除/新建。
        card.ContextFlyout = IsInsideArchive(directoryPath)
            ? GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => EnterSourceFolder(name)),
                GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(directoryPath)))
            : GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => EnterSourceFolder(name)),
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await CreateSourceFolderAsync(name)),
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameSourceFolderAsync(name, directoryPath)),
                GridViewItemFactory.CreateMenuItem("移动到…", async (_, _) => await MoveSourceEntryAsync(directoryPath, isDirectory: true)),
                GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(directoryPath)),
                GridViewItemFactory.CreateMenuItem("删除文件夹", async (_, _) => await DeleteSourceFolderAsync(name, directoryPath)));

        ToolTipService.SetToolTip(card, directoryPath);
        return card;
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

        // 自动归档里的文件**只读**（设计 §9.7）：只给「打开 / 在资源管理器里显示」。
        card.ContextFlyout = IsInsideArchive(path)
            ? GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", async (_, _) => await OpenSourceFileAsync(path)),
                GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(path)))
            : GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", async (_, _) => await OpenSourceFileAsync(path)),
                GridViewItemFactory.CreateMenuItem("移动到…", async (_, _) => await MoveSourceEntryAsync(path, isDirectory: false)),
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

    // ---------------- 移动到…（设计 §9.8） ----------------

    /// <summary>
    /// 把文件或文件夹移到源文件区里的另一个目录。
    ///
    /// 【为什么不用素材那边那套「移动素材」】那个是**重排顺序**：拖动改位置 →
    /// 重新编号 → 同步剧情索引。源文件没有编号、不进剧情，要的是真·移动目录。
    ///
    /// 【目标怎么选】用现成的选择弹窗，列出源文件区里所有目录（相对路径）。
    /// 隐藏目录（自动归档）不在候选里 —— 它是只读的，不该往里放东西。
    /// </summary>
    private async Task MoveSourceEntryAsync(string entryPath, bool isDirectory)
    {
        if (_currentProject is null)
        {
            return;
        }

        var name = Path.GetFileName(entryPath.TrimEnd(Path.DirectorySeparatorChar));
        var candidates = CollectSourceFolderChoices(entryPath, isDirectory);
        if (candidates.Count == 0)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "没有可移动到的目录", "先在源文件区里新建几个文件夹。");
            return;
        }

        var selected = await _dialogService.SelectAsync(new SelectionDialogRequest<string>(
            $"移动到…：{name}",
            isDirectory ? "选一个目标文件夹（不能是它自己或它的子目录）。" : "选一个目标文件夹。",
            candidates
                .Select(relative => new SelectionDialogItem<string>(relative, relative))
                .ToList(),
            "移动",
            "取消",
            460,
            380));
        if (selected is null)
        {
            return;
        }

        try
        {
            var targetDirectory = string.IsNullOrEmpty(selected)
                ? SourceFileRoot
                : Path.Combine(SourceFileRoot, selected.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(targetDirectory);

            var targetPath = Path.Combine(targetDirectory, name);
            if (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "目标里已有同名项", name);
                return;
            }

            if (isDirectory)
            {
                Directory.Move(entryPath, targetPath);
            }
            else
            {
                File.Move(entryPath, targetPath);
            }

            FillSourceFileFolder();
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已移动",
                string.IsNullOrEmpty(selected) ? $"源文件/{name}" : $"源文件/{selected}/{name}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "移动失败", "详情已写入 Log。", error, "移动源文件失败");
        }
    }

    /// <summary>
    /// 收集可作为移动目标的目录（相对 <c>源文件</c> 的路径，空串 = 根）。
    ///
    /// 排除两类：隐藏目录（自动归档），以及被移动的文件夹自己 + 它的子目录
    /// （移到自己里面等于丢文件）。
    /// </summary>
    private List<string> CollectSourceFolderChoices(string? movingPath, bool isDirectory)
    {
        var choices = new List<string> { string.Empty };
        var root = SourceFileRoot;
        if (!Directory.Exists(root))
        {
            return choices;
        }

        var movingFull = string.IsNullOrWhiteSpace(movingPath)
            ? null
            : Path.GetFullPath(movingPath).TrimEnd(Path.DirectorySeparatorChar);

        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var relative = Path.GetRelativePath(root, directory).Replace(Path.DirectorySeparatorChar, '/');

            // 隐藏目录及其子孙都不进候选。
            if (relative.Split('/').Any(part => IsSourceFolderHidden(part, IsSourceArchiveVisible)))
            {
                continue;
            }

            // 被移动的文件夹自己 + 它的子目录：不能选。
            if (isDirectory && movingFull is not null)
            {
                var full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
                if (string.Equals(full, movingFull, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(movingFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            choices.Add(relative);
        }

        return choices;
    }

    // ---------------- 查重（设计 §9.6） ----------------

    /// <summary>源文件区 ↔ 素材区 的重复检测。手动触发，不记忆结果。</summary>
    private async Task RunSourceDuplicateScanAsync()
    {
        if (_currentProject is null)
        {
            return;
        }

        _sourceDuplicateScanService ??= new SourceDuplicateScanService();

        ShowGlobalProgress("正在查重", "按大小分组后逐组比 SHA-256");
        IReadOnlyList<DuplicateGroup> groups;
        try
        {
            var progress = new Progress<DuplicateScanProgress>(update =>
                UpdateGlobalProgress(update.Message, update.Percent));
            groups = await _sourceDuplicateScanService.ScanAsync(
                _currentProject.Path,
                progress,
                GetGlobalProgressCancellationToken());
        }
        catch (OperationCanceledException)
        {
            CompleteGlobalProgress("查重已取消");
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CompleteGlobalProgress("查重失败", error.Message);
            ShowFloatingTip(InfoBarSeverity.Error, "查重失败", "详情已写入 Log。", error, "源文件查重失败");
            return;
        }

        CompleteGlobalProgress(
            groups.Count == 0 ? "没有发现重复" : $"发现 {groups.Count} 组重复",
            groups.Count == 0 ? null : "按大小从大到小排列");
        await HideGlobalProgressAfterDelayAsync(600);

        if (groups.Count == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "没有发现重复",
                "源文件区和素材区没有内容相同的文件。");
            return;
        }

        await ShowDuplicateGroupsAsync(groups);
    }

    /// <summary>
    /// 结果弹窗：一组一块，显示两边路径，两个动作。
    ///
    /// 【为什么不记忆"已处理"】设计 §9.6：下次再查还会列出来 ——
    /// 没有状态就没有漂移。
    /// </summary>
    private async Task ShowDuplicateGroupsAsync(IReadOnlyList<DuplicateGroup> groups)
    {
        var panel = new StackPanel { Spacing = 10, MinWidth = 560 };

        panel.Children.Add(new TextBlock
        {
            Opacity = 0.75,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = $"共 {groups.Count} 组内容相同。删掉源文件区那份不影响素材区；"
                   + "删完这次结果就过期了，要复查再点一次「查重」。"
        });

        foreach (var group in groups)
        {
            var card = new Border
            {
                Background = TryFindThemeBrush("LayerFillColorDefaultBrush"),
                BorderBrush = TryFindThemeBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12)
            };

            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock
            {
                Text = $"{FileSystemUtility.FormatFileSize(group.Size)} · {group.Files.Count} 份",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });

            foreach (var entry in group.Files)
            {
                body.Children.Add(new TextBlock
                {
                    Text = $"{(entry.IsSourceSide ? "源文件" : "素材区")}：{entry.RelativePath}",
                    FontSize = 12,
                    Opacity = 0.8,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(0, 4, 0, 0)
            };

            var revealButton = new Button { Content = "两边都打开" };
            revealButton.Click += (_, _) => RevealDuplicateGroup(group);
            actions.Children.Add(revealButton);

            var sourceEntry = group.Files.FirstOrDefault(entry => entry.IsSourceSide);
            if (sourceEntry is not null)
            {
                var deleteButton = new Button { Content = "删除源文件这份" };
                deleteButton.Click += async (_, _) =>
                {
                    var confirmed = await ShowDeleteConfirmDialogAsync(
                        "删除源文件这份",
                        $"确定删除吗？\n\n{sourceEntry.RelativePath}\n\n"
                        + "素材区那份不受影响。");
                    if (!confirmed)
                    {
                        return;
                    }

                    try
                    {
                        File.Delete(sourceEntry.FullPath);
                        FillSourceFileFolder();
                        ShowFloatingTip(InfoBarSeverity.Success, "已删除源文件那份", Path.GetFileName(sourceEntry.FullPath));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        ShowFloatingTip(InfoBarSeverity.Error, "删除失败", "详情已写入 Log。", error, "查重删除失败");
                    }
                };
                actions.Children.Add(deleteButton);
            }

            body.Children.Add(actions);
            card.Child = body;
            panel.Children.Add(card);
        }

        await Controls.ToolboxDialog.ShowAsync(
            RootGrid.XamlRoot,
            "查重结果",
            new ScrollViewer
            {
                Content = panel,
                MaxHeight = 520,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            "关闭",
            string.Empty);
    }

    /// <summary>把这一组的文件都在资源管理器里选中（一次只会弹出一个窗口）。</summary>
    private void RevealDuplicateGroup(DuplicateGroup group)
    {
        foreach (var entry in group.Files)
        {
            RevealInExplorer(entry.FullPath);
        }
    }

    /// <summary>查重服务（懒建，只有真的点「查重」才 new）。</summary>
    private SourceDuplicateScanService? _sourceDuplicateScanService;

    /// <summary>
    /// 按 key 顺序找一个主题画刷，取不到返回 null。
    ///
    /// 【为什么不用索引器】主题画刷是按 XamlRoot 分发的，Application 级字典里
    /// 不一定有；直接索引会运行期抛 KeyNotFound，而不是给个 null 让你兜底。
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

    /// <summary>重铺当前目录（改名/删除之后）。</summary>
    private void RefreshCurrentSourceFileFolder()
    {
        if (_browsingSourceFiles)
        {
            FillSourceFileFolder();
        }
    }

    // ---------------- 文件夹操作（设计 §9.8） ----------------

    /// <summary>
    /// 新建文件夹。
    ///
    /// 深度上限按 <see cref="SourceFileMaxDepth"/>（含第一层）：到了上限就**不让建**，
    /// 并说明原因 —— 那份 9 层深的网盘目录就是没有上限的下场。
    /// </summary>
    private async Task CreateSourceFolderAsync(string? parentFolderName = null)
    {
        if (_currentProject is null)
        {
            return;
        }

        // 从某张文件夹卡的右键进来时，父目录是那张卡；否则是当前目录。
        var parentPath = parentFolderName is null
            ? SourceFileCurrentPath
            : Path.Combine(SourceFileCurrentPath, parentFolderName);

        var parentDepth = parentFolderName is null
            ? SourceFileCurrentDepth
            : SourceFileCurrentDepth + 1;

        if (parentDepth >= SourceFileMaxDepth)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "目录太深了",
                $"最多 {SourceFileMaxDepth} 层（含「源文件」这一层）。再深的目录找东西反而更慢。");
            return;
        }

        var name = await _dialogService.PromptTextAsync(new TextInputDialogRequest(
            "新建文件夹",
            "文件夹名",
            string.Empty,
            "例如：2026-03-28 补录"));
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (!ValidateCardName(name, "文件夹名"))
        {
            return;
        }

        try
        {
            var target = Path.Combine(parentPath, name.Trim());
            if (Directory.Exists(target))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "同名文件夹已存在", name.Trim());
                return;
            }

            Directory.CreateDirectory(target);
            FillSourceFileFolder();
            ShowFloatingTip(InfoBarSeverity.Success, "文件夹已创建", name.Trim());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "新建文件夹失败", "详情已写入 Log。", error, "新建源文件文件夹失败");
        }
    }

    /// <summary>重命名文件夹。整个目录跟着改名，里面的东西不动。</summary>
    private async Task RenameSourceFolderAsync(string name, string directoryPath)
    {
        var input = await _dialogService.PromptTextAsync(new TextInputDialogRequest(
            "重命名文件夹",
            $"当前名称：{name}",
            name));
        if (string.IsNullOrWhiteSpace(input) || string.Equals(input.Trim(), name, StringComparison.Ordinal))
        {
            return;
        }

        if (!ValidateCardName(input, "文件夹名"))
        {
            return;
        }

        try
        {
            var parent = Path.GetDirectoryName(directoryPath)!;
            var target = Path.Combine(parent, input.Trim());
            if (Directory.Exists(target))
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "同名文件夹已存在", input.Trim());
                return;
            }

            Directory.Move(directoryPath, target);
            FillSourceFileFolder();
            ShowFloatingTip(InfoBarSeverity.Success, "已重命名", input.Trim());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "重命名失败", "详情已写入 Log。", error, "重命名源文件文件夹失败");
        }
    }

    /// <summary>
    /// 删除文件夹（连带里面的东西）。确认框里写明**有多少项**，
    /// 不然「删除文件夹」这四个字看着像只删空目录。
    /// </summary>
    private async Task DeleteSourceFolderAsync(string name, string directoryPath)
    {
        var itemCount = 0;
        try
        {
            itemCount = Directory.EnumerateFileSystemEntries(directoryPath, "*", SearchOption.AllDirectories).Count();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 数不出来就按 0 报，确认框里少一个数字不影响判断。
        }

        var confirmed = await ShowDeleteConfirmDialogAsync(
            "删除文件夹",
            $"确定删除「{name}」吗？\n\n"
            + $"这里面有 {itemCount} 个文件/子目录，会**一起删掉**，不可撤销。");
        if (!confirmed)
        {
            return;
        }

        try
        {
            Directory.Delete(directoryPath, recursive: true);
            FillSourceFileFolder();
            ShowFloatingTip(InfoBarSeverity.Success, "文件夹已删除", name);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "删除失败", "详情已写入 Log。", error, "删除源文件文件夹失败");
        }
    }

}
