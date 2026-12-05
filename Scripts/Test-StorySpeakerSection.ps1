$ErrorActionPreference = 'Stop'

# 右栏「本句 → 说话人」分区（2026-12-04）。
#
# 【口径】用户原话：「本局栏里面的说话人状态指的是当前角色，服装，表情，滤镜。」
# 所以这块显示的是**这一位现在的整套状态（四行）**，不是一个名字。
# 也只读 —— 改这些走预览区右键 / 快捷键，这里不重复开一套编辑入口。
#
# 数据源是这一行真正存进 CSV 的值，不是左下角那个编辑态（后者可能还是没归一的中文名）。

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
$vm = Read-Source 'ViewModels\StoryEditorViewModel.cs'
$models = Read-Source 'Models\StoryModels.cs'
$service = Read-Source 'Services\StorySpeakerService.cs'

# --- 1. 分区位置与标题 ---
if ($xaml -notmatch 'Text="说话人"\s+Style="\{StaticResource StoryInspectorSectionTitleStyle\}"') {
    $issues.Add('The 本句 panel must have a 说话人 section with the shared section-title style.')
}
$speakerIndex = $xaml.IndexOf('CurrentSpeakerItems')
$functionIndex = $xaml.IndexOf('Text="函数" Style="{StaticResource StoryInspectorSectionTitleStyle}"')
if ($speakerIndex -lt 0 -or $functionIndex -lt 0 -or $speakerIndex -gt $functionIndex) {
    $issues.Add('The 说话人 section must sit before the 函数 section inside 本句.')
}
if ($functionIndex -lt 0) {
    $issues.Add('The 函数 section title must still exist.')
}

# --- 2. 四行：角色 / 服装 / 表情 / 滤镜 ---
if ($xaml -notmatch 'ItemsSource="\{Binding CurrentSpeakerItems\}"') {
    $issues.Add('The speaker section must list the per-layer rows (CurrentSpeakerItems).')
}
foreach ($label in @('"角色"', '"服装"', '"表情"', '"滤镜"')) {
    if ($code -notmatch $label) {
        $issues.Add("Speaker inspector must emit a $label row.")
    }
}
# 装饰不在这一组里（用户只要四样，且装饰在剧情里是 1 起，语义不同）。
$buildItems = [regex]::Match(
    $code,
    '(?s)private List<StorySpeakerInspectorItem> BuildStorySpeakerInspectorItems.*?(?=\r?\n    /// )').Value
if ($buildItems -match 'CharacterLayerKind\.Adorn') {
    $issues.Add('The speaker section must not add an 装饰 row: only 角色/服装/表情/滤镜 were asked for.')
}
if ($models -notmatch 'record StorySpeakerInspectorItem') {
    $issues.Add('StorySpeakerInspectorItem must stay the row type for this section.')
}
if ($vm -notmatch 'ObservableCollection<StorySpeakerInspectorItem> CurrentSpeakerItems') {
    $issues.Add('StoryEditorViewModel must expose CurrentSpeakerItems.')
}
if ($vm -notmatch 'SetCurrentSpeakerItems') {
    $issues.Add('StoryEditorViewModel must provide SetCurrentSpeakerItems.')
}

# --- 3. 只读（不重复开编辑入口）---
if ($xaml -notmatch 'ItemsSource="\{Binding CurrentSpeakerItems\}"[\s\S]{0,800}?IsReadOnly="True"') {
    $issues.Add('Speaker status rows must be read-only.')
}
if ($code -match 'StorySpeakerInspectorRow_Click') {
    $issues.Add('The old clickable speaker row is gone; do not reintroduce a second edit entry point.')
}

# --- 3b. 说话人立绘卡不显示文字（信息已在右栏）---
$previewSrc = Read-Source 'MainWindow.Story.Preview.cs'
if ($previewSrc -notmatch '(?s)CreateStoryCharacterPreviewLabel[\s\S]{0,700}?if \(compact\)[\s\S]{0,120}?return null;') {
    $issues.Add('The speaker portrait cell must render no label; its state already lives in the right panel.')
}
# 主视口（1~5 号位）必须保留标签 —— 那里没有别的文字说明。
# 2026-12-05：标签挪到**顶部**，内容是「几号位 / 名称 / 表情 / 装饰 / 滤镜」，
# 空的层不占行；顺序和"顶部"这两件事一起钉，免得谁又改回居中挡脸。
if ($previewSrc -notmatch '(?s)CreateStoryCharacterPreviewLabel[\s\S]{0,2600}?VerticalAlignment = VerticalAlignment\.Top') {
    $issues.Add('Main-viewport portrait label must sit at the top so it stops covering the face.')
}
if ($previewSrc -notmatch '(?s)new List<string> \{ positionLabel, displayName \}') {
    $issues.Add('Portrait label must lead with the slot index, then the character name.')
}
foreach ($detail in @('表情：', '装饰：', '滤镜：')) {
    if ($previewSrc -notmatch [regex]::Escape($detail)) {
        $issues.Add("Portrait label must be able to show the '$detail' line.")
    }
}
if ($previewSrc -match 'BuildOutlinedLabelText|ThemeShadow') {
    $issues.Add('Do not add text outlines/shadows: the speaker cell simply shows no text.')
}

# --- 4. 数据源是行里的真值 ---
if ($code -notmatch 'Get\("TalkChar"\)') {
    $issues.Add('The speaker section must read TalkChar from the row.')
}
if ($code -notmatch 'StoryCharacterSlotService\.GetLayerColumn\(0,') {
    $issues.Add('Layer values must be read through GetLayerColumn(0, ...) so it stays aligned with TalkBody/TalkFace/TalkVfx.')
}

# --- 4b. 刷新必须挂在公共出口上（2026-12-04「改了参数右栏不刷新」）---
#
# 改服装 / 表情 / 滤镜的路径有十几条（右键菜单、快捷键、连续更换、粘贴…），
# 一条条去加刷新必漏。所以必须挂在两个公共终点上：
#   ① 本句检查器的唯一出口 UpdateStoryToolbarCurrentInfo
#   ② 预览刷新的末尾（改图层的路径都会刷预览）
$functionsSrc = Read-Source 'MainWindow.Story.Functions.cs'
if ($functionsSrc -notmatch '(?s)private void UpdateStoryToolbarCurrentInfo\(\).*?UpdateStorySpeakerInspector\(\)') {
    $issues.Add('The speaker section must refresh from UpdateStoryToolbarCurrentInfo (the shared inspector exit).')
}
$previewSrc = Read-Source 'MainWindow.Story.Preview.cs'
if ($previewSrc -notmatch '(?s)private async Task RefreshStoryPreviewAsync\(\).*?UpdateStorySpeakerInspector\(\)') {
    $issues.Add('The speaker section must also refresh at the end of RefreshStoryPreviewAsync: most layer edits only touch the preview.')
}

# --- 4c. 弹窗换说话人必须自己刷预览（2026-12-05「换完说话人立绘不刷新」）---
#
# 这个弹窗**先把 TalkChar 写进行里**（为了右栏立刻更新），然后才 ScheduleStoryRowSave。
# 于是 350ms 后 SaveCurrentStoryRow 跑起来时，row.Get("TalkChar") 已经等于新值：
# speakerChanged 恒 false，换说话人又通常不改台词 → changed 也 false
# → `if (changed)` 里那条 RefreshStoryPreviewAsync 永远走不到。
# 所以这条路径必须自己刷，不能指望 debounce。
$textEditingSrc = Read-Source 'MainWindow.Story.TextEditing.cs'
$applyBody = [regex]::Match(
    $textEditingSrc,
    '(?s)private void ApplyStorySpeakerSelection[\s\S]*?(?=\r?\n    /// )').Value
if ($applyBody.Length -eq 0) {
    $issues.Add('ApplyStorySpeakerSelection not found.')
}
else {
    if ($applyBody -notmatch 'RefreshStoryPreviewAsync\(\)') {
        $issues.Add('Changing the speaker must refresh the preview directly: writing TalkChar into the row first makes speakerChanged always false by the time the debounce fires.')
    }
    if ($applyBody -notmatch 'Set\("TalkChar",') {
        $issues.Add('ApplyStorySpeakerSelection must still write TalkChar into the row immediately (the inspector reads the row, not the edit state).')
    }
    # ⚠️ 写进行里就必须自己入队保存（2026-12-05 用户报「设置什么都不会触发保存」）。
    #
    # 这里 6b11492 引入过一个真实回归：它把 TalkChar 提前写进行里（为了右栏立刻更新），
    # 但只调了 ScheduleStoryRowSave()，指望 350ms 后的 SaveCurrentStoryRow 发现差异。
    # 差异早被吃掉 → speakerChanged 恒 false；换说话人不改台词 → changed 也 false
    # → 那个 if (changed) 从不进去 → 文档从没进过保存队列。
    # 行只活在内存里，读出来一切正常，一退出章节就回到磁盘上的旧数据。
    if ($applyBody -notmatch 'QueueCurrentStoryDocumentSave\(\)') {
        $issues.Add('ApplyStorySpeakerSelection writes TalkChar into the row, so it must queue the document save itself: the debounce can no longer see the difference and will never save it.')
    }
}

# --- 5. 文案口径仍在 Service 里 ---
foreach ($badge in @('旁白', '自定义', '角色', '别名')) {
    if ($service -notmatch "`"$badge`"") {
        $issues.Add("StorySpeakerService.Describe must label the '$badge' case.")
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story speaker section checks passed.'
