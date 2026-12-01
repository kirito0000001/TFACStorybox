using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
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

    // ---------------- 多选（2026-12-01） ----------------
    //
    // 【交互口径（用户 2026-12-01 定）】
    //   · **单击不改**：还是"进目录 / 打开文件"，不加双击那一套；
    //   · 多选**只能从空白处拖框**开始；
    //   · 选中 ≥ 1 个之后，Ctrl / Shift 才开始生效（在卡片上点也能加选）；
    //   · 有选中时，动作卡（删除 / 移动）排到最前面，「新建文件夹」让位。
    //
    // 【为什么选中态只改右上角角标】用户明确：「选中态只要让右上角的•格式
    // 变成•已选中就行了，最好不要改变结构」。所以不加边框、不铺底色、
    // 不套外层容器 —— 卡片结构一个字节都不动。

    /// <summary>当前选中的条目（文件或目录的绝对路径）。</summary>
    private readonly HashSet<string> _sourceSelection = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 每张卡右上角角标的引用：选中时把「• DOCX」换成「• 已选中」，
    /// 取消时换回去。键是卡片的 Tag（绝对路径）。
    ///
    /// 每次重铺都会清空重建 —— 卡片对象是新的，旧引用没有意义。
    /// </summary>
    private readonly Dictionary<string, SourceCardBadge> _sourceCardBadges =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>一张卡的角标：控件 + 平时的文字/颜色（选中时要能换回去）。
    /// 文件夹卡没有"格式"文字，所以平时 badge 是隐藏的、右上角显示文件夹图标；
    /// 选中时图标让位、badge 显示「• 已选中」。<paramref name="Icon"/> 就是那个图标。</summary>
    private sealed record SourceCardBadge(
        TextBlock Block,
        string NormalText,
        Windows.UI.Color NormalColor,
        FontIcon? Icon = null);

    /// <summary>选中态的角标文字（用户指定的字面）。</summary>
    private const string SourceSelectedBadgeText = "• 已选中";

    /// <summary>多选模式的常驻提示句柄。</summary>
    private TipToast.TipToastHandle? _sourceSelectionTipHandle;

    /// <summary>
    /// 维护多选常驻提示：有选中就显示「已选中 N 项」+ 操作说明，没有就关掉。
    ///
    /// 【为什么用常驻】用户 2026-12-01：「给多选模式也加一个常驻tips吧，还是需要的」——
    /// 多选是个"模式"，进去之后单击语义变了（不再是打开）。没有常驻提示的话，
    /// 用户很容易忘了自己在多选模式里，点一下卡片发现没打开还以为坏了。
    ///
    /// 【为什么用 UpdateHandle 而不是关了重建】选中数每变一次就重建会闪一下，
    /// 还会打断入场动画。直接改文字最干净。
    /// </summary>
    private void UpdateSourceSelectionTip()
    {
        if (_sourceSelection.Count == 0)
        {
            if (_sourceSelectionTipHandle is not null)
            {
                TipToast.DismissHandle(_sourceSelectionTipHandle);
                _sourceSelectionTipHandle = null;
            }

            return;
        }

        var title = $"已选中 {_sourceSelection.Count} 项";
        const string message = "单击卡片加选 / 再点一次取消；Esc 退出多选";

        if (_sourceSelectionTipHandle is { IsValid: true })
        {
            TipToast.UpdateHandle(_sourceSelectionTipHandle, title, message);
            return;
        }

        _sourceSelectionTipHandle = TipToast.ShowPersistent(
            TipToastSeverity.Info,
            title,
            message);
    }

    /// <summary>是否正在从空白处拉框。</summary>
    private bool _isMarqueeSelecting;


    /// <summary>框选事件只挂一次（重铺卡片不会重挂）。</summary>
    private bool _sourceSelectionHandlersAttached;

    /// <summary>
    /// 关掉源文件分区（离开它时调）。
    ///
    /// 【为什么做成方法而不是让别处直接写 <c>_browsingSourceFiles = false</c>】
    /// 这个开关决定了一堆东西：路径栏 ←/↑ 走谁、拖入落到哪、导入按钮露不露。
    /// 散在素材页/章节卡页/回项目列表四处各写一遍，漏一处就是"点了没反应"那种 bug。
    /// 收成一个入口，以后加状态也只改这里。
    /// </summary>
    private void LeaveSourceFilesPartition()
    {
        // 移动模式必须在这里收掉：常驻提示是全局的，人走了它还挂在屏幕上，
        // 而且下次进源文件区会莫名其妙带着"正在移动"的状态（用户 2026-12-01）。
        EndSourceMove(refresh: false, reason: "离开源文件分区");
        // 多选的常驻提示同理 —— 一起收掉。
        _sourceSelection.Clear();
        UpdateSourceSelectionTip();
        _browsingSourceFiles = false;
    }

    /// <summary>当前目录，相对 <c>Assets/源文件</c>；空串 = 根。</summary>
    private string _sourceRelativePath = string.Empty;

    /// <summary>目录深度上限：**含第一层**（外部实践建议 4~5 层封顶）。</summary>
    private const int SourceFileMaxDepth = 5;

    /// <summary>
    /// 固定结构：9 大类 + 各自的固定二层（2026-12-01 定稿）。
    ///
    /// 【为什么固定】用户：「二层也要固定好，真正可以自由发挥的只有层末尾」——
    /// 固定二层等于一张"该有的东西"清单，哪格是空的就说明项目还缺它。
    ///
    /// 【一二层锁死】用户 2026-12-01：「1层2层我们定好的不准改名和换位置，锁死」。
    /// 这两层是分类体系的骨架，改了会让所有项目的目录对不上。
    /// 见 <see cref="IsLockedSourceFolder"/>：固定层不给重命名/移动/删除，只能往里放东西。
    ///
    /// 【立绘为什么没有二层】用户：「立绘直接收录源文件，不需要二层，
    /// 因为分层其实和素材功能重复了」—— 分层结构在素材区已经有了，
    /// 源文件这边再按阶段分一遍是重复。所以立绘的文件直接放在 `立绘/` 下，
    /// 用户按角色自建（真实项目里就是 `立绘/绮/动作一…`）。
    ///
    /// 【第二项 bool = 这一格的内容会不会进游戏】（用户 2026-12-01）
    /// 常驻格子按这个上色，一眼看出"这堆是素材还是资料"：
    /// true → 蓝（进游戏），false → 绿（不进游戏）；
    /// 用户自己建的文件夹不在表里，保持默认色。
    ///
    /// 【两级都有颜色】（用户 2026-12-01：「一层也可以染色吧」）
    /// 第一层和第二层各带一个 bool，语义都是"这类东西会不会进游戏"：
    /// true → 蓝，false → 绿。
    ///
    /// 【为什么大类单独标、不从二层推导】影像是个反例：三个二层进游戏、`原始素材` 不进，
    /// 推导出来的结论会随内容变化而摇摆。显式标一次更清楚：
    /// 大类说的是"这类东西总体上算不算游戏资产"，二层说的是"这一格具体进不进"。
    ///
    /// 【为什么没有「暂存」】2026-12-01 定稿去掉了 —— 新结构里每个分类都有自己的
    /// 自由层，不确定的东西直接放进对应类的自由层即可，不需要额外的收件箱。
    /// </summary>
    private static readonly (string Name, bool FeedsGame, (string Name, bool FeedsGame)[] Children)[] SourceFileTaxonomy =
    [
        ("图像", true,
        [
            ("背景", true),
            ("事件CG", true),
            ("道具图", true)
        ]),
        // 影像整体是游戏资产；只有「原始素材」是剪辑的输入端，成品才进游戏。
        ("影像", true,
        [
            ("片头片尾", true),
            ("演出动画", true),
            ("L2D与动效", true),
            ("原始素材", false)
        ]),
        ("音频", true,
        [
            ("BGM", true),
            ("环境音", true),
            ("音效", true),
            ("语音", true)
        ]),
        // 立绘无固定二层：用户按角色自建，分层在素材区已经做过一遍。
        ("立绘", true, []),
        ("游戏工程", true,
        [
            ("UI", true),
            ("图标", true),
            ("程序源码", true),
            ("配置与数据", true),
            ("字体", true),
            ("插件与工具", true)
        ]),
        ("周边", false,
        [
            ("实体周边", false),
            ("同人授权", false)
        ]),
        ("宣传", false,
        [
            ("PV", false),
            ("商店页", false),
            ("宣传图", false),
            ("展会", false)
        ]),
        ("文档", false,
        [
            ("企划与设计", false),
            ("剧本", false),
            ("对照表", false),
            ("合同与授权", false)
        ]),
        // 设定横跨文本与图像，所以按**对象**分而不是按媒体分：
        // 找「绮的设定」时，文字和三视图应该在同一个格子下面。
        ("设定", false,
        [
            ("角色", false),
            ("世界观", false),
            ("美术风格", false),
            ("玩法与系统", false)
        ])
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
        // 进分区时兜一次：上次若因为异常没走 LeaveSourceFilesPartition，
        // 残留的移动模式和常驻提示会带进来（这里 refresh:false，还没铺卡片）。
        EndSourceMove(refresh: false, reason: "进入源文件分区（清理残留）");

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
        // 框选的指针事件也只挂一次。
        EnsureSourceSelectionHandlers();
        FillSourceFileFolder();

        // 路径栏按钮随当前目录变：根层置灰 ←、自动归档里收「导入」。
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

        // 文件夹卡要递归量大小（见 BuildSourceFolderSummary），这里量一下耗时 ——
        // 上万文件的目录一旦卡起来，日志里能直接看到是这一步。
        var fillWatch = System.Diagnostics.Stopwatch.StartNew();

        EnsureSourceFileTaxonomyFolders();

        var currentPath = SourceFileCurrentPath;
        if (!Directory.Exists(currentPath))
        {
            Directory.CreateDirectory(currentPath);
        }

        // 路径栏显示「面包屑」，但「打开文件夹」要拿真实绝对路径。
        SetAssetLibraryPathCore(currentPath);
        // 「上一层」在根目录禁用。
        var atFirstLevel = string.IsNullOrEmpty(_sourceRelativePath);
        SetAssetLibraryUpEnabled(!atFirstLevel);
        // 「返回」= 回本区第一层：已经在第一层就置灰（用户 2026-12-01）。
        AssetLibraryPathBar?.SetBackEnabled(!atFirstLevel);
        // 「导入」在自动归档里必须收掉（那是只读区）。每次换目录都重算 ——
        // 只算一次的话，从普通目录走进自动归档，按钮会一直挂着。
        UpdateAssetLibraryImportAvailability();
        AssetBrowserHost.SetCardsVisible(true);
        AssetBrowserHost.ResetScroll();

        var cards = new List<object>();

        // 重铺 = 卡片对象全换新，旧角标引用没有意义了。
        _sourceCardBadges.Clear();
        // 选中**不清空**：重铺可能只是"选中变了要重排动作卡"。
        // 但要把已经不存在的路径剔掉（刚才可能删了/移走了）。
        // 换目录时才由调用方显式清（见 EnterSourceFolder / LeaveSourceFolderOrPage）。
        _sourceSelection.RemoveWhere(path => !File.Exists(path) && !Directory.Exists(path));

        // ---- 移动模式：第一张是「移动到此处」----
        // 用户 2026-12-01：「《移动到此处》会在第一个位置」。
        // 它代表**当前所在的这个目录** —— 拖了半天其实就是想放这儿的情况很常见，
        // 摆在最前面一下就能点到，不用再找。
        if (_sourceMoveSession is not null)
        {
            var relativeForLog = Path.GetRelativePath(SourceFileRoot, currentPath)
                .Replace(Path.DirectorySeparatorChar, '/');
            var blockReason = IsSourceRootFolder(currentPath)
                ? "根目录"
                : IsSourceTopCategory(currentPath)
                    ? "第一层大类"
                    : "可放";
            AppendLog(
                LogKind.Info,
                $"[移动] 落点判定：{relativeForLog}（{relativeForLog.Split('/').Length} 段）→ {blockReason}");

            if (CanDropIntoFolder(currentPath))
            {
                cards.Add(CreateMoveHereCard());
            }
            else
            {
                // 只有根和大类不能放（固定二层是装东西的格子，能放）。
                // 必须给张说明卡 —— 否则用户看到「移动到此处」不见了，会以为功能坏了。
                cards.Add(CreateMoveBlockedCard());
            }
        }

        // ---- 多选：动作卡排最前，「新建文件夹」让位 ----
        // 用户 2026-12-01：「可选动作就作为扁框出现在前面，此时隐藏新建文件夹，
        // 把动作都放在前面。有删除/移动，目前就这两个」。
        //
        // ⚠️ 和移动模式互斥：正在搬东西时不该再叠一层多选动作。
        var selectionActive = _sourceMoveSession is null && _sourceSelection.Count > 0;
        if (selectionActive)
        {
            cards.Add(CreateSourceSelectionActionCard(
                "删除",
                $"删除选中的 {_sourceSelection.Count} 项",
                "\uE74D", // Delete
                SourceDeleteAccentColor,
                DeleteSelectedSourceEntriesAsync));
            cards.Add(CreateSourceSelectionActionCard(
                "移动",
                $"移动选中的 {_sourceSelection.Count} 项",
                "\uE8B7", // 文件夹
                SourceMoveAccentColor,
                MoveSelectedSourceEntriesAsync));
        }

        // ---- 「新建文件夹」----
        // 用户 2026-12-01：「这个新建文件夹要放在第一位。和电脑默认的也一样，
        // 文件夹都在前面」—— 资源管理器的做法是新建入口和文件夹归一类，摆在文件之前。
        // ⚠️ 移动模式下**也保留**它：用户明确说要（「此时会无法打开具体的素材，
        // 但是还可以新建文件夹」）—— 搬的时候想先建个目标目录是很常见的。
        // 多选时让位（用户：「此时隐藏新建文件夹」）。
        // 到深度上限就不出现（不是禁用，是根本不给建）。
        if (!selectionActive &&
            SourceFileCurrentDepth < SourceFileMaxDepth &&
            !IsInsideArchive(currentPath))
        {
            cards.Add(CreateSourceNewFolderCard());
        }

        // ---- 文件夹 ----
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

        // ---- 文件（永远在文件夹后面）----
        foreach (var file in Directory.EnumerateFiles(currentPath)
                     .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            cards.Add(CreateSourceFileCard(file));
        }

        // 空目录不再摆一张"这个目录还是空的"卡片（用户 2026-12-01：
        // 「这种空卡片去掉」）—— 空就是空着，一张占地方的说明卡反而像出错了。

        AssetBrowserHost.SetCards(cards, preserveScroll: false);

        // 卡片重建完了，把"仍被选中"的那些重新标成「• 已选中」。
        ApplySourceSelectionVisual();

        AppendLog(
            LogKind.Info,
            $"[性能] 铺源文件目录：{cards.Count} 张卡，{fillWatch.ElapsedMilliseconds} ms（{BuildSourceBreadcrumb()}）");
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
            foreach (var (name, _, children) in SourceFileTaxonomy)
            {
                var categoryPath = Path.Combine(root, name);
                Directory.CreateDirectory(categoryPath);
                foreach (var (childName, _) in children)
                {
                    Directory.CreateDirectory(Path.Combine(categoryPath, childName));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppendLog(LogKind.Warning, "创建源文件目录结构失败。", error);
        }
    }

    /// <summary>
    /// 这个目录是不是**锁死**的固定层（第一层或第二层）。
    ///
    /// 【为什么锁】用户 2026-12-01：「1层2层我们定好的不准改名和换位置，锁死」。
    /// 这两层是分类骨架：所有项目、所有路径推导（`获取某分类的目录`）都按名字认它，
    /// 一旦被改名，工具就找不到东西了（表现是"素材突然全空了"）。
    ///
    /// 【锁的范围】改名 / 移动 / 删除 都不给；**往里放东西照常**
    /// （新建子文件夹、导入、拖入）—— 锁的是骨架，不是内容。
    ///
    /// 【怎么判】按相对路径的段数：
    ///   · 空串 = 根，不算锁（根不是"固定的某一层"，但它本来也不能改名）；
    ///   · 1 段 = 第一层（大类）→ 锁；
    ///   · 2 段 = 第二层（固定二层）→ 锁；
    ///   · 3 段起 = 用户自建的自由层 → 不锁。
    /// 立绘的第二层是用户按角色建的（`立绘/绮`），所以那里 2 段不该锁 ——
    /// 用 <see cref="IsFixedSecondLevel"/> 区分：只有表里列出的才算固定。
    /// </summary>
    private bool IsLockedSourceFolder(string directoryPath)
    {
        if (_currentProject is null)
        {
            return false;
        }

        string relative;
        try
        {
            relative = Path.GetRelativePath(SourceFileRoot, directoryPath)
                .Replace(Path.DirectorySeparatorChar, '/');
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return false;
        }

        if (string.IsNullOrEmpty(relative) || relative == ".")
        {
            return false;
        }

        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        // 第一层：只要名字对得上固定大类就锁。
        if (segments.Length == 1)
        {
            return SourceFileTaxonomy.Any(entry =>
                string.Equals(entry.Name, segments[0], StringComparison.OrdinalIgnoreCase));
        }

        if (segments.Length != 2)
        {
            return false;
        }

        // 第二层：只有表里明确列出的固定二层才锁。
        // 立绘没有固定二层，所以 `立绘/绮` 是用户的，不锁。
        return IsFixedSecondLevel(segments[0], segments[1]);
    }

    /// <summary>
    /// 这个目录是不是**第一层大类**（「图像」「设定」这些）。
    ///
    /// 【和 <see cref="IsLockedSourceFolder"/> 的区别 —— 两者口径不同，别混用】
    /// · 锁死（不能改名/删除）：大类 **和** 固定二层 —— 它们是分类表里定死的骨架，
    ///   改了工具就按名字找不到目录；
    /// · 能不能**放文件**：只有根和大类不行。**固定二层能放** ——
    ///   它本来就是"装东西的格子"，不让放就没意义了
    ///   （用户真实项目里那 2 个 docx 就直接放在 `设定/角色` 下）。
    /// 2026-12-01 用户报「第3层被错误的识别为不能放了」就是我把这两件事混成了一件。
    /// </summary>
    private bool IsSourceTopCategory(string directoryPath)
    {
        if (_currentProject is null)
        {
            return false;
        }

        string relative;
        try
        {
            relative = Path.GetRelativePath(SourceFileRoot, directoryPath)
                .Replace(Path.DirectorySeparatorChar, '/');
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return false;
        }

        if (string.IsNullOrEmpty(relative) || relative == ".")
        {
            return false;
        }

        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 1)
        {
            return false;
        }

        return SourceFileTaxonomy.Any(entry =>
            string.Equals(entry.Name, segments[0], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>这个目录是不是源文件区的根（`源文件/` 本身）。</summary>
    private bool IsSourceRootFolder(string directoryPath)
    {
        if (_currentProject is null)
        {
            return false;
        }

        return string.Equals(
            Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(SourceFileRoot).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 「大类/二层」这一对是不是分类表里定死的组合。
    /// 用来把"固定二层"和"用户在固定大类下自建的目录"分开。
    /// </summary>
    private static bool IsFixedSecondLevel(string categoryName, string childName)
    {
        foreach (var (name, _, children) in SourceFileTaxonomy)
        {
            if (!string.Equals(name, categoryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return children.Any(child =>
                string.Equals(child.Name, childName, StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    /// <summary>锁定层的统一提示（改名 / 移动 / 删除都用这一句，口径一致）。</summary>
    private void ShowLockedFolderTip(string action)
    {
        ShowFloatingTip(
            InfoBarSeverity.Informational,
            "这是固定分类，不能" + action,
            "第一、二层是定死的骨架，改了工具就找不到东西。要整理就在它里面建自己的文件夹。");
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
        // 建完会重铺（把这张卡自己删掉），先让出这一拍再干活。
        card.Click += async (_, _) =>
        {
            await Task.Yield();
            await CreateSourceFolderAsync();
        };
        ToolTipService.SetToolTip(card, "在当前目录新建一个文件夹");
        return card;
    }

    /// <summary>进入某个子目录。</summary>
    private void EnterSourceFolder(string folderName)    {
        var next = string.IsNullOrEmpty(_sourceRelativePath)
            ? folderName
            : $"{_sourceRelativePath}/{folderName}";

        // 换目录 = 换一批卡片，选中没有意义了（不重铺，下面马上 Fill）。
        ClearSourceSelection(refresh: false);
        _sourceRelativePath = next;
        FillSourceFileFolder();
        // 前进一层：整片内容从右侧滑入。放在填充**之后** ——
        // 填充前播的话动画跑的是上一层的旧卡片（素材区同一条规矩）。
        PlayLayerSlide(AssetBrowserHost, forward: true);
    }

    /// <summary>返回上一级；已在根目录时回项目概览。</summary>
    /// <summary>
    /// 「返回」= 回到**本分区第一层**（<c>源文件/</c> 根），不离开分区。
    ///
    /// 【用户 2026-12-01 明确】原来这里是"在根目录就回项目概览"，
    /// 结果在任意层按返回，页面已经变成分区1（项目概览），左栏却还亮着「源文件」——
    /// 看着像还在源文件里，其实已经走了。
    ///
    /// 现在的语义：
    ///   · ←  ：回本区第一层（已经在第一层就什么都不做）
    ///   · ↑  ：回上一级（逐级）
    ///   · 要离开分区，走左栏导航。
    ///
    /// 「返回上一层」的逐级逻辑只留给 ↑，两个按钮别再干同一件事。
    /// </summary>
    private void LeaveSourceFolderOrPage()
    {
        // ⚠️ 这里**不能**取消移动（2026-12-01 用户报「点了返回根层级后，移动就被取消了」）。
        // 移动模式本来就要在目录树里走 —— ← 回第一层、↑ 上一级都是导航，
        // 手里拿着东西照样能换地方看。取消移动只走 Esc（和常驻提示里写的口径一致）。
        if (string.IsNullOrEmpty(_sourceRelativePath))
        {
            // 已经在第一层：不跳出分区。
            return;
        }

        AppendLog(LogKind.Info, $"[导航] ← 回第一层（移动模式={_sourceMoveSession is not null}，选中={_sourceSelection.Count}）");


        _sourceRelativePath = string.Empty;
        // 换目录：选中作废（不重铺，下面马上 Fill）。
        ClearSourceSelection(refresh: false);
        FillSourceFileFolder();
        // 后退：从左侧滑回来。和「↑ 上一级」同一个方向感
        //（前进从右、后退从左，全项目统一，见 MainWindow.AssetLibrary.Browser 的 PlayLayerSlide）。
        PlayLayerSlide(AssetBrowserHost, forward: false);
    }

    /// <summary>文件夹卡：图标 + 名字 + 内含项数（只数当前层，避免大目录卡顿）。</summary>
    private Button CreateSourceFolderCard(string name, string directoryPath)
    {
        // 副标题：`4项 - 56 MB`（用户 2026-12-01）。
        // 「文件夹不算项」—— 只数文件；文件夹是"往里走的一层"，不是内容。
        var summary = BuildSourceFolderSummary(directoryPath);

        var content = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        // 一层：标题文字本身按二层比例染色（用户 2026-12-01）。
        // 二层、以及用户自建的目录：单色或默认色。
        var title = CardShell.CreateTitle(name, GetSourceFolderNameColor(directoryPath), 14);
        if (CreateSourceTitleBrush(directoryPath) is { } titleBrush)
        {
            title.Foreground = titleBrush;
        }

        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 48, 0),
            Children =
            {
                title,
                CardShell.CreateSubtitle(summary)
            }
        };
        content.Children.Add(text);

        var folderIcon = new FontIcon
        {
            Glyph = "\uE8B7", // 文件夹
            FontSize = 14,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        };
        content.Children.Add(folderIcon);

        // 选中角标：文件夹没有"格式"，所以平时藏着，选中时才顶掉图标显示「• 已选中」。
        var folderBadge = new TextBlock
        {
            Text = string.Empty,
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed
        };
        content.Children.Add(folderBadge);
        _sourceCardBadges[directoryPath] = new SourceCardBadge(
            folderBadge,
            string.Empty,
            SourceMoveAccentColor,
            folderIcon);

        var card = CardShell.CreateFlatCard(directoryPath, content);
        // 和文件卡同一个道理：内容要撑满，右上角那块才是卡片右上角。
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        // 移动模式下目录卡**照样能进**（用户 2026-12-01：「不让我返回上一级
        // 不就只能原地打转了吗」）—— 移动本来就要在目录树里走，
        // 锁住导航等于把人困在原地。禁用的只有文件卡（"无法打开具体的素材"）。
        // 多选已开启时，Ctrl/Shift 点卡片是加选，不是进去（见 TryHandleSourceSelectionClick）。
        card.Click += (_, _) =>
        {
            if (TryHandleSourceSelectionClick(directoryPath))
            {
                return;
            }

            EnterSourceFolder(name);
        };

        // 自动归档里的目录同样只读：能进、能定位，不能改名/移动/删除/新建。
        // 三种权限，从紧到松：
        //   · 自动归档里 → 只读（连新建都不给，设计 §9.7）
        //   · 固定的第一/二层 → 锁死骨架（不能改名/移动/删除，但能往里放东西）
        //   · 用户自建的层 → 全都能
        if (IsInsideArchive(directoryPath))
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => EnterSourceFolder(name)),
                GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(directoryPath)));
        }
        else if (IsLockedSourceFolder(directoryPath))
        {
            // 用户 2026-12-01：「1层2层我们定好的不准改名和换位置，锁死」。
            // 菜单里干脆不出现那三项 —— 比出现了再弹"不能改"更直接。
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => EnterSourceFolder(name)),
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await CreateSourceFolderAsync(name)),
                GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(directoryPath)));
        }
        else
        {
            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开", (_, _) => EnterSourceFolder(name)),
                GridViewItemFactory.CreateMenuItem("新建子文件夹", async (_, _) => await CreateSourceFolderAsync(name)),
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameSourceFolderAsync(name, directoryPath)),
                GridViewItemFactory.CreateMenuItem("移动到…", async (_, _) => await MoveSourceEntryAsync(directoryPath, isDirectory: true)),
                GridViewItemFactory.CreateMenuItem("在资源管理器里显示", (_, _) => RevealInExplorer(directoryPath)),
                GridViewItemFactory.CreateMenuItem("删除文件夹", async (_, _) => await DeleteSourceFolderAsync(name, directoryPath)));
        }

        // 悬停只给名字：用户 2026-12-01「只显示文件名吧，格式都不用显示，只是为了看清名字」。
        // 完整路径太长，一悬停就糊住半屏（选中的那整串路径谁也读不完）。
        ToolTipService.SetToolTip(card, name);
        return card;
    }

    /// <summary>
    /// 文件夹卡的副标题：`4项 - 56 MB`（用户 2026-12-01 定的格式）。
    ///
    /// 【项数只看这一层】`Directory.EnumerateFiles` 默认 TopDirectoryOnly ——
    /// 数进去会把父层的数字撑大，而用户关心的是"这一格里有几样东西"。
    ///
    /// 【大小要**递归**】用户 2026-12-01：「空只有在没有文件且底下的大小真的为 0
    /// 的时候才显示，现在全部显示空，点进去才能看到大小」——
    /// 一个分类下面全是子文件夹时，当前层文件数是 0，但它**明明有东西**。
    /// 只看当前层会把它显示成"空"，误导得很严重。
    ///
    /// 【显示规则】
    /// · 当前层没文件、递归也没大小 → `空`（真的空）
    /// · 当前层没文件、但子目录里有东西 → 只显示大小（`56 MB`），不带项数 ——
    ///   "0项 - 56 MB"读起来很怪
    /// · 当前层有文件 → `4项 - 56 MB`，项数封顶 `99+项`
    /// </summary>
    private static string BuildSourceFolderSummary(string directoryPath)
    {
        try
        {
            // ---- 项数：只看这一层，多取一个用来判断是否超上限 ----
            var topFiles = Directory.EnumerateFiles(directoryPath)
                .Take(MaxSourceFolderSummaryFiles + 1)
                .ToList();
            var exceeded = topFiles.Count > MaxSourceFolderSummaryFiles;
            if (exceeded)
            {
                topFiles.RemoveAt(topFiles.Count - 1);
            }

            // ---- 大小：递归（含子目录）----
            var totalBytes = MeasureSourceFolderBytes(directoryPath);

            if (topFiles.Count == 0)
            {
                // 这一层没文件：真的空才叫"空"，否则报大小。
                return totalBytes == 0 ? "空" : FileSystemUtility.FormatFileSize(totalBytes);
            }

            var countText = exceeded
                ? $"{MaxSourceFolderSummaryFiles}+项"
                : $"{topFiles.Count}项";

            return $"{countText} - {FileSystemUtility.FormatFileSize(totalBytes)}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 目录读不了：给个占位，不打断整张网格。
            return "—";
        }
    }

    /// <summary>
    /// 递归量一个目录的总字节数。
    ///
    /// 【为什么要递归】见 <see cref="BuildSourceFolderSummary"/>：分类下面是子文件夹时，
    /// 只看当前层永远是 0。
    ///
    /// 【为什么要封顶】每个文件要读一次 <c>FileInfo.Length</c>（一次文件系统调用）。
    /// 用户以后会有上万文件的虚幻备份，那种目录递归到底会明显卡。
    /// 到上限就停 —— 显示的大小是"至少这么多"，比卡住强。
    /// </summary>
    private static long MeasureSourceFolderBytes(string directoryPath)
    {
        long total = 0;
        var visited = 0;

        try
        {
            // ⚠️ 必须用 DirectoryInfo.EnumerateFiles，不能用
            // Directory.EnumerateFiles + new FileInfo(file).Length。
            //
            // 前者返回的 FileInfo **已经把 Length 预填好了**（Microsoft 文档明确写
            // "This method pre-populates the values of the following FileInfo properties:
            // … Length"）—— 底层 FindFirstFile 拿到的 WIN32_FIND_DATA 里本来就有大小。
            // 后者拿到的是字符串，new FileInfo(path) 会**再查一次盘**。
            // 等于每个文件查两遍。实测 1353 个文件（12 GB）：77 ms → 10 ms，快 7.7 倍。
            var directory = new DirectoryInfo(directoryPath);
            foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                if (visited++ >= MaxSourceFolderSummaryScanFiles)
                {
                    break;
                }

                try
                {
                    total += file.Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 文件刚好被删/占用：跳过，不影响其余统计。
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 枚举到一半没权限：已量的照用。
        }

        return total;
    }

    /// <summary>文件夹卡副标题最多统计多少个文件（超过标 `99+项`）。</summary>
    private const int MaxSourceFolderSummaryFiles = 99;

    /// <summary>
    /// 递归量大小时最多扫多少个文件。
    ///
    /// 换成 DirectoryInfo.EnumerateFiles 之后实测约 10ms / 1353 个文件，
    /// 两万文件也就 150ms 左右 —— 所以这个上限只是防"目录结构异常庞大"的保险丝，
    /// 正常情况下根本碰不到。
    /// </summary>
    private const int MaxSourceFolderSummaryScanFiles = 20000;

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

        // 登记角标：选中时它会被换成「• 已选中」（用户 2026-12-01 指定的唯一视觉变化）。
        _sourceCardBadges[path] = new SourceCardBadge(
            badge,
            badge.Text,
            GetSourceFormatColor(extension));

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

        // 移动模式下文件卡也不许打开（用户 2026-12-01：「此时会无法打开具体的素材」）。
        // 多选已开启时，Ctrl/Shift 点卡片是加选，不是打开。
        if (_sourceMoveSession is null)
        {
            card.Click += async (_, _) =>
            {
                if (TryHandleSourceSelectionClick(path))
                {
                    return;
                }

                await OpenSourceFileAsync(path);
            };
        }
        else
        {
            card.IsEnabled = false;
            ToolTipService.SetToolTip(card, "移动中不能打开文件。按 Esc 取消移动。");
        }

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

        // 悬停只给文件名（含扩展名）：用户 2026-12-01「只显示文件名吧，
        // 格式都不用显示，只是为了看清名字」—— 卡片上已经把扩展名做成角标了，
        // 悬停看的是**完整名字**（长名字在卡上会被省略号截掉），所以这里保留 .psd 这类后缀，
        // 但绝不带路径。
        ToolTipService.SetToolTip(card, Path.GetFileName(path));
        return card;
    }

    /// <summary>
    /// 常驻文件夹的标题颜色：进游戏 = 蓝，不进游戏 = 绿，用户自建 = null（默认色）。
    ///
    /// 【为什么按相对路径判，不按目录名】目录名会重名 ——
    /// `图像与影像/周边` 和用户自己建的 `暂存/周边` 是两回事，只比名字会误染。
    /// 相对路径（`图像与影像/周边`）才唯一。
    ///
    /// 【只染文字，不染底色】用户 2026-12-01：「只给文字染色就行了」，
    /// 和源文件卡的格式角标同一条规矩（铺色块反而难看）。
    /// </summary>
    private Windows.UI.Color? GetSourceFolderNameColor(string directoryPath)
    {
        if (_currentProject is null)
        {
            return null;
        }

        string relative;
        try
        {
            relative = Path.GetRelativePath(SourceFileRoot, directoryPath)
                .Replace(Path.DirectorySeparatorChar, '/');
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return null;
        }

        // 第一层（大类本身）也上色（用户 2026-12-01：「一层也可以染色吧」）。
        // 颜色取大类自己的 FeedsGame —— 显式标的，不从二层推导
        //（影像那种 3 蓝 1 绿的大类，推导出来会摇摆）。
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 1)
        {
            foreach (var (categoryName, feedsGame, _) in SourceFileTaxonomy)
            {
                if (string.Equals(categoryName, segments[0], StringComparison.OrdinalIgnoreCase))
                {
                    return feedsGame ? SourceFeedsGameColor : SourceNoGameColor;
                }
            }

            return null;
        }

        // 第二层：「大类/固定二层」正好两段才可能有颜色。
        if (segments.Length != 2)
        {
            return null;
        }

        foreach (var (categoryName, _, children) in SourceFileTaxonomy)
        {
            if (!string.Equals(categoryName, segments[0], StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var (childName, feedsGame) in children)
            {
                if (!string.Equals(childName, segments[1], StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return feedsGame ? SourceFeedsGameColor : SourceNoGameColor;
            }

            // 大类名对上了但不在固定表里 = 用户在这个大类下自己建的 → 不上色。
            return null;
        }

        return null;
    }

    /// <summary>
    /// 一层的标题色刷：把**名字文字本身**按二层比例分段染色（用户 2026-12-01）。
    ///
    /// 「按照里面二级的颜色来让一层进度条染色，不需要计算，因为已经知道具体比例了」
    /// —— 比例是分类表里现成的，数一下几个 true、几个 false 就有，不扫盘、不估。
    ///
    /// 【为什么是"字"不是"条"】第一版我另开了一条 3px 的色条铺在卡片顶部，
    /// 用户看到截图直接否掉：「我想的是字染色的比例，而不是新开一个条」。
    /// 字染色不额外占地方，也不会被误读成"进度"。用 <see cref="LinearGradientBrush"/>
    /// 做**硬切换**（同一位置两个 Stop）就是精确的百分比分段，不用算像素。
    ///
    /// 【全同色时返回 null】让调用方走单色路径（<see cref="GetSourceFolderNameColor"/>）——
    /// 全蓝或全绿的渐变没有意义，还多一层画刷。
    /// 用户自建的目录、没有固定二层的大类（立绘）也返回 null。
    /// </summary>
    private Brush? CreateSourceTitleBrush(string directoryPath)
    {
        if (_currentProject is null)
        {
            return null;
        }

        string relative;
        try
        {
            relative = Path.GetRelativePath(SourceFileRoot, directoryPath)
                .Replace(Path.DirectorySeparatorChar, '/');
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return null;
        }

        // 只有**第一层**才分段（第二层自己就是单色）。
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 1)
        {
            return null;
        }

        var entry = SourceFileTaxonomy.FirstOrDefault(item =>
            string.Equals(item.Name, segments[0], StringComparison.OrdinalIgnoreCase));
        if (entry.Name is null || entry.Children.Length == 0)
        {
            return null;
        }

        var gameCount = entry.Children.Count(child => child.FeedsGame);
        var noGameCount = entry.Children.Length - gameCount;
        if (gameCount == 0 || noGameCount == 0)
        {
            // 全同色：交给单色路径，不做无意义的渐变。
            return null;
        }

        var gameRatio = (double)gameCount / entry.Children.Length;
        var brush = new LinearGradientBrush
        {
            // 从左到右（字是横排的，横向分段才符合"前几成、后几成"的直觉）。
            StartPoint = new Windows.Foundation.Point(0, 0.5),
            EndPoint = new Windows.Foundation.Point(1, 0.5)
        };

        // 硬切换：两个 Stop 落在同一个 offset 上，中间不会出现过渡色。
        // 蓝在前、绿在后，和其他地方的颜色语序一致。
        brush.GradientStops.Add(new GradientStop
        {
            Color = SourceFeedsGameColor,
            Offset = 0
        });
        brush.GradientStops.Add(new GradientStop
        {
            Color = SourceFeedsGameColor,
            Offset = gameRatio
        });
        brush.GradientStops.Add(new GradientStop
        {
            Color = SourceNoGameColor,
            Offset = gameRatio
        });
        brush.GradientStops.Add(new GradientStop
        {
            Color = SourceNoGameColor,
            Offset = 1
        });

        return brush;
    }

    /// <summary>常驻格子：内容会进游戏（蓝）。</summary>
    private static Windows.UI.Color SourceFeedsGameColor =>
        ColorUtility.ParseColor("#5B8DEF", Microsoft.UI.Colors.CornflowerBlue);

    /// <summary>常驻格子：内容不进游戏（绿）。</summary>
    private static Windows.UI.Color SourceNoGameColor =>
        ColorUtility.ParseColor("#5BC08A", Microsoft.UI.Colors.MediumSeaGreen);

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
    private Task OpenSourceFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "文件不在了", Path.GetFileName(path));
            RefreshCurrentSourceFileFolder();
            return Task.CompletedTask;
        }

        if (SourceImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            // 复用素材页那套大图查看器（用户 2026-12-01：「直接复用背景图那一套查看吧，
            // 只是操作层只有改名和删除」）—— 缩放/拖动、信息面板（尺寸/格式/大小/时间）
            // 都是现成的，源文件区只是把素材专属的按钮收起来，见 ShowBackgroundImageViewerPage。
            ShowBackgroundImageViewerPage(path);
            return Task.CompletedTask;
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

        return Task.CompletedTask;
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
            $"确定删除 {Path.GetFileName(path)} 吗？会移到回收站，需要的话还能捞回来。");
        if (!confirmed)
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteFile(path);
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
    /// <summary>
    /// 正在「移动」的东西：非 null = 当前处在移动模式。
    ///
    /// 【为什么要一个模式而不是弹窗】用户 2026-12-01：弹窗选目标「做的有点不好，
    /// 我觉得可以复用现有结构，额外做一个《移动到此处》的卡」——
    /// 原来的弹窗是**冷冰冰的相对路径列表**（`周边/同人授权`），
    /// 看不出目标到底在哪、里面有什么；而且层一深就要滚半天。
    /// 改成移动模式之后，用户**照样在目录里走**，看到哪张文件夹卡合适就按它上面的按钮，
    /// 路径、面包屑、卡片内容全是他熟悉的那一套。
    /// </summary>
    private SourceMoveSession? _sourceMoveSession;

    /// <summary>
    /// 一次移动操作的上下文。
    ///
    /// 【为什么是一组路径】2026-12-01 加了多选之后，移动可以是"搬 5 个文件"。
    /// 单条移动就是长度为 1 的列表 —— 不为两种情况各写一套。
    /// </summary>
    /// <param name="EntryPaths">要搬的东西（文件或目录的绝对路径）。</param>
    /// <param name="DisplayName">提示里显示的名字（单个是文件名，多个是"3 项"）。</param>
    /// <param name="HasDirectory">里面有没有目录（有才需要做"不能移进自己子目录"的判断）。</param>
    private sealed record SourceMoveSession(
        IReadOnlyList<string> EntryPaths,
        string DisplayName,
        bool HasDirectory);

    /// <summary>
    /// 进入移动模式：记下要搬的东西，重铺当前目录（每张文件夹卡会多出「移动到此处」）。
    ///
    /// 【和锁定/只读的关系】移动模式里**仍然不能**把东西放进只读区
    ///（自动归档）—— 目标卡上没有那个按钮，见 <see cref="CanDropIntoFolder"/>。
    /// </summary>
    private void BeginSourceMove(SourceMoveSession session)
    {
        _sourceMoveSession = session;
        AppendLog(LogKind.User, $"[移动] 进入移动模式：{session.DisplayName}（{session.EntryPaths.Count} 项）");

        FillSourceFileFolder();
        PlayLayerSlide(AssetBrowserHost, forward: true);

        // 常驻提示：一直告诉用户"现在在等什么"（用户 2026-12-01 点名的用法）。
        // 不自动消失 —— 拖着东西的人不该靠记忆判断现在是不是移动模式。
        _sourceMoveTipHandle = TipToast.ShowPersistent(
            TipToastSeverity.Info,
            $"正在移动：{session.DisplayName}",
            "点目标文件夹上的「移动到此处」；← ↑ 照常导航，Esc 取消。");
        // ⚠️ ShowPersistent 失败时返回的是 TipToastHandle.None（不是 null），
        // 所以要看 IsValid，不能判 null。
        AppendLog(
            LogKind.Info,
            $"[移动] 常驻提示：{(_sourceMoveTipHandle is { IsValid: true } ? "已显示" : "创建失败（TipToast 没 Attach？）")}");

        // ⚠️ 必须把键盘焦点拿到页面本身，否则 Esc 收不到（2026-12-01 用户报
        // 「取消移动失效」就是这个）：Grid 默认不是 tab 停靠点，
        // 焦点还留在右键菜单/刚点过的卡片上，KeyDown 冒泡不到这里。
        // 配合 XAML 里的 IsTabStop="True"。
        AssetLibraryDetailPage.Focus(FocusState.Programmatic);
    }

    /// <summary>退出移动模式（完成或取消都走这里）。</summary>
    private void EndSourceMove(bool refresh = true, string? reason = null)
    {
        if (_sourceMoveSession is null && _sourceMoveTipHandle is null)
        {
            return;
        }

        AppendLog(
            LogKind.User,
            $"[移动] 退出移动模式：{_sourceMoveSession?.DisplayName ?? "（无）"}"
            + $"（原因：{reason ?? "未标注"}）");

        _sourceMoveSession = null;
        TipToast.DismissHandle(_sourceMoveTipHandle);
        _sourceMoveTipHandle = null;

        if (refresh)
        {
            FillSourceFileFolder();
        }
    }

    /// <summary>常驻的"正在移动"提示句柄（关闭用）。</summary>
    private TipToast.TipToastHandle? _sourceMoveTipHandle;

    /// <summary>
    /// 这张文件夹卡能不能作为移动目标。
    ///
    /// 排除三种，和 <see cref="CollectSourceFolderChoices"/> 的老口径一致：
    /// · 自动归档（只读区，不许往里放东西）；
    /// · 被移动的文件夹自己；
    /// · 它的子目录（移到自己里面等于丢文件）。
    /// </summary>
    /// <summary>
    /// 这个目录能不能作为移动的落点。
    ///
    /// 排除：
    /// · **根和大类**（「源文件/」本身、「源文件/设定」）—— 往里直接扔散件等于没分类；
    /// · 自动归档（只读区）；
    /// · 被移动的文件夹自己 + 它的子目录（移到自己里面等于丢文件）。
    ///
    /// ⚠️ **固定二层可以放**（`设定/角色`、`音频/BGM`…）—— 它本来就是装东西的格子。
    /// 别在这里调 <see cref="IsLockedSourceFolder"/>：那个是"不能改名/删除"的口径，
    /// 比这里严一层。2026-12-01 把两者混用，导致第 3 层被判成"不能放"。
    /// </summary>
    private bool CanDropIntoFolder(string directoryPath)
    {
        if (_sourceMoveSession is not { } session)
        {
            return false;
        }

        if (IsInsideArchive(directoryPath))
        {
            return false;
        }

        if (IsSourceRootFolder(directoryPath) || IsSourceTopCategory(directoryPath))
        {
            return false;
        }

        // 搬的是目录：任何一个要搬的目录都不能移进它自己的子树。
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

    /// <summary>执行搬到某个目录（移动模式里按「移动到此处」）。支持一次搬多个。</summary>
    private void MoveSourceEntryInto(string targetDirectory)
    {
        if (_sourceMoveSession is not { } session)
        {
            return;
        }

        if (!CanDropIntoFolder(targetDirectory))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "不能移到这里",
                session.HasDirectory ? "不能移进它自己或它的子目录。" : "这个位置不允许放东西。");
            return;
        }

        var relativeTarget = Path.GetRelativePath(SourceFileRoot, targetDirectory)
            .Replace(Path.DirectorySeparatorChar, '/');
        var location = relativeTarget == "." ? "源文件" : $"源文件/{relativeTarget}";

        var moved = 0;
        var failures = new List<string>();

        try
        {
            Directory.CreateDirectory(targetDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "移动失败", "详情已写入 Log。", error, "移动源文件失败");
            EndSourceMove(reason: "目标目录建不出来");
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

        EndSourceMove(reason: moved > 0 ? $"搬完 {moved} 项" : "一项都没搬成");

        if (moved > 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已移动",
                moved == 1
                    ? $"{session.DisplayName} → {location}"
                    : $"{moved} 项 → {location}",
                logMessage: $"移动源文件：{moved} 项 → {location}。");
        }

        if (failures.Count > 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                failures.Count == session.EntryPaths.Count ? "一项都没搬成" : $"{failures.Count} 项没搬成",
                string.Join("；", failures.Take(3)));
            AppendLog(LogKind.Warning, $"移动源文件：{failures.Count} 项失败 —— {string.Join("；", failures)}");
        }
    }

    /// <summary>
    /// 「移动到此处」按钮：移动模式里盖在文件夹卡右下角的一颗小按钮。
    ///
    /// 【为什么是按钮而不是让整张卡变成投放目标】卡片本身的点击已经占着"进去"这个动作，
    /// 再叠一层"点哪里算投放"会互相打架（用户点卡片想进去，结果把东西搬了）。
    /// 独立按钮最不容易误触。
    ///
    /// 【为什么不需要拦冒泡】<c>Button.Click</c> **不是路由事件**
    /// （`RoutedEventArgs` 连 Handled 都没有），而且 Button 内部已经处理掉了
    /// PointerPressed —— 官方文档明写 "The Button class includes logic that
    /// deliberately handles the general input event PointerPressed"。
    /// 所以点内层按钮不会连带触发外层卡片的 Click。别再往这里加 e.Handled。
    /// </summary>
    /// <summary>
    /// 「移动到此处」卡：移动模式里摆在**第一位**的那张扁卡。
    ///
    /// 【用户 2026-12-01 的原话】「我说的是利用默认的扁卡，此时会无法打开具体的素材，
    /// 但是还可以新建文件夹，《移动到此处》会在第一个位置」。
    /// 也就是说：移动模式 = **换了一套卡片列表**
    ///   · 「移动到此处」卡占据原来「新建文件夹」卡的位置（第一位）；
    ///   · 此时**不能**再进子目录 / 打开素材（避免边搬边乱走）；
    ///   · 但「新建文件夹」仍然保留 —— 搬的时候想先建个目标目录是常见需求。
    ///
    /// 【为什么要拦住"进目录"】如果移动模式下还能随便点进点出，用户很容易忘了自己
    /// 手里还拿着一个东西，一路点下去才发现把文件搬错了地方。
    ///
    /// 【它代表哪个目录】当前所在的这一层 —— "就放这儿"是最常见的意图，
    /// 摆在第一个位置一下就能点到。
    /// </summary>
    private Button CreateMoveHereCard()
    {
        var moveTarget = _sourceMoveSession?.DisplayName ?? "这个文件";
        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                CardShell.CreateTitle("移动到此处", SourceMoveAccentColor, 14),
                CardShell.CreateSubtitle("就放在当前这一层")
            }
        };
        content.Children.Add(text);

        content.Children.Add(new FontIcon
        {
            // ⚠️ 转义必须是**一个**反斜杠。之前写成 "\\uE8C8"（两个），
            // C# 里那是字面的 6 个字符 `\uE8C8`，渲染出来正好是 6 个方框
            //（用户 2026-12-01 截图报的「乱码」就是这个，不是码位不存在）。
            // 码位用 \uE8B7（文件夹）—— 这个在源文件卡片右上角已经验证显示正常。
            Glyph = "\uE8B7", // 文件夹（"放进这个文件夹"）
            FontSize = 14,
            Opacity = 0.75,
            Foreground = new SolidColorBrush(SourceMoveAccentColor),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var card = CardShell.CreateFlatCard("__move_here__", content);
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        // 和动作卡同一个道理：搬完会重铺，把这张卡自己删掉。
        // 先让出这一拍，别在自己的 Click 栈上销毁自己。
        card.Click += async (_, _) =>
        {
            await Task.Yield();
            MoveSourceEntryInto(SourceFileCurrentPath);
        };

        ToolTipService.SetToolTip(card, $"把「{moveTarget}」移进当前这个目录");
        return card;
    }

    /// <summary>
    /// 「这一层不能放」说明卡：站在固定第一/二层时顶替「移动到此处」。
    ///
    /// 不做成可点的卡 —— 它只是解释为什么没有「移动到此处」，
    /// 免得用户以为移动功能坏了。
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
        ToolTipService.SetToolTip(card, "「源文件」根目录和第一层大类（图像/设定…）不能直接放东西；进到分类里面就可以。");
        return card;
    }

    /// <summary>
    /// 多选动作卡（删除 / 移动）：和「新建文件夹」卡同一个形状的扁卡。
    ///
    /// 【为什么复用扁卡而不是做工具条】用户 2026-12-01：「可选动作就作为扁框
    /// 出现在前面，此时隐藏新建文件夹，把动作都放在前面」——
    /// 就是把动作当成卡片塞进网格最前面，不新造一条工具条。
    /// </summary>
    private Button CreateSourceSelectionActionCard(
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
            AppendLog(LogKind.User, $"[多选] 点了动作卡「{title}」（当前选中 {_sourceSelection.Count} 项）");
            PlayPositiveSound();

            // ⚠️ 必须先让出这一拍，再执行动作。
            //
            // 动作会重铺卡片（删除后重铺、移动时进移动模式也要重铺），
            // 而重铺会把**这张正在被点击的卡**从可视化树里删掉。
            // 在自己的 Click 处理器栈上把自己删掉，后面的代码（比如
            // BeginSourceMove 里那个常驻提示）就跑不到了 ——
            // 2026-12-01 用户报「批量移动常驻 tips 没有」就是这个。
            //
            // 单个移动走的是右键菜单（独立 Popup），菜单项不会因为重铺消失，
            // 所以那边一直是好的 —— 这也是"单个有、批量没有"的原因。
            await Task.Yield();

            await action();
        };

        ToolTipService.SetToolTip(card, subtitle);
        return card;
    }

    /// <summary>删除动作的强调色（红，和「进游戏」的蓝、「移动」的青色区分开）。</summary>
    private static Windows.UI.Color SourceDeleteAccentColor =>
        ColorUtility.ParseColor("#D98C8C", Microsoft.UI.Colors.IndianRed);

    // ---------------- 框选（用户 2026-12-01：从空白处拖框开始多选） ----------------

    /// <summary>
    /// 挂框选所需的指针事件。只挂一次。
    ///
    /// ⚠️ 必须 `handledEventsToo: true`：卡片是 Button，Button 内部会主动处理
    /// PointerPressed（这正是它能产生 Click 的原因），不这样收不到。
    /// </summary>
    private void EnsureSourceSelectionHandlers()
    {
        if (_sourceSelectionHandlersAttached || AssetBrowserHost?.CardsHost is not { } cardsHost)
        {
            return;
        }

        cardsHost.AddHandler(
            UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(SourceCardsHost_PointerPressed),
            handledEventsToo: true);
        cardsHost.AddHandler(
            UIElement.PointerMovedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(SourceCardsHost_PointerMoved),
            handledEventsToo: true);
        cardsHost.AddHandler(
            UIElement.PointerReleasedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(SourceCardsHost_PointerReleased),
            handledEventsToo: true);
        cardsHost.AddHandler(
            UIElement.PointerCaptureLostEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(SourceCardsHost_PointerCaptureLost),
            handledEventsToo: true);

        _sourceSelectionHandlersAttached = true;


        AppendLog(LogKind.Info, "[框选] 指针事件已挂载到卡片网格");
    }

    private void SourceCardsHost_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        // 移动模式不框选：那时手里的东西已经定了，再选一层只会混乱。
        if (!_browsingSourceFiles || _sourceMoveSession is not null)
        {
            return;
        }

        // ⚠️ 框选的几个方法在 **AssetBrowser 控件**上（它管覆盖层和坐标换算），
        // 不在 CardsHost（GridView）上 —— 事件挂在 GridView 是为了收到指针，
        // 但"画框、算命中"是 AssetBrowser 的活。
        if (AssetBrowserHost is not { } browser || browser.CardsHost is not { } cardsHost)
        {
            return;
        }

        var point = e.GetCurrentPoint(cardsHost).Position;


        var onCard = browser.IsPointOnCard(point);

        AppendLog(LogKind.Info, $"[框选] 按下 ({point.X:0},{point.Y:0}) 在卡片上={onCard}");

        // 点在卡片上 = 点这张卡，不是拉框。
        if (onCard)
        {
            return;
        }

        _isMarqueeSelecting = true;
        browser.BeginSelectionRect(point);
        cardsHost.CapturePointer(e.Pointer);
    }

    private void SourceCardsHost_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting ||
            AssetBrowserHost is not { } browser ||
            browser.CardsHost is not { } cardsHost)
        {
            return;
        }

        browser.UpdateSelectionRect(e.GetCurrentPoint(cardsHost).Position);
    }

    private void SourceCardsHost_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting ||
            AssetBrowserHost is not { } browser ||
            browser.CardsHost is not { } cardsHost)
        {
            return;
        }

        _isMarqueeSelecting = false;
        cardsHost.ReleasePointerCapture(e.Pointer);

        var hit = browser.EndSelectionRect();


        AppendLog(LogKind.Info, $"[框选] 松开，命中 {hit.Count} 张卡");

        // ⚠️ 点空白**不取消选中**（用户 2026-12-01：「我点击空白处会导致多选取消，
        // 这很容易误触，只有 esc 才能取消」）。
        // 取消选中只走 Esc —— 框选完想换个目标时，点一下空白就把之前的努力清掉太糟。
        if (hit.Count == 0)
        {
            return;
        }

        // 框选一律**替换**（不再有 Ctrl/Shift 追加）：想加选就框完之后单击卡片。
        _sourceSelection.Clear();

        foreach (var item in hit)
        {
            if (item is not FrameworkElement { Tag: string path })
            {
                continue;
            }

            // 固定层的文件夹不参与多选：大类 + 固定二层是骨架，不该被批量删除/移动。
            // （注意这是"能不能被选中操作"，和"能不能往里放东西"是两个口径，
            //   后者只排除根和大类 —— 见 CanDropIntoFolder。）
            if (IsLockedSourceFolder(path) || IsInsideArchive(path))
            {
                continue;
            }

            _sourceSelection.Add(path);
        }

        // 全被过滤掉了（框到一堆固定层）→ 选中清空，动作卡也要跟着收掉。
        // ⚠️ 必须重铺：不重铺的话，之前那批选中留下的动作卡还挂在最前面。
        if (_sourceSelection.Count == 0)
        {
            RefreshAfterSelectionChange();
            return;
        }

        AppendLog(LogKind.User, $"[多选] 已选中 {_sourceSelection.Count} 项");
        // 动作卡要出现在最前面、新建文件夹要让位 —— 重铺（选中会保留）。
        RefreshAfterSelectionChange();

        // 把焦点收到页面上，Esc 才收得到（KeyDown 要从焦点元素冒泡上来）。
        // 框选完焦点可能还停在 GridView 内部，不主动收一下的话 Esc 有时按不动。
        AssetLibraryDetailPage.Focus(FocusState.Programmatic);
    }

    private void SourceCardsHost_PointerCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_isMarqueeSelecting)
        {
            return;
        }

        _isMarqueeSelecting = false;
        AssetBrowserHost?.CancelSelectionRect();
    }



    /// <summary>
    /// 点卡片时先问一句：这一下是"多选操作"还是"原来的打开/进入"？
    ///
    /// 【口径（用户 2026-12-01 改）】
    /// · **没有选中** → 单击还是打开 / 进目录，一个字没改；
    /// · **已经选中 ≥1** → 进入多选模式，**单击就是切换这一张的选中状态**，
    ///   不再需要 Ctrl / Shift（用户：「多选模式时，单击就是选择和取消选择，
    ///   不需要那两个快捷键了」）。
    ///
    /// 多选模式靠框选进入；进去之后单击加选/减选，全部取消就自动退回普通模式。
    /// 返回 true = 这一下被多选吃掉了，调用方不要再执行打开。
    /// </summary>
    private bool TryHandleSourceSelectionClick(string path)
    {
        if (_sourceMoveSession is not null)
        {
            return false;
        }

        // 没有选中 = 普通模式，单击仍然是打开/进入。
        if (_sourceSelection.Count == 0)
        {
            return false;
        }

        // 多选模式：单击 = 切换这一张。
        ToggleSourceSelection(path);
        RefreshAfterSelectionChange();
        return true;
    }

    /// <summary>
    /// 选中集合变化后刷新卡片列表（动作卡进出、新建文件夹让位）。
    ///
    /// 直接重铺就行：<see cref="FillSourceFileFolder"/> 现在**不清空**选中
    ///（只剔掉已经不存在于磁盘的），铺完会自己把选中态刷回角标上。
    /// </summary>
    private void RefreshAfterSelectionChange() => FillSourceFileFolder();

    /// <summary>
    /// 把选中态刷到角标上：选中 → 「• 已选中」（强调色），否则换回原来的文字和颜色。
    ///
    /// 【为什么只动角标】用户 2026-12-01：「选中态只要让右上角的•格式变成•已选中
    /// 就行了，最好不要改变结构」。不加边框、不铺底色、不套容器。
    /// </summary>
    private void ApplySourceSelectionVisual()
    {
        foreach (var (path, badge) in _sourceCardBadges)
        {
            var selected = _sourceSelection.Contains(path);

            // 有原文字（文件卡的「• DOCX」）→ 换文字；没原文字（文件夹卡）→ 切可见性。
            var hasNormalText = badge.NormalText.Length > 0;
            badge.Block.Text = selected ? SourceSelectedBadgeText : badge.NormalText;
            badge.Block.Visibility = selected || hasNormalText
                ? Visibility.Visible
                : Visibility.Collapsed;
            badge.Block.Foreground = new SolidColorBrush(
                selected ? SourceMoveAccentColor : badge.NormalColor);

            // 文件夹图标在选中时让位给「• 已选中」。
            if (badge.Icon is not null)
            {
                badge.Icon.Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        // 选中数变了，常驻提示跟着改（有选中显示，没选中关掉）。
        UpdateSourceSelectionTip();
    }

    /// <summary>把一条路径加入/移出选中集合，并立刻刷新视觉。</summary>
    private void ToggleSourceSelection(string path)
    {
        if (!_sourceSelection.Remove(path))
        {
            _sourceSelection.Add(path);
        }

        ApplySourceSelectionVisual();
    }

    /// <summary>清空选中（点空白、按 Esc、换目录、执行完动作）。</summary>
    private void ClearSourceSelection(bool refresh = true)
    {
        if (_sourceSelection.Count == 0)
        {
            // 兜一次：选中已经是空的，但常驻提示可能还挂着（比如异常路径）。
            UpdateSourceSelectionTip();
            return;
        }

        _sourceSelection.Clear();
        if (refresh)
        {
            // 动作卡要收掉、新建文件夹要回来 —— 所以得重铺。
            FillSourceFileFolder();
        }
        else
        {
            ApplySourceSelectionVisual();
        }
    }

    /// <summary>移动模式的强调色（和「进游戏」的蓝区分开，避免语义混淆）。</summary>
    private static Windows.UI.Color SourceMoveAccentColor =>
        ColorUtility.ParseColor("#4FB3D9", Microsoft.UI.Colors.SteelBlue);

    /// <summary>
    /// 源文件页的键盘响应：Esc 退出移动模式 / 清多选。
    ///
    /// 挂在 AssetLibraryDetailPage 上（不是整个窗口）—— 素材页的查看器、
    /// 剧情编辑器都有自己的 Esc 语义，全局挂会互相抢。
    /// </summary>
    private void AssetLibraryDetailPage_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape)
        {
            return;
        }

        if (HandleSourceEscape())
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Esc 的兜底通道：<see cref="Microsoft.UI.Xaml.Input.KeyboardAccelerator"/>。
    ///
    /// 【为什么还要这一条】KeyDown 要求焦点在本页，而"从别的分区切回源文件"
    /// 之后焦点是丢的 —— 用户 2026-12-01 报「从其他界面回来后就无法按 esc 取消了」。
    /// Accelerator 只看"元素是否可见"，不看焦点。
    /// 页面 Collapsed 时不触发，所以不会和别的页面的 Esc 打架。
    /// </summary>
    private void AssetLibraryDetailPage_EscapeInvoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (HandleSourceEscape())
        {
            args.Handled = true;
        }
    }

    /// <summary>
    /// Esc 的统一处理：先退移动模式，再清多选。返回 true = 这一下用掉了。
    /// 两条入口（KeyDown / Accelerator）都走它，口径不会分叉。
    /// </summary>
    private bool HandleSourceEscape()
    {
        if (!_browsingSourceFiles)
        {
            return false;
        }

        if (_sourceMoveSession is not null)
        {
            EndSourceMove(reason: "Esc");
            return true;
        }

        if (_sourceSelection.Count > 0)
        {
            AppendLog(LogKind.User, $"[多选] Esc 清空 {_sourceSelection.Count} 项");
            ClearSourceSelection();
            return true;
        }

        return false;
    }

    /// <summary>
    /// 「移动到…」的入口。现在不弹窗了 —— 直接进入移动模式，
    /// 由用户在他熟悉的目录结构里点「移动到此处」（用户 2026-12-01）。
    ///
    /// 返回 Task 只是为了不改调用点的 `await`（菜单项都是 `async (_, _) => await ...`）。
    /// </summary>
    private Task MoveSourceEntryAsync(string entryPath, bool isDirectory)
    {
        if (_currentProject is null)
        {
            return Task.CompletedTask;
        }

        // 固定层锁死（用户 2026-12-01）：不允许换位置。
        // 文件不受影响 —— 文件没有"层"这个身份，随便搬。
        if (isDirectory && IsLockedSourceFolder(entryPath))
        {
            ShowLockedFolderTip("移动");
            return Task.CompletedTask;
        }

        var name = Path.GetFileName(entryPath.TrimEnd(Path.DirectorySeparatorChar));

        // 一个能放的自建目录都没有 → 进了移动模式也无处可去。
        // 固定的一、二层不收散件，所以「没有自建文件夹」是常见状态，
        // 提示要直接说清该干什么。
        if (CollectSourceFolderChoices(entryPath, isDirectory).Count == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "还没有能放的地方",
                "固定的第一、二层只读。先在某个分类下面建一个自己的文件夹，再往里移动。");
            return Task.CompletedTask;
        }

        BeginSourceMove(new SourceMoveSession([entryPath], name, isDirectory));
        return Task.CompletedTask;
    }

    // ---------------- 多选动作：删除 / 移动（用户 2026-12-01） ----------------

    /// <summary>多选「移动」：把选中的项一起放进移动模式。</summary>
    private Task MoveSelectedSourceEntriesAsync()
    {
        AppendLog(
            LogKind.Info,
            $"[移动] 批量移动入口：项目={(_currentProject is not null)}，选中 {_sourceSelection.Count} 项");

        if (_currentProject is null || _sourceSelection.Count == 0)
        {
            return Task.CompletedTask;
        }

        // 锁定的第一/二层不会进选中集合（框选时已过滤），这里再兜一道。
        var paths = _sourceSelection
            .Where(path => !IsLockedSourceFolder(path))
            .ToList();
        if (paths.Count == 0)
        {
            AppendLog(LogKind.Info, "[移动] 批量移动被拦：选中的全是固定层");
            ShowLockedFolderTip("移动");
            return Task.CompletedTask;
        }

        var hasDirectory = paths.Any(Directory.Exists);
        var display = paths.Count == 1
            ? Path.GetFileName(paths[0].TrimEnd(Path.DirectorySeparatorChar))
            : $"{paths.Count} 项";

        if (CollectSourceFolderChoices(paths[0], hasDirectory).Count == 0)
        {
            AppendLog(
                LogKind.Info,
                $"[移动] 批量移动被拦：没有可放的自建目录（hasDirectory={hasDirectory}，选中 {paths.Count} 项）");
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "还没有能放的地方",
                "固定的第一、二层只读。先在某个分类下面建一个自己的文件夹，再往里移动。");
            return Task.CompletedTask;
        }

        AppendLog(LogKind.User, $"[移动] 批量移动：{paths.Count} 项 → 进入移动模式");
        ClearSourceSelection(refresh: false);
        BeginSourceMove(new SourceMoveSession(paths, display, hasDirectory));
        return Task.CompletedTask;
    }

    /// <summary>多选「删除」：确认后逐个删，一个失败不影响其余的。</summary>
    private async Task DeleteSelectedSourceEntriesAsync()
    {
        if (_sourceSelection.Count == 0)
        {
            return;
        }

        var paths = _sourceSelection
            .Where(path => !IsLockedSourceFolder(path))
            .ToList();
        if (paths.Count == 0)
        {
            ShowLockedFolderTip("删除");
            return;
        }

        // 确认框里列出前几项 —— 只报个数字的话，用户不知道自己要删的是什么。
        var preview = string.Join("\n", paths.Take(5).Select(path => "· " + Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))));
        if (paths.Count > 5)
        {
            preview += $"\n……还有 {paths.Count - 5} 项";
        }

        var confirmed = await ShowDeleteConfirmDialogAsync(
            $"删除选中的 {paths.Count} 项",
            $"确定删除这些吗？\n\n{preview}\n\n会直接删掉磁盘上的东西，不可撤销。");
        if (!confirmed)
        {
            return;
        }

        AppendLog(LogKind.User, $"[删除] 批量删除：{paths.Count} 项");


        var deleted = 0;


        var failures = new List<string>();

        foreach (var path in paths)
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

        _sourceSelection.Clear();
        FillSourceFileFolder();

        if (deleted > 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已删除",
                $"{deleted} 项",
                logMessage: $"删除源文件：{deleted} 项。");
        }

        if (failures.Count > 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                $"{failures.Count} 项没删掉",
                string.Join("；", failures.Take(3)));
            AppendLog(LogKind.Warning, $"删除源文件：{failures.Count} 项失败 —— {string.Join("；", failures)}");
        }
    }

    /// <summary>
    /// 收集可作为移动目标的目录（相对 <c>源文件</c> 的路径）。
    ///
    /// 【口径】和 <see cref="CanDropIntoFolder"/> 保持一致，排除：
    /// · 固定的第一/二层（用户 2026-12-01：「1层和2层也不能放置」）；
    /// · 隐藏目录（自动归档，只读）；
    /// · 被移动的文件夹自己 + 它的子目录（移到自己里面等于丢文件）。
    ///
    /// 【为什么不含根】根下面直接扔文件等于没分类，和"1层不能放"是同一个道理。
    /// 所以列表里只有**自建的自由层**（第三层起）。
    /// </summary>
    private List<string> CollectSourceFolderChoices(string? movingPath, bool isDirectory)
    {
        var choices = new List<string>();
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

            // 根和大类不能放；**固定二层可以**（它是装东西的格子）。
            if (IsSourceRootFolder(directory) || IsSourceTopCategory(directory))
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

    /// <summary>
    /// 查重：源文件区 ↔ 素材区，以及源文件区内部。手动触发，不记忆结果。
    /// </summary>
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

        var crossCount = groups.Count(group => group.Kind == DuplicateGroupKind.CrossRegion);
        var internalCount = groups.Count - crossCount;

        CompleteGlobalProgress(
            groups.Count == 0 ? "没有发现重复" : $"发现 {groups.Count} 组重复",
            groups.Count == 0
                ? null
                : crossCount == 0
                    ? "全部是源文件区内部重复"
                    : internalCount == 0
                        ? "全部是源文件区与素材区重复"
                        : $"源文件区与素材区 {crossCount} 组，源文件区内部 {internalCount} 组");
        await HideGlobalProgressAfterDelayAsync(600);

        if (groups.Count == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "没有发现重复",
                "源文件区和素材区没有内容相同的文件，源文件区内部也没有重复。");
            return;
        }

        await ShowDuplicateGroupsAsync(groups);
    }

    /// <summary>
    /// 结果弹窗：列表式。一组一段，每份一个文件行 ——
    /// 第一行文件名，第二行小字是完整目录，右边删除。
    ///
    /// 【为什么每份都能单独删】哪份是正主只有用户知道
    /// （默认动作 vs 废案、两份试音留谁），不替他挑。
    /// 【为什么素材区那份没有删除按钮】素材区不动是既定原则（设计 §9.6）：
    /// 删素材区会影响生产，跨区重复只处理源文件区那一份。
    /// 【为什么不记忆"已处理"】设计 §9.6：下次再查还会列出来 ——
    /// 没有状态就没有漂移。
    /// </summary>
    private async Task ShowDuplicateGroupsAsync(IReadOnlyList<DuplicateGroup> groups)
    {
        // MinWidth 不能给大：ContentDialog 内容区实际只有 ~500 宽，
        // 设 560 会把右边那列删除按钮挤出可视区（横向滚动被禁用后只剩裁切）。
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
                block.Children.Add(CreateDuplicateFileRow(group.Files[index], withTopDivider: index > 0));
            }

            panel.Children.Add(block);
        }

        // 【不要再包一层 ScrollViewer】ToolboxDialog 内部已经有一个
        // （MaxHeight = 460）。嵌套两层会出两条滚动条，滚轮还被内层吃掉，
        // 表现就是"滚不动"。直接交 panel，让那一层负责滚。
        var clearRequested = await Controls.ToolboxDialog.ShowAsync(
            RootGrid.XamlRoot,
            "查重结果",
            panel,
            "清除重复",
            "关闭");

        if (clearRequested)
        {
            await ClearDuplicateSourcesAsync(groups);
        }
    }

    /// <summary>
    /// 列表里的一行：名称 + 完整目录，右边删除。
    ///
    /// 只有源文件区那份有按钮 —— 素材区不动（设计 §9.6），
    /// 删素材区会影响生产；跨区重复只处理源文件区那份。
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
                var confirmed = await ShowDeleteConfirmDialogAsync(
                    "删除这一份",
                    $"确定删除吗？{Environment.NewLine}{Environment.NewLine}{entry.RelativePath}");
                if (!confirmed)
                {
                    return;
                }

                try
                {
                    RecycleBinUtility.DeleteFile(entry.FullPath);
                    deleteButton.IsEnabled = false;
                    deleteButton.Content = "已删除";
                    FillSourceFileFolder();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    ShowFloatingTip(InfoBarSeverity.Error, "删除失败", "详情已写入 Log。", error, "查重删除失败");
                }
            };
            Grid.SetColumn(deleteButton, 1);
            row.Children.Add(deleteButton);
        }

        return new Border
        {
            Child = row,
            BorderBrush = TryFindThemeBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = withTopDivider ? new Thickness(0, 1, 0, 0) : new Thickness(0)
        };
    }

    /// <summary>
    /// 一键清除：把源文件区那侧的重复全部删掉，素材区一律不动。
    ///
    /// 【跨区组】源文件区那份全删 —— 素材区已经有了。
    /// 【源文件区内部组】每组留一份，其余删。
    /// 【留哪份】创建时间最早的是原件，复制出来的副本必然更晚；
    /// 时间读不到就排到最后（不会当成原件留下）。时间相同再比路径长度、
    /// 再比完整路径 —— 同样的数据每次留下的都是同一份，不会今天删 A 明天删 B。
    /// 【为什么先问】这是批量删文件，只报"将删除 N 个"不给预览已经够狠了，
    /// 连确认都不给就太过了。
    /// </summary>
    private async Task ClearDuplicateSourcesAsync(IReadOnlyList<DuplicateGroup> groups)
    {
        var targets = CollectDuplicateClearTargets(groups);
        if (targets.Count == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Informational,
                "没有可清除的",
                "这次结果里没有能删的源文件区那份。");
            return;
        }

        var confirmed = await Controls.ToolboxDialog.ConfirmAsync(
            RootGrid.XamlRoot,
            "清除重复",
            $"将把源文件区的 {targets.Count} 个文件移到回收站，素材区一律不动。\n\n"
            + "源文件区内部的每组只留一份（创建时间最早的），其余删掉。",
            "删除",
            "取消");
        if (!confirmed)
        {
            return;
        }

        // 一次批量送进去：SHFileOperation 的 pFrom 本来就是列表，
        // 211 组逐个调会把 shell 的开销放大 211 倍。
        var pathsToClear = targets.Select(target => target.FullPath).ToList();
        await Task.Run(() =>
        {
            try
            {
                RecycleBinUtility.DeleteAll(pathsToClear);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 批量里有一个失败会返回错误码，但其余的照删。
                // 不在这里中断 —— 下面按"文件还在不在"统计，比错误码准。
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

        FillSourceFileFolder();

        if (failed == 0)
        {
            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已清除重复",
                $"移到回收站 {deleted} 个源文件区文件。要复查再点一次「查重」。");
            return;
        }

        ShowFloatingTip(
            InfoBarSeverity.Warning,
            "有一部分没删掉",
            $"移到回收站 {deleted} 个，{failed} 个被占用或没权限。");
    }

    /// <summary>这次要删哪些：跨区组的源文件区那份 + 内部组除保留项以外的所有。</summary>
    private static List<DuplicateFileEntry> CollectDuplicateClearTargets(IReadOnlyList<DuplicateGroup> groups)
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

            var keep = sourceEntries
                .OrderBy(entry => ReadCreationTicks(entry.FullPath))
                .ThenBy(entry => entry.RelativePath.Length)
                .ThenBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .First();

            targets.AddRange(sourceEntries.Where(entry => !ReferenceEquals(entry, keep)));
        }

        return targets;
    }

    /// <summary>
    /// 文件的创建时间（UTC ticks）。
    /// 读不到返回 <see cref="long.MaxValue"/> —— 排到最后，不会被当成"原件"留下。
    /// </summary>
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

    /// <summary>查重服务（懒建，只有真的点「查重」才 new）。</summary>
    private SourceDuplicateScanService? _sourceDuplicateScanService;

    /// <summary>拖入导入服务（懒建，只有真的拖了才 new）。</summary>
    private SourceImportService? _sourceImportService;

    /// <summary>
    /// 统计阶段的宽限时间（毫秒）：这之内跑完就压根不显示进度条。
    ///
    /// 小批量（几个文件）统计只要几毫秒，先显示再收起会闪一下 ——
    /// 比不显示更难看。给 180ms 的机会让它悄悄跑完。
    /// </summary>
    private const int StatisticGraceDelayMs = 180;

    // ---------------- 拖入导入（设计见 Docs/2026-12-01-源文件分区-拖入导入-设计.md） ----------------

    /// <summary>
    /// 现在这个目录接不接受拖入。
    ///
    /// 【挡住的两类】
    /// · 没在源文件分区 / 没有当前项目 —— 不该有落点；
    /// · 在「自动归档」里 —— 那是只读区（设计 §9.7：「不允许……从这儿导入」）。
    /// </summary>
    private bool CanAcceptSourceImport()
    {
        if (!_browsingSourceFiles || _currentProject is null)
        {
            return false;
        }

        return !IsInsideArchive(SourceFileCurrentPath);
    }

    /// <summary>
    /// 这批拖进来的路径里，有没有"把目录拖进它自己的子目录"这种自嵌套。
    ///
    /// 【为什么必须挡】把 <c>文档与设定/</c> 拖到 <c>文档与设定/剧本/</c> 里，
    /// 递归拷到一半无限套娃，最后磁盘爆掉。用户在资源管理器里手滑很容易发生。
    /// </summary>
    private bool IsSourceDropIntoSelf(IReadOnlyList<string> sourcePaths)
    {
        var target = Path.GetFullPath(SourceFileCurrentPath)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        foreach (var path in sourcePaths)
        {
            if (!Directory.Exists(path))
            {
                continue;
            }

            var source = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            // 目标在源里面（含相等）→ 自嵌套。
            if (target.StartsWith(source, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 把拖进来（或从选择器选）的路径导入当前目录。
    ///
    /// 【为什么不是一个 switch】素材区那张 switch 每个分支都带着素材的副作用
    ///（改名、转码、同步索引）；源文件区所有层级都是同一个动作：原样拷进来。
    /// </summary>
    private async Task ImportFilesIntoSourceFolderAsync(IReadOnlyList<string> sourcePaths)
    {
        if (_currentProject is null || sourcePaths.Count == 0)
        {
            return;
        }

        if (!CanAcceptSourceImport())
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "这里不能导入",
                "「自动归档」是只读的，只能在别处放东西进来。");
            return;
        }

        if (IsSourceDropIntoSelf(sourcePaths))
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "不能拖进它自己里面",
                "选中的文件夹就在这个目录里，拖进来会无限套娃。换个目录。");
            return;
        }

        var targetDirectory = SourceFileCurrentPath;
        // 拖进一个还没建的自由层目录时自己补上，不然 Copy 会报"找不到路径"。
        Directory.CreateDirectory(targetDirectory);

        _sourceImportService ??= new SourceImportService();

        // ⚠️ 统计必须在**后台**跑，而且要**先**把进度条拉起来（用户 2026-12-01：「导入感觉好卡」）。
        //
        // 拖一个文件夹进来时，算清单要枚举整棵树（上万文件 = 上万次文件系统调用）。
        // 早先是同步在 UI 线程算的，算完才知道要不要显示进度条 ——
        // 于是用户拖进去之后先看到几秒的**完全冻结**，然后进度条才冒出来。
        // 现在：先显示一个不确定进度条（"正在统计"），统计完再决定留不留。
        //
        // 统计很快时（小批量）不该闪一下：给它 180ms 的机会先跑完，
        // 跑完了就压根不显示进度条；没跑完才把"正在统计"拉起来。
        //
        // 【取消】统计用独立 CTS，进度条一露头就把它挂到全局取消上 ——
        // 这样用户在统计阶段也能按取消（否则那个按钮在这几秒里是死的）。
        // 不能在 ShowGlobalProgress 之前取全局令牌：它会重建
        // _globalProgressCancellation，提前取到的是 null（= None）。
        var statisticService = _sourceImportService;
        using var statisticCancellation = new CancellationTokenSource();
        var statisticTask = statisticService.PrepareImportAsync(
            sourcePaths,
            statisticCancellation.Token);

        if (await Task.WhenAny(statisticTask, Task.Delay(StatisticGraceDelayMs)) != statisticTask)
        {
            ShowGlobalProgress("正在统计", "准备中…");
            UpdateGlobalProgress("正在统计", 0, null, isIndeterminate: true);
            // 进度条已经在屏幕上，取消按钮此刻才有意义 —— 把它接到统计任务上。
            var progressToken = GetGlobalProgressCancellationToken();
            if (progressToken.CanBeCanceled)
            {
                _ = progressToken.Register(() => statisticCancellation.Cancel());
            }
        }

        SourceImportPlan plan;
        try
        {
            plan = await statisticTask;
        }
        catch (OperationCanceledException)
        {
            HideGlobalProgress();
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "统计已取消",
                "还没有开始拷贝，文件夹里什么都没变。");
            return;
        }
        catch (Exception error)
        {
            // 统计本身出意外（盘掉线、权限炸）：进度条必须收掉，
            // 否则它会一直挂在界面上，看起来像永远在准备。
            HideGlobalProgress();
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "统计导入内容失败",
                "详情已写入 Log。",
                error,
                "导入源文件：统计阶段失败。");
            return;
        }

        // 统计结果：小批量就别留着进度条了（一闪而过比不显示更难看）。
        var showProgress = plan.ShouldShowProgress;
        if (showProgress)
        {
            // 统计完了改成确定进度：从"准备中"切成"N 项"。
            // 统计阶段可能压根没显示进度条（见上面的 180ms），所以用 Show 兜一下。
            if (!_isGlobalProgressVisible)
            {
                ShowGlobalProgress("导入源文件", $"共 {plan.TotalItems} 项");
            }
            else
            {
                UpdateGlobalProgress("导入源文件", 0, $"共 {plan.TotalItems} 项");
            }
        }
        else
        {
            HideGlobalProgress();
        }

        var progress = new Progress<SourceImportProgress>(update =>
        {
            if (showProgress)
            {
                UpdateGlobalProgress(update.Message, update.Percent, update.Detail);
            }
        });

        // ⚠️ 拷贝阶段的令牌必须在这里取（上面分支里可能刚调过 ShowGlobalProgress，
        // 它每次都会重建 _globalProgressCancellation —— 早取到的那个已经作废了）。
        var copyCancellationToken = showProgress
            ? GetGlobalProgressCancellationToken()
            : CancellationToken.None;

        try
        {
            var result = await _sourceImportService.ImportAsync(
                targetDirectory,
                plan,
                progress,
                copyCancellationToken);

            // 拷完才重铺：中途重铺会让卡片跳来跳去。
            FillSourceFileFolder();

            var location = BuildSourceBreadcrumb();
            var summary = result.FolderCount > 0
                ? $"{result.FileCount} 个文件 / {result.FolderCount} 个文件夹"
                : $"{result.FileCount} 个文件";

            if (result.HasImported)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "已导入源文件",
                    $"{summary} → {location}",
                    logMessage: $"导入源文件：{summary} → {location}。");

                if (result.Failures.Count > 0)
                {
                    // 有成功的也有失败的：成功那条已经报了，这条补上没搬成的。
                    AppendLog(LogKind.Warning, $"导入源文件：{result.Failures.Count} 项没搬成 —— "
                        + string.Join("；", result.Failures.Take(5).Select(item => $"{Path.GetFileName(item.Path)}（{item.Reason}）")));
                }
            }
            else
            {
                var reason = result.Failures.Count > 0
                    ? result.Failures[0].Reason
                    : "拖进来的内容里没有文件或文件夹。";
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "没有导入任何东西",
                    reason,
                    logMessage: $"导入源文件：一个都没搬成（{result.Failures.Count} 项失败）。");
            }
        }
        catch (OperationCanceledException)
        {
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                "导入已取消",
                "已经拷进来的文件留着了，没拷完的没有。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "导入源文件失败",
                "详情已写入 Log。",
                error,
                "导入源文件失败。");
        }
        finally
        {
            if (showProgress)
            {
                _ = HideGlobalProgressAfterDelayAsync();
            }
        }
    }

    /// <summary>路径栏「导入」：在源文件分区弹文件选择器，落点同样是当前目录。</summary>
    private async Task PickAndImportSourceFilesAsync()
    {
        if (_currentProject is null || !CanAcceptSourceImport())
        {
            return;
        }

        PlayPositiveSound();
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            // 源文件什么格式都有，不能像素材那样按扩展名过滤 ——
            // 那样 psd/clip 全被挡在外面，而这个分区的存在意义正是收它们。
            ViewMode = Windows.Storage.Pickers.PickerViewMode.List
        };
        // ⚠️ FileOpenPicker 至少要一个过滤器，否则 PickMultipleFilesAsync 直接返回空。
        picker.FileTypeFilter.Add("*");

        WinRT.Interop.InitializeWithWindow.Initialize(
            picker,
            WinRT.Interop.WindowNative.GetWindowHandle(this));

        var selectedFiles = await picker.PickMultipleFilesAsync();
        if (selectedFiles.Count == 0)
        {
            return;
        }

        await ImportFilesIntoSourceFolderAsync(selectedFiles.Select(file => file.Path).ToList());
    }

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
        // 固定层锁死（用户 2026-12-01）——菜单里已经不给了，这里再拦一道：
        // 以后万一从别处调进来，也不能把骨架改坏。
        if (IsLockedSourceFolder(directoryPath))
        {
            ShowLockedFolderTip("重命名");
            return;
        }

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
        if (IsLockedSourceFolder(directoryPath))
        {
            ShowLockedFolderTip("删除");
            return;
        }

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
            + $"这里面有 {itemCount} 个文件/子目录，会**一起移到回收站**。");
        if (!confirmed)
        {
            return;
        }

        try
        {
            RecycleBinUtility.DeleteDirectory(directoryPath);
            FillSourceFileFolder();
            ShowFloatingTip(InfoBarSeverity.Success, "文件夹已删除", name);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowFloatingTip(InfoBarSeverity.Error, "删除失败", "详情已写入 Log。", error, "删除源文件文件夹失败");
        }
    }

}
