$ErrorActionPreference = 'Stop'

# 协作向导 · 第 1 步：选择账号（2026-12-10 用户画稿）
#
# 只做静态断言，不构建：
#   · 首页是三张平台卡（不是单选 + 输入框），点了才进入登录；
#   · 登录中显示等待态，成功后自动进下一步，不需要手动刷新；
#   · 这一页只在初次/重新登录时出现，不显示"已登录账号列表"；
#   · token 进凭据管理器，模型里不存 secret。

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

# 1) 三张平台卡。
foreach ($name in @(
    'CollaborationChooseGiteeButton',
    'CollaborationChooseGitHubButton',
    'CollaborationChooseSelfHostedButton'
)) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare the platform card $name."
    }
}
if (-not $page.Contains('CollaborationChoosePlatform_Click')) {
    Add-Issue 'Clicking a platform card must start the login flow.'
}
# 不再用单选按钮做平台选择。
if ($xaml -match 'GroupName="CollabPlatform"') {
    Add-Issue 'Platform selection must be three cards, not radio buttons.'
}

# 1b) 卡片内容居中、页点指示器。
$start = $xaml.IndexOf('x:Name="CollaborationPage"')
$end = $xaml.IndexOf('x:Name="ProjectTextToolPage"', $start)
$collabSeg = if ($start -ge 0 -and $end -gt $start) { $xaml.Substring($start, $end - $start) } else { '' }

foreach ($card in @('CollaborationChooseGiteeButton', 'CollaborationChooseGitHubButton', 'CollaborationChooseSelfHostedButton')) {
    if ($collabSeg -notmatch "x:Name=`"$card`"[\s\S]{0,600}?HorizontalContentAlignment=`"Center`"") {
        Add-Issue "$card must center its content."
    }
}
if (-not $xaml.Contains('x:Name="CollaborationPageDots"')) {
    Add-Issue 'The wizard must show page dots at the bottom.'
}
if (-not $page.Contains('RebuildPageDots')) {
    Add-Issue 'Page dots must be rendered from code (current page is a wider bar).'
}
if (-not $page.Contains('Width = isCurrent ? 22 : 8')) {
    Add-Issue 'The current page dot must be wider than the others.'
}

# 1c) 这页不该再堆说明文字（注释里提到不算，只看真正的 Text= 属性）。
if ($collabSeg -match 'Text="本地仓库已接入') {
    Add-Issue 'Remove the "本地仓库已接入..." blurb from the collaboration page.'
}
if ($collabSeg -match 'Text="第 1 步 · 选择账号"') {
    Add-Issue 'The step title text must be a plain "选择账号" (user asked to drop step numbering).'
}
if ($collabSeg -match 'Text="1 / 4"') {
    Add-Issue 'Drop the "1 / 4" step counter; the page dots replace it.'
}

# 2) 等待态 + 自动进入。
foreach ($name in @(
    'CollaborationLoginWaiting',
    'CollaborationWaitingTitle',
    'CollaborationWaitingDetail',
    'CollaborationWaitingProgress'
)) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name for the waiting state."
    }
}
if (-not $page.Contains('ShowLoginWaiting')) {
    Add-Issue 'The waiting state must be driven by ShowLoginWaiting.'
}
if (-not $page.Contains('CompleteLogin')) {
    Add-Issue 'A successful login must go through CompleteLogin (which advances the step).'
}
# 成功后要自动刷新页面，而不是让用户自己点。
if (-not $page.Contains('RefreshLoginUi();') -or -not $page.Contains('_ = RefreshCollaborationPageAsync();')) {
    Add-Issue 'After a successful login the page must refresh itself.'
}

# 3) 三平台与地址。
foreach ($platform in @('Gitee', 'GitHub', 'SelfHosted')) {
    if ($models -notmatch "enum GitPlatform[\s\S]*?\b$platform\b") {
        Add-Issue "GitPlatform must declare $platform."
    }
}
if (-not $page.Contains('CollaborationSelfHostedUrlBox.Visibility = Visibility.Visible')) {
    Add-Issue 'The self-hosted URL box must appear only for the self-hosted platform.'
}

# 4) 不再显示已登录账号列表（这页只用于初次/重新登录）。
if ($xaml.Contains('x:Name="CollaborationAccountList"')) {
    Add-Issue 'The login step must not show a saved-account list.'
}

# 5) 登录走平台 API 验证。
foreach ($token in @('gitee.com/api/v5/user', 'api.github.com/user', '/api/v1/user')) {
    if (-not $accountService.Contains($token)) {
        Add-Issue "GitAccountService must verify through $token."
    }
}
if (-not $accountService.Contains('AuthenticationHeaderValue("Bearer"')) {
    Add-Issue 'GitAccountService must send the token as a Bearer header.'
}

# 6) token 不进模型。
if ($models -match '(?i)class GitAccountSession[\s\S]{0,400}?\bToken\b') {
    Add-Issue 'GitAccountSession must not carry the token.'
}
if (-not $accountService.Contains('_credentialStore.Save')) {
    Add-Issue 'GitAccountService must persist the token through the credential store.'
}

# 7) 浏览器兜底。
if (-not $page.Contains('OpenInBrowser')) {
    Add-Issue 'The login flow must be able to open the browser.'
}
if (-not $page.Contains('CollaborationReopenBrowserButton_Click')) {
    Add-Issue 'The waiting state must offer reopening the browser.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Collaboration login checks passed.'
