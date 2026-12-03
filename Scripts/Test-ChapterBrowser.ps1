$ErrorActionPreference = 'Stop'

# 章节卡页（项目自包含改造 · 第 6 步）
#
# 只做静态断言，不构建：
#   · 三个分区（剧情/语音/本地化）必须共用**一份**章节卡实现，不许各写一遍
#   · 卡片内容要与项目概览里的章节卡同源（CreateChapterCard）
#   · 章节卡页是栈底，「上一层」必须禁用
#   · Fill 只做视图：不扫别的域、不写盘、不压栈
#
# 起因：用户 2026-11-30「章节以后还会扩展，有主线有支线，乱七八糟的分类」，
#       所以三个分区都需要一个能承载分类的中间层，但只能有一份实现。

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

$chapter = Read-Source 'MainWindow.ChapterBrowser.cs'
$gate = Read-Source 'MainWindow.NavigationGate.cs'

# 1) 三个分区都在同一个入口里分发，不许各有一个 Show 方法。
foreach ($mode in @('Story', 'Voice', 'Localization')) {
    if ($chapter -notmatch "ChapterBrowserMode\.$mode") {
        Add-Issue "Chapter browser must handle the $mode partition."
    }
}

# 2) 剧情分区的卡必须复用项目概览那张（CreateChapterCard），不许另造一份。
if ($chapter -notmatch 'ChapterBrowserMode\.Story\s*=>\s*CreateChapterCard\(chapter\)') {
    Add-Issue 'The story partition must reuse CreateChapterCard (same card as the project overview).'
}

# 3) 语音与本地化必须共用一个方法（只差 mode），不许写两份。
$textToolCardMatches = [regex]::Matches($chapter, 'private object CreateChapterCardFor\w+\(')
if ($textToolCardMatches.Count -ne 1) {
    Add-Issue "Voice and localization must share a single card builder (found $($textToolCardMatches.Count))."
}
if ($chapter -notmatch 'CreateChapterCardForTextTool\(') {
    Add-Issue 'Expected a shared CreateChapterCardForTextTool used by both voice and localization.'
}

# 4) 栈底：上一层必须禁用。
if ($chapter -notmatch 'SetAssetLibraryBackEnabled\(false\)') {
    Add-Issue 'The chapter browser is the bottom of the stack; the Up button must be disabled.'
}

# 5) Fill 只做视图（和素材页同一套契约）。
$fillBody = $chapter
if ($fillBody -match 'CollectFunctionsFromChapters') {
    Add-Issue 'FillChapterBrowser must not scan story chapters for functions.'
}
if ($fillBody -match 'CreateDirectory\(') {
    Add-Issue 'FillChapterBrowser must not write to disk (creating folders belongs elsewhere).'
}

# 6) 排序口径必须和项目概览一致（按 Code）。
if ($chapter -notmatch 'OrderBy\(chapter => chapter\.Code\)') {
    Add-Issue 'Chapter cards must be ordered by chapter code, matching the project overview.'
}

# 7) 左栏三项都要接到章节卡页上。
foreach ($method in @('OpenStoryModuleEntry', 'OpenProjectTextToolFromNavigation')) {
    if ($gate -notmatch $method) {
        Add-Issue "Navigation gate must expose $method."
    }
}
if ($gate -notmatch 'ShowChapterBrowser\(ChapterBrowserMode\.Story\)') {
    Add-Issue 'The story entry must open the chapter browser.'
}
# 语音/本地化：有记住的章节就直接进那一章，没有才落到对应分区的章节卡。
if ($gate -notmatch 'ShowChapterBrowser\(isVoice \? ChapterBrowserMode\.Voice : ChapterBrowserMode\.Localization\)') {
    Add-Issue 'Voice/localization entry must pick the chapter browser partition by mode.'
}
if ($gate -notmatch 'state\.VoiceChapterCode' -or $gate -notmatch 'state\.LocalizationChapterCode') {
    Add-Issue 'Voice/localization entry must restore the remembered chapter when there is one.'
}

# 8) 新建章节卡只给剧情分区（语音/本地化的章节跟着剧情走）。
if ($chapter -notmatch 'mode == ChapterBrowserMode\.Story') {
    Add-Issue 'Only the story partition should offer the "new chapter" card.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Chapter browser checks passed.'
