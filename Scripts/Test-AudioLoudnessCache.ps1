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
    $next = $source.IndexOf("`n        private ", $start, [StringComparison]::Ordinal)
    if ($next -lt 0) {
        $next = $source.Length
    }

    return $source.Substring($start, $next - $start)
}

$audioPath = Join-Path $root 'MainWindow.AssetLibraryAudio.cs'
$cachePath = Join-Path $root 'Services\Audio\BgmLoudnessCacheService.cs'
$audio = Get-Content -Raw -Encoding UTF8 -LiteralPath $audioPath
$cache = Get-Content -Raw -Encoding UTF8 -LiteralPath $cachePath

$findBody = Get-MethodBody $audio 'private BgmLoudnessCacheEntry? FindCachedBgmLoudness(string path)'
if ($null -eq $findBody) {
    Add-Issue 'FindCachedBgmLoudness was not found.'
} else {
    if ($findBody -notmatch 'ProfileFor\(_playingAudioKind\)\.Signature') {
        Add-Issue 'FindCachedBgmLoudness must use the current audio kind signature, not the previous profile.'
    }
    if ($findBody -notmatch 'FindFreshIgnoringTarget') {
        Add-Issue 'FindCachedBgmLoudness must fall back to the same-file cache when the target changed.'
    }
}

# 先查缓存，再按缓存里的声音种类更新 profile；顺序反了就会永远 miss。
$loadIndex = $audio.IndexOf('private async Task LoadBgmDetailAsync', [StringComparison]::Ordinal)
$findIndex = $audio.IndexOf('var cachedEntry = FindCachedBgmLoudness(path);', $loadIndex, [StringComparison]::Ordinal)
$profileIndex = $audio.IndexOf('_audioLevelProfile = ProfileFor(_playingAudioKind', $loadIndex, [StringComparison]::Ordinal)
if ($loadIndex -lt 0 -or $findIndex -lt 0 -or $profileIndex -lt 0 -or $findIndex -gt $profileIndex) {
    Add-Issue 'LoadBgmDetailAsync must find the cached entry before switching the audio level profile.'
}

if ($cache -notmatch 'FindFreshIgnoringTarget') {
    Add-Issue 'BgmLoudnessCacheService must expose a target-agnostic same-file lookup.'
}
if ($cache -notmatch 'FindEntryInDocument') {
    Add-Issue 'BgmLoudnessCacheService must share file-fingerprint validation between lookups.'
}
if ($cache -notmatch 'ReadDocument[\s\S]*?document\.TargetLufs = targetLufs') {
    Add-Issue 'Cache upsert must preserve old entries instead of discarding them when target changes.'
}
if ($cache -notmatch 'SoundCategory') {
    Add-Issue 'Cache entries must keep the selected sound category.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) audio loudness cache checks failed."
    exit 1
}

Write-Host 'Audio loudness cache checks passed.'
