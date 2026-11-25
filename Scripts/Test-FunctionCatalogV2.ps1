$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$models = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Models\AssetLibraryModels.cs')
$service = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Services\StoryFunctionService.cs')
$loading = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.AssetLibrary.Loading.cs')
if ($models -notmatch 'SchemaVersion[\s\S]*?FunctionBranch[\s\S]*?Code[\s\S]*?Remark[\s\S]*?Branches') {
    throw 'Function catalog v2 models are missing.'
}
if ($service -notmatch 'BuildCollectedFunctionEntries[\s\S]*?BGMStart[\s\S]*?Choice[\s\S]*?IntoChapter') {
    throw 'Function catalog collection rules are missing.'
}
$defaultBlock = [regex]::Match($service, 'CreateDefaultFunctions\(\)[\s\S]*?public static FunctionEntry CreateChoiceFunctionTemplate').Value
if ($defaultBlock -match 'default-custom|纯自定义函数') {
    throw 'The built-in unrestricted custom function must be removed.'
}
$catalog = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Services\StoryFunctionService.Catalog.cs')
if ($catalog -notmatch 'EnumerateFunctionFiles[\s\S]*?GetFunctionFilePath[\s\S]*?__') {
    throw 'Function catalog must store one JSON per function with a stable file name.'
}
if ($loading -match 'CollectFunctionsFromChapters') {
    throw 'Asset-library display must not collect functions by scanning story chapters.'
}

# 「背景切换模式」的分支代号就是转场模式号：备注空着时要补上标准名
# （和剧情编辑器 tips 显示的是同一份；用户 2026-11-25 提的）。
$templates = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Services\StoryFunctionService.Templates.cs')
if ($templates -notmatch 'TryGetTransitionBranchRemark[\s\S]*?GetBackgroundTransitionModeRemark') {
    throw 'Transition branch remarks must reuse the same names the editor tips show.'
}
if ($catalog -notmatch 'IsBackgroundTransitionFunctionTemplate\(entry\)[\s\S]*?FillBackgroundTransitionBranchRemarks') {
    throw 'Reading the catalog must fill the missing transition branch remarks.'
}

$assemblyPath = Join-Path $root 'bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\TFAC剧情箱-轮椅版.dll'
if (Test-Path -LiteralPath $assemblyPath) {
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $assemblyPath))
    $type = $assembly.GetType('GalExcleTools.Services.StoryFunctionService', $true)
    $branchType = $assembly.GetType('GalExcleTools.FunctionBranch', $true)
    $fillMethod = $type.GetMethod('FillBackgroundTransitionBranchRemarks')
    if ($null -eq $fillMethod) {
        Write-Host '(skip transition-remark reflection: 当前 DLL 还没有 FillBackgroundTransitionBranchRemarks，重新编译后会做这一项。)'
    }
    else {
        $listType = [System.Collections.Generic.List``1].MakeGenericType($branchType)
        $branches = [System.Activator]::CreateInstance($listType)
        # 记录的构造器可见性跟着类型走（internal），所以两种都允许，别赌它是 public。
        $flags = [System.Reflection.BindingFlags]'Instance,Public,NonPublic'
        foreach ($entry in @(@('0', ''), @('2', '我自己写的'), @('9', ''))) {
            $branch = [System.Activator]::CreateInstance(
                $branchType, $flags, $null, @($entry[0], $entry[1], ''), $null)
            [void]$branches.Add($branch)
        }

        # ⚠️ 单个集合参数要显式装进 object[]：@($list) 会被 PowerShell 展开成元素数组，
        # 反射调用就成了"传了 N 个参数"（Parameter count mismatch）。
        $fillArgs = [object[]]::new(1)
        $fillArgs[0] = $branches
        $filled = @($fillMethod.Invoke($null, $fillArgs))
        if ($filled[0].Remark -ne '游戏入场黑屏') {
            throw 'An empty transition branch remark must be filled with the mode name.'
        }
        if ($filled[1].Remark -ne '我自己写的') {
            throw 'A transition branch remark written by the user must never be overwritten.'
        }
        if (![string]::IsNullOrWhiteSpace($filled[2].Remark)) {
            throw 'Only transition mode codes (0/1/2) may get a default remark.'
        }

        $modeArgs = @('1', $null)
        if (!$type.GetMethod('TryGetTransitionBranchRemark').Invoke($null, $modeArgs) -or
            $modeArgs[1] -ne '正常黑屏转场') {
            throw 'Transition mode 1 must resolve to the name the editor tips show.'
        }
    }

    $indexType = $assembly.GetType('GalExcleTools.FunctionIndex', $true)
    $legacyIndex = [Text.Json.JsonSerializer]::Deserialize('{"Entries":[]}', $indexType)
    if ($indexType.GetProperty('SchemaVersion').GetValue($legacyIndex) -ne 0) {
        throw 'A function index without SchemaVersion must be detected as legacy for backup.'
    }
    $values = [Collections.Generic.List[string]]::new()
    foreach ($value in @(
        'BGM_Start', 'BGM_Stop', 'BGMStart', 'BGMStop',
        'VFXON_Wind', 'VFXON_Sunshine', 'TitleShowMode', 'PhoneMessageBurst',
        'M2-00-Choice1', 'IntoChapter_M2', 'IntoSegment_03')) {
        [void]$values.Add($value)
    }
    # 2026-11-25：收集时多了一个可选的"现有函数卡"参数（避免把改名后的取值收成重复函数），
    # 反射调用要把两个参数都传齐（可选参数不会自动补 null）。
    $collectArgs = [object[]]::new(2)
    $collectArgs[0] = $values.PSObject.BaseObject
    $collectArgs[1] = $null
    $entries = @($type.GetMethod('BuildCollectedFunctionEntries').Invoke($null, $collectArgs))
    $byCode = @{}
    foreach ($entry in $entries) { $byCode[$entry.Indicator] = $entry }
    if (!$byCode.ContainsKey('BGM') -or
        (@($byCode['BGM'].Branches.Code | Sort-Object) -join ',') -ne 'Start,Stop' -or
        !$byCode.ContainsKey('VFXON') -or
        (@($byCode['VFXON'].Branches.Code | Sort-Object) -join ',') -ne 'Sunshine,Wind' -or
        !$byCode.ContainsKey('TitleShowMode') -or $byCode['TitleShowMode'].Branches.Count -ne 0 -or
        !$byCode.ContainsKey('PhoneMessageBurst') -or
        $byCode.ContainsKey('BGMStart') -or $byCode.ContainsKey('BGMStop') -or
        @($entries | Where-Object Indicator -match 'Choice|IntoChapter|IntoSegment').Count -ne 0) {
        throw 'Collected function families do not match the normalized catalog rules.'
    }
}

Write-Host 'Function catalog v2 checks passed.'
