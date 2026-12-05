$ErrorActionPreference = 'Stop'

# 剧情编辑器「转场」行（2026-12-05）：改成本句检查器里可点击的一行。
#
# 【为什么要这一条】转场以前是只读文字，显示成
#     「本句先应用：1：正常黑屏转场」/「沿用：0：游戏入场黑屏」
# 用户要求：① 点它可以切换值；② 文字里**不要再有「本句先应用 / 沿用」前缀**，
# 只显示「索引：备注」。
#
# 【参考实现是「特殊音效」那条，不是背景 / BGM / 环境音】
# 转场和特殊音效是同一类：值写在 Custom 列里、同一句只能有一个，
# 改了要**就地替换**。背景 / BGM / 环境音走的是"素材号列"（BGindex / BGM / Scene），
# 结构完全不同，照搬会写出错的东西。这条约束也钉在这儿。
#
# 【候选从哪来】跟随函数卡的分支表，不许写死（用户 2026-12-05 明确要求）。
# 我最初写死了 0/1/2 三条并给了个"协议不该被改"的理由，但那样函数卡上改过的名字
# 在右栏显示不出来，引擎加模式还得回来改代码。分支表就是唯一出处。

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
$inspector = Read-Source 'Services/StoryRowInspectorService.cs'
$media = Read-Source 'MainWindow.Story.Media.cs'
$functions = Read-Source 'MainWindow.Story.Functions.cs'

# --- 1. 转场行必须可点击，并且绑到自己的处理函数 ---
if ($xaml -notmatch '(?s)Label="转场"[^>]*Click="StoryTransitionRow_Click"') {
    $issues.Add('The transition row must be clickable and wired to StoryTransitionRow_Click.')
}
if ($xaml -match '(?s)Label="转场"[^>]*IsReadOnly="True"') {
    $issues.Add('The transition row must not stay IsReadOnly: that makes it unclickable (IsHitTestVisible=false).')
}

# --- 2. 文案里不许再有「本句先应用 / 沿用」前缀 ---
# 这两句是 2026-12-05 之前 TransitionText 的写法，重写文案时最容易顺手加回来。
foreach ($prefix in @('本句先应用：', '沿用：')) {
    if ($inspector -match [regex]::Escape($prefix)) {
        $issues.Add("TransitionText must not carry the '$prefix' prefix any more: the row shows only 'index: remark'.")
    }
}

# --- 3. 文字必须是 GetBackgroundTransitionModeDisplay（索引 + 备注）---
if ($inspector -notmatch 'var transitionText = StoryFunctionService\.GetBackgroundTransitionModeDisplay\(transitionMode\);') {
    $issues.Add("TransitionText must be exactly GetBackgroundTransitionModeDisplay: index plus remark, nothing else.")
}
# 「本句有没有写这条函数」这个信息不能跟着前缀一起丢掉，它由 HasTransitionFunction 承载。
if ($inspector -notmatch 'return new StoryFunctionInspector\(functionRows, transitionText, hasTransitionFunction, transitionMode\);') {
    $issues.Add('HasTransitionFunction must still be reported: it is where the "applies to this row" fact now lives.')
}

# --- 4. ClearStoryFunctionTips 那条兜底文案同样不许带前缀 ---
if ($media -match '\$"沿用：\{StoryFunctionService\.GetBackgroundTransitionModeDisplay') {
    $issues.Add('ClearStoryFunctionTips must not re-add the "沿用：" prefix either.')
}

# --- 5. 点击处理：照「特殊音效」的做法（行内替换 + 只有一条）---
$handler = [regex]::Match(
    $functions,
    '(?s)private async void StoryTransitionRow_Click[\s\S]*?(?=\r?\n        private |\r?\n    }\r?\n)').Value
if ($handler.Length -eq 0) {
    $issues.Add('StoryTransitionRow_Click not found.')
}
else {
    if ($handler -notmatch 'IsBackgroundTransitionFunctionTemplate') {
        $issues.Add('The handler must locate the transition function by template, not by a hard-coded indicator.')
    }
    if ($handler -notmatch 'TryParseBackgroundTransitionMode') {
        $issues.Add('The handler must parse the existing value out of the Custom column.')
    }
    if ($handler -notmatch 'values\[existingIndex\] = newValue') {
        $issues.Add('An existing transition value must be replaced in place, like the sound-effect row does.')
    }
    if ($handler -notmatch 'QueueCurrentStoryDocumentSave\(\)') {
        $issues.Add('The handler must queue the document save itself: nothing else will see this change.')
    }
    # 不能改素材号列 —— 转场只写 Custom。
    foreach ($column in @('"BGindex"', '"BGM"', '"Scene"')) {
        if ($handler -match $column) {
            $issues.Add("The transition handler must not touch ${column}: the transition value belongs to the Custom column.")
        }
    }
    # 候选必须来自函数卡的分支表（2026-12-05 用户：不写死，跟随函数那边的设置）。
    # 之前在代码里写死过 0/1/2 三条；那样函数卡改了名右栏就对不上，引擎加模式也得改代码。
    if ($handler -notmatch 'function\.Branches') {
        $issues.Add('Transition candidates must come from the function card branches, not from a hard-coded list.')
    }
    foreach ($hardCoded in @('"0：游戏入场黑屏"', '"1：正常黑屏转场"', '"2：背景图渐变过渡"')) {
        if ($handler -match [regex]::Escape($hardCoded)) {
            $issues.Add("The transition handler must not hard-code the candidate name ${hardCoded}: read the branch remark instead.")
        }
    }
    # 但分支表里的代号仍要卡在 0/1/2 —— 那是 TryParseBackgroundTransitionMode 认得回来的范围。
    if ($handler -notmatch 'Mode is >= 0 and <= 2') {
        $issues.Add('Branches must be filtered to modes 0-2: other codes would be written to Custom but never parse back.')
    }
    # 分支没写备注时用协议内置名字兜底，不能只显示一个号。
    if ($handler -notmatch 'GetBackgroundTransitionModeRemark') {
        $issues.Add('A branch without a remark must fall back to GetBackgroundTransitionModeRemark, not show a bare number.')
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story transition row checks passed.'
