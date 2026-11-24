$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Add-Issue([string]$message) {
    $issues.Add($message)
}

function Get-MethodBody([string]$source, [string]$signature) {
    $index = $source.IndexOf($signature, [StringComparison]::Ordinal)
    if ($index -lt 0) {
        return $null
    }

    $start = $index + $signature.Length
    $next = $source.IndexOf("`n    private ", $start, [StringComparison]::Ordinal)
    if ($next -lt 0) {
        $next = $source.IndexOf("`n    public ", $start, [StringComparison]::Ordinal)
    }
    if ($next -lt 0) {
        $next = $source.Length
    }

    return $source.Substring($start, $next - $start)
}

$browserPath = Join-Path $root 'MainWindow.AssetLibrary.Browser.cs'
$functionsPath = Join-Path $root 'MainWindow.AssetLibrary.Functions.cs'
$browser = Get-Content -Raw -Encoding UTF8 -LiteralPath $browserPath
$functions = Get-Content -Raw -Encoding UTF8 -LiteralPath $functionsPath

# 1) CategoryItems 只允许在 OpenAssetCategoryAsync 里压一次。
$openBody = Get-MethodBody $browser 'private async Task OpenAssetCategoryAsync(string key)'
if ($null -eq $openBody) {
    Add-Issue 'OpenAssetCategoryAsync was not found.'
} else {
    $categoryPushes = [regex]::Matches(
        $openBody,
        'PushAssetLayerEntry\s*\(\s*new AssetLibraryLayerEntry\s*\(\s*AssetLibraryLayerKind\.CategoryItems').Count
    if ($categoryPushes -ne 1) {
        Add-Issue "OpenAssetCategoryAsync must push CategoryItems exactly once (found $categoryPushes)."
    }
}

# 2) 函数 Fill 必须是纯视图：不扫章节、不后台跑、不压栈、不刷新自己。
$functionFillBody = Get-MethodBody $browser 'private void FillAssetBrowserWithFunctions'
if ($null -eq $functionFillBody) {
    Add-Issue 'FillAssetBrowserWithFunctions was not found.'
} else {
    if ($functionFillBody -match 'CollectFunctionsFromChapters|Task\.Run|QueueFunctionCollection|PushAssetLayerEntry|ResetAssetLayerStack|FillAssetBrowserWithFunctions\s*\(') {
        Add-Issue 'FillAssetBrowserWithFunctions must not scan chapters, start background work, push layers, or call itself.'
    }
    if ($functionFillBody -notmatch 'StoryFunctionService\.ReadFunctions') {
        Add-Issue 'FillAssetBrowserWithFunctions must read the library function JSON.'
    }
    if ($functionFillBody -notmatch 'SetAssetLibraryUpEnabled\(true\)') {
        Add-Issue 'FillAssetBrowserWithFunctions must enable the same Up button as other categories.'
    }
}

# 3) 所有分类 Fill 都不允许压栈；只有分类层自己可以重置栈底。
$fillMatches = [regex]::Matches($browser, 'private\s+(?:async\s+)?(?:Task|void)\s+(FillAssetBrowserWith\w+)\s*\(')
foreach ($match in $fillMatches) {
    $name = $match.Groups[1].Value
    $body = Get-MethodBody $browser $match.Value
    if ($null -eq $body) {
        continue
    }

    if ($body -match 'CollectFunctionsFromChapters|PushAssetLayerEntry') {
        Add-Issue "$name must not scan story chapters or push asset layers."
    }
    if ($name -ne 'FillAssetBrowserWithCategories' -and $body -match 'ResetAssetLayerStack') {
        Add-Issue "$name must not reset the asset layer stack."
    }
}

# 4) 分类页不能偷偷收集函数（这次卡顿/返回被盖的根因）。
$assetLibrarySources = Get-ChildItem -LiteralPath $root -Filter 'MainWindow.AssetLibrary*.cs' |
    ForEach-Object { Get-Content -Raw -Encoding UTF8 -LiteralPath $_.FullName }
if (($assetLibrarySources -join "`n") -match 'CollectFunctionsFromChapters') {
    Add-Issue 'Asset category code must not call CollectFunctionsFromChapters; collection belongs to an explicit action.'
}

# 5) 上一层必须走统一弹栈，不允许分类自己返回。
$upBody = Get-MethodBody $browser 'private async void AssetBrowser_UpRequested'
if ($null -eq $upBody) {
    Add-Issue 'AssetBrowser_UpRequested was not found.'
} elseif ($upBody -notmatch 'GoBackOneAssetLayerAsync') {
    Add-Issue 'AssetBrowser_UpRequested must go through GoBackOneAssetLayerAsync.'
}

# 6) 分类层是栈底：Up 关闭，重铺时只允许在非回放状态下重置。
$categoriesBody = Get-MethodBody $browser 'private void FillAssetBrowserWithCategories'
if ($null -eq $categoriesBody) {
    Add-Issue 'FillAssetBrowserWithCategories was not found.'
} else {
    if ($categoriesBody -notmatch 'SetAssetLibraryUpEnabled\(false\)') {
        Add-Issue 'FillAssetBrowserWithCategories must disable the Up button.'
    }
    if ($categoriesBody -notmatch '_suppressAssetLayerPush[\s\S]*?ResetAssetLayerStack') {
        Add-Issue 'FillAssetBrowserWithCategories must reset the layer stack only while not replaying.'
    }
}

# 7) 函数详情必须沿用 SettingRowButton 详情页，而不是旧的大弹窗。
if ($functions -notmatch 'FunctionDetailPage\.Visibility\s*=\s*Visibility\.Visible' -or
    $functions -notmatch 'PushAssetLayerEntry\(') {
    Add-Issue 'Function detail must be an asset layer page, not a dialog.'
}
if ($functions -match 'FunctionEditorDialogContent|CreateFunctionEditorContent') {
    Add-Issue 'Function detail must not use the old dialog editor.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) asset category navigation checks failed."
    exit 1
}

Write-Host 'Asset category navigation checks passed.'
