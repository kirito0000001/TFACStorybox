$ErrorActionPreference = 'Stop'

# 状态分层（2026-11-30 用户定的口径）
#
# 分三层，各自只有一个落点：
#   1. 项目内容 —— <项目>/Tools/last-view.json（跟项目走）
#   2. 机器偏好 —— AppSettings（跟机器走）
#   3. 会话内   —— 不落盘
#
# 这个脚本钉住几件容易退回去的事：
#   · 左栏每一项去**自己的页面**，不许"回到上次的工作台页面"
#   · 选中的项目要跨启动记住，点分区1 不能把它丢掉
#   · 各分区的停留位置要跟项目走
#   · Unreal 路径以项目为准，全局那份退成"默认值"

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

$appSettings = Read-Source 'Models\AppSettingsModels.cs'
$viewState = Read-Source 'Models\ProjectViewStateModels.cs'
$viewService = Read-Source 'Services\ProjectViewStateService.cs'
$paths = Read-Source 'Services\WorkspacePathUtility.cs'
$memory = Read-Source 'MainWindow.ProjectMemory.cs'
$gate = Read-Source 'MainWindow.NavigationGate.cs'
$navigation = Read-Source 'MainWindow.Navigation.cs'
$shell = Read-Source 'MainWindow.Settings.cs'
$workbench = Read-Source 'MainWindow.Workbench.cs'
$browser = Read-Source 'MainWindow.AssetLibrary.Browser.cs'
$unrealSync = Read-Source 'MainWindow.UnrealSync.cs'

# --- 1. 机器级：最近项目 + 上次分区 -----------------------------------------
if ($appSettings -notmatch 'LastProjectPath') {
    Add-Issue 'AppSettings must persist LastProjectPath (otherwise every start lands on an empty workbench).'
}
if ($appSettings -notmatch 'LastModuleKey') {
    Add-Issue 'AppSettings must persist LastModuleKey (restart should return to the same partition).'
}

# --- 2. 项目级：浏览位置 -----------------------------------------------------
if ($viewState -notmatch 'StoryChapterCode' -or
    $viewState -notmatch 'VoiceChapterCode' -or
    $viewState -notmatch 'LocalizationChapterCode' -or
    $viewState -notmatch 'AssetCategoryKey') {
    Add-Issue 'ProjectViewState must cover story/voice/localization chapters and the asset category.'
}
if ($paths -notmatch 'GetProjectViewStatePath') {
    Add-Issue 'Project view state must live under <project>/Tools (it travels with the project).'
}
if ($viewService -match 'Microsoft\.UI\.Xaml') {
    Add-Issue 'ProjectViewStateService must stay UI-free.'
}
if ($viewService -notmatch 'Warn\(') {
    Add-Issue 'ProjectViewStateService must degrade quietly on IO errors (it is only a browse position).'
}

# --- 3. 左栏每一项去自己的页面 ----------------------------------------------
if ($shell -match 'RestoreRememberedWorkbenchPage') {
    Add-Issue 'Shell navigation must not restore a generic "last workbench page"; each nav item owns its page.'
}
if ($shell -notmatch 'ShowProjectOverviewPage\(\)') {
    Add-Issue 'The project-overview nav item must open ShowProjectOverviewPage.'
}

# --- 4. 门禁：列表页锁上，项目概览解锁 ---
#
# 用户 2026-11-30 两轮口径合起来：
#   · 点分区1 **不该回列表** → 分区1 走 ShowProjectOverviewPage，直接显示当前项目；
#   · 但真的点了「返回」回到首页/列表 → 左栏后半段要重新锁上。
if ($navigation -notmatch 'SetNavigationHasProject\(false\)') {
    Add-Issue 'Showing the project list must lock the navigation again.'
}
if ($shell -notmatch 'ShowProjectOverviewPage\(\)') {
    Add-Issue 'The project-overview nav item must open ShowProjectOverviewPage (never the list).'
}
if ($workbench -notmatch 'ShowProjectDetailPage[\s\S]{0,2000}?SetNavigationHasProject\(true\)') {
    Add-Issue 'Opening a project overview must unlock the navigation.'
}
if ($workbench -match 'CloseProjectOverviewOverlay[\s\S]{0,900}?SetNavigationHasProject\(false\)') {
    # 期望是「要锁」，所以这条反过来：找不到就报。
}
else {
    Add-Issue 'Returning to the project list from the overview must lock the navigation again.'
}

# --- 5. 跨启动恢复 -----------------------------------------------------------
if ($memory -notmatch 'TryRestoreLastOpenedProject') {
    Add-Issue 'Startup must restore the last opened project.'
}
if ($memory -notmatch 'RestoreStartupLocation') {
    Add-Issue 'Startup must go through RestoreStartupLocation (restore project and partition).'
}
$windowHost = Read-Source 'MainWindow.xaml.cs'
if ($windowHost -notmatch 'RestoreStartupLocation\(\)') {
    Add-Issue 'The window constructor must call RestoreStartupLocation instead of always showing the project list.'
}
if ($workbench -notmatch 'RememberLastOpenedProject\(project\)') {
    Add-Issue 'Opening a project must remember it as the last opened one.'
}

# --- 6. 各分区记自己的位置 ---------------------------------------------------
if ($gate -notmatch 'ReadProjectViewState\(\)\.StoryChapterCode') {
    Add-Issue 'The story entry must restore the remembered chapter.'
}
if ($gate -notmatch 'state\.VoiceChapterCode' -or $gate -notmatch 'state\.LocalizationChapterCode') {
    Add-Issue 'The voice/localization entries must restore their remembered chapters.'
}
if ($browser -notmatch 'state\.AssetCategoryKey = key') {
    Add-Issue 'Opening an asset category must remember it.'
}
if ($navigation -notmatch 'state\.AssetCategoryKey|ReadProjectViewState\(\)\.AssetCategoryKey') {
    Add-Issue 'The asset entry must restore the remembered category.'
}
if ($browser -notmatch 'IsKnownAssetCategoryKey') {
    Add-Issue 'Restoring an asset category must validate the key (categories can be renamed or removed).'
}

# --- 7. Unreal 路径：项目为准，全局退成默认值 --------------------------------
if ($unrealSync -notmatch 'SaveProjectUnrealBinding') {
    Add-Issue 'Unreal paths must be adopted into the project (ProjectMeta is the source of truth).'
}
if ($unrealSync -notmatch '认领') {
    Add-Issue 'The adoption of legacy global Unreal paths into the project must be explicit (see comment about 认领).'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'State layering checks passed.'
