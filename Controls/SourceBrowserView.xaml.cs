using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

/// <summary>
/// 源文件分区视图：路径栏 + 卡片网格。按职责拆成多个 partial 文件：
/// 浏览、导入、文件操作、预览、多选、移动、查重。
/// </summary>
public sealed partial class SourceBrowserView : UserControl
{
    /// <summary>目录名是否是只读的规整前原件目录。</summary>
    private static bool IsArchiveFolderName(string name) => SourceFileRules.IsArchiveFolderName(name);

    private readonly HashSet<string> _selection = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CardBadge> _badges = new(StringComparer.OrdinalIgnoreCase);

    private bool _isMarqueeSelecting;
    private bool _marqueeHandlersAttached;
    private string _sourceRoot = string.Empty;
    private string _projectRoot = string.Empty;
    private string _relativePath = string.Empty;

    /// <summary>非 null 表示正在移动模式，记录待移动的条目。</summary>
    private SourceMoveSession? _moveSession;

    /// <summary>移动模式的常驻提示（不自动消失，退出模式才关）。</summary>
    private TipToast.TipToastHandle? _moveTipHandle;

    /// <summary>多选模式的常驻提示。</summary>
    private TipToast.TipToastHandle? _selectionTipHandle;

    /// <summary>一次移动的上下文：待移动路径、显示名称、是否包含目录。</summary>
    private sealed record SourceMoveSession(
        IReadOnlyList<string> EntryPaths,
        string DisplayName,
        bool HasDirectory);

    /// <summary>选中态的角标文字。</summary>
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
        // 路径栏按钮由本视图处理；内嵌时整条路径栏隐藏，由主窗口转发。
        BrowserPathBar.SetFindDuplicateVisible(true);

        // 进度条上的环被点 = 取消当前进度操作（导入或查重）。
        OperationProgress.CancelRequested += Progress_CancelRequested;

        WireDrop();
        EnsureMarqueeHandlers();
        RegisterEscapeAccelerator();

        PreviewCloseButton.Click += (_, _) => ClosePreviewByUser();
        PreviewPrevButton.Click += (_, _) => ShowPreviewAt(_previewIndex - 1);
        PreviewNextButton.Click += (_, _) => ShowPreviewAt(_previewIndex + 1);
        PreviewImage.Tapped += (_, _) => ClosePreviewByUser();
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

    /// <summary>宿主日志回调；由主窗口或独立窗口在创建时设置。</summary>
    internal Action<LogKind, string>? LogAction { get; set; }

    private void LogUserAction(string message) => LogAction?.Invoke(LogKind.User, message);

    /// <summary>指向某个项目。传项目根目录，不是 <c>Assets/源文件</c>。</summary>
    public void Load(string projectRootPath)
    {
        Load(projectRootPath, startRelativePath: null);
    }

    /// <summary>指向某个项目并恢复到指定目录；目录不存在或归档被隐藏时退回根目录。</summary>
    public void Load(string projectRootPath, string? startRelativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRootPath);

        _sourceRoot = Path.Combine(
            projectRootPath,
            WorkspacePathUtility.AssetsFolderNamePublic,
            SourceFileRules.RootFolderName);
        _projectRoot = projectRootPath;
        _relativePath = NormalizeRelative(startRelativePath);

        if (!ShowArchive && IsInsideArchive(_relativePath))
        {
            ToolboxLog.Info($"[源文件视图] 「规整前原件」当前隐藏，回根目录：{_relativePath}");
            _relativePath = string.Empty;
        }

        _moveSession = null;
        TipToast.DismissHandle(_moveTipHandle);
        _moveTipHandle = null;
        _selection.Clear();
        UpdateSelectionTip();
        ClosePreview();

        EnsureCategoryFolders();
        InvalidateFolderSummaries();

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

    /// <summary>当前目录是否可以接收导入（未在只读归档中）。</summary>
    public bool CanImport => !string.IsNullOrEmpty(_sourceRoot) && !IsInsideArchive(_relativePath);

    /// <summary>
    /// 更新「显示规整前原件」开关；可见时重铺，若正停在归档内且开关关闭则回到根目录。
    /// 不可见或尚未加载时只记录开关值。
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

    /// <summary>退出移动模式、清空多选并关闭预览，释放常驻提示。</summary>
    public void ResetTransientState()
    {
        EndMove(refresh: false);
        _selection.Clear();
        UpdateSelectionTip();
        ClosePreview();
    }

    // ---------------- 对外接口 ----------------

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

    /// <summary>接收页面级 Esc 转发；返回 true 表示本次 Esc 已被处理。</summary>
    public bool HandleEscapeExternal() => HandleEscape();

    // ---------------- 导航 ----------------

    private void EnterFolder(string name)
    {
        ClearSelectionSilently();
        InvalidateFolderSummaries();
        _relativePath = string.IsNullOrEmpty(_relativePath) ? name : $"{_relativePath}/{name}";
        Fill(preserveScroll: false);
        LogUserAction($"[导航] 源文件：进入 {BuildBreadcrumb()}");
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

    /// <summary>清空选中并更新多选提示，不触发重铺。</summary>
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

        if (ShellRevealService.TryOpenFolder(path, out var error))
        {
            LogUserAction($"[打开] 资源管理器：{path}");
            return;
        }

        ToolboxLog.Warn($"打开资源管理器失败：{path}", error);
        TipToast.Show(TipToastSeverity.Error, "打不开资源管理器", "详情已写入 Log。", owner: this);
    }

    /// <summary>绝对路径 → 相对源文件根的路径（`/` 分隔）。</summary>
    private string GetRelativePath(string fullPath) => SourceFileRules.GetRelativePath(_sourceRoot, fullPath);

    /// <summary>这个绝对路径是不是固定的第一/二层。</summary>
    private bool IsLockedPath(string fullPath) => SourceFileRules.IsLockedFolder(GetRelativePath(fullPath));

    /// <summary>面包屑：`源文件 / 音频 / 语音`。</summary>
    private string BuildBreadcrumb()
    {
        if (string.IsNullOrEmpty(_relativePath))
        {
            return SourceFileRules.RootFolderName;
        }

        return SourceFileRules.RootFolderName + " / " + _relativePath.Replace("/", " / ");
    }
}
