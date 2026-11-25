$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Require-Pattern([string]$path, [string]$pattern, [string]$message) {
    if (-not (Test-Path -LiteralPath $path) -or
        (Get-Content -Raw -Encoding UTF8 -LiteralPath $path) -notmatch $pattern) {
        $issues.Add($message)
    }
}

function Require-Absent([string]$path, [string]$pattern, [string]$message) {
    if (-not (Test-Path -LiteralPath $path)) {
        return
    }

    # 先去掉注释：代码里删干净、注释里留一句"原来那块提示已删"是正常的，
    # 不该被判成"还在用"。
    $source = Get-Content -Raw -Encoding UTF8 -LiteralPath $path
    $source = [regex]::Replace($source, '<!--[\s\S]*?-->', '')
    $source = [regex]::Replace($source, '/\*[\s\S]*?\*/', '')
    $source = [regex]::Replace($source, '//[^\r\n]*', '')
    if ($source -match $pattern) {
        $issues.Add($message)
    }
}

# 2026-11-25：剧情编辑器自己那块提示（StoryFloatingTipsPanel：画布右上角绿/白 InfoBar，
# 外加一条常驻的"背景切换模式"）删掉了 —— 「本句」面板已经把背景 / BGM / 环境音 / 转场 / 函数
# 摊开显示，那些提示只是重复，还挡画面。现在提示只剩一个出口：
#   ShowStoryStatus → ShowFloatingTip → TipToast（顶部居中）。
Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Sync.cs') `
    'ShowStoryStatus[\s\S]*?ShowFloatingTip\(severity, title, message, exception, logMessage\)' `
    'Story status must go through the shared floating tip (TipToast), not a page panel.'

foreach ($file in @('MainWindow.xaml', 'MainWindow.Story.Sync.cs', 'MainWindow.Story.Media.cs', 'MainWindow.Tips.cs')) {
    Require-Absent `
        (Join-Path $root $file) `
        'StoryFloatingTipsPanel' `
        "$file must not keep the old story Tips panel."
}

Require-Absent `
    (Join-Path $root 'MainWindow.Story.Sync.cs') `
    'ShowPersistentStoryStatus|_persistentStoryStatusTip' `
    'The persistent story status bar must stay deleted.'

Require-Absent `
    (Join-Path $root 'MainWindow.Story.Media.cs') `
    'RefreshCurrentStoryPersistentStatus|ClearStoryTransientTips' `
    'The persistent story status refresh must stay deleted.'

Require-Absent `
    (Join-Path $root 'MainWindow.Tips.cs') `
    'CreateFloatingTipBar|TrimFloatingTipsBeforeAdd|AddFloatingTipWithEntrance|MaxFloatingTipCount' `
    'The panel-based tip helpers must stay deleted.'

# 转场 / BGM 这些"到这一句为止的状态"现在只在「本句」面板里显示，
# 来源仍然是前缀状态表（StoryPersistentStateService），别把它一起删了。
Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'UpdateStoryToolbarCurrentInfo[\s\S]*?IsBgmSuppressed[\s\S]*?StoryRowInspectorService\.Build[\s\S]*?CurrentTransitionText' `
    'The 「本句」inspector must remain the single place that shows persistent state and the transition row.'

Require-Pattern `
    (Join-Path $root 'Services\StoryRowInspectorService.cs') `
    'BuildFunctionInspector[\s\S]*?TryParseBackgroundTransitionMode[\s\S]*?functionRows\.Add' `
    'The 「本句」function list must include the explicit transition function code.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'RefreshCurrentStoryFunctionStateAfterEdit[\s\S]*?RebuildStoryPersistentFunctionState[\s\S]*?UpdateStoryToolbarCurrentInfo' `
    'Function edits need one shared state-and-refresh path.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'ClearStoryFunction\(\)[\s\S]*?RefreshCurrentStoryFunctionStateAfterEdit[\s\S]*?ChooseStoryFunctionAsync\(\)[\s\S]*?RefreshCurrentStoryFunctionStateAfterEdit[\s\S]*?RemoveStoryFunctionAsync\(\)[\s\S]*?RefreshCurrentStoryFunctionStateAfterEdit' `
    'Adding, removing, and clearing functions must all refresh the row state.'

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story persistent-status checks passed.'
