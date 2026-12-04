$ErrorActionPreference = 'Stop'

# 剧情编辑器立绘显示尺寸（2026-12-04 因立绘标准变化而放大）。
#
# 这一套是**三个数联动**，改一个就要看另外两个：
#   ① 缩放系数  GetStoryCharacterPreviewScale —— 放多大
#   ② 锚点      GetStoryCharacterPreviewAnchor —— 以哪儿为中心（决定露出哪一段）
#   ③ 位边距    UpdateStoryCharacterSlotLayout —— 负上边距，让 Border 伸出预览区上沿
#
# 为什么不只是"把系数调大"：
#   RenderTransform 不参与布局，而 Border 上有 Clip（ClipPreviewBorderToBounds），
#   所以放大的部分出界就被裁掉 —— 缩放实际是**裁切放大**。
#   可见区间 = [y - y/scale, y + (1-y)/scale]，锚点 y 越小看到的位置越靠上。
#   只调系数不调锚点，结果会是"人物变大但只剩下半身"。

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
$xaml = Read-Source 'MainWindow.xaml'

# --- 1. 系数：比旧值大（旧值是 3.15 / 2.05 / 1.75 …）---
if ($preview -notmatch 'GetStoryCharacterPreviewScale\(bool compact, bool showFull\)') {
    $issues.Add('GetStoryCharacterPreviewScale must stay the single place deciding portrait size.')
}
# 3 位、上半身：最容易看的那一档，必须比旧的 3.15 大。
if ($preview -notmatch '<= 3 => showFull \? 2\.3 : 3\.75') {
    $issues.Add('The common 3-slot upper-body scale must stay enlarged (3.75); it was 3.15 before the 2026-12-04 standard.')
}
# 完整立绘也要一起大，否则切到"完整"会突然缩小。
if ($preview -notmatch 'showFull \? 2\.3 : 3\.75') {
    $issues.Add('Full-body scale must be enlarged together with upper-body scale.')
}
# 说话人那一列窄，系数单独给。
if ($preview -notmatch 'if \(compact\)[\s\S]{0,120}?return showFull \? 1\.95 : 4\.9;') {
    $issues.Add('The compact speaker column must keep its own scale pair.')
}

# --- 2. 锚点：必须还是"完整立绘钉底边"，且上半身往高处调过 ---
if ($preview -notmatch 'GetStoryCharacterPreviewAnchor\(bool compact, bool showFull\)') {
    $issues.Add('The scale centre must stay in one helper so zoom and crop cannot drift apart.')
}
if ($preview -notmatch 'if \(showFull\)[\s\S]{0,300}?Point\(0\.5, 1\.0\)') {
    $issues.Add('Full-body portraits must anchor at the bottom edge so the feet stay put while zooming.')
}
# 上半身：0.2（旧值 0.3）—— 锚点越小看到的位置越高。
if ($preview -notmatch 'Point\(0\.5, compact \? 0\.16 : 0\.2\)') {
    $issues.Add('Upper-body anchor must stay raised (0.16 / 0.2): a larger value crops the zoom to the legs.')
}
# 渲染时必须用这个 helper，不能又内联一份 Point。
if ($preview -notmatch 'RenderTransformOrigin = GetStoryCharacterPreviewAnchor\(compact, showFull\)') {
    $issues.Add('The Image must take its render origin from GetStoryCharacterPreviewAnchor.')
}
if ($preview -match 'RenderTransformOrigin = showFull\s*\r?\n?\s*\?\s*new Windows\.Foundation\.Point') {
    $issues.Add('Do not inline the render origin again: it must stay in the helper.')
}

# --- 3. 位边距：3 位时必须有够大的负上边距，否则 Border 上边界会切掉头顶 ---
if ($interaction -notmatch 'visibleSlots\[i\]\.Margin = count <= 3\s*\r?\n?\s*\? new Thickness\(4, -60, 4, -44\)') {
    $issues.Add('Three-slot layout must keep the -60 top margin so enlarged portraits are not clipped at the top.')
}
if ($interaction -notmatch 'count == 4[\s\S]{0,80}?new Thickness\(4, -42, 4, -24\)') {
    $issues.Add('Four-slot layout must keep a negative top margin too.')
}
# 5 位那种错落是为了避免相邻角色头部撞在一起，别抹平。
if ($interaction -notmatch 'i % 2 == 0 \? 0 : 22') {
    $issues.Add('Five-slot layout must keep the 22px stagger between neighbouring portraits.')
}

# --- 4. 裁剪仍然限制在 Border 内（说明"缩放=裁切放大"这个前提没变）---
# 如果哪天去掉了 Clip，上面的锚点解释就失效了，必须回来重新算。
if ($preview -notmatch 'border\.Clip = new RectangleGeometry') {
    $issues.Add('Border clipping was removed: the anchor reasoning no longer holds, re-derive the scale/anchor pair.')
}

# --- 5. 支架没被打散 ---
if ($xaml -notmatch 'x:Name="StoryCharacterSlot1"[\s\S]{0,2000}?x:Name="StoryCharacterSlot5"') {
    $issues.Add('The five story character slots must stay in the preview grid.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story portrait scale checks passed.'
