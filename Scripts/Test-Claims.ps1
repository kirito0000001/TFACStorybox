$ErrorActionPreference = 'Stop'

# 章节认领（P7 · 软锁）
#
# 只做静态断言，不构建：
#   · 认领记录写 Tools/claims.json，随提交走（不能进 .gitignore）；
#   · 认领/释放/过期/接管都在服务里；
#   · 页面有认领与释放入口。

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

$service = Read-Source 'Services/ChapterClaimService.cs'
$models = Read-Source 'Models/ChapterClaimModels.cs'
$page = Read-Source 'MainWindow.Collaboration.cs'
$git = Read-Source 'Services/GitRepositoryService.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 服务能力。
foreach ($token in @('claims.json', 'Claim(', 'Release(', 'ReadActive(', 'ClaimTtl', 'force')) {
    if (-not $service.Contains($token)) {
        Add-Issue "ChapterClaimService must implement $token."
    }
}

# 2) 模型。
foreach ($record in @('ChapterClaimEntry', 'ChapterClaimFile', 'ChapterClaimResult')) {
    if (-not $models.Contains($record)) {
        Add-Issue "ChapterClaimModels must declare $record."
    }
}

# 3) 认领记录必须能进仓库。
if ($git.Contains('Tools/claims.json')) {
    Add-Issue 'Tools/claims.json must stay tracked: claims travel with commits.'
}

# 4) 页面入口与控件。
foreach ($handler in @('CollaborationClaimButton_Click', 'CollaborationReleaseClaimButton_Click', 'UpdateClaimsUi')) {
    if (-not $page.Contains($handler)) {
        Add-Issue "The collaboration page must implement $handler."
    }
}
foreach ($name in @('CollaborationClaimStatus', 'CollaborationClaimList', 'CollaborationClaimChapterBox', 'CollaborationClaimNoteBox', 'CollaborationClaimButton', 'CollaborationReleaseClaimButton')) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Chapter claim checks passed.'
