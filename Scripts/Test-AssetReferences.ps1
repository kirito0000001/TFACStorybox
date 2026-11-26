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

$viewers = Read-Source 'MainWindow.AssetLibrary.Viewers.cs'
$references = Read-Source 'MainWindow.AssetLibrary.References.cs'
$service = Read-Source 'Services\StoryAssetIndexSyncService.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 背景查看器不再自动扫引用；只在点击按钮时扫。
$openBody = Get-MethodBody $viewers 'private void ShowBackgroundImageViewerPage(string imagePath)'
if ($null -eq $openBody) {
    Add-Issue 'ShowBackgroundImageViewerPage was not found.'
} else {
    if ($openBody -match 'RefreshBackgroundImageViewerReferencesAsync') {
        Add-Issue 'Opening a background viewer must not scan references automatically.'
    }
    if ($openBody -notmatch 'ResetBackgroundReferencesUi') {
        Add-Issue 'Opening a background viewer must reset the manual reference state.'
    }
}
if ($references -notmatch 'BackgroundImageViewerFindReferencesButton_Click' -or
    $references -notmatch 'BgmFindReferencesButton_Click' -or
    $references -notmatch 'VideoFindReferencesButton_Click') {
    Add-Issue 'Manual reference button handlers are missing.'
}
# 查找引用覆盖三种音频：BGM 列、Scene 列、特殊音效/视频函数串。
if ($service -notmatch 'CollectSoundEffectReferences' -or
    $service -notmatch 'CollectVideoReferences' -or
    $service -notmatch 'SplitFunctionValues') {
    Add-Issue 'Story reference service must support function-based SFX/video references.'
}
if ($references -notmatch '"BGM"' -or
    $references -notmatch '"Scene"' -or
    $references -notmatch 'CollectSoundEffectReferences') {
    Add-Issue 'Audio reference lookup must cover BGM, Scene, and special sound effects.'
}

# 控件必须真的出现在操作区。
if ($xaml -notmatch 'x:Name="BgmFindReferencesButton"' -or
    $xaml -notmatch 'x:Name="BgmReferencesCard"' -or
    $xaml -notmatch 'x:Name="VideoFindReferencesButton"' -or
    $xaml -notmatch 'x:Name="VideoReferencesCard"' -or
    $xaml -notmatch 'x:Name="BackgroundImageViewerFindReferencesButton"' -or
    $xaml -notmatch 'x:Name="BackgroundImageViewerReferencesCard"') {
    Add-Issue 'Reference buttons/cards are missing from the asset detail XAML.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) asset reference checks failed."
    exit 1
}

Write-Host 'Asset reference checks passed.'
