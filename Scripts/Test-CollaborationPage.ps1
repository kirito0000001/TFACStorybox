$ErrorActionPreference = 'Stop'

# 左栏「协作」分区（用户 2026-12-09：给左分区新建一个 git 区）
#
# 只做静态断言，不构建：
#   · 模块清单 / 左栏 XAML / 门禁登记 / 导航分支 / 整页清单 五处必须对齐；
#   · 协作页只读本机仓库状态 —— 探测代码里不许出现任何写盘 API；
#   · 设计文档必须在仓库里，页面上的指路不能指到空气。
#
# 起因：用户要求「支持项目的推送、合作制作流程、PR、更新」，
# 第一步先把左栏的位置和状态口径定下来，别一上来就接一堆 git 逻辑。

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

$modules = Read-Source 'Models/ToolboxModuleModels.cs'
$catalog = Read-Source 'ViewModels/ApplicationViewModel.cs'
$gate = Read-Source 'MainWindow.NavigationGate.cs'
$shell = Read-Source 'MainWindow.Settings.cs'
$pageShell = Read-Source 'MainWindow.PageShell.cs'
$page = Read-Source 'MainWindow.Collaboration.cs'
$probe = Read-Source 'Services/GitRepositoryProbe.cs'
$model = Read-Source 'Models/GitCollaborationModels.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 模块键与分组都要有 Collaboration，否则导航分支没有可比的枚举值。
if ($modules -notmatch 'enum ToolboxModuleKey[\s\S]*?\bCollaboration,') {
    Add-Issue 'ToolboxModuleKey must declare Collaboration.'
}
if ($modules -notmatch 'enum ToolboxModuleGroup[\s\S]*?\bCollaboration,') {
    Add-Issue 'ToolboxModuleGroup must declare Collaboration (the left rail needs a group).'
}

# 2) 模块清单：Tag 用 Git（用户口径是「git 区」），显示名用「协作」。
if (-not $catalog.Contains('ToolboxModuleKey.Collaboration, "Git", "协作"')) {
    Add-Issue 'ApplicationViewModel must register Collaboration with Tag "Git" and name "协作".'
}
if (-not $catalog.Contains('Group = ToolboxModuleGroup.Collaboration')) {
    Add-Issue 'The Collaboration module must sit in ToolboxModuleGroup.Collaboration.'
}

# 协作要项目才能进：条目里不许写 RequiresProject = false。
$start = $catalog.IndexOf('ToolboxModuleKey.Collaboration,')
if ($start -ge 0) {
    # 切到下一个模块条目为止，别把后面 Toolbox 的 RequiresProject = false 算进来。
    $next = $catalog.IndexOf('new(ToolboxModuleKey.', $start + 1)
    $entryLength = if ($next -gt $start) { $next - $start } else { $catalog.Length - $start }
    $slice = $catalog.Substring($start, $entryLength)
    if ($slice -match 'RequiresProject = false') {
        Add-Issue 'Collaboration must require a project (do not set RequiresProject = false).'
    }
}

# 3) 左栏 XAML：项、Tag、图标、位置。
if (-not $xaml.Contains('x:Name="CollaborationNavItem"')) {
    Add-Issue 'MainWindow.xaml must declare CollaborationNavItem.'
}
if ($xaml -notmatch 'x:Name="CollaborationNavItem"[\s\S]{0,200}?Tag="Git"') {
    Add-Issue 'CollaborationNavItem must carry Tag="Git" (the gate looks items up by tag).'
}
if ($xaml -notmatch 'x:Name="CollaborationNavItem"[\s\S]{0,300}?SymbolIcon Symbol="People"') {
    Add-Issue 'CollaborationNavItem must use a valid Symbol icon (People).'
}

$unrealIndex = $xaml.IndexOf('x:Name="UnrealSyncNavItem"')
$collaborationIndex = $xaml.IndexOf('x:Name="CollaborationNavItem"')
$menuEnd = $xaml.IndexOf('</NavigationView.MenuItems>')
if ($collaborationIndex -lt 0 -or $menuEnd -lt 0 -or $collaborationIndex -gt $menuEnd) {
    Add-Issue 'CollaborationNavItem must live inside NavigationView.MenuItems.'
}
if ($unrealIndex -lt 0 -or $collaborationIndex -lt $unrealIndex) {
    Add-Issue 'CollaborationNavItem must come after the integration group (UnrealSync).'
}

# 4) 门禁登记：Tag -> 控件，少了它「没选项目时禁用」不会生效。
if (-not $gate.Contains('AddNavigationItem("Git", CollaborationNavItem)')) {
    Add-Issue 'RegisterNavigationItems must add the "Git" tag for CollaborationNavItem.'
}

# 5) 导航分支：先过门禁，再进页面。
if (-not $shell.Contains('ToolboxModuleKey.Collaboration')) {
    Add-Issue 'ShellNavigation_SelectionChanged must handle ToolboxModuleKey.Collaboration.'
}
if (-not $shell.Contains('ShowCollaborationPage()')) {
    Add-Issue 'The collaboration branch must call ShowCollaborationPage().'
}

# 6) 整页清单 + XAML 宿主。
if (-not $pageShell.Contains('CollaborationPage')) {
    Add-Issue 'GetShellPages must list CollaborationPage (visibility has exactly one owner).'
}
if (-not $xaml.Contains('x:Name="CollaborationPage"')) {
    Add-Issue 'MainWindow.xaml must declare the CollaborationPage host.'
}

# 7) 页面实现：切页、拨左栏、探测。
if (-not $page.Contains('ShowShellPage(CollaborationPage)')) {
    Add-Issue 'ShowCollaborationPage must switch through ShowShellPage.'
}
if (-not $page.Contains('SelectShellNavigationItem(CollaborationNavItem)')) {
    Add-Issue 'ShowCollaborationPage must move the left rail selection to the collaboration item.'
}
if (-not $page.Contains('GitRepositoryProbe.Inspect(')) {
    Add-Issue 'The collaboration page must read the repository through GitRepositoryProbe.'
}

# 启动恢复：上次停在协作页，重启后要能自己回来。
$memory = Read-Source 'MainWindow.ProjectMemory.cs'
if (-not $memory.Contains('case ToolboxModuleKey.Collaboration:')) {
    Add-Issue 'TryShowModule must handle ToolboxModuleKey.Collaboration, otherwise restarting falls back to the overview.'
}
if (-not $memory.Contains('ShowCollaborationPage()')) {
    Add-Issue 'TryShowModule must open the collaboration page for ToolboxModuleKey.Collaboration.'
}
foreach ($name in @('CollaborationStatusRows', 'CollaborationEmptyHint', 'CollaborationSubtitleText')) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name (the page fills it from code)."
    }
}

# 8) 探测必须是只读的：出现任何写盘 API 都算破坏「先只读」这条边界。
$writeApis = @(
    'File.WriteAllText', 'File.WriteAllBytes', 'File.AppendAllText', 'File.Create',
    'File.Delete', 'File.Move', 'File.Copy', 'Directory.CreateDirectory',
    'Directory.Delete', 'Directory.Move', 'StreamWriter', 'FileStream'
)
foreach ($api in $writeApis) {
    if ($probe.Contains($api)) {
        Add-Issue "GitRepositoryProbe must stay read-only, but it uses $api."
    }
}

# 9) 快照模型与「未初始化」口径。
if (-not $model.Contains('record GitRepositorySnapshot')) {
    Add-Issue 'GitRepositorySnapshot must exist (models/GitCollaborationModels.cs).'
}
if (-not $model.Contains('NotInitialized')) {
    Add-Issue 'GitRepositorySnapshot must expose a NotInitialized value.'
}

# 10) 页面上的指路文档要真的在。
if (-not (Test-Path -LiteralPath (Join-Path $root 'Docs/2026-12-09-多人协作与版本管理-设计.md'))) {
    Add-Issue 'The collaboration design doc referenced by the page is missing.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Collaboration page checks passed.'
