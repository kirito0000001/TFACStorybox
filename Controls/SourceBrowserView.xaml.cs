using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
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

    /// <summary>
    /// 规整前原件的目录名（默认不显示）。新旧两个名字都认：
    /// 改名迁移（规整前原件 → 规整前原件）在打开项目时做，独立的浏览窗口可能先于它打开。
    /// </summary>
    private const string ArchiveFolderName = WorkspacePathUtility.SourceArchiveFolderName;

    private const string LegacyArchiveFolderName = WorkspacePathUtility.LegacySourceArchiveFolderName;

    /// <summary>这一层目录名是不是"只读的原件区"（新旧名字都算）。</summary>
    private static bool IsArchiveFolderName(string name)
    {
        return string.Equals(name, ArchiveFolderName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, LegacyArchiveFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>进游戏 / 不进游戏的两个颜色（和主窗口、工厂同一套）。</summary>
    private static Windows.UI.Color FeedsGameColor => SourceCardFactory.FeedsGameColor;

    private static Windows.UI.Color NoGameColor => SourceCardFactory.NoGameColor;

    private readonly HashSet<string> _selection = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CardBadge> _badges = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 文件夹卡的副标题（项数 - 大小）缓存。
    ///
    /// 每张文件夹卡都要递归扫子树；而 Fill 不只换目录时跑 —— 点一下卡片多选、
    /// 进出移动模式都会重铺。不缓存的话这些操作会反复扫同一批目录（用户以后有上万个文件）。
    /// 只缓存显示摘要：换目录、Reload 和所有写盘操作都会清掉，不当作文件状态用。
    /// </summary>
    private readonly Dictionary<string, string> _folderSummaryCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _isMarqueeSelecting;
    private bool _marqueeHandlersAttached;
    private string _sourceRoot = string.Empty;
    private string _projectRoot = string.Empty;
    private string _relativePath = string.Empty;

    /// <summary>正在搬的东西：非 null = 处在移动模式（用户 2026-12-01 定的交互）。</summary>
    private SourceMoveSession? _moveSession;

    /// <summary>移动模式的常驻提示（不自动消失，退出模式才关）。</summary>
    private TipToast.TipToastHandle? _moveTipHandle;

    /// <summary>多选模式的常驻提示。</summary>
    private TipToast.TipToastHandle? _selectionTipHandle;

    /// <summary>源文件分区最大的层级（含第一层）。和主窗口同一口径。</summary>
    private const int MaxDepth = 5;

    /// <summary>
    /// 一次移动的上下文。
    ///
    /// 【为什么是一组路径】多选之后移动可以是"搬 5 个文件"。
    /// 单条移动就是长度为 1 的列表 —— 不为两种情况各写一套。
    /// </summary>
    /// <param name="EntryPaths">要搬的东西（绝对路径）。</param>
    /// <param name="DisplayName">提示里显示的名字（单个是名字，多个是"3 项"）。</param>
    /// <param name="HasDirectory">里面有没有目录（有才需要判"不能移进自己的子目录"）。</param>
    private sealed record SourceMoveSession(
        IReadOnlyList<string> EntryPaths,
        string DisplayName,
        bool HasDirectory);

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

        BrowserPathBar.RootRequested += (_, _) => GoRoot();
        BrowserPathBar.BackRequested += (_, _) => GoUp();
        BrowserPathBar.OpenFolderRequested += (_, _) => RevealCurrent();
        BrowserPathBar.ImportRequested += async (_, _) => await PickAndImportAsync();
        BrowserPathBar.FindDuplicateRequested += async (_, _) => await RunDuplicateScanAsync();
        // 这个视图不提供图集入口（那是素材区立绘层的事）；导入和查重由本视图处理：
        // 独立窗口里自带路径栏可见时用它们，内嵌时整条路径栏收掉、走主窗口那条。
        BrowserPathBar.SetFindDuplicateVisible(true);

        // 进度条上的环被点 = 取消这次导入。令牌归视图，确认框也走视图自己的提示。
        ImportProgress.CancelRequested += ImportProgress_CancelRequested;

        WireDrop();
        EnsureMarqueeHandlers();
        RegisterEscapeAccelerator();

        // 外框归路径栏控件自己画（2026-12-01 抽出来的），这里不再关描边/底色/内边距。

        PreviewCloseButton.Click += (_, _) => ClosePreview();
        PreviewPrevButton.Click += (_, _) => ShowPreviewAt(_previewIndex - 1);
        PreviewNextButton.Click += (_, _) => ShowPreviewAt(_previewIndex + 1);
        // 点图片本身也关：看图时手不用离开画面。
        PreviewImage.Tapped += (_, _) => ClosePreview();
    }

    // ---------------- 拖入导入 ----------------

    /// <summary>导入服务（懒建，只有真的拖了才 new）。</summary>
    private SourceImportService? _importService;

    /// <summary>导入的取消令牌（进度条露头时才有）。</summary>
    private CancellationTokenSource? _importCancellation;

    /// <summary>同一时间只允许一批导入（进度条和取消令牌都只有一份）。</summary>
    private bool _isImporting;

    /// <summary>导入批次号：延迟收起进度条时用来确认还是同一批，避免把下一批的进度条收掉。</summary>
    private int _importRunVersion;

    /// <summary>
    /// 统计阶段的宽限时间（毫秒）：这之内跑完就压根不显示进度条。
    /// 小批量统计只要几毫秒，先显示再收起会闪一下 —— 比不显示更难看。
    /// 和主窗口的 StatisticGraceDelayMs 同一个口径。
    /// </summary>
    private const int StatisticsGraceDelayMs = 180;

    /// <summary>进度条收起来之前留一眼的时间（"100%" 得让人看见）。</summary>
    private async Task HideImportProgressAfterDelayAsync(int runVersion)
    {
        await Task.Delay(1400);
        // 期间又开了新一批：旧批次的延迟收起不能动新批次的进度条。
        if (runVersion == _importRunVersion)
        {
            ImportProgress.Hide();
        }
    }

    /// <summary>进度环被点：确认后取消这次的拷贝。</summary>
    private async void ImportProgress_CancelRequested(object? sender, EventArgs e)
    {
        var cancellation = _importCancellation;
        if (cancellation is null || cancellation.IsCancellationRequested)
        {
            return;
        }

        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "取消导入？",
            "已经拷进来的文件会留着，没拷完的会停下。",
            "取消导入",
            "继续等待");
        // 确认框开着时这一批可能已经结束（令牌被释放）；此时不能再碰它。
        if (!confirmed || !ReferenceEquals(cancellation, _importCancellation))
        {
            return;
        }

        cancellation.Cancel();
        ImportProgress.Update("正在取消...", 0, "等待当前文件拷完。");
    }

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

    /// <summary>规整前原件是只读区（设计 §9.7）：不接受拖入。</summary>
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

            await ImportAsync(paths);
        }
        catch (Exception error)
        {
            // async void 里漏出去的异常会直接结束进程：兜住并告诉用户，写日志。
            ToolboxLog.Warn("导入源文件失败。", error);
            TipToast.Show(TipToastSeverity.Error, "导入源文件失败", error.Message, owner: this);
        }
        finally
        {
            deferral.Complete();
            Fill();
        }
    }

    /// <summary>
    /// 把一批路径导入当前目录。同一时间只跑一批：进度条和取消令牌都是单例，
    /// 两批叠在一起会互相顶掉进度/取消，还可能给同一个重名文件抢同一个落点。
    /// </summary>
    private async Task ImportAsync(IReadOnlyList<string> paths)
    {
        if (string.IsNullOrEmpty(_sourceRoot) || paths.Count == 0)
        {
            return;
        }

        if (_isImporting)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "已经有一批在导入",
                "等这一批完成或取消后，再拖下一批。",
                owner: this);
            return;
        }

        _isImporting = true;
        var runVersion = ++_importRunVersion;
        try
        {
            await ImportCoreAsync(paths, runVersion);
        }
        finally
        {
            _isImporting = false;
            _importCancellation?.Dispose();
            _importCancellation = null;
            // 取消/异常也可能已经拷进了一部分：摘要缓存照样作废，随后的 Fill 才看得到新文件。
            InvalidateFolderSummaries();
        }
    }

    /// <summary>
    /// 真正执行一批导入（调用方已保证没有别的批次在跑）。
    ///
    /// 【为什么整段照抄主窗口的流程】这套东西不是"多几行代码"，是几条踩过的结论
    ///（见 MainWindow.SourceFiles.cs 里 ImportFilesIntoSourceFolderAsync 的注释）：
    ///   · 统计要在后台跑，但进度条要**先**拉起来 —— 否则枚举上万文件时界面是冻的；
    ///   · 小批量（180ms 内跑完 / 不够大）不显示进度条 —— 闪一下比不闪更烦；
    ///   · 统计和拷贝共用同一张取消令牌，进度条一露头取消就接到两段上，
    ///     统计结束时已经按下的取消也不会因为重建令牌而丢掉。
    /// 我自己重写一遍时把这些全丢了，于是"导入没有任何反馈"（2026-12-03 用户报的就是这个）。
    /// </summary>
    private async Task ImportCoreAsync(IReadOnlyList<string> paths, int runVersion)
    {
        if (string.IsNullOrEmpty(_sourceRoot) || paths.Count == 0)
        {
            return;
        }

        // 防自嵌套：把目录拖进它自己的子目录会无限套娃，递归拷贝能把盘写满。
        if (IsDropIntoSelf(paths))
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "不能拖进它自己里面",
                "选中的文件夹就在这个目录里，拖进来会无限套娃。换个目录。",
                owner: this);
            return;
        }

        var targetDirectory = CurrentPath;
        try
        {
            // 拖进一个还没建的自由层目录时自己补上，不然 Copy 会报"找不到路径"。
            Directory.CreateDirectory(targetDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        _importService ??= new SourceImportService();

        // 统计和拷贝共用同一枚令牌：宽限期内进度条不显示（也点不到取消）；
        // 进度条一露头，取消就直接落到统计/拷贝本身上。
        var cancellation = new CancellationTokenSource();
        _importCancellation = cancellation;
        var cancellationToken = cancellation.Token;
        var statisticTask = _importService.PrepareImportAsync(paths, cancellationToken);

        if (await Task.WhenAny(statisticTask, Task.Delay(StatisticsGraceDelayMs)) != statisticTask)
        {
            ImportProgress.Start("正在统计", "准备中…");
            ImportProgress.Update("正在统计", 0, null, isIndeterminate: true);
        }

        SourceImportPlan plan;
        try
        {
            plan = await statisticTask;
        }
        catch (OperationCanceledException)
        {
            ImportProgress.Hide();
            TipToast.Show(
                TipToastSeverity.Warning,
                "统计已取消",
                "还没有开始拷贝，文件夹里什么都没变。",
                owner: this);
            return;
        }
        catch (Exception error)
        {
            // 统计出意外（盘掉线、权限炸）：进度条必须收掉，否则看着像永远在准备。
            ImportProgress.Hide();
            TipToast.Show(TipToastSeverity.Error, "统计导入内容失败", error.Message, owner: this);
            return;
        }

        var showProgress = plan.ShouldShowProgress;
        if (showProgress)
        {
            ImportProgress.Start("导入源文件", $"共 {plan.TotalItems} 项");
        }
        else
        {
            ImportProgress.Hide();
        }

        var progress = new Progress<SourceImportProgress>(update =>
        {
            if (showProgress)
            {
                ImportProgress.Update(update.Message, update.Percent, update.Detail);
            }
        });

        // 统计和拷贝共用同一枚令牌（见上），这里不再重建。

        try
        {
            var result = await _importService.ImportAsync(targetDirectory, plan, progress, cancellationToken);

            // 拷完由调用方重铺（拖入在 drop deferral 的 finally、选择器在 await 之后）：
            // 中途重铺会让卡片跳来跳去，而摘要在 ImportAsync 的 finally 里统一作废。

            var location = BuildBreadcrumb();
            var summary = result.FolderCount > 0
                ? $"{result.FileCount} 个文件 / {result.FolderCount} 个文件夹"
                : $"{result.FileCount} 个文件";

            if (result.HasImported)
            {
                TipToast.Show(
                    TipToastSeverity.Success,
                    "已导入源文件",
                    $"{summary} → {location}",
                    owner: this);
                ToolboxLog.Info($"[导入] {summary} → {location}");

                if (result.Failures.Count > 0)
                {
                    ToolboxLog.Info($"[导入] {result.Failures.Count} 项没搬成 —— "
                        + string.Join("；", result.Failures.Take(5).Select(item => $"{Path.GetFileName(item.Path)}（{item.Reason}）")));
                }
            }
            else
            {
                var reason = result.Failures.Count > 0
                    ? result.Failures[0].Reason
                    : "拖进来的内容里没有文件或文件夹。";
                TipToast.Show(TipToastSeverity.Warning, "没有导入任何东西", reason, owner: this);
            }
        }
        catch (OperationCanceledException)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "导入已取消",
                "已经拷进来的文件留着了，没拷完的没有。",
                owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TipToast.Show(TipToastSeverity.Error, "导入源文件失败", error.Message, owner: this);
        }
        finally
        {
            if (showProgress)
            {
                _ = HideImportProgressAfterDelayAsync(runVersion);
            }
        }
    }

    /// <summary>
    /// 这批路径里有没有"把目录拖进它自己的子目录"这种自嵌套。
    ///
    /// 把 <c>文档/</c> 拖进 <c>文档/剧本/</c>，递归拷到一半无限套娃，最后磁盘爆掉。
    /// </summary>
    private bool IsDropIntoSelf(IReadOnlyList<string> sourcePaths)
    {
        var target = Path.GetFullPath(CurrentPath)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        foreach (var path in sourcePaths)
        {
            if (!Directory.Exists(path))
            {
                continue;
            }

            var source = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (target.StartsWith(source, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>当前停在哪（绝对路径）。</summary>
    public string CurrentPath => string.IsNullOrEmpty(_relativePath)
        ? _sourceRoot
        : Path.Combine(_sourceRoot, _relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// 这个视图所在的窗口：文件选择器（选 exe）要拿它的 HWND 才能模态挂对地方。
    /// 内嵌时是主窗口，独立窗口里是它自己 —— 两处都在创建时赋值。
    /// </summary>
    public Window? HostWindow { get; set; }

    /// <summary>把用户操作写入宿主日志；未设置时只保留文件日志。</summary>
    internal Action<LogKind, string>? LogAction { get; set; }

    private void LogUserAction(string message) => LogAction?.Invoke(LogKind.User, message);

    /// <summary>指向某个项目。传项目根目录，不是 <c>Assets/源文件</c>。</summary>
    public void Load(string projectRootPath)
    {
        Load(projectRootPath, startRelativePath: null);
    }

    /// <summary>
    /// 指向某个项目，并**恢复到某个目录**。
    ///
    /// 【为什么要这一条】分区记忆（项目里的 <c>last-view.json</c>）存的是相对路径，
    /// 重新进分区时得能直接落回去 —— 否则每次都要从根目录一层层点下来
    ///（用户 2026-12-03：「各个页面的记录功能又丢了，我每次都得从根目录开始翻」）。
    /// 路径不存在（目录被删/改名）就退回根目录，不报错。
    /// </summary>
    public void Load(string projectRootPath, string? startRelativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRootPath);

        _sourceRoot = Path.Combine(
            projectRootPath,
            WorkspacePathUtility.AssetsFolderNamePublic,
            SourceRootFolderName);
        _projectRoot = projectRootPath;
        _relativePath = NormalizeRelative(startRelativePath);

        // 开关关着时，上次停在归档里的记忆不能把只读目录又带进来。
        if (!ShowArchive && IsInsideArchive(_relativePath))
        {
            ToolboxLog.Info($"[源文件视图] 「规整前原件」当前隐藏，回根目录：{_relativePath}");
            _relativePath = string.Empty;
        }

        // 换项目：上一轮的移动模式/多选/常驻提示都不能带过来。
        _moveSession = null;
        TipToast.DismissHandle(_moveTipHandle);
        _moveTipHandle = null;
        _selection.Clear();
        UpdateSelectionTip();
        ClosePreview();

        EnsureCategoryFolders();
        InvalidateFolderSummaries();

        // 记的目录已经不在了（被删/改名）：退回根目录，并把这个失效的记忆冲掉。
        if (!string.IsNullOrEmpty(_relativePath) && !Directory.Exists(CurrentPath))
        {
            ToolboxLog.Info($"[源文件视图] 记忆的目录已不存在，回根目录：{_relativePath}");
            _relativePath = string.Empty;
        }

        Fill(preserveScroll: false);
    }

    /// <summary>
    /// 当前停在哪个目录（相对 <c>Assets/源文件</c>，<c>/</c> 分隔；根 = 空串）。
    /// 外面拿它去写分区记忆。
    /// </summary>
    public string RelativePath => _relativePath;

    /// <summary>是否显示只读的「规整前原件」目录（整体设置里的开关）。</summary>
    public bool ShowArchive { get; set; }

    /// <summary>
    /// 整体设置里的「显示规整前原件」变了：可见时原地重铺；
    /// 正停在里面而开关被关掉 → 回根目录。
    /// 内嵌视图被独立窗口替代（不可见）或还没 Load 时只记下开关，等下次 Load 生效。
    /// </summary>
    public void SetShowArchive(bool showArchive)
    {
        ShowArchive = showArchive;
        if (Visibility != Visibility.Visible || string.IsNullOrEmpty(_sourceRoot))
        {
            return;
        }

        InvalidateFolderSummaries();
        if (!showArchive && IsInsideArchive(_relativePath))
        {
            _relativePath = string.Empty;
            ClearSelectionSilently();
            Fill(preserveScroll: false);
            return;
        }

        Fill();
    }

    /// <summary>把外面传进来的路径收拾干净：反斜杠折成 <c>/</c>、去掉首尾分隔符。</summary>
    private static string NormalizeRelative(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        return path.Trim().Replace('\\', '/').Trim('/');
    }

    /// <summary>原地刷新（外部删了/加了东西之后调）。</summary>
    public void Reload()
    {
        InvalidateFolderSummaries();
        Fill();
    }

    /// <summary>
    /// 收尾：退出移动模式、清多选、关预览。
    ///
    /// 【为什么要显式调】常驻提示是**进程级**的（挂在窗口上，不随控件销毁）——
    /// 人走了它还挂在屏幕上，下次进来会莫名其妙带着"正在移动"的状态。
    /// 隐藏这个视图（切分区）和关掉独立窗口时都要收一次。
    /// </summary>
    public void ResetTransientState()
    {
        EndMove(refresh: false, reason: "离开分区");
        _selection.Clear();
        UpdateSelectionTip();
        ClosePreview();
    }

    // ---------------- 给"内嵌"用的对外接口 ----------------
    //
    // 内嵌进主窗口时，顶部那条共用路径栏（带素材库 ⚙ 和「在新窗口打开」）才是主角，
    // 这个视图自己的路径栏要收起来，导航交给外面转发过来。

    /// <summary>内嵌时传 false，收掉自带的路径栏（连它那层外框一起，框在控件里）。</summary>
    public void SetPathBarVisible(bool visible)
        => BrowserPathBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>能不能回上一级（根目录时 false）。</summary>
    public bool CanGoUp => !string.IsNullOrEmpty(_relativePath);

    /// <summary>能不能回本区第一层（已经在根目录时 false）。</summary>
    public bool CanGoRoot => !string.IsNullOrEmpty(_relativePath);

    /// <summary>面包屑文字：`源文件 / 音频 / 语音`。</summary>
    public string Breadcrumb => BuildBreadcrumb();

    /// <summary>导航状态变了（外面据此刷它那条路径栏）。</summary>
    public event EventHandler? NavigationChanged;

    public void GoRootExternal() => GoRoot();

    public void GoUpExternal() => GoUp();

    public void RevealCurrentExternal() => RevealCurrent();

    /// <summary>
    /// 路径栏「导入」：弹文件选择器，落到当前这一层。
    ///
    /// 内嵌时主窗口那条路径栏是主角，按钮点下来会转发到这里 ——
    /// 这样"拖进来"和"点按钮选"走的是同一个落点、同一套进度与提示。
    /// </summary>
    public async Task PickAndImportAsync()
    {
        if (HostWindow is null || !CanAcceptDrop())
        {
            return;
        }

        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
                // 源文件什么格式都有，不能按扩展名过滤 —— psd/clip 正是这个分区要收的东西。
                ViewMode = Windows.Storage.Pickers.PickerViewMode.List
            };
            // ⚠️ FileOpenPicker 至少要一个过滤器，否则 PickMultipleFilesAsync 直接返回空。
            picker.FileTypeFilter.Add("*");

            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                WinRT.Interop.WindowNative.GetWindowHandle(HostWindow));

            var selected = await picker.PickMultipleFilesAsync();
            if (selected.Count == 0)
            {
                return;
            }

            await ImportAsync(selected.Select(file => file.Path).ToList());
            Fill();
        }
        catch (Exception error)
        {
            InvalidateFolderSummaries();
            Fill();
            ToolboxLog.Warn("从文件选择器导入源文件失败。", error);
            TipToast.Show(TipToastSeverity.Error, "导入源文件失败", error.Message, owner: this);
        }
    }

    /// <summary>
    /// 外面（主窗口的 Esc 通道）把 Esc 转进来。返回 true = 这一下用掉了。
    ///
    /// 【为什么需要】视图自己的 KeyboardAccelerator 只在焦点落在视图里时才触发；
    /// 而点完右键菜单 / 刚重铺完卡片之后焦点是丢的（2026-12-01 用户报
    /// 「从其他界面回来后就无法按 esc 取消了」就是这个）。主窗口那边另有一条
    /// 页面级通道，转进来才收得全。
    /// </summary>
    public bool HandleEscapeExternal() => HandleEscape();

    // ---------------- 导航 ----------------

    private void EnterFolder(string name)
    {
        // 换目录 = 换一批卡片，选中没有意义了（后面马上 Fill）。
        ClearSelectionSilently();
        InvalidateFolderSummaries();
        _relativePath = string.IsNullOrEmpty(_relativePath) ? name : $"{_relativePath}/{name}";
        Fill(preserveScroll: false);
        LogUserAction($"[导航] 源文件：进入 {BuildBreadcrumb()}");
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

        var from = BuildBreadcrumb();
        ClearSelectionSilently();
        InvalidateFolderSummaries();
        var index = _relativePath.LastIndexOf('/');
        _relativePath = index < 0 ? string.Empty : _relativePath[..index];
        Fill(preserveScroll: false);
        LogUserAction($"[导航] 源文件 ↑：{from} → {BuildBreadcrumb()}");
        // 后退：从左侧滑入（全项目统一：前进从右、后退从左）。
        PlayLayerSlide(forward: false);
    }

    /// <summary>
    /// ← 回本区根：直接跳回 <c>Assets/源文件</c>。
    /// 层级由相对路径直接计算，不维护访问历史。
    /// </summary>
    private void GoRoot()
    {
        if (string.IsNullOrEmpty(_relativePath))
        {
            return;
        }

        var from = BuildBreadcrumb();
        ClearSelectionSilently();
        InvalidateFolderSummaries();
        _relativePath = string.Empty;
        Fill(preserveScroll: false);
        LogUserAction($"[导航] 源文件 ←：{from} → {BuildBreadcrumb()}");
        PlayLayerSlide(forward: false);
    }

    /// <summary>
    /// 换目录时清空选中（不重铺 —— 调用方马上就要 Fill）。
    ///
    /// 不清的话：进到子目录里，上一层那几个"已选中"还活着，
    /// 动作卡会对着看不见的卡片生效 —— 搬错东西的经典入口。
    /// </summary>
    private void ClearSelectionSilently()
    {
        if (_selection.Count == 0)
        {
            return;
        }

        _selection.Clear();
        UpdateSelectionTip();
    }

    private void PlayLayerSlide(bool forward) => LayerSlideAnimation.Play(BrowserHost, forward);

    private void RevealCurrent()
    {
        var path = CurrentPath;
        if (!Directory.Exists(path))
        {
            return;
        }

        if (ShellRevealService.TryOpenFolder(path, out _))
        {
            LogUserAction($"[打开] 资源管理器：{path}");
        }
    }

    /// <summary>在资源管理器里选中这一项（文件也行、目录也行）。</summary>
    private void RevealInExplorer(string path)
    {
        // 走 SHOpenFolderAndSelectItems（shell32），不用 explorer.exe /select ——
        // 后者对参数格式敏感（多一个空格就当路径），Explorer 的一些状态下会被忽略成"只开文件夹"。
        if (!ShellRevealService.TryRevealFile(path, out _))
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

    /// <summary>是不是 Photoshop 文档（右键要多给三条「用哪个画图软件打开」）。</summary>
    private static bool IsPhotoshopDocument(string path) =>
        string.Equals(Path.GetExtension(path), ".psd", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 用指定的画图软件打开（PSD 右键的三条入口）。
    ///
    /// 程序路径由 <see cref="PaintingAppLauncher"/> 解析：记过的就用、没记过就自动探测、
    /// 都找不到时让用户点一次 exe 并记住 —— 用户 2026-12-02：「现在默认是 sai」，
    /// 但修图/画稿经常要换个软件开，每次去资源管理器的「打开方式」里翻太远。
    /// </summary>
    private async Task OpenWithPaintingAppAsync(PaintingApp app, string path)
    {
        var result = await PaintingAppLauncher.OpenAsync(HostWindow, app, path);
        if (result == PaintingAppOpenResult.Opened)
        {
            return;
        }

        var name = PaintingAppLauncher.DisplayName(app);
        TipToast.Show(
            result == PaintingAppOpenResult.Cancelled ? TipToastSeverity.Info : TipToastSeverity.Warning,
            result == PaintingAppOpenResult.Cancelled ? $"还没有指定 {name}" : $"打开失败：{name}",
            result == PaintingAppOpenResult.Cancelled
                ? $"再点一次「用 {name} 打开」，选它的 exe 即可，之后会记住。"
                : "详情已写入 Log。",
            owner: this);
    }

    private void OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            // 没有关联程序时不能静默失败 —— 用户看到的就是"双击没反应"。
            ToolboxLog.Warn("打开源文件失败。", error);
            TipToast.Show(
                TipToastSeverity.Warning,
                "打不开这个文件",
                "系统里没有关联的程序，或文件正被占用。",
                owner: this);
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
            // 交给 Uri 做转义：手拼 file:/// 时名字里的 # / % / ? 会被当成片段或转义符，图片直接不显示。
            PreviewImage.Source = new BitmapImage(new Uri(Path.GetFullPath(path)));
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

    private void Fill(bool preserveScroll = true)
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
        // ↑ 上一层：在根目录置灰。
        BrowserPathBar.SetBackEnabled(!string.IsNullOrEmpty(_relativePath));
        // ← 回本区根：已经在根目录就置灰。
        BrowserPathBar.SetRootEnabled(!string.IsNullOrEmpty(_relativePath));
        // 自带路径栏的「导入」：独立窗口里按当前目录是否只读显隐；内嵌时整条路径栏不可见。
        BrowserPathBar.SetImportVisible(CanAcceptDrop());

        var cards = new List<object>();
        _badges.Clear();

        // 重铺 = 卡片对象全换新，旧角标引用没意义了。
        // 选中**不清空**（重铺可能只是"选中变了要重排动作卡"），
        // 但要把已经不存在的路径剔掉（刚才删了 / 改名了）。
        _selection.RemoveWhere(path => !File.Exists(path) && !Directory.Exists(path));

        var readOnly = IsInsideArchive(_relativePath);

        // ---- 移动模式：第一张是「移动到此处」----
        // 用户 2026-12-01：「《移动到此处》会在第一个位置」。
        // 它代表**当前所在的这一层** —— 拖了半天其实就是想放这儿的情况很常见。
        if (_moveSession is not null)
        {
            cards.Add(CanDropIntoFolder(currentPath)
                ? CreateMoveHereCard()
                : CreateMoveBlockedCard());
        }

        // ---- 多选：动作卡排最前，「新建文件夹」让位 ----
        // 用户：「可选动作就作为扁框出现在前面，此时隐藏新建文件夹」。
        // ⚠️ 和移动模式互斥：正在搬东西时不该再叠一层多选动作。
        var selectionActive = _moveSession is null && _selection.Count > 0;
        if (selectionActive)
        {
            cards.Add(CreateSelectionActionCard(
                "删除",
                $"删除选中的 {_selection.Count} 项",
                "\uE74D", // Delete
                DeleteAccent,
                DeleteSelectedAsync));
            cards.Add(CreateSelectionActionCard(
                "移动",
                $"移动选中的 {_selection.Count} 项",
                "\uE8B7", // 文件夹
                MoveAccent,
                BeginMoveFromSelectionAsync));
        }

        // ---- 「新建文件夹」----
        // ⚠️ 移动模式下**也保留**：用户明确说「此时会无法打开具体的素材，但是还可以新建文件夹」。
        // 多选时让位；到层级上限就不出现（不是禁用，是根本不给建）。
        if (!selectionActive && CurrentDepth < MaxDepth && !readOnly)
        {
            cards.Add(CreateNewFolderCard());
        }

        try
        {
            foreach (var directory in Directory
                         .EnumerateDirectories(currentPath)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(directory);
                if (string.IsNullOrEmpty(name) || (IsArchiveFolderName(name) && !ShowArchive))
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

        // 换目录/换项目传 false（上一个目录滚到一半，进新目录会落在半空）；
        // 多选、移动模式、删改刷新默认保留滚动位置，点一下卡片不该把人甩回顶部。
        BrowserHost.SetCards(cards, preserveScroll: preserveScroll);
        ApplySelectionVisual();

        // 内嵌时外面那条路径栏要跟着更新（面包屑 + ←/↑ 的可用状态）。
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>目录内容变了或要重新扫盘：作废文件夹摘要缓存（下次 Fill 重新量）。</summary>
    private void InvalidateFolderSummaries() => _folderSummaryCache.Clear();

    private Button CreateFolderCard(string name)
    {
        var directoryPath = Path.Combine(CurrentPath, name);
        var relative = string.IsNullOrEmpty(_relativePath) ? name : $"{_relativePath}/{name}";
        if (!_folderSummaryCache.TryGetValue(directoryPath, out var summary))
        {
            summary = SourceCardFactory.BuildFolderSummary(directoryPath);
            _folderSummaryCache[directoryPath] = summary;
        }

        var visuals = SourceCardFactory.CreateFolderContent(
            name,
            summary,
            GetFolderNameColor(name),
            // 只有根目录那层是大类，才需要按二层比例渐变；二层和自建层保持单色。
            string.IsNullOrEmpty(_relativePath) ? SourceCardFactory.CreateTitleBrush(name) : null,
            SourceCardFactory.GetFormatColor(string.Empty));

        // 三种权限，从紧到松（和主窗口同一套口径）：
        //   · 规整前原件里 → 只读（设计 §9.7）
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
            (_, _) => RevealInExplorer(directoryPath));

        if (inArchive)
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(openItem, revealItem);
        }
        else if (locked)
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                openItem,
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await NewFolderAsync(directoryPath)),
                revealItem);
        }
        else
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                openItem,
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await NewFolderAsync(directoryPath)),
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameFolderAsync(name, relative, directoryPath)),
                GridViewItemFactory.CreateMenuItem("移动到…", (_, _) => BeginMoveFromEntry(directoryPath, isDirectory: true)),
                revealItem,
                GridViewItemFactory.CreateMenuItem("删除文件夹", async (_, _) => await DeleteFolderAsync(name, directoryPath)));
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

        // 移动模式下文件卡不许打开（用户 2026-12-01：「此时会无法打开具体的素材」）。
        // 目录卡**照样能进** —— 不让人翻目录就只能在原地打转了。
        if (_moveSession is null)
        {
            card.Click += (_, _) =>
            {
                if (TryHandleSelectionClick(path))
                {
                    return;
                }

                OpenEntry(path);
            };
        }
        else
        {
            card.IsEnabled = false;
            ToolTipService.SetToolTip(card, "移动中不能打开文件。按 Esc 取消移动。");
        }

        // 规整前原件里的文件**只读**（设计 §9.7）：只给「打开 / 在资源管理器里显示」。
        var inArchive = IsInsideArchive(GetRelativePath(path));
        if (inArchive)
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => OpenEntry(path)),
                GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(path)));
        }
        else
        {
            var items = new List<MenuFlyoutItem>
            {
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => OpenEntry(path))
            };

            // PSD 多给三条「用哪个画图软件打开」（用户 2026-12-02）。
            // 系统关联只能有一个默认值（他这儿是 SAI），但修图/画稿经常要换个软件开，
            // 每次去资源管理器「打开方式」里翻太远。
            if (IsPhotoshopDocument(path))
            {
                items.Add(GridViewItemFactory.CreateMenuItem(
                    "用画世界打开",
                    async (_, _) => await OpenWithPaintingAppAsync(PaintingApp.Huashijie, path)));
                items.Add(GridViewItemFactory.CreateMenuItem(
                    "用 PS 打开",
                    async (_, _) => await OpenWithPaintingAppAsync(PaintingApp.Photoshop, path)));
                items.Add(GridViewItemFactory.CreateMenuItem(
                    "用 SAI 打开",
                    async (_, _) => await OpenWithPaintingAppAsync(PaintingApp.Sai, path)));
            }

            items.Add(GridViewItemFactory.CreateMenuItem("移动到…", (_, _) => BeginMoveFromEntry(path, isDirectory: false)));
            items.Add(GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(path)));
            items.Add(GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameFileAsync(path)));
            items.Add(GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteFileAsync(path)));

            card.ContextFlyout = GridViewItemFactory.CreateMenu(items.ToArray());
        }

        if (_moveSession is null)
        {
            ToolTipService.SetToolTip(card, Path.GetFileName(path));
        }

        return card;
    }

    /// <summary>重命名文件：扩展名不动（用户口径：改的是名字，不是类型）。</summary>
    private async Task RenameFileAsync(string path)
    {
        var currentName = Path.GetFileNameWithoutExtension(path);
        var input = await PromptAsync(
            "重命名源文件",
            $"当前名称：{Path.GetFileName(path)}（扩展名不变）",
            currentName);
        if (input is null || string.Equals(input, currentName, StringComparison.Ordinal))
        {
            return;
        }

        if (!IsValidName(input))
        {
            ShowInvalidNameTip();
            return;
        }

        try
        {
            var target = Path.Combine(Path.GetDirectoryName(path)!, input + Path.GetExtension(path));
            if (File.Exists(target) || Directory.Exists(target))
            {
                TipToast.Show(TipToastSeverity.Warning, "同名文件已存在", Path.GetFileName(target), owner: this);
                return;
            }

            File.Move(path, target);
            InvalidateFolderSummaries();
            Fill();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TipToast.Show(TipToastSeverity.Error, "重命名失败", error.Message, owner: this);
        }
    }

    /// <summary>删除文件：走回收站（约定见 Docs/2026-12-01-删除走回收站-约定.md）。</summary>
    private async Task DeleteFileAsync(string path)
    {
        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "删除源文件",
            $"确定删除 {Path.GetFileName(path)} 吗？\n\n会移到回收站，需要的话还能捞回来。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteFile(path);
            InvalidateFolderSummaries();
            Fill();
            TipToast.Show(TipToastSeverity.Success, "源文件已删除", Path.GetFileName(path), owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TipToast.Show(TipToastSeverity.Error, "删除失败", error.Message, owner: this);
        }
    }

    /// <summary>
    /// 「新建文件夹」入口卡：**图标 + 文字**（和主窗口、项目列表的「新建项目」卡同一个形状）。
    ///
    /// 用户 2026-12-02：「新建文件夹是图标+文字，而不是现在的纯文字」——
    /// 之前拆窗口时我图省事套用了文件夹卡的样式，只剩一行字，和别的入口卡对不上。
    /// </summary>
    private Button CreateNewFolderCard()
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
        // 建完会重铺（把这张卡自己删掉），先让出这一拍再干活。
        card.Click += async (_, _) =>
        {
            await Task.Yield();
            await NewFolderAsync();
        };
        ToolTipService.SetToolTip(card, "在当前目录新建一个文件夹");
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

    private async Task NewFolderAsync(string? parentDirectory = null)
    {
        // 右键文件夹卡的「新建子文件夹」是对着那张卡建，不是对着当前目录建。
        var targetParent = parentDirectory ?? CurrentPath;
        var parentRelative = GetRelativePath(targetParent);
        if (IsInsideArchive(parentRelative))
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "这里不能新建文件夹",
                "「规整前原件」是只读的。要整理就在它外面建自己的文件夹。",
                owner: this);
            return;
        }

        var parentDepth = string.IsNullOrEmpty(parentRelative) ? 1 : parentRelative.Split('/').Length + 1;
        // 深度上限：到这儿就不给建（不是禁用，是根本不给）。
        if (parentDepth >= MaxDepth)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "目录太深了",
                $"最多 {MaxDepth} 层（含「源文件」这一层）。再深的目录找东西反而更慢。",
                owner: this);
            return;
        }

        var name = await PromptAsync("新建文件夹", "名字不能带路径分隔符。", string.Empty);
        if (name is null)
        {
            return;
        }

        if (!IsValidName(name))
        {
            ShowInvalidNameTip();
            return;
        }

        try
        {
            var target = Path.Combine(targetParent, name);
            if (Directory.Exists(target) || File.Exists(target))
            {
                TipToast.Show(TipToastSeverity.Warning, "同名文件夹已存在", name, owner: this);
                return;
            }

            Directory.CreateDirectory(target);
            InvalidateFolderSummaries();
            Fill();
            TipToast.Show(TipToastSeverity.Success, "文件夹已创建", name, owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 建不出来就是建不出来（没权限/名字非法），不打断浏览。
            TipToast.Show(TipToastSeverity.Error, "新建文件夹失败", error.Message, owner: this);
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
            ShowInvalidNameTip();
            return;
        }

        try
        {
            var parent = Path.GetDirectoryName(directoryPath)!;
            var target = Path.Combine(parent, input);
            if (Directory.Exists(target) || File.Exists(target))
            {
                TipToast.Show(TipToastSeverity.Warning, "同名文件夹已存在", input, owner: this);
                return;
            }

            Directory.Move(directoryPath, target);
            InvalidateFolderSummaries();
            Fill();
            TipToast.Show(TipToastSeverity.Success, "已重命名", input, owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 同上：改名失败不打断浏览。
            TipToast.Show(TipToastSeverity.Error, "重命名失败", error.Message, owner: this);
        }
    }

    private async Task DeleteFolderAsync(string name, string directoryPath)
    {
        // 确认框里写明**有多少项**，不然「删除文件夹」听着像只删空目录。
        var itemCount = 0;
        try
        {
            itemCount = Directory.EnumerateFileSystemEntries(directoryPath, "*", SearchOption.AllDirectories).Count();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 数不出来就按 0 报，确认框里少一个数字不影响判断。
        }

        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "删除文件夹",
            $"确定删除「{name}」吗？\n\n"
            + $"这里面有 {itemCount} 个文件/子目录，会**一起移到回收站**。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteDirectory(directoryPath);
            InvalidateFolderSummaries();
            Fill();
            TipToast.Show(TipToastSeverity.Success, "文件夹已删除", name, owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 被占用/没权限：什么都不删（回收站失败绝不回退成直接删）。
            TipToast.Show(TipToastSeverity.Error, "删除失败", error.Message, owner: this);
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

    /// <summary>输入的名字不合法时给一句原因；不然弹窗关掉后什么都没发生。</summary>
    private void ShowInvalidNameTip()
    {
        TipToast.Show(
            TipToastSeverity.Warning,
            "名字不合法",
            "不能包含 \\ / : * ? \" < > |，也不能以点或空格结尾。",
            owner: this);
    }

    /// <summary>
    /// 固定的第一/二层锁死（用户 2026-12-01：「1层2层我们定好的不准改名和换位置」）。
    /// 只锁分类表里列出的名字：用户在根目录自建的目录和 `立绘/绮` 这类用户层照常能整理。
    /// </summary>
    private static bool IsLockedFolder(string relativePath)
        => SourceFileTaxonomy.IsLockedFolder(relativePath);

    private static bool IsInsideArchive(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return false;
        }

        var parts = relativePath.Split('/');
        return IsArchiveFolderName(parts[0]);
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
        // 移动模式不框选：那时手里的东西已经定了，再选一层只会混乱（和主窗口同一条）。
        if (_moveSession is not null || IsInsideArchive(_relativePath) || BrowserHost.CardsHost is not { } cardsHost)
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
        ToolboxLog.Info($"[框选] 松开，命中 {hit.Count} 张卡");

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

            // 固定层和只读区不参与多选（骨架不该被批量删除）；
            // 判断按**这一项自己**的路径来，不按当前目录。
            if (IsLockedPath(path) || IsInsideArchive(GetRelativePath(path)))
            {
                continue;
            }

            _selection.Add(path);
        }

        ToolboxLog.Info($"[多选] 已选中 {_selection.Count} 项");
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
        // 移动模式下单击不是"选"也不是"进"，什么都不做（跟着的点击行为由各卡片自己判）。
        if (_moveSession is not null)
        {
            return false;
        }

        if (_selection.Count == 0)
        {
            return false;
        }

        // 只读的规整前原件和固定骨架都不参与多选：它们只能打开/查看，不能被批量删/移。
        if (IsLockedPath(path) || IsInsideArchive(GetRelativePath(path)))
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
                // 选中时角标换成移动强调色 —— 只改这一行字，卡片结构一个字都不动。
                badge.Block.Foreground = new SolidColorBrush(MoveAccent);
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
            badge.Block.Foreground = new SolidColorBrush(badge.NormalColor);
            if (badge.Icon is not null)
            {
                badge.Icon.Visibility = Visibility.Visible;
            }
        }

        // 选中数变了，常驻提示跟着改（有选中显示，没选中关掉）。
        UpdateSelectionTip();
    }

    /// <summary>Esc：先退移动模式，再关预览，最后取消多选；都没有就不吃这一下（留给外层）。</summary>
    private bool HandleEscape()
    {
        if (_moveSession is not null)
        {
            EndMove(reason: "Esc");
            return true;
        }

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

    /// <summary>
    /// 多选动作卡（删除 / 移动）：和「新建文件夹」卡同一个形状的扁卡。
    ///
    /// 【为什么复用扁卡而不是做工具条】用户 2026-12-01：「可选动作就作为扁框
    /// 出现在前面，此时隐藏新建文件夹，把动作都放在前面」。
    /// </summary>
    private Button CreateSelectionActionCard(
        string title,
        string subtitle,
        string glyph,
        Windows.UI.Color accent,
        Func<Task> action)
    {
        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        content.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 48, 0),
            Children =
            {
                CardShell.CreateTitle(title, accent, 14),
                CardShell.CreateSubtitle(subtitle)
            }
        });

        content.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            Opacity = 0.75,
            Foreground = new SolidColorBrush(accent),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var card = CardShell.CreateFlatCard($"__source_action_{title}__", content);
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        card.Click += async (_, _) =>
        {
            // ⚠️ 必须先让出这一拍，再执行动作：动作会重铺卡片，重铺会把
            // **这张正在被点击的卡**从可视化树里删掉，在自己的 Click 栈上删掉自己，
            // 后面的话（比如进移动模式要弹的常驻提示）就跑不到了
            //（2026-12-01 用户报「批量移动常驻 tips 没有」就是这个）。
            await Task.Yield();
            await action();
        };

        ToolTipService.SetToolTip(card, subtitle);
        return card;
    }

    // ---------------- 移动模式（用户 2026-12-01） ----------------
    //
    // 【为什么不用弹窗】用户 2026-12-01：「这个移动弹窗做的有点不好，我觉得可以复用
    // 现有结构，额外做一个《移动到此处》的卡」。弹窗是冷冰冰的相对路径列表
    //（`周边/同人授权`），看不出目标在哪、里面有什么，层一深还要滚半天。
    //
    // 【最终形态（394f5cf 那版）】不是给每张文件夹卡挂按钮，而是：
    //   · 第一张卡变成「移动到此处」，代表**当前这一层**；
    //   · 文件卡点不动（"无法打开具体的素材"），目录卡照样能进（否则只能原地打转）；
    //   · 「新建文件夹」保留（搬的时候先建个目标目录很常见）；
    //   · ← ↑ 照常导航，Esc 取消。

    /// <summary>当前仓库层数（根 = 1）。</summary>
    private int CurrentDepth =>
        string.IsNullOrEmpty(_relativePath) ? 1 : _relativePath.Split('/').Length + 1;

    /// <summary>
    /// 这个目录能不能当移动落点。
    ///
    /// 排除：
    /// · **根和大类**（「源文件/」本身、「源文件/设定」）—— 往那一层直接扔散件等于没分类；
    /// · 规整前原件（只读区）；
    /// · 被移动的文件夹自己 + 它的子目录（移进自己等于丢文件）。
    ///
    /// ⚠️ 固定二层**可以放**（`设定/角色`、`音频/BGM`…）—— 它本来就是装东西的格子。
    /// 别在这里复用"锁定"口径：那个说的是"不能改名/删除"，比这里严一层。
    /// </summary>
    private bool CanDropIntoFolder(string directoryPath)
    {
        if (_moveSession is not { } session)
        {
            return false;
        }

        var relative = GetRelativePath(directoryPath);
        if (IsInsideArchive(relative))
        {
            return false;
        }

        // 根 = 空相对路径；固定的第一层大类 = 一段且名字在分类表里。
        // 用户自己在大类下面/根目录建的目录照常能当落点（和主窗口 IsSourceTopCategory 口径一致）。
        if (string.IsNullOrEmpty(relative) ||
            (relative.IndexOf('/') < 0 && SourceFileTaxonomy.IsFixedCategory(relative)))
        {
            return false;
        }

        if (!session.HasDirectory)
        {
            return true;
        }

        var target = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        foreach (var entryPath in session.EntryPaths)
        {
            if (!Directory.Exists(entryPath))
            {
                continue;
            }

            var source = Path.GetFullPath(entryPath).TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (target.StartsWith(source, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 进入移动模式：记下要搬的东西，重铺当前目录（第一张变成「移动到此处」），
    /// 并弹一条**常驻**提示 —— 拖着东西的人不该靠记忆判断现在是不是移动模式。
    /// </summary>
    private void BeginMove(SourceMoveSession session)
    {
        _moveSession = session;
        ToolboxLog.Info($"[移动] 进入移动模式：{session.DisplayName}（{session.EntryPaths.Count} 项）");
        Fill();
        PlayLayerSlide(forward: true);

        TipToast.DismissHandle(_moveTipHandle);
        _moveTipHandle = TipToast.ShowPersistent(
            TipToastSeverity.Info,
            $"正在移动：{session.DisplayName}",
            "点「移动到此处」放到这一层；← ↑ 照常走目录，Esc 取消。",
            owner: this);
        // ⚠️ ShowPersistent 失败时返回的是 TipToastHandle.None（不是 null），看 IsValid。
        ToolboxLog.Info(
            $"[移动] 常驻提示：{(_moveTipHandle is { IsValid: true } ? "已显示" : "创建失败（TipToast 没 Attach？）")}");
    }

    /// <summary>退出移动模式（完成或取消都走这里，幂等）。</summary>
    private void EndMove(bool refresh = true, string? reason = null)
    {
        if (_moveSession is null && _moveTipHandle is null)
        {
            return;
        }

        ToolboxLog.Info(
            $"[移动] 退出移动模式：{_moveSession?.DisplayName ?? "（无）"}"
            + $"（原因：{reason ?? "未标注"}）");

        _moveSession = null;
        TipToast.DismissHandle(_moveTipHandle);
        _moveTipHandle = null;

        if (refresh)
        {
            Fill();
        }
    }

    /// <summary>右键「移动到…」的入口：不弹窗，直接进移动模式。</summary>
    private void BeginMoveFromEntry(string fullPath, bool isDirectory)
    {
        var name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar));

        // 一个能放的自建目录都没有 → 进了移动模式也无处可去。
        // 固定的一、二层不收散件，所以"还没有自建文件夹"是常见状态，提示要直接说清该干什么。
        if (CollectTargetFolders([fullPath]).Count == 0)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "还没有能放的地方",
                "固定的第一、二层只读。先在某个分类下面建一个自己的文件夹，再往里移动。",
                owner: this);
            return;
        }

        BeginMove(new SourceMoveSession([fullPath], name, isDirectory));
    }

    /// <summary>多选「移动」：把选中的项一起放进移动模式。</summary>
    private Task BeginMoveFromSelectionAsync()
    {
        if (_selection.Count == 0)
        {
            return Task.CompletedTask;
        }

        // 锁定的第一/二层不会进选中集合（框选时已过滤），这里再兜一道。
        var paths = _selection
            .Where(path => !IsLockedPath(path) && !IsInsideArchive(GetRelativePath(path)))
            .ToList();
        if (paths.Count == 0)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "固定的第一、二层不能移动",
                "它们是分类骨架，只能往里放东西。",
                owner: this);
            return Task.CompletedTask;
        }

        var hasDirectory = paths.Any(Directory.Exists);
        var display = paths.Count == 1
            ? Path.GetFileName(paths[0].TrimEnd(Path.DirectorySeparatorChar))
            : $"{paths.Count} 项";

        if (CollectTargetFolders(paths).Count == 0)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "还没有能放的地方",
                "固定的第一、二层只读。先在某个分类下面建一个自己的文件夹，再往里移动。",
                owner: this);
            return Task.CompletedTask;
        }

        // 选中集合先清掉：移动模式自己会重铺，留着选中会叠出两套动作卡。
        _selection.Clear();
        BeginMove(new SourceMoveSession(paths, display, hasDirectory));
        return Task.CompletedTask;
    }

    /// <summary>
    /// 「移动到此处」卡：移动模式里摆在**第一位**的那张扁卡，代表当前这一层。
    /// </summary>
    private Button CreateMoveHereCard()
    {
        var moveTarget = _moveSession?.DisplayName ?? "这个文件";
        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        content.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                CardShell.CreateTitle("移动到此处", MoveAccent, 14),
                CardShell.CreateSubtitle("就放在当前这一层")
            }
        });

        content.Children.Add(new FontIcon
        {
            // ⚠️ 转义必须是一个反斜杠：写成 "\\uE8C8" 渲染出来是 6 个方框
            //（2026-12-01 用户截图报的「乱码」就是这个）。
            Glyph = "\uE8B7", // 文件夹
            FontSize = 14,
            Opacity = 0.75,
            Foreground = new SolidColorBrush(MoveAccent),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var card = CardShell.CreateFlatCard("__move_here__", content);
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        // 搬完会重铺，把这张卡自己删掉 —— 先让出这一拍。
        card.Click += async (_, _) =>
        {
            await Task.Yield();
            MoveInto(CurrentPath);
        };

        ToolTipService.SetToolTip(card, $"把「{moveTarget}」移进当前这个目录");
        return card;
    }

    /// <summary>
    /// 「这一层不能放」说明卡：站在根目录/第一层大类时顶替「移动到此处」。
    /// 不做成可点的卡 —— 它只是解释为什么没有「移动到此处」，免得以为功能坏了。
    /// </summary>
    private Button CreateMoveBlockedCard()
    {
        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        content.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                CardShell.CreateTitle("这一层不能放", null, 14),
                CardShell.CreateSubtitle("进到分类里面就能放")
            }
        });

        var card = CardShell.CreateFlatCard("__move_blocked__", content);
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        // 不挂 Click、不挂右键菜单：它就是个说明牌。
        card.IsEnabled = false;
        ToolTipService.SetToolTip(
            card,
            "「源文件」根目录和第一层大类（图像/设定…）不能直接放东西；进到分类里面就可以。");
        return card;
    }

    /// <summary>执行搬到某个目录（移动模式里点「移动到此处」）。支持一次搬多个。</summary>
    private void MoveInto(string targetDirectory)
    {
        if (_moveSession is not { } session)
        {
            return;
        }

        if (!CanDropIntoFolder(targetDirectory))
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "不能移到这里",
                session.HasDirectory ? "不能移进它自己或它的子目录。" : "这个位置不允许放东西。",
                owner: this);
            return;
        }

        var relativeTarget = GetRelativePath(targetDirectory);
        var location = string.IsNullOrEmpty(relativeTarget) ? "源文件" : $"源文件/{relativeTarget}";

        var moved = 0;
        var failures = new List<string>();

        try
        {
            Directory.CreateDirectory(targetDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TipToast.Show(TipToastSeverity.Error, "移动失败", "目标目录建不出来。", owner: this);
            EndMove(reason: "目标目录建不出来");
            return;
        }

        foreach (var entryPath in session.EntryPaths)
        {
            var name = Path.GetFileName(entryPath.TrimEnd(Path.DirectorySeparatorChar));
            var targetPath = Path.Combine(targetDirectory, name);

            if (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                failures.Add($"{name}（目标里已有同名项）");
                continue;
            }

            try
            {
                if (Directory.Exists(entryPath))
                {
                    Directory.Move(entryPath, targetPath);
                }
                else if (File.Exists(entryPath))
                {
                    File.Move(entryPath, targetPath);
                }
                else
                {
                    failures.Add($"{name}（已经不在了）");
                    continue;
                }

                moved++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{name}（{error.Message}）");
            }
        }

        if (moved > 0)
        {
            InvalidateFolderSummaries();
        }

        EndMove(reason: moved > 0 ? $"搬完 {moved} 项" : "一项都没搬成");

        if (moved > 0)
        {
            TipToast.Show(
                TipToastSeverity.Success,
                "已移动",
                moved == 1 ? $"{session.DisplayName} → {location}" : $"{moved} 项 → {location}",
                owner: this);
        }

        if (failures.Count > 0)
        {
            ToolboxLog.Info($"[移动] {failures.Count} 项没搬成 —— {string.Join("；", failures)}");
            TipToast.Show(
                TipToastSeverity.Warning,
                failures.Count == session.EntryPaths.Count ? "一项都没搬成" : $"{failures.Count} 项没搬成",
                string.Join("；", failures.Take(3)),
                owner: this);
        }
        else if (moved > 0)
        {
            ToolboxLog.Info($"[移动] 搬完 {moved} 项 → {location}");
        }
    }

    /// <summary>
    /// 维护多选常驻提示：有选中就显示「已选中 N 项」，没有就关掉。
    ///
    /// 【为什么用常驻】用户 2026-12-01：「给多选模式也加一个常驻tips吧」——
    /// 多选是个"模式"，进去之后单击语义变了（不再是打开）。没提示的话
    /// 用户很容易忘了自己在多选里，点一下发现没打开还以为坏了。
    /// </summary>
    private void UpdateSelectionTip()
    {
        if (_selection.Count == 0)
        {
            TipToast.DismissHandle(_selectionTipHandle);
            _selectionTipHandle = null;
            return;
        }

        var title = $"已选中 {_selection.Count} 项";
        const string message = "单击卡片加选 / 再点一次取消；Esc 退出多选";

        if (_selectionTipHandle is { IsValid: true })
        {
            TipToast.UpdateHandle(_selectionTipHandle, title, message);
            return;
        }

        _selectionTipHandle = TipToast.ShowPersistent(
            TipToastSeverity.Info,
            title,
            message,
            owner: this);
    }

    private async Task DeleteSelectedAsync()
    {
        // 兜一道：只读归档/固定层绝不能进批量删除（旧快照或异常状态也不放行）。
        var targets = _selection
            .Where(path => !IsLockedPath(path) && !IsInsideArchive(GetRelativePath(path)))
            .ToList();
        if (targets.Count == 0)
        {
            return;
        }

        // 确认框里列出前几项 —— 只报个数字的话，用户不知道自己要删的是什么。
        var preview = string.Join(
            "\n",
            targets.Take(5).Select(path => "· " + Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))));
        if (targets.Count > 5)
        {
            preview += $"\n……还有 {targets.Count - 5} 项";
        }

        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            $"删除选中的 {targets.Count} 项",
            $"确定删除这些吗？\n\n{preview}\n\n会移到回收站，需要的话还能捞回来。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        ToolboxLog.Info($"[删除] 批量删除：{targets.Count} 项");

        var deleted = 0;
        var failures = new List<string>();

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
                else
                {
                    continue;
                }

                deleted++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{Path.GetFileName(path)}（{error.Message}）");
            }
        }

        _selection.Clear();
        InvalidateFolderSummaries();
        Fill();

        if (deleted > 0)
        {
            TipToast.Show(TipToastSeverity.Success, "已删除", $"{deleted} 项", owner: this);
        }

        if (failures.Count > 0)
        {
            ToolboxLog.Info($"[删除] {failures.Count} 项没删掉 —— {string.Join("；", failures)}");
            TipToast.Show(
                TipToastSeverity.Warning,
                $"{failures.Count} 项没删掉",
                string.Join("；", failures.Take(3)),
                owner: this);
        }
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

    /// <summary>一次查重还没跑完时不再开第二批（按钮可连点，两份扫描互相抢对话框）。</summary>
    private bool _isDuplicateScanning;

    private async Task RunDuplicateScanAsync()
    {
        if (string.IsNullOrEmpty(_projectRoot) || _isDuplicateScanning)
        {
            return;
        }

        _isDuplicateScanning = true;
        _duplicateService ??= new SourceDuplicateScanService();

        IReadOnlyList<DuplicateGroup> groups;
        try
        {
            groups = await _duplicateService.ScanAsync(_projectRoot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn("源文件查重失败。", error);
            TipToast.Show(TipToastSeverity.Error, "查重失败", error.Message, owner: this);
            return;
        }
        finally
        {
            _isDuplicateScanning = false;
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
                    InvalidateFolderSummaries();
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
            TipToast.Show(
                TipToastSeverity.Info,
                "没有可清除的",
                "这次结果里没有还能删的源文件区副本。",
                owner: this);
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

        // ⚠️ 这个结果弹窗里的「删除」会先删掉某一份，但 groups 是弹窗打开时的旧快照。
        // 确认期间也可能有文件被外部删掉。必须按「现在还在的文件」重新挑保留项 ——
        // 否则原来选中的保留项若已经没了，会把剩下的最后一份也删掉。
        targets = CollectClearTargets(groups);
        if (targets.Count == 0)
        {
            return;
        }

        // 一次批量送进回收站（和主窗口同一条路）：逐文件调 SHFileOperation
        // 几百份会卡住 UI，也弹不出一次进度。
        var pathsToClear = targets.Select(target => target.FullPath).ToList();
        await Task.Run(() =>
        {
            try
            {
                RecycleBinUtility.DeleteAll(pathsToClear);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 批量里有一个失败会返回错误码，但其余照删；下面按“文件还在不在”统计。
            }
        });

        var deleted = 0;
        var failed = 0;
        foreach (var path in pathsToClear)
        {
            if (File.Exists(path))
            {
                failed++;
            }
            else
            {
                deleted++;
            }
        }

        _selection.Clear();
        InvalidateFolderSummaries();
        Fill();

        if (failed == 0)
        {
            TipToast.Show(
                TipToastSeverity.Success,
                "已清除重复",
                $"移到回收站 {deleted} 个源文件区文件。",
                owner: this);
        }
        else
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "有一部分没删掉",
                $"移到回收站 {deleted} 个，{failed} 个被占用或没权限。",
                owner: this);
        }
    }

    private static List<DuplicateFileEntry> CollectClearTargets(IReadOnlyList<DuplicateGroup> groups)
    {
        var targets = new List<DuplicateFileEntry>();

        foreach (var group in groups)
        {
            // 只算还在盘上的源文件区副本：旧快照里已经被单行删除/外部删掉的不参与，
            // 否则「保留创建时间最早的那份」可能选中一个已经不存在的路径，连带删掉最后一份。
            var sourceEntries = group.Files
                .Where(entry => entry.IsSourceSide && File.Exists(entry.FullPath))
                .ToList();
            if (sourceEntries.Count == 0)
            {
                continue;
            }

            if (group.Kind == DuplicateGroupKind.CrossRegion)
            {
                // 素材区那份也得还在：外部删/改名后它就不是“素材区已有”，不能清源文件。
                if (!group.Files.Any(entry => !entry.IsSourceSide && File.Exists(entry.FullPath)))
                {
                    continue;
                }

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
    ///   · 规整前原件（只读区）；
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
                // 根和固定的第一层大类不能放（固定二层才是装东西的格子）；归档不参与移动。
                if (IsArchiveFolderName(parts[0]) ||
                    (parts.Length == 1 && SourceFileTaxonomy.IsFixedCategory(parts[0])))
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
