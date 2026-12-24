using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace GalExcleTools.Controls;

/// <summary>
/// 「文本」分区：表格形态的章节文本工作台。
///
/// <para>
/// 【它和剧情编辑器的分工】编辑器负责**写**（逐句、素材、分支、预览都在那边）；
/// 这里负责**查账**：一屏看全一章、跨章搜、直接改正文、导出。
/// 需要看上下文才能决定的动作留在编辑器，看到就够的动作放这里。
/// </para>
///
/// <para>
/// 【章节为什么和编辑器同步】用户 2026-12-08：「进来后和其他语音，本地化界面一致，
/// 然后记忆和当前剧情编辑器章节保持一致，方便来回切换」。所以这个页面没有章节卡这一层：
/// 进来就是"当前那一章的表格"，换章节 = 换表格；切换章节会把记忆写回
/// <c>last-view.json</c> 的 <c>StoryChapterCode</c>，剧情编辑器下次打开就是同一章。
/// </para>
///
/// <para>
/// 【搜索为什么能跨章】这里承担整项目的正文 / 说话人搜索；剧情编辑器里原来的章节内查找已移除。
/// 搜索框默认搜**全项目**，命中来自别的章时点一下就把那一章切过来并定位过去。
/// </para>
/// </summary>
public sealed partial class TextTablePage : UserControl
{
    /// <summary>输入停止多久之后才真的搜（防抖）。</summary>
    private const int SearchDebounceMilliseconds = 150;

    // ---------------- 宿主注入 ----------------

    private ProjectInfo? _project;
    private IReadOnlyList<ChapterInfo> _chapters = [];
    private TextTableService? _service;
    private Func<string, Brush?>? _speakerBrush;

    /// <summary>说话人显示名（`Xia` → 夏疏影）。查不到返回 null，页面退回原始写法。</summary>
    private Func<string, string?>? _speakerDisplayName;

    /// <summary>
    /// 说话人存储值：用户输入的显示名（`夏疏影`）或代号（`Xia`）→ 角色卡代号。
    /// 对不上角色卡返回 null，按用户输入原样存（`梦凪` / `？` 这类本来就不是角色卡）。
    /// </summary>
    private Func<string, string?>? _speakerStorageValue;

    // ---------------- 页面状态 ----------------

    private string? _chapterCode;
    private List<TextTableRow> _chapterRows = [];
    private List<TextTableRow> _displayRows = [];
    private TextTableRow? _selectedRow;
    private string? _chapterLoadError;

    /// <summary>全项目行的缓存，只给搜索用（懒加载；按文档 / TODO 指纹失效）。</summary>
    private List<TextTableRow>? _allRows;

    /// <summary>
    /// 建立 <see cref="_allRows"/> 时读取失败被跳过的章节代号。
    /// 只要这份全项目缓存还在，统计就带「⚠ N 章读取失败」并在悬停里列出章节；
    /// 搜索 / 检查 / 全部章节替换都必须把它当回事，不能把结果当全项目。
    /// </summary>
    private List<string> _allRowsFailedChapters = [];

    /// <summary>全项目行缓存建立时，数据源（章节文档 + TODO）的指纹。</summary>
    private string? _allRowsFingerprint;

    /// <summary>这次页面停留里是否已经写过一次"复用全项目缓存"的性能日志。</summary>
    private bool _allRowsReuseLogged;

    private readonly Dictionary<string, TextTableRowFactory.RowVisual> _visuals =
        new(StringComparer.OrdinalIgnoreCase);

    private DispatcherQueueTimer? _searchTimer;
    private bool _isSearching;
    private bool _searchTruncated;

    /// <summary>
    /// 搜索请求号：每次 ApplySearchAsync +1。后台读/后台匹配回来发现号变了就丢掉，
    /// 防连续输入 / 切选项时旧结果盖掉新结果。
    /// </summary>
    private int _searchRequestVersion;

    /// <summary>
    /// 数据代次：每次重进页面 / 重新读盘 +1。异步读盘回来发现代次已经变了（换项目、
    /// 重进页面、刷新），这批结果就丢掉，不能套到新状态上。
    /// </summary>
    private int _dataGeneration;

    /// <summary>上一次 Initialize 的项目路径：同一项目重进保留搜索词，换项目才清掉。</summary>
    private string? _initializedProjectPath;

    /// <summary>本轮铺表的首帧总计时（从设 ItemsSource 到首次 LayoutUpdated）。</summary>
    private readonly Stopwatch _renderWatch = new();

    /// <summary>同步段（算行 + 统计 + 设 ItemsSource）的耗时。</summary>
    private long _renderSyncMilliseconds;

    /// <summary>给 RowsRepeater 赋 ItemsSource 这一步本身的耗时（判断是不是赋值时同步布局了）。</summary>
    private double _renderSourceSetMilliseconds;

    /// <summary>本轮 ItemsRepeater 首帧实例化的行数（视口 + 预取区，不再等于整章行数）。</summary>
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
    private TextTableRowFactory.RowVisual? _selectedVisual;

    /// <summary>
    /// 搜索结果里要加粗的行键。以前是铺完表再全表扫一遍找视觉；
    /// 分帧之后"铺完"时用户可能已经在看别处了，改成造行的时候顺手标。
    /// </summary>
    private HashSet<string>? _highlightKeys;

    // ---------------- 语音标识 / 标注（用户 2026-12-12） ----------------

    /// <summary>
    /// 标注范围：表格**不筛行**，只在标记列给"没配"的行打 ❌。
    ///
    /// 判据和语音页的「语种缺失」是同一份（<see cref="VoiceCoverageService"/>）；
    /// 区别只在展示方式 —— 用户 2026-12-12 纠正过：这里要"标注"，不是"只看"。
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
    private TextTableRowFactory.RowVisual? _editingVisual;
    private EditTarget _editingTarget = EditTarget.Text;

    /// <summary>编辑框盖住的那个格子里被临时藏起来的文字。</summary>
    private TextBlock? _editingTextBlock;

    /// <summary>打开编辑时那一格显示的文字：提交时和它比，没变就不写盘。</summary>
    private string _editingOriginalText = string.Empty;

    private bool _cancelEdit;

    /// <summary>
    /// 正在程序里收编辑框（不是用户真的点走）。
    ///
    /// 【为什么需要】把 <c>Visibility</c> 设成 Collapsed 会触发 LostFocus，
    /// 那个处理器会再走一遍"提交"——于是同一笔修改被写两次（第二次是在
    /// 编辑状态已经清空之后）。这个标志在收框期间把这些冒出来的失焦挡掉。
    /// </summary>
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

        // 搜索防抖：每敲一个字就重算一次 3857 行没必要。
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

    /// <summary>用户在页面里换了章节（宿主负责写进分区记忆）。</summary>
    internal event EventHandler<string>? ChapterChanged;

    /// <summary>用户要求「打开 → 编辑器」：去剧情编辑器并定位到这一句。</summary>
    internal event EventHandler<TextTableRow>? OpenRowRequested;

    /// <summary>正文被改过（宿主据此让剧情编辑器重新读，免得它下次保存把改动盖掉）。</summary>
    internal event EventHandler<string>? TextSaved;

    /// <summary>
    /// 右键「打开 → 语音」：去语音页并定位到这一句（用户 2026-12-11）。
    ///
    /// 【为什么不在页面里直接跳】跳页面、重读 `story.document.json`、写分区记忆
    /// 全是宿主的事（见 MainWindow.TextTable.cs）；页面只负责"用户点了哪一行"。
    /// </summary>
    internal event EventHandler<TextTableRow>? OpenVoiceRequested;

    /// <summary>
    /// 右键「设置语音」：只给这一句挂 wav，**不跳页面**（用户 2026-12-11）。
    /// 复用语音页同一条导入路径，命名 / 转码 / 原始版归档才不会出现两套口径。
    ///
    /// 多语种时 <see cref="TextVoiceSetRequest.Language"/> 是用户在子菜单里明确选的那个语种；
    /// 只有一个语种时是 null（菜单不分支，宿主沿用当前语种）。
    /// </summary>
    internal event EventHandler<TextVoiceSetRequest>? SetVoiceRequested;

    /// <summary>
    /// 进分区时调用：给数据、给服务、给章节，然后铺表。
    /// </summary>
    /// <param name="chapterCode">要显示哪一章；null / 找不到 = 第一章。</param>
    /// <param name="voiceIndicator">
    /// 语音标识 / 标注的视图（语种 + 映射 + 存在性）。null = 这个项目没有语音数据，
    /// 菜单里只剩一句说明。标识默认关闭 —— 用户 2026-12-12：「默认不显示」。
    /// </param>
    internal void Initialize(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        TextTableService service,
        string? chapterCode,
        Func<string, Brush?>? speakerBrush,
        Func<string, string?>? speakerDisplayName,
        Func<string, string?>? speakerStorageValue,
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
        _speakerBrush = speakerBrush;
        _speakerDisplayName = speakerDisplayName;
        _speakerStorageValue = speakerStorageValue;

        _voiceIndicator = voiceIndicator;
        _voiceLanguage = null;
        _voiceMark = VoiceMarkScope.None;
        _rowsVoicedInOtherLanguages = null;
        UpdateVoiceIndicatorButton();
        BuildVoiceIndicatorMenu();

        _chapterCode = ResolveChapterCode(chapterCode);
        // 全项目行缓存可以跨页面停留复用：文本页经常"进来搜一次、出去改一句、再回来搜"。
        // 用文档 + TODO 的元数据指纹兜底；外部只要动过其中任何一份文件就作废重读。
        var fingerprint = BuildAllRowsFingerprint();
        if (!string.Equals(_allRowsFingerprint, fingerprint, StringComparison.Ordinal))
        {
            _allRows = null;
            _allRowsFailedChapters = [];
            _allRowsReuseLogged = false;
        }
        else if (_allRows is not null)
        {
            // 旧页面停留里的检查结果不带过来：重新进页面后先当"还没检查"，
            // 和以前"每次进页面重读、检查标记自然清掉"的表现保持一致。
            _allRows = _allRows.Select(row => row with { Issues = null }).ToList();
            _allRowsReuseLogged = false;
        }
        _allRowsFingerprint = fingerprint;
        _selectedRow = null;

        // 进页面先把上一轮的状态清干净：搜索结果 / 只看问题 / 检查标记都不能带进来
        //（以前只清了 _allRows 上的 Issues，_isSearching / _displayRows 还停在上一轮，
        // 换项目或外部改过文件后重进，表格会先铺出上一轮的旧行）。
        // 搜索词同一项目内保留，最后按新数据重搜一遍；换项目才清掉。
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

        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            // 查询词保留：按这次读到的数据重新搜一遍，旧命中结果不能直接拿来用。
            _ = ApplySearchAsync();
        }
    }

    /// <summary>重新从磁盘读（刷新按钮 / 外部改过文件）。</summary>
    public void Reload()
    {
        CancelEdit(commit: true);
        _dataGeneration++;
        _searchTimer?.Stop();
        ClearRowEditUndoHistory();

        // 章节列表也重新枚举：页面开着期间可能新增 / 删除了章节，
        // 只重读当前章会看不到新章、还留着已删章。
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

        _allRows = null;
        _allRowsFailedChapters = [];
        _allRowsReuseLogged = false;
        _allRowsFingerprint = BuildAllRowsFingerprint();
        // 检查结果跟着数据走：重新读了盘，旧的"问题"标记可能已经不成立了，
        // 留着会让人对着一行已经改好的文本继续看到 ⚠。
        ClearIssues();
        LoadChapterRows();
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            _ = ApplySearchAsync();
        }
        else
        {
            // 刷新回"当前章"视角：上一轮的搜索高亮不能再留在新造的行上。
            _searchTruncated = false;
            _highlightKeys = null;
            RenderRows();
        }
    }

    // ---------------- 杂项 ----------------

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => Reload();

    /// <summary>
    /// 表格滚动时收掉行内编辑（编辑框浮在表格外的 Canvas 里，行滚走了它还会钉在原像素位置）。
    /// </summary>
    private void RowsScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (CellEditor.Visibility == Visibility.Visible)
        {
            CancelEdit(commit: true);
        }
    }

    /// <summary>
    /// 页面隐藏时收尾：行内编辑要提交（不提交等于用户输入白丢了），
    /// ItemsRepeater 的视口元素释放掉；搜索缓存保留，下次进来按文档 / TODO 指纹决定能否复用。
    /// </summary>
    public void CloseTransientState()
    {
        CancelEdit(commit: true);
        _searchTimer?.Stop();
        _dataGeneration++;
        _pendingScrollKey = null;
        _renderLogPending = false;
        RowsRepeater.ItemsSource = null;
        _visuals.Clear();
        _selectedVisual = null;
    }
}
