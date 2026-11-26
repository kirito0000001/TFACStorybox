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

$pickerXaml = Read-Source 'Controls\AssetPicker.xaml'
$picker = Read-Source 'Controls\AssetPicker.xaml.cs'
$contracts = Read-Source 'Services\DialogContracts.cs'
$storyDialog = Read-Source 'Services\StoryDialogService.cs'
$winUiDialog = Read-Source 'Services\WinUiDialogService.cs'
$storyModels = Read-Source 'Models\StoryModels.cs'
$storyAssets = Read-Source 'MainWindow.Story.Assets.cs'
$storyFunctions = Read-Source 'MainWindow.Story.Functions.cs'

# 1) 控件骨架：搜索框、标签 chips、手动管选中的列表、底部计数。
foreach ($name in @('SearchBox', 'TagPanel', 'RowList', 'CountText', 'EmptyText')) {
    if ($pickerXaml -notmatch ('x:Name="{0}"' -f [regex]::Escape($name))) {
        Add-Issue "AssetPicker.xaml 缺少 $name。"
    }
}
if ($picker -notmatch 'public sealed partial class AssetPicker : UserControl') {
    Add-Issue 'AssetPicker 必须是独立的 UserControl（弹窗形态收在控件里）。'
}
if ($pickerXaml -notmatch 'SelectionMode="None"') {
    Add-Issue '素材列表必须手动管选中（SelectionMode=None），否则组头会被当成可选项。'
}
if ($picker -notmatch 'AttachRowTap' -or $picker -notmatch 'UIElement\.TappedEvent') {
    Add-Issue '行点击必须挂在行自己身上（Tapped），不能依赖 ListView.ItemClick。'
}
if ($picker -notmatch 'RowList\.Items\.Clear\(\)') {
    Add-Issue '筛选必须只增删现有行，不能重建整个列表控件。'
}

# 2) 搜索：分词、大小写不敏感、认 #标签。
if ($picker -notmatch 'ParseSearchTokens' -or
    $picker -notmatch 'StringSplitOptions\.RemoveEmptyEntries' -or
    $picker -notmatch 'OrdinalIgnoreCase') {
    Add-Issue '素材搜索必须分词并大小写不敏感。'
}
if ($picker -notmatch "TrimStart\('#'\)") {
    Add-Issue '素材搜索必须认 #标签 写法（和素材库漏斗一致）。'
}
if ($picker -notmatch 'MatchesToken' -or
    $picker -notmatch 'item\.Tags' -or
    $picker -notmatch 'item\.SearchText') {
    Add-Issue '搜索必须匹配标签、文件名和行文字。'
}

# 3) 标签筛选：多选 AND；动作行永远可见。
if ($picker -notmatch '_selectedTags' -or $picker -notmatch 'SetTagFilter') {
    Add-Issue 'AssetPicker 必须支持标签多选筛选。'
}
if ($picker -notmatch 'row\.Item is \{ IsActionRow: true \}' -or
    $picker -notmatch '!item\.IsActionRow && Matches\(item, tokens\)') {
    Add-Issue '动作行必须永远可见，不参与搜索与标签筛选。'
}
if ($picker -notmatch '筛出 \{visibleAssets\} / \{totalAssets\} 条' -or
    $picker -notmatch '共 \{totalAssets\} 条') {
    Add-Issue '底部必须显示总数 / 筛出数。'
}

# 4) 选中与键盘：单击选中、双击/回车确认、↓ 从搜索框进列表。
if ($picker -notmatch 'ConfirmRequested' -or $picker -notmatch 'VirtualKey\.Enter') {
    Add-Issue '素材弹窗必须支持回车确定。'
}
if ($picker -notmatch 'VirtualKey\.Down' -or $picker -notmatch 'RowList\.Focus') {
    Add-Issue '搜索框按 ↓ 必须能进列表。'
}
if ($picker -notmatch 'BuildSelectedText' -or $picker -notmatch 'IndexText') {
    Add-Issue '底部必须显示当前选中的素材号。'
}

# 5) 试听 / 预览沿用旧口径；控件不读文件、不读标签。
if ($picker -notmatch 'AudioPreviewPlayer' -or $picker -notmatch 'HoverDelayMs = 250') {
    Add-Issue '素材弹窗必须保留 0.25 秒悬停试听。'
}
if ($picker -notmatch 'ToolTipService\.SetPlacement') {
    Add-Issue '图片预览必须留在左侧（不挡列表和右栏）。'
}
if ($picker -match '\bFile\.' -or $picker -match 'GetTags\(' -or $picker -match 'AssetMetadataService') {
    Add-Issue 'AssetPicker 不能在控件里读文件或标签元数据；数据必须由调用方喂进来。'
}
if ($picker -match '\.OrderBy') {
    Add-Issue 'AssetPicker 不能重排素材；顺序必须和索引一致。'
}

# 6) 契约：标签、差分组、搜索开关、可用标签、动作行。
if ($contracts -notmatch 'record SelectionDialogTag' -or
    $contracts -notmatch 'IReadOnlyList<string>\? Tags' -or
    $contracts -notmatch 'VariantGroupKey' -or
    $contracts -notmatch 'bool EnableSearch = false' -or
    $contracts -notmatch 'AvailableTags') {
    Add-Issue '选择弹窗契约必须带上标签、差分组、搜索开关与可用标签。'
}
if ($storyModels -notmatch 'IReadOnlyList<string>\? Tags' -or
    $storyModels -notmatch 'VariantGroupKey') {
    Add-Issue 'StoryAssetChoice 必须能携带只读标签与差分组名。'
}

# 7) 接线：EnableSearch 走新控件；动作行不能被预选。
if ($winUiDialog -notmatch 'request\.EnableSearch' -or
    $winUiDialog -notmatch 'SelectWithAssetPickerAsync') {
    Add-Issue 'WinUiDialogService 必须在 EnableSearch 时走 AssetPicker。'
}
if ($winUiDialog -notmatch 'picker\.ConfirmRequested' -or
    $winUiDialog -notmatch 'DisposeAudioPreview') {
    Add-Issue '素材弹窗必须支持双击/回车确认，并在关闭时释放试听。'
}
if ($storyDialog -notmatch 'EnableSearch: true' -or
    $storyDialog -notmatch 'Tags: choice\.Tags' -or
    $storyDialog -notmatch 'VariantGroupKey: choice\.VariantGroupKey' -or
    $storyDialog -notmatch 'IsActionRow: true' -or
    $storyDialog -notmatch '!choice\.IsAction && choice\.Index == currentIndex') {
    Add-Issue 'StoryDialogService 必须传标签/差分组/动作行，且不能把动作行当成当前素材预选。'
}

# 8) 富化：只读当前剧情绑定的素材库，只在开弹窗时算。
if ($storyAssets -notmatch 'EnrichStoryAssetChoicesForPicker' -or
    $storyAssets -notmatch '_assetMetadataService\.GetTags\(' -or
    $storyAssets -notmatch '_assetMetadataService\.GetTagsInFolder\(' -or
    $storyAssets -notmatch '_currentStoryAssetLibrary') {
    Add-Issue '素材候选必须在开弹窗前用当前剧情素材库富化标签。'
}
if ($storyAssets -notmatch 'AssetVariantGroupingService\.TrySplitRemark' -or
    $storyAssets -notmatch 'GetStoryAssetRemark') {
    Add-Issue '差分组必须按原始备注现算，不能拿弹窗显示名拆。'
}
if ($storyFunctions -notmatch 'EnrichStoryAssetChoicesForPicker\(fieldName, choices\)' -or
    $storyFunctions -notmatch 'GetStoryAssetTagUsages\(fieldName\)') {
    Add-Issue '更换背景/BGM/环境音的命令必须在开弹窗前富化候选与标签。'
}

# 9) 旧行为不动：图片条带 / 纯文字列表保持原路径，短说明保留。
if ($winUiDialog -notmatch 'SelectWithImageStripAsync' -or $winUiDialog -notmatch 'ImageStripPicker') {
    Add-Issue '非素材选择（图片条带 / 纯文字列表）必须保持原路径。'
}
if ($storyDialog -notmatch '选择要写入当前剧情行的素材索引。') {
    Add-Issue '素材弹窗的短说明必须保留（长文案会把弹窗撑宽）。'
}

# 10) 差分折叠：按备注组名现算，≥2 才折叠，组头只负责展开/收起。
if ($picker -notmatch 'AssetPickerRowKind\.GroupHeader' -or
    $picker -notmatch 'CreateGroupHeaderRow' -or
    $picker -notmatch 'ToggleGroup') {
    Add-Issue '差分折叠必须有独立的组头行与展开/收起入口。'
}
if ($picker -notmatch 'group\.Items\.Count < 2') {
    Add-Issue '只有一张的差分不能折叠成组头。'
}
if ($picker -notmatch '_expandedGroups' -or
    $picker -notmatch 'match\?\.GroupKey is \{ Length: > 0 \}') {
    Add-Issue '打开弹窗时必须自动展开当前选中项所在的差分组。'
}
if ($picker -notmatch 'SelectedMark' -or $picker -notmatch 'containsSelection') {
    Add-Issue '折叠组头必须标出当前选中项在组里。'
}
if ($picker -notmatch '筛选时平铺' -or
    $picker -notmatch 'if \(filterActive\)') {
    Add-Issue '搜索/标签筛选时必须平铺命中素材，不显示组头。'
}
if ($picker -notmatch 'var header = group\.Header' -or
    $picker -notmatch '_rowByItem\[item\]') {
    Add-Issue '组头必须在首个成员的位置，组员按索引顺序展开。'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个素材弹窗检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story asset picker checks passed.'
