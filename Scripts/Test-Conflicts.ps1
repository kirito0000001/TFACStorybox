$ErrorActionPreference = 'Stop'

# 冲突（P7 · 语义合并 + 冲突页）
#
# 只做静态断言，不构建：
#   · 拉取允许普通合并，冲突留在索引里交给页面；
#   · 冲突页能列冲突、按边选、对剧情 JSON 做语义合并；
#   · 语义合并按 StableId 对齐，不擅自选边。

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

$service = Read-Source 'Services/GitRepositoryService.cs'
$merger = Read-Source 'Services/StoryDocumentMerger.cs'
$models = Read-Source 'Models/ConflictModels.cs'
$page = Read-Source 'MainWindow.Collaboration.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 拉取不再拒绝分叉，改成交给冲突页。
if (-not $service.Contains('FastForwardStrategy.Default')) {
    Add-Issue 'Pull must allow a normal merge now that conflicts are handled.'
}
if ($service.Contains('FastForwardStrategy.FastForwardOnly')) {
    Add-Issue 'Pull must not stay fast-forward-only after P7.'
}

# 2) 冲突读取与解决。
foreach ($token in @('GetConflicts(', 'ResolveConflictWithSide(', 'ResolveStoryDocumentConflict(', 'Commands.Stage')) {
    if (-not $service.Contains($token)) {
        Add-Issue "GitRepositoryService must implement conflicts through $token."
    }
}

# 3) 语义合并。
foreach ($token in @('StableId', 'MergeLine', 'conflicts', 'StoryMergeOutcome')) {
    if (-not $merger.Contains($token)) {
        Add-Issue "StoryDocumentMerger must implement $token."
    }
}

# 4) 页面与控件。
foreach ($handler in @(
    'UpdateConflictsUi',
    'ResolveConflictAsync',
    'ResolveStoryConflictAsync',
    'CollaborationRefreshConflictButton_Click'
)) {
    if (-not $page.Contains($handler)) {
        Add-Issue "The collaboration page must implement $handler."
    }
}
foreach ($name in @('CollaborationConflictStatus', 'CollaborationConflictList', 'CollaborationRefreshConflictButton')) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name."
    }
}

# 5) 模型。
foreach ($record in @('GitConflictEntry', 'StoryMergeOutcome')) {
    if (-not $models.Contains($record)) {
        Add-Issue "ConflictModels must declare $record."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Conflict checks passed.'
