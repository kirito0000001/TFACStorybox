$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Get-MethodBody([string]$source, [string]$signature) {
    $index = $source.IndexOf($signature, [StringComparison]::Ordinal)
    if ($index -lt 0) { return $null }
    $start = $index + $signature.Length
    $rest = $source.Substring($start)
    $next = [regex]::Match($rest, "\n\s{4,8}(?:private|public|internal)\s")
    if ($next.Success) { return $rest.Substring(0, $next.Index) }
    return $rest
}

# 2026-11-25 事故：详情页保存走 WriteFunction，它按"文件名里的 Id 片段"清理同名旧文件；
# 但文件名只保留 Id 前 8 位，而内置函数 Id 全是 default-… —— 改个名称保存就把整个库的内置函数
# 互相删光了（用户丢了 7 个：BGLerpMode / VFXON / VFXOFF / TransAnim / MedPlay / TitleShowMode / CloseAllFX）。
$catalogPath = Join-Path $root 'Services\StoryFunctionService.Catalog.cs'
$catalog = Get-Content -Raw -Encoding UTF8 -LiteralPath $catalogPath

$writeBody = Get-MethodBody $catalog 'public static void WriteFunction('
if ($null -eq $writeBody) {
    $issues.Add('WriteFunction was not found in the function catalog service.')
} else {
    if ($writeBody -match 'Contains\(\$"__\{idPart\}\.') {
        $issues.Add('WriteFunction must not delete same-Id files by the truncated filename Id part (all built-ins share "default-").')
    }
    if ($writeBody -notmatch 'ReadFunctionFile\(file, jsonOptions\)[\s\S]*?existing\.Id[\s\S]*?TryDeleteFile\(file\)') {
        $issues.Add('WriteFunction must delete old files only when the parsed JSON Id equals the saved function Id.')
    }
}

# 全量对账那条：只删"能解析且确实不在 keep 列表里"的文件，读不动的文件必须留下。
$allBody = Get-MethodBody $catalog 'public static void WriteFunctions('
if ($null -eq $allBody) {
    $issues.Add('WriteFunctions was not found in the function catalog service.')
} else {
    if ($allBody -notmatch 'ReadFunctionFile\(file, jsonOptions\) is null[\s\S]*?continue;[\s\S]*?TryDeleteFile\(file\)') {
        $issues.Add('WriteFunctions must keep unreadable JSON files instead of deleting them during reconciliation.')
    }
}

# 一个函数一张文件：读取必须走文件枚举 + 单文件反序列化，不能退回"整表一个 JSON"。
if ($catalog -notmatch 'EnumerateFunctionFiles[\s\S]*?ReadFunctionFile') {
    $issues.Add('Function catalog must read one JSON file per function.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Function catalog file-isolation checks passed.'
