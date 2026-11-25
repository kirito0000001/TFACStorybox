$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Require-Pattern {
    param([string]$Path, [string]$Pattern, [string]$Message)
    if (-not (Test-Path -LiteralPath $Path) -or
        (Get-Content -Raw -Encoding UTF8 -LiteralPath $Path) -notmatch $Pattern) {
        $issues.Add($Message)
    }
}

Require-Pattern `
    (Join-Path $repoRoot 'Views\StoryDialogContentFactory.cs') `
    'FunctionSelectionDialogContent[\s\S]*?AutoSuggestBox[\s\S]*?DisplayName[\s\S]*?Indicator[\s\S]*?FontSize\s*=\s*12[\s\S]*?Opacity\s*=\s*0\.6' `
    'Function picker must provide search and two-line primary/secondary rows.'

Require-Pattern `
    (Join-Path $repoRoot 'Services\FunctionDialogService.cs') `
    'SelectFunctionAsync[\s\S]*?CreateFunctionSelectionContent[\s\S]*?ShowContentAsync' `
    'Function picker must use a dedicated searchable content dialog.'

# 函数顺序只有一个来源：素材库「函数」里的卡片顺序（Order 1..N，拖拽调）。
# 2026-11-25 之前这里还有一层"按使用频率重排"（BGM 永远第一），
# 结果用户在素材库里排好的次序在剧情编辑器里应用不上。
Require-Pattern `
    (Join-Path $repoRoot 'Services\StoryFunctionService.Catalog.cs') `
    'OrderBy\(function => function\.Order\)' `
    'The function catalog must sort by the stored Order.'

Require-Pattern `
    (Join-Path $repoRoot 'MainWindow.Story.Functions.cs') `
    'GetStoryFunctions\(\)[\s\S]*?StoryFunctionService\.ReadFunctions\(_currentStoryAssetLibrary' `
    'The story editor must take the function list straight from the catalog, in catalog order.'

$dialogSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repoRoot 'Views\StoryDialogContentFactory.cs')
if ($dialogSource -match 'FunctionSelectionDialogContent[\s\S]*?\.OrderBy') {
    $issues.Add('The function picker must keep the order it is given instead of re-sorting.')
}

$functionsSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repoRoot 'MainWindow.Story.Functions.cs')
if ($functionsSource -match 'OrderByUsageFrequency') {
    $issues.Add('The story editor must not re-order functions by usage frequency.')
}

$serviceSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repoRoot 'Services\StoryFunctionService.cs')
if ($serviceSource -match 'OrderByUsageFrequency|GetUsageFrequency') {
    $issues.Add('The hardcoded usage-frequency ordering must stay deleted.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story function picker checks passed.'
