$ErrorActionPreference = 'Stop'

# 「检查本章」（2026-12-18）：章节卡右键的整屏浮层，里面是各个合规检查小工具。
# 目前两个：标点符号（含中英符号）、BGM（暂停前后 + 开始当句改索引）。
#
# 钉几处最容易回退的点：
#   ① BGM 的「Start 当句才改索引」和「暂停中改了索引」两种都要扫到；
#   ② 一键合规是把本句索引抄到上一句，而且要**从后往前**一趟（连锁推到 Stop 那行）；
#      不是只改一条，也不碰函数列；
#   ③ 标点新增半角符号只在中文字境换，纯英文/数字行（ContainsChinese 守卫）不能动；
#   ④ 面板能从章节卡菜单进、点条目跳回编辑器对应句、保存走文档仓库。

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

$bgm = Read-Source 'Services/StoryBgmCheckService.cs'
$punct = Read-Source 'Services/StoryPunctuationCheckService.cs'
$check = Read-Source 'MainWindow.Workbench.ChapterCheck.cs'
$chapters = Read-Source 'MainWindow.Workbench.Chapters.cs'
$xaml = Read-Source 'MainWindow.xaml'

if ($bgm -notmatch 'BGM_Start 当句才改索引') {
    $issues.Add('BGM check must flag「BGM_Start 当句才改索引」.')
}
if ($bgm -notmatch '暂停中改了索引') {
    $issues.Add('BGM check must flag「暂停中改了索引」.')
}
if ($bgm -notmatch 'public static int ApplyFixes') {
    $issues.Add('StoryBgmCheckService must expose ApplyFixes.')
}
if ($bgm -notmatch 'for \(var index = rows\.Count - 1; index >= 1; index--\)') {
    $issues.Add('ApplyFixes must walk backwards so the chain reaches the Stop row in one pass.')
}
if ($bgm -notmatch 'rows\[index - 1\]\.Set\("BGM"') {
    $issues.Add('ApplyFixes must copy the BGM index to the previous row.')
}
if ($bgm -match 'rows\[index - 1\]\.Set\("Custom"') {
    $issues.Add('ApplyFixes must only touch the BGM column, never Custom.')
}
if ($bgm -notmatch 'ContainsExactFunction\(rows\[index\]\.Get\("Custom"\), semantics\.BgmStopValue\)') {
    $issues.Add('ApplyFixes must skip rows that carry BGM_Stop (Stop row is where a change is allowed).')
}

if ($punct -notmatch 'private static string FixChineseHalfWidth') {
    $issues.Add('Punctuation check must include half-width Chinese marks (FixChineseHalfWidth).')
}
if ($punct -notmatch 'if \(!ContainsChinese\(text\)\)') {
    $issues.Add('FixChineseHalfWidth must skip lines with no Chinese characters.')
}
if ($punct -notmatch 'FixChineseHalfWidth\(fixedText, kinds\)') {
    $issues.Add('Scan must run FixChineseHalfWidth after the other fixes.')
}
if ($punct -match "第 \{RowIndex \+ 1\} 行") {
    $issues.Add('Issue text should say 句 (not 行) to match the rest of the UI.')
}

if ($chapters -notmatch 'CreateMenuItem\("检查本章", async \(_, _\) => await ShowChapterCheckAsync\(chapter\)\)') {
    $issues.Add('Chapter card menu must wire「检查本章」to ShowChapterCheckAsync.')
}
if ($xaml -notmatch 'x:Name="ChapterCheckHost"') {
    $issues.Add('XAML must declare ChapterCheckHost.')
}
if ($xaml -notmatch 'x:Name="ChapterCheckIssueList"') {
    $issues.Add('XAML must declare ChapterCheckIssueList.')
}
if ($check -notmatch 'private async void ChapterCheckIssueList_ItemClick') {
    $issues.Add('Clicking a check issue must jump into the editor.')
}
if ($check -notmatch '_storyDocumentRepository\.Save\(_chapterCheckChapter, _chapterCheckDocument\)') {
    $issues.Add('One-click fix must save through the document repository.')
}
if ($check -notmatch 'StoryBgmCheckService\.ApplyFixes') {
    $issues.Add('Chapter check must call StoryBgmCheckService.ApplyFixes for the BGM fix.')
}

if ($issues.Count -gt 0) {
    throw ('Story chapter-check checks failed:' + [Environment]::NewLine + ($issues -join [Environment]::NewLine))
}

Write-Host 'Story chapter-check checks passed.'
