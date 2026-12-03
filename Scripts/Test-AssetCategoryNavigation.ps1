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
    $rest = $source.Substring($start)
    # 下一个成员（4~8 空格缩进的 private/public/internal）就是本方法体的结尾。
    # 以前只认 4 空格，8 空格缩进的分布文件会把后面几个方法一起吞进来，规则会误判。
    $next = [regex]::Match($rest, "\n\s{4,8}(?:private|public|internal)\s")
    if ($next.Success) {
        return $rest.Substring(0, $next.Index)
    }

    return $rest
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
    if ($functionFillBody -notmatch 'SetAssetLibraryBackEnabled\(true\)') {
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
$assetLibraryFiles = Get-ChildItem -LiteralPath $root -Filter 'MainWindow.AssetLibrary*.cs' |
    ForEach-Object { Get-Content -Raw -Encoding UTF8 -LiteralPath $_.FullName }
if (($assetLibrarySources -join "`n") -match 'CollectFunctionsFromChapters') {
    Add-Issue 'Asset category code must not call CollectFunctionsFromChapters; collection belongs to an explicit action.'
}

# 5) 上一层必须走统一弹栈，不允许分类自己返回。
$upBody = Get-MethodBody $browser 'private async void AssetBrowser_BackRequested'
if ($null -eq $upBody) {
    Add-Issue 'AssetBrowser_BackRequested was not found.'
} elseif ($upBody -notmatch 'GoBackOneAssetLayerAsync') {
    Add-Issue 'AssetBrowser_BackRequested must go through GoBackOneAssetLayerAsync.'
}

# 6) 分类层是栈底：Up 关闭，重铺时只允许在非回放状态下重置。
$categoriesBody = Get-MethodBody $browser 'private void FillAssetBrowserWithCategories'
if ($null -eq $categoriesBody) {
    Add-Issue 'FillAssetBrowserWithCategories was not found.'
} else {
    if ($categoriesBody -notmatch 'SetAssetLibraryBackEnabled\(false\)') {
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

# 8) 卡片区可见性只归导航层：Fill* 里**不许**无条件 SetCardsVisible(true)。
#    允许条件式（分类页那种 SetCardsVisible(!IsAssetDetailLayerOnTop)）。
#    背景：详情页是盖在卡片区上面的一层，Fill 顺手把卡片区打开的话，"详情页里编辑完刷新"
#    就会把底层翻出来、和详情页重叠（2026-11-25 用户报的界面重叠）。
$assetLibraryFiles = Get-ChildItem -LiteralPath $root -Filter 'MainWindow.AssetLibrary*.cs'
$checkedFillMethods = 0
foreach ($file in $assetLibraryFiles) {
    $source = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName
    foreach ($match in [regex]::Matches($source, 'private\s+(?:async\s+)?(?:Task|void)\s+(Fill\w+)\s*\(')) {
        $body = Get-MethodBody $source $match.Value
        if ($null -eq $body) {
            continue
        }

        $checkedFillMethods++
        # 先剥掉行内注释：注释里提到 SetCardsVisible(true) 是在警告别人别写，不算违规。
        $codeOnly = ($body -split "`n" | ForEach-Object { ($_ -split '//')[0] }) -join "`n"
        if ($codeOnly -match 'SetCardsVisible\(\s*true\s*\)') {
            Add-Issue "$($match.Groups[1].Value) must not call SetCardsVisible(true); card visibility belongs to ShowAssetBrowserLayer / the category page."
        }
    }
}
if ($checkedFillMethods -eq 0) {
    Add-Issue 'No Fill* method was found to check card visibility ownership.'
}

# 9) 相反的一侧：导航层必须还握着"显示卡片区"这件事，判据也要在。
$showLayerBody = Get-MethodBody $browser 'private void ShowAssetBrowserLayer'
if ($null -eq $showLayerBody) {
    Add-Issue 'ShowAssetBrowserLayer was not found.'
} elseif ($showLayerBody -notmatch 'SetCardsVisible\(true\)') {
    Add-Issue 'ShowAssetBrowserLayer must show the card area; that is where visibility belongs.'
}
if ($browser -notmatch 'private bool IsAssetDetailLayerOnTop') {
    Add-Issue 'IsAssetDetailLayerOnTop guard was not found; category page cannot know whether a detail layer is covering the browser.'
}

# 分类 key 的白名单必须和 OpenAssetCategoryAsync 里的 switch 说同一件事。
#
# 【为什么查这个】恢复"上次停在哪个分类"要靠白名单先筛一遍（分类可能被改名/删掉）。
# 只改 switch 不改白名单，恢复会指向一个不存在的分类；只改白名单不改 switch，
# 点了会落到 default 只说一句"还没迁移"。
if ($browser -notmatch 'KnownAssetCategoryKeys') {
    Add-Issue 'KnownAssetCategoryKeys was not found; restoring the last asset category needs a validated key list.'
}
else {
    $listMatch = [regex]::Match($browser, 'KnownAssetCategoryKeys\s*=\s*\[([\s\S]*?)\]')
    if (-not $listMatch.Success) {
        Add-Issue 'KnownAssetCategoryKeys must be an array initializer so the switch cases can be compared.'
    }
    else {
        $listed = [regex]::Matches($listMatch.Groups[1].Value, '"([^"]+)"') |
            ForEach-Object { $_.Groups[1].Value } |
            Sort-Object
        $switchBody = [regex]::Match($browser, 'private async Task OpenAssetCategoryAsync\(string key\)([\s\S]*?)private ')
        if ($switchBody.Success) {
            $cased = [regex]::Matches($switchBody.Groups[1].Value, 'case\s+"([^"]+)"') |
                ForEach-Object { $_.Groups[1].Value } |
                Sort-Object -Unique
            $onlyListed = Compare-Object $listed $cased -PassThru |
                Where-Object { $_ -notin $cased }
            $onlyCased = Compare-Object $listed $cased -PassThru |
                Where-Object { $_ -notin $listed }
            if ($onlyListed) {
                Add-Issue "KnownAssetCategoryKeys has keys the switch does not handle: $($onlyListed -join ', ')"
            }
            if ($onlyCased) {
                Add-Issue "OpenAssetCategoryAsync handles keys missing from KnownAssetCategoryKeys: $($onlyCased -join ', ')"
            }
        }
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) asset category navigation checks failed."
    exit 1
}

Write-Host 'Asset category navigation checks passed.'
