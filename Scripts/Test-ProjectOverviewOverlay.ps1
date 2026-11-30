$ErrorActionPreference = 'Stop'

# 第一分区：项目卡列表 + 覆盖式详情（项目自包含改造 · 第 5 步）
#
# 只做静态断言，不构建：
#   · 详情必须是**覆盖层**：它嵌在 WorkbenchPage 里，不另开一页
#   · 打开详情时不能把列表藏掉（藏了就退化成切页，失去覆盖式的意义）
#   · 关闭详情要走轻量路径，不能重载整个工作台
#   · 只能有一个 ProjectDetailPage（搬动时最容易犯的错）
#
# 起因：用户 2026-11-30「你看一下参考项目吧，第一分区只有项目卡，
#       点开了会显示细节」，参考的是 CrossingVoidZDTool 的 CharacterDeskPage。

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
$workbench = Read-Source 'MainWindow.Workbench.cs'

# 1) 只能有一个 ProjectDetailPage。
$detailCount = ([regex]::Matches($xaml, 'x:Name="ProjectDetailPage"')).Count
if ($detailCount -ne 1) {
    Add-Issue "There must be exactly one ProjectDetailPage (found $detailCount)."
}

# 2) 覆盖层必须嵌在 WorkbenchPage 里 —— 判据：ProjectDetailPage 出现在
#    WorkbenchPage 开始之后、且在同一缩进层级收尾。
$workbenchIndex = $xaml.IndexOf('x:Name="WorkbenchPage"')
$detailIndex = $xaml.IndexOf('x:Name="ProjectDetailPage"')
if ($workbenchIndex -lt 0 -or $detailIndex -lt 0) {
    Add-Issue 'WorkbenchPage and ProjectDetailPage must both exist.'
} elseif ($detailIndex -lt $workbenchIndex) {
    Add-Issue 'ProjectDetailPage must be nested inside WorkbenchPage (overlay, not a sibling page).'
}

# 3) 打开详情时不许把 WorkbenchPage 藏掉。
$showBody = $workbench
if ($showBody -match 'WorkbenchPage\.Visibility\s*=\s*Visibility\.Collapsed;\s*\r?\n\s*ProjectDetailPage\.Visibility\s*=\s*Visibility\.Visible') {
    Add-Issue 'Opening the project overview must not hide the project list (that turns the overlay back into page switching).'
}

# 4) 关闭详情要走轻量路径。
if ($workbench -notmatch 'CloseProjectOverviewOverlay') {
    Add-Issue 'Closing the overlay must go through CloseProjectOverviewOverlay (not a full workbench reload).'
}
if ($workbench -notmatch 'ProjectDetailPage\.Visibility\s*=\s*Visibility\.Collapsed') {
    Add-Issue 'CloseProjectOverviewOverlay must collapse the overlay.'
}

# 5) 关掉覆盖层要把左栏重新锁上。
#
# 【这条改回来了】2026-11-30 第一轮我按"看一眼列表不算放弃项目"取消了锁，
# 用户第二轮明确：「回到首页时，下方的锁没了」—— 要锁。
# 和"点分区1 不该丢项目"不冲突：分区1 现在直接显示项目概览，不回列表。
$closeIndex = $workbench.IndexOf('private void CloseProjectOverviewOverlay')
if ($closeIndex -ge 0) {
    $closeBody = $workbench.Substring($closeIndex, [Math]::Min(1200, $workbench.Length - $closeIndex))
    if ($closeBody -notmatch 'SetNavigationHasProject\(false\)') {
        Add-Issue 'Returning to the project list must lock the navigation again.'
    }
}

# 6) 覆盖层要有底，**而且必须是不透明的**。
#
# 【这条是踩出来的】原来用 LayerFillColorDefaultBrush —— 那是 WinUI 的半透明层色
# （给"浮在内容上的卡片层"用的），于是下面的项目卡直接透上来，
# 和「项目数据」面板叠在一起（2026-11-30 用户截图）。
if ($xaml -notmatch 'x:Name="ProjectDetailPage"[\s\S]{0,400}?Background=') {
    Add-Issue 'The project overview overlay needs a Background so the list underneath does not show through.'
}
if ($xaml -match 'x:Name="ProjectDetailPage"[\s\S]{0,400}?LayerFillColorDefaultBrush') {
    Add-Issue 'The project overview overlay must use an opaque brush (LayerFillColorDefaultBrush is translucent — the cards behind bleed through).'
}
if ($xaml -notmatch 'x:Name="ProjectDetailPage"[\s\S]{0,400}?SolidBackgroundFillColorBaseBrush') {
    Add-Issue 'The project overview overlay should use SolidBackgroundFillColorBaseBrush (opaque, matches the window background).'
}

# 7) 覆盖层必须铺满整页。
#
# 【这条是补出来的】ProjectDetailPage 嵌在 WorkbenchPage（4 行）里，
# 不写 Grid.RowSpan 就只占第 0 行（标题行的高度），内容会被压成一条。
if ($xaml -notmatch 'x:Name="ProjectDetailPage"[\s\S]{0,400}?Grid\.RowSpan="4"') {
    Add-Issue 'ProjectDetailPage must set Grid.RowSpan="4" (it is nested inside WorkbenchPage which has 4 rows).'
}

# 8) 打开详情时必须把**父级** WorkbenchPage 也打开。
#
# 【这条是补出来的】从「整体设置」这类会收起 WorkbenchPage 的页面回来时，
# 父级还是 Collapsed 的话子元素根本不渲染 —— 整页空白。
$showDetailIndex = $workbench.IndexOf('private void ShowProjectDetailPage')
if ($showDetailIndex -ge 0) {
    $showDetailBody = $workbench.Substring($showDetailIndex, [Math]::Min(4000, $workbench.Length - $showDetailIndex))
    if ($showDetailBody -notmatch 'WorkbenchPage\.Visibility\s*=\s*Visibility\.Visible') {
        Add-Issue 'ShowProjectDetailPage must make WorkbenchPage visible (the overlay is its child; a collapsed parent renders nothing).'
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Project overview overlay checks passed.'
