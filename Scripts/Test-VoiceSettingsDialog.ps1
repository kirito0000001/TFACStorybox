$ErrorActionPreference = 'Stop'

# 「语音设置」弹窗与多语种机制（2026-12-11）
#
# 只做静态断言，不构建。
#
# 演进过程：
#   · 先按设计库（ui-ux-pro-max）把弹窗改成「分组 + 行式」，
#     顺手修掉 NumberBox 步进按钮压出弹窗、危险操作被滚出视野；
#   · 随后把「音轨（数字）」换成语种：每个语种一个目录、一套映射，
#     可以新建语种并给它单独配语音。
#
# 这个脚本守两件事：弹窗版式别再退回竖排三行；语种机制别再退回数字音轨。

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

function Test-MethodPattern(
    [string]$file,
    [string]$methodName,
    [string]$pattern,
    [string]$description) {
    $source = Read-Source $file
    if ($source -eq '') {
        return
    }

    $methodPattern = '(?ms)^\s*(?:public|private|internal|protected)[^\r\n]*\b' +
        [regex]::Escape($methodName) + '(?:<[^>]+>)?\s*\(.*?(?=^\s*(?:public|private|internal|protected)\s+|\z)'
    $match = [regex]::Match($source, $methodPattern)
    if (-not $match.Success) {
        Add-Issue "$description（找不到方法 $methodName）"
        return
    }

    if ($match.Value -notmatch $pattern) {
        Add-Issue $description
    }
}

function Test-SourcePattern(
    [string]$file,
    [string]$pattern,
    [string]$description) {
    $source = Read-Source $file
    if ($source -eq '') {
        return
    }

    if ($source -notmatch $pattern) {
        Add-Issue $description
    }
}

$textTool = 'MainWindow.Workbench.TextTool.cs'
$voiceTool = 'MainWindow.VoiceTool.cs'
$dialog = 'Controls/ToolboxDialog.cs'
$models = 'Models/StoryModels.cs'
$settingsStore = 'Services/VoiceTrackSettingsStore.cs'
$paths = 'Services/WorkspacePathUtility.cs'

# --- 1. 弹窗版式：分组 + 行式 + 内容高度可调 --------------------------------

Test-SourcePattern $dialog 'public static UIElement BuildSection\(string title' `
    'ToolboxDialog 缺 BuildSection：分组标题是设置弹窗的基础。'
Test-SourcePattern $dialog 'public static UIElement BuildRow\(string label, FrameworkElement control' `
    'ToolboxDialog 缺 BuildRow：行式设置项（左标签右控件）必须有统一构建块。'
Test-SourcePattern $dialog 'public static StackPanel BuildSectionedForm' `
    'ToolboxDialog 缺 BuildSectionedForm：组与组之间要统一 20px。'
Test-SourcePattern $dialog 'double contentMaxHeight = 460' `
    '内容高度上限必须是参数：长表单要能传更大的值，不能写死 460。'

Test-MethodPattern $textTool 'ProjectTextToolVoiceSettingsButton_Click' 'BuildSectionedForm' `
    '语音设置必须用分组表单（BuildSectionedForm），不能退回平铺竖排。'
Test-MethodPattern $textTool 'ProjectTextToolVoiceSettingsButton_Click' 'BuildRow\(' `
    '语音设置里的每一项必须走行式布局（BuildRow）。'
Test-MethodPattern $textTool 'ProjectTextToolVoiceSettingsButton_Click' 'contentMaxHeight: 560' `
    '语音设置要给内容区更大的高度上限，尽量一屏看全。'

$textToolSource = Read-Source $textTool
if ($textToolSource -ne '' -and $textToolSource -match 'NumberBoxSpinButtonPlacementMode') {
    Add-Issue '语音设置不许再用 NumberBox：Compact 步进按钮会被拉满整行宽压出弹窗。'
}

# --- 2. 语种：弹窗里能新建、能选，保存后生效 --------------------------------

Test-MethodPattern $textTool 'ProjectTextToolVoiceSettingsButton_Click' 'RebuildLanguageList' `
    '语音设置必须动态重建语种列表（新增语种后立刻出现在列表里）。'
Test-MethodPattern $textTool 'ProjectTextToolVoiceSettingsButton_Click' 'RadioButton' `
    '语种必须用单选列表，而不是数字步进。'
Test-MethodPattern $textTool 'ProjectTextToolVoiceSettingsButton_Click' 'NormalizeLanguageName' `
    '新建语种必须经过 NormalizeLanguageName 校验（非法字符 / 重名 / 上限）。'
Test-MethodPattern $textTool 'ProjectTextToolVoiceSettingsButton_Click' '_voiceTrackSettings.ActiveLanguage = selectedLanguage' `
    '保存时必须把选中的语种写回 ActiveLanguage。'

Test-SourcePattern $settingsStore 'public string ActiveLanguage' `
    'voice.settings.json 必须存当前语种（ActiveLanguage）。'
Test-SourcePattern $settingsStore 'public List<string> Languages' `
    'voice.settings.json 必须存语种列表（Languages）。'
Test-SourcePattern $settingsStore 'public bool AddLanguage' `
    'VoiceTrackSettings 必须提供 AddLanguage。'
Test-SourcePattern $settingsStore 'public static string\? NormalizeLanguageName' `
    '语种名必须统一校验（会变成目录名，非法字符要拦）。'
Test-SourcePattern $settingsStore 'MaxLanguageCount' `
    '语种数量上限必须是具名常量。'

# --- 3. 工具栏：语种按钮能切换 / 新建 ---------------------------------------

Test-MethodPattern $textTool 'ProjectTextToolVoiceTrackButton_Click' 'SwitchVoiceLanguage' `
    '工具栏的语种按钮必须能切换语种。'
Test-MethodPattern $textTool 'ProjectTextToolVoiceTrackButton_Click' '新建语种' `
    '工具栏的语种菜单里必须有「新建语种…」。'
Test-MethodPattern $textTool 'ProjectTextToolVoiceTrackButton_Click' 'ShowNameInputDialogAsync' `
    '新建语种要走统一的命名弹窗。'
Test-MethodPattern $textTool 'SwitchVoiceLanguage' '_voiceTrackSettingsStore.Write' `
    '切语种必须立刻落盘（下次进页面还是这个语种）。'
Test-MethodPattern $textTool 'UpdateVoiceTrackButtonState' '语种：' `
    '工具栏按钮必须显示当前语种（「语种：中文」）。'

# --- 4. 映射表 v2：一行多语种 -----------------------------------------------

Test-SourcePattern $models 'public string\? GetPath\(string rowId, string language\)' `
    'ProjectVoiceMapState 必须提供按语种取路径的 GetPath。'
Test-SourcePattern $models 'public void SetPath\(string rowId, string language, string path\)' `
    'ProjectVoiceMapState 必须提供按语种写路径的 SetPath。'
Test-SourcePattern $models 'public bool RemovePath\(string rowId, string language\)' `
    'ProjectVoiceMapState 必须提供按语种删路径的 RemovePath。'
Test-SourcePattern $models 'public IEnumerable<string> EnumerateAllPaths' `
    '映射表必须能枚举全部路径（同步 / 清理 / 重复引用判断）。'
Test-SourcePattern $models 'SchemaVersion' `
    '映射表必须带 schemaVersion（v2 = 一行多语种）。'

# 旧的一行一文件写法不许回来。
$modelsSource = Read-Source $models
if ($modelsSource -ne '' -and $modelsSource -match 'Dictionary<string, string> Voices \{ get; set; \}') {
    Add-Issue '映射表不许退回 Dictionary<string,string> Voices（一行一文件），多语种要 Dictionary<string, Dictionary<string,string>>。'
}

# --- 5. 文件落位：按语种分目录 ----------------------------------------------

Test-SourcePattern $paths 'GetProjectChapterVoiceFolderPath\(ProjectInfo project, string chapterCode, string language\)' `
    '语音目录必须带语种：Voice/<章>/<语种>/。'
Test-SourcePattern $paths 'GetProjectVoiceOriginalsFolderPath\(ProjectInfo project, string chapterCode, string language\)' `
    '语音原件目录必须带语种，否则两种语言同名 wav 会互相覆盖。'
Test-SourcePattern $paths 'GetProjectVoiceLoudnessCachePath\(ProjectInfo project, string chapterCode, string language\)' `
    '响度缓存必须按语种分文件（缓按文件名索引，多语种会互相覆盖判定）。'

Test-MethodPattern $voiceTool 'GetCurrentChapterVoiceFiles' 'VoiceLanguage' `
    '列语音文件必须只看当前语种目录。'
Test-MethodPattern $voiceTool 'HasNonCanonicalVoiceFiles' 'VoiceLanguage' `
    '判「格式不对」必须只看当前语种目录。'
Test-MethodPattern $voiceTool 'CleanupOrphanVoiceFiles' 'VoiceLanguage' `
    '清理孤儿文件必须只看当前语种目录（别的语种的文件不能当孤儿删）。'

# --- 6. 服务：导入 / 改名 / 移除都带语种 ------------------------------------

Test-SourcePattern 'Services/ProjectVoiceAssetService.cs' 'string language' `
    '语音资产服务必须收语种参数。'
Test-SourcePattern 'Services/ProjectVoiceAssetService.cs' 'state.SetPath\(row.Id, language, targetPath\)' `
    '导入语音必须写进当前语种的映射。'
Test-SourcePattern 'Services/Audio/VoiceOriginalArchiveService.cs' 'string language' `
    '语音原件服务必须收语种参数。'
Test-SourcePattern 'Services/Audio/VoiceLoudnessCacheService.cs' 'string language' `
    '响度缓存服务必须收语种参数。'

# --- 7. 同步：VoiceMaps 按当前语种写 ----------------------------------------

Test-SourcePattern 'Services/UnrealSyncService.cs' 'VoiceTrackSettingsStore' `
    'Unreal 同步写语音映射时必须从项目语种列表取语种（默认→主槽，第二→次槽）。'
Test-MethodPattern 'Services/UnrealSyncService.cs' 'BuildVoiceMaps' 'languages\[0\]' `
    '默认语种（Languages 第一个）必须写主槽 VoiceMaps。'

# --- 8. 筛选：语种缺失（2026-12-12） ----------------------------------------

Test-SourcePattern $textTool 'LanguageMissing' `
    '筛选枚举缺 LanguageMissing：补次级语种时要能筛出「当前语种没有、别的语种有」的行。'
Test-MethodPattern $textTool 'RebuildVoiceFilterFlyout' `
    'AddItem\("未设置语音", "Missing"\);\s*AddItem\("语种缺失", "LanguageMissing"\);' `
    '「语种缺失」必须紧跟在「未设置语音」下面（用户指定的位置）。'
Test-MethodPattern $textTool 'ApplyVoiceRowFilter' `
    'VoiceCoverageService\.CollectRowsVoicedInOtherLanguages' `
    '「语种缺失」必须复用 VoiceCoverageService 收出行集合（和文本分区查账同一份），别在页面里另写一遍。'
Test-MethodPattern $textTool 'ApplyVoiceRowFilter' 'VoiceCoverageService\.IsLanguageMissing' `
    '「语种缺失」的判据必须走共用服务（当前语种没有、别的语种有），不许内联复制。'
Test-SourcePattern 'Services/VoiceCoverageService.cs' 'IsLanguageMissing' `
    '语音查账 / 语种缺失的判据服务必须在（Services/VoiceCoverageService.cs）。'
Test-MethodPattern 'Services/VoiceCoverageService.cs' 'IsLanguageMissing' '!HasVoice' `
    '「语种缺失」的判据必须是「当前语种没有」而不是「任意语种没有」。'
Test-MethodPattern $textTool 'ProjectTextToolVoiceFilterItem_Click' '语种已经配过的行' `
    '选中「语种缺失」后要提示判的是哪个语种（否则用户不知道在补哪一套）。'
Test-MethodPattern $textTool 'DescribeVoiceRowFilter' '语种缺失' `
    'DescribeVoiceRowFilter 要认识新筛选项。'

# --- 9. 右键：从其他语种复制（2026-12-12） ----------------------------------

Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' '从其他语种复制' `
    '语音行右键菜单必须有「从其他语种复制」。'
Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' 'copyFromOtherLanguageItem.IsEnabled' `
    '别的语种也没有来源时，这一项要置灰（不能点了只弹一句"没有"）。'
Test-SourcePattern $voiceTool 'private async Task CopyVoiceFromOtherLanguageAsync' `
    '缺 CopyVoiceFromOtherLanguageAsync：复制动作要和导入走同一条路。'
Test-MethodPattern $voiceTool 'CopyVoiceFromOtherLanguageAsync' 'ImportVoiceIntoRowAsync' `
    '复制必须复用 ImportVoiceIntoRowAsync（转码 / 命名 / 映射 / 按钮刷新才一致）。'
Test-MethodPattern $voiceTool 'GetVoiceSourcesInOtherLanguages' 'VoiceLanguage' `
    '来源列表必须排除当前语种。'
Test-MethodPattern $voiceTool 'GetVoiceSourcesInOtherLanguages' 'File.Exists' `
    '来源必须是文件真实存在的（映射里挂着但文件没了不算来源）。'

# --- 10. 切语种：不重铺表格（2026-12-12） -----------------------------------

$switchBody = [regex]::Match(
    (Read-Source $textTool),
    '(?ms)private void SwitchVoiceLanguage\(.*?(?=^\s*(?:public|private|internal|protected)\s+|\z)').Value
if ($switchBody -eq '') {
    Add-Issue '找不到 SwitchVoiceLanguage。'
}
else {
    if ($switchBody -match 'RefreshProjectTextToolPage') {
        Add-Issue '切语种不许重铺表格：用户要来回对照听，重铺会把滚动位置打回顶部、行也重造。'
    }
    if ($switchBody -notmatch 'RebindVoiceDbCell' -or $switchBody -notmatch 'UpdateProjectVoiceButton') {
        Add-Issue '切语种要就地刷新语音按钮与 DB 列（不重铺的前提下）。'
    }
}

# --- 11. 章节卡页：一键规整全部语音（2026-12-12） ---------------------------

$xamlSource = Read-Source 'MainWindow.xaml'
if ($xamlSource -ne '') {
    if ($xamlSource -notmatch 'x:Name="VoiceBatchNormalizeSettingsSection"') {
        Add-Issue '齿轮面板缺 VoiceBatchNormalizeSettingsSection：语音章节卡页的一键规整入口。'
    }
    if ($xamlSource -notmatch 'Click="VoiceBatchNormalizeButton_Click"') {
        Add-Issue '一键规整按钮必须挂 VoiceBatchNormalizeButton_Click。'
    }
}

Test-MethodPattern 'MainWindow.AssetLibrary.Variants.cs' 'UpdateAssetLibrarySettingsSectionsForCurrentLocation' 'isVoiceChapterBrowser' `
    '一键规整分组必须只在语音章节卡页显示。'
Test-SourcePattern $voiceTool 'private async Task RunAllChaptersVoiceNormalizeAsync' `
    '缺 RunAllChaptersVoiceNormalizeAsync：批量入口要单独一条（不绑定当前章）。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' 'MeasureAsync' `
    '一键规整必须先测 DB（MeasureAsync）。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' 'NormalizeAsync' `
    '一键规整要复用 VoiceBatchProcessor.NormalizeAsync。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' 'EnsureOriginals' `
    '规整前必须补原始版（没有回退点不动手）。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' '_voiceLoudnessCacheService.Write' `
    '测量与规整结果都要写回响度缓存（按章 + 语种）。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' 'item.NeedsFix' `
    '只规整超差项，达标与未测过的不动。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' 'foreach \(var chapter in chapters\)' `
    '必须遍历所有章节。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' 'foreach \(var language in languages\)' `
    '必须遍历所有语种。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' 'UnifyVoiceFormatsAsync' `
    '一键规整必须先统一格式（2026-12-12 用户：格式统一也要做）。'
Test-MethodPattern $voiceTool 'RunAllChaptersVoiceNormalizeAsync' 'NormalizeVoiceFileNames' `
    '一键规整要规范文件名（2026-12-12 用户：有很多命名不规范）。'
Test-MethodPattern $voiceTool 'NormalizeVoiceFileNames' 'RenameOriginal' `
    '改名后原始版必须跟着改名，否则「还原最初版」会静默失效。'

# --- 12. 右键：编辑音频子菜单（2026-12-12） ---------------------------------

Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' 'MenuFlyoutSubItem \{ Text = "编辑音频" \}' `
    '「编辑音频」必须做成次级菜单（参考文本分区的「打开」子菜单）。'
Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' 'Adobe Audition' `
    '编辑音频子菜单里要有 Adobe Audition。'
Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' 'SoundCraft' `
    '编辑音频子菜单里要有 SoundCraft。'
Test-MethodPattern $voiceTool 'EditProjectVoiceAudio' 'editorPath' `
    'EditProjectVoiceAudio 必须收编辑器路径（两个子项走同一条启动路径）。'

# --- 13. 危险区与说话人区（上一版定下的版式，别被改回去） -------------------

Test-MethodPattern $voiceTool 'BuildVoiceResetField' 'SystemFillColorCriticalBrush' `
    '「清空所有音频处理」必须用危险色，不能是普通按钮。'
Test-MethodPattern $voiceTool 'BuildVoiceResetField' '保存' `
    '危险区必须说明"点按钮只是记下来、保存后才执行"。'
Test-MethodPattern $textTool 'BuildSpeakerIndicatorSection' 'MaxHeight = 192' `
    '说话人列表必须限高 6 行，否则弹窗要靠外层滚两次。'
Test-MethodPattern $textTool 'BuildSpeakerIndicatorSection' 'HyperlinkButton' `
    '说话人区必须有全选 / 清空两颗小按钮。'

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个语音设置 / 多语种检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Voice settings dialog and multi-language checks passed.'
