$ErrorActionPreference = 'Stop'

# 小节编号的显示口径（2026-12-12）。
#
# 【背景】项目里有两种编号：
#   内部存储 1 基（StoryDocument.Sections[].Number、RowSections、GetCurrentSection）
#   面向人 0 基（下拉框「第 0 小节」、Choice 代号 M5-21-Choice8 里的 21）
#
# 换算只有一处：StorySectionDisplay.ToDisplayIndex / FormatName。
# 2026-12-12 出过一次漂移：「选项与分支」的定位按钮用内部序号拼文案，
# 同一个第 22 节，按钮写「第 22 小节」、下拉写「第 21 小节」，用户直接看懵。
#
# 这个脚本钉两件事：
#   ① 除了 StorySectionDisplay，任何地方都不许自己拼「第 N 小节」；
#   ② Choice 代号的前缀必须仍是 0 基（editorSection - 1）。
#      以后要改成 1 基就是**全量迁移**（数据 + CSV + 同步 + 引擎 AllRoad），
#      不是改这一个字符串，所以先把它钉住。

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

# --- 1. 唯一允许拼小节号的文件 ---
$display = Read-Source 'Services/StorySectionDisplay.cs'
if ($display -notmatch 'return \$"第 \{ToDisplayIndex\(internalSection\)\} 小节";') {
    $issues.Add('StorySectionDisplay.FormatName must stay the single place that renders "第 N 小节".')
}
if ($display -notmatch 'internalSection - 1') {
    $issues.Add('StorySectionDisplay must keep the internal(1-based) -> display(0-based) conversion.')
}

# --- 2. 其它文件不许自己拼 ---
# 抓「第 {…} 小节」这种插值；`小节` 后面紧跟数字的也算。
$scanFiles = @(
    Get-ChildItem -Path $root -Filter '*.cs' -Recurse -File |
        Where-Object {
            $_.FullName -notmatch '\\obj\\' -and
            $_.FullName -notmatch '\\bin\\' -and
            $_.Name -ne 'StorySectionDisplay.cs'
        }
)

foreach ($file in $scanFiles) {
    $text = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName
    if ($text -notmatch '小节') {
        continue
    }

    $lineNumber = 0
    foreach ($line in ($text -split "`r?`n")) {
        $lineNumber++
        # 只关心把变量拼进「第 … 小节」的地方
        if ($line -match '第 \{' -and $line -match '小节') {
            $relative = $file.FullName.Substring($root.Length).TrimStart('\', '/')
            $issues.Add("$relative`:$lineNumber 自己拼了小节编号 —— 请改用 StorySectionDisplay.FormatName。")
        }
    }
}

# --- 3. Choice 代号 0 基 ---
$service = Read-Source 'Services/StoryFunctionService.cs'
if ($service -notmatch 'Math\.Max\(0, editorSection - 1\):00') {
    $issues.Add('Choice 函数名的小节段必须仍是 0 基（editorSection - 1）。改成 1 基属于全量迁移，不能顺手改。')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story section numbering checks passed.'
