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
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;

namespace GalExcleTools.Controls;

/// <summary>
/// 源文件区的独立浏览视图：**路径栏 + 卡片网格**，不依赖主窗口。
///
/// 【为什么单独做一个】用户 2026-12-01：「我的想法每一分区都能独立拆出来，
/// 正好可以让代码从 main 里脱离」。第一步把分类表搬走（Services/SourceFileTaxonomy），
/// 第二步把卡片外观搬走（Views/SourceCardFactory），这一步把"浏览"搬走。
///
/// 【它是什么范围】只管**看**：进目录、回上一级、返回、在资源管理器定位、打开文件。
/// 重命名 / 删除 / 导入 / 多选 / 移动仍然留在主窗口 ——
/// 那些要改盘上的东西，和主窗口的提示、进度条、确认框是一套的，等这个视图站稳了再搬。
///
/// 【打开文件走系统关联】主窗口那边图片会开内置预览器；独立窗口先不复制那套
/// （预览器本身也是 MainWindow 的一部分），用系统默认程序打开。
/// </summary>
public sealed partial class SourceBrowserView : UserControl
{
    /// <summary>源文件根目录名（相对 <c>Assets/</c>）。</summary>
    private const string SourceRootFolderName = "源文件";

    /// <summary>工具自动归档的目录名，默认不显示（设计 §9.7）。</summary>
    private const string ArchiveFolderName = "自动归档";

    /// <summary>进游戏 / 不进游戏的两个颜色（和主窗口、工厂同一套）。</summary>
    private static Windows.UI.Color FeedsGameColor => SourceCardFactory.FeedsGameColor;

    private static Windows.UI.Color NoGameColor => SourceCardFactory.NoGameColor;

    private readonly Stack<string> _backStack = new();
    private readonly HashSet<string> _selection = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CardBadge> _badges = new(StringComparer.OrdinalIgnoreCase);
    private bool _isMarqueeSelecting;
    private bool _marqueeHandlersAttached;
    private string _sourceRoot = string.Empty;
    private string _projectRoot = string.Empty;
    private string _relativePath = string.Empty;

    /// <summary>选中态的角标文字（用户指定的字面）。</summary>
    private const string SelectedBadgeText = "• 已选中";

    /// <summary>删除动作卡的红。</summary>
    private static readonly Windows.UI.Color DeleteAccent =
        ColorUtility.ParseColor("#E15C5C", Microsoft.UI.Colors.IndianRed);

    /// <summary>移动动作卡的蓝。</summary>
    private static readonly Windows.UI.Color MoveAccent =
        ColorUtility.ParseColor("#5B8DEF", Microsoft.UI.Colors.CornflowerBlue);

    /// <summary>一张卡的角标状态：默认文字 + 默认颜色 + 文件夹那个可被顶掉的图标。</summary>
    private sealed record CardBadge(
        TextBlock Block,
        string NormalText,
        Windows.UI.Color NormalColor,
        FontIcon? Icon = null);

    public SourceBrowserView()
    {
        InitializeComponent();

        BrowserPathBar.BackRequested += (_, _) => GoBack();
        BrowserPathBar.UpRequested += (_, _) => GoUp();
        BrowserPathBar.OpenFolderRequested += (_, _) => RevealCurrent();
        // 这个视图不提供图集入口（那是素材区立绘层的事），
        // 也不用对话框导入（拖进来就行）。
        BrowserPathBar.SetAtlasVisible(false);
        BrowserPathBar.SetImportVisible(false);
        BrowserPathBar.FindDuplicateRequested += async (_, _) => await RunDuplicateScanAsync();
        BrowserPathBar.SetFindDuplicateVisible(true);

        WireDrop();
        EnsureMarqueeHandlers();
        RegisterEscapeAccelerator();

        // 和主窗口同一条做法：外框由外面那层 Border 提供，PathBar 自己关掉描边/底色/内边距。
        BrowserPathBar.SetChromeVisible(false);

        // 布局探针：首次真正排版完记录一次，和 Fill 之后那次对照。
        Loaded += (_, _) => LogLayoutProbe("Loaded");

        PreviewCloseButton.Click += (_, _) => ClosePreview();
        PreviewPrevButton.Click += (_, _) => ShowPreviewAt(_previewIndex - 1);
        PreviewNextButton.Click += (_, _) => ShowPreviewAt(_previewIndex + 1);
        // 点图片本身也关：看图时手不用离开画面。
        PreviewImage.Tapped += (_, _) => ClosePreview();
    }

    // ---------------- 拖入导入 ----------------

    /// <summary>导入服务（懒建，只有真的拖了才 new）。</summary>
    private SourceImportService? _importService;

    private void WireDrop()
    {
        var host = BrowserHost.CardsHost;
        if (host is null)
        {
            return;
        }

        host.AllowDrop = true;
        host.DragOver += CardsHost_DragOver;
        host.Drop += CardsHost_Drop;
    }

    /// <summary>自动归档是只读区（设计 §9.7）：不接受拖入。</summary>
    private bool CanAcceptDrop() =>
        !string.IsNullOrEmpty(_sourceRoot) && !IsInsideArchive(_relativePath);

    private void CardsHost_DragOver(object sender, DragEventArgs e)
    {
        if (!CanAcceptDrop() || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "导入到这里";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void CardsHost_Drop(object sender, DragEventArgs e)
    {
        if (!CanAcceptDrop() || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items
                .Select(item => item.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path)
                               && (File.Exists(path) || Directory.Exists(path)))
                .ToList();
            if (paths.Count == 0)
            {
                return;
            }

            _importService ??= new SourceImportService();
            var plan = await _importService.PrepareImportAsync(paths);
            await _importService.ImportAsync(CurrentPath, plan);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 导入失败（被占用 / 没权限）：保持原样，不打断浏览。
        }
        finally
        {
            deferral.Complete();
            Fill();
        }
    }

    /// <summary>当前停在哪（绝对路径）。</summary>
    public string CurrentPath => string.IsNullOrEmpty(_relativePath)
        ? _sourceRoot
        : Path.Combine(_sourceRoot, _relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>指向某个项目。传项目根目录，不是 <c>Assets/源文件</c>。</summary>
    public void Load(string projectRootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRootPath);

        _sourceRoot = Path.Combine(
            projectRootPath,
            WorkspacePathUtility.AssetsFolderNamePublic,
            SourceRootFolderName);
        _projectRoot = projectRootPath;
        _relativePath = string.Empty;
        _backStack.Clear();

        EnsureCategoryFolders();
        Fill();
    }

    /// <summary>原地刷新（外部删了/加了东西之后调）。</summary>
    public void Reload() => Fill();

    // ---------------- 给"内嵌"用的对外接口 ----------------
    //
    // 内嵌进主窗口时，顶部那条共用路径栏（带素材库 ⚙ 和「在新窗口打开」）才是主角，
    // 这个视图自己的路径栏要收起来，导航交给外面转发过来。

    /// <summary>
    /// 内嵌时传 false，收掉自带的路径栏。
    ///
    /// ⚠️ 要连外层那个 <c>PathBarChrome</c> Border 一起收 ——
    /// 只收 PathBar 控件的话，Border 还留在那儿，就是路径栏底下多出来的一条横线
    /// （2026-12-01 用户截图）。
    /// </summary>
    public void SetPathBarVisible(bool visible)
    {
        var state = visible ? Visibility.Visible : Visibility.Collapsed;
        PathBarChrome.Visibility = state;
        BrowserPathBar.Visibility = state;
    }

    /// <summary>能不能回上一级（根目录时 false）。</summary>
    public bool CanGoUp => !string.IsNullOrEmpty(_relativePath);

    /// <summary>能不能「返回」本区第一层。</summary>
    public bool CanGoBack => _backStack.Count > 0;

    /// <summary>面包屑文字：`源文件 / 音频 / 语音`。</summary>
    public string Breadcrumb => BuildBreadcrumb();

    /// <summary>导航状态变了（外面据此刷它那条路径栏）。</summary>
    public event EventHandler? NavigationChanged;

    public void GoBackExternal() => GoBack();

    public void GoUpExternal() => GoUp();

    public void RevealCurrentExternal() => RevealCurrent();

    // ---------------- 导航 ----------------

    private void EnterFolder(string name)
    {
        _backStack.Push(_relativePath);
        _relativePath = string.IsNullOrEmpty(_relativePath) ? name : $"{_relativePath}/{name}";
        Fill();
        // 前进一层：整片内容从右侧滑入。必须放在填充**之后** ——
        // 填充前播的话动画跑的是上一层的旧卡片（和素材区同一条规矩）。
        PlayLayerSlide(forward: true);
    }

    private void GoUp()
    {
        if (string.IsNullOrEmpty(_relativePath))
        {
            return;
        }

        var index = _relativePath.LastIndexOf('/');
        _relativePath = index < 0 ? string.Empty : _relativePath[..index];
        Fill();
        // 后退：从左侧滑入（全项目统一：前进从右、后退从左）。
        PlayLayerSlide(forward: false);
    }

    private void GoBack()
    {
        if (_backStack.Count == 0)
        {
            return;
        }

        _relativePath = _backStack.Pop();
        Fill();
        PlayLayerSlide(forward: false);
    }

    /// <summary>
    /// 层切换动画：28px 横滑 + 淡入，220ms。
    ///
    /// 【为什么复制一份】原来是 `MainWindow.PlayLayerSlide`，那是 MainWindow 的私有方法。
    /// 这个视图要能独立开窗，不能反过来依赖主窗口 —— 而动画参数必须和全项目一致
    /// （素材区、角色详情、影音详情都是这一套），所以照搬同一组数值。
    /// </summary>
    private void PlayLayerSlide(bool forward)
    {
        if (BrowserHost.Visibility != Visibility.Visible)
        {
            return;
        }

        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(BrowserHost);
        var compositor = visual.Compositor;

        var easing = compositor.CreateCubicBezierEasingFunction(
            new System.Numerics.Vector2(0.1f, 0.9f),
            new System.Numerics.Vector2(0.2f, 1f));

        visual.Offset = new System.Numerics.Vector3(forward ? 28f : -28f, 0f, 0f);
        visual.Opacity = 0.82f;

        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(1f, System.Numerics.Vector3.Zero, easing);
        slide.Duration = TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Offset", slide);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, 1f, easing);
        fade.Duration = TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Opacity", fade);
    }

    private void RevealCurrent()
    {
        var path = CurrentPath;
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\""));
        }
        catch (Exception)
        {
            // 打不开资源管理器不值得弹框。
        }
    }

    /// <summary>图片走内置预览，其余交给系统关联程序。</summary>
    private void OpenEntry(string path)
    {
        if (IsImage(path))
        {
            OpenPreview(path);
            return;
        }

        OpenFile(path);
    }

    private static void OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // 没有关联程序时静默失败 —— 用户看到的就是"双击没反应"。
        }
    }

    // ---------------- 内置图片预览 ----------------

    private static readonly string[] ImageExtensions =
    [
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff"
    ];

    private readonly List<string> _previewImages = new();
    private int _previewIndex = -1;

    private static bool IsImage(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>打开预览：把**当前目录**里的图片收成一个序列，左右就能翻。</summary>
    private void OpenPreview(string path)
    {
        _previewImages.Clear();
        try
        {
            _previewImages.AddRange(Directory
                .EnumerateFiles(CurrentPath)
                .Where(IsImage)
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 枚举失败就只预览这一张。
        }

        _previewIndex = _previewImages.FindIndex(
            file => string.Equals(file, path, StringComparison.OrdinalIgnoreCase));
        if (_previewIndex < 0)
        {
            _previewImages.Add(path);
            _previewIndex = _previewImages.Count - 1;
        }

        ShowPreviewAt(_previewIndex);
        PreviewOverlay.Visibility = Visibility.Visible;
    }

    private void ShowPreviewAt(int index)
    {
        if (_previewImages.Count == 0)
        {
            return;
        }

        // 环形切换：上一张从第一张往回走会跳到最后一张。
        _previewIndex = ((index % _previewImages.Count) + _previewImages.Count) % _previewImages.Count;
        var path = _previewImages[_previewIndex];

        try
        {
            PreviewImage.Source = new BitmapImage(
                new Uri("file:///" + path.Replace('\\', '/')));
        }
        catch (Exception)
        {
            // 图坏了就留空，别让预览层崩掉。
            PreviewImage.Source = null;
        }

        PreviewTitle.Text = $"{Path.GetFileName(path)}　（{_previewIndex + 1}/{_previewImages.Count}）";
        PreviewPrevButton.IsEnabled = _previewImages.Count > 1;
        PreviewNextButton.IsEnabled = _previewImages.Count > 1;
    }

    private bool ClosePreview()
    {
        if (PreviewOverlay.Visibility != Visibility.Visible)
        {
            return false;
        }

        PreviewOverlay.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        return true;
    }

    // ---------------- 填充 ----------------

    /// <summary>
    /// 第一次进来时把九大类 + 固定二层补出来（和主窗口同一个口径：
    /// 固定结构等于一张"该有的东西"清单，哪格是空的就说明项目还缺它）。
    /// </summary>
    private void EnsureCategoryFolders()
    {
        if (string.IsNullOrEmpty(_sourceRoot))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_sourceRoot);
            foreach (var (name, _, children) in SourceFileTaxonomy.All)
            {
                var categoryPath = Path.Combine(_sourceRoot, name);
                Directory.CreateDirectory(categoryPath);
                foreach (var (child, _) in children)
                {
                    Directory.CreateDirectory(Path.Combine(categoryPath, child));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 建不出来就算了：下面 Fill 会按实际存在的目录画。
        }
    }

    private void Fill()
    {
        if (string.IsNullOrEmpty(_sourceRoot))
        {
            return;
        }

        var currentPath = CurrentPath;
        try
        {
            Directory.CreateDirectory(currentPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        BrowserPathBar.SetPath(BuildBreadcrumb());
        BrowserPathBar.SetUpEnabled(!string.IsNullOrEmpty(_relativePath));
        // 「返回」回本区第一层，已经在第一层就置灰。
        BrowserPathBar.SetBackEnabled(!string.IsNullOrEmpty(_relativePath));

        var cards = new List<object>();
        _badges.Clear();

        // 重铺 = 卡片对象全换新，旧角标引用没意义了。
        // 选中**不清空**（重铺可能只是"选中变了要重排动作卡"），
        // 但要把已经不存在的路径剔掉（刚才删了 / 改名了）。
        _selection.RemoveWhere(path => !File.Exists(path) && !Directory.Exists(path));

        var readOnly = IsInsideArchive(_relativePath);

        // 用户 2026-12-01：「可选动作就作为扁框出现在前面，此时隐藏新建文件夹」。
        if (!readOnly)
        {
            if (_selection.Count > 0)
            {
                cards.Add(CreateSelectionActionCard(
                    "删除",
                    $"删除选中的 {_selection.Count} 项",
                    DeleteAccent,
                    DeleteSelectedAsync));
                cards.Add(CreateSelectionActionCard(
                    "移动",
                    $"移动选中的 {_selection.Count} 项",
                    MoveAccent,
                    MoveSelectedAsync));
            }
            else
            {
                cards.Add(CreateNewFolderCard());
            }
        }

        try
        {
            foreach (var directory in Directory
                         .EnumerateDirectories(currentPath)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(directory);
                if (string.IsNullOrEmpty(name) || name == ArchiveFolderName)
                {
                    continue;
                }

                cards.Add(CreateFolderCard(name));
            }

            foreach (var file in Directory
                         .EnumerateFiles(currentPath)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                cards.Add(CreateFileCard(file));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 目录读不了：已经攒下的照画。
        }

        // 换目录不保留滚动位置（上一个目录滚到一半，进新目录会落在半空）。
        BrowserHost.SetCards(cards, preserveScroll: false);
        ApplySelectionVisual();

        // 内嵌时外面那条路径栏要跟着更新（面包屑 + ←/↑ 的可用状态）。
        NavigationChanged?.Invoke(this, EventArgs.Empty);
        LogLayoutProbe("Fill");
    }

    /// <summary>
    /// 临时布局探针（2026-12-01）：定位"独立窗口从层级返回后路径栏塌掉、
    /// 文字和卡片叠一起"。把路径栏和卡片区的实际尺寸打进 Log，多测几轮就能看出
    /// 是 Visibility 被改、Style 被清、还是行高算成 0。问题确认后删掉。
    /// </summary>
    private void LogLayoutProbe(string stage)
    {
        var chrome = BrowserPathBar.Content as Border;
        var rootHeight = XamlRoot?.Content is FrameworkElement root
            ? $"{root.ActualHeight:0.#}"
            : "n/a";

        // 卡片区相对整个视图的起点 —— 路径栏要是和卡片重叠，这个值会明显小于 bar.H。
        var hostTop = "n/a";
        try
        {
            var y = BrowserHost.TransformToVisual(this)
                .TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            hostTop = $"{y:0.#}";
        }
        catch (InvalidOperationException)
        {
            // 还没进可视化树，取不到。
        }

        ToolboxLog.Info(
            $"[源文件视图#{GetHashCode():X8}] {stage}"
            + $" bar.Vis={BrowserPathBar.Visibility}"
            + $" bar.H={BrowserPathBar.ActualHeight:0.#}"
            + $" bar.W={BrowserPathBar.ActualWidth:0.#}"
            + $" bar.Ds={BrowserPathBar.DesiredSize.Height:0.#}"
            + $" chrome.Vis={(chrome?.Visibility.ToString() ?? "n/a")}"
            + $" chrome.H={(chrome?.Height is double h ? h.ToString("0.#") : "n/a")}"
            + $" chrome.Pad={(chrome is null ? "n/a" : $"{chrome.Padding.Top:0.#}")}"
            + $" chrome.Style={(chrome?.Style is null ? "null" : "set")}"
            + $" host.Top={hostTop}"
            + $" host.H={BrowserHost.ActualHeight:0.#}"
            + $" root.H={rootHeight}"
            + $" rel='{_relativePath}'");
    }

    private Button CreateFolderCard(string name)
    {
        var directoryPath = Path.Combine(CurrentPath, name);
        var relative = string.IsNullOrEmpty(_relativePath) ? name : $"{_relativePath}/{name}";
        var summary = SourceCardFactory.BuildFolderSummary(directoryPath);
        var visuals = SourceCardFactory.CreateFolderContent(
            name,
            summary,
            GetFolderNameColor(name),
            // 只有根目录那层是大类，才需要按二层比例渐变；二层和自建层保持单色。
            string.IsNullOrEmpty(_relativePath) ? SourceCardFactory.CreateTitleBrush(name) : null,
            SourceCardFactory.GetFormatColor(string.Empty));

        // 三种权限，从紧到松（和主窗口同一套口径）：
        //   · 自动归档里 → 只读（设计 §9.7）
        //   · 固定的第一/二层 → 锁死骨架：不能改名/删除，但能往里新建
        //   · 用户自建的层 → 全都能
        var inArchive = IsInsideArchive(relative);
        var locked = IsLockedFolder(relative);

        var card = visuals.Card;
        card.Tag = directoryPath;

        // 固定层和只读区不参与多选：骨架不该被批量删除。
        if (!locked && !inArchive)
        {
            _badges[directoryPath] = new CardBadge(
                visuals.Badge,
                visuals.BadgeText,
                visuals.AccentColor,
                visuals.FolderIcon);
        }

        card.Click += (_, _) =>
        {
            if (TryHandleSelectionClick(directoryPath))
            {
                return;
            }

            EnterFolder(name);
        };

        var openItem = GridViewItemFactory.CreateMenuItem("打开", (_, _) => EnterFolder(name));
        var revealItem = GridViewItemFactory.CreateMenuItem(
            "在资源管理器里显示",
            (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directoryPath}\"")));

        if (inArchive)
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(openItem, revealItem);
        }
        else if (locked)
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                openItem,
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await NewFolderAsync()),
                revealItem);
        }
        else
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                openItem,
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await NewFolderAsync()),
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameFolderAsync(name, relative, directoryPath)),
                GridViewItemFactory.CreateMenuItem("移动到…", async (_, _) => await MoveEntryAsync(directoryPath, name, isDirectory: true)),
                GridViewItemFactory.CreateMenuItem("删除文件夹", async (_, _) => await DeleteFolderAsync(name, directoryPath)),
                revealItem);
        }

        // 悬停只给名字：完整路径一悬停就糊住半屏。
        ToolTipService.SetToolTip(card, name);
        return card;
    }

    private Button CreateFileCard(string path)
    {
        var visuals = SourceCardFactory.CreateFileContent(path);
        var card = visuals.Card;
        _badges[path] = new CardBadge(visuals.Badge, visuals.BadgeText, visuals.AccentColor);
        card.Click += (_, _) =>
        {
            if (TryHandleSelectionClick(path))
            {
                return;
            }

            OpenEntry(path);
        };
        card.ContextFlyout = GridViewItemFactory.CreateMenu(
            GridViewItemFactory.CreateMenuItem("打开", (_, _) => OpenEntry(path)),
            GridViewItemFactory.CreateMenuItem("移动到…", async (_, _) => await MoveEntryAsync(path, Path.GetFileName(path), isDirectory: false)),
            GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => Process.Start(
                new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))));

        ToolTipService.SetToolTip(card, Path.GetFileName(path));
        return card;
    }

    /// <summary>「新建文件夹」入口卡：排在所有卡最前（用户：「和电脑默认的也一样」）。</summary>
    private Button CreateNewFolderCard()
    {
        var visuals = SourceCardFactory.CreateFolderContent(
            "新建文件夹",
            "在当前目录建一个子文件夹",
            default,
            null,
            SourceCardFactory.GetFormatColor(string.Empty));

        // 建新文件夹不需要"格式"角标，也不该显示文件夹图标（它本身不是目录）。
        visuals.Badge.Visibility = Visibility.Collapsed;
        if (visuals.FolderIcon is not null)
        {
            visuals.FolderIcon.Visibility = Visibility.Collapsed;
        }

        var card = visuals.Card;
        card.Click += async (_, _) => await NewFolderAsync();
        return card;
    }

    // ---------------- 写操作（新建 / 重命名 / 删除） ----------------

    /// <summary>
    /// 一个最小的单行输入框。不走 <c>WinUiDialogService</c> ——
    /// 那个要 UiSoundService、音频压低回调、日志回调一整套依赖，
    /// 这个视图目前只需要"给个名字"。
    /// </summary>
    private async Task<string?> PromptAsync(string title, string message, string initial)
    {
        var box = new TextBox
        {
            Text = initial,
            MinWidth = 320
        };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(box);

        var result = await ToolboxDialog.ShowWithResultAsync(
            XamlRoot,
            title,
            panel,
            "确定",
            "取消",
            _ => { });

        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        var text = box.Text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private async Task NewFolderAsync()
    {
        var name = await PromptAsync("新建文件夹", "名字不能带路径分隔符。", string.Empty);
        if (name is null)
        {
            return;
        }

        if (!IsValidName(name))
        {
            return;
        }

        try
        {
            var target = Path.Combine(CurrentPath, name);
            if (Directory.Exists(target) || File.Exists(target))
            {
                return;
            }

            Directory.CreateDirectory(target);
            Fill();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 建不出来就是建不出来（没权限/名字非法），不弹框打断浏览。
        }
    }

    private async Task RenameFolderAsync(string name, string relativePath, string directoryPath)
    {
        var input = await PromptAsync("重命名文件夹", $"当前名称：{name}", name);
        if (input is null || string.Equals(input, name, StringComparison.Ordinal))
        {
            return;
        }

        if (!IsValidName(input))
        {
            return;
        }

        try
        {
            var parent = Path.GetDirectoryName(directoryPath)!;
            var target = Path.Combine(parent, input);
            if (Directory.Exists(target) || File.Exists(target))
            {
                return;
            }

            Directory.Move(directoryPath, target);
            Fill();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 同上：改名失败不打断浏览。
        }
    }

    private async Task DeleteFolderAsync(string name, string directoryPath)
    {
        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "删除文件夹",
            $"确定删除「{name}」吗？\n\n会连同里面的东西一起移到回收站，需要的话还能捞回来。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteDirectory(directoryPath);
            Fill();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 被占用/没权限：什么都不删（回收站失败绝不回退成直接删）。
        }
    }

    /// <summary>Windows 不允许的字符 + 结尾的点和空格。</summary>
    private static bool IsValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        return name.Trim().Length > 0 && name[^1] is not '.' and not ' ';
    }

    /// <summary>
    /// 固定的第一/二层锁死（用户 2026-12-01：「1层2层我们定好的不准改名和换位置」）。
    /// 根目录也算锁死 —— 不能给它改名或删掉。
    /// </summary>
    private static bool IsLockedFolder(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return true;
        }

        var parts = relativePath.Split('/');
        if (parts.Length == 1)
        {
            return true;
        }

        if (parts.Length != 2)
        {
            return false;
        }

        foreach (var (categoryName, _, children) in SourceFileTaxonomy.All)
        {
            if (!string.Equals(categoryName, parts[0], StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var (childName, _) in children)
            {
                if (string.Equals(childName, parts[1], StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsInsideArchive(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return false;
        }

        var parts = relativePath.Split('/');
        return parts[0] == ArchiveFolderName;
    }

    // ---------------- 多选（用户 2026-12-01 定的交互） ----------------
    //
    // 口径：
    //   · **单击不改**：没选中时单击还是进目录 / 打开文件；
    //   · 多选**只能从空白处拖框**开始；
    //   · 选中 ≥1 之后，单击卡片就是切换这一张（不再需要 Ctrl / Shift）；
    //   · 点空白**不取消**（误触代价太大），只有 Esc 取消；
    //   · 选中态只改右上角角标，不动卡片结构。

    private void EnsureMarqueeHandlers()
    {
        if (_marqueeHandlersAttached || BrowserHost.CardsHost is not { } cardsHost)
        {
            return;
        }

        // Button 内部会处理 PointerPressed，冒到 GridView 时已经是 handled 状态，
        // 不加 handledEventsToo 就收不到。
        cardsHost.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(CardsHost_PointerPressed),
            handledEventsToo: true);
        cardsHost.PointerMoved += CardsHost_PointerMoved;
        cardsHost.PointerReleased += CardsHost_PointerReleased;
        cardsHost.PointerCaptureLost += CardsHost_PointerCaptureLost;
        _marqueeHandlersAttached = true;
    }

    private void CardsHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsInsideArchive(_relativePath) || BrowserHost.CardsHost is not { } cardsHost)
        {
            return;
        }

        var point = e.GetCurrentPoint(cardsHost);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        // 点在卡片上 = 点这张卡，不是拉框。
        if (BrowserHost.IsPointOnCard(point.Position))
        {
            return;
        }

        _isMarqueeSelecting = true;
        BrowserHost.BeginSelectionRect(point.Position);
        cardsHost.CapturePointer(e.Pointer);
    }

    private void CardsHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting || BrowserHost.CardsHost is not { } cardsHost)
        {
            return;
        }

        BrowserHost.UpdateSelectionRect(e.GetCurrentPoint(cardsHost).Position);
    }

    private void CardsHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting || BrowserHost.CardsHost is not { } cardsHost)
        {
            return;
        }

        _isMarqueeSelecting = false;
        cardsHost.ReleasePointerCapture(e.Pointer);

        var hit = BrowserHost.EndSelectionRect();

        // ⚠️ 点空白**不取消选中**（用户：「我点击空白处会导致多选取消，
        // 这很容易误触，只有 esc 才能取消」）。
        if (hit.Count == 0)
        {
            return;
        }

        // 框选一律**替换**：想加选就框完之后单击卡片。
        _selection.Clear();

        foreach (var item in hit)
        {
            if (item is not FrameworkElement { Tag: string path })
            {
                continue;
            }

            // 固定层和只读区不参与多选（骨架不该被批量删除）。
            if (IsLockedPath(path) || IsInsideArchive(_relativePath))
            {
                continue;
            }

            _selection.Add(path);
        }

        Fill();
    }

    private void CardsHost_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting)
        {
            return;
        }

        _isMarqueeSelecting = false;
        BrowserHost.CancelSelectionRect();
    }

    /// <summary>
    /// 点卡片时先问一句：这一下是"多选"还是"打开"？
    /// 返回 true = 被多选吃掉了，调用方不要再打开。
    /// </summary>
    private bool TryHandleSelectionClick(string path)
    {
        if (_selection.Count == 0)
        {
            return false;
        }

        if (IsLockedPath(path))
        {
            return false;
        }

        if (!_selection.Remove(path))
        {
            _selection.Add(path);
        }

        // 动作卡上的数字要跟着变，只能重铺。
        Fill();
        return true;
    }

    /// <summary>选中态只改右上角角标（用户：「最好不要改变结构」）。</summary>
    private void ApplySelectionVisual()
    {
        foreach (var (path, badge) in _badges)
        {
            var selected = _selection.Contains(path);

            if (selected)
            {
                badge.Block.Text = SelectedBadgeText;
                badge.Block.Visibility = Visibility.Visible;
                if (badge.Icon is not null)
                {
                    badge.Icon.Visibility = Visibility.Collapsed;
                }

                continue;
            }

            badge.Block.Text = badge.NormalText;
            badge.Block.Visibility = string.IsNullOrEmpty(badge.NormalText)
                ? Visibility.Collapsed
                : Visibility.Visible;
            if (badge.Icon is not null)
            {
                badge.Icon.Visibility = Visibility.Visible;
            }
        }
    }

    /// <summary>Esc：先关预览，再取消多选；都没有就不吃这一下（留给外层）。</summary>
    private bool HandleEscape()
    {
        if (ClosePreview())
        {
            return true;
        }

        if (_selection.Count == 0)
        {
            return false;
        }

        _selection.Clear();
        Fill();
        return true;
    }

    private void RegisterEscapeAccelerator()
    {
        var escape = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) => args.Handled = HandleEscape();
        KeyboardAccelerators.Add(escape);
    }

    /// <summary>多选时的动作卡（排最前，顶掉「新建文件夹」）。</summary>
    private Button CreateSelectionActionCard(
        string title,
        string subtitle,
        Windows.UI.Color accent,
        Func<Task> action)
    {
        var visuals = SourceCardFactory.CreateFolderContent(
            title,
            subtitle,
            accent,
            null,
            accent);

        visuals.Badge.Visibility = Visibility.Collapsed;
        if (visuals.FolderIcon is not null)
        {
            visuals.FolderIcon.Visibility = Visibility.Collapsed;
        }

        var card = visuals.Card;
        card.Click += async (_, _) => await action();
        return card;
    }

    private async Task DeleteSelectedAsync()
    {
        var targets = _selection.ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "删除选中项",
            $"确定删除这 {targets.Count} 项吗？\n\n会移到回收站，需要的话还能捞回来。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        foreach (var path in targets)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    RecycleBinUtility.DeleteDirectory(path);
                }
                else if (File.Exists(path))
                {
                    RecycleBinUtility.DeleteFile(path);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 被占用/没权限：跳过这一项，其余照删。
            }
        }

        _selection.Clear();
        Fill();
    }

    /// <summary>绝对路径 → 相对源文件根的路径（`/` 分隔）。</summary>
    private string GetRelativePath(string fullPath)
    {
        var relative = Path.GetRelativePath(_sourceRoot, fullPath)
            .Replace(Path.DirectorySeparatorChar, '/');
        return relative == "." ? string.Empty : relative;
    }

    /// <summary>这个绝对路径是不是固定层（根 / 大类 / 固定二层）。</summary>
    private bool IsLockedPath(string fullPath) => IsLockedFolder(GetRelativePath(fullPath));

    // ---------------- 查重（和主窗口同一个服务、同一套判定口径） ----------------

    private SourceDuplicateScanService? _duplicateService;

    private async Task RunDuplicateScanAsync()
    {
        if (string.IsNullOrEmpty(_projectRoot))
        {
            return;
        }

        _duplicateService ??= new SourceDuplicateScanService();

        IReadOnlyList<DuplicateGroup> groups;
        try
        {
            groups = await _duplicateService.ScanAsync(_projectRoot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (groups.Count == 0)
        {
            await ToolboxDialog.ShowAsync(
                XamlRoot,
                "查重",
                "源文件区和素材区没有内容相同的文件，源文件区内部也没有重复。",
                "知道了");
            return;
        }

        await ShowDuplicateGroupsAsync(groups);
    }

    private async Task ShowDuplicateGroupsAsync(IReadOnlyList<DuplicateGroup> groups)
    {
        var panel = new StackPanel { Spacing = 18, MinWidth = 420 };

        foreach (var group in groups)
        {
            var block = new StackPanel { Spacing = 0 };

            block.Children.Add(new TextBlock
            {
                Text = $"{FileSystemUtility.FormatFileSize(group.Size)} · {group.Files.Count} 份 · "
                       + (group.Kind == DuplicateGroupKind.CrossRegion ? "跨区" : "源文件区内部"),
                FontSize = 12,
                Opacity = 0.6,
                Margin = new Thickness(0, 0, 0, 2)
            });

            for (var index = 0; index < group.Files.Count; index++)
            {
                block.Children.Add(CreateDuplicateFileRow(group.Files[index], index > 0));
            }

            panel.Children.Add(block);
        }

        var clearRequested = await ToolboxDialog.ShowAsync(
            XamlRoot,
            "查重结果",
            panel,
            "清除重复",
            "关闭");

        if (clearRequested)
        {
            await ClearDuplicatesAsync(groups);
        }
    }

    /// <summary>
    /// 列表里的一行：名称 + 完整目录，右边删除。
    /// 素材区那份不给按钮 —— 素材区不动（设计 §9.6）。
    /// </summary>
    private Border CreateDuplicateFileRow(DuplicateFileEntry entry, bool withTopDivider)
    {
        var row = new Grid
        {
            Padding = new Thickness(0, 8, 0, 8),
            ColumnSpacing = 12
        };
        row.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star)
        });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(entry.FullPath),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });
        text.Children.Add(new TextBlock
        {
            Text = Path.GetDirectoryName(entry.RelativePath) ?? entry.RelativePath,
            FontSize = 11,
            Opacity = 0.55,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(text, 0);
        row.Children.Add(text);

        if (entry.IsSourceSide)
        {
            var deleteButton = new Button
            {
                Content = "删除",
                FontSize = 12,
                Padding = new Thickness(12, 4, 12, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
            deleteButton.Click += async (_, _) =>
            {
                var confirmed = await ToolboxDialog.ConfirmAsync(
                    XamlRoot,
                    "删除这一份",
                    $"确定删除吗？{Environment.NewLine}{Environment.NewLine}{entry.RelativePath}",
                    "删除",
                    "取消");
                if (!confirmed)
                {
                    return;
                }

                try
                {
                    RecycleBinUtility.DeleteFile(entry.FullPath);
                    deleteButton.IsEnabled = false;
                    deleteButton.Content = "已删除";
                    Fill();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 被占用/没权限：按钮留着，用户能再点一次。
                }
            };
            Grid.SetColumn(deleteButton, 1);
            row.Children.Add(deleteButton);
        }

        return new Border
        {
            Child = row,
            BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush,
            BorderThickness = withTopDivider ? new Thickness(0, 1, 0, 0) : new Thickness(0)
        };
    }

    /// <summary>
    /// 一键清除：跨区组删源文件区那份，内部组每组留一份（创建时间最早的），素材区一律不动。
    /// </summary>
    private async Task ClearDuplicatesAsync(IReadOnlyList<DuplicateGroup> groups)
    {
        var targets = CollectClearTargets(groups);
        if (targets.Count == 0)
        {
            return;
        }

        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "清除重复",
            $"将把源文件区的 {targets.Count} 个文件移到回收站，素材区一律不动。\n\n"
            + "源文件区内部的每组只留一份（创建时间最早的），其余删掉。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        foreach (var target in targets)
        {
            try
            {
                RecycleBinUtility.DeleteFile(target.FullPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 挪不动的跳过，其余照删。
            }
        }

        _selection.Clear();
        Fill();
    }

    private static List<DuplicateFileEntry> CollectClearTargets(IReadOnlyList<DuplicateGroup> groups)
    {
        var targets = new List<DuplicateFileEntry>();

        foreach (var group in groups)
        {
            var sourceEntries = group.Files.Where(entry => entry.IsSourceSide).ToList();
            if (sourceEntries.Count == 0)
            {
                continue;
            }

            if (group.Kind == DuplicateGroupKind.CrossRegion)
            {
                targets.AddRange(sourceEntries);
                continue;
            }

            // 创建时间最早的是原件，复制出来的副本更晚；读不到时间排最后（不会当成原件留下）。
            var keep = sourceEntries
                .OrderBy(entry => ReadCreationTicks(entry.FullPath))
                .ThenBy(entry => entry.RelativePath.Length)
                .ThenBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .First();

            targets.AddRange(sourceEntries.Where(entry => !ReferenceEquals(entry, keep)));
        }

        return targets;
    }

    private static long ReadCreationTicks(string path)
    {
        try
        {
            return File.GetCreationTimeUtc(path).Ticks;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return long.MaxValue;
        }
    }

    // ---------------- 移动 ----------------

    /// <summary>
    /// 能放进哪：枚举源文件区所有目录，去掉
    ///   · 根和第一层大类（那是骨架，不是格子）；
    ///   · 自动归档（只读区）；
    ///   · 被移动的这些项自己及其子目录（拖进自己会无限套娃）。
    /// </summary>
    private List<string> CollectTargetFolders(IReadOnlyList<string> movingFullPaths)
    {
        var targets = new List<string>();
        if (string.IsNullOrEmpty(_sourceRoot) || movingFullPaths.Count == 0)
        {
            return targets;
        }

        var movingRoots = movingFullPaths
            .Select(path => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar)
                            + Path.DirectorySeparatorChar)
            .ToList();

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(
                         _sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relative = GetRelativePath(directory);
                if (string.IsNullOrEmpty(relative))
                {
                    continue;
                }

                var parts = relative.Split('/');
                // 第一层大类不能放（固定二层才是装东西的格子）。
                if (parts.Length < 2 || parts[0] == ArchiveFolderName)
                {
                    continue;
                }

                var directoryRoot = Path.GetFullPath(directory)
                    .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (movingRoots.Any(root =>
                        directoryRoot.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                targets.Add(directory);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 枚举到一半没权限：已经找到的照用。
        }

        return targets
            .OrderBy(path => GetRelativePath(path), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>弹一个目录选择框；取消或没选返回 null。</summary>
    private async Task<string?> PickTargetFolderAsync(
        IReadOnlyList<string> movingPaths,
        string message)
    {
        var choices = CollectTargetFolders(movingPaths);
        if (choices.Count == 0)
        {
            return null;
        }

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = 320
        };
        foreach (var choice in choices)
        {
            list.Items.Add(new TextBlock
            {
                Text = GetRelativePath(choice),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new ScrollViewer
        {
            Content = list,
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        var result = await ToolboxDialog.ShowWithResultAsync(
            XamlRoot,
            "移动到…",
            panel,
            "移动",
            "取消",
            _ => { });
        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        var index = list.SelectedIndex;
        return index >= 0 && index < choices.Count ? choices[index] : null;
    }

    private async Task MoveEntryAsync(string fullPath, string displayName, bool isDirectory)
    {
        var target = await PickTargetFolderAsync([fullPath], $"把「{displayName}」移到：");
        if (target is null)
        {
            return;
        }

        try
        {
            var destination = Path.Combine(target, displayName);
            if (File.Exists(destination) || Directory.Exists(destination))
            {
                // 同名就停下 —— 自动改名会和导入那套 `_2` 规则打架。
                return;
            }

            if (isDirectory)
            {
                Directory.Move(fullPath, destination);
            }
            else
            {
                File.Move(fullPath, destination);
            }

            _selection.Clear();
            Fill();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 目标不可写 / 被占用：保持原样。
        }
    }

    private async Task MoveSelectedAsync()
    {
        var moving = _selection.ToList();
        if (moving.Count == 0)
        {
            return;
        }

        var target = await PickTargetFolderAsync(moving, $"把选中的 {moving.Count} 项移到：");
        if (target is null)
        {
            return;
        }

        foreach (var path in moving)
        {
            try
            {
                var destination = Path.Combine(target, Path.GetFileName(path));
                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    continue;
                }

                if (Directory.Exists(path))
                {
                    Directory.Move(path, destination);
                }
                else if (File.Exists(path))
                {
                    File.Move(path, destination);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 这一项挪不动就跳过，其余照挪。
            }
        }

        _selection.Clear();
        Fill();
    }

    /// <summary>面包屑：`源文件 / 音频 / 语音`。</summary>
    private string BuildBreadcrumb()
    {
        if (string.IsNullOrEmpty(_relativePath))
        {
            return SourceRootFolderName;
        }

        return SourceRootFolderName + " / " + _relativePath.Replace("/", " / ");
    }

    /// <summary>
    /// 文件夹名按「进不进游戏」染色：第一层看大类自己的 bool，第二层看固定二层那一格。
    /// 用户自建层返回 null（走 <c>CardShell.CreateTitle</c> 的默认前景色）。
    ///
    /// ⚠️ 千万不能返回 `default`：`Windows.UI.Color` 的 default 是 ARGB(0,0,0,0)，
    /// **完全透明**，卡片标题会整个消失（2026-12-01 截图：周边下的二层全是空白卡片）。
    /// </summary>
    private Windows.UI.Color? GetFolderNameColor(string name)
    {
        if (string.IsNullOrEmpty(_relativePath))
        {
            // 根：name 就是第一层大类，用大类自己那个 bool。
            foreach (var (categoryName, feedsGame, _) in SourceFileTaxonomy.All)
            {
                if (string.Equals(categoryName, name, StringComparison.Ordinal))
                {
                    return feedsGame ? FeedsGameColor : NoGameColor;
                }
            }

            return null;
        }

        var parentParts = _relativePath.Split('/');
        if (parentParts.Length == 1)
        {
            // 大类下：name 是固定二层，查表里那一格自己的 bool
            //（影像是个反例：三个二层进游戏，`原始素材` 不进）。
            foreach (var (categoryName, _, children) in SourceFileTaxonomy.All)
            {
                if (!string.Equals(categoryName, parentParts[0], StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var (childName, childFeedsGame) in children)
                {
                    if (string.Equals(childName, name, StringComparison.Ordinal))
                    {
                        return childFeedsGame ? FeedsGameColor : NoGameColor;
                    }
                }
            }
        }

        return null;
    }
}
