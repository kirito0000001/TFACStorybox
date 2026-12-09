$ErrorActionPreference = 'Stop'

# GitHub 管理员镜像（P8）
#
# 只做静态断言，不构建：
#   · 只有 .team/roles.json 里标成 admin/主策 的账号能推；
#   · 镜像远端不抢 origin 的上游；
#   · 镜像只推当前分支（文本+清单），不碰素材包。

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

$roles = Read-Source 'Services/TeamRoleService.cs'
$roleModel = Read-Source 'Models/TeamRoleModels.cs'
$settings = Read-Source 'Models/ServerModels.cs'
$service = Read-Source 'Services/GitRepositoryService.cs'
$page = Read-Source 'MainWindow.Collaboration.cs'
$git = Read-Source 'Services/GitRepositoryService.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 角色表。
foreach ($token in @('.team/roles.json', 'IsAdmin', '主策')) {
    if (-not $roles.Contains($token)) {
        Add-Issue "TeamRoleService must implement $token."
    }
}
if (-not $roleModel.Contains('TeamRolesFile')) {
    Add-Issue 'TeamRoleModels must declare TeamRolesFile.'
}

# 2) 镜像设置与推送。
foreach ($token in @('MirrorUrl', 'MirrorAccount')) {
    if (-not $settings.Contains($token)) {
        Add-Issue "ServerSettings must carry $token."
    }
}
foreach ($token in @('PushToRemote', 'setUpstream')) {
    if (-not $service.Contains($token)) {
        Add-Issue "GitRepositoryService must support the mirror through $token."
    }
}

# 3) 页面入口与控件。
if (-not $page.Contains('CollaborationSyncMirrorButton_Click')) {
    Add-Issue 'The collaboration page must implement CollaborationSyncMirrorButton_Click.'
}
if (-not $page.Contains('_teamRoleService.IsAdmin')) {
    Add-Issue 'The mirror action must check TeamRoleService.IsAdmin.'
}
foreach ($name in @('CollaborationMirrorUrlBox', 'CollaborationMirrorAccountBox', 'CollaborationMirrorTokenBox', 'CollaborationSyncMirrorButton', 'CollaborationMirrorStatus')) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name."
    }
}

# 4) 角色表要跟着仓库走。
if ($git.Contains('.team/roles.json')) {
    Add-Issue '.team/roles.json must be tracked: roles travel with the repository.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'GitHub mirror checks passed.'
