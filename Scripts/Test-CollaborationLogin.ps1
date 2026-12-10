$ErrorActionPreference = 'Stop'

# 协作向导 · 第 1 步登录页（2026-12-10）
#
# 只做静态断言，不构建：
#   · 三个平台任选其一（Gitee / GitHub / 自建服务器），自建才要填地址；
#   · 登录走平台 API 拿账号名，不是靠 git 的模糊报错；
#   · 没登录时后续步骤不可见（引导顺序由界面保证）；
#   · token 进凭据管理器，账号列表里不存秘密。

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

$page = Read-Source 'MainWindow.Collaboration.cs'
$xaml = Read-Source 'MainWindow.xaml'
$accountService = Read-Source 'Services/GitAccountService.cs'
$catalog = Read-Source 'Services/GitPlatformCatalog.cs'
$models = Read-Source 'Models/GitAccountModels.cs'

# 1) 三个平台。
foreach ($platform in @('Gitee', 'GitHub', 'SelfHosted')) {
    if ($models -notmatch "enum GitPlatform[\s\S]*?\b$platform\b") {
        Add-Issue "GitPlatform must declare $platform."
    }
}
foreach ($name in @('CollaborationGiteeRadio', 'CollaborationGitHubRadio', 'CollaborationSelfHostedRadio')) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name."
    }
}
if ($xaml -notmatch 'GroupName="CollabPlatform"') {
    Add-Issue 'The three platform radios must share one group (mutually exclusive).'
}

# 2) 自建服务器才显示地址框。
if (-not $page.Contains('CollaborationSelfHostedUrlBox.Visibility')) {
    Add-Issue 'The self-hosted URL box must only show for the self-hosted platform.'
}

# 3) 登录走平台 API。
foreach ($token in @('gitee.com/api/v5/user', 'api.github.com/user', '/api/v1/user')) {
    if (-not $accountService.Contains($token)) {
        Add-Issue "GitAccountService must verify through $token."
    }
}
if (-not $accountService.Contains('AuthenticationHeaderValue("Bearer"')) {
    Add-Issue 'GitAccountService must send the token as a Bearer header.'
}
if (-not $page.Contains('CollaborationLoginButton_Click')) {
    Add-Issue 'The login button handler is missing.'
}

# 4) 没登录时后续步骤不可见。
if (-not $xaml.Contains('x:Name="CollaborationAfterLoginPanel"')) {
    Add-Issue 'The post-login section must be its own panel.'
}
if ($xaml -notmatch 'x:Name="CollaborationAfterLoginPanel"[\s\S]{0,200}?Visibility="Collapsed"') {
    Add-Issue 'The post-login section must start collapsed.'
}
if (-not $page.Contains('RefreshAfterLoginVisibility')) {
    Add-Issue 'Visibility of the post-login section must be driven by login state.'
}

# 5) token 只在凭据管理器里。
if (-not $models.Contains('GitAccountSession')) {
    Add-Issue 'GitAccountSession must exist.'
}
$sessionModel = ''
$modelStart = $models.IndexOf('class GitAccountSession')
if ($modelStart -ge 0) {
    $modelEnd = $models.IndexOf('}', $modelStart)
    $sessionModel = $models.Substring($modelStart, $modelEnd - $modelStart)
}
if ($sessionModel -match '(?i)\btoken\b') {
    Add-Issue 'GitAccountSession must not carry the token: it belongs in the credential vault.'
}
if (-not $accountService.Contains('_credentialStore.Save')) {
    Add-Issue 'GitAccountService must persist the token through the credential store.'
}

# 6) 账号可切换、可退出。
foreach ($handler in @('SwitchAccount', 'RemoveAccount', 'RefreshAccountList')) {
    if (-not $page.Contains($handler)) {
        Add-Issue "The collaboration page must implement $handler."
    }
}
if (-not $accountService.Contains('BuildKeyForCompare')) {
    Add-Issue 'Account identity comparison must live in one place.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Collaboration login checks passed.'
