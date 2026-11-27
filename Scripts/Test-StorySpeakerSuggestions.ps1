$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$xaml = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.xaml')
$code = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.Story.TextEditing.cs')
$issues = [System.Collections.Generic.List[string]]::new()

# 2026-11-24 起说话人改成"整行按钮 → 选择弹窗"（点一下角色直接生效，手写名字才需要「应用」）。
# 旧的 AutoSuggestBox 下拉建议/展开时机那一套已经删掉，这里钉新交互的几条硬约束。

if ($xaml -notmatch '<controls:SettingRowButton[\s\S]*?x:Name="StorySpeakerButton"[\s\S]*?Click="StorySpeakerButton_Click"') {
    $issues.Add('Current speaker must be the whole-row button that opens the picker.')
}
if ($xaml -match 'x:Name="StorySpeakerTextBox"') {
    $issues.Add('The old free-entry AutoSuggestBox must stay removed.')
}
if ($code -notmatch 'BuildStorySpeakerNameSuggestions[\s\S]*?ResolveStoryCharacter[\s\S]*?Value\s*=\s*character\?\.Code[\s\S]*?DisplayName\s*=\s*character\?\.Name[\s\S]*?SecondaryText\s*=\s*character\?\.Code\s*\?\?\s*"nullptr"') {
    $issues.Add('Speaker candidates must canonicalize character-backed names to codes and label custom names as nullptr.')
}
if ($code -notmatch 'BuildStorySpeakerNameSuggestions[\s\S]*?GroupBy[\s\S]*?UsageCount[\s\S]*?OrderByDescending[\s\S]*?ThenBy') {
    $issues.Add('Speaker candidates must be ranked by usage count in the current chapter.')
}
if ($code -notmatch 'StorySpeakerButton_Click[\s\S]*?ItemClick[\s\S]*?CommitFromList[\s\S]*?Hide\(\)') {
    $issues.Add('A single click on a candidate must apply it and close the picker.')
}
if ($code -notmatch 'ApplyFilter[\s\S]*?DisplayName\.Contains[\s\S]*?Value\.Contains[\s\S]*?SecondaryText\.Contains') {
    $issues.Add('Typing must filter by display name, code and custom text while preserving free input.')
}
if ($code -notmatch 'ApplyStorySpeakerSelection[\s\S]*?CaptureStoryRowUndoState[\s\S]*?ScheduleStoryRowSave') {
    $issues.Add('Applying a speaker must capture undo before writing and save the row.')
}
if ($code -notmatch 'PlaceholderText = "输入以搜索或新建名称"') {
    $issues.Add('The speaker picker input must use the search-or-new-name placeholder.')
}
if ($code -notmatch 'PlaceholderText = "输入以搜索或新建名称"[\s\S]*?Text = string\.Empty') {
    $issues.Add('The speaker picker input must start empty instead of prefilled with the current speaker.')
}
if ($code -match '点一下角色直接使用|content\.Children\.Add\(hint\)') {
    $issues.Add('The long hint under the speaker input must stay removed: it widens the dialog.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story speaker picker checks passed.'
