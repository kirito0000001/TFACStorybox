$ErrorActionPreference = 'Stop'

# 左栏「协作」分区（用户 2026-12-09：给左分区新建一个 git 区）
#
# 只做静态断言，不构建：
#   · 模块清单 / 左栏 XAML / 门禁登记 / 导航分支 / 整页清单 五处必须对齐；
#   · P0 的本地仓库能力（初始化、状态、提交、还原）必须在服务里落地；
#   · ignore 规则必须把素材 / 语音 / CSV / 本机状态挡在仓库外；
#   · LibGit2Sharp 的引用和提交身份设置必须存在。
#
# 起因：用户要求「支持项目的推送、合作制作流程、PR、更新」，
# 第一步先把左栏的位置定下来，P0 再把本地仓库跑通。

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
$service = Read-Source 'Services/GitRepositoryService.cs'
$model = Read-Source 'Models/GitCollaborationModels.cs'
$settingsModel = Read-Source 'Models/AppSettingsModels.cs'
$props = Read-Source 'Directory.Build.props'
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

# 7) 页面实现：切页、拨左栏、走服务。
#    2026-12-12 起左栏选中项是 ShowShellPage 的必填参数（切页和拨高亮是同一件事）。
if (-not $page.Contains('ShowShellPage(CollaborationPage, CollaborationNavItem)')) {
    Add-Issue 'ShowCollaborationPage must switch through ShowShellPage with the collaboration nav item.'
}
if ($page.Contains('SelectShellNavigationItem(CollaborationNavItem)')) {
    Add-Issue 'ShowCollaborationPage must not move the left rail by hand — ShowShellPage already does it.'
}
foreach ($call in @('GitService.Initialize(', 'GitService.GetStatus(', 'GitService.GetHistory(', 'GitService.Commit(', 'GitService.RestoreFile(')) {
    if (-not $page.Contains($call)) {
        Add-Issue "The collaboration page must go through $call."
    }
}

# 启动恢复：上次停在协作页，重启后要能自己回来。
$memory = Read-Source 'MainWindow.ProjectMemory.cs'
if (-not $memory.Contains('case ToolboxModuleKey.Collaboration:')) {
    Add-Issue 'TryShowModule must handle ToolboxModuleKey.Collaboration, otherwise restarting falls back to the overview.'
}
if (-not $memory.Contains('ShowCollaborationPage()')) {
    Add-Issue 'TryShowModule must open the collaboration page for ToolboxModuleKey.Collaboration.'
}

# 页面控件：XAML 里声明、代码里填。
foreach ($name in @(
    'CollaborationSubtitleText',
    'CollaborationStatusRows',
    'CollaborationUninitializedPanel',
    'CollaborationRepositoryPanel',
    'CollaborationChangesPanel',
    'CollaborationChangesSummary',
    'CollaborationCommitMessageBox',
    'CollaborationCommitButton',
    'CollaborationHistoryPanel',
    'CollaborationNameBox',
    'CollaborationEmailBox'
)) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name (the page fills it from code)."
    }
}

# 8) P0 服务：初始化 / 状态 / 提交 / 还原 必须真的调用 libgit2。
foreach ($token in @(
    'Repository.Init(',
    'RetrieveStatus(',
    'Commands.Stage(',
    'repo.Commit(',
    'CheckoutPaths(',
    'DefaultBranchName = "main"'
)) {
    if (-not $service.Contains($token)) {
        Add-Issue "GitRepositoryService must implement P0 through $token."
    }
}

# 9) ignore 规则：素材 / 语音 / CSV / 本机状态不进仓库。
foreach ($pattern in @('Assets/', 'Voice/', 'Chapters/**/*.csv', 'Derived/', 'Tools/last-view.json', 'Tools/package-selection.json')) {
    if (-not $service.Contains($pattern)) {
        Add-Issue "GitRepositoryService.GitIgnoreContent must exclude $pattern."
    }
}
if (-not $service.Contains('text=auto eol=lf')) {
    Add-Issue 'GitRepositoryService.GitAttributesContent must normalize text to LF.'
}

# 10) 依赖与设置：提交身份、LibGit2Sharp 引用。
foreach ($token in @('GitUserName', 'GitUserEmail')) {
    if (-not $settingsModel.Contains($token)) {
        Add-Issue "AppSettings must carry $token."
    }
}
if (-not $props.Contains('LibGit2Sharp')) {
    Add-Issue 'Directory.Build.props must reference LibGit2Sharp (csproj is user-owned right now).'
}
if (-not $props.Contains('0.32.0')) {
    Add-Issue 'Directory.Build.props must pin LibGit2Sharp 0.32.0 (first version with net8.0 target).'
}

# 11) 模型：变更 / 状态 / 提交 / 身份。
foreach ($record in @('GitChangeEntry', 'GitRepositoryStatus', 'GitCommitInfo', 'GitIdentity', 'GitCommitResult', 'GitPullResult', 'GitPushResult')) {
    if (-not $model.Contains("record $record")) {
        Add-Issue "GitCollaborationModels must declare $record."
    }
}

# 12) P2 远端：地址 / 连接测试 / 拉取 / 推送 / 凭据。
foreach ($token in @(
    'GetRemoteUrl(',
    'SetRemoteUrl(',
    'TestRemote(',
    'Commands.Fetch(',
    'Commands.Pull(',
    'repo.Network.Push(',
    'UsernamePasswordCredentials'
)) {
    if (-not $service.Contains($token)) {
        Add-Issue "GitRepositoryService must implement P2 through $token."
    }
}
foreach ($field in @('CollaborationRemoteUrlBox', 'CollaborationAccountBox', 'CollaborationTokenBox', 'CollaborationConnectButton', 'CollaborationTestButton', 'CollaborationPullButton', 'CollaborationPushButton')) {
    if (-not $xaml.Contains("x:Name=`"$field`"")) {
        Add-Issue "MainWindow.xaml must declare $field for the remote card."
    }
}
foreach ($handler in @('CollaborationConnectRemoteButton_Click', 'CollaborationTestRemoteButton_Click', 'CollaborationPullButton_Click', 'CollaborationPushButton_Click')) {
    if (-not $page.Contains($handler)) {
        Add-Issue "The collaboration page must implement $handler."
    }
}

# 13) 令牌只能进 Windows 凭据管理器，不许写进仓库配置或明文文件。
$credentials = Read-Source 'Services/GitCredentialStore.cs'
if (-not $credentials.Contains('PasswordVault')) {
    Add-Issue 'GitCredentialStore must use PasswordVault (no plaintext token files).'
}
if (-not $credentials.Contains('DetectPlatform')) {
    Add-Issue 'GitCredentialStore must derive the vault key from gitee/github.'
}
if ($service -match 'Password\s*=\s*"') {
    Add-Issue 'GitRepositoryService must not hardcode a token/password.'
}

# 14) P3 素材清单：清单文件 + 哈希缓存 + 扫描/对账。
$manifest = Read-Source 'Services/AssetManifestService.cs'
foreach ($token in @(
    'Tools/asset-manifest.json',
    'Tools/.asset-hash-cache.json',
    'SHA256',
    'ScanAndWrite(',
    'Compare(',
    'EnumerationOptions'
)) {
    if (-not $manifest.Contains($token)) {
        Add-Issue "AssetManifestService must implement P3 through $token."
    }
}
foreach ($field in @('CollaborationManifestSummary', 'CollaborationScanManifestButton')) {
    if (-not $xaml.Contains("x:Name=`"$field`"")) {
        Add-Issue "MainWindow.xaml must declare $field for the manifest card."
    }
}
if (-not $page.Contains('AssetManifestService')) {
    Add-Issue 'The collaboration page must use AssetManifestService.'
}
if (-not $page.Contains('CollaborationScanManifestButton_Click')) {
    Add-Issue 'The collaboration page must implement the manifest scan handler.'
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
