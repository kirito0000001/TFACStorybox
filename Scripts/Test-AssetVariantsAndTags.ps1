$ErrorActionPreference = 'Stop'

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

function Get-MethodBody([string]$source, [string]$signature) {
    $index = $source.IndexOf($signature, [StringComparison]::Ordinal)
    if ($index -lt 0) {
        return $null
    }

    $start = $index + $signature.Length
    $rest = $source.Substring($start)
    $next = [regex]::Match($rest, "\n\s{4,8}(?:private|public|internal)\s")
    if ($next.Success) {
        return $rest.Substring(0, $next.Index)
    }

    return $rest
}

$grouping = Read-Source 'Services\AssetVariantGroupingService.cs'
$metadata = Read-Source 'Services\AssetMetadataService.cs'
$tags = Read-Source 'MainWindow.AssetTags.cs'
$variants = Read-Source 'MainWindow.AssetLibrary.Variants.cs'
$browser = Read-Source 'MainWindow.AssetLibrary.Browser.cs'
$detail = Read-Source 'MainWindow.AssetLibrary.CharacterDetail.cs'
$utilities = Read-Source 'MainWindow.AssetLibrary.Utilities.cs'
$viewers = Read-Source 'MainWindow.AssetLibrary.Viewers.cs'
$video = Read-Source 'MainWindow.AssetLibrary.Video.cs'
$audio = Read-Source 'MainWindow.AssetLibraryAudio.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 差分：文件名 '-' 规则，泛化到背景、音频、视频和立绘图层。
if ($grouping -notmatch "remark\[index\] == '-'" -or $grouping -notmatch "remark\[index\] == '－'") {
    Add-Issue 'Variant grouping must recognize both half-width and full-width hyphen separators.'
}
if ($grouping -notmatch 'atom\.Paths\.Count\s*>=\s*2') {
    Add-Issue 'Only groups with at least two assets may collapse.'
}
if ($grouping -notmatch 'BuildGroups\(' -or $grouping -notmatch 'remarkSelector') {
    Add-Issue 'Variant grouping must accept a per-category remark selector.'
}
if ($utilities -notmatch 'IsVariantsExpanded\("backgrounds"\)' -or
    $utilities -notmatch 'IsVariantsExpanded\("props"\)' -or
    $utilities -notmatch 'AssetVariantGroupingService\.BuildGroups') {
    Add-Issue 'Background and prop cards must both use the shared variant grouping.'
}
if ($browser -notmatch 'AssetVariantGroupingService\.BuildGroups' -or
    $browser -notmatch 'IsVariantsExpanded\(categoryKey\)') {
    Add-Issue 'Audio card grid must group by remark and support expand-all.'
}
if ($video -notmatch 'AssetVariantGroupingService\.BuildGroups' -or
    $video -notmatch 'IsVariantsExpanded\("videos"\)') {
    Add-Issue 'Video card grid must group by remark and support expand-all.'
}
if ($utilities -notmatch 'IsVariantsExpanded\("backgrounds"\) \|\| !group\.IsVariantGroup' -or
    $browser -notmatch 'IsVariantsExpanded\(categoryKey\) \|\| !group\.IsVariantGroup' -or
    $video -notmatch 'IsVariantsExpanded\("videos"\) \|\| !group\.IsVariantGroup') {
    Add-Issue 'Single assets must keep the normal single-file context menu even while the category is collapsed.'
}
if ($viewers -notmatch 'GetImageSetVariantCategoryKey' -or
    $viewers -notmatch 'AssetVariantGroup') {
    Add-Issue 'Background/prop viewer navigation must use the shared variant group.'
}
if ($variants -notmatch '_expandedVariantCategories' -or
    $variants -notmatch '"backgrounds" or "props" or "music" or "ambient" or "soundeffects" or "videos" or PortraitLayerVariantCategoryKey' -or
    $variants -notmatch 'PortraitLayerVariantCategoryKey' -or
    $variants -notmatch 'IsCurrentPortraitLayerGrid') {
    Add-Issue 'Variant expansion state must be session-scoped per supported category, including portrait layers.'
}
if ($detail -notmatch 'AssetVariantGroupingService\.BuildGroups' -or
    $detail -notmatch 'AttachVariantCardInteractions' -or
    $detail -notmatch 'PortraitLayerVariantCategoryKey') {
    Add-Issue 'Portrait layer cards must reuse background-style variant grouping and group-card interactions.'
}

# 2) 标签元数据：一份文件、路径键、无索引、无 group/variant，丢失条目可保留。
if ($metadata -notmatch 'GetAssetMetadataPath') {
    Add-Issue 'Tag metadata must use the toolbox Tools/asset-metadata.json path.'
}
if ($metadata -match '\[JsonPropertyName\("group"\)\]|\[JsonPropertyName\("variant"\)\]') {
    Add-Issue 'Variant grouping must stay filename-based; metadata must not store group/variant.'
}
if ($metadata -notmatch 'GetRelativePath' -or $metadata -notmatch 'MigratePaths') {
    Add-Issue 'Tag metadata must key assets by relative path and support rename migration.'
}
if ($metadata -notmatch 'GetTagsInFolder' -or $metadata -notmatch 'File\.Exists') {
    Add-Issue 'Category tag lists must ignore metadata entries whose files are gone.'
}
$editing = Read-Source 'MainWindow.AssetLibrary.Editing.cs'
$audioOrder = Read-Source 'MainWindow.AssetLibrary.AudioOrder.cs'
$dragDrop = Read-Source 'MainWindow.AssetLibrary.DragDrop.cs'
if ($editing -notmatch 'MigrateAssetTagPath' -or
    $editing -notmatch 'MigrateAssetTagPaths' -or
    $audioOrder -notmatch 'MigrateAssetTagPaths' -or
    $dragDrop -notmatch 'MigrateAssetTagPaths' -or
    $video -notmatch 'MigrateAssetTagPath' -or
    $video -notmatch 'MigrateAssetTagPaths') {
    Add-Issue 'Every file rename/delete/reorder chain must migrate tag keys.'
}
if ($metadata -notmatch 'Version' -or $metadata -notmatch 'Tags' -or $metadata -notmatch 'Assets') {
    Add-Issue 'Tag metadata document must carry version, tag definitions, and asset assignments.'
}

# 3) 顶栏漏斗：搜索 + 标签筛选，不常驻。
if ($xaml -notmatch 'x:Name="AssetLibraryFilterButton"' -or
    $xaml -notmatch 'x:Name="AssetLibraryFilterSearchBox"' -or
    $xaml -notmatch 'x:Name="AssetLibraryFilterTagsPanel"' -or
    $xaml -notmatch 'x:Name="AssetVariantSettingsSection"' -or
    $xaml -notmatch 'Toggled="ExpandAllVariantsToggleSwitch_Toggled"') {
    Add-Issue 'Asset library must expose the filter flyout and per-category expand-all switch.'
}
if ($tags -notmatch 'AssetLibraryFilterFlyout_Opened' -or
    $tags -notmatch 'MatchesAssetFilter' -or
    $tags -notmatch 'SetCardFilter') {
    Add-Issue 'Filter flyout must filter existing cards live.'
}

# 4) 分类卡右键第一项叫「标签」，不是总管理弹窗。
if ($browser -notmatch 'CreateMenuItem\(\s*"标签"' -or
    $browser -notmatch 'ShowAssetCategoryTagManagerAsync') {
    Add-Issue 'Category card context menu must expose the 标签 item.'
}
if ($tags -notmatch 'ShowAssetCategoryTagManagerAsync' -or
    $tags -notmatch 'RenameTag' -or
    $tags -notmatch 'SetTagColor') {
    Add-Issue 'Category tag manager must allow rename and recolor.'
}

# 5) 详情页打标：BGM / 视频 / 背景（道具共用背景查看器）。
if ($xaml -notmatch 'x:Name="BgmTagStrip"' -or
    $xaml -notmatch 'x:Name="VideoTagStrip"' -or
    $xaml -notmatch 'x:Name="BackgroundImageViewerTagStrip"') {
    Add-Issue 'Tag strips must exist in BGM, video, and background/prop detail pages.'
}
if ($tags -notmatch 'BgmTagStrip_EditRequested' -or
    $tags -notmatch 'VideoTagStrip_EditRequested' -or
    $tags -notmatch 'BackgroundImageViewerTagStrip_EditRequested') {
    Add-Issue 'Detail tag strips must open the shared tag editor.'
}

# 6) 颜色只作用于文字，不铺彩色底色。
if ($tags -notmatch 'GetReadableTextColor' -or
    $metadata -notmatch 'TagColorUtility') {
    Add-Issue 'Tag colors must be text colors with theme-aware readability.'
}
if ($grouping -match 'similarity|perceptual|Levenshtein') {
    Add-Issue 'Variant grouping must not use image similarity heuristics.'
}

# 7) 导入命名：源文件名里的下划线要当差分分隔符（换成 '-'）。
# 画师习惯用 艾影漫画_1 / _2 命名一组图；下划线原来是直接删掉的，
# 于是导入后变成 艾影漫画1..6 六张互不相干的散卡（2026-12-12 用户报）。
# 分组规则只认 '-' / 括号，所以清洗时就必须把它转成分隔符。
$text = Read-Source 'Services\TextUtility.cs'
$sanitizeBody = Get-MethodBody $text 'public static string SanitizeRemark(string remark)'
if ($null -eq $sanitizeBody) {
    Add-Issue 'SanitizeRemark was not found.'
} elseif ($sanitizeBody -notmatch "Replace\('_', '-'\)") {
    Add-Issue 'SanitizeRemark must turn underscores into the variant separator (-), otherwise imported sequences become loose cards.'
}
if ((Read-Source 'Services\ImageSetService.cs') -notmatch 'TextUtility\.SanitizeRemark') {
    Add-Issue 'Image import must route the source file name through SanitizeRemark.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) asset variant/tag checks failed."
    exit 1
}

Write-Host 'Asset variant/tag checks passed.'
