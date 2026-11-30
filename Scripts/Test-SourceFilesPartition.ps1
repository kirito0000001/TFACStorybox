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
$paths = Read-Source 'Services\WorkspacePathUtility.cs'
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

# --- 2. 结构：7 大类 + 固定二层（设计 §9.2/§9.3）---
#
# 口径在 2026-11-30 三改：§8 是"复用素材的 10 个分类"，§9 定成
# 7 个固定大类 + 固定二层（立绘无二层）。这里校验新口径。
foreach ($category in @('图像与影像', '立绘', '音频', '界面与包装', '文档与设定', '工程与备份', '暂存')) {
    if ($sourcePage -notmatch [regex]::Escape($category)) {
        Add-Issue "源文件分区缺少固定大类：$category（设计 §9.2）"
    }
}
if ($sourcePage -notmatch '\(\s*"立绘",\s*\[\]\s*\)') {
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
if ($sourcePage -notmatch '"自动归档"') {
    Add-Issue '源文件分区需要「自动归档」目录（工具备份的替换前版本，设计 §9.7）。'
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
foreach ($check in @(
        @{ Name = 'MainWindow.Navigation.cs'; Pattern = 'ShowAssetLibraryPage[\s\S]{0,800}?_browsingSourceFiles = false' },
        @{ Name = 'MainWindow.ChapterBrowser.cs'; Pattern = '_browsingSourceFiles = false' })) {
    $text = Read-Source $check.Name
    if ($text -notmatch $check.Pattern) {
        Add-Issue "Leaving the source-file partition must reset the flag ($($check.Name))."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Source files partition checks passed.'
