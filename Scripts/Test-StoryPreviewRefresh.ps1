$ErrorActionPreference = 'Stop'

# 剧情编辑器预览：**快速切句时素材不换**（2026-12-04 用户报，点快了百分百复现）。
#
# 【根因】"这一格已经画成什么"的 key 记在了 **await 解码之前**。
#   快速切句 → RefreshStoryPreviewAsync 取消上一次的 token
#            → 解码在 ThrowIfCancellationRequested 处退出
#            → **图还是旧的，key 却已经记成新的**
#   下次回到这一句：key 相同 + Source/Child 非空 → 直接 return → 永远停在错的那张。
#   慢慢点不会取消，所以不触发 —— 正好对上"只有慢慢点才正常"。
#
# 【正确顺序】先画成功，再记 key；被取消就什么都不记（并清掉半成品）。

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[int]]::new()
$messages = [System.Collections.Generic.List[string]]::new()

function Read-Source([string]$relativePath) {
    $path = Join-Path $root $relativePath
    if (-not (Test-Path -LiteralPath $path)) {
        $messages.Add("Missing file: $relativePath")
        return ''
    }

    return Get-Content -Raw -Encoding UTF8 -LiteralPath $path
}

$preview = Read-Source 'MainWindow.Story.Preview.cs'

# --- 1. 背景：key 必须在 await 之后 ---
$bgBody = [regex]::Match(
    $preview,
    '(?s)private async Task SetStoryBackgroundAsync.*?(?=\r?\n        private )').Value
if ($bgBody.Length -eq 0) {
    $messages.Add('SetStoryBackgroundAsync not found.')
}
else {
    $awaitIndex = $bgBody.IndexOf('await LoadStoryPreviewImageAsync')
    $keyIndex = $bgBody.LastIndexOf('_storyBackgroundPreviewKey = path;')
    if ($awaitIndex -lt 0) {
        $messages.Add('Background preview must still await LoadStoryPreviewImageAsync.')
    }
    elseif ($keyIndex -lt 0) {
        $messages.Add('Background preview must record _storyBackgroundPreviewKey.')
    }
    elseif ($keyIndex -lt $awaitIndex) {
        $messages.Add('Background key must be recorded AFTER the image loads: recording it first leaves a stale key when the refresh is cancelled.')
    }
}

# --- 2. 立绘：key 必须在整格画完之后，且取消时要回滚 ---
$charBody = [regex]::Match(
    $preview,
    '(?s)private async Task SetStoryCharacterPreviewAsync.*?(?=\r?\n        private )').Value
if ($charBody.Length -eq 0) {
    $messages.Add('SetStoryCharacterPreviewAsync not found.')
}
else {
    if ($charBody -notmatch 'var completed = false;') {
        $messages.Add('Character preview must track whether the cell actually finished painting.')
    }
    if ($charBody -notmatch 'finally[\s\S]{0,600}?if \(completed\)') {
        $messages.Add('Character preview must only record its key when painting completed.')
    }
    if ($charBody -notmatch 'slot\.Child = null;') {
        $messages.Add('A cancelled character cell must drop its half-painted child, or the next refresh treats it as done.')
    }
    # key 不能在 await 之前就写死。
    # 例外：「无角色 / 没素材库」那条提前返回分支，它没有图要解，画完即可记，属正常。
    $firstAwait = $charBody.IndexOf('await LoadStoryPreviewImageAsync')
    $earlyReturnKey = [regex]::Match(
        $charBody,
        '(?s)grid\.Children\.Add\(label\);\s*(?://[^\r\n]*\r?\n\s*)*_storyCharacterPreviewKeys\[previewSlotIndex\] = previewKey;\s*return;')
    $firstKeyWrite = if ($earlyReturnKey.Success) { -1 } else { $charBody.IndexOf('_storyCharacterPreviewKeys[previewSlotIndex] = previewKey;') }
    if ($firstAwait -gt 0 -and $firstKeyWrite -gt 0 -and $firstKeyWrite -lt $firstAwait) {
        $messages.Add('Character key must not be recorded before the images finish loading.')
    }
}

# --- 3. 取消必须仍然能抛出（别被 catch 全吃掉变成静默成功）---
if ($preview -notmatch 'catch \(OperationCanceledException\) when \(cancellationToken\.IsCancellationRequested\)') {
    $messages.Add('RefreshStoryPreviewAsync must still swallow cancellation explicitly (and only cancellation).')
}

if ($messages.Count -gt 0) {
    $messages | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($messages.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story preview refresh checks passed.'
