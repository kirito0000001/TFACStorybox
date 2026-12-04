$ErrorActionPreference = 'Stop'

# 右栏「本句 → 说话人」分区（2026-12-04 新增）。
#
# 这一块和左下角那个说话人按钮**显示同一个事实，但来源不同**：
#   · 左下角读 ViewModel 的编辑态（可能是刚输入、还没归一成中文名的值）；
#   · 分区读这一行真正存进 TalkChar 的值 —— 它回答的是"这句到底是谁在说"。
# 所以两者不能合并成一个属性，也不能让分区去读 SpeakerText。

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
$service = Read-Source 'Services\StorySpeakerService.cs'

# --- 1. 分区在「本句」页里，且有自己的标题 ---
if ($xaml -notmatch 'Text="说话人"\s+Style="\{StaticResource StoryInspectorSectionTitleStyle\}"') {
    $issues.Add('The 本句 panel must have a 说话人 section with the shared section-title style.')
}
if ($xaml -notmatch 'x:Name="StorySpeakerInspectorRow"') {
    $issues.Add('The speaker section needs its own row (StorySpeakerInspectorRow).')
}
# 分区必须在「函数」组之前（本句的顺序：素材 → 说话人 → 函数 → 选项）。
$speakerIndex = $xaml.IndexOf('x:Name="StorySpeakerInspectorRow"')
$functionIndex = $xaml.IndexOf('Text="函数" Style="{StaticResource StoryInspectorSectionTitleStyle}"')
if ($speakerIndex -lt 0 -or $functionIndex -lt 0 -or $speakerIndex -gt $functionIndex) {
    $issues.Add('The 说话人 section must sit before the 函数 section inside 本句.')
}
# 别忘了「函数」标题本身 —— 之前改 XAML 时被误删过一次。
if ($functionIndex -lt 0) {
    $issues.Add('The 函数 section title must still exist.')
}

# --- 2. 三个绑定属性都在 ViewModel 上 ---
foreach ($prop in @('CurrentSpeakerValueText', 'CurrentSpeakerCountText', 'CurrentSpeakerTip')) {
    if ($xaml -notmatch "Binding $prop") {
        $issues.Add("XAML must bind $prop.")
    }
    if ($vm -notmatch "public string $prop") {
        $issues.Add("StoryEditorViewModel must expose $prop.")
    }
}

# --- 3. 分区读的是行里的真值，不是编辑态 ---
if ($code -notmatch 'UpdateStorySpeakerInspector[\s\S]{0,900}?Get\("TalkChar"\)') {
    $issues.Add('The speaker section must read TalkChar from the row, not the editing ViewModel value.')
}
if ($code -notmatch 'StorySpeakerService\.Describe\(') {
    $issues.Add('The speaker section text must come from StorySpeakerService.Describe so旁白/别名/自定义 stay in one place.')
}
# 点击复用同一个弹窗，别另写一套交互。
if ($code -notmatch 'StorySpeakerInspectorRow_Click[\s\S]{0,300}?StorySpeakerButton_Click') {
    $issues.Add('Clicking the speaker row must reuse StorySpeakerButton_Click.')
}
# 换说话人之后分区要跟着刷（放在 UpdateStorySpeakerButton 的方法体里）。
if ($code -notmatch '(?s)private void UpdateStorySpeakerButton\(\).*?UpdateStorySpeakerInspector\(\)') {
    $issues.Add('UpdateStorySpeakerButton must refresh the inspector section too.')
}

# --- 4. Service 那边的四种口径 ---
foreach ($badge in @('旁白', '自定义', '角色', '别名')) {
    if ($service -notmatch "`"$badge`"") {
        $issues.Add("StorySpeakerService.Describe must label the '$badge' case.")
    }
}
# 别名要说明共用谁的素材，绑定失效要说原因。
if ($service -notmatch '别名：素材共用') {
    $issues.Add('Alias speakers must state which character they borrow assets from.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story speaker section checks passed.'
