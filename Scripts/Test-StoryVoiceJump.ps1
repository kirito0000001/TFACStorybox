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

$xaml = Read-Source 'MainWindow.xaml'
$story = Read-Source 'MainWindow.Story.cs'
$media = Read-Source 'MainWindow.Story.Media.cs'
$textTool = Read-Source 'MainWindow.Workbench.TextTool.cs'

# 1) 「本句」语音行是入口：不再是 IsReadOnly="True"，调试模式才只读。
if ($xaml -notmatch 'x:Name="StoryVoiceRow"') {
    Add-Issue '本句面板的语音行必须有 x:Name="StoryVoiceRow"，否则没法做点击入口。'
}
if ($xaml -notmatch 'Click="StoryVoiceRow_Click"') {
    Add-Issue '语音行必须挂 StoryVoiceRow_Click。'
}
$voiceRowMatch = [regex]::Match($xaml, 'x:Name="StoryVoiceRow"[\s\S]{0,600}?/>')
if (-not $voiceRowMatch.Success) {
    Add-Issue '没找到语音行 XAML 块。'
}
elseif ($voiceRowMatch.Value -match 'IsReadOnly="True"') {
    Add-Issue '语音行不能再写死 IsReadOnly="True"：那会把点击入口关掉。'
}
if ($story -notmatch 'StoryVoiceRow\.IsReadOnly = _isStoryDebugModeEnabled') {
    Add-Issue '语音行必须跟随调试模式只读。'
}

# 2) 点击：先落盘，再只重载当前章节，清掉旧筛选，开语音页并定位。
if ($media -notmatch 'StoryVoiceRow_Click' -or
    $media -notmatch 'OpenVoiceToolForCurrentStoryRowAsync') {
    Add-Issue '剧情编辑器必须提供「语音」行的跳转处理。'
}
if ($media -notmatch 'FlushAsync') {
    Add-Issue '跳语音页前必须先把剧情文档落盘，否则新行 / 新文本定位不到。'
}
if ($media -notmatch 'ReloadProjectTextRowsForChapter\(chapter\)') {
    Add-Issue '跳语音页前必须只重载当前章节的文本行。'
}
if ($media -notmatch '_voiceRowFilter = VoiceRowFilter\.All') {
    Add-Issue '跳语音页前必须清掉旧筛选，否则目标行会被藏起来。'
}
if ($media -notmatch 'ExitVoiceBatchMode\(\)') {
    Add-Issue '跳语音页前必须退出批量选择，否则点语音按钮会变成"选中"。'
}
if ($media -notmatch 'OpenProjectTextTool\(ProjectTextToolMode\.Voice, chapter, fromStoryEditor: true\)') {
    Add-Issue '语音行必须打开文本语音页，并标记来源是剧情编辑器。'
}
if ($media -notmatch 'LocateProjectTextVoiceRow\(stableId, chapter\.Code\)') {
    Add-Issue '打开语音页后必须按 StableId 定位到这一句。'
}
if ($media -notmatch '\.StableId') {
    Add-Issue '定位必须用 StoryRow.StableId，不能用行号。'
}

# 3) 语音页定位：StableId + 滚到中间 + 短暂高亮。
if ($textTool -notmatch 'LocateProjectTextVoiceRow') {
    Add-Issue '语音页必须提供 LocateProjectTextVoiceRow。'
}
if ($textTool -notmatch 'StableRowId') {
    Add-Issue '语音页定位必须匹配 ProjectTextRow.StableRowId。'
}
if ($textTool -notmatch 'StartBringIntoView' -or
    $textTool -notmatch 'BringIntoViewOptions') {
    Add-Issue '定位后必须把目标行滚进视野（StartBringIntoView）。'
}
if ($textTool -notmatch '_voiceLocatedRowHighlight' -or
    $textTool -notmatch 'BorderBrush = Application\.Current\.Resources\["AccentFillColorDefaultBrush"\]') {
    Add-Issue '定位后必须给目标行一个短暂高亮，方便一眼看到。'
}
if ($textTool -notmatch 'ClearVoiceLocateHighlight') {
    Add-Issue '高亮必须能收掉（重铺 / 超时都要清）。'
}

# 4) 返回：从剧情编辑器来的，回编辑器并回到同一句。
if ($textTool -notmatch 'bool fromStoryEditor = false') {
    Add-Issue 'OpenProjectTextTool 必须能区分"从剧情编辑器来"。'
}
if ($textTool -notmatch '_textToolOpenedFromStoryEditor' -or
    $textTool -notmatch '_textToolStoryReturnStableId') {
    Add-Issue '文本语音页必须记住来源与要回去的那一句。'
}
if ($textTool -notmatch 'ShowStoryEditorPageAsync\(storyChapter\)') {
    Add-Issue '从剧情编辑器来的返回键必须回到剧情编辑器。'
}
if ($textTool -notmatch 'NavigateToStoryRow\(index, rebuildPersistentState: true\)') {
    Add-Issue '回到剧情编辑器后必须按 StableId 回到原来那一句。'
}
if ($xaml -notmatch 'x:Name="ProjectTextToolBackButton"') {
    Add-Issue '文本语音页的返回按钮必须有 x:Name，才能按来源改提示。'
}

# 5) 旧的反向跳转（语音页 → 编辑器）不能被这次改动碰坏。
if ($textTool -notmatch 'OpenProjectTextRowInStoryEditorAsync') {
    Add-Issue '语音页 → 剧情编辑器的旧跳转必须保留。'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个语音跳转检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story voice jump checks passed.'
