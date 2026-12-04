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
    # key 不能在「图片解码那一段」里写。
    # 两个合法位置：
    #   ① 无角色/没素材库的提前返回分支（在 foreach 之前，不需要解码）；
    #   ② finally 里（整格画完之后）。
    # 非法：夹在 foreach 和它后面那个 finally 之间 —— 那说明又变成"先记 key 再解码"了。
    $foreachIndex = $charBody.IndexOf('foreach (var imagePath')
    # 只找 foreach **之后**的 finally（方法里可能还有更早的 finally 块）。
    $finallyIndex = if ($foreachIndex -ge 0) { $charBody.IndexOf('finally', $foreachIndex) } else { -1 }
    if ($foreachIndex -gt 0 -and $finallyIndex -gt $foreachIndex) {
        foreach ($m in [regex]::Matches($charBody, '_storyCharacterPreviewKeys\[previewSlotIndex\] = previewKey;')) {
            if ($m.Index -gt $foreachIndex -and $m.Index -lt $finallyIndex) {
                $messages.Add('Character key is recorded before the images finish loading (between foreach and finally).')
                break
            }
        }
    }
    else {
        $messages.Add('Could not locate the paint loop / finally block in SetStoryCharacterPreviewAsync.')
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
