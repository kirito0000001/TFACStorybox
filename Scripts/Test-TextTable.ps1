$ErrorActionPreference = 'Stop'

# 「文本」分区（用户 2026-12-08）
#
# 只做静态断言，不构建：
#   · 分区注册要齐（枚举 / Modules / 左栏项 / 整页清单 / 分发 / 启动恢复），
#     而且顺序必须是「剧情 → 文本 → 语音」
#   · 表格必须手写 ListView，并且**关掉行入场动画**（否则和整页横滑叠成两份）
#   · 正文编辑要写回 story.document.json（按 StableId 定位，不按行号）
#   · 搜索必须跨章（只搜一章的话这个分区没有存在意义）
#   · 章节记忆必须和剧情编辑器共用 last-view.json 的 StoryChapterCode
#   · 导出 CSV 必须带 BOM（不带的话 Excel 打开是乱码）
#
# 起因：用户 2026-12-08「我准备开始新作一个分区，叫文本……表格软件那样，
#       用作一些查找和修改工具」。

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

$modules = Read-Source 'Models/ToolboxModuleModels.cs'
$appVm = Read-Source 'ViewModels/ApplicationViewModel.cs'
$windowXaml = Read-Source 'MainWindow.xaml'
$pageShell = Read-Source 'MainWindow.PageShell.cs'
$navigationGate = Read-Source 'MainWindow.NavigationGate.cs'
$settings = Read-Source 'MainWindow.Settings.cs'
$memory = Read-Source 'MainWindow.ProjectMemory.cs'
$textHost = Read-Source 'MainWindow.TextTable.cs'
$page = Read-Source 'Controls/TextTablePage.xaml.cs'
$pageXaml = Read-Source 'Controls/TextTablePage.xaml'
$service = Read-Source 'Services/TextTableService.cs'
$factory = Read-Source 'Views/TextTableRowFactory.cs'

# --- 1. 分区注册 -------------------------------------------------------------

if ($modules -notmatch 'Text,') {
    Add-Issue 'ToolboxModuleKey must declare a Text module.'
}

# 顺序：枚举里 Text 必须在 StoryEditor 之后、Voice 之前。
$enumBody = [regex]::Match($modules, 'internal enum ToolboxModuleKey\s*\{([\s\S]*?)\n\}')
if (-not $enumBody.Success) {
    Add-Issue 'ToolboxModuleKey enum could not be located.'
} else {
    $body = $enumBody.Groups[1].Value
    $story = $body.IndexOf('StoryEditor')
    $text = $body.IndexOf('Text,')
    $voice = $body.IndexOf('Voice,')
    if ($story -lt 0 -or $text -lt 0 -or $voice -lt 0) {
        Add-Issue 'StoryEditor / Text / Voice must all be declared in ToolboxModuleKey.'
    } elseif (-not ($story -lt $text -and $text -lt $voice)) {
        Add-Issue 'ToolboxModuleKey order must be StoryEditor -> Text -> Voice (left nav order follows this list).'
    }
}

# Modules 列表里也要在同样的位置（左栏顺序就是这张表的顺序）。
$storyIndex = $appVm.IndexOf('ToolboxModuleKey.StoryEditor')
$textIndex = $appVm.IndexOf('ToolboxModuleKey.Text')
$voiceIndex = $appVm.IndexOf('ToolboxModuleKey.Voice')
if ($textIndex -lt 0) {
    Add-Issue 'ApplicationViewModel.Modules must register the Text module.'
} elseif (-not ($storyIndex -lt $textIndex -and $textIndex -lt $voiceIndex)) {
    Add-Issue 'The Text module must sit between Story and Voice in Modules (that list is the sidebar order).'
}

if ($windowXaml -notmatch 'x:Name="TextNavItem"') {
    Add-Issue 'MainWindow.xaml must declare the TextNavItem.'
}
$storyNav = $windowXaml.IndexOf('x:Name="StoryNavItem"')
$textNav = $windowXaml.IndexOf('x:Name="TextNavItem"')
$voiceNav = $windowXaml.IndexOf('x:Name="VoiceNavItem"')
if ($storyNav -lt 0 -or $textNav -lt 0 -or $voiceNav -lt 0) {
    Add-Issue 'The sidebar must declare Story / Text / Voice navigation items.'
} elseif (-not ($storyNav -lt $textNav -and $textNav -lt $voiceNav)) {
    Add-Issue 'The TextNavItem must sit between StoryNavItem and VoiceNavItem.'
}

if ($pageShell -notmatch 'TextTableHost') {
    Add-Issue 'GetShellPages must include TextTableHost; otherwise switching pages leaves it visible.'
}
if ($navigationGate -notmatch 'AddNavigationItem\("Text", TextNavItem\)') {
    Add-Issue 'RegisterNavigationItems must register the Text nav item (the gate needs it).'
}
if ($settings -notmatch 'ToolboxModuleKey\.Text[\s\S]{0,400}?ShowTextTablePage') {
    Add-Issue 'The shell navigation dispatch must open the text partition.'
}
if ($memory -notmatch 'case ToolboxModuleKey\.Text:[\s\S]{0,200}?ShowTextTablePage') {
    Add-Issue 'Startup restore (TryShowModule) must handle the Text module.'
}

# --- 2. 表格容器 -------------------------------------------------------------

if ($pageXaml -notmatch '<ListView' -or $pageXaml -notmatch 'x:Name="RowsList"') {
    Add-Issue 'The table must be a hand-written ListView (user 2026-12-08: no third-party grid).'
}
if ($page -notmatch 'RowsList\.ItemContainerTransitions = null') {
    Add-Issue 'Item entrance transitions must be disabled, otherwise rows fade in on top of the page slide.'
}
# 不引第三方表格控件：看 csproj 的包引用，别拿注释里提过 DataGrid 当证据
# （说明"为什么不用"的注释会误伤，第一版就是这么假报的）。
$projectFile = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'GalExcleTools.csproj')
if ($projectFile -match '(?i)datagrid|syncfusion|devexpress|tableview') {
    Add-Issue 'Do not pull in a third-party data grid; the table is hand-written on purpose.'
}
if ($factory -notmatch 'RowHeight') {
    Add-Issue 'Rows must have a fixed height (variable height breaks scrolling/virtualisation).'
}
# 透明背景：没有背景的 Grid/Border 不参与命中测试，整行点击和正文双击会穿透。
if ($factory -notmatch 'Microsoft\.UI\.Colors\.Transparent') {
    Add-Issue 'Row/cell backgrounds must be transparent so clicks are hit-tested.'
}

# --- 3. 写回正文 -------------------------------------------------------------

if ($service -notmatch 'StableId, stableRowId') {
    Add-Issue 'Saving a line must locate it by StableId (row numbers drift when rows are inserted/deleted).'
}
if ($service -notmatch '_repository\.Save\(chapter, document\)') {
    Add-Issue 'Text edits must be persisted through StoryDocumentRepository.'
}
if ($page -notmatch 'TryUpdateText\(') {
    Add-Issue 'The page must persist edits through TextTableService.TryUpdateText.'
}
# 写完要更新章节 meta，否则章节卡上的"上次编辑时间"不动。
if ($page -notmatch 'SaveChapterProgress') {
    Add-Issue 'After saving text the chapter meta must be touched (last edited time / row).'
}
# 编辑器内存里压着同一章的旧文档时，必须让它重读，否则它下一次保存会把改动盖掉。
if ($textHost -notmatch 'LoadStoryDocument\(current\)') {
    Add-Issue 'When the open chapter is edited elsewhere, the story editor document must be reloaded to avoid overwriting the edit.'
}

# --- 4. 搜索跨章 -------------------------------------------------------------

if ($service -notmatch 'public static List<TextSearchHit> Search') {
    Add-Issue 'TextTableService must expose a search implementation.'
}
if ($page -notmatch 'LoadAllRows') {
    Add-Issue 'Search must run over the whole project (LoadAllRows), not just the current chapter.'
}
if ($page -notmatch 'MaxSearchHits|Task\.Run') {
    Add-Issue 'Loading every chapter for search must happen off the UI thread.'
}

# --- 5. 章节记忆与剧情编辑器共用 ---------------------------------------------

if ($textHost -notmatch 'state\.StoryChapterCode = chapterCode') {
    Add-Issue 'Switching chapters in the text partition must write StoryChapterCode (shared with the story editor).'
}
if ($textHost -notmatch '_currentStoryChapter') {
    Add-Issue 'Entering the text partition should prefer the chapter the story editor currently has open.'
}
# 不能碰编辑器的活动状态（改了会把旧文档存错章）。
if ($textHost -match '_currentStoryChapter\s*=\s*chapter;') {
    Add-Issue 'The text partition must not reassign _currentStoryChapter; it only writes the remembered chapter code.'
}

# --- 6. 导出 CSV -------------------------------------------------------------

if ($page -notmatch 'encoderShouldEmitUTF8Identifier: true') {
    Add-Issue 'CSV export must write a UTF-8 BOM, otherwise Excel shows mojibake.'
}
if ($page -notmatch 'EscapeCsv') {
    Add-Issue 'CSV export must escape quotes/commas/newlines.'
}

# --- 7. 批量替换：先预览、先备份、能撤销 -------------------------------------

if ($service -notmatch 'BuildReplacePreview') {
    Add-Issue 'Batch replace must build a preview list before touching any file.'
}
if ($page -notmatch 'BuildReplacePreview') {
    Add-Issue 'The replace dialog must show the preview (user picks which lines to change).'
}
# 两阶段：先备份全部涉及的章节，再写。顺序反过来会留下"前几章改了、后面备份失败"的半截状态。
$backupIndex = $service.IndexOf('CreateBackup')
$writeIndex = $service.IndexOf('_repository.Save(chapter, document)', $backupIndex)
if ($backupIndex -lt 0 -or $writeIndex -lt 0 -or $backupIndex -gt $writeIndex) {
    Add-Issue 'Replace must back up every affected chapter BEFORE writing anything.'
}
if ($service -notmatch 'FolderBackupService\.ChapterBackupsFolderName') {
    Add-Issue 'Chapter backups must go to the standard ChapterBackups folder (shared with the rest of the app).'
}
if ($service -notmatch 'RestoreBackups') {
    Add-Issue 'Batch replace must be undoable (restore from the pre-replace backup).'
}
if ($page -notmatch 'UndoReplaceButton') {
    Add-Issue 'The page must offer an undo entry point for the last batch replace.'
}
# 预览和执行必须用同一个替换函数，否则"预览说改 3 处、实际改 5 处"。
if ($service -notmatch 'public static string ReplaceIn' -or
    $service -notmatch 'ReplaceIn\(row\.Get\("Tesxt"\)') {
    Add-Issue 'Preview and apply must share one ReplaceIn implementation.'
}

# --- 8. 检查器 ---------------------------------------------------------------

if ($service -notmatch 'public static Dictionary<string, IReadOnlyList<TextIssue>> CheckAll') {
    Add-Issue 'The checker must produce per-row issues.'
}
if ($service -notmatch 'TextIssueKind\.Duplicate') {
    Add-Issue 'Duplicate lines must be one of the checks (copy-paste errors are the most common).'
}
if ($page -notmatch 'CheckButton') {
    Add-Issue 'The page must expose the check entry point.'
}
if ($page -notmatch 'OnlyIssuesToggle') {
    Add-Issue 'Check results must be usable as a filter (只看问题), not just a toast number.'
}
# 检查要覆盖全项目：只在当前章跑的话，"同一句在两章各一份"永远发现不了。
if ($page -notmatch 'CheckAll\(_allRows') {
    Add-Issue 'The checker must run over all rows, not just the current chapter.'
}

# 命中列表必须能"走过去"，而且不只跨章：同章命中也得能回到章节视图看前后文
#（2026-12-12 用户：「想看看这附近的句子做不到」）。
if ($page -notmatch 'LocateRowInItsChapter' -or $page -notmatch '定位到这句') {
    Add-Issue 'Search hits must be locatable in the chapter table (定位到这句, works for the current chapter too).'
}
if ($page -notmatch 'ScrollIntoView') {
    Add-Issue 'Jumping to a row must scroll it into view; otherwise the jump looks like nothing happened.'
}

# --- 9. 行内编辑与跨分区跳转的两个坑 -----------------------------------------

# 编辑时要把底层文字藏起来：编辑框就盖在同一个格子上，两行字会透在一起
#（用户 2026-12-08 截图："编辑的时候字重叠了"）。
if ($page -notmatch '\.Visibility = Visibility\.Collapsed') {
    Add-Issue 'Inline editing must hide the underlying text; otherwise the cell shows two overlapping lines.'
}
if ($page -notmatch '\.Visibility = Visibility\.Visible') {
    Add-Issue 'Inline editing must restore the underlying text when the editor closes.'
}

# 左栏选中项是 ShowShellPage 的必填参数（2026-12-12 起）：
# 切页和拨高亮是同一件事，不再有"换页之后手动补一下"的 SyncNavigationTo* 辅助方法。
# 从文本页跳到剧情编辑器 / 语音页时，只要目标页的入口用对导航项，左栏就自动跟上
#（用户 2026-12-08 / 2026-12-12 报的都是"页面换了、左栏没换"）。
if ((Read-Source 'MainWindow.Navigation.cs') -match 'SyncNavigationTo(StoryEditor|ProjectTextTool)') {
    Add-Issue 'The ad-hoc SyncNavigationTo* helpers are gone; the nav item must be passed to ShowShellPage instead.'
}
if ((Read-Source 'MainWindow.Story.cs') -notmatch 'ShowShellPage\(StoryEditorPage, StoryNavItem\)') {
    Add-Issue 'Opening the story editor must pass StoryNavItem to ShowShellPage so the sidebar follows.'
}
if ((Read-Source 'MainWindow.Workbench.TextTool.cs') -notmatch 'ProjectTextToolPage,\s*\r?\n?\s*_projectTextToolMode == ProjectTextToolMode\.Voice \? VoiceNavItem : LocalizationNavItem') {
    Add-Issue 'The voice/localization page must pass the nav item matching its mode to ShowShellPage.'
}
if ((Read-Source 'MainWindow.TextTable.cs') -notmatch 'ShowShellPage\(TextTableHost, TextNavItem\)') {
    Add-Issue 'Opening the text partition must pass TextNavItem to ShowShellPage.'
}

# --- 10. 右键菜单的语音入口（用户 2026-12-11） -------------------------------

# 两个入口：「打开 → 语音」定位过去；「设置语音」就地挂 wav、不跳页面。
if ($page -notmatch 'OpenVoiceRequested' -or $page -notmatch 'SetVoiceRequested') {
    Add-Issue 'The row menu must offer 打开→语音 and 设置语音 (user 2026-12-11).'
}
# 编辑器 / 语音同一层放在「打开」子菜单下：同一个问题（用什么打开这一句）不该两种摆法。
if ($page -notmatch 'openMenu\.Items\.Add\(openEditor\)' -or
    $page -notmatch 'openMenu\.Items\.Add\(openVoice\)') {
    Add-Issue 'The 打开 submenu must contain both 编辑器 and 语音.'
}
# 设置语音必须复用语音页的导入路径：命名 / 转码 / 原始版归档 / 映射落盘只有一份，
# 在这儿另写一条迟早会和语音页对不上。
if ($textHost -notmatch 'ImportVoiceIntoRowAsync') {
    Add-Issue 'Setting voice from the text partition must reuse ImportVoiceIntoRowAsync (one naming/copy path).'
}
# 打开→语音也是：定位认 StableId、按章节，和剧情编辑器那条路同一口径。
if ($textHost -notmatch 'TryLocatePendingVoiceRow' -or $textHost -notmatch 'BuildStableTextRowId') {
    Add-Issue 'Opening the voice page must locate by StableId through the voice page pending-locate path.'
}
# 语音页读的是磁盘上的 story.document.json：不先 flush，刚改的句子会定位不到。
if ($textHost -notmatch 'FlushAsync') {
    Add-Issue 'Voice page reads story.document.json from disk; flush pending edits before navigating.'
}

# --- 11. 语音标识与查账（2026-12-12） ---------------------------------------

# 语音标识默认关闭：默认不显示 ✅，选了语种才显示（用户要求）。
if ($pageXaml -notmatch 'x:Name="VoiceIndicatorButton"' -or $pageXaml -notmatch 'x:Name="VoiceIndicatorText"') {
    Add-Issue 'The toolbar must expose the 语音标识 control (default off).'
}
if ($page -notmatch '_voiceLanguage = null') {
    Add-Issue 'The voice indicator must default to off (no ✅ until a language is picked).'
}
# 标记列：有语音给 ✅，打开标注后没配的给 ❌（标注只画画，不筛行）。
if ($factory -notmatch 'marker \+ "✅"' -or $factory -notmatch 'marker \+ "❌"' -or
    $factory -notmatch 'BuildMarkerText\(TextTableRow row, bool hasVoice, bool markMissing\)') {
    Add-Issue 'The marker column must show ✅ for voiced rows and ❌ when marking missing ones.'
}
# 「标注」不是「只看」：用户明确要求表格全量（2026-12-12 第二轮纠正）。
if ($page -notmatch '标注未配' -or $page -notmatch '标注语种缺失') {
    Add-Issue 'The two annotation entries must be named 标注未配 / 标注语种缺失 (marking, not filtering).'
}
if ($page -match 'VoiceAuditScope' -or $page -match '查账：只看') {
    Add-Issue 'Do not bring back the filtering-style 查账/只看 entries; annotation must not change the row set.'
}
# 判据复用语音页那一份，不各写一遍。
if ($page -notmatch 'VoiceMarkScope\.Missing' -or $page -notmatch 'VoiceMarkScope\.LanguageMissing') {
    Add-Issue 'Annotation must offer both 未配 and 语种缺失 scopes.'
}
# 「标注未配」只标"该配的"：旁白和没勾『有语音』的角色不算
# （2026-12-12 用户：「你把旁白也算进未配了」）。
if ($page -notmatch 'IsVoiceExpected' -or $page -notmatch 'IsSpeakerVoiced') {
    Add-Issue '标注未配 must only mark expected speakers (voice settings checkboxes); narration is never "missing".'
}
if ($textHost -notmatch 'GetSpeakers') {
    Add-Issue 'The expected-speaker set must come from voice.settings.json ChapterSpeakers.'
}
if ($page -notmatch 'VoiceCoverageService\.CollectRowsVoicedInOtherLanguages' -or
    $page -notmatch 'VoiceCoverageService\.HasVoice') {
    Add-Issue 'Voice presence / language-missing must reuse VoiceCoverageService (same rule as the voice page).'
}
# 「设置语音」要写进标识正在看的那个语种，而不是语音页碰巧停在的语种。
if ($textHost -notmatch 'VoiceIndicatorLanguage') {
    Add-Issue 'Setting voice from the text partition must target the indicator language (not whatever the voice page last used).'
}

# 说话人显示中文名 + 搜索认说话人（2026-12-12）。
if ($factory -notmatch 'speakerDisplayName' -or $factory -notmatch 'ToolTipService\.SetToolTip\(\s*speakerCell') {
    Add-Issue 'The speaker column must show the display name and keep the raw code on hover.'
}
if ($page -notmatch 'SpeakerDisplayName' -or $service -notmatch 'speakerDisplayName') {
    Add-Issue 'Search must cover the speaker (display name + raw TalkChar), not just the body text.'
}
if ($page -notmatch 'MatchIndex >= 0') {
    Add-Issue 'Speaker-only hits must not bold the body text (MatchIndex is -1 for them).'
}

# 说话人也能双击行内改（和正文同一套浮层；用户 2026-12-12）。
# 存的是代号 / 原样名字：能对上角色卡的显示名要先翻回代号，引擎侧才认得出。
if ($page -notmatch 'SpeakerCell_DoubleTapped' -or $page -notmatch 'SaveSpeaker') {
    Add-Issue 'Double-clicking the speaker cell must edit the speaker inline (same overlay as the body).'
}
if ($service -notmatch 'TryUpdateSpeaker' -or $textHost -notmatch 'ResolveTextTableSpeakerStorageValue') {
    Add-Issue 'Speaker edits must persist TalkChar by StableId and resolve display names back to character codes.'
}

# 空查询不能在"已经是章节视图"时再重铺：它会在「定位到这句」设好待滚行之后
# 把表重铺回顶部、清掉待滚行（2026-12-12 定位不滚的根因）。
if ($page -notmatch 'var wasSearching = _isSearching') {
    Add-Issue 'Empty search must not re-render when the chapter view is already showing (it clobbers locate scroll).'
}

# 多语种：「设置语音」必须是语种子菜单（每种一项），单语种保持平铺一项
#（用户 2026-12-18：不选就不知道设置到哪里了）。
if ($page -notmatch 'BuildSetVoiceMenuItem' -or
    $page -notmatch 'voiceIndicator\.Languages\.Count > 1' -or
    $page -notmatch 'MenuFlyoutSubItem \{ Text = "设置语音" \}') {
    Add-Issue '设置语音 must become a language submenu when the project has more than one language.'
}
if ($page -notmatch 'new TextVoiceSetRequest\(row, chosenLanguage\)' -or
    $page -notmatch 'new TextVoiceSetRequest\(row, null\)') {
    Add-Issue 'Submenu item must carry the chosen language; the flat single-language item passes null.'
}
if ($textHost -notmatch 'requestedLanguage' -or
    $textHost -notmatch 'TextTableHost\.ShowVoiceIndicatorLanguage') {
    Add-Issue 'The text host must write into the language chosen in the submenu (and show it in the indicator).'
}

if ($issues.Count -gt 0) {
    foreach ($issue in $issues) {
        Write-Host "  · $issue" -ForegroundColor Red
    }

    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
}

Write-Host 'Text partition checks passed.' -ForegroundColor Green
