using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 「文本」分区：以表格展示、检索和编辑章节正文的工作台。
/// 章节选择与剧情编辑器共用 <c>last-view.json</c> 的 <c>StoryChapterCode</c>；
/// 搜索覆盖整个项目的正文与说话人，命中其他章节时可切换并定位。
/// </summary>
public sealed partial class TextTablePage : UserControl
{
    /// <summary>输入停止多久之后才真的搜（防抖）。</summary>
    private const int SearchDebounceMilliseconds = 150;

    // ---------------- 宿主注入 ----------------

    private ProjectInfo? _project;
    private IReadOnlyList<ChapterInfo> _chapters = [];
    private TextTableService? _service;
    private Func<string, Brush?>? _resolveSpeakerBrush;

    /// <summary>说话人显示名（`Xia` → 夏疏影）。查不到返回 null，页面退回原始写法。</summary>
    private Func<string, string?>? _resolveSpeakerDisplayName;

    /// <summary>把输入的显示名或代号解析为角色卡代号；对不上角色卡返回 null，由调用方原样保存。</summary>
    private Func<string, string?>? _resolveSpeakerStorage;

    // ---------------- 页面状态 ----------------

    private string? _chapterCode;
    private List<TextTableRow> _chapterRows = [];
    private List<TextTableRow> _displayRows = [];
    private TextTableRow? _selectedRow;
    private string? _chapterLoadError;

    private readonly Dictionary<string, TextTableRowFactory.RowVisual> _rowVisuals =
        new(StringComparer.OrdinalIgnoreCase);

    private DispatcherQueueTimer? _searchTimer;
    private bool _isSearching;
    private bool _searchTruncated;

    /// <summary>
    /// 搜索请求号：每次 ApplySearchAsync +1。后台读/后台匹配回来发现号变了就丢掉，
    /// 防连续输入 / 切选项时旧结果盖掉新结果。
    /// </summary>
    private int _searchRequestVersion;

    /// <summary>数据代次：每次重进页面 / 重新读盘 / 保存修改 +1，异步读取结果回来时据此判断是否过期。</summary>
    private int _dataGeneration;

    /// <summary>上一次 Initialize 的项目路径：同一项目重进保留搜索词，换项目才清掉。</summary>
    private string? _initializedProjectPath;

    /// <summary>本轮铺表的首帧总计时（从设 ItemsSource 到首次 LayoutUpdated）。</summary>
    private readonly Stopwatch _renderWatch = new();

    /// <summary>同步段（算行 + 统计 + 清旧 ItemsSource）的耗时。</summary>
    private long _renderSyncMilliseconds;

    /// <summary>给 RowsRepeater 赋 ItemsSource 这一步本身的耗时（判断是不是赋值时同步布局了）。</summary>
    private double _renderSourceSetMilliseconds;

    /// <summary>本轮 ItemsRepeater 首帧实例化的行数（视口 + 预取区）。</summary>
    private int _realizedRowCount;

    /// <summary>本轮实例化这些行花在 CreateRowElement 上的时间。</summary>
    private double _realizedBuildMilliseconds;

    /// <summary>本轮要铺的总行数（日志用）。</summary>
    private int _renderTotalRows;

    /// <summary>首帧 LayoutUpdated 时补写一次铺表性能日志。</summary>
    private bool _renderLogPending;

    /// <summary>
    /// 这一轮铺表结束后要滚到的行（「定位到这句」/ 选中行）。重铺会把它清掉。
    /// </summary>
    private string? _pendingScrollKey;

    /// <summary>当前选中行对应的那份视觉。只改它和下一次选中的那一行，不再全表刷底色。</summary>
    private TextTableRowFactory.RowVisual? _selectedRowVisual;

    /// <summary>搜索命中正文的行键，创建行视觉时据此加粗。</summary>
    private HashSet<string>? _highlightKeys;

    // ---------------- 语音标识 / 标注 ----------------

    /// <summary>
    /// 标注范围：只改标记列，不筛选表格行。判据与 <see cref="VoiceCoverageService"/> 共用。
    /// </summary>
    private enum VoiceMarkScope
    {
        None,

        /// <summary>当前语种没配（不管别的语种有没有）—— 标 ❌。</summary>
        Missing,

        /// <summary>当前语种没配、但别的语种配过 —— 只标这一部分 ❌，补对仗用。</summary>
        LanguageMissing
    }

    /// <summary>语音视图（语种列表 + 映射 + 文件存在性）。null = 没有可用的语音数据。</summary>
    private TextVoiceIndicatorSource? _voiceIndicator;

    /// <summary>标识看的是哪个语种。null = 标识关闭（默认不显示 ✅ / ❌）。</summary>
    private string? _voiceLanguage;

    /// <summary>标注范围：None = 只显示 ✅；Missing / LanguageMissing = 同时给没配的行打 ❌。</summary>
    private VoiceMarkScope _voiceMark = VoiceMarkScope.None;

    /// <summary>
    /// 「在别的语种里配过」的行 Id 集合。按需构建，换语种 / 设置完语音就置空。
    /// 标注"语种缺失"和统计共用一份，避免每行去翻整张映射。
    /// </summary>
    private HashSet<string>? _rowsVoicedInOtherLanguages;

    // ---------------- 行内编辑状态 ----------------

    /// <summary>双击编辑的是哪一格：正文 / 说话人（两格共用同一个浮层输入框）。</summary>
    private enum EditTarget
    {
        Text,
        Speaker
    }

    private TextTableRow? _editingRow;
    private TextTableRowFactory.RowVisual? _editingRowVisual;
    private EditTarget _editingTarget = EditTarget.Text;

    /// <summary>编辑框盖住的那个格子里被临时藏起来的文字。</summary>
    private TextBlock? _editingBlock;

    /// <summary>打开编辑时那一格显示的文字：提交时和它比，没变就不写盘。</summary>
    private string _editingOriginalValue = string.Empty;

    /// <summary>程序主动收起编辑框时置位，挡住隐藏 <c>CellEditor</c> 触发的 LostFocus 重复提交。</summary>
    private bool _suppressLostFocusCommit;

    /// <summary>单行编辑撤销栈最多保留多少步（本次停留文本页内）。</summary>
    private const int MaxRowEditUndoSteps = 100;

    /// <summary>单行编辑改的是哪一格。</summary>
    private enum RowEditUndoKind
    {
        Text,
        Speaker
    }

    /// <summary>一步可撤销的单行编辑：改的是哪章哪一句的哪一格、改之前存的值是什么。</summary>
    private sealed record RowEditUndoEntry(
        string ChapterCode,
        string StableRowId,
        string RowName,
        RowEditUndoKind Kind,
        string BeforeValue);

    /// <summary>本次停留期间提交成功的单行编辑（正文 / 说话人），末尾是最近一步。</summary>
    private readonly List<RowEditUndoEntry> _rowEditUndoHistory = [];

    public TextTablePage()
    {
        InitializeComponent();

        // 输入停顿后再触发搜索，避免每次按键都扫描全项目。
        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(SearchDebounceMilliseconds);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => _ = ApplySearchAsync();

        HeaderRow.Children.Add(TextTableRowFactory.CreateHeader());

        // 只造视口附近的行：数据行直接给 ItemsRepeater，自定义 IElementFactory 负责
        // 造行 / 回收；行高固定 34，布局用 StackLayout 才启用 UI 虚拟化。
        RowsRepeater.Layout = new StackLayout { Orientation = Orientation.Vertical };
        RowsRepeater.ItemTemplate = new TextTableRowElementFactory(this);
        RowsRepeater.LayoutUpdated += (_, _) => LogRenderFirstFrameIfPending();
        RowsScrollViewer.ViewChanged += RowsScrollViewer_ViewChanged;
    }

    // ---------------- 对外 ----------------

    /// <summary>这个页面所在的窗口（导出 CSV 要拿它的句柄做模态）。</summary>
    public Window? HostWindow { get; set; }

    /// <summary>当前显示的是哪一章。</summary>
    public string? CurrentChapterCode => _chapterCode;

    /// <summary>页面切换了章节，宿主据此更新分区章节记忆。</summary>
    internal event EventHandler<string>? ChapterChanged;

    /// <summary>请求在剧情编辑器中打开并定位到指定行。</summary>
    internal event EventHandler<TextTableRow>? OpenRowRequested;

    /// <summary>正文被改过（宿主据此让剧情编辑器重新读，免得它下次保存把改动盖掉）。</summary>
    internal event EventHandler<string>? TextSaved;

    /// <summary>请求切换到语音页并定位到指定行；页面切换与数据读取由宿主处理。</summary>
    internal event EventHandler<TextTableRow>? OpenVoiceRequested;

    /// <summary>
    /// 请求给指定行挂 wav，不切换页面。多语种时
    /// <see cref="TextVoiceSetRequest.Language"/> 是子菜单选定的语种；单语种时为 null。
    /// </summary>
    internal event EventHandler<TextVoiceSetRequest>? SetVoiceRequested;

    /// <summary>
    /// 进分区时调用：给数据、给服务、给章节，然后铺表。
    /// </summary>
    /// <param name="chapterCode">要显示哪一章；null / 找不到 = 第一章。</param>
    /// <param name="voiceIndicator">
    /// 语音标识 / 标注的视图（语种 + 映射 + 存在性）。null = 这个项目没有语音数据，
    /// 菜单里只剩一句说明；标识默认关闭。
    /// </param>
    internal void Initialize(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        TextTableService service,
        string? chapterCode,
        Func<string, Brush?>? resolveSpeakerBrush,
        Func<string, string?>? resolveSpeakerDisplayName,
        Func<string, string?>? resolveSpeakerStorageValue,
        TextVoiceIndicatorSource? voiceIndicator)
    {
        // 上次停在这个页面时可能还开着一个编辑框；先把那笔输入提交到旧项目再换上下文。
        CancelEdit(commit: true);
        _dataGeneration++;
        _searchTimer?.Stop();
        ClearRowEditUndoHistory();
        var projectChanged = _initializedProjectPath is not null &&
            !string.Equals(_initializedProjectPath, project.Path, StringComparison.OrdinalIgnoreCase);
        _initializedProjectPath = project.Path;

        _project = project;
        _chapters = chapters;
        _service = service;
        _resolveSpeakerBrush = resolveSpeakerBrush;
        _resolveSpeakerDisplayName = resolveSpeakerDisplayName;
        _resolveSpeakerStorage = resolveSpeakerStorageValue;

        _voiceIndicator = voiceIndicator;
        _voiceLanguage = null;
        _voiceMark = VoiceMarkScope.None;
        _rowsVoicedInOtherLanguages = null;
        UpdateVoiceIndicatorButton();
        BuildVoiceIndicatorMenu();

        _chapterCode = ResolveChapterCode(chapterCode);
        // 全项目行缓存可在多次进入页面间复用；按章节文档 + TODO 的元数据指纹判断是否失效。
        var fingerprint = BuildAllRowsFingerprint();
        if (!string.Equals(_allRowsFingerprint, fingerprint, StringComparison.Ordinal))
        {
            InvalidateAllRowsCache();
        }
        else if (_allRows is not null)
        {
            // 复用行缓存时清空上次的检查结果，重新进入页面后保持“尚未检查”状态。
            _allRows = _allRows.Select(row => row with { Issues = null }).ToList();
            _allRowsReuseLogged = false;
        }
        _allRowsFingerprint = fingerprint;
        _selectedRow = null;

        // 进页面先清理搜索、只看问题和检查状态；同一项目保留搜索词并按新数据重搜，
        // 换项目时清空搜索框。
        _isSearching = false;
        _searchTruncated = false;
        _highlightKeys = null;
        _displayRows = [];
        _searchTimer?.Stop();
        ClearIssues();
        if (projectChanged && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
        }
        ClearSearchButton.Visibility = string.IsNullOrWhiteSpace(SearchBox.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        _searchTimer?.Stop();

        // 撤销替换只对同一个项目有效；换了项目，旧项目的备份和按钮不能还留在这里。
        if (!string.Equals(
                _lastReplaceProjectPath ?? string.Empty,
                project.Path ?? string.Empty,
                StringComparison.OrdinalIgnoreCase))
        {
            _lastReplace = null;
            _lastReplaceProjectPath = null;
            UndoReplaceButton.Visibility = Visibility.Collapsed;
        }
        else if (_lastReplace is not null)
        {
            UndoReplaceButton.Visibility = Visibility.Visible;
        }

        BuildChapterMenu();
        LoadChapterRows();
        RenderRows();
        ToolboxLog.Info($"[文本] 打开文本页：章节 {_chapterCode ?? "无"}，{_chapterRows.Count} 行");

        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            // 按本次读取的数据重新执行保留的搜索词。
            _ = ApplySearchAsync();
        }
    }

    /// <summary>重新从磁盘读（刷新按钮 / 外部改过文件）。</summary>
    public void Reload()
    {
        ToolboxLog.Info("[文本] 刷新文本页");
        CancelEdit(commit: true);
        _dataGeneration++;
        _searchTimer?.Stop();
        ClearRowEditUndoHistory();

        // 同时重新枚举章节列表，以反映外部新增或删除的章节。
        if (_project is not null && ProjectWorkspaceService is { } workspace)
        {
            try
            {
                _chapters = workspace.GetChapters(_project);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn("[文本] 刷新章节列表失败，沿用上次的列表。", error);
            }

            var resolved = ResolveChapterCode(_chapterCode);
            if (!string.Equals(_chapterCode, resolved, StringComparison.OrdinalIgnoreCase))
            {
                _chapterCode = resolved;
                _selectedRow = null;
            }

            BuildChapterMenu();
        }

        InvalidateAllRowsCache();
        _allRowsFingerprint = BuildAllRowsFingerprint();
        // 重新读盘后旧的问题标记可能失效，一并清空。
        ClearIssues();
        LoadChapterRows();
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            _ = ApplySearchAsync();
        }
        else
        {
            // 刷新回当前章视角，清掉搜索高亮。
            _searchTruncated = false;
            _highlightKeys = null;
            RenderRows();
        }
    }

    // ---------------- 杂项 ----------------

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => Reload();

    /// <summary>表格滚动时提交并收起行内编辑，避免编辑框停留在滚动前的屏幕位置。</summary>
    private void RowsScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (CellEditor.Visibility == Visibility.Visible)
        {
            CancelEdit(commit: true);
        }
    }

    /// <summary>
    /// 页面隐藏时收尾：提交行内编辑并释放视口行视觉；全项目行缓存保留供下次按指纹复用。
    /// </summary>
    public void CloseTransientState()
    {
        ToolboxLog.Info("[文本] 离开文本页");
        CancelEdit(commit: true);
        _searchTimer?.Stop();
        _dataGeneration++;
        _pendingScrollKey = null;
        _renderLogPending = false;
        RowsRepeater.ItemsSource = null;
        _rowVisuals.Clear();
        _selectedRowVisual = null;
    }
}
