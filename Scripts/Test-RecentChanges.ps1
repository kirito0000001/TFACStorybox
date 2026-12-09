$ErrorActionPreference = 'Stop'

# 「本次修改」导出（2026-12-09 · 短期合作）
#
# 只做静态断言，不构建：
#   · 导出页要有第三种模式，且和整包 / 素材增量包互斥；
#   · 取数口径是「文件修改时间」，不依赖 git；
#   · 只统计、只打包，不改动原有整包与增量包的行为。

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

$page = Read-Source 'MainWindow.PackageExport.cs'
$service = Read-Source 'Services/PackageSelectionService.cs'
$models = Read-Source 'Models/PackageSelectionModels.cs'

# 1) 模式枚举与三态切换。
if (-not $models.Contains('enum PackagePageMode')) {
    Add-Issue 'PackagePageMode must exist (Project / AssetPack / RecentChanges).'
}
foreach ($member in @('Project', 'AssetPack', 'RecentChanges')) {
    if ($models -notmatch "enum PackagePageMode[\s\S]*?\b$member\b") {
        Add-Issue "PackagePageMode must declare $member."
    }
}
if (-not $page.Contains('PackagePageMode.RecentChanges')) {
    Add-Issue 'The export page must switch to PackagePageMode.RecentChanges.'
}
if (-not $page.Contains('本次修改')) {
    Add-Issue 'The export page must label the recent-changes mode.'
}

# 2) 取数口径：修改时间，不依赖 git。
if (-not $service.Contains('modifiedSince')) {
    Add-Issue 'PackageSelectionService.CreatePackageAsync must accept a modifiedSince threshold.'
}
if (-not $service.Contains('File.GetLastWriteTimeUtc')) {
    Add-Issue 'The recent-changes filter must compare file write times.'
}
if (-not $service.Contains('MeasureModifiedSinceAsync')) {
    Add-Issue 'PackageSelectionService must expose MeasureModifiedSinceAsync for the preview.'
}
if ($service.Contains('Repository.') -or $service.Contains('LibGit2Sharp')) {
    Add-Issue 'Recent changes must not depend on git.'
}

# 3) 页面：统计、导出、范围选择。
foreach ($handler in @('RefreshRecentChangesAsync', 'ExportRecentChangesAsync', 'ReadRecentThreshold', 'ReadRecentScopes')) {
    if (-not $page.Contains($handler)) {
        Add-Issue "MainWindow.PackageExport.cs must implement $handler."
    }
}
foreach ($field in @('_recentSummaryText', '_recentRangeCombo', '_recentExportButton', '_packageRecentPanel')) {
    if (-not $page.Contains($field)) {
        Add-Issue "The recent-changes panel must own $field."
    }
}

# 4) 默认不带源文件：整包口径只含 Chapters / Tools / Assets / Voice。
foreach ($path in @('"Chapters"', '"Tools"', '"Assets"', '"Voice"')) {
    if (-not $page.Contains($path)) {
        Add-Issue "The default recent-changes scope must include $path."
    }
}
if ($page -match 'new PackagePathScope\("Assets/源文件"') {
    Add-Issue 'Source files must stay opt-in for recent-changes exports.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Recent-changes export checks passed.'
