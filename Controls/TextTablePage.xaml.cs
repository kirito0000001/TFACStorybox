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

    // ---------------- 章节 ----------------

    private string? ResolveChapterCode(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) &&
            _chapters.Any(chapter => string.Equals(chapter.Code, preferred, StringComparison.OrdinalIgnoreCase)))
        {
            return _chapters.First(chapter =>
                string.Equals(chapter.Code, preferred, StringComparison.OrdinalIgnoreCase)).Code;
        }

        return _chapters.Count > 0 ? _chapters[0].Code : null;
    }

    private ChapterInfo? CurrentChapter => _chapters.FirstOrDefault(chapter =>
        string.Equals(chapter.Code, _chapterCode, StringComparison.OrdinalIgnoreCase));

    private void BuildChapterMenu()
    {
        ChapterMenu.Items.Clear();
        foreach (var chapter in _chapters)
        {
            var item = new MenuFlyoutItem
            {
                Text = $"{chapter.Code}　{chapter.Name}",
                Tag = chapter.Code
            };
            item.Click += (_, _) => SwitchChapter((string)item.Tag);
            ChapterMenu.Items.Add(item);
        }

        UpdateChapterButtonText();
    }

    private void UpdateChapterButtonText()
    {
        var chapter = CurrentChapter;
        if (chapter is null)
        {
            ChapterButtonText.Text = "没有章节";
            return;
        }

        // 右侧这个按钮只放中文名（用户 2026-12-12）；没有名字才退回英文代号。
        // 代号放在 tooltip 里 —— 写代码 / 对照 CSV 时还要用。
        ChapterButtonText.Text = string.IsNullOrWhiteSpace(chapter.Name) ? chapter.Code : chapter.Name;
        ToolTipService.SetToolTip(
            ChapterButton,
            string.IsNullOrWhiteSpace(chapter.Name)
                ? $"切换章节（{chapter.Code}，和剧情编辑器共用记忆）"
                : $"切换章节：{chapter.Name}（{chapter.Code}）\n和剧情编辑器共用同一份记忆");
    }

    private void SwitchChapter(string chapterCode)
    {
        if (string.Equals(_chapterCode, chapterCode, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CancelEdit(commit: true);
        ClearRowEditUndoHistory();
        ResetOnlyIssues();
        // 无论后面走"清空搜索"还是"直接重铺"，上一轮的命中高亮都不该跟到新章。
        _highlightKeys = null;
        _chapterCode = chapterCode;
        _selectedRow = null;
        _chapterRows = [];
        UpdateChapterButtonText();
        LoadChapterRows();

        // 换章等于清空搜索：留着搜索会让表格停在"别的章的命中"上，和刚选的章节对不上。
        // ⚠️ 不能只靠 SetSearchText("") → ApplySearchAsync 的 wasSearching 分支重铺：
        // 搜索还在读盘 / 刚失败时 _isSearching 已经是 false，那一拍不会重铺，表格就会留在
        // 旧章的行上（章节标题已经是新章），双击编辑还会按旧行写回旧章。
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            _isSearching = false;
            _highlightKeys = null;
            ClearSearchButton.Visibility = Visibility.Collapsed;
        }
        _searchTimer?.Stop();
        _searchTruncated = false;
        RenderRows();

        ChapterChanged?.Invoke(this, chapterCode);
    }

    /// <summary>
    /// 右键「定位到这句」：打开这一句所在的章、退出搜索 / 只看问题，然后滚到它并选中。
    ///
    /// <para>
    /// 【为什么不再叫「跳到这一章」、也不再对当前章置灰】原来那一项只在命中来自**别的章**
    /// 时可用，本意是"从命中跳到那一章"。可是想在同一章的命中列表里点一条、
    /// 回到章节视图看它前后文时，这一项是灰的 —— 用户 2026-12-12：
    /// 「想看看这附近的句子做不到」。现在不管命中在不在当前章，
    /// 点一下都是"打开这一章 + 定位到这一句"。
    /// </para>
    /// </summary>
    private void LocateRowInItsChapter(TextTableRow row)
    {
        CancelEdit(commit: true);

        // 入口气味：日志里能看到"点了定位"以及当时在哪个视图，
        // 下次不滚时能直接区分「没进定位」和「进了但没滚成」。
        ToolboxLog.Info(
            $"[文本] 定位请求：{row.Key}（当前章 {_chapterCode}，搜索「{ShortenQuery(SearchBox.Text?.Trim() ?? string.Empty)}」，" +
            $"只看问题 {_onlyIssues}）");

        if (!_chapters.Any(chapter =>
                string.Equals(chapter.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase)))
        {
            ShowTip("章节已经不在了");
            return;
        }

        // 两种"收窄视角"都要先退掉：定位之后要看的是这一章里的前后文，
        // 搜索列表 / 只看问题都会把目标行藏起来（或在后文里看不见附近的行）。
        ResetOnlyIssues();

        if (!string.Equals(row.ChapterCode, _chapterCode, StringComparison.OrdinalIgnoreCase))
        {
            ClearRowEditUndoHistory();
            _chapterCode = row.ChapterCode;
            _selectedRow = null;
            _chapterRows = [];
            UpdateChapterButtonText();
            LoadChapterRows();
            ChapterChanged?.Invoke(this, row.ChapterCode);
        }

        // 清掉搜索：SetSearchText 会同步重铺成"当前章"视角。
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            SetSearchText(string.Empty);
        }

        RenderRows();
        SelectRow(row.Key);
    }

    /// <summary>选中某一行并滚到可视区（按行键，跨视角都能用）。</summary>
    private void SelectRow(string key)
    {
        // 换了选中目标：上一次还没执行完的"滚过去"作废。
        _pendingScrollKey = null;

        _selectedRow = _displayRows.FirstOrDefault(candidate =>
            string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase))
            ?? _chapterRows.FirstOrDefault(candidate =>
                string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase));

        UpdateSelectionVisual();
        OpenInEditorButton.Visibility = _selectedRow is null ? Visibility.Collapsed : Visibility.Visible;

        if (_selectedRow is null)
        {
            ToolboxLog.Warn($"[文本] 定位：目标行不在当前表里（{key}）");
            return;
        }

        // 行现在由 ItemsRepeater 按视口实例化：目标行可能还没有视觉，
        // 滚动时用 GetOrCreateElement 先把它造出来再定位。
        _pendingScrollKey = _selectedRow.Key;
        ScrollPendingRowIntoView();
    }

    /// <summary>
    /// 把 <see cref="_pendingScrollKey"/> 那一行滚到视口中间。
    ///
    /// <para>
    /// 【为什么用 GetOrCreateElement + StartBringIntoView】ItemsRepeater 只造视口附近的
    /// 元素，目标行可能还没实体化；先 GetOrCreateElement + UpdateLayout，再
    /// StartBringIntoView(AnimationDesired=false, VerticalAlignmentRatio=0.5)。
    /// 2026-12-24 实测手动按「行号 × 34」算 ChangeView 会越往下越偏下：日志里
    /// 366 行可滚 11982 + 视口 616 ⇒ 实际每行约 34.4（不是配置的 34），
    /// 第 252 行误差约 100px；StartBringIntoView 按真实布局算，不累积误差。
    /// ⚠️ 它的滚动请求是异步处理的：调用返回时 VerticalOffset 还是旧值（首版日志
    /// 0→0 / 550→550 就是这么来的，视觉上其实居中），结果要看后续 LayoutUpdated 那一行。
    /// </para>
    /// </summary>
    private void ScrollPendingRowIntoView()
    {
        if (_pendingScrollKey is not { } key)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            // 这一拍里已经换了目标 / 重新铺了表：这一下作废。
            if (!string.Equals(_pendingScrollKey, key, StringComparison.Ordinal))
            {
                return;
            }

            var index = _displayRows.FindIndex(row =>
                string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                ToolboxLog.Warn($"[文本] 定位：目标行不在当前表里（{key}）");
                _pendingScrollKey = null;
                return;
            }

            RowsScrollViewer.UpdateLayout();
            var target = RowsRepeater.GetOrCreateElement(index);
            target.UpdateLayout();
            var before = RowsScrollViewer.VerticalOffset;

            ToolboxLog.Info(
                $"[文本] 定位请求滚动：{key} → 第 {index + 1} 行，StartBringIntoView(0.5)（当前偏移 {before:F0}，" +
                $"可滚 {RowsScrollViewer.ScrollableHeight:F0} / 视口 {RowsScrollViewer.ViewportHeight:F0}）");

            target.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = false,
                VerticalAlignmentRatio = 0.5
            });
            // 滚动请求异步落地（紧邻的 LayoutUpdated 可能还拿不到新偏移）：
            // 过一小拍再记真实偏移，方便核对是否真居中。
            var locateLogTimer = DispatcherQueue.CreateTimer();
            locateLogTimer.Interval = TimeSpan.FromMilliseconds(150);
            locateLogTimer.IsRepeating = false;
            locateLogTimer.Tick += (_, _) =>
            {
                locateLogTimer.Stop();
                ToolboxLog.Info(
                    $"[文本] 定位落地：{key} → 第 {index + 1} 行，偏移 {before:F0} → {RowsScrollViewer.VerticalOffset:F0}");
            };
            locateLogTimer.Start();
            _pendingScrollKey = null;
        });
    }

    private void LoadChapterRows()
    {
        _chapterRows = [];
        _chapterLoadError = null;
        _visuals.Clear();

        if (_service is null || _project is null || CurrentChapter is not { } chapter)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        try
        {
            _chapterRows = _service.LoadRows(chapter, TextTableService.LoadTodoCounts(_project));
        }
        catch (Exception error) when (
            error is IOException or InvalidDataException or FormatException
                or UnauthorizedAccessException or JsonException)
        {
            _chapterRows = [];
            _chapterLoadError = error.Message;
            ToolboxLog.Warn($"[文本] 读取章节失败：{chapter.Code}", error);
        }

        // 「只看问题」退出 / 换章后重新读进来的行本身不带检查结果；
        // 但检查结果是全项目的，_issues 里还有就接着标上，不能让 ⚠ 和「只看问题」对不上。
        if (_chapterRows.Count > 0 && _issues.Count > 0)
        {
            _chapterRows = _chapterRows
                .Select(row => _issues.TryGetValue(row.Key, out var issues)
                    ? row with { Issues = issues }
                    : row)
                .ToList();
        }

        // 读章 JSON 以前完全没量过，卡的时候分不清是"读盘"还是"造行"。
        ToolboxLog.Info(
            $"[性能] 文本分区：读章节 {chapter.Code} {_chapterRows.Count} 行 {watch.ElapsedMilliseconds} ms");
    }

    // ---------------- 铺表 ----------------

    /// <summary>
    /// 铺表：把当前视角的行列表交给 ItemsRepeater（数据驱动，按视口实例化）。
    ///
    /// <para>
    /// 【为什么不再分帧逐行造 UIElement】旧实现自己把整章所有行都造出来、再分帧 Add 到
    /// ListView 的 Items 里 —— 498 行实测造行 344~733 ms、首铺 673~2176 ms，每行还多套一层
    /// ListViewItem；而 ListView 自己的虚拟化根本管不到已造好的 UIElement。
    /// 现在 ItemsSource 只给轻量数据行，ItemsRepeater 只对**视口附近**的行调
    /// IElementFactory.CreateRowElement；滚动时旧行回收释放（ReleaseRowElement）。
    /// </para>
    /// </summary>
    private void RenderRows()
    {
        var syncWatch = Stopwatch.StartNew();

        CancelEdit(commit: true);
        TextTableRowFactory.ResetCachedBrushes();

        _selectedVisual = null;
        _pendingScrollKey = null;
        _renderLogPending = false;

        // 三种视角，优先级：只看问题 > 搜索结果 > 当前章。
        // 「只看问题」要压过搜索：检查是按全项目跑的，叠在搜索上面只会让人以为检查漏了。
        //
        // ⚠️ 语音标注不在这里筛行：用户 2026-12-12 纠正过，"标注未配"是给行打 ❌，
        // 表格仍然是全量的 —— 筛掉之后就没法对着上下文看"这句为什么没配"了。
        List<TextTableRow> rows;
        if (_onlyIssues)
        {
            rows = (_allRows ?? _chapterRows).Where(row => row.HasIssues).ToList();
        }
        else if (_isSearching)
        {
            rows = _displayRows;
        }
        else
        {
            rows = _chapterRows.ToList();
        }

        _displayRows = rows;

        // 选中行要跟着当前视角走：搜索 / 只看问题把它筛掉了就取消选中，
        // 别让「在编辑器中打开」还对着一行看不见的旧记录；键还在就换成这一轮的新记录。
        if (_selectedRow is not null)
        {
            var selectedKey = _selectedRow.Key;
            _selectedRow = rows.FirstOrDefault(row =>
                string.Equals(row.Key, selectedKey, StringComparison.OrdinalIgnoreCase));
        }

        UpdateStats();
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _onlyIssues
            ? "没有发现问题行。"
            : string.IsNullOrWhiteSpace(SearchBox.Text)
                ? (!string.IsNullOrWhiteSpace(_chapterLoadError)
                    ? $"读取这一章失败：{_chapterLoadError}（详情见 Log）"
                    : CurrentChapter is null ? "这个项目还没有章节。" : "这一章没有可显示的文本。")
                : "没有命中。换个关键字试试。";

        OpenInEditorButton.Visibility = _selectedRow is null ? Visibility.Collapsed : Visibility.Visible;

        // 先摘旧 ItemsSource：旧行在 RecycleElement → ReleaseRowElement 里清出 _visuals；
        // 再挂这一轮的新列表，避免旧行还挂着上一轮的状态。
        RowsRepeater.ItemsSource = null;
        _visuals.Clear();
        _realizedRowCount = 0;
        _realizedBuildMilliseconds = 0;
        _renderTotalRows = rows.Count;
        _renderSyncMilliseconds = syncWatch.ElapsedMilliseconds;

        if (rows.Count == 0)
        {
            ToolboxLog.Info($"[性能] 文本分区：铺表 0 行 {syncWatch.ElapsedMilliseconds} ms");
            return;
        }

        _renderLogPending = true;
        _renderWatch.Restart();
        var sourceWatch = Stopwatch.StartNew();
        RowsRepeater.ItemsSource = rows;
        _renderSourceSetMilliseconds = sourceWatch.Elapsed.TotalMilliseconds;
    }

    /// <summary>首帧布局完成（ItemsRepeater 已实例化视口附近的行）后补写实测日志。</summary>
    private void LogRenderFirstFrameIfPending()
    {
        if (!_renderLogPending)
        {
            return;
        }

        _renderLogPending = false;
        ToolboxLog.Info(
            $"[性能] 文本分区：铺表 {_renderTotalRows} 行（装表 {_renderSyncMilliseconds} ms / 设源 {_renderSourceSetMilliseconds:F1} ms / 已造行 {_realizedRowCount} 个，造行 {_realizedBuildMilliseconds:F1} ms / 首帧共 {_renderWatch.ElapsedMilliseconds} ms）");
    }

    /// <summary>
    /// ItemsRepeater 的 IElementFactory：只在布局需要某一行时调 <see cref="CreateRowElement"/>，
    /// 滚出视口时调 <see cref="ReleaseRowElement"/> 释放。
    /// </summary>
    private sealed class TextTableRowElementFactory : IElementFactory
    {
        private readonly TextTablePage _owner;

        public TextTableRowElementFactory(TextTablePage owner)
        {
            _owner = owner;
        }

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            return args.Data is TextTableRow row
                ? _owner.CreateRowElement(row)
                : new Grid();
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is FrameworkElement element)
            {
                _owner.ReleaseRowElement(element);
            }
        }
    }

    /// <summary>
    /// 实例化一行（只给视口附近的行调用）：挂事件、延迟右键菜单、搜索高亮和选中态。
    /// </summary>
    private UIElement CreateRowElement(TextTableRow row)
    {
        var buildWatch = Stopwatch.StartNew();
        var visual = TextTableRowFactory.CreateRow(
            row,
            _speakerBrush,
            HasVoice(row),
            ShouldMarkMissing(row),
            SpeakerDisplayName(row));
        var key = row.Key;
        _visuals[key] = visual;

        visual.Root.Tag = key;
        visual.Root.Tapped += Row_Tapped;
        visual.Root.DoubleTapped += Row_DoubleTapped;
        visual.TextCell.Tag = key;
        visual.TextCell.DoubleTapped += TextCell_DoubleTapped;
        visual.SpeakerCell.Tag = key;
        visual.SpeakerCell.DoubleTapped += SpeakerCell_DoubleTapped;
        // 行菜单等到鼠标移上来 / 获得焦点 / 真的右键时再建。以前每行都提前造好 4~5 个菜单项
        //（含子菜单和闭包），648 行就是几千个一次性对象，铺表慢得最冤的一截就在这里。
        // 和素材库卡片同一套延迟建菜单写法（见 MainWindow.AssetLibrary.Utilities）。
        void EnsureContextMenu()
        {
            if (visual.Root.ContextFlyout is not null)
            {
                return;
            }

            visual.Root.ContextFlyout = BuildRowMenu(row);
        }

        visual.Root.PointerEntered += (_, _) => EnsureContextMenu();
        visual.Root.GotFocus += (_, _) => EnsureContextMenu();
        visual.Root.ContextRequested += (_, _) => EnsureContextMenu();

        if (_highlightKeys?.Contains(key) == true)
        {
            visual.TextBlock.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        }

        if (_selectedRow is not null &&
            string.Equals(_selectedRow.Key, key, StringComparison.OrdinalIgnoreCase))
        {
            visual.Root.Background = TextTableRowFactory.SelectionBrush;
            _selectedVisual = visual;
        }

        _realizedRowCount++;
        _realizedBuildMilliseconds += buildWatch.Elapsed.TotalMilliseconds;
        return visual.Root;
    }

    /// <summary>行滚出视口 / 重铺被回收：清掉活动视觉索引；若正编辑这一行先提交再释放。</summary>
    private void ReleaseRowElement(FrameworkElement element)
    {
        if (_editingVisual is not null && ReferenceEquals(_editingVisual.Root, element))
        {
            CancelEdit(commit: true);
        }

        if (element.Tag is string key &&
            _visuals.TryGetValue(key, out var current) &&
            ReferenceEquals(current.Root, element))
        {
            _visuals.Remove(key);
        }

        if (_selectedVisual is not null && ReferenceEquals(_selectedVisual.Root, element))
        {
            _selectedVisual = null;
        }
    }

    private MenuFlyout BuildRowMenu(TextTableRow row)
    {
        // 「打开」子菜单（用户 2026-12-11）：这一组回答的是"用什么打开这一句"。
        //
        // 编辑器（剧情侧）和语音（语音页）是同一层的两个去处，所以都放在这里 ——
        // 原来编辑器是平铺的一项、语音藏在子菜单里，同一个问题两种摆法。
        // 以后要加本地化 / 外部工具，也往这一组里放。
        var openEditor = new MenuFlyoutItem { Text = "编辑器" };
        openEditor.Click += (_, _) => OpenRowRequested?.Invoke(this, ResolveCurrentRow(row));

        var openVoice = new MenuFlyoutItem { Text = "语音" };
        openVoice.Click += (_, _) => OpenVoiceRequested?.Invoke(this, ResolveCurrentRow(row));

        var openMenu = new MenuFlyoutSubItem { Text = "打开" };
        openMenu.Items.Add(openEditor);
        openMenu.Items.Add(openVoice);

        // 「设置语音」：就地挂 wav，不跳页面 —— 改稿时最常见的动作是"这一句还没配音"。
        // 多语种时变成子菜单，先选语种（用户 2026-12-18：不选就不知道设置到哪里了）。
        var setVoice = BuildSetVoiceMenuItem(row);

        // 「定位到这句」（用户 2026-12-12）：打开这一章、滚到这一句并选中。
        // 不再对当前章置灰 —— 在命中的搜索结果里点同章的一条，
        // 也要能回到章节视图看看它前后文。
        var locate = new MenuFlyoutItem { Text = "定位到这句" };
        locate.Click += (_, _) => LocateRowInItsChapter(ResolveCurrentRow(row));

        var copyText = new MenuFlyoutItem { Text = "复制正文" };
        // ⚠️ 不能抓建行时的旧 row：菜单是懒建的，行内编辑之后旧的 Text 还在闭包里。
        copyText.Click += (_, _) => CopyToClipboard(ResolveCurrentRow(row).Text);

        var copyLocation = new MenuFlyoutItem { Text = "复制位置" };
        copyLocation.Click += (_, _) =>
        {
            var current = ResolveCurrentRow(row);
            CopyToClipboard(
                $"{current.ChapterCode} / {StorySectionDisplay.FormatName(current.Section)} / 第 {current.RowName} 句");
        };

        return new MenuFlyout { Items = { openMenu, setVoice, locate, copyText, copyLocation } };
    }

    /// <summary>
    /// 取这一行**此刻**的记录。
    ///
    /// 右键菜单在行首次悬停 / 聚焦时懒建（见 <see cref="CreateRowElement"/>），闭包里抓的是当时的
    /// <see cref="TextTableRow"/>；行内编辑会替换列表里的 record，菜单若继续用旧捕获就会
    /// 复制到旧正文 / 传旧的说话人。这里按行键从当前列表取最新的一份，找不到才用旧捕获兜底。
    /// </summary>
    private TextTableRow ResolveCurrentRow(TextTableRow fallback)
    {
        var key = fallback.Key;

        TextTableRow? Find(List<TextTableRow>? rows)
        {
            return rows?.FirstOrDefault(candidate =>
                string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        return Find(_displayRows) ?? Find(_chapterRows) ?? Find(_allRows) ?? fallback;
    }

    /// <summary>
    /// 「设置语音」菜单项。
    ///
    /// 项目只有一个语种：平铺一项「设置语音」，和以前一样，不搞分支；
    /// 有两种以上：变成「设置语音」子菜单，每个语种一项 —— 点哪个就把这一句的 wav
    /// 写进哪一套（用户 2026-12-18）。子项只写语种名，不带"当前"之类的状态：
    /// 菜单是建行时就造好的（CreateRowElement），状态字容易变成过期信息。
    /// </summary>
    private MenuFlyoutItemBase BuildSetVoiceMenuItem(TextTableRow row)
    {
        if (_voiceIndicator is { } voiceIndicator && voiceIndicator.Languages.Count > 1)
        {
            var subMenu = new MenuFlyoutSubItem { Text = "设置语音" };
            foreach (var language in voiceIndicator.Languages)
            {
                var chosenLanguage = language;
                var item = new MenuFlyoutItem { Text = chosenLanguage };
                item.Click += (_, _) =>
                    SetVoiceRequested?.Invoke(
                        this,
                        new TextVoiceSetRequest(ResolveCurrentRow(row), chosenLanguage));
                subMenu.Items.Add(item);
            }

            return subMenu;
        }

        var single = new MenuFlyoutItem { Text = "设置语音" };
        single.Click += (_, _) =>
            SetVoiceRequested?.Invoke(this, new TextVoiceSetRequest(ResolveCurrentRow(row), null));
        return single;
    }

    private void CopyToClipboard(string text)
    {
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text ?? string.Empty);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[文本] 复制到剪贴板失败。", error);
            ShowTip("复制失败，详情已写入 Log。");
        }
    }

    private void UpdateStats()
    {
        var chapter = CurrentChapter;
        // 左侧统计只放英文代号（用户 2026-12-12）：右边按钮放中文名，各占一头。
        // 两处都写"代号 + 中文名"会把工具带撑满，M5 那种长章节名直接把搜索框挤没了。
        var chapterCode = chapter?.Code ?? "—";
        var failurePrefix = _allRowsFailedChapters.Count == 0
            ? string.Empty
            : $"⚠ {_allRowsFailedChapters.Count} 章读取失败 · ";

        if (_onlyIssues)
        {
            PageStatsText.Text = $"{failurePrefix}只看问题 · {_displayRows.Count} 行{BuildVoiceStatSuffix()}";
            SetStatsToolTip(BuildAllRowsFailureToolTip());
            return;
        }

        if (_isSearching)
        {
            var hitChapters = _displayRows
                .Select(row => row.ChapterCode)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var truncatedMark = _searchTruncated ? "+" : string.Empty;
            PageStatsText.Text =
                $"{failurePrefix}命中 {_displayRows.Count}{truncatedMark} 句 · {hitChapters} 章{BuildVoiceStatSuffix()}";
            SetStatsToolTip(
                BuildAllRowsFailureToolTip(),
                _searchTruncated
                    ? $"命中超过 {TextTableService.MaxSearchHits} 句，只列出前 {TextTableService.MaxSearchHits} 句；请缩小搜索条件"
                    : null);

            return;
        }

        var textCount = _chapterRows.Count(row => !string.IsNullOrWhiteSpace(row.Text));
        PageStatsText.Text =
            $"{failurePrefix}{chapterCode} · {_chapterRows.Count} 行 / {textCount} 行有文本{BuildVoiceStatSuffix()}";
        SetStatsToolTip(BuildAllRowsFailureToolTip());
    }

    private string? BuildAllRowsFailureToolTip()
    {
        return _allRowsFailedChapters.Count == 0
            ? null
            : $"以下章节读取失败，未参与全项目搜索 / 检查 / 替换：{string.Join("、", _allRowsFailedChapters)}（详情见 Log）";
    }

    private void SetStatsToolTip(params string?[] lines)
    {
        var meaningful = lines
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line!)
            .ToArray();
        ToolTipService.SetToolTip(PageStatsText, meaningful.Length == 0 ? null : string.Join("\n", meaningful));
    }

    /// <summary>全项目读盘遇到读不了的章：弹一次警告，统计里也会继续带提示直到缓存刷新。</summary>
    private void ShowAllRowsLoadFailureToast(IReadOnlyList<string> failedChapters, string action)
    {
        if (failedChapters.Count == 0)
        {
            return;
        }

        TipToast.Show(
            TipToastSeverity.Warning,
            "有章节读取失败",
            $"未参与{action}：{string.Join("、", failedChapters)}（详情见 Log）",
            owner: this);
    }

    /// <summary>
    /// 语音标识打开时给统计补一句「该配 / 已配 / 未配」。
    ///
    /// ⚠️ 只算**该配的**行（本章勾了『有语音』的角色），旁白不算 ——
    /// 否则一章 366 行会写出「未配 337」，全是旁白，数字本身就吓人
    ///（用户 2026-12-12 截图）。一章没勾任何角色时就不显示这一段。
    /// </summary>
    private string BuildVoiceStatSuffix()
    {
        if (_voiceIndicator is null || _voiceLanguage is not { } voiceLanguage)
        {
            return string.Empty;
        }

        var expected = 0;
        var voiced = 0;
        foreach (var row in _displayRows)
        {
            // 空正文的行不参与（语音页也不收它们）。
            if (string.IsNullOrWhiteSpace(row.Text) || !IsVoiceExpected(row))
            {
                continue;
            }

            expected++;
            if (HasVoice(row))
            {
                voiced++;
            }
        }

        if (expected == 0)
        {
            return string.Empty;
        }

        return $" · 语音[{voiceLanguage}] 该配 {expected} · 已配 {voiced} / 未配 {expected - voiced}";
    }

    // ---------------- 语音标识 / 查账 ----------------

    /// <summary>这一行在语音映射里的键（和语音页 / TODO 备注同一套口径）。</summary>
    private static string RowIdFor(TextTableRow row) =>
        string.IsNullOrWhiteSpace(row.StableRowId)
            ? string.Empty
            : ProjectTextDataService.BuildStableTextRowId(row.ChapterCode, row.StableRowId);

    /// <summary>
    /// 标识语种下这一句有没有语音。
    ///
    /// 判据走 <see cref="VoiceCoverageService"/>：映射里有这一行 **且** 文件还在
    ///（和语音页的「已设置语音」同一口径）。标识关掉时一律 false ——
    /// 关掉是"不显示 ✅"，不是"没有语音"。
    /// </summary>
    private bool HasVoice(TextTableRow row)
    {
        if (_voiceIndicator is not { } voiceIndicator ||
            _voiceLanguage is not { } voiceLanguage ||
            string.IsNullOrWhiteSpace(row.Text))
        {
            return false;
        }

        var rowId = RowIdFor(row);
        return rowId.Length > 0 &&
            VoiceCoverageService.HasVoice(voiceIndicator.Map, voiceLanguage, rowId, voiceIndicator.FileExists);
    }

    /// <summary>
    /// 重建「语音标识」菜单：关闭 / 各语种 / 两项标注。
    ///
    /// MenuFlyout 没有单选组的原生支持，用 ToggleMenuFlyoutItem 的勾选状态
    /// 表达"现在看的是哪个语种、哪一项标注"；每次选择后重建一次。
    /// </summary>
    private void BuildVoiceIndicatorMenu()
    {
        var flyout = new MenuFlyout();

        var off = new MenuFlyoutItem
        {
            Text = "关闭标识",
            IsEnabled = _voiceLanguage is not null
        };
        off.Click += (_, _) => SetVoiceIndicator(null);
        flyout.Items.Add(off);
        flyout.Items.Add(new MenuFlyoutSeparator());

        if (_voiceIndicator is null || _voiceIndicator.Languages.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "这个项目还没有配语种",
                IsEnabled = false
            });
            VoiceIndicatorButton.Flyout = flyout;
            return;
        }

        foreach (var language in _voiceIndicator.Languages)
        {
            var captured = language;
            var item = new ToggleMenuFlyoutItem
            {
                Text = $"显示「{language}」",
                IsChecked = string.Equals(language, _voiceLanguage, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) =>
            {
                // 勾上 = 看这个语种；再点一次取消 = 关掉标识。
                SetVoiceIndicator(item.IsChecked ? captured : null);
            };
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        // 「标注」= 只改标记列，**不筛行**（用户 2026-12-12：我要全看）。
        // ⚠️ 只看"该配的"：旁白和没勾『有语音』的角色不标 ——
        // 全标就是整屏红叉（语音页的「缺少设置」就是这个道理）。
        flyout.Items.Add(BuildVoiceMarkItem(
            "标注未配",
            VoiceMarkScope.Missing,
            "只标本章勾了『有语音』的角色台词；旁白和没勾的角色不算。表格不筛。"));
        flyout.Items.Add(BuildVoiceMarkItem(
            "标注语种缺失",
            VoiceMarkScope.LanguageMissing,
            "给「别的语种配过、当前语种没配」的行打 ❌；表格不筛，所有行都在。补对仗用。"));

        VoiceIndicatorButton.Flyout = flyout;
    }

    private ToggleMenuFlyoutItem BuildVoiceMarkItem(string text, VoiceMarkScope scope, string tip)
    {
        var item = new ToggleMenuFlyoutItem
        {
            Text = text,
            IsChecked = _voiceMark == scope,
            IsEnabled = _voiceLanguage is not null
        };
        ToolTipService.SetToolTip(
            item,
            _voiceLanguage is null ? "先在上面选一个语种。" : $"{tip}（当前语种：{_voiceLanguage}）");
        item.Click += (_, _) => SetVoiceMark(item.IsChecked ? scope : VoiceMarkScope.None);
        return item;
    }

    /// <summary>切换标识语种（null = 关闭）。</summary>
    private void SetVoiceIndicator(string? language)
    {
        _voiceLanguage = language;
        if (language is null)
        {
            _voiceMark = VoiceMarkScope.None;
        }

        // 换语种 = 「别的语种配过」的集合整个失效。
        _rowsVoicedInOtherLanguages = null;
        UpdateVoiceIndicatorButton();
        BuildVoiceIndicatorMenu();

        // 标注只改标记列：表格行、滚动位置、选中都不动（用户 2026-12-12：我要全看）。
        RefreshVoiceMarkers();
    }

    /// <summary>切换标注范围（只改标记列，不筛行）。</summary>
    private void SetVoiceMark(VoiceMarkScope scope)
    {
        _voiceMark = _voiceLanguage is null ? VoiceMarkScope.None : scope;
        BuildVoiceIndicatorMenu();
        RefreshVoiceMarkers();
    }

    private void UpdateVoiceIndicatorButton()
    {
        VoiceIndicatorText.Text = _voiceLanguage is null ? "语音标识" : $"语音标识：{_voiceLanguage}";
    }

    /// <summary>
    /// 这一句"应该配音"吗：说话人在本章勾了『有语音』。
    ///
    /// 旁白（空的 TalkChar）和没勾的角色一律 false —— 语音页「缺少设置」就是这个口径，
    /// 文本分区直接复用，不然"未配"会把旁白全算进来。
    /// </summary>
    private bool IsVoiceExpected(TextTableRow row)
    {
        if (_voiceIndicator?.IsSpeakerVoiced is not { } isSpeakerVoiced)
        {
            return false;
        }

        var speakerKey = StorySpeakerService.NormalizeKey(row.Speaker);
        return speakerKey.Length > 0 && isSpeakerVoiced(row.ChapterCode, speakerKey);
    }

    /// <summary>
    /// 只重刷「标记」列（开标识 / 换语种 / 切标注时用）。
    ///
    /// 【为什么不重铺整表】标注从来不筛行，表格内容没变；标记只是格子里的字，
    /// 已经在场的视觉直接改 Text 就够 —— 滚动位置、选中、编辑状态都不动。
    /// </summary>
    private void RefreshVoiceMarkers()
    {
        foreach (var row in _displayRows)
        {
            if (_visuals.TryGetValue(row.Key, out var visual))
            {
                visual.MarkerBlock.Text = TextTableRowFactory.BuildMarkerText(
                    row,
                    HasVoice(row),
                    ShouldMarkMissing(row));
                if (row.HasIssues && TextTableRowFactory.CautionBrush is { } issueBrush)
                {
                    visual.MarkerBlock.Foreground = issueBrush;
                }
                else if (!row.HasIssues)
                {
                    visual.MarkerBlock.ClearValue(TextBlock.ForegroundProperty);
                }
            }
        }

        UpdateStats();
    }

    /// <summary>
    /// 这一行要不要打 ❌。
    ///
    /// 空正文的行一律不标（语音页也不收它们）；「标注语种缺失」只在
    /// "别的语种配过、当前语种没有"时标 —— 判据和语音页共用一份。
    /// </summary>
    private bool ShouldMarkMissing(TextTableRow row)
    {
        if (_voiceLanguage is not { } voiceLanguage ||
            _voiceIndicator is not { } voiceIndicator ||
            _voiceMark == VoiceMarkScope.None ||
            string.IsNullOrWhiteSpace(row.Text) ||
            HasVoice(row))
        {
            return false;
        }

        if (_voiceMark == VoiceMarkScope.Missing)
        {
            // ⚠️ 只标"该配的"：旁白和没勾『有语音』的角色不标。
            // 全标的话一章 366 行里 278 行旁白都是红叉（用户 2026-12-12 报）。
            return IsVoiceExpected(row);
        }

        var rowId = RowIdFor(row);
        if (rowId.Length == 0)
        {
            return false;
        }

        // 「别的语种配过」的集合按需构建一次，换语种 / 设置完语音才失效。
        _rowsVoicedInOtherLanguages ??=
            VoiceCoverageService.CollectRowsVoicedInOtherLanguages(
                voiceIndicator.Map,
                voiceLanguage,
                voiceIndicator.FileExists);

        return _rowsVoicedInOtherLanguages.Contains(rowId);
    }

    /// <summary>当前语音标识看的是哪个语种；null = 标识关闭。宿主用它决定「设置语音」写进哪一套。</summary>
    internal string? VoiceIndicatorLanguage => _voiceLanguage;

    /// <summary>
    /// 宿主在「设置语音」之后调：映射 / 文件变了，✅ / ❌ 和统计跟着更新。
    /// 只刷标记列 —— 标注从来不筛行，表格内容不受影响。
    /// </summary>
    internal void RefreshVoiceState()
    {
        _rowsVoicedInOtherLanguages = null;
        RefreshVoiceMarkers();
    }

    /// <summary>
    /// 宿主在「按子菜单选定的语种设置完语音」之后调：标识开着就切到那个语种，
    /// 刚设置的这一行立刻能看到 ✅；标识关着不动 —— 它默认关闭，不擅自打开。
    /// </summary>
    internal void ShowVoiceIndicatorLanguage(string language)
    {
        if (_voiceLanguage is null ||
            string.IsNullOrWhiteSpace(language) ||
            string.Equals(_voiceLanguage, language, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SetVoiceIndicator(language);
    }

    // ---------------- 选中 ----------------

    private void Row_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key })
        {
            return;
        }

        _selectedRow = _displayRows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase));
        UpdateSelectionVisual();
        OpenInEditorButton.Visibility = _selectedRow is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Row_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key })
        {
            return;
        }

        if (_displayRows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase)) is { } row)
        {
            OpenRowRequested?.Invoke(this, row);
        }
    }

    private void TextCell_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // 正文格子上的双击 = 改这一句（不是跳编辑器）。跳编辑器还有工具栏按钮和右键菜单。
        if (sender is Border { Tag: string key } &&
            _displayRows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase)) is { } row &&
            _visuals.TryGetValue(key, out var visual))
        {
            e.Handled = true;
            BeginEdit(row, visual, EditTarget.Text);
        }
    }

    private void SpeakerCell_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // 双击说话人格 = 改这一句的说话人（和双击正文同一套行内编辑，用户 2026-12-12）。
        if (sender is Border { Tag: string key } &&
            _displayRows.FirstOrDefault(row => string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase)) is { } row &&
            _visuals.TryGetValue(key, out var visual))
        {
            e.Handled = true;
            BeginEdit(row, visual, EditTarget.Speaker);
        }
    }

    private void UpdateSelectionVisual()
    {
        // 只动"上一次选中的那一行"和"这一次选中的那一行"。
        // 以前这里是 foreach 整表：每点一行，几百上千行全部重设底色、每行还 new 一个画刷 ——
        // 单看一行不算什么，点起来就是"点一下卡一下"。
        if (_selectedVisual is { } previous)
        {
            // 用底色表达选中，不改边框：改 BorderThickness 会让行内文字左右跳 2px。
            previous.Root.Background = TextTableRowFactory.RowBrush;
        }

        _selectedVisual = null;
        if (_selectedRow is not null &&
            _visuals.TryGetValue(_selectedRow.Key, out var visual))
        {
            visual.Root.Background = TextTableRowFactory.SelectionBrush;
            _selectedVisual = visual;
        }
    }

    private void OpenInEditorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRow is { } row)
        {
            OpenRowRequested?.Invoke(this, row);
        }
    }

    // ---------------- 行内编辑 ----------------

    private void BeginEdit(TextTableRow row, TextTableRowFactory.RowVisual visual, EditTarget target)
    {
        if (_service is null || CurrentChapter is null)
        {
            return;
        }

        CancelEdit(commit: true);

        var cell = target == EditTarget.Text ? visual.TextCell : visual.SpeakerCell;
        var block = target == EditTarget.Text ? visual.TextBlock : visual.SpeakerBlock;

        // 说话人编辑的是**看到的中文名**（提交时再翻回代号）；旁白编辑空串，
        // 这样直接回车不会把「旁白」两个字当成说话人存进去。
        var originalText = target == EditTarget.Text
            ? row.Text
            : string.IsNullOrWhiteSpace(row.Speaker) ? string.Empty : SpeakerDisplayName(row);

        _editingRow = row;
        _editingVisual = visual;
        _editingTarget = target;
        _editingTextBlock = block;
        _editingOriginalText = originalText;
        _cancelEdit = false;

        // ⚠️ 必须把行里那层字藏起来：编辑框就盖在同一个格子上，
        // 两行字会透在一起（用户 2026-12-08 截图："字重叠了"）。
        // 编辑框自己的底色在半透明主题下盖不全，藏底层是最干脆的。
        block.Visibility = Visibility.Collapsed;

        // 浮层坐标：拿正文档格子在 EditLayer 里的位置和大小。
        // ⚠️ TransformToVisual 要放在**已经排版**的元素上；刚铺完行就点的情况
        // 位置是对的（ListView 已经量过），但滚动后再点要重新算 —— 每次点都算，不用缓存。
        var position = cell
            .TransformToVisual(EditLayer)
            .TransformPoint(new Windows.Foundation.Point(0, 0));

        CellEditor.Width = Math.Max(120, cell.ActualWidth - 4);
        CellEditor.Height = Math.Max(28, cell.ActualHeight - 4);
        Canvas.SetLeft(CellEditor, position.X + 2);
        Canvas.SetTop(CellEditor, position.Y + 2);
        CellEditor.PlaceholderText = target == EditTarget.Speaker ? "留空 = 旁白" : string.Empty;
        CellEditor.Text = originalText;
        CellEditor.Visibility = Visibility.Visible;
        CellEditor.Focus(FocusState.Programmatic);
        CellEditor.Select(CellEditor.Text.Length, 0);
    }

    private void CellEditor_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Escape:
                e.Handled = true;
                CancelEdit(commit: false);
                break;

            case Windows.System.VirtualKey.Enter:
                e.Handled = true;
                CancelEdit(commit: true);
                break;
        }
    }

    private void CellEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        // 点了别处 = 确认（数据表格的常规行为）。Esc 那条路已经把 _cancelEdit 立起来了。
        if (_suppressLostFocusCommit || CellEditor.Visibility != Visibility.Visible)
        {
            return;
        }

        CancelEdit(commit: true);
    }

    /// <summary>结束行内编辑。<paramref name="commit"/> = false 时丢掉这次输入。</summary>
    private void CancelEdit(bool commit)
    {
        if (CellEditor.Visibility != Visibility.Visible ||
            _editingRow is null ||
            _editingVisual is null ||
            _editingTextBlock is null)
        {
            // 编辑状态被别处清掉了（比如重铺）：别让那一格的文字永远空着。
            if (_editingTextBlock is not null)
            {
                _editingTextBlock.Visibility = Visibility.Visible;
            }

            CellEditor.Visibility = Visibility.Collapsed;
            _editingRow = null;
            _editingVisual = null;
            _editingTextBlock = null;
            _editingTarget = EditTarget.Text;
            return;
        }

        var row = _editingRow;
        var visual = _editingVisual;
        var target = _editingTarget;
        var newText = CellEditor.Text;
        var originalText = _editingOriginalText;
        var shouldCommit = commit && !_cancelEdit;

        _suppressLostFocusCommit = true;
        try
        {
            CellEditor.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _suppressLostFocusCommit = false;
        }

        // 恢复被藏起来的那层字（提交的话 SaveText / SaveSpeaker 会顺手把新值写进去）。
        _editingTextBlock.Visibility = Visibility.Visible;

        _editingRow = null;
        _editingVisual = null;
        _editingTextBlock = null;
        _editingTarget = EditTarget.Text;
        _cancelEdit = false;

        if (!shouldCommit || string.Equals(newText, originalText, StringComparison.Ordinal))
        {
            return;
        }

        if (target == EditTarget.Speaker)
        {
            SaveSpeaker(row, visual, newText);
            return;
        }

        SaveText(row, visual, newText);
    }

    private void SaveText(TextTableRow row, TextTableRowFactory.RowVisual visual, string newText)
    {
        var chapter = _chapters.FirstOrDefault(item =>
            string.Equals(item.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase));
        if (chapter is null || _service is null)
        {
            return;
        }

        if (!_service.TryUpdateText(chapter, row.StableRowId, newText, out var rowIndex, out var error))
        {
            ShowTip($"没保存成功：{error}");
            return;
        }

        // 这次改盘让还在后台读全项目行的搜索 / 检查作废，别把旧内容套回新表。
        _dataGeneration++;

        RememberRowEdit(new RowEditUndoEntry(
            chapter.Code,
            row.StableRowId,
            row.RowName,
            RowEditUndoKind.Text,
            row.Text));

        visual.TextBlock.Text = newText;
        ToolTipService.SetToolTip(visual.TextCell, string.IsNullOrWhiteSpace(newText) ? "（空）" : newText);

        // 行是 record：改文本要换一个新实例，两份列表都跟着换，否则再搜一次会拿到旧文本。
        ReplaceRow(_chapterRows, row, newText);
        ReplaceRow(_displayRows, row, newText);
        if (_allRows is not null)
        {
            ReplaceRow(_allRows, row, newText);
            _allRowsFingerprint = BuildAllRowsFingerprint();
        }

        if (_selectedRow is not null &&
            string.Equals(_selectedRow.Key, row.Key, StringComparison.OrdinalIgnoreCase))
        {
            _selectedRow = _displayRows.FirstOrDefault(item =>
                string.Equals(item.Key, row.Key, StringComparison.OrdinalIgnoreCase));
        }

        // 章节"最后编辑到哪一行"要跟着更新：章节卡上那个时间戳靠它。
        ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));

        // 正文变了，已经跑过的检查结果也要跟着更新（⚠ / 只看问题不能继续停留在旧结论上）。
        var wasOnlyIssues = _onlyIssues;
        RefreshCheckResultsAfterTextEdit();
        if (wasOnlyIssues)
        {
            RenderRows();
        }
        else
        {
            // 正文变空 / 变有字会影响「该配 / 已配」和标记列的 ✅/❌，统计和标记一起刷。
            RefreshVoiceMarkers();
        }

        TextSaved?.Invoke(this, chapter.Code);
    }

    /// <summary>宿主（MainWindow）塞进来的工作区服务：改完正文要更新章节 meta 的时间戳。</summary>
    internal ProjectWorkspaceService? ProjectWorkspaceService { get; set; }

    private static void ReplaceRow(List<TextTableRow> rows, TextTableRow row, string newText) =>
        ReplaceRowByKey(rows, row.Key, newText);

    private static void ReplaceRowByKey(List<TextTableRow> rows, string key, string newText)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            if (string.Equals(rows[index].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                rows[index] = rows[index] with { Text = newText };
                return;
            }
        }
    }

    private static void ReplaceSpeakerRow(List<TextTableRow> rows, TextTableRow row, string newSpeaker) =>
        ReplaceSpeakerRowByKey(rows, row.Key, newSpeaker);

    private static void ReplaceSpeakerRowByKey(List<TextTableRow> rows, string key, string newSpeaker)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            if (string.Equals(rows[index].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                rows[index] = rows[index] with { Speaker = newSpeaker };
                return;
            }
        }
    }

    /// <summary>
    /// 保存一行的说话人（双击说话人格触发）。
    ///
    /// 【存什么】用户输入的是**看到的显示名**（`夏疏影`）或代号（`Xia`）都行：
    /// 能对上角色卡就存代号（和剧情编辑器同一口径，引擎侧才认得出立绘 / 语音），
    /// 对不上就原样存（`？`、`店员`、`梦凪` 这类临时名字）。
    /// 留空 = 旁白。
    /// </summary>
    private void SaveSpeaker(TextTableRow row, TextTableRowFactory.RowVisual visual, string newSpeakerInput)
    {
        var chapter = _chapters.FirstOrDefault(item =>
            string.Equals(item.Code, row.ChapterCode, StringComparison.OrdinalIgnoreCase));
        if (chapter is null || _service is null)
        {
            return;
        }

        var trimmed = newSpeakerInput?.Trim() ?? string.Empty;
        var storageValue = trimmed.Length == 0
            ? string.Empty
            : _speakerStorageValue?.Invoke(trimmed) ?? trimmed;

        if (string.Equals(storageValue, row.Speaker, StringComparison.Ordinal))
        {
            // 只是把显示名换成了同一个代号（比如输入「夏疏影」）：不用写盘，恢复显示即可。
            UpdateSpeakerVisual(visual, row);
            return;
        }

        if (!_service.TryUpdateSpeaker(chapter, row.StableRowId, storageValue, out var rowIndex, out var error))
        {
            ShowTip($"没保存成功：{error}");
            return;
        }

        // 同上：说话人变了，后台还在读的全项目行不能再套回来。
        _dataGeneration++;

        RememberRowEdit(new RowEditUndoEntry(
            chapter.Code,
            row.StableRowId,
            row.RowName,
            RowEditUndoKind.Speaker,
            row.Speaker));

        // 行是 record：改说话人要换新实例，三份列表都跟着换（否则再搜一次会拿到旧名字）。
        ReplaceSpeakerRow(_chapterRows, row, storageValue);
        ReplaceSpeakerRow(_displayRows, row, storageValue);
        if (_allRows is not null)
        {
            ReplaceSpeakerRow(_allRows, row, storageValue);
            _allRowsFingerprint = BuildAllRowsFingerprint();
        }

        var updated = _displayRows.FirstOrDefault(item =>
            string.Equals(item.Key, row.Key, StringComparison.OrdinalIgnoreCase)) ?? (row with { Speaker = storageValue });
        UpdateSpeakerVisual(visual, updated);

        if (_selectedRow is not null &&
            string.Equals(_selectedRow.Key, row.Key, StringComparison.OrdinalIgnoreCase))
        {
            _selectedRow = updated;
        }

        // 章节"最后编辑到哪一行"跟着更新（和改正文一致）。
        ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));

        // 说话人变了：「该配 / 未配」的统计、语音 ✅/❌ 都可能跟着变，一起刷。
        RefreshVoiceMarkers();
        TextSaved?.Invoke(this, chapter.Code);
    }

    /// <summary>
    /// 说话人改完之后把那一格画正确：显示名 / 旁白、角色颜色、悬停代号。
    /// </summary>
    private void UpdateSpeakerVisual(TextTableRowFactory.RowVisual visual, TextTableRow row)
    {
        var display = SpeakerDisplayName(row);
        visual.SpeakerBlock.Text = display;
        visual.SpeakerBlock.Opacity = string.IsNullOrWhiteSpace(row.Speaker) ? 0.45 : 1;

        if (!string.IsNullOrWhiteSpace(row.Speaker) &&
            _speakerBrush?.Invoke(row.Speaker) is { } brush)
        {
            visual.SpeakerBlock.Foreground = brush;
        }
        else
        {
            // 改回旁白：把角色色清掉，回到主题默认前景。
            visual.SpeakerBlock.ClearValue(TextBlock.ForegroundProperty);
        }

        ToolTipService.SetToolTip(
            visual.SpeakerCell,
            !string.IsNullOrWhiteSpace(row.Speaker) &&
            !string.Equals(display, row.Speaker, StringComparison.Ordinal)
                ? row.Speaker
                : null);
    }

    // ---------------- 单行编辑撤销 ----------------

    /// <summary>记一步可撤销的单行编辑（只保留最近 100 步）。</summary>
    private void RememberRowEdit(RowEditUndoEntry entry)
    {
        _rowEditUndoHistory.Add(entry);
        if (_rowEditUndoHistory.Count > MaxRowEditUndoSteps)
        {
            _rowEditUndoHistory.RemoveAt(0);
        }

        UpdateRowUndoUi();
    }

    /// <summary>换章 / 刷新 / 重进页面：单行撤销栈不跟着跨上下文。</summary>
    private void ClearRowEditUndoHistory()
    {
        if (_rowEditUndoHistory.Count == 0)
        {
            UpdateRowUndoUi();
            return;
        }

        _rowEditUndoHistory.Clear();
        UpdateRowUndoUi();
    }

    private void UpdateRowUndoUi()
    {
        if (UndoEditButton is null)
        {
            return;
        }

        UndoEditButton.Visibility = _rowEditUndoHistory.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        ToolTipService.SetToolTip(
            UndoEditButton,
            _rowEditUndoHistory.Count > 0
                ? $"撤销上一次正文 / 说话人修改（Ctrl+Z），还可撤销 {_rowEditUndoHistory.Count} 步"
                : "撤销上一次正文 / 说话人修改（Ctrl+Z）");
    }

    private void UndoEditButton_Click(object sender, RoutedEventArgs e) => TryUndoLastRowEdit();

    private void UndoEditAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // 输入框 / 搜索框里 Ctrl+Z 是它们自己的文字撤销，不能拿去动已提交的表格内容。
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox)
        {
            return;
        }

        args.Handled = true;
        if (_rowEditUndoHistory.Count == 0)
        {
            return;
        }

        TryUndoLastRowEdit();
    }

    /// <summary>
    /// 撤销最近一次已提交的单行编辑（正文或说话人）：
    /// 把旧值写回磁盘，同步行列表、可见视觉、选中行、检查结果 / 语音标记与宿主编辑器。
    /// </summary>
    private void TryUndoLastRowEdit()
    {
        if (_service is null || _rowEditUndoHistory.Count == 0)
        {
            return;
        }

        var entry = _rowEditUndoHistory[^1];
        var chapter = _chapters.FirstOrDefault(item =>
            string.Equals(item.Code, entry.ChapterCode, StringComparison.OrdinalIgnoreCase));
        if (chapter is null)
        {
            _rowEditUndoHistory.RemoveAt(_rowEditUndoHistory.Count - 1);
            UpdateRowUndoUi();
            ShowTip("这一章已经不在了，这次编辑撤销不了。");
            return;
        }

        int rowIndex;
        string? error;
        var succeeded = entry.Kind == RowEditUndoKind.Text
            ? _service.TryUpdateText(
                chapter,
                entry.StableRowId,
                entry.BeforeValue,
                out rowIndex,
                out error)
            : _service.TryUpdateSpeaker(
                chapter,
                entry.StableRowId,
                entry.BeforeValue,
                out rowIndex,
                out error);
        if (!succeeded)
        {
            ShowTip($"撤销失败：{error}");
            return;
        }

        _rowEditUndoHistory.RemoveAt(_rowEditUndoHistory.Count - 1);
        UpdateRowUndoUi();
        _dataGeneration++;

        var key = $"{entry.ChapterCode}:{entry.StableRowId}";
        if (entry.Kind == RowEditUndoKind.Text)
        {
            ReplaceRowByKey(_chapterRows, key, entry.BeforeValue);
            ReplaceRowByKey(_displayRows, key, entry.BeforeValue);
            if (_allRows is not null)
            {
                ReplaceRowByKey(_allRows, key, entry.BeforeValue);
                _allRowsFingerprint = BuildAllRowsFingerprint();
            }

            if (_visuals.TryGetValue(key, out var textVisual))
            {
                textVisual.TextBlock.Text = entry.BeforeValue;
                ToolTipService.SetToolTip(
                    textVisual.TextCell,
                    string.IsNullOrWhiteSpace(entry.BeforeValue) ? "（空）" : entry.BeforeValue);
            }

            if (_selectedRow is not null &&
                string.Equals(_selectedRow.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                _selectedRow = _displayRows.FirstOrDefault(item =>
                    string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
                    ?? _chapterRows.FirstOrDefault(item =>
                        string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            }

            ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));

            var wasOnlyIssues = _onlyIssues;
            RefreshCheckResultsAfterTextEdit();
            if (wasOnlyIssues)
            {
                RenderRows();
            }
            else
            {
                RefreshVoiceMarkers();
            }
        }
        else
        {
            ReplaceSpeakerRowByKey(_chapterRows, key, entry.BeforeValue);
            ReplaceSpeakerRowByKey(_displayRows, key, entry.BeforeValue);
            if (_allRows is not null)
            {
                ReplaceSpeakerRowByKey(_allRows, key, entry.BeforeValue);
                _allRowsFingerprint = BuildAllRowsFingerprint();
            }

            var updated = _displayRows.FirstOrDefault(item =>
                string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
                ?? _chapterRows.FirstOrDefault(item =>
                    string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
                ?? _allRows?.FirstOrDefault(item =>
                    string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
            if (updated is not null)
            {
                if (_visuals.TryGetValue(key, out var speakerVisual))
                {
                    UpdateSpeakerVisual(speakerVisual, updated);
                }

                if (_selectedRow is not null &&
                    string.Equals(_selectedRow.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    _selectedRow = updated;
                }
            }

            ProjectWorkspaceService?.SaveChapterProgress(chapter, Math.Max(0, rowIndex));
            RefreshVoiceMarkers();
        }

        TextSaved?.Invoke(this, chapter.Code);
        TipToast.Show(
            TipToastSeverity.Success,
            "已撤销编辑",
            $"{entry.ChapterCode} 第 {entry.RowName} 句",
            owner: this);
    }

    private void ShowTip(string message)
    {
        TipToast.Show(TipToastSeverity.Warning, "文本", message, owner: this);
    }

    // ---------------- 搜索 ----------------

    /// <summary>Ctrl+F：把焦点交给搜索框并全选已有词（占位提示里写了这个快捷键）。</summary>
    private void FocusSearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchTimer?.Stop();
        _searchTimer?.Start();
        ClearSearchButton.Visibility = string.IsNullOrWhiteSpace(SearchBox.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            SetSearchText(string.Empty);
        }
        else if (e.Key == Windows.System.VirtualKey.Enter)
        {
            // 回车立刻搜，不等防抖。
            e.Handled = true;
            _searchTimer?.Stop();
            _ = ApplySearchAsync();
        }
    }

    private void SearchOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            _ = ApplySearchAsync();
        }
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e) => SetSearchText(string.Empty);

    private void SetSearchText(string text)
    {
        SearchBox.Text = text;
        _searchTimer?.Stop();
        _ = ApplySearchAsync();
    }

    private TextSearchOptions BuildSearchOptions()
    {
        return new TextSearchOptions(
            MatchCase: MatchCaseToggle.IsChecked == true,
            WholeCell: WholeCellToggle.IsChecked == true,
            UseRegex: RegexToggle.IsChecked == true);
    }

    private async Task ApplySearchAsync()
    {
        var searchVersion = ++_searchRequestVersion;
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            // ⚠️ 已经是章节视图时**不要重铺**（用户 2026-12-12 定位不滚的根因）。
            //
            // SetSearchText("") 会改 SearchBox.Text，有些情况下 TextChanged 会晚一拍才到，
            // 把 150ms 的防抖计时器又启动一次；那一拍跑回来时查询已经是空串，
            // 于是这里再 RenderRows() 一遍 —— 刚好在「定位到这句」设好待滚行之后，
            // 把待滚行清掉、表格重铺回顶部。表现就是"只选中、没滚过去"。
            var wasSearching = _isSearching;
            _isSearching = false;
            _searchTruncated = false;
            _highlightKeys = null;
            if (wasSearching)
            {
                RenderRows();
            }

            return;
        }

        var generation = _dataGeneration;
        try
        {
            // 全项目第一次搜要读 7 个 json（≈5.7MB），放后台，别卡界面。
            if (_allRows is null)
            {
                if (_project is null || _service is null)
                {
                    return;
                }

                var project = _project;
                var chapters = _chapters.ToList();
                var todoCounts = TextTableService.LoadTodoCounts(project);
                var service = _service;
                var loadWatch = Stopwatch.StartNew();
                var loaded = await Task.Run(() =>
                {
                    var rows = service.LoadAllRows(chapters, todoCounts, out var failedChapters);
                    return (Rows: rows, FailedChapters: failedChapters);
                });
                var loadMilliseconds = loadWatch.ElapsedMilliseconds;

                // 读盘期间用户可能又改了关键字 / 换项目 / 重进页面 / 离开页面：
                // 这一批已经过时，不能把旧项目或旧会话的行套到当前表上。
                if (searchVersion != _searchRequestVersion)
                {
                    return;
                }

                if (Visibility != Visibility.Visible ||
                    !string.Equals(SearchBox.Text?.Trim(), query, StringComparison.Ordinal))
                {
                    return;
                }

                if (generation != _dataGeneration || !ReferenceEquals(_project, project))
                {
                    // 读盘期间文本被改过 / 页面重进：按新数据重搜一次，
                    // 别让搜索框里明明有词、表格却还是旧视图。
                    _ = ApplySearchAsync();
                    return;
                }

                _allRows = loaded.Rows;
                _allRowsFailedChapters = loaded.FailedChapters;
                _allRowsFingerprint = BuildAllRowsFingerprint();
                _allRowsReuseLogged = false;
                UpdateStats();
                ToolboxLog.Info(
                    $"[性能] 文本分区：搜索「{ShortenQuery(query)}」读全项目 {loadMilliseconds} ms（{loaded.Rows.Count} 行" +
                    $"{(loaded.FailedChapters.Count > 0 ? $"，{loaded.FailedChapters.Count} 章读取失败" : string.Empty)}）");
                if (loaded.FailedChapters.Count > 0)
                {
                    ShowAllRowsLoadFailureToast(loaded.FailedChapters, "搜索");
                }
            }
            else if (!_allRowsReuseLogged)
            {
                _allRowsReuseLogged = true;
                ToolboxLog.Info(
                    $"[性能] 文本分区：搜索「{ShortenQuery(query)}」复用全项目缓存（{_allRows.Count} 行）");
            }

            if (searchVersion != _searchRequestVersion)
            {
                return;
            }

            if (Visibility != Visibility.Visible ||
                !string.Equals(SearchBox.Text?.Trim(), query, StringComparison.Ordinal))
            {
                return;
            }

            if (generation != _dataGeneration)
            {
                _ = ApplySearchAsync();
                return;
            }

            var rowsSnapshot = _allRows;
            if (rowsSnapshot is null)
            {
                return;
            }

            var options = BuildSearchOptions();
            var matchWatch = Stopwatch.StartNew();
            // 说话人也算命中范围：中文名和代号都认（用户 2026-12-12）。
            // 匹配放后台：正则再慢也不把界面按死；超时直接失败提示，不逐行静默跳过。
            var outcome = await Task.Run(() =>
            {
                var found = TextTableService.Search(
                    rowsSnapshot, query, options, SpeakerDisplayName, out var wasTruncated);
                return (Hits: found, Truncated: wasTruncated);
            });
            var hits = outcome.Hits;
            var truncated = outcome.Truncated;

            // 兜底：正则写坏了当普通文本搜，用户至少能看到"按文本搜的结果"而不是空表。
            if (hits.Count == 0 && options.UseRegex && searchVersion == _searchRequestVersion)
            {
                outcome = await Task.Run(() =>
                {
                    var found = TextTableService.Search(
                        rowsSnapshot, query, options with { UseRegex = false }, SpeakerDisplayName, out var wasTruncated);
                    return (Hits: found, Truncated: wasTruncated);
                });
                hits = outcome.Hits;
                truncated = outcome.Truncated;
            }

            if (searchVersion != _searchRequestVersion)
            {
                return;
            }

            if (Visibility != Visibility.Visible ||
                !string.Equals(SearchBox.Text?.Trim(), query, StringComparison.Ordinal))
            {
                return;
            }

            if (generation != _dataGeneration)
            {
                _ = ApplySearchAsync();
                return;
            }

            ToolboxLog.Info(
                $"[性能] 文本分区：匹配「{ShortenQuery(query)}」{matchWatch.ElapsedMilliseconds} ms，命中 {hits.Count} 行{(truncated ? "（已截断）" : string.Empty)}");

            ResetOnlyIssues();
            _isSearching = true;
            _searchTruncated = truncated;
            // 高亮跟着这一批命中走：铺表时按它标粗（以前是铺完整表再全表扫一遍视觉）。
            // MatchIndex < 0 = 命中在说话人上，正文不该加粗（不然看到"哪里都没对上"的粗体）。
            _highlightKeys = hits
                .Where(hit => hit.MatchIndex >= 0)
                .Select(hit => hit.Row.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _displayRows = hits.Select(hit => hit.Row).ToList();
            RenderRows();
        }
        catch (RegexMatchTimeoutException error)
        {
            if (searchVersion == _searchRequestVersion)
            {
                ToolboxLog.Warn($"[文本] 正则搜索超时：{ShortenQuery(query)}", error);
                ShowTip("正则匹配超时：表达式太复杂，已经停止搜索；请简化后再试。");
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException
                or FormatException or JsonException)
        {
            if (searchVersion == _searchRequestVersion)
            {
                ToolboxLog.Warn($"[文本] 搜索失败：{ShortenQuery(query)}", error);
                ShowTip("搜索失败，详情已写入 Log。");
            }
        }
    }

    private string BuildAllRowsFingerprint()
    {
        return _project is null || _service is null
            ? string.Empty
            : _service.BuildCacheFingerprint(_project, _chapters);
    }

    /// <summary>
    /// 说话人列显示的文字：能对上角色卡就是中文名（`Xia` → 夏疏影），
    /// 否则原样显示（`？`、`店员` 这类不是角色）；空 = 旁白。
    ///
    /// 搜索用的是同一份文字，所以搜"夏疏影"和搜"Xia"都能命中。
    /// </summary>
    private string SpeakerDisplayName(TextTableRow row)
    {
        if (string.IsNullOrWhiteSpace(row.Speaker))
        {
            return "旁白";
        }

        var display = _speakerDisplayName?.Invoke(row.Speaker);
        return string.IsNullOrWhiteSpace(display) ? row.Speaker : display;
    }

    /// <summary>日志里只放一小段关键字：搜索框里可能粘了一整段正文。</summary>
    private static string ShortenQuery(string query) =>
        query.Length <= 24 ? query : query[..24] + "…";

    // ---------------- 检查器 ----------------

    /// <summary>行键 → 问题列表（检查跑一次，跟着表格一起用）。</summary>
    private readonly Dictionary<string, IReadOnlyList<TextIssue>> _issues =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _onlyIssues;

    private async void CheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || _project is null)
        {
            return;
        }

        var generation = _dataGeneration;
        if (_allRows is null)
        {
            var project = _project;
            var chapters = _chapters.ToList();
            var service = _service;
            var todoCounts = TextTableService.LoadTodoCounts(project);
            (List<TextTableRow> Rows, List<string> FailedChapters) loaded;
            try
            {
                loaded = await Task.Run(() =>
                {
                    var rows = service.LoadAllRows(chapters, todoCounts, out var failedChapters);
                    return (Rows: rows, FailedChapters: failedChapters);
                });
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException
                    or FormatException or JsonException)
            {
                ToolboxLog.Warn("[文本] 检查前读取全项目失败。", error);
                ShowTip("检查失败：读取文本时出错，详情已写入 Log。");
                return;
            }

            // 读盘期间换了项目 / 重进页面 / 离开页面：这批结果不能拿来检查当前表。
            if (Visibility != Visibility.Visible)
            {
                return;
            }

            if (generation != _dataGeneration)
            {
                // 读盘期间行内编辑改过文本：检查结果会基于旧内容，让用户再点一次。
                ShowTip("读盘期间文本有改动，请再点一次检查。");
                return;
            }

            _allRows = loaded.Rows;
            _allRowsFailedChapters = loaded.FailedChapters;
            _allRowsFingerprint = BuildAllRowsFingerprint();
            _allRowsReuseLogged = false;
        }

        _issues.Clear();
        foreach (var pair in TextTableService.CheckAll(_allRows))
        {
            _issues[pair.Key] = pair.Value;
        }

        // 问题全部修完后再点检查：不能把「只看问题」留成禁用但勾选的空表。
        if (_issues.Count == 0)
        {
            ResetOnlyIssues();
        }

        PatchIssues();
        OnlyIssuesToggle.IsEnabled = _issues.Count > 0;
        RenderRows();

        var checkMessage = _issues.Count == 0
            ? "空文本 / 过长 / 首尾空格 / 标点 / 花括号 / 重复句 都没命中。"
            : "点「只看问题」把它们筛出来。";
        if (_allRowsFailedChapters.Count > 0)
        {
            checkMessage +=
                $"\n注意：{string.Join("、", _allRowsFailedChapters)} 读取失败，未参与本次检查（详情见 Log）。";
        }

        TipToast.Show(
            _issues.Count == 0 && _allRowsFailedChapters.Count == 0
                ? TipToastSeverity.Success
                : TipToastSeverity.Warning,
            _issues.Count == 0
                ? _allRowsFailedChapters.Count == 0 ? "没发现问题" : "检查完成，但有章节未参与"
                : $"发现 {_issues.Count} 行有问题",
            checkMessage,
            owner: this);
    }

    /// <summary>
    /// 行内改完正文后，把已经跑过的检查结果重算一遍。
    /// 检查是全项目的（重复句要算次数），只能整批重算，不能只改一行。
    /// </summary>
    private void RefreshCheckResultsAfterTextEdit()
    {
        if (_issues.Count == 0 || _allRows is null)
        {
            return;
        }

        _issues.Clear();
        foreach (var pair in TextTableService.CheckAll(_allRows))
        {
            _issues[pair.Key] = pair.Value;
        }

        PatchIssues();
        if (_issues.Count == 0)
        {
            ResetOnlyIssues();
        }

        OnlyIssuesToggle.IsEnabled = _issues.Count > 0;
    }

    private void OnlyIssuesToggle_Click(object sender, RoutedEventArgs e)
    {
        _onlyIssues = OnlyIssuesToggle.IsChecked == true;
        _selectedRow = null;
        RenderRows();
    }

    /// <summary>丢掉旧的检查结果（重新读盘之后调）。</summary>
    private void ClearIssues()
    {
        _issues.Clear();
        _onlyIssues = false;
        OnlyIssuesToggle.IsChecked = false;
        OnlyIssuesToggle.IsEnabled = false;
    }

    /// <summary>退出"只看问题"视角（换章、开始搜索时调 —— 两种跨章视角不该叠着）。</summary>
    private void ResetOnlyIssues()
    {
        if (!_onlyIssues)
        {
            return;
        }

        _onlyIssues = false;
        OnlyIssuesToggle.IsChecked = false;
    }

    /// <summary>
    /// 把检查结果贴到行上（行是 record，只能换新实例）。
    /// 三份列表都要贴：当前章、搜索结果、全项目缓存 —— 否则换个视角问题标记就没了。
    /// </summary>
    private void PatchIssues()
    {
        TextTableRow Patch(TextTableRow row) =>
            row with { Issues = _issues.TryGetValue(row.Key, out var list) ? list : null };

        // ⚠️ 原地换元素，别换 List 本身：ItemsRepeater.ItemsSource 拿着 _displayRows 的引用，
        // 重新赋一个新 List 会让之后滚动新造出来的行读到旧记录（新 ⚠ / 语音标记丢失）。
        for (var index = 0; index < _chapterRows.Count; index++)
        {
            _chapterRows[index] = Patch(_chapterRows[index]);
        }

        for (var index = 0; index < _displayRows.Count; index++)
        {
            _displayRows[index] = Patch(_displayRows[index]);
        }

        if (_allRows is not null)
        {
            for (var index = 0; index < _allRows.Count; index++)
            {
                _allRows[index] = Patch(_allRows[index]);
            }
        }
    }

    // ---------------- 批量替换 ----------------

    /// <summary>上一次替换的备份（撤销用）。null = 这次会话还没替换过。</summary>
    private TextReplaceResult? _lastReplace;

    /// <summary>上面那次替换属于哪个项目：换项目后撤销按钮不能还指着旧项目的备份。</summary>
    private string? _lastReplaceProjectPath;

    private async void ReplaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || _chapters.Count == 0)
        {
            return;
        }

        try
        {
            await ShowReplaceDialogAsync();
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[文本] 批量替换失败。", error);
            ShowTip("批量替换失败，详情已写入 Log。");
        }
    }

    /// <summary>
    /// 替换对话框：查找 / 替换 / 选项 / 范围 / 逐条预览 / 勾选。
    ///
    /// 【为什么先出预览再改】这是从 Excel「查找全部」和 memoQ「Preview and replace」抄的：
    /// 批量改文本最怕"点完才发现改错了对象"，而改完再看就晚了。
    /// 【为什么动手前备份】文本没有后悔药就是灾难（Lokalise 的文档里也是这么提醒的）。
    /// </summary>
    private async Task ShowReplaceDialogAsync()
    {
        if (_service is null)
        {
            return;
        }

        var findBox = new TextBox
        {
            Header = "查找",
            PlaceholderText = "要替换的文字（正则模式下按表达式）"
        };
        var replaceBox = new TextBox
        {
            Header = "替换为",
            PlaceholderText = "留空 = 删除匹配到的内容"
        };

        var matchCase = new CheckBox { Content = "区分大小写" };
        var wholeCell = new CheckBox { Content = "整句匹配" };
        var regex = new CheckBox { Content = "正则" };
        var optionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children = { matchCase, wholeCell, regex }
        };

        var scope = new ComboBox
        {
            Header = "范围",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        scope.Items.Add("当前章节");
        scope.Items.Add("全部章节");
        scope.SelectedIndex = 0;

        var summaryText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        };

        var rowsPanel = new StackPanel { Spacing = 2 };
        var checks = new List<(TextReplacePlanItem Item, CheckBox Box)>();

        var body = new StackPanel { Spacing = 12, MinWidth = 520 };
        body.Children.Add(findBox);
        body.Children.Add(replaceBox);
        body.Children.Add(optionsRow);
        body.Children.Add(scope);
        body.Children.Add(summaryText);
        body.Children.Add(new ScrollViewer
        {
            Content = rowsPanel,
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        var refreshTimer = DispatcherQueue.CreateTimer();
        refreshTimer.Interval = TimeSpan.FromMilliseconds(200);
        refreshTimer.IsRepeating = false;

        // 预览请求版本：防抖 / 读全项目期间又输入时，旧的异步预览回来不能覆盖新的。
        var previewVersion = 0;
        string? previewSignature = null;

        string BuildReplaceSignature(string find, string replace, TextSearchOptions options, bool allChapters) =>
            $"{(allChapters ? 1 : 0)}|{(options.MatchCase ? 1 : 0)}{(options.WholeCell ? 1 : 0)}{(options.UseRegex ? 1 : 0)}|" +
            $"{find.Length}:{find}|{replace.Length}:{replace}";

        async Task RefreshAsync()
        {
            var version = ++previewVersion;
            checks.Clear();
            rowsPanel.Children.Clear();
            previewSignature = null;

            var find = findBox.Text ?? string.Empty;
            if (find.Length == 0)
            {
                summaryText.Text = "先输入要查找的内容。";
                return;
            }

            var replace = replaceBox.Text ?? string.Empty;
            var options = BuildOptions();
            var allChapters = scope.SelectedIndex == 1;
            var signature = BuildReplaceSignature(find, replace, options, allChapters);

            try
            {
                if (allChapters && _allRows is null && _project is not null)
                {
                    summaryText.Text = "正在读取全部章节…";
                    var project = _project;
                    var chapters = _chapters.ToList();
                    var service = _service!;
                    var todoCounts = TextTableService.LoadTodoCounts(project);
                    var generation = _dataGeneration;
                    var loaded = await Task.Run(() =>
                    {
                        var rows = service.LoadAllRows(chapters, todoCounts, out var failedChapters);
                        return (Rows: rows, FailedChapters: failedChapters);
                    });

                    // 期间对话框关了 / 又输入了新条件 / 页面重读了：这一批预览作废。
                    if (version != previewVersion || generation != _dataGeneration)
                    {
                        return;
                    }

                    _allRows = loaded.Rows;
                    _allRowsFailedChapters = loaded.FailedChapters;
                    _allRowsFingerprint = BuildAllRowsFingerprint();
                    _allRowsReuseLogged = false;
                    UpdateStats();
                }

                if (version != previewVersion)
                {
                    return;
                }

                // 坏章没参与预览时，摘要里点出来 —— 否则「没有会被改动的行」会把缺章说成全项目没问题。
                var scopeWarning = allChapters
                    ? _allRowsFailedChapters.Count == 0
                        ? string.Empty
                        : $"注意：{string.Join("、", _allRowsFailedChapters)} 读取失败，未参与全部章节的预览 / 替换（详情见 Log）。"
                    : string.IsNullOrWhiteSpace(_chapterLoadError)
                        ? string.Empty
                        : $"当前章节读取失败：{_chapterLoadError}（详情见 Log）。";
                var scopeSuffix = scopeWarning.Length == 0 ? string.Empty : $"\n{scopeWarning}";

                var source = allChapters ? (_allRows ?? []) : _chapterRows;
                var plan = TextTableService.BuildReplacePreview(source, find, replace, options, out var truncated);

                if (version != previewVersion)
                {
                    return;
                }

                if (plan.Count == 0)
                {
                    summaryText.Text = "没有会被改动的行。" + scopeSuffix;
                    previewSignature = signature;
                    return;
                }

                var truncatedNote = truncated
                    ? $"（只列出前 {TextTableService.MaxReplacePreview} 条，超出的这次不会改）"
                    : string.Empty;
                summaryText.Text = allChapters
                    ? $"将影响 {plan.Count} 行（跨章节）。勾掉不想改的，再点「替换选中」。{truncatedNote}"
                    : $"将影响 {plan.Count} 行。勾掉不想改的，再点「替换选中」。{truncatedNote}";
                summaryText.Text += scopeSuffix;

                foreach (var item in plan)
                {
                    var box = new CheckBox
                    {
                        IsChecked = true,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 4, 0, 0)
                    };

                    var caption = new StackPanel { Spacing = 1 };
                    caption.Children.Add(new TextBlock
                    {
                        Text = $"{item.ChapterCode} · {StorySectionDisplay.FormatName(item.Section)} · 第 {item.RowName} 句",
                        FontSize = 11,
                        Opacity = 0.65
                    });
                    caption.Children.Add(new TextBlock
                    {
                        Text = $"{item.BeforeText}  →  {item.AfterText}",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 2
                    });

                    var line = new Grid { ColumnSpacing = 6 };
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    line.Children.Add(box);
                    Grid.SetColumn(caption, 1);
                    line.Children.Add(caption);
                    rowsPanel.Children.Add(line);

                    checks.Add((item, box));
                }

                previewSignature = signature;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException
                    or FormatException or JsonException or RegexMatchTimeoutException)
            {
                if (version == previewVersion)
                {
                    ToolboxLog.Warn("[文本] 替换预览失败。", error);
                    checks.Clear();
                    rowsPanel.Children.Clear();
                    previewSignature = null;
                    var failureNote = allChapters && _allRowsFailedChapters.Count > 0
                        ? $"\n注意：{string.Join("、", _allRowsFailedChapters)} 读取失败，未参与全部章节的预览 / 替换（详情见 Log）。"
                        : string.Empty;
                    summaryText.Text = (error is RegexMatchTimeoutException
                        ? "正则匹配超时，请换一个更简单的表达式。"
                        : $"预览失败：{error.Message}") + failureNote;
                }
            }
        }

        TextSearchOptions BuildOptions() => new(
            MatchCase: matchCase.IsChecked == true,
            WholeCell: wholeCell.IsChecked == true,
            UseRegex: regex.IsChecked == true);

        void ScheduleRefresh()
        {
            refreshTimer.Stop();
            refreshTimer.Start();
        }

        refreshTimer.Tick += (_, _) => _ = RefreshAsync();
        findBox.TextChanged += (_, _) => ScheduleRefresh();
        replaceBox.TextChanged += (_, _) => ScheduleRefresh();
        matchCase.Click += (_, _) => ScheduleRefresh();
        wholeCell.Click += (_, _) => ScheduleRefresh();
        regex.Click += (_, _) => ScheduleRefresh();
        scope.SelectionChanged += (_, _) => ScheduleRefresh();

        var confirmed = await ToolboxDialog.ShowAsync(
            XamlRoot,
            "批量替换",
            body,
            "替换选中",
            "取消");
        refreshTimer.Stop();
        previewVersion++;

        if (!confirmed)
        {
            return;
        }

        var selected = checks.Where(entry => entry.Box.IsChecked == true)
            .Select(entry => entry.Item)
            .ToList();

        if (selected.Count == 0)
        {
            ShowTip("一处都没勾选，什么都没改。");
            return;
        }

        var find = findBox.Text ?? string.Empty;
        var replace = replaceBox.Text ?? string.Empty;
        var options = BuildOptions();
        var currentSignature = BuildReplaceSignature(find, replace, options, scope.SelectedIndex == 1);
        if (!string.Equals(currentSignature, previewSignature, StringComparison.Ordinal))
        {
            ShowTip("预览还没完成或查找条件刚改过，请等预览出来后再确认。");
            return;
        }

        var result = _service.ApplyReplace(
            selected,
            _chapters,
            find,
            replace,
            options,
            out var error);

        if (error is not null)
        {
            ShowTip(error);
        }

        if (result.Replaced > 0)
        {
            _lastReplace = result;
            _lastReplaceProjectPath = _project?.Path;
            UndoReplaceButton.Visibility = Visibility.Visible;

            // 改完要让编辑器知道（它内存里那份旧文档会把改动盖回去）。
            foreach (var backup in result.Backups)
            {
                TextSaved?.Invoke(this, backup.Chapter.Code);
            }

            _allRows = null;
            _allRowsFailedChapters = [];
            Reload();

            TipToast.Show(
                TipToastSeverity.Success,
                "已替换",
                $"{result.Replaced} 行 · 备份 {result.Backups.Count} 章",
                owner: this);
        }
    }

    /// <summary>
    /// 撤销上一次批量替换。
    ///
    /// ⚠️ 是**整章回滚**：备份之后对这一章的任何改动都会一起没。所以先问一句，
    /// 而且把"整章"这两个字写在确认框里 —— 不能让人以为只撤了那几行。
    /// </summary>
    private async void UndoReplaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || _lastReplace is null || _lastReplace.Backups.Count == 0)
        {
            return;
        }

        var chapters = string.Join("、", _lastReplace.Backups.Select(item => item.Chapter.Code));
        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            "撤销这次替换？",
            $"会用替换前的备份把 {chapters} 还原成**整章**的旧样子。\n\n"
            + "注意：替换之后你如果又在别处改过这一章，那些改动也会一起没。",
            "还原整章",
            "取消");
        if (!confirmed)
        {
            return;
        }

        var restored = _service.RestoreBackups(_lastReplace.Backups, out var error);
        if (error is not null)
        {
            if (restored > 0)
            {
                // 前面的章已经回滚了：磁盘变了，表格 / 编辑器内存 / 缓存都得跟着刷新，
                // 否则界面还显示替换后的内容，编辑器下一次保存又会把磁盘盖回去。
                // 没还原的章保留在 _lastReplace 里，用户可以再点一次撤销重试。
                foreach (var backup in _lastReplace.Backups.Take(restored))
                {
                    TextSaved?.Invoke(this, backup.Chapter.Code);
                }

                _allRows = null;
                _allRowsFailedChapters = [];
                Reload();
            }

            ShowTip(error);
            return;
        }

        foreach (var backup in _lastReplace.Backups)
        {
            TextSaved?.Invoke(this, backup.Chapter.Code);
        }

        _lastReplace = null;
        _lastReplaceProjectPath = null;
        UndoReplaceButton.Visibility = Visibility.Collapsed;
        _allRows = null;
        _allRowsFailedChapters = [];
        Reload();

        TipToast.Show(TipToastSeverity.Success, "已还原", $"{restored} 章", owner: this);
    }

    // ---------------- 导出 ----------------

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_displayRows.Count == 0)
        {
            ShowTip("表格里还没有东西可导出。");
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedFileName = _isSearching
                ? "文本搜索结果"
                : $"{_chapterCode}_文本",
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            DefaultFileExtension = ".csv"
        };
        picker.FileTypeChoices.Add("CSV 表格", new List<string> { ".csv" });

        if (HostWindow is not null)
        {
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                WinRT.Interop.WindowNative.GetWindowHandle(HostWindow));
        }

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        try
        {
            var csv = BuildCsv(_displayRows);
            // 带 BOM：不带的话 Excel 打开是乱码，这是用户最容易骂街的一步。
            await File.WriteAllTextAsync(file.Path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            TipToast.Show(
                TipToastSeverity.Success,
                "已导出",
                $"{_displayRows.Count} 行{(_isSearching && _searchTruncated ? $"（搜索结果已截断，仅前 {TextTableService.MaxSearchHits} 句）" : string.Empty)} → {Path.GetFileName(file.Path)}",
                owner: this);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowTip($"导出失败：{error.Message}");
        }
    }

    /// <summary>
    /// 生成 CSV。口径：章节 / 小节 / 句 / 说话人 / 正文。
    /// 小节用**显示口径**（0 起），和界面上看到的一致 —— 两处对不上会让人以为导错了文件。
    /// </summary>
    internal static string BuildCsv(IEnumerable<TextTableRow> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine("章节,小节,句,说话人,正文");
        foreach (var row in rows)
        {
            builder.Append(EscapeCsv(row.ChapterCode)).Append(',')
                .Append(EscapeCsv(StorySectionDisplay.FormatName(row.Section))).Append(',')
                .Append(EscapeCsv(row.RowName)).Append(',')
                .Append(EscapeCsv(string.IsNullOrWhiteSpace(row.Speaker) ? "旁白" : row.Speaker)).Append(',')
                .Append(EscapeCsv(row.Text))
                .AppendLine();
        }

        return builder.ToString();
    }

    private static string EscapeCsv(string value)
    {
        var text = value ?? string.Empty;
        if (text.IndexOfAny([',', '"', '\n', '\r']) < 0)
        {
            return text;
        }

        return "\"" + text.Replace("\"", "\"\"") + "\"";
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
