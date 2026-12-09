$ErrorActionPreference = 'Stop'

# GitHub Device Flow + 从远端克隆（P1/P2 补课）
#
# 只做静态断言，不构建：
#   · Device Flow 三个端点齐全，client_id 由用户填、不内置凭据；
#   · 克隆先落临时目录，再搬工作区和 .git，素材目录不动；
#   · 页面有登录与克隆入口。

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

$device = Read-Source 'Services/GitHubDeviceFlowService.cs'
$loginModels = Read-Source 'Models/GitHubLoginModels.cs'
$service = Read-Source 'Services/GitRepositoryService.cs'
$settings = Read-Source 'Models/AppSettingsModels.cs'
$page = Read-Source 'MainWindow.Collaboration.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) Device Flow。
foreach ($token in @(
    'github.com/login/device/code',
    'github.com/login/oauth/access_token',
    'api.github.com/user',
    'urn:ietf:params:oauth:grant-type:device_code',
    'slow_down',
    'authorization_pending'
)) {
    if (-not $device.Contains($token)) {
        Add-Issue "GitHubDeviceFlowService must implement $token."
    }
}
if ($device.Contains('client_secret')) {
    Add-Issue 'Device Flow must not use a client_secret.'
}

# 2) 克隆。
foreach ($token in @('CloneToProject', 'Repository.Clone', 'CopyWorkingTree', 'Directory.Move')) {
    if (-not $service.Contains($token)) {
        Add-Issue "GitRepositoryService must implement clone through $token."
    }
}

# 3) 设置与页面。
if (-not $settings.Contains('GitHubOAuthClientId')) {
    Add-Issue 'AppSettings must carry GitHubOAuthClientId.'
}
foreach ($handler in @('CollaborationGitHubLoginButton_Click', 'CollaborationCloneButton_Click')) {
    if (-not $page.Contains($handler)) {
        Add-Issue "The collaboration page must implement $handler."
    }
}
foreach ($name in @(
    'CollaborationGitHubClientIdBox',
    'CollaborationGitHubLoginButton',
    'CollaborationGitHubLoginStatus',
    'CollaborationCloneUrlBox',
    'CollaborationCloneAccountBox',
    'CollaborationCloneTokenBox',
    'CollaborationCloneButton',
    'CollaborationCloneStatus'
)) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name."
    }
}

# 4) 模型。
foreach ($record in @('GitHubDeviceCode', 'GitHubLoginResult')) {
    if (-not $loginModels.Contains($record)) {
        Add-Issue "GitHubLoginModels must declare $record."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Device flow and clone checks passed.'
