$ErrorActionPreference = 'Stop'

# 剧情编辑器立绘显示尺寸（2026-12-04 因立绘标准变化而重做）。
#
# 【为什么不能只调缩放系数】—— 这条是上一版踩过的坑，别重犯：
#   画布 5282x4500（**宽大于高**），人物只占纵向 HeadTop 1050 .. FootBottom 4340（约 73%），
#   左右还各有大片透明。而立绘位是竖长的。
#   用 Stretch=Uniform 时图按**宽度**贴进去 → 高度只剩一小截 → 人物在 73% 里再缩一次
#   → 系数从 3.15 调到 3.75 反而看着更小。
#
# 【正确做法】Stretch=UniformToFill（竖长容器里按高度填满）+ 锚点按人物区间算。
#   系数因此回到 1 附近，不再需要 3~4 倍。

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
$interaction = Read-Source 'MainWindow.Story.Interaction.cs'
$canvasSpec = Read-Source 'Services\PortraitCanvasNormalizationService.cs'

# --- 1. 画布规范还是 5282x4500，人物区间从它推出来 ---
if ($canvasSpec -notmatch 'Width = 5282' -or $canvasSpec -notmatch 'Height = 4500') {
    $issues.Add('Portrait canvas spec changed: re-derive StoryCharacterBandTop/Bottom and the preview scale.')
}
# 人物区间必须从预设推，不能又手写一个魔数（改了规整参数才会自动跟上）。
if ($preview -notmatch 'StoryCharacterBandTop =\s*\r?\n?\s*PortraitCanvasGuidePresets\.Default\.HeadTop') {
    $issues.Add('The portrait band top must come from PortraitCanvasGuidePresets.Default.HeadTop.')
}
if ($preview -notmatch 'StoryCharacterBandBottom =\s*\r?\n?\s*PortraitCanvasGuidePresets\.Default\.FootBottom') {
    $issues.Add('The portrait band bottom must come from PortraitCanvasGuidePresets.Default.FootBottom.')
}

# --- 2. 关键：必须 UniformToFill ---
# 这条一变回 Uniform，"怎么调都显得小"就会复发。
if ($preview -notmatch 'Stretch = Stretch\.UniformToFill') {
    $issues.Add('Portrait preview must use UniformToFill: the canvas is wider than tall, Uniform shrinks the character.')
}
if ($preview -match 'Stretch = Stretch\.Uniform,') {
    $issues.Add('Portrait preview must not fall back to Uniform (it makes the character smaller, whatever the scale).')
}

# --- 3. 系数回到 1 附近（不再靠 3~4 倍硬撑）---
if ($preview -notmatch 'return showFull \? 1\.0 : 1\.25;') {
    $issues.Add('Upper-body / full-body scale must stay near 1 now that UniformToFill does the work.')
}
if ($preview -notmatch 'if \(compact\)[\s\S]{0,160}?return showFull \? 1\.15 : 1\.6;') {
    $issues.Add('The compact speaker column must keep its own modest scale pair.')
}
# 防止有人又把系数改回 3.x 那种量级（说明 Stretch 被改回去了）。
if ($preview -match 'return showFull \? 2\.3 : 3\.75') {
    $issues.Add('Scale of 3.75 belongs to the old Uniform regime; with UniformToFill it means the image is being shrunk twice.')
}

# --- 4. 锚点按人物区间算 ---
if ($preview -notmatch 'BandBottom') {
    $issues.Add('Anchors must be expressed in the portrait band, not raw canvas coordinates.')
}
if ($preview -notmatch 'Point\(0\.5, StoryCharacterBandBottom\)') {
    $issues.Add('Full-body portraits must anchor at the portrait band bottom so the feet stay put.')
}
if ($preview -notmatch 'StoryCharacterBandTop \+ bandHeight \* upperBodyOffset') {
    $issues.Add('Upper-body anchor must sit inside the portrait band (head/chest), not on canvas blank space.')
}
if ($preview -notmatch 'RenderTransformOrigin = GetStoryCharacterPreviewAnchor\(compact, showFull\)') {
    $issues.Add('The Image must take its render origin from GetStoryCharacterPreviewAnchor.')
}

# --- 5. 立绘位不再靠大负边距往上顶 ---
# 用 UniformToFill 之后人物本来就在区间里，再顶 -60 会和背景对不齐。
if ($interaction -notmatch 'visibleSlots\[i\]\.Margin = count <= 3\s*\r?\n?\s*\? new Thickness\(4, -8, 4, -44\)') {
    $issues.Add('Three-slot layout must stop pushing portraits far above the preview area (UniformToFill handles it).')
}
if ($interaction -match 'new Thickness\(4, -60, 4, -44\)') {
    $issues.Add('The old -60 top margin belongs to the Uniform regime; it misaligns portraits now.')
}
# 5 位那种错落是为了避免相邻角色头部撞在一起，别抹平。
if ($interaction -notmatch 'i % 2 == 0 \? 0 : 22') {
    $issues.Add('Five-slot layout must keep the 22px stagger between neighbouring portraits.')
}

# --- 6. 裁剪仍然限制在 Border 内（UniformToFill 溢出的左右透明靠它裁掉）---
if ($preview -notmatch 'border\.Clip = new RectangleGeometry') {
    $issues.Add('Border clipping was removed: UniformToFill overflow would leak across slots.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story portrait scale checks passed.'
