$ErrorActionPreference = 'Stop'

# 服务器可选接口（P8）
#
# 只做静态断言，不构建：
#   · 素材对象接口 GET/PUT/HEAD /objects/{sha256}；
#   · 认领有服务器时走 /claims，没有时仍走 claims.json；
#   · 服务器地址是机器本地配置（.server.json 进 .gitignore）。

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

$transportContract = Read-Source 'Services/IAssetTransport.cs'
$transport = Read-Source 'Services/HttpAssetTransport.cs'
$claimContract = Read-Source 'Services/IClaimService.cs'
$fileClaim = Read-Source 'Services/FileClaimService.cs'
$httpClaim = Read-Source 'Services/HttpClaimService.cs'
$settings = Read-Source 'Services/ServerSettingsService.cs'
$page = Read-Source 'MainWindow.Collaboration.cs'
$git = Read-Source 'Services/GitRepositoryService.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 素材对象接口。
foreach ($method in @('ExistsAsync', 'UploadAsync', 'DownloadAsync')) {
    if (-not $transportContract.Contains($method)) {
        Add-Issue "IAssetTransport must declare $method."
    }
}
foreach ($token in @('/objects/', 'HttpMethod.Head', 'PutAsync', 'Bearer')) {
    if (-not $transport.Contains($token)) {
        Add-Issue "HttpAssetTransport must implement $token."
    }
}

# 2) 认领接口两个实现。
foreach ($method in @('ReadActiveAsync', 'ClaimAsync', 'ReleaseAsync')) {
    if (-not $claimContract.Contains($method)) {
        Add-Issue "IClaimService must declare $method."
    }
}
if (-not $fileClaim.Contains('FileClaimService') -or -not $fileClaim.Contains('ChapterClaimService')) {
    Add-Issue 'FileClaimService must wrap the local claims.json implementation.'
}
foreach ($token in @('/claims', 'PostAsync', 'DeleteAsync')) {
    if (-not $httpClaim.Contains($token)) {
        Add-Issue "HttpClaimService must implement $token."
    }
}

# 3) 设置与页面。
if (-not $settings.Contains('.server.json')) {
    Add-Issue 'ServerSettingsService must persist Tools/.server.json.'
}
if (-not $git.Contains('Tools/.server.json')) {
    Add-Issue 'GitIgnoreContent must exclude Tools/.server.json.'
}
foreach ($handler in @(
    'CollaborationSaveServerButton_Click',
    'CollaborationTestServerButton_Click',
    'CollaborationUploadMissingButton_Click',
    'CollaborationDownloadMissingButton_Click',
    'GetClaimService'
)) {
    if (-not $page.Contains($handler)) {
        Add-Issue "The collaboration page must implement $handler."
    }
}
foreach ($name in @(
    'CollaborationServerStatus',
    'CollaborationServerUrlBox',
    'CollaborationServerTokenBox',
    'CollaborationSaveServerButton',
    'CollaborationTestServerButton',
    'CollaborationUploadMissingButton',
    'CollaborationDownloadMissingButton'
)) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Server transport checks passed.'
