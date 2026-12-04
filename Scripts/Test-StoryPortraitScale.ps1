$ErrorActionPreference = 'Stop'

# 剧情编辑器立绘显示尺寸（2026-12-04）。
#
# 【教训】这天我为了"放大立绘"改了 Stretch、锚点公式、位边距，还写了一堆
# 依赖画布比例的三角计算，结果越改越歪。最后把整块 revert 回原版，
# **只在 GetStoryCharacterPreviewScale 那组数字上乘 1.4** 就对了。
#
# 所以这个脚本只钉两件事：
#   ① 不许再改 Stretch / 对齐 / 锚点（原版的组合是能用的，动了就要重新推一遍）
#   ② 系数保持在放大后的量级（防止被谁手滑改回旧值）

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

$preview = Read-Source 'MainWindow.Story.Preview.cs'

# --- 1. 拉伸与对齐：保持原版组合，别动 ---
if ($preview -notmatch 'Stretch = Stretch\.Uniform,') {
    $issues.Add('Portrait images must keep Stretch=Uniform.')
}
if ($preview -match 'Stretch = Stretch\.UniformToFill') {
    $issues.Add('UniformToFill crops the character sideways; the original Uniform setup is correct.')
}
if ($preview -notmatch 'VerticalAlignment = showFull \? VerticalAlignment\.Bottom : VerticalAlignment\.Stretch') {
    $issues.Add('Keep the original vertical alignment (Bottom / Stretch).')
}
if ($preview -notmatch 'HorizontalAlignment = HorizontalAlignment\.Stretch') {
    $issues.Add('Keep the original horizontal alignment (Stretch).')
}

# --- 2. 锚点：原版的三个数（1.0 / 0.22 / 0.3）---
if ($preview -notmatch 'Point\(0\.5, 1\.0\)') {
    $issues.Add('Full-body portraits must keep the original bottom anchor (0.5, 1.0).')
}
# 之前那些基于画布比例的解算已经删掉，别又长回来。
if ($preview -match 'StoryCharacterBandTop|StoryCharacterCanvasAspect|StoryCharacterUpperBodyHeadroom') {
    $issues.Add('Do not reintroduce the canvas-ratio anchor maths: the plain original values work.')
}

# --- 3. 系数：3 位上半身 4.4（原 3.15 的约 1.4 倍）---
if ($preview -notmatch '<= 3 => showFull \? 2\.05 : 4\.4') {
    $issues.Add('Three-slot upper-body scale must be 4.4 (about 1.4x the original 3.15).')
}
if ($preview -match '<= 3 => showFull \? 2\.05 : 3\.15') {
    $issues.Add('The 3.15 value predates the 2026-12-04 portrait standard change.')
}
if ($preview -notmatch '_ => showFull \? 1\.7 : 3\.4') {
    $issues.Add('Five-slot scale must be enlarged consistently (3.4).')
}
# 说话人那一格的取景**不再是常量**（2026-12-04 起按角色体型算）。
# 详细检查在 Test-StorySpeakerHeadFraming.ps1；这里只钉"别退回写死的值"。
# 背景：写死锚点时小学生体型（头顶 0.356）只剩脖子以下，脸在画面之外。
if ($preview -match 'StorySpeakerPreviewAnchorY') {
    $issues.Add('The speaker anchor must come from the body type now, not a hardcoded constant.')
}
if ($preview -notmatch 'headFraming\?\.AnchorY') {
    $issues.Add('The speaker cell must take its anchor from GetStorySpeakerHeadFraming.')
}
# 主视图仍然是固定常量（那几格是"头顶到腰"，和头身关系不大）。
if ($preview -notmatch 'StorySlotPreviewAnchorY = 0\.34;') {
    $issues.Add('Main-viewport slot anchor must stay its own constant (0.34).')
}
if ($preview -match 'compact \? 0\.\d+ : 0\.\d+\)') {
    $issues.Add('Do not inline the anchors as one ternary again: the two cases need independent handling.')
}

# --- 4. 位边距：原版的负边距（往上顶出去，让头顶不被切）---
$interaction = Read-Source 'MainWindow.Story.Interaction.cs'
if ($interaction -notmatch 'new Thickness\(4, -24, 4, -44\)') {
    $issues.Add('Keep the original three-slot margins (-24 top / -44 bottom).')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story portrait scale checks passed.'
