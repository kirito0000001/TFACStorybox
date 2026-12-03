$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Read-Source([string]$relativePath) {
    $path = Join-Path $root $relativePath
    if (-not (Test-Path -LiteralPath $path)) {
        $issues.Add("Missing file: $relativePath")
        return ''
    }

    return Get-Content -Raw -Encoding UTF8 -LiteralPath $path
}

$xaml = Read-Source 'MainWindow.xaml'
$code = Read-Source 'MainWindow.Story.TextEditing.cs'
$service = Read-Source 'Services\StorySpeakerService.cs'
$assets = Read-Source 'MainWindow.Story.Assets.cs'
$interaction = Read-Source 'MainWindow.Story.Interaction.cs'
$textTool = Read-Source 'MainWindow.Workbench.TextTool.cs'

# 2026-11-24 起说话人改成"整行按钮 → 选择弹窗"（点一下角色直接生效，手写名字才需要「应用」）。
# 2026-12-03 把规则收进 Services/StorySpeakerService.cs：键归一、写什么值、要不要清图层、
# 候选怎么排，各只有一份。这个脚本钉的就是"别再散回去"。

# --- 1. 按钮 / 弹窗的交互外形 ---
if ($xaml -notmatch '<controls:SettingRowButton[\s\S]*?x:Name="StorySpeakerButton"[\s\S]*?Click="StorySpeakerButton_Click"') {
    $issues.Add('Current speaker must be the whole-row button that opens the picker.')
}
if ($xaml -match 'x:Name="StorySpeakerTextBox"') {
    $issues.Add('The old free-entry AutoSuggestBox must stay removed.')
}
if ($code -notmatch 'PlaceholderText = "输入以搜索或新建名称"[\s\S]*?Text = string\.Empty') {
    $issues.Add('The speaker picker input must start empty with the search-or-new-name placeholder.')
}
if ($code -match '点一下角色直接使用|content\.Children\.Add\(hint\)') {
    $issues.Add('The long hint under the speaker input must stay removed: it widens the dialog.')
}
if ($code -notmatch 'StorySpeakerButton_Click[\s\S]*?ItemClick[\s\S]*?CommitFromList[\s\S]*?Hide\(\)') {
    $issues.Add('A single click on a candidate must apply it and close the picker.')
}
if ($code -notmatch 'ApplyFilter[\s\S]*?DisplayName\.Contains[\s\S]*?Value\.Contains[\s\S]*?SecondaryText\.Contains') {
    $issues.Add('Typing must filter by display name, code and custom text while preserving free input.')
}

# --- 2. 打开时定位到当前说话人（2026-12-03 新增）---
# 选中 + 滚进可视区，两件都要：只选中不滚，长章节里还是看不见。
if ($code -notmatch 'currentCandidate[\s\S]*?list\.SelectedItem = currentCandidate') {
    $issues.Add('The picker must preselect the current speaker so the list opens on it.')
}
if ($code -notmatch 'dialog\.Opened[\s\S]*?ScrollIntoView\(currentCandidate\)') {
    $issues.Add('The picker must scroll the current speaker into view after the dialog opened.')
}

# --- 3. 候选：整份角色表并进来（不再只扫本章用过的）---
if ($code -notmatch 'StorySpeakerService\.BuildCandidates\([\s\S]*?StorySpeakerService\.CollectUsedNames[\s\S]*?GetStoryCharactersByFolderOrder') {
    $issues.Add('Candidates must merge chapter usage with the whole character library.')
}
if ($service -notmatch 'BuildCandidates[\s\S]*?OrderByDescending\(pair => pair\.Value\.Count\)[\s\S]*?ThenBy\(pair => pair\.Value\.FirstIndex\)') {
    $issues.Add('Candidates must rank by chapter usage, then by first appearance.')
}
if ($service -notmatch 'SecondaryText[\s\S]*?second[\s\S]*?nullptr|character\?\.Code \?\? "nullptr"') {
    $issues.Add('Custom speaker names must still be labeled nullptr in the candidate subtitle.')
}
# 素材库补全的必须是 0 次（排在使用过的后面），否则"常用的在最上面"就废了。
if ($service -notmatch '本章还没说过话[\s\S]*?\n\s*0\)\);') {
    $issues.Add('Library-only characters must be listed with usage count 0 so they sort last.')
}

# --- 4. 写什么值 / 要不要清图层，只有一份判定 ---
if ($service -notmatch 'enum StorySpeakerIntent[\s\S]*?None[\s\S]*?SetNameOnly[\s\S]*?ReplaceSlot') {
    $issues.Add('Speaker intent must distinguish no-change, same-character rename and real replacement.')
}
if ($service -notmatch 'CreateWritePlan[\s\S]*?ResetLayerColumns') {
    $issues.Add('CreateWritePlan must decide whether the four layer columns get reset.')
}
if ($code -notmatch 'StorySpeakerService\.CreateWritePlan\([\s\S]*?StorySpeakerIntent\.None') {
    $issues.Add('Applying a speaker must go through StorySpeakerService.CreateWritePlan and bail out on no change.')
}
# ⚠️ 这条是这次修的那个 bug：弹窗换说话人（换的是另一个角色）必须清图层。
# 不清的话 TalkBody/TalkFace 还是上一个角色的号，立绘会缺半截或整个不显示。
if ($code -notmatch 'plan\.ResetLayerColumns[\s\S]*?StoryCharacterSlotService\.ResetLayerColumns\(_storyRows\[_currentStoryRowIndex\], 0\)') {
    $issues.Add('Changing to a different speaker must reset TalkBody/TalkFace/TalkAdorn/TalkVfx in the same undo snapshot.')
}
if ($code -notmatch 'CaptureStoryRowUndoState[\s\S]*?ScheduleStoryRowSave[\s\S]*?UpdateStorySpeakerButton') {
    $issues.Add('Applying a speaker must capture undo, save the row and refresh the button.')
}
# 显示名必须走角色反查，不能把用户输入原样显示（否则手写的代号会一直挂在那儿）。
if ($code -notmatch 'plan\.StorageValue[\s\S]*?displayName') {
    $issues.Add('The button must show the resolved display name, not the raw typed value.')
}

# --- 5. 三条"换角色"路径共用同一个后果 ---
if ($assets -notmatch 'CreateStorySpeakerSlotMenu[\s\S]*?CreateMenuItem\("角色"[\s\S]*?ChooseStoryCharacterAsync\(0\)') {
    $issues.Add('The speaker portrait right-click menu must offer 角色 like every other slot.')
}
if ($interaction -notmatch 'CycleStoryCharacterAsync[\s\S]*?ResetLayerColumns\(row, slotIndex\)') {
    $issues.Add('Cycling the speaker with the keyboard must keep resetting the layer columns.')
}

# --- 6. 键归一只有一份 ---
if ($textTool -notmatch 'private static string ToSpeakerKey\(string\? raw\) => StorySpeakerService\.NormalizeKey\(raw\);') {
    $issues.Add('The text/voice page must delegate speaker keys to StorySpeakerService.NormalizeKey.')
}
if ($textTool -match 'text\.Normalize\(NormalizationForm\.FormKC\)') {
    $issues.Add('The text/voice page must not keep its own NFKC speaker-key implementation.')
}
if ($service -notmatch 'NormalizeKey[\s\S]*?FormKC[\s\S]*?Regex\.Replace') {
    $issues.Add('StorySpeakerService.NormalizeKey must stay the single NFKC + whitespace implementation.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story speaker picker checks passed.'
