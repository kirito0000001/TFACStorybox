$ErrorActionPreference = 'Stop'

# 素材增量包（P4）
#
# 只做静态断言，不构建：
#   · 包格式、分卷、加密、导入后删包的语义都在；
#   · 导入必须挡 zip-slip（.. / 绝对路径），必须逐文件校验 sha256；
#   · 导出/导入入口在「导出/导入项目包」页，不另开页面。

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

$pack = Read-Source 'Services/AssetPackService.cs'
$models = Read-Source 'Models/AssetPackModels.cs'
$page = Read-Source 'MainWindow.PackageExport.cs'
$git = Read-Source 'Services/GitRepositoryService.cs'

if ($pack.Length -eq 0) {
    Write-Error 'AssetPackService is missing.'
    exit 1
}

# 1) 包格式与流程。
foreach ($token in @(
    'TFAC-ASSET-PACK',
    'BuildPlan(',
    'Partition(',
    'Export(',
    'Inspect(',
    'Import(',
    'deletePackAfterSuccess',
    'ChunkOptions'
)) {
    if (-not $pack.Contains($token)) {
        Add-Issue "AssetPackService must implement P4 through $token."
    }
}

# 2) 安全：zip-slip 与 sha256 校验。
if (-not $pack.Contains('StartsWith(root')) {
    Add-Issue 'AssetPackService must reject paths that escape the project root (zip-slip guard).'
}
if (-not $pack.Contains('Contains("..")') -and -not $pack.Contains('segment == ".."')) {
    Add-Issue 'AssetPackService must reject .. segments in pack paths.'
}
if (-not $pack.Contains('sha256 不一致')) {
    Add-Issue 'AssetPackService must verify each imported file hash.'
}
if (-not $pack.Contains('TryDelete(packPath)')) {
    Add-Issue 'AssetPackService must delete the pack only after a successful import.'
}

# 3) 页面：模式切换 + 导出/导入都在项目包页。
foreach ($token in @(
    'SetPackagePageMode',
    'BuildAssetPackPanel',
    'ExportAssetPackAsync',
    'ImportAssetPacksAsync',
    '素材增量包'
)) {
    if (-not $page.Contains($token)) {
        Add-Issue "MainWindow.PackageExport.cs must expose $token (asset pack lives on the package page)."
    }
}

# 4) 模型。
foreach ($record in @('AssetPackPlan', 'AssetPackItem', 'AssetPackPreview', 'AssetPackImportResult', 'AssetSyncState')) {
    if (-not $models.Contains($record)) {
        Add-Issue "AssetPackModels must declare $record."
    }
}

# 5) 同步状态是本机工件，不进仓库。
if (-not $git.Contains('Tools/.asset-sync-state.json')) {
    Add-Issue 'GitRepositoryService.GitIgnoreContent must ignore Tools/.asset-sync-state.json.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Asset pack checks passed.'
