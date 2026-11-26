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

$contracts = Read-Source 'Services\DialogContracts.cs'
$storyDialog = Read-Source 'Services\StoryDialogService.cs'
$winUiDialog = Read-Source 'Services\WinUiDialogService.cs'
$storyModels = Read-Source 'Models\StoryModels.cs'
$storyAssets = Read-Source 'MainWindow.Story.Assets.cs'
$storyFunctions = Read-Source 'MainWindow.Story.Functions.cs'

# 1) 新控件必须已经退场：回到旧的 ListView 路径。
if (Test-Path -LiteralPath (Join-Path $root 'Controls\AssetPicker.xaml')) {
    Add-Issue 'AssetPicker 控件应已删除（弹窗回退到旧版 ListView）。'
}
if ($winUiDialog -match 'SelectWithAssetPickerAsync|new AssetPicker') {
    Add-Issue 'WinUiDialogService 不应再引用 AssetPicker。'
}
if ($winUiDialog -notmatch 'SelectionMode = ListViewSelectionMode\.Single') {
    Add-Issue '素材弹窗必须回到 ListView 原生单选（保留选中动画）。'
}

# 2) 只加搜索框：EnableSearch 时在说明和列表之间放 TextBox。
if ($contracts -notmatch 'bool EnableSearch = false') {
    Add-Issue '选择框契约必须保留 EnableSearch 开关。'
}
if ($contracts -notmatch 'string\? SearchText = null') {
    Add-Issue '选择项必须能带搜索用的文件名文本。'
}
if ($winUiDialog -notmatch 'if \(request\.EnableSearch\)' -or
    $winUiDialog -notmatch 'PlaceholderText = "搜索名称 / 编号"') {
    Add-Issue 'EnableSearch 时必须在旧列表上加搜索框。'
}
if ($winUiDialog -notmatch 'ApplySearchFilter' -or
    $winUiDialog -notmatch 'ParseSearchTokens' -or
    $winUiDialog -notmatch 'MatchesSearch') {
    Add-Issue '搜索框必须能分词并过滤列表。'
}
if ($winUiDialog -notmatch 'OrdinalIgnoreCase' -or
    $winUiDialog -notmatch 'listItem\.Content as string') {
    Add-Issue '搜索必须大小写不敏感，并匹配行文字。'
}
if ($winUiDialog -notmatch 'listView\.Items\.Contains\(selected\)' -or
    $winUiDialog -notmatch 'listView\.SelectedItem = selected') {
    Add-Issue '过滤后必须保留原来的选中项。'
}
if ($winUiDialog -notmatch '没有匹配的素材') {
    Add-Issue '过滤到空时必须给出提示。'
}

# 3) 旧行为保留：悬停预览 / 试听、动作行、短说明。
if ($storyDialog -notmatch 'CreateLazyImagePreviewToolTip' -or
    $storyDialog -notmatch 'HoverAudioPath: choice\.AudioPath') {
    Add-Issue '旧弹窗的悬停预览与试听必须保留。'
}
if ($storyDialog -notmatch 'items\.Add[\s\S]*?actionRow\.Name[\s\S]*?items\.AddRange') {
    Add-Issue '动作行必须仍然排在素材行前面。'
}
if ($storyDialog -notmatch 'EnableSearch: true') {
    Add-Issue '素材弹窗必须打开搜索框。'
}
if ($storyDialog -notmatch 'SearchText: GetAssetSearchText\(choice\)') {
    Add-Issue '素材弹窗必须把文件名带进搜索文本。'
}
if ($storyDialog -notmatch '选择要写入当前剧情行的素材索引。') {
    Add-Issue '素材弹窗的短说明必须保留（长文案会把弹窗撑宽）。'
}

# 4) 标签 / 差分 / 自定义选中必须彻底退场。
if ($storyModels -match 'VariantGroupKey|IReadOnlyList<string>\? Tags') {
    Add-Issue 'StoryAssetChoice 不应再带标签 / 差分组字段。'
}
if ($storyAssets -match 'EnrichStoryAssetChoicesForPicker|GetStoryAssetTagUsages') {
    Add-Issue '开弹窗前不应再读标签 / 差分。'
}
if ($storyFunctions -notmatch 'SelectAssetChoiceAsync\(title, choices, currentIndex, actionRow\)') {
    Add-Issue '更换素材命令必须直接把原始候选交给旧弹窗。'
}
if ($contracts -match 'SelectionDialogTag|AvailableTags|VariantGroupKey|IsActionRow|IndexText') {
    Add-Issue '选择框契约不应再带标签 / 差分 / 自定义选中字段。'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个素材弹窗回退检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Asset picker search checks passed.'
