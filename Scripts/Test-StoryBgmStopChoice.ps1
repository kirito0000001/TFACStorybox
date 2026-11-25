$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Require-Pattern([string]$path, [string]$pattern, [string]$message) {
    if (-not (Test-Path -LiteralPath $path) -or
        (Get-Content -Raw -Encoding UTF8 -LiteralPath $path) -notmatch $pattern) {
        $issues.Add($message)
    }
}

# 「更换BGM」列表第一行是「停止BGM」：它不是素材号，选了要往这一句补一次停止函数。
Require-Pattern `
    (Join-Path $root 'Models\StoryModels.cs') `
    'ActionIndex = -1[\s\S]*?IsAction => Index == ActionIndex' `
    'An action row in the asset picker must be a named sentinel, not a magic negative index.'

Require-Pattern `
    (Join-Path $root 'Services\StoryDialogService.cs') `
    'StoryAssetChoice\? actionRow = null[\s\S]*?if \(actionRow is not null\)[\s\S]*?items\.Add[\s\S]*?items\.AddRange' `
    'The asset picker must put the action row before the numbered asset rows.'

Require-Pattern `
    (Join-Path $root 'Services\StoryDialogService.cs') `
    'actionRow\.Name[\s\S]*?new ToolTip[\s\S]*?停止函数' `
    'The action row must explain itself in a ToolTip: a long dialog message widens the whole dialog.'

Require-Pattern `
    (Join-Path $root 'Services\StoryDialogService.cs') `
    '选择要写入当前剧情行的素材索引。' `
    'The asset picker message must stay the short standard sentence.'

# 说明文字不能把弹窗撑宽：ContentDialog 按内容自动定宽，长文案会顶到系统最大宽度。
$dialogService = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Services\WinUiDialogService.cs')
if (([regex]::Matches($dialogService, 'MaxWidth = request\.Width')).Count -lt 2) {
    $issues.Add('Selection dialogs must cap their message width to the list width.')
}

# 追加一次、不重复：这条纯函数是"自动补函数"的唯一实现（BGM_Start / BGM_Stop 共用）。
Require-Pattern `
    (Join-Path $root 'Services\StoryFunctionService.cs') `
    'TryAppendFunctionValue[\s\S]*?ContainsExactFunction[\s\S]*?\{result\}/\{append\}' `
    'Appending a function value must dedupe case-insensitively and join with the function separator.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'ChooseStoryAssetIndexAsync\([\s\S]*?StoryAssetChoice\? actionRow = null' `
    'The BGM picker must be able to carry an action row.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'selectedChoice\.IsAction[\s\S]*?StopStoryBgmWithFunction\(\)[\s\S]*?BuildForwardContiguousPlan' `
    'Choosing 停止BGM must stop the row instead of writing an index or running the range replacement.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'StopStoryBgmWithFunction[\s\S]*?Semantics\.BgmStopValue[\s\S]*?CaptureStoryRowUndoState[\s\S]*?TryAppendStoryFunctionValue' `
    'Stopping BGM must append the card-provided stop value once, inside its own undo entry.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'StopStoryBgmWithFunction[\s\S]*?RebuildStoryPersistentFunctionState[\s\S]*?UpdateStoryToolbarCurrentInfo' `
    'Stopping BGM must refresh the row state so the BGM row reads 暂停中.'

Require-Pattern `
    (Join-Path $root 'MainWindow.xaml.cs') `
    '"更换BGM", "BGM", GetStoryBgmChoices\(\), BuildStopBgmActionRow\(\)' `
    'The BGM change command must offer the stop action row.'

# 补函数只能有一份实现：BGM_Start 那条路和这次新增的停止都走它。
$functionsSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.Story.Functions.cs')
if (([regex]::Matches($functionsSource, 'values\.Add\(bgm')).Count -gt 0) {
    $issues.Add('Appending a BGM function must go through TryAppendStoryFunctionValue, not a hand-rolled list edit.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

$assemblyPath = Join-Path $root 'bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\TFAC剧情箱-轮椅版.dll'
if (Test-Path -LiteralPath $assemblyPath) {
    $assembly = [System.Reflection.Assembly]::LoadFrom((Resolve-Path $assemblyPath))
    $serviceType = $assembly.GetType('GalExcleTools.Services.StoryFunctionService', $true)
    $appendMethod = $serviceType.GetMethod('TryAppendFunctionValue')
    if ($null -eq $appendMethod) {
        Write-Host '(skip append reflection: 当前 DLL 还没有 TryAppendFunctionValue，重新编译后会做这一项。)'
    }
    else {
        function Invoke-Append([string]$current, [string]$append) {
            $arguments = @($current, $append, $null)
            $added = $appendMethod.Invoke($null, $arguments)
            [pscustomobject]@{ Added = $added; Result = $arguments[2] }
        }

        $first = Invoke-Append 'BGM_Start' 'BGM_Stop'
        if (-not $first.Added -or $first.Result -ne 'BGM_Start/BGM_Stop') {
            throw 'Appending a stop value must extend the existing function list.'
        }

        $duplicate = Invoke-Append 'BGM_Start/BGM_Stop' 'bgm_stop'
        if ($duplicate.Added -or $duplicate.Result -ne 'BGM_Start/BGM_Stop') {
            throw 'Appending a stop value that is already present must not duplicate it.'
        }

        $empty = Invoke-Append '' 'BGM_Stop'
        if (-not $empty.Added -or $empty.Result -ne 'BGM_Stop') {
            throw 'Appending to an empty row must not leave a leading separator.'
        }

        $blank = Invoke-Append 'BGM_Stop' '   '
        if ($blank.Added -or $blank.Result -ne 'BGM_Stop') {
            throw 'Appending a blank function value must be a no-op.'
        }
    }
}

Write-Host 'Story BGM stop-choice checks passed.'
