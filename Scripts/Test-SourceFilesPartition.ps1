$ErrorActionPreference = 'Stop'

# 源文件分区（设计 §8，2026-11-30 晚定）
#
# 钉住的几件事：
#   · 左栏位置：本地化之后（用户「永远靠后，不干扰手感」）
#   · 分类复用素材那份唯一清单，但源文件**自己**不能进那份清单
#   · 不做账本（用户明确：容易漂移）
#   · 图片内置预览，其它走程序链接
#   · 复用素材页那套壳，只在两处分流

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Add-Issue([string]$message) {
    $issues.Add($message)
}

function Read-Source([string]$relativePath) {
    $path = Join-Path $root $relativePath
    if (-not (Test-Path -LiteralPath $path)) {
        Add-Issue "Missing file: $relativePath"
        return ''
    }

    return Get-Content -Raw -Encoding UTF8 -LiteralPath $path
}

$xaml = Read-Source 'MainWindow.xaml'
$sourcePage = Read-Source 'MainWindow.SourceFiles.cs'
$taxonomyTable = Read-Source 'Services\SourceFileTaxonomy.cs'
$paths = Read-Source 'Services\WorkspacePathUtility.cs'
$archiveMigration = Read-Source 'Services\SourceArchiveMigrationService.cs'
$gate = Read-Source 'MainWindow.NavigationGate.cs'
$memory = Read-Source 'MainWindow.ProjectMemory.cs'
$modules = Read-Source 'ViewModels\ApplicationViewModel.cs'

# --- 1. 左栏项存在，且排在本地化之后 ---
$locIndex = $xaml.IndexOf('x:Name="LocalizationNavItem"')
$srcIndex = $xaml.IndexOf('x:Name="SourceFilesNavItem"')
if ($srcIndex -lt 0) {
    Add-Issue 'The left nav must have a SourceFiles item.'
}
elseif ($locIndex -lt 0 -or $srcIndex -lt $locIndex) {
    Add-Issue 'SourceFiles must sit after Localization in the left nav (user: 永远靠后，不干扰手感).'
}

# 图标必须是 Symbol 枚举里真有的（上次 ReadingList 就踩过）。
if ($xaml -match 'x:Name="SourceFilesNavItem"[\s\S]{0,300}?Symbol="([A-Za-z]+)"') {
    $symbol = $Matches[1]
    $allowed = @(
        'OpenFile', 'Document', 'Page', 'Folder', 'Library', 'Files', 'Attach',
        'Save', 'Copy', 'Read', 'View', 'Share', 'Import', 'Download'
    )
    if ($allowed -notcontains $symbol) {
        Add-Issue "SourceFiles nav icon uses Symbol=$symbol — verify it exists in the WinUI Symbol enum (ReadingList didn't)."
    }
}

# --- 2. 结构：9 大类 + 固定二层（2026-12-01 定稿）---
#
# 口径在 2026-12-01 四改：从 7 类改成 9 类 ——
# 图像/影像拆开、界面与包装 + 工程与备份 并成「游戏工程」、文档与设定拆成「文档」「设定」，
# 周边/宣传升成独立一层，去掉「暂存」。
foreach ($category in @('图像', '影像', '音频', '立绘', '游戏工程', '周边', '宣传', '文档', '设定')) {
    if ($taxonomyTable -notmatch [regex]::Escape("`"$category`"")) {
        Add-Issue "源文件分区缺少固定大类：$category（2026-12-01 定稿）。"
    }
}
# 旧名字不许再出现（改名是这次改造的核心，退回去就是全盘错位）。
foreach ($stale in @('图像与影像', '界面与包装', '工程与备份', '文档与设定', '暂存')) {
    if ($taxonomyTable -match [regex]::Escape("`"$stale`"")) {
        Add-Issue "旧分类名不该再出现：$stale（2026-12-01 已重分类）。"
    }
}
if ($taxonomyTable -notmatch '\(\s*"立绘",\s*(true|false),\s*\[\]\s*\)') {
    Add-Issue '「立绘」必须没有固定二层（用户：立绘直接收录源文件，分层和素材功能重复）。'
}
if ($sourcePage -notmatch 'SourceFileMaxDepth\s*=\s*5') {
    Add-Issue '目录深度上限应为 5 层（含第一层，设计 §9.4）。'
}
if ($paths -notmatch 'ProjectIconFolderName') {
    Add-Issue 'Asset category list should still be the single source of truth.'
}
# 源文件**自己**不许进素材分类清单（否则会变成素材分类、还进净素材统计）。
$listStart = $paths.IndexOf('AssetLibraryCategoryFolderNames { get; }')
if ($listStart -ge 0) {
    $listEnd = $paths.IndexOf('];', $listStart)
    if ($listEnd -gt $listStart) {
        $listBody = $paths.Substring($listStart, $listEnd - $listStart)
        if ($listBody -match '源文件') {
            Add-Issue '「源文件」must NOT be in AssetLibraryCategoryFolderNames (else it becomes an asset category and lands in net-asset size).'
        }
    }
}
if ($sourcePage -notmatch 'SourceArchiveFolderName' -or $paths -notmatch '"规整前原件"') {
    Add-Issue '源文件分区需要「规整前原件」目录（工具在规整/替换前留下的原件）。'
}
if ($paths -notmatch 'LegacySourceArchiveFolderName') {
    Add-Issue '旧目录名「自动归档」必须留着给迁移与兼容读用（只改常量会把它变成看不见的孤儿）。'
}

# --- 2b. 常驻格子按「进不进游戏」染色（用户 2026-12-01）---
#
# 2026-12-01 重分类后：周边/宣传 已升成独立一层，「设定图」不再是个格子
# （设定整类都按对象分）。这里改为校验新结构里几个有代表性的格子。
$expectedCells = @(
    @{ Cat = '图像';   Child = '背景' },
    @{ Cat = '影像';   Child = '片头片尾' },
    @{ Cat = '影像';   Child = 'L2D与动效' },
    @{ Cat = '游戏工程'; Child = '图标' },
    @{ Cat = '设定';   Child = '角色' },
    @{ Cat = '周边';   Child = '实体周边' },
    @{ Cat = '宣传';   Child = 'PV' }
)

# ⚠️ 只在**分类表正文**里找，不在全文找。
# 曾经写成全文 -notmatch '"ICON"'：PowerShell 的 -match 默认不区分大小写，
# 于是注释里的 <paramref name="Icon"/> 命中了它 —— 那条断言一直是假通过，
# 分类表改了名也照样"检查通过"（2026-12-01 发现）。
$taxStart = $taxonomyTable.IndexOf('[] All =')
$taxEnd = if ($taxStart -ge 0) { $taxonomyTable.IndexOf('];', $taxStart) } else { -1 }
if ($taxStart -lt 0 -or $taxEnd -lt 0) {
    Add-Issue '找不到 SourceFileTaxonomy 分类表（Services/SourceFileTaxonomy.cs）。'
}
else {
    $taxBody = $taxonomyTable.Substring($taxStart, $taxEnd - $taxStart)
    foreach ($cell in $expectedCells) {
        if ($taxBody -notmatch [regex]::Escape('"' + $cell.Child + '"')) {
            Add-Issue "分类表缺少常驻格子：$($cell.Cat)/$($cell.Child)（2026-12-01 定稿）。"
        }
    }

    # 「游戏工程」定为 6 格：UI / 图标 / 程序源码 / 配置与数据 / 字体 / 插件与工具。
    # 「Logo与标题」2026-12-01 用户明确删掉（"a，删就行了"）。
    if ($taxBody -match [regex]::Escape('"Logo与标题"')) {
        Add-Issue '「游戏工程」不该再有「Logo与标题」（用户 2026-12-01 已删）。'
    }
    if ($taxBody -match [regex]::Escape('"ICON"')) {
        Add-Issue '「ICON」已改名「图标」（用户 2026-12-01）。'
    }
}
# 分类表必须带 bool 维度，否则染色无从判断。
if ($taxonomyTable -notmatch '\(string Name, bool FeedsGame\)\[\] Children') {
    Add-Issue 'SourceFileTaxonomy must carry a per-folder bool (会不会进游戏) — that is what the颜色 answers.'
}
# 两色必须是分开的两个常量，别在调用处硬写字面量。
if ($sourcePage -notmatch 'SourceFeedsGameColor' -or $sourcePage -notmatch 'SourceNoGameColor') {
    Add-Issue '进游戏 / 不进游戏 需要各自一个颜色常量。'
}
# 只染标题文字，不许给卡片铺底色（用户：「只给文字染色就行了」）。
if ($sourcePage -match 'CreateFlatCard\([\s\S]{0,80}?Background\s*=\s*new SolidColorBrush') {
    Add-Issue 'Folder tint goes on the title text only, never on the card background.'
}
# 用户自建目录必须保持默认色 —— 判断依据是「大类/固定二层」正好两段。
if ($sourcePage -notmatch 'GetSourceFolderNameColor') {
    Add-Issue 'Folder cards must ask GetSourceFolderNameColor for their title colour.'
}
if ($sourcePage -match 'segments\.Length != 2') {
    # 有这条说明只认两段路径，用户自建的更深层不会被误染。
}
else {
    Add-Issue 'Only 大类/固定二层 (exactly two segments) may be tinted; user folders must stay default.'
}

# --- 2c. 第一、二层锁死（用户 2026-12-01：「不准改名和换位置，锁死」）---
if ($sourcePage -notmatch 'private bool IsLockedSourceFolder') {
    Add-Issue '固定层必须锁死：缺 IsLockedSourceFolder。'
}
# 三个动作内部都要拦 —— 光靠右键菜单不出现是纸糊的（以后从别处调进来照样能改）。
foreach ($guard in @(
        @{ Method = 'RenameSourceFolderAsync'; Tip = '重命名' },
        @{ Method = 'DeleteSourceFolderAsync'; Tip = '删除' },
        @{ Method = 'MoveSourceEntryAsync';    Tip = '移动' })) {
    # 签名可能带或不带 async（Move 现在不弹窗了，不是 async）。
    $idx = [Math]::Max(
        $sourcePage.IndexOf("private async Task $($guard.Method)"),
        $sourcePage.IndexOf("private Task $($guard.Method)"))
    if ($idx -lt 0) {
        Add-Issue "缺少方法：$($guard.Method)"
        continue
    }
    $body = $sourcePage.Substring($idx, [Math]::Min(1200, $sourcePage.Length - $idx))
    if ($body -notmatch 'IsLockedSourceFolder') {
        Add-Issue "$($guard.Method) 必须在函数内部拦固定层（不能只靠菜单不出现）。"
    }
}
# 立绘没有固定二层，所以 `立绘/绮` 这种两段路径**不该**被锁（那是用户按角色建的）。
if ($sourcePage -notmatch 'IsFixedSecondLevel') {
    Add-Issue '锁死判断必须区分「固定二层」和「用户在固定大类下自建的目录」（立绘/绮 是用户的）。'
}

# --- 11. 多选（用户 2026-12-01）---
#
# 口径：单击不改（还是打开/进入）；多选只能从**空白处拖框**开始；
# 选中 ≥1 后**单击就是切换选中**（用户 2026-12-01 改：不再需要 Ctrl/Shift）；
# 选中态只改右上角角标，不动卡片结构。
if ($sourcePage -notmatch 'BeginSelectionRect') {
    Add-Issue '框选必须从空白处起手（BeginSelectionRect）。'
}
# ⚠️ 框选方法在 AssetBrowser 控件上，不在 CardsHost（GridView）上。
# 事件挂 GridView 是为了收指针，但画框/算命中归 AssetBrowser —— 写错会 CS1061。
if ($sourcePage -match 'cardsHost\.(IsPointOnCard|BeginSelectionRect|UpdateSelectionRect|EndSelectionRect|CancelSelectionRect)') {
    Add-Issue '框选方法要调 AssetBrowserHost.xxx，不是 CardsHost.xxx（GridView 上没有这些方法）。'
}
# 选中态只改角标文字 —— 用户：「选中态只要让右上角的•格式变成•已选中就行了，
# 最好不要改变结构」。
if ($sourcePage -notmatch 'SourceSelectedBadgeText') {
    Add-Issue '选中态要改右上角角标文字为「• 已选中」。'
}
if ($sourcePage -match 'CreateSourceSelectionActionCard[\s\S]{0,800}?BorderBrush') {
    Add-Issue '选中态不要加边框/改结构 —— 只动角标文字（用户明确）。'
}
# 动作卡：删除 / 移动，排在前面，且多选时隐藏新建文件夹。
foreach ($action in @('DeleteSelectedSourceEntriesAsync', 'MoveSelectedSourceEntriesAsync')) {
    if ($sourcePage -notmatch $action) {
        Add-Issue "缺少多选动作：$action（用户：「有删除/移动，目前就这两个」）。"
    }
}
if ($sourcePage -notmatch 'selectionActive[\s\S]{0,400}?CreateSourceNewFolderCard') {
    Add-Issue '多选时「新建文件夹」要让位（用户：「此时隐藏新建文件夹」）。'
}
# 固定的第一/二层不参与多选（骨架不该被批量删/移）。
if ($sourcePage -notmatch 'IsLockedSourceFolder\(path\)') {
    Add-Issue '框选/批量动作必须排除固定的第一、二层。'
}
# 单击语义不许改：没有选中时点卡片仍然是打开/进入。
if ($sourcePage -notmatch 'TryHandleSourceSelectionClick') {
    Add-Issue '卡片点击要先问 TryHandleSourceSelectionClick，没有选中时保持原行为。'
}
# 多选模式里单击就是切换选中 —— 不要再引入 Ctrl/Shift 那套修饰键判断。
if ($sourcePage -match 'VirtualKeyModifiers\.(Control|Shift)') {
    Add-Issue '多选模式靠单击切换，不再需要 Ctrl/Shift 修饰键（用户 2026-12-01 改）。'
}
if ($sourcePage -match 'DoubleTapped') {
    Add-Issue '不要引入双击语义 —— 用户明确「单击不改」。'
}
#
# --- 10. 移动模式（用户 2026-12-01：弹窗换成《移动到此处》卡）---
#
# 原来的弹窗是冷冰冰的相对路径列表（周边/同人授权），看不出目标在哪、里面有什么，
# 层一深还要滚半天。改成"移动模式"：用户照样在目录里走，看到合适的文件夹卡就点它上面的按钮。
$toast = Read-Source 'Controls\TipToast.cs'

if ($toast -notmatch 'ShowPersistent') {
    Add-Issue 'TipToast 需要常驻模式（用户：「需要给 tips 组件加一个常驻状态模式」）。'
}
if ($toast -notmatch 'DismissHandle') {
    Add-Issue '常驻提示必须能被显式关掉（DismissHandle）—— 否则会永远挂在屏幕上。'
}
# 常驻条目不能被普通提示挤掉：它是当前操作的状态指示。
if ($toast -notmatch 'IsPersistent') {
    Add-Issue 'Trim 必须认得常驻条目，避免被一堆普通提示挤掉。'
}

if ($sourcePage -notmatch 'BeginSourceMove') {
    Add-Issue '缺少移动模式入口 BeginSourceMove。'
}
if ($sourcePage -notmatch 'CreateMoveHereCard') {
    Add-Issue '缺少「移动到此处」卡（用户要的是复用扁卡，不是弹窗、也不是每张卡挂按钮）。'
}
# 用户原话：「利用默认的扁卡，此时会无法打开具体的素材，但是还可以新建文件夹，
# 《移动到此处》会在第一个位置」。三条都要钉住。
if ($sourcePage -notmatch 'cards\.Add\(CreateMoveHereCard\(\)\)') {
    Add-Issue '「移动到此处」卡必须排在第一位（用户在第一个位置）。'
}
if ($sourcePage -notmatch '_sourceMoveSession is null[\s\S]{0,200}?card\.Click') {
    Add-Issue '移动模式下文件卡不能打开（用户：「此时会无法打开具体的素材」）。'
}
# 但**目录卡必须能进** —— 用户 2026-12-01：「不让我返回上一级不就只能原地打转了吗」。
# 移动本来就要在目录树里走，锁住导航等于把人困在原地。
if ($sourcePage -match 'EnterSourceFolder[\s\S]{0,200}_sourceMoveSession is not null') {
    Add-Issue '移动模式下目录卡仍要能进入 —— 否则没法走到目标目录。'
}
# 放置目标和锁死是**两个口径**（2026-12-01 用户确认）：
#   · 锁死（不能改名/删除）：大类 + 固定二层；
#   · 能不能放文件：只有根和大类不行，**固定二层能放**（它是装东西的格子）。
# 混用会把第 3 层判成"不能放"。
if ($sourcePage -notmatch 'CanDropIntoFolder[\s\S]{0,700}?IsSourceTopCategory') {
    Add-Issue 'CanDropIntoFolder 必须只排除根和大类；固定二层要能放（别调 IsLockedSourceFolder）。'
}
if ($sourcePage -notmatch 'private bool IsSourceTopCategory') {
    Add-Issue '需要 IsSourceTopCategory 把"大类"和"固定二层"分开判断。'
}
# 只看**代码调用**（带左括号）；注释里写 <see cref="IsLockedSourceFolder"/> 不算 ——
# 注释正是在解释"别这么用"。
$canDropIdx = $sourcePage.IndexOf('private bool CanDropIntoFolder')
if ($canDropIdx -ge 0) {
    $canDropBody = $sourcePage.Substring($canDropIdx, [Math]::Min(1600, $sourcePage.Length - $canDropIdx))
    if ($canDropBody -match 'IsLockedSourceFolder\(') {
        Add-Issue 'CanDropIntoFolder 里不许调 IsLockedSourceFolder —— 那个口径比放置严一层。'
    }
}
if ($sourcePage -notmatch 'CreateMoveBlockedCard') {
    Add-Issue '站在固定层时要给一张说明卡，否则用户以为「移动到此处」坏了。'
}
# 目标过滤：只读区 + 自己和子目录。
if ($sourcePage -notmatch 'CanDropIntoFolder') {
    Add-Issue '移动目标必须过滤（自动归档只读 / 不能移进自己或子目录）。'
}
# 离开分区、进分区都要收掉常驻提示，否则人走了提示还挂着。
if ($sourcePage -notmatch 'LeaveSourceFilesPartition[\s\S]{0,400}?EndSourceMove') {
    Add-Issue '离开源文件分区必须 EndSourceMove —— 常驻提示是全局的，人走了它还在。'
}
# 老弹窗不能再出现在移动路径上（用户明确说"做的有点不好"）。
if ($sourcePage -match 'MoveSourceEntryAsync[\s\S]{0,1500}?_dialogService\.SelectAsync') {
    Add-Issue '移动不应该再弹路径选择框（2026-12-01 已改成「移动到此处」卡片）。'
}
#
# --- 2d. 一层标题按比例染色（用户 2026-12-01）---
#
# 用户明确否掉了"另开一条色条"：「我想的是字染色的比例，而不是新开一个条」。
# 实现是给标题文字挂 LinearGradientBrush，同一 offset 两个 Stop = 硬切换。
if ($sourcePage -notmatch 'CreateSourceTitleBrush') {
    Add-Issue '一层标题要按二层比例染色（CreateSourceTitleBrush）。'
}
if ($sourcePage -match 'CreateSourceCompositionBar|AddBarSegment') {
    Add-Issue '不要再另开色条 —— 用户要的是文字本身染色，不是新起一条。'
}
if ($sourcePage -notmatch 'LinearGradientBrush') {
    Add-Issue '文字分段染色要用渐变刷（同一 offset 两个 Stop 做硬切换）。'
}
# 大类自身也要有颜色（用户：「一层也可以染色吧」），取自表里的 bool 而不是推导。
if ($taxonomyTable -notmatch '\(string Name, bool FeedsGame, \(string Name, bool FeedsGame\)\[\] Children\)\[\]') {
    Add-Issue '分类表要给第一层也带上 FeedsGame（一层也要染色）。'
}

# --- 3. 文件夹操作（设计 §9.8：新建 / 重命名 / 删除 / 深度上限）---
#
# 卡片顺序（用户 2026-12-01）：「这个新建文件夹要放在第一位。和电脑默认的也一样，
# 文件夹都在前面」—— 新建入口 → 文件夹 → 文件，三段不许乱。
$fillIndex = $sourcePage.IndexOf('private void FillSourceFileFolder')
if ($fillIndex -ge 0) {
    $fillBody = $sourcePage.Substring($fillIndex, [Math]::Min(8000, $sourcePage.Length - $fillIndex))
    $newFolderAt = $fillBody.IndexOf('CreateSourceNewFolderCard(')
    $folderAt = $fillBody.IndexOf('CreateSourceFolderCard(')
    $fileAt = $fillBody.IndexOf('CreateSourceFileCard(')
    if ($newFolderAt -lt 0 -or $folderAt -lt 0 -or $fileAt -lt 0) {
        Add-Issue 'FillSourceFileFolder must build all three card kinds (新建 / 文件夹 / 文件).'
    }
    elseif (-not ($newFolderAt -lt $folderAt -and $folderAt -lt $fileAt)) {
        Add-Issue 'Card order must be 新建文件夹 → 文件夹 → 文件 (user 2026-12-01: 文件夹都在前面，新建放第一位).'
    }
}

foreach ($method in @('CreateSourceFolderAsync', 'RenameSourceFolderAsync', 'DeleteSourceFolderAsync')) {
    if ($sourcePage -notmatch $method) {
        Add-Issue "源文件分区缺少文件夹操作：$method（设计 §9.8）"
    }
}
# 建目录时必须校验深度上限，否则就是那份 9 层网盘目录。
$createIndex = $sourcePage.IndexOf('private async Task CreateSourceFolderAsync')
if ($createIndex -ge 0) {
    $createBody = $sourcePage.Substring($createIndex, [Math]::Min(1200, $sourcePage.Length - $createIndex))
    if ($createBody -notmatch 'SourceFileMaxDepth') {
        Add-Issue '新建文件夹必须校验深度上限（SourceFileMaxDepth）。'
    }
}
# 删除文件夹要把「连里面的东西一起删」写进确认框 —— 不能只写"删除文件夹"。
$deleteIndex = $sourcePage.IndexOf('private async Task DeleteSourceFolderAsync')
if ($deleteIndex -ge 0) {
    $deleteBody = $sourcePage.Substring($deleteIndex, [Math]::Min(1400, $sourcePage.Length - $deleteIndex))
    if ($deleteBody -notmatch 'RecycleBinUtility\.DeleteDirectory') {
        Add-Issue '删除文件夹要走回收站（RecycleBinUtility.DeleteDirectory，递归由 shell 负责）。'
    }
    if ($deleteBody -match '\bDirectory\.Delete\(') {
        Add-Issue '删除文件夹不能再直接 Directory.Delete —— 会绕过回收站（用户 2026-12-01）。'
    }
    if ($deleteBody -notmatch 'ShowDeleteConfirmDialogAsync') {
        Add-Issue '删除文件夹必须走既有确认弹窗。'
    }
}

# --- 4. 移动到…（设计 §9.8）---
if ($sourcePage -notmatch 'MoveSourceEntryAsync') {
    Add-Issue '源文件分区缺少「移动到…」（设计 §9.8）。'
}
$moveIndex = $sourcePage.IndexOf('private async Task MoveSourceEntryAsync')
if ($moveIndex -ge 0) {
    $moveBody = $sourcePage.Substring($moveIndex, [Math]::Min(2200, $sourcePage.Length - $moveIndex))
    if ($moveBody -notmatch 'SelectAsync') {
        Add-Issue '移动目标必须用既有选择弹窗选，不新造界面。'
    }
    if ($moveBody -notmatch 'File\.Move|Directory\.Move') {
        Add-Issue '移动必须真的移动文件/目录（File.Move / Directory.Move）。'
    }
}
# 候选目录要排除隐藏目录与被移动文件夹自己（移到自己里面 = 丢文件）。
$choiceIndex = $sourcePage.IndexOf('private List<string> CollectSourceFolderChoices')
if ($choiceIndex -ge 0) {
    $choiceBody = $sourcePage.Substring($choiceIndex, [Math]::Min(1600, $sourcePage.Length - $choiceIndex))
    if ($choiceBody -notmatch 'IsSourceFolderHidden') {
        Add-Issue '移动候选目录必须排除隐藏目录（自动归档只读）。'
    }
    if ($choiceBody -notmatch 'StartsWith') {
        Add-Issue '移动候选目录必须排除被移动文件夹自己的子目录。'
    }
}

# --- 5. 查重（设计 §9.6）---
$scanService = Read-Source 'Services\SourceDuplicateScanService.cs'
if ($scanService -notmatch 'SHA256') {
    Add-Issue '查重必须比内容哈希（SHA-256），不能只比文件名/大小。'
}
if ($scanService -notmatch 'GroupBy\(candidate => candidate\.Size\)') {
    Add-Issue '查重应先按大小分组，只对同大小的文件算哈希（上万文件时否则顶不住）。'
}
# 旧口径只留"两边都有"的大小组，源文件区内部重复永远查不到（用户 2026-12-01 指出）。
if ($scanService -match 'Where\(group => group\.Any\(item => item\.IsSourceSide\)') {
    Add-Issue '查重不能只保留跨区的大小组 —— 源文件区自己内部也要查（用户 2026-12-01）。'
}
if ($scanService -notmatch 'DuplicateGroupKind\.SourceInternal') {
    Add-Issue '查重要能区分跨区重复与源文件区内部重复。'
}
if ($scanService -notmatch 'SourceArchiveFolderName' -or $scanService -notmatch 'LegacySourceArchiveFolderName') {
    Add-Issue '规整前原件（含旧名字）不应参与查重（它是工具自己收的旧版本）。'
}
if ($archiveMigration -notmatch 'Directory\.Move' -or $archiveMigration -notmatch 'LegacySourceArchiveFolderName') {
    Add-Issue '改名要有一次性的目录迁移（新名字不存在就 Directory.Move），否则老项目里的「自动归档」会变成孤儿。'
}
if ($sourcePage -notmatch 'RunSourceDuplicateScanAsync') {
    Add-Issue '源文件页缺少查重入口。'
}
if ($sourcePage -notmatch 'CreateDuplicateFileRow') {
    Add-Issue '查重结果要按文件行逐份列出（用户 2026-12-01：每份右边一个删除）。'
}
if ($sourcePage -notmatch '"删除这一份"') {
    Add-Issue '查重结果每一份都要有删除入口（留哪份用户自己定）。'
}
# 素材区那份不给按钮 = 素材区不动（设计 §9.6）。
if ($sourcePage -notmatch 'if \(entry\.IsSourceSide\)') {
    Add-Issue '素材区那份不能给删除按钮 —— 删素材区会影响生产（设计 §9.6）。'
}
if ($sourcePage -match '两边都打开') {
    Add-Issue '查重结果不再提供「两边都打开」（用户 2026-12-01：没啥用）。'
}
# 不做「已处理」记录 = 不能有一个存这些状态的字段/文件。
# （注释里出现"已处理"三个字不算，所以查的是**赋值/字段**形态。）
if ($sourcePage -match '_handledDuplicates|_processedGroups|HandledDuplicateStore') {
    Add-Issue '查重不做「已处理」记录（设计 §9.6：没有状态就没有漂移）。'
}

# --- 6. 返回语义（用户 2026-12-01 明确）---
# ← = 回本分区第一层，**不离开分区**；离开分区只走左栏导航。
# 出现 ShowProjectDetailPage 就说明又把"返回"当成了"退出分区"。
$leaveIndex = $sourcePage.IndexOf('private void LeaveSourceFolderOrPage')
if ($leaveIndex -ge 0) {
    $leaveBody = $sourcePage.Substring($leaveIndex, [Math]::Min(1200, $sourcePage.Length - $leaveIndex))
    if ($leaveBody -match 'ShowProjectDetailPage') {
        Add-Issue '「返回」不能跳去项目概览 —— 它只回本分区第一层（用户 2026-12-01）。'
    }
    if ($leaveBody -match '_browsingSourceFiles\s*=\s*false') {
        Add-Issue '「返回」不能退出源文件分区（离开分区只走左栏导航）。'
    }
}

# --- 3. 不做账本 ---
if ($sourcePage -match 'source-ledger|SourceLedger') {
    Add-Issue 'No source ledger — user cancelled it (容易漂移).'
}

# --- 4. 查看策略 ---
if ($sourcePage -notmatch 'SourceImageExtensions') {
    Add-Issue 'Images must be previewed inside the app.'
}
if ($sourcePage -notmatch 'UseShellExecute\s*=\s*true') {
    Add-Issue 'Other formats must open through a program link (shell execute).'
}

# --- 5. 接线 ---
if ($gate -notmatch 'AddNavigationItem\("SourceFiles"') {
    Add-Issue 'The nav gate must register the SourceFiles item (otherwise it never unlocks).'
}
if ($memory -notmatch 'case ToolboxModuleKey\.SourceFiles') {
    Add-Issue 'Startup/module restore must dispatch ToolboxModuleKey.SourceFiles.'
}
if ($modules -notmatch 'ToolboxModuleKey\.SourceFiles') {
    Add-Issue 'ApplicationViewModel must list the SourceFiles module.'
}

# 【这条是踩出来的】左栏点击走 ShellNavigation_SelectionChanged 里的一串 if，
# 启动恢复走 TryShowModule —— 两处都得有分支。
# 只接了后者时：左栏选中变蓝，内容却还是上一页，看着像"点了没反应"。
$settings = Read-Source 'MainWindow.Settings.cs'
if ($settings -notmatch 'ToolboxModuleKey\.SourceFiles') {
    Add-Issue 'ShellNavigation_SelectionChanged must handle ToolboxModuleKey.SourceFiles (otherwise clicking the item changes the highlight but not the page).'
}

# --- 6. 复用素材壳：两处分流 ---
$browser = Read-Source 'MainWindow.AssetLibrary.Browser.cs'
$diverts = ([regex]::Matches($browser, '_browsingSourceFiles')).Count
if ($diverts -lt 2) {
    Add-Issue 'The asset browser must divert in exactly two places: OpenAssetCategoryAsync and FillAssetBrowserWithCategories.'
}
# 离开源文件分区必须关开关，否则素材页会走源文件那套填充。
# （2026-12-01 起开关收进了 LeaveSourceFilesPartition()，见下面第 7 节。）
$sourcePageText = Read-Source 'MainWindow.SourceFiles.cs'
if ($sourcePageText -notmatch 'private void LeaveSourceFilesPartition') {
    Add-Issue 'The source-file flag must be reset through LeaveSourceFilesPartition().'
}

# --- 7. 拖入导入（Docs/2026-12-01-源文件分区-拖入导入-设计.md）---
#
# 这一块最容易退回去：Drop 处理器接在素材那套上，一不小心就又把源文件区
# 送去 ImportFilesIntoCurrentAssetCategoryAsync（素材语义：改名转码进索引）。
$utilities = Read-Source 'MainWindow.AssetLibrary.Utilities.cs'
$importService = Read-Source 'Services\\SourceImportService.cs'

if ($sourcePage -notmatch 'CanAcceptSourceImport') {
    Add-Issue 'Source files must gate drops with CanAcceptSourceImport().'
}
if ($sourcePage -notmatch 'ImportFilesIntoSourceFolderAsync') {
    Add-Issue 'Source files need their own drop target (ImportFilesIntoSourceFolderAsync).'
}

# DragOver 必须先给源文件区分流，否则那串"分类层/白名单"判断对它永远成立 → 全是禁止符。
if ($utilities -notmatch 'DragOver[\s\S]{0,400}?_browsingSourceFiles') {
    Add-Issue 'AssetBrowserCardsHost_DragOver must branch for the source-file partition before the category checks (otherwise drops show a 禁止符).'
}

# Drop 必须在 OnlyFiles 过滤之前分流 —— 源文件要收文件夹，素材区只收文件。
$dropBlock = [regex]::Match($utilities, 'AssetBrowserCardsHost_Drop[\s\S]{0,1200}')
if (-not $dropBlock.Success) {
    Add-Issue 'AssetBrowserCardsHost_Drop not found.'
}
else {
    $sourceDivert = $dropBlock.Value.IndexOf('_browsingSourceFiles')
    $fileFilter = $dropBlock.Value.IndexOf('OfType<StorageFile>')
    if ($sourceDivert -lt 0) {
        Add-Issue 'AssetBrowserCardsHost_Drop must divert to the source-file import.'
    }
    elseif ($fileFilter -ge 0 -and $sourceDivert -gt $fileFilter) {
        Add-Issue 'The source-file divert must come BEFORE the StorageFile-only filter (source files accept folders).'
    }
}

# 源文件导入**不许转码**：它就吃原文件。出现这些说明有人把它接回素材流程了。
foreach ($forbidden in @('ImportBackgroundImageAsPngAsync', 'ImageSetPrefix', 'SyncStory')) {
    if ($importService -match $forbidden -or
        [regex]::IsMatch($sourcePage, 'ImportFilesIntoSourceFolderAsync[\s\S]{0,2500}?' + $forbidden)) {
        Add-Issue "Source import must not transcode or touch story indexes (found $forbidden)."
    }
}

# 重名规则：加 _2 后缀（设计 §二·命名）。不覆盖、不错跳过。
if ($importService -notmatch '_\{\s*index\s*\}' -and $importService -notmatch '"_"?\+\s*index') {
    if ($importService -notmatch '\$\"\{baseName\}_\{index\}') {
        Add-Issue 'Source import must rename duplicates with a _2 suffix instead of overwriting.'
    }
}
if ($importService -match 'overwrite:\s*true') {
    Add-Issue 'Source import must never overwrite (design §命名: 重名加 _2).'
}

# 只读区：自动归档里不许导入。
if ($sourcePage -notmatch 'IsInsideArchive\(SourceFileCurrentPath\)') {
    Add-Issue 'Imports must be rejected inside 自动归档 (read-only, design §9.7).'
}

# --- 9. 导入不能阻塞 UI 线程（用户 2026-12-01：「导入感觉好卡」）---
#
# 拷贝循环必须真的在后台（Task.Run）。早先是 async 方法里同步 File.Copy
# + 每 16 个 await Task.Yield()，那不是后台，拷一个大文件就硬卡。
if ($importService -notmatch 'Task\.Run\(\(\)\s*=>') {
    Add-Issue 'The copy loop must run inside Task.Run; a sync File.Copy loop on the UI thread freezes the window.'
}
# 检查的是**真正的调用行**（行首缩进后直接是它），不是注释里提到的那句说明。
if ($importService -match '(?m)^\s*await\s+Task\.Yield\(\)\s*;') {
    Add-Issue 'Task.Yield is not a substitute for running the copy on the thread pool.'
}
# 统计（枚举整棵树）同样不能在 UI 线程同步跑。
if ($importService -notmatch 'PrepareImportAsync[\s\S]{0,400}?Task\.Run') {
    Add-Issue 'PrepareImportAsync must enumerate on a background thread (big folders freeze the UI otherwise).'
}
if ($importService -match 'public SourceImportPlan PrepareImport\(') {
    Add-Issue 'Do not expose a synchronous PrepareImport — it invites calling it on the UI thread.'
}

# 防自嵌套：把目录拖进它自己的子目录会无限套娃。
if ($sourcePage -notmatch 'IsSourceDropIntoSelf') {
    Add-Issue 'Dropping a folder into its own subtree must be rejected.'
}

# --- 8. 层切换动画（用户 2026-12-01：「源文件页的入场动画全部没有，需要补上」）---
#
# 动画只属于**层的变化**：进文件夹（前进）、← 回第一层、↑ 回上一级（都是后退）。
# 改名/删除/导入这类原地重铺不该有动画 —— 那是刷新，不是换层。
if ($sourcePage -notmatch 'EnterSourceFolder[\s\S]{0,900}?PlayLayerSlide\(AssetBrowserHost, forward: true\)') {
    Add-Issue 'Entering a folder must play the forward layer slide.'
}
if ($sourcePage -notmatch 'LeaveSourceFolderOrPage[\s\S]{0,900}?PlayLayerSlide\(AssetBrowserHost, forward: false\)') {
    Add-Issue 'Returning to the partition root must play the backward layer slide.'
}
if ($browser -notmatch '_browsingSourceFiles[\s\S]{0,900}?PlayLayerSlide\(AssetBrowserHost, forward: false\)') {
    Add-Issue 'Going up one level in the source-file partition must play the backward slide.'
}
# 原地刷新不能带动画：改名/删除/导入之后都会调 FillSourceFileFolder，
# 那些是"刷新"不是"换层"。这里钉住**紧跟其后带 PlayLayerSlide 的只许是那两条导航路径**。
$refillWithSlide = [regex]::Matches($sourcePage, 'FillSourceFileFolder\(\);\s*\n\s*(?://[^\n]*\n\s*)?PlayLayerSlide').Count
if ($refillWithSlide -gt 2) {
    Add-Issue "Only the two navigation paths may slide after refilling; found $refillWithSlide (in-place refreshes must not animate)."
}

# 路径栏「导入」在源文件区要露出来。
if ($browser -notmatch '_browsingSourceFiles[\s\S]{0,200}?CanAcceptSourceImport') {
    Add-Issue 'UpdateAssetLibraryImportAvailability must show 导入 in the source-file partition.'
}
# 「导入」按钮：内嵌视图在显示时必须转给视图（那里才有落点和进度条），
# 旧路径只在视图没显示时兜底。两条都留着 —— 只写视图那一半的话，
# "已分离"状态下按按钮会静默无响应。
if ($browser -notmatch 'AssetLibraryPathBar_ImportRequested[\s\S]{0,600}?view\.PickAndImportAsync') {
    Add-Issue 'The 导入 button must forward to the embedded view when it is visible.'
}
if ($browser -notmatch 'AssetLibraryPathBar_ImportRequested[\s\S]{0,900}?PickAndImportSourceFilesAsync') {
    Add-Issue 'The 导入 button must still fall back to the source-file picker when the view is hidden.'
}

# 离开分区的开关收成了一个入口，四处各写一遍容易漏。
if ($sourcePage -notmatch 'private void LeaveSourceFilesPartition') {
    Add-Issue 'Leaving the partition must go through LeaveSourceFilesPartition().'
}
foreach ($name in @('MainWindow.Navigation.cs', 'MainWindow.ChapterBrowser.cs')) {
    if ((Read-Source $name) -notmatch 'LeaveSourceFilesPartition\(\)') {
        Add-Issue "$name must call LeaveSourceFilesPartition()."
    }
}

# --- 9. 卡片网格不许自带入场动画 ---
#
# 用户 2026-12-02：「页面进入的动画好像被叠了两份，默认应该只有左右横移的那个，
# 现在好像有上下（应该是 winui 默认的动画）」。
# GridView 默认给每一项挂 ItemContainerTransitions（新卡从下方淡入），
# 和整片横滑（PlayLayerSlide / PlayPageEntrance）叠在一起就是两份动画。
# 主窗口以前是逐个 GridView 手写关掉的，源文件视图那份网格漏了 ——
# 现在关在 Controls/AssetBrowser 的构造里，钉住它，别再漏第三次。
if ((Read-Source 'Controls/AssetBrowser.xaml.cs') -notmatch 'CardGrid\.ItemContainerTransitions = null') {
    Add-Issue 'AssetBrowser must null ItemContainerTransitions so cards do not animate on their own.'
}

# --- 10. 导入必须有进度反馈（用户 2026-12-03：「素材导入源文件时的进度条丢了」）---
#
# 拖入走的那条路必须在统计和拷贝两端都接上进度：
#   · 统计前先给一个"很快就不用显示"的宽限，超时了才把不确定进度条拉起来；
#   · 拷贝阶段要把 IProgress 传给 ImportAsync —— 不传的话进度永远是 0。
$viewPage = Read-Source 'Controls/SourceBrowserView.xaml.cs'
if ($viewPage -notmatch 'StatisticsGraceDelayMs') {
    Add-Issue 'Source import must give statistics a short grace period before showing progress.'
}
if ($viewPage -notmatch 'ImportAsync\(targetDirectory,\s*plan,\s*progress') {
    Add-Issue 'Source import must pass IProgress to ImportAsync, otherwise the bar never moves.'
}
if ($viewPage -notmatch 'ImportProgress\.Start') {
    Add-Issue 'The embedded view must drive its own progress panel; the main window one is not visible there.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Source files partition checks passed.'