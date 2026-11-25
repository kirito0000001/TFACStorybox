$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$xaml = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.xaml')
$chapterCode = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.Workbench.Chapters.cs')
$managerPath = Join-Path $root 'MainWindow.Workbench.ChoiceManager.cs'
$manager = if (Test-Path -LiteralPath $managerPath) { Get-Content -Raw -Encoding UTF8 -LiteralPath $managerPath } else { '' }
$issues = [Collections.Generic.List[string]]::new()

# 2026-11-25 重排后的结构：满屏遮罩 + 居中卡片；左侧"搜索 + 结构树"，右侧"详情/上文/选项编辑/定位"。
if ($chapterCode -notmatch 'CreateMenuItem\("选项与分支"[\s\S]*?ShowChapterChoiceManager') { $issues.Add('Chapter cards need an option-and-branch context command.') }
if ($xaml -notmatch 'x:Name="ChapterChoiceManagerHost"[\s\S]*?x:Name="ChapterChoiceManagerCard"[\s\S]*?x:Name="ChapterChoiceManagerSearchBox"[\s\S]*?x:Name="ChapterChoiceManagerTree"[\s\S]*?x:Name="ChapterChoiceManagerDetailTitle"') {
    $issues.Add('Choice manager must provide the overlay shell with a searchable structure tree and a detail panel.')
}
if ($xaml -notmatch 'x:Name="ChapterChoiceManagerOptionTextBox"[\s\S]*?x:Name="ChapterChoiceManagerTargetComboBox"[\s\S]*?x:Name="ChapterChoiceManagerLocateInEditorButton"') {
    $issues.Add('The detail panel must edit option text, selection target and a locate-in-editor action.')
}
if ($xaml -notmatch 'Text="上文"[\s\S]*?x:Name="ChapterChoiceManagerContextBody"') {
    $issues.Add('The detail panel must show the surrounding story context.')
}
if ($xaml -notmatch 'x:Name="ChapterChoiceManagerIssueText"[\s\S]*?x:Name="ChapterChoiceManagerSaveButton"[\s\S]*?x:Name="ChapterChoiceManagerCancelButton"') {
    $issues.Add('Choice manager needs validation, save and cancel controls.')
}
if ($manager -notmatch 'ShowChapterChoiceManagerAsync[\s\S]*?RefreshChapterChoiceManagerTree[\s\S]*?RefreshChapterChoiceManagerDetail') {
    $issues.Add('Overlay must load and refresh one staged chapter session.')
}
if ($manager -notmatch 'ApplyChapterChoiceManagerOptionEdit[\s\S]*?_chapterChoiceManagerSession\.Flow') {
    $issues.Add('Overlay edits must use staged option operations and the shared flow preview.')
}
# 自定义跳转逻辑开关 2026-10-15 封存：UI 入口收掉，服务层留着 —— 不许长回来。
if ($manager -match 'ChapterChoiceManagerCustomToggle\s*\.') { $issues.Add('The shelved custom-AllRoad switch must not come back into the overlay.') }
if ($manager -notmatch 'VirtualKey\.Escape[\s\S]*?HideChapterChoiceManager') { $issues.Add('Overlay must support Escape to cancel.') }
if ($manager -notmatch 'VirtualKey\.Enter[\s\S]*?ChapterChoiceManagerSaveButton_Click') { $issues.Add('Overlay must support Enter to save.') }
if ($manager -notmatch 'RefreshChapterChoiceManagerIssues[\s\S]*?ChapterChoiceManagerSaveButton\.IsEnabled') { $issues.Add('Validation issues must block saving.') }

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Chapter choice-manager overlay checks passed.'
