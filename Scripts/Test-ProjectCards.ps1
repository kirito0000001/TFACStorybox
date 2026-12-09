$ErrorActionPreference = 'Stop'

# 首页项目卡（2026-11-30 用户要求）
#
#   · 旧的卡片样式删除，用新的卡片样式（CardShell）
#   · 卡面上**只显示项目名称**
#   · 普通分辨率下一行放下三个
#
# 这三条都很容易在后续 UI 迭代里悄悄退回去，所以钉在这里。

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

$workbench = Read-Source 'MainWindow.Workbench.cs'

# 1) 项目卡必须走 CardShell（新样式），不能再是 GridViewItem。
$projectCardIndex = $workbench.IndexOf('private Button CreateProjectCard(ProjectInfo project, double cardWidth)')
if ($projectCardIndex -lt 0) {
    Add-Issue 'CreateProjectCard must return a CardShell Button (the new card style).'
}
else {
    $body = $workbench.Substring($projectCardIndex, [Math]::Min(4000, $workbench.Length - $projectCardIndex))
    if ($body -notmatch 'CardShell\.CreateCardShell') {
        Add-Issue 'The project card must use CardShell.CreateCardShell (same visual language as the asset pages).'
    }

    # 2) 卡面只显示项目名：代号 / 素材库名 / 上次打开时间都不许再上卡面。
    foreach ($forbidden in @('\$"\{project\.Code\}[^"]*素材库', '上次打开时间 \{project\.LastEditedAt', 'project\.AssetLibraryName')) {
        if ($body -match $forbidden) {
            Add-Issue "The project card must show the project name only (found a forbidden field: $forbidden)."
        }
    }

    if ($body -notmatch 'CreateCenteredCardTitle\(project\.Name\)' -and
        $body -notmatch 'CardShell\.CreateTitle\(project\.Name') {
        Add-Issue 'The project card caption must be the project name.'
    }
}

# 3) 旧的项目卡工厂必须已经不在了。
if ($workbench -match 'private GridViewItem CreateProjectCard') {
    Add-Issue 'The old GridViewItem-based project card must stay deleted.'
}

# 4) 一行三个。
if ($workbench -notmatch 'ProjectCardColumns\s*=\s*3') {
    Add-Issue 'Project cards must target three per row (user 2026-11-30).'
}
if ($workbench -notmatch 'ComputeProjectCardWidth') {
    Add-Issue 'The project card width must be computed from the available width (not hard coded).'
}

# 5) 新建卡也要跟项目卡同尺寸，否则同一张网格里两种尺寸并排很怪。
if ($workbench -notmatch 'CreateProjectAddCard') {
    Add-Issue 'The "new project" card must use the same CardShell sizing as project cards.'
}

# 6) 窗口宽度变化要重排。
if ($workbench -notmatch 'ProjectsScrollViewer_SizeChanged') {
    Add-Issue 'Project cards must reflow when the window width changes.'
}

# --- 2026-11-30 第二轮：排版 ---
$xamlPage = Read-Source 'MainWindow.xaml'

# 7) 页名是「项目选取」，不再是「项目工作台」。
if ($xamlPage -notmatch 'Text="项目选取"') {
    Add-Issue 'The workbench page title must read 「项目选取」.'
}
if ($xamlPage -match 'Text="项目工作台"') {
    Add-Issue 'The old 「项目工作台」 title must be gone.'
}

# 8) 页头那句说明与右上角新建按钮都删掉（网格里已有「新建项目」卡）。
if ($xamlPage -match '项目会关联一个素材库，故事填表时从该素材库读取索引。') {
    Add-Issue 'The page-header description line must stay deleted.'
}
if ($xamlPage -match 'ShowCreateProjectPageButton_Click') {
    Add-Issue 'The page-header "+" button must stay deleted (the grid already has a 新建/导入项目 card).'
}

# 9) 项目名居中。
if ($workbench -notmatch 'CreateCenteredCardTitle') {
    Add-Issue 'The project name under the cover must be centered.'
}
if ($workbench -notmatch 'TextAlignment = TextAlignment\.Center') {
    Add-Issue 'The card title must actually set TextAlignment.Center.'
}

# 10) 「新建/导入项目」要够大且居中。
if ($workbench -notmatch 'Glyph = "\\uE710"') {
    Add-Issue 'The add card should use a FontIcon glyph so the plus can be sized up (SymbolIcon has no font size).'
}
if ($workbench -notmatch 'HorizontalContentAlignment = HorizontalAlignment\.Center') {
    Add-Issue 'The add card content must be centered (CardButtonStyle defaults to left).'
}


# --- 2026-12-09：新建/导入项目 ---
# 卡片改名；点一下直接建空项目、进详情、再问要不要导入；旧的新建页整个删掉。
if ($workbench -notmatch 'Text = "新建/导入项目"') {
    Add-Issue 'The add card caption must read 「新建/导入项目」.'
}
if ($workbench -notmatch 'CreateProjectFromAddCardAsync') {
    Add-Issue 'The add card must create the project immediately (CreateProjectFromAddCardAsync).'
}
if ($workbench -notmatch 'BuildTimestampProjectName') {
    Add-Issue 'Auto-created projects must be named with a timestamp.'
}
if ($workbench -match 'ShowCreateProjectPage\(' -or $xamlPage -match 'x:Name="CreateProjectPage"') {
    Add-Issue 'The old 新建项目 form page must be gone.'
}

# 项目卡右键只留「打开文件夹 / 删除」：重命名搬到详情页，素材库绑定与备份还原都退役。
if ($body.Contains('CreateMenuItem("重命名"')) {
    Add-Issue 'The project card must not offer 重命名 any more (it lives on the detail page).'
}
if ($body.Contains('CreateMenuItem("更改目标素材库"')) {
    Add-Issue 'The project card must not offer 更改目标素材库 (the binding is retired).'
}
if ($body.Contains('CreateMenuItem("备份"') -or $body.Contains('CreateMenuItem("还原"')) {
    Add-Issue 'The project card must not offer 备份/还原 any more.'
}
if (-not $body.Contains('CreateMenuItem("打开文件夹"') -or -not $body.Contains('CreateMenuItem("删除"')) {
    Add-Issue 'The project card menu must keep 打开文件夹 and 删除.'
}

# 详情页要有重命名行。
if ($xamlPage -notmatch 'x:Name="ProjectDetailRenameRow"') {
    Add-Issue 'The project detail page must offer 重命名项目.'
}
if ($workbench -notmatch 'ProjectDetailRenameRow_Click') {
    Add-Issue 'The detail rename row needs a click handler.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Project card checks passed.'
