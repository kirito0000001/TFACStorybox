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
$story = Read-Source 'MainWindow.Story.cs'
$chapterBrowser = Read-Source 'MainWindow.ChapterBrowser.cs'
$browser = Read-Source 'MainWindow.AssetLibrary.Browser.cs'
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
    $viewState -notmatch 'SourceFolderPath' -or
    $viewState -notmatch 'AssetLayers') {
    Add-Issue 'ProjectViewState must cover story/voice/localization chapters, the asset layer stack, and the source-file folder.'
}
# 分类位置不单独存字段：它跟着 AssetLayers 里的 CategoryItems 层走。
# 两个字段描述同一件事就会出现"栈说在根、key 说在分类"的分裂（2026-12-05 的 bug）。
# 只看属性声明，不看注释 —— 注释里提到这段历史是应该的。
if ($viewState -match 'public\s+string\?\s+AssetCategoryKey') {
    Add-Issue 'ProjectViewState must not keep a separate AssetCategoryKey; the layer stack is the single source of truth.'
}
# 源文件分区也要记住停在哪一层（用户 2026-12-03：「各个页面的记录功能又丢了」）。
# 光有字段不够 —— 必须有人写、有人读，否则等同于没有。
if ((Read-Source 'MainWindow.SourceFiles.cs') -notmatch 'state\.SourceFolderPath = ') {
    Add-Issue 'The source-file partition must persist its current folder.'
}
if ((Read-Source 'MainWindow.SourceFiles.cs') -notmatch 'ReadProjectViewState\(\)\.SourceFolderPath') {
    Add-Issue 'The source-file partition must restore its last folder on entry.'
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
#
# 【2026-12-01 语义修正】记的是「停在哪一层」，不是「哪一章」（用户明确：
# 「我返回章节选择页然后再去其他分区，回来后就应该是章节选择页，
#   如果我离开的时候是详情页，那么回来也是详情页」）。
# 所以断言从"有没有恢复章节"改成"有没有按层判断"——
# 只按章节判会导致停在章节选择页的人点左栏被送进详情。
if ($gate -notmatch 'state\.StoryInDetail') {
    Add-Issue 'The story entry must check StoryInDetail: memory is about the LAYER, not just the chapter.'
}
if ($gate -notmatch 'state\.VoiceInDetail' -or $gate -notmatch 'state\.LocalizationInDetail') {
    Add-Issue 'The voice/localization entries must check their InDetail flags as well.'
}
# 进详情要把层标志立起来，回分区首页要放倒 —— 两边都缺一不可。
if ($story -notmatch 'state\.StoryInDetail = true') {
    Add-Issue 'Opening the story editor must set StoryInDetail.'
}
if ($chapterBrowser -notmatch 'state\.StoryInDetail = false') {
    Add-Issue 'Showing the chapter browser must reset StoryInDetail (otherwise you never get back to it).'
}
if ($browser -notmatch 'AssetLibraryLayerKind\.CategoryItems, CategoryKey: key') {
    Add-Issue 'Opening an asset category must push the CategoryItems layer (that push is what remembers the location).'
}
if ($navigation -notmatch 'RestoreAssetLocationAsync') {
    Add-Issue 'The asset entry must restore the remembered location (whole layer stack, not just the category).'
}
# 恢复要真的用上层的记录：读栈 + 逐层还原，两个都得在。
if ((Read-Source 'MainWindow.AssetLibrary.Browser.cs') -notmatch 'ResolveAssetLayers\(state\.AssetLayers\)') {
    Add-Issue 'Restoring the asset location must resolve the saved layer stack.'
}
# 分类 key 仍要校验（分类可能被改名/删掉），但校验的是**栈里的那一层**，不是另一个字段。
if ($browser -notmatch 'IsKnownAssetCategoryKey\(key\)') {
    Add-Issue 'Resolving the layer stack must validate the category key (categories can be renamed or removed).'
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
