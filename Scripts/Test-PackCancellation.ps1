$ErrorActionPreference = 'Stop'

# 打包取消粒度（2026-12-09 · 用户报「点了暂停还是等了十几秒」）
#
# 只做静态断言，不构建：
#   · 打包写入必须分块，每块查一次取消信号；
#   · 不许再用把整个文件关进一次调用的写法（CreateEntryFromFile / CopyTo）；
#   · 跳过的文件不能留下空条目，校验基准要用「实际写入的条目数」。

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

$selection = Read-Source 'Services/PackageSelectionService.cs'
$pack = Read-Source 'Services/AssetPackService.cs'

# 1) 整包导出：分块拷贝 + 块间取消。
# 只看真正的调用：注释里会提到 CreateEntryFromFile（解释为什么不用它），不能算违规。
$selectionCode = ($selection -split "`n" | Where-Object { $_ -notmatch '^\s*//' }) -join "`n"
if ($selectionCode -match '\.CreateEntryFromFile\(') {
    Add-Issue 'PackageSelectionService must not use CreateEntryFromFile: it cannot observe cancellation mid-file.'
}
if (-not $selection.Contains('CopyFileIntoEntry')) {
    Add-Issue 'PackageSelectionService must copy files in chunks through CopyFileIntoEntry.'
}
if (-not $selection.Contains('private const int BufferSize')) {
    Add-Issue 'PackageSelectionService must define a chunk size for cancellable copying.'
}

# 逐个块检查取消：CopyFileIntoEntry 里至少两次 ThrowIfCancellationRequested
# （读之前一次，写之前一次），否则压缩/落盘那一步仍可能卡住取消。
$copyIndex = $selection.IndexOf('private static (long Written, bool EntryCreated) CopyFileIntoEntry')
if ($copyIndex -lt 0) {
    Add-Issue 'CopyFileIntoEntry was not found.'
} else {
    $endIndex = $selection.IndexOf('private static List<string> EnumerateFiles', $copyIndex)
    $body = if ($endIndex -gt $copyIndex) {
        $selection.Substring($copyIndex, $endIndex - $copyIndex)
    } else {
        $selection.Substring($copyIndex)
    }

    $checks = ([regex]::Matches($body, 'ThrowIfCancellationRequested')).Count
    if ($checks -lt 2) {
        Add-Issue "CopyFileIntoEntry must check cancellation around each chunk (found $checks checks)."
    }
    if ($body -match '\.CopyTo\(') {
        Add-Issue 'CopyFileIntoEntry must not fall back to CopyTo: it ignores cancellation.'
    }
}

# 2) 跳过的文件不留空条目，校验基准用实际写入数。
if (-not $selection.Contains('EntryCreated')) {
    Add-Issue 'CopyFileIntoEntry must report whether an entry was created.'
}
if (-not $selection.Contains('writtenEntryCount')) {
    Add-Issue 'The zip verification must compare against writtenEntryCount.'
}
if ($selection -match 'contentEntries != files\.Count') {
    Add-Issue 'Verification must not compare against the scanned file count (skipped files would false-alarm).'
}
if (-not $selection.Contains('writtenEntryCount == 0')) {
    Add-Issue 'An export that wrote nothing must fail instead of producing an empty package.'
}

# 3) 素材增量包：同样要分块。
if ($pack -match 'source\.CopyTo\(destination') {
    Add-Issue 'AssetPackService must not use CopyTo for pack contents: it ignores cancellation.'
}
if (-not $pack.Contains('var chunk = new byte[BufferSize]')) {
    Add-Issue 'AssetPackService must copy pack contents in chunks.'
}

# 4) 导入端解压也要分块。
$import = Read-Source 'Services/ProjectPackageImportService.cs'
$importCode = ($import -split "`n" | Where-Object { $_ -notmatch '^\s*//' }) -join "`n"
if ($importCode -match '\.ExtractToFile\(') {
    Add-Issue 'Import must not use ExtractToFile: it ignores cancellation mid-entry.'
}
if (-not $import.Contains('ExtractEntryInChunks')) {
    Add-Issue 'Import must extract entries in chunks.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Pack cancellation checks passed.'
