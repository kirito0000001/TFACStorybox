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

$grouping = Read-Source 'Services\BackgroundVariantGroupingService.cs'
$mode = Read-Source 'MainWindow.AssetLibrary.BackgroundVariants.cs'
$utilities = Read-Source 'MainWindow.AssetLibrary.Utilities.cs'
$viewers = Read-Source 'MainWindow.AssetLibrary.Viewers.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 分组规则必须是显式分隔符，不做图像相似度/词典猜测。
if ($grouping -notmatch "remark\[index\] == '-'" -or $grouping -notmatch "remark\[index\] == '－'") {
    Add-Issue 'Grouping must recognize both half-width and full-width hyphen separators.'
}
if ($grouping -notmatch 'atom\.Paths\.Count\s*>=\s*2') {
    Add-Issue 'Only groups with at least two images may collapse.'
}
if ($grouping -notmatch 'BuildGroups\(' -or $grouping -notmatch 'IsVariantGroup') {
    Add-Issue 'BuildGroups must only collapse real variant groups.'
}

# 2) 模式切换是纯视图：不许规范化、写素材库、触发剧情同步。
$setBody = Get-MethodBody $mode 'private void SetBackgroundVariantsExpanded(bool expanded, string? anchorImagePath = null)'
if ($null -eq $setBody) {
    Add-Issue 'SetBackgroundVariantsExpanded was not found.'
} else {
    if ($setBody -notmatch 'FillAssetBrowserWithBackgroundsAsync') {
        Add-Issue 'Mode switch must rebuild the background card grid.'
    }
    if ($setBody -match 'TouchAssetLibraryLastEditedAt|RequestDelayedRefresh|NormalizeBackgroundImagesAsync|RunAssetLibraryLoad\(RefreshCurrentAssetCategoryAsync') {
        Add-Issue 'Mode switch must not normalize files, touch library metadata, or trigger story/sync refresh.'
    }
}

# 3) 卡片：折叠模式按组铺卡，组卡有数量角标，右键只有查看/展开。
if ($utilities -notmatch 'BackgroundVariantGroupingService\.BuildGroups') {
    Add-Issue 'BuildBackgroundImageCards must group background variants.'
}
if ($utilities -notmatch '\$"\{group\.Paths\.Count\} 张"') {
    Add-Issue 'Grouped background cards must show a variant count badge.'
}
$groupCardBody = Get-MethodBody $utilities 'private void AttachBackgroundVariantCardInteractions(Button card, BackgroundVariantGroup group)'
if ($null -eq $groupCardBody) {
    Add-Issue 'AttachBackgroundVariantCardInteractions was not found.'
} else {
    if ($groupCardBody -notmatch '查看差分' -or $groupCardBody -notmatch '展开所有背景') {
        Add-Issue 'Group card context menu must contain 查看差分 and 展开所有背景.'
    }
    if ($groupCardBody -match 'CreateMenuItem\("(?:删除|替换素材|移动素材|设置备注)"') {
        Add-Issue 'Group card context menu must not expose per-image destructive actions.'
    }
    if ($groupCardBody -notmatch 'SetBackgroundVariantsExpanded\(true,\s*group\.CoverPath\)') {
        Add-Issue 'Group card 展开所有背景 must keep the group cover as the scroll anchor.'
    }
}

# 4) 查看器：折叠组只在组内翻，单张/展开模式走整个目录；引用统计仍用全局 BGindex。
$navBody = Get-MethodBody $viewers 'private (IReadOnlyList<string> Paths, int Index, string? GroupLabel) GetBackgroundImageViewerNavigationState()'
if ($null -eq $navBody) {
    Add-Issue 'GetBackgroundImageViewerNavigationState was not found.'
} else {
    if ($navBody -notmatch '_isBackgroundVariantsExpanded' -or
        $navBody -notmatch 'BuildGroups\(' -or
        $navBody -notmatch 'SelectMany') {
        Add-Issue 'Viewer navigation must expand group members in card order while collapsed.'
    }
    if ($navBody -notmatch 'group\.Paths\.Count') {
        Add-Issue 'Group position text must use the group member count, not the flattened total.'
    }
}
$adjacentBody = Get-MethodBody $viewers 'private void ShowAdjacentBackgroundImage(int direction)'
if ($null -eq $adjacentBody) {
    Add-Issue 'ShowAdjacentBackgroundImage was not found.'
} elseif ($adjacentBody -match 'ImageSetService\.GetFilePaths') {
    Add-Issue 'ShowAdjacentBackgroundImage must use the shared navigation state, not a flat folder list.'
}
if ($viewers -notmatch 'CollectAssetReferences\(assetLibrary,\s*"BGindex",\s*assetIndex\)') {
    Add-Issue 'Reference lookup must use the global BGindex, not the group-local index.'
}
if ($viewers -notmatch 'CardTagMatchesPath' -or $viewers -notmatch 'BackgroundVariantGroup group') {
    Add-Issue 'Closing the viewer must be able to scroll back to a grouped card.'
}

# 5) 设置面板按位置显示：第一层小预览，背景图网格展开开关，其余位置没有专属设置。
if ($xaml -notmatch 'x:Name="AssetLibraryPortraitPreviewSettingsSection"') {
    Add-Issue 'XAML is missing the contextual portrait-preview settings section.'
}
if ($xaml -notmatch 'x:Name="BackgroundVariantSettingsSection"' -or
    $xaml -notmatch 'x:Name="ExpandAllBackgroundsToggleSwitch"' -or
    $xaml -notmatch 'Toggled="ExpandAllBackgroundsToggleSwitch_Toggled"') {
    Add-Issue 'XAML is missing the background variant settings switch.'
}
if ($xaml -notmatch 'x:Name="AssetLibraryNoContextSettingsText"') {
    Add-Issue 'XAML is missing the no-context settings hint.'
}
if ($mode -notmatch 'AssetLibraryPortraitPreviewSettingsSection\.Visibility' -or
    $mode -notmatch 'BackgroundVariantSettingsSection\.Visibility') {
    Add-Issue 'Settings sections must be toggled by the current location.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) background variant checks failed."
    exit 1
}

Write-Host 'Background variant checks passed.'
