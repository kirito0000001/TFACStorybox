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

# 3) 打开详情时**必须**收起 WorkbenchPage。
#
# 【口径在 2026-11-30 反过来了】原来是覆盖层（详情浮在列表上，不许藏列表）；
# 用户最后定的是整页替换：详情是 WorkbenchPage 的同级页，显示它就得把列表收起来。
# 【2026-12-05】整页可见性收进了 ShowShellPage：详情页和列表互斥这件事由
# MainWindow.PageShell.cs 那一份清单保证，这里钉"打开详情必须走 ShowShellPage(ProjectDetailPage, 导航项)"。
# 【2026-12-12】导航项成了必填参数：切页和拨左栏是同一件事。
if ($workbench -notmatch 'ShowShellPage\(ProjectDetailPage, WorkbenchNavItem\)') {
    Add-Issue 'ShowProjectDetailPage must switch pages through ShowShellPage(ProjectDetailPage, WorkbenchNavItem) (the overview is a full page, not an overlay).'
}

# 4) 关闭详情要走轻量路径。
if ($workbench -notmatch 'CloseProjectOverviewOverlay') {
    Add-Issue 'Closing the overlay must go through CloseProjectOverviewOverlay (not a full workbench reload).'
}
if ($workbench -notmatch 'ShowShellPage\(WorkbenchPage, WorkbenchNavItem\)') {
    Add-Issue 'CloseProjectOverviewOverlay must switch back through ShowShellPage(WorkbenchPage, WorkbenchNavItem).'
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

# 7) 详情页必须是 WorkbenchPage 的**同级页**，不许再嵌回列表里。
#
# 【2026-11-30 改结构】原来是覆盖层（嵌在 WorkbenchPage 里 + Grid.RowSpan=4）；
# 现在是整页，所以 RowSpan 不该再出现，而且它在 XAML 里的位置必须排在
# WorkbenchPage 之外。后者用「ProjectDetailPage 出现在 WorkbenchPage 名字之后」粗判。
if ($xaml -match 'x:Name="ProjectDetailPage"[\s\S]{0,400}?Grid\.RowSpan') {
    Add-Issue 'ProjectDetailPage must not set Grid.RowSpan any more (it is no longer nested inside WorkbenchPage).'
}

# 8) 打开详情时必须把**父级** WorkbenchPage 也打开（覆盖层时代的约束，已作废，见第 3 条）。
#
# 【这条是补出来的】从「整体设置」这类会收起 WorkbenchPage 的页面回来时，
# 父级还是 Collapsed 的话子元素根本不渲染 —— 整页空白。
$showDetailIndex = $workbench.IndexOf('private void ShowProjectDetailPage')
# 8) 返回列表时，由列表这一页播入场（动画只属于到达方；离开不播退场）。
$closeIndex = $workbench.IndexOf('private void CloseProjectOverviewOverlay')
if ($closeIndex -ge 0) {
    $closeBody = $workbench.Substring($closeIndex, [Math]::Min(1500, $workbench.Length - $closeIndex))
    if ($closeBody -notmatch 'PlayPageEntrance\(WorkbenchPage\)') {
        Add-Issue 'Returning to the project list must play PlayPageEntrance on WorkbenchPage (full-page switch).'
    }
    if ($closeBody -match 'PlayPageExit|PlayDetailExit') {
        Add-Issue 'Leaving a page must never play an exit animation — the whole app only animates the arriving page.'
    }
}

# 9) 详情页布局：左边大版图 + 右边经典信息栏，且**复用** SettingRowButton。
#
# 【用户 2026-11-30】「可以参考背景图的详情页，尽量少重新创造」。
# 背景图查看器那套是：PanelBorderStyle 画布 + 右栏 + SettingRowButton 行。
if ($xaml -notmatch 'x:Name="ProjectDetailCoverImage"') {
    Add-Issue 'The project overview needs a big cover on the left (Steam-style).'
}
if ($xaml -notmatch 'x:Name="ProjectDetailScrollViewer"[\s\S]{0,400}?Width="494"') {
    Add-Issue 'The right info column must be widened to 494 (user: +0.3x over 380).'
}
    foreach ($row in @(
        'ProjectDetailCodeRow', 'ProjectDetailNameRow', 'ProjectDetailLastEditedRow',
        'ProjectDetailCompletionRow', 'ProjectDetailStatusRow',
        'ProjectDetailIntroRow', 'ProjectDetailCreditsRow', 'ProjectDetailPlatformRow',
        'ProjectDetailTagsRow', 'ProjectDetailPlaytimeRow', 'ProjectDetailLanguagesRow',
        'ProjectDetailReleaseDateRow', 'ProjectDetailRatingRow', 'ProjectDetailPriceRow',
        'ProjectDetailLinksRow', 'ProjectDetailRequirementsRow',
        'ProjectDetailAssetSizeRow', 'ProjectDetailTotalSizeRow')) {
    if ($xaml -notmatch "x:Name=`"$row`"") {
        Add-Issue "Project overview is missing the info row $row (use controls:SettingRowButton)."
    }
}
if ($xaml -notmatch 'controls:SettingRowButton[\s\S]{0,200}?Label="英文代号"') {
    Add-Issue 'Info rows must reuse controls:SettingRowButton instead of hand-rolled label/value blocks.'
}
# 英文代号在第一个，中文代号第二（用户给的顺序）。
$codeIdx = $xaml.IndexOf('Label="英文代号"')
$nameIdx = $xaml.IndexOf('Label="中文代号"')
if ($codeIdx -lt 0 -or $nameIdx -lt 0 -or $codeIdx -gt $nameIdx) {
    Add-Issue 'Info row order must be 英文代号 then 中文代号.'
}

# --- 2026-11-30 第三轮：去掉顶栏/底栏，封面当返回，加长文本行与操作行 ---
if ($xaml -match 'x:Name="ProjectDetailCloseButton"') {
    Add-Issue 'The old top bar back button must stay deleted (the cover itself is the back button).'
}
if ($xaml -match 'x:Name="ProjectDetailTabTitleText"') {
    Add-Issue 'The old cyan project tab must stay deleted.'
}
if ($xaml -match 'x:Name="ProjectDetailNameTextBox"') {
    Add-Issue 'The old bottom edit bar must stay deleted.'
}
if ($xaml -match 'x:Name="ProjectDetailCoverTitleText"') {
    Add-Issue 'The caption under the cover must stay deleted (the name lives in the 中文代号 row).'
}
if ($xaml -notmatch 'x:Name="ProjectDetailCoverSurface"[\s\S]{0,300}?Tapped="ProjectDetailCoverSurface_Tapped"') {
    Add-Issue 'Tapping the cover must act as "back to the project list".'
}
# 项目介绍 / 制作人员 / 平台与发行信息：都是可点单行，点开弹窗编辑；
# 2026-12-21 起不再使用 Multiline（长文本收进弹窗，行上单行省略 + 悬停看全）。
foreach ($row in @(
        'ProjectDetailIntroRow', 'ProjectDetailCreditsRow', 'ProjectDetailPlatformRow',
        'ProjectDetailTagsRow', 'ProjectDetailPlaytimeRow', 'ProjectDetailLanguagesRow',
        'ProjectDetailReleaseDateRow', 'ProjectDetailRatingRow', 'ProjectDetailPriceRow',
        'ProjectDetailLinksRow', 'ProjectDetailRequirementsRow')) {
    if ($xaml -notmatch "x:Name=`"$row`"[\s\S]{0,300}?Click=`"$($row)_Click`"") {
        Add-Issue "$row must be a clickable SettingRowButton with Click=`"$($row)_Click`"."
    }
}
foreach ($row in @(
        'ProjectDetailIntroRow', 'ProjectDetailCreditsRow', 'ProjectDetailPlatformRow',
        'ProjectDetailTagsRow', 'ProjectDetailPlaytimeRow', 'ProjectDetailLanguagesRow',
        'ProjectDetailReleaseDateRow', 'ProjectDetailRatingRow', 'ProjectDetailPriceRow',
        'ProjectDetailLinksRow', 'ProjectDetailRequirementsRow')) {
    if ($xaml -match "x:Name=`"$row`"[^>]*?IsReadOnly=`"True`"") {
        Add-Issue "$row must not be read-only."
    }
}
if ($xaml -notmatch 'Text="发行信息"') {
    Add-Issue 'The project overview must contain the 发行信息 section.'
}
if ($workbench -notmatch 'UpdateProjectDetailReleaseRows\(project\)') {
    Add-Issue 'ShowProjectDetailPage must load the release info rows through UpdateProjectDetailReleaseRows(project).'
}
$handlerSources = @(
    Read-Source 'MainWindow.ProjectIntro.cs'
    Read-Source 'MainWindow.ProjectCredits.cs'
    Read-Source 'MainWindow.ProjectPlatform.cs'
    Read-Source 'MainWindow.ProjectRelease.cs'
    Read-Source 'MainWindow.ProjectReleaseDetails.cs'
) -join "`n"
foreach ($row in @(
        'ProjectDetailIntroRow', 'ProjectDetailCreditsRow', 'ProjectDetailPlatformRow',
        'ProjectDetailTagsRow', 'ProjectDetailPlaytimeRow', 'ProjectDetailLanguagesRow',
        'ProjectDetailReleaseDateRow', 'ProjectDetailRatingRow', 'ProjectDetailPriceRow',
        'ProjectDetailLinksRow', 'ProjectDetailRequirementsRow')) {
    $handler = "$($row)_Click"
    if ($handlerSources -notmatch "private\s+async\s+void\s+$handler\s*\(") {
        Add-Issue "The click handler $handler is missing."
    }
}
if ($xaml -notmatch 'x:Name="ProjectDetailChangeCoverRow"') {
    Add-Issue 'The 操作 card must offer "更换项目头图".'
}
if ($xaml -notmatch 'x:Name="ProjectDetailChangeIconRow"') {
    Add-Issue 'The 操作 card must offer "更换项目 ICON".'
}
if ($xaml -notmatch 'x:Name="ProjectDetailExportRow"') {
    Add-Issue 'The 操作 card must offer "导出项目".'
}

# --- 危险操作行（2026-11-30 用户：删除项目要有红色染色）---
if ($xaml -notmatch 'x:Name="ProjectDetailDeleteRow"') {
    Add-Issue 'The 操作 card must offer "删除项目".'
}
if ($xaml -notmatch 'x:Name="ProjectDetailDeleteRow"[\s\S]{0,400}?IsDestructive="True"') {
    Add-Issue 'The delete row must be marked IsDestructive so it renders in the critical colour.'
}
if ($workbench -notmatch 'ProjectDetailDeleteRow_Click') {
    Add-Issue 'The delete row needs a click handler.'
}
# 删完必须退回列表，否则详情页会对着一个已经不存在的文件夹干活。
$deleteIndex = $workbench.IndexOf('private async void ProjectDetailDeleteRow_Click')
if ($deleteIndex -ge 0) {
    $deleteBody = $workbench.Substring($deleteIndex, [Math]::Min(1500, $workbench.Length - $deleteIndex))
    if ($deleteBody -notmatch 'CloseProjectOverviewOverlay\(\)') {
        Add-Issue 'Deleting the current project must return to the project list (the folder is gone).'
    }
}

# --- 导出：必须走勾选树，并且记住上次的勾选（用户 2026-11-30） ---
$packageService = Read-Source 'Services\PackageSelectionService.cs'
if ($packageService -notmatch 'ReadCheckedKeys' -or $packageService -notmatch 'WriteCheckedKeys') {
    Add-Issue 'Package selection must be remembered per project (last checked keys).'
}
if ($packageService -notmatch 'WorkspacePackageManifest\.FileName') {
    Add-Issue 'The exported package must carry package-manifest.json (the import side reads it to identify the package).'
}
if ($workbench -notmatch 'ExportProjectWithSelectionAsync') {
    Add-Issue 'Export must go through the selection tree (ExportProjectWithSelectionAsync).'
}

# --- 导入：识别 → 勾选 → 替换/合并，且**先写后删**（用户 2026-11-30） ---
if ($xaml -notmatch 'x:Name="ProjectDetailImportRow"') {
    Add-Issue 'The 操作 card must offer "导入项目".'
}
$importService = Read-Source 'Services\ProjectPackageImportService.cs'
if ($importService -notmatch 'ProjectPackageInspection Inspect') {
    Add-Issue 'Import must inspect the package first (manifest + grouped entries).'
}
if ($importService -notmatch 'ReplaceMode|replaceMode') {
    Add-Issue 'Import must support the replace/merge switch.'
}
# 关键安全顺序：写入必须排在删除之前。用户明确「等到完全替换完成才会删除其他的」。
#
# 【别锚在提示文案上】原来这里找的是 "正在写入…"，后来文案改成「正在比对并写入…」，
# 断言就假失败了。改成看代码结构：事务写入必须在 DeleteFilesOutsidePackage 之前。
$writeIdx = $importService.IndexOf('transaction.WriteFile(file, targetFile')
$deleteIdx = $importService.IndexOf('DeleteFilesOutsidePackage(projectPath')
if ($writeIdx -lt 0 -or $deleteIdx -lt 0) {
    Add-Issue 'Import must write the package content first and delete leftovers afterwards (through ImportFileTransaction).'
}
elseif ($deleteIdx -lt $writeIdx) {
    Add-Issue 'Import must NOT delete before writing — an interrupted replace would leave the project gutted.'
}
if ($importService -notmatch 'transaction\.Rollback\(\)') {
    Add-Issue 'Import failure must roll back files already written in this attempt.'
}
if ($importService -match 'DeleteFilesUnderScope') {
    Add-Issue 'The old "delete first" helper must stay deleted.'
}
if ($importService -notmatch '没有删除任何文件') {
    Add-Issue 'Verification failure must abort without deleting anything.'
}

# 10) 打开详情页不许同步扫盘 / 同步读全项目文本（用户报的卡顿根因）。
$workbench = Read-Source 'MainWindow.Workbench.cs'
$showIdx = $workbench.IndexOf('private void ShowProjectDetailPage')
if ($showIdx -ge 0) {
    $showBody = $workbench.Substring($showIdx, [Math]::Min(6000, $workbench.Length - $showIdx))
    foreach ($slow in @('LoadProjectTextPanels', 'CountProjectStoryCharacters', 'CountDirectoryBytes\(')) {
        if ($showBody -match $slow) {
            Add-Issue "ShowProjectDetailPage must not do slow work synchronously (found $slow)."
        }
    }
    if ($showBody -notmatch 'StartProjectDetailSizeStats') {
        Add-Issue 'Size stats must be kicked off asynchronously.'
    }
}
if ($workbench -match 'private void LoadProjectTextPanels') {
    Add-Issue 'LoadProjectTextPanels must stay deleted from the detail path (it read every chapter on every open).'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Project overview overlay checks passed.'
