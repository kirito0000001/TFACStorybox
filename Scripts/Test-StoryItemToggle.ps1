$ErrorActionPreference = 'Stop'

# 道具图开关（2026-12-05）：用户在素材库里手建了两条普通函数
#   显示道具   ItemShow   —— 取值 ItemShow_{道具图下标}
#   道具显示关闭 ItemOFF   —— 取值就是主代号本身，没有参数
# 两者类似 VFXON / VFXOFF：描述"道具图现在显不显示"同一个状态，**互斥**。
#
# 取值存在 Custom 里（不进 CSV 列），和特殊音效同一套。
#
# 【为什么按主代号认，不按 Id】这两条是用户手建的普通函数（Kind=Value、无分支），
# Id 是随机 GUID。主代号就是取值的字面前缀，本来就是它最有意义的名字。
#
# 【最容易漏的两处】
#   ① 只写 ItemShow、不带下标 —— 走到最后的 `return indicator`，引擎只能看到"显示道具"却不知道显示哪个。
#   ② 互斥没做 —— 同一句里 ItemShow_3 和 ItemOFF 并存，最终状态取决于谁在后面，
#      而右栏会列出两行互相矛盾的状态。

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

$templates = Read-Source 'Services/StoryFunctionService.Templates.cs'
$service = Read-Source 'Services/StoryFunctionService.cs'
$inspector = Read-Source 'Services/StoryRowInspectorService.cs'
$functions = Read-Source 'MainWindow.Story.Functions.cs'

# --- 1. 模板识别 ---
if ($templates -notmatch 'public static bool IsItemShowFunctionTemplate') {
    $issues.Add('StoryFunctionService must expose IsItemShowFunctionTemplate.')
}
if ($templates -notmatch 'public static bool IsItemOffFunctionTemplate') {
    $issues.Add('StoryFunctionService must expose IsItemOffFunctionTemplate.')
}
foreach ($indicator in @('ItemShow', 'ItemOFF')) {
    if ($templates -notmatch [regex]::Escape("`"$indicator`"")) {
        $issues.Add("Template detection must match the $indicator indicator.")
    }
}

# --- 2. 取值解析 ---
if ($service -notmatch 'public static bool TryParseItemShowIndex\(') {
    $issues.Add('StoryFunctionService must expose TryParseItemShowIndex.')
}
# ItemShow_3 必须被当成"已登记"，否则检查器标「未登记」、还会被收成一条新函数卡。
if ($service -notmatch '(?s)IsItemShowFunctionTemplate\(function\)\s*&&\s*TryParseItemShowIndex') {
    $issues.Add('IsRegisteredFunctionValue must accept ItemShow_n: otherwise the row shows as unregistered and gets collected as a new function card.')
}

# --- 3. 取值分发：ItemShow 必须带下标，ItemOFF 不带 ---
$build = [regex]::Match(
    $functions,
    '(?s)private async Task<string\?> BuildStoryFunctionValueAsync[\s\S]*?(?=\r?\n        private )').Value
if ($build.Length -eq 0) {
    $issues.Add('BuildStoryFunctionValueAsync not found.')
}
else {
    # 按结构边界取 ItemShow 那一段：从 IsItemShowFunctionTemplate 到 IsItemOffFunctionTemplate。
    # 不用固定字符窗口 —— 那段注释长度会变，写死 N 个字符迟早误报。
    $showBranch = [regex]::Match(
        $build,
        '(?s)IsItemShowFunctionTemplate\(function\)(.*?)IsItemOffFunctionTemplate\(function\)').Groups[1].Value
    if ($showBranch.Length -eq 0) {
        $issues.Add('Could not locate the ItemShow branch in BuildStoryFunctionValueAsync.')
    }
    elseif ($showBranch -notmatch 'ChooseStoryItemIndexAsync') {
        $issues.Add('ItemShow must pick a prop image and write ItemShow_{index}.')
    }
    if ($showBranch -notmatch '\{indicator\}_\{itemIndex\.Value\}') {
        $issues.Add('ItemShow value must be "{indicator}_{index}", not a bare indicator.')
    }
    if ($build -notmatch '(?s)IsItemOffFunctionTemplate\(function\)[\s\S]{0,200}?return indicator;') {
        $issues.Add('ItemOFF has no parameter: it must return the indicator itself.')
    }
    # 必须在"有分支"分支之前拦下 —— 这两条没有分支，落到后面就只剩一个裸代号。
    $branchIndex = $build.IndexOf('if (function.Branches.Count > 0)')
    $itemIndex = $build.IndexOf('IsItemShowFunctionTemplate(function)')
    if ($itemIndex -gt $branchIndex -and $branchIndex -ge 0) {
        $issues.Add('The ItemShow branch must come before the generic branch handling, or it degrades to a bare indicator.')
    }
}

# --- 4. 互斥：两个写入点都要过同一个 helper ---
if ($functions -notmatch 'private string ApplyStoryItemToggleExclusion\(') {
    $issues.Add('MainWindow must provide ApplyStoryItemToggleExclusion: ItemShow and ItemOFF describe one state and cannot coexist.')
}
if ($functions -notmatch '(?s)row\.Set\("Custom", ApplyStoryItemToggleExclusion\(') {
    $issues.Add('Writing Custom for ItemShow/ItemOFF must go through ApplyStoryItemToggleExclusion.')
}
$exclusionUses = [regex]::Matches($functions, 'ApplyStoryItemToggleExclusion\(').Count
# 一次定义 + 两处调用（追加 / 更换取值）
if ($exclusionUses -lt 3) {
    $issues.Add('Both write paths (append and replace-value) must apply the exclusion, not just one.')
}
if ($functions -match 'private string ApplyStoryItemToggleExclusion[\s\S]{0,600}?newValue\b[^\r\n]*;\s*$') {
    # 只是防呆，不强制
}

# --- 5. 检查器把下标翻成道具名 ---
if ($inspector -notmatch 'IReadOnlyList<StoryAssetChoice>\? itemChoices = null') {
    $issues.Add('BuildFunctionInspector must accept itemChoices so the row can show a prop name.')
}
if ($inspector -notmatch '(?s)IsItemShowFunctionTemplate\(owner\)[\s\S]{0,400}?TryParseItemShowIndex') {
    $issues.Add('The inspector must translate ItemShow_n into the prop name.')
}
if ($inspector -notmatch '关闭道具图显示') {
    $issues.Add('ItemOFF must render as readable text in the inspector, not a bare indicator.')
}

# --- 6. 候选来自道具图片目录，且带预览 ---
$choices = [regex]::Match(
    $functions,
    '(?s)private List<StoryAssetChoice> GetStoryItemChoices\(\)[\s\S]*?(?=\r?\n        /// <summary>|\r?\n        private )').Value
if ($choices.Length -eq 0) {
    $issues.Add('GetStoryItemChoices not found.')
}
else {
    if ($choices -notmatch 'GetPropImageFolderPath') {
        $issues.Add('Prop choices must read the 道具图片 folder.')
    }
    if ($choices -notmatch 'ImageSetPrefix\.Prop') {
        $issues.Add('Prop file names must be parsed with ImageSetPrefix.Prop (Item00_戒指.png).')
    }
    if ($choices -notmatch 'PreviewPath:') {
        $issues.Add('Prop choices must carry PreviewPath: a prop is picked by looking at it.')
    }
}

# --- 7. 两个检查器调用点都要把 itemChoices 传进去 ---
foreach ($file in @('MainWindow.Story.Functions.cs', 'MainWindow.Story.Media.cs')) {
    $src = Read-Source $file
    if ($src -notmatch 'GetStoryItemChoices\(\)') {
        $issues.Add("$file must pass itemChoices to the inspector build call.")
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story item toggle checks passed.'
