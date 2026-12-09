$ErrorActionPreference = 'Stop'

# 替换模式删除预警（2026-12-09 · 多人合作防误删）
#
# 只做静态断言，不构建：
#   · 替换前必须真的算一遍「会删多少个文件」，不能只说一句"会被删除"；
#   · 预统计的判定口径必须和真正删除那一步一致；
#   · 包很小时要额外提醒，引导用户改用「合并」。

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

$import = Read-Source 'Services/ProjectPackageImportService.cs'
$page = Read-Source 'MainWindow.Workbench.cs'
$models = Read-Source 'Models/ProjectPackageImportModels.cs'

# 1) 预统计方法存在，且是「只读」的。
if (-not $import.Contains('CountFilesThatReplaceWouldDelete')) {
    Add-Issue 'ProjectPackageImportService must expose CountFilesThatReplaceWouldDelete.'
}

$previewBody = ''
$startIndex = $import.IndexOf('public int CountFilesThatReplaceWouldDelete')
if ($startIndex -ge 0) {
    $endIndex = $import.IndexOf('private static int DeleteFilesOutsidePackage', $startIndex)
    if ($endIndex -gt $startIndex) {
        $previewBody = $import.Substring($startIndex, $endIndex - $startIndex)
    }
}
if ($previewBody.Length -eq 0) {
    Add-Issue 'CountFilesThatReplaceWouldDelete body was not found.'
} else {
    foreach ($danger in @('RecycleBinUtility.DeleteFile', 'File.Delete', 'Directory.Delete')) {
        if ($previewBody.Contains($danger)) {
            Add-Issue "The delete preview must stay read-only, but it calls $danger."
        }
    }
    if (-not $previewBody.Contains('packageRelativePaths.Contains')) {
        Add-Issue 'The delete preview must compare against the package file set.'
    }
}

# 2) 包内全集要能取到（不能拿勾选展开当全集）。
if (-not $models.Contains('PackageRelativePaths')) {
    Add-Issue 'ProjectPackageInspection must carry the full package path set.'
}
if (-not $import.Contains('PackageRelativePaths = new HashSet<string>')) {
    Add-Issue 'Inspect must fill PackageRelativePaths from the archive entries.'
}

# 3) 确认框里要把数字说出来，并且在包很小时额外警告。
foreach ($token in @('deleteCount', '会删掉', '请改用「合并」')) {
    if (-not $page.Contains($token)) {
        Add-Issue "The replace confirmation must mention $token."
    }
}
if ($page -notmatch 'deleteCount >= Math\.Max') {
    Add-Issue 'The replace confirmation must warn harder when the package is much smaller than the project.'
}

# 4) 预统计失败不能挡住导入。
if (-not $page.Contains('统计替换将删除的文件数失败')) {
    Add-Issue 'A failed preview must be logged, not abort the import.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Replace-preview checks passed.'
