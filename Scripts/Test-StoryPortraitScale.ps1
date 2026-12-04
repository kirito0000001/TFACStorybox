$ErrorActionPreference = 'Stop'

# 剧情编辑器立绘显示尺寸（2026-12-04 因立绘标准变化而重做，改了三轮才定）。
#
# 【三次踩坑记，别重犯】
#   立绘画布 5282x4500（**宽大于高**），人物只占纵向 73%（HeadTop 1050 .. FootBottom 4340），
#   左右各有一片透明。立绘位则是竖长的。
#
#   ① Uniform + 不缩放：整张画布按宽度装进格子 → 高度只剩一小截 → 人物再缩一次 → 显得很小。
#   ② 只把系数从 3.15 调到 3.75：在①的基础上放大一小块，几乎没变化。
#   ③ UniformToFill：按高度填满，但**把左右溢出的部分直接裁掉** → 人物被横向砍一半、也不居中。
#
# 【正解】Uniform（整张图完整、永远水平居中、永不横向裁切）+ 缩放顶满高度。
#   缩放以横向中心（X=0.5）对称长开，两边一起溢出、被 Clip 均等裁掉 → 人物必然居中。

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

# --- 1. 画布规范还是 5282x4500 ---
if ($canvasSpec -notmatch 'Width = 5282' -or $canvasSpec -notmatch 'Height = 4500') {
    $issues.Add('Portrait canvas spec changed: re-derive the preview scale and band constants.')
}

# --- 2. 必须是 Uniform，绝不能是 UniformToFill ---
if ($preview -notmatch 'Stretch = Stretch\.Uniform,') {
    $issues.Add('Portrait preview must use Uniform so the image stays horizontally centred and never gets side-cropped.')
}
if ($preview -match 'Stretch = Stretch\.UniformToFill') {
    $issues.Add('UniformToFill crops the left/right overflow and cuts the character in half - do not use it here.')
}

# --- 3. 横向锚点必须是 0.5（人别被砍一半 / 别跑到一边）---
# 完整立绘钉在人物区间下沿（脚底）；上半身故意偏下（约 0.62 处）——「不需要看到脚」。
if ($preview -notmatch 'Point\(0\.5, StoryCharacterBandBottom\)') {
    $issues.Add('Full-body portraits must anchor at the portrait band bottom.')
}
if ($preview -notmatch 'bandHeight \* 0\.62') {
    $issues.Add('Upper-body anchor must sit low in the band (0.62) so the feet stay out of frame.')
}
if ($preview -match 'Point\([^0-9][^,]*,') {
    $issues.Add('The render origin X must stay the literal 0.5: any other value shifts the character sideways.')
}

# --- 4. 系数按位数分开，且 5 位最大（格子最窄）---
# 2026-12-04 用户反馈"有点太小"，在上一版基础上整体 x1.6。
if ($preview -notmatch '<= 3 => showFull \? 1\.45 : 3\.2') {
    $issues.Add('Three-slot upper-body scale must be 3.2 (the x1.6 bump the user asked for).')
}
if ($preview -notmatch '_ => showFull \? 2\.4 : 5\.28') {
    $issues.Add('Five-slot (narrowest) must keep the largest scale pair (2.4 / 5.28).')
}
if ($preview -notmatch 'if \(compact\)[\s\S]{0,160}?return showFull \? 1\.0 : 2\.6;') {
    $issues.Add('The compact speaker column must keep its own scale pair (1.0 / 2.6).')
}

# --- 5. 立绘位下边距必须为 0（否则被 220 高的文本坞挡住）---
# 这条是"人被砍一半"的第二个原因：立绘位伸到文本坞底下去了。
if ($interaction -notmatch 'new Thickness\(4, -8, 4, 0\)') {
    $issues.Add('Three-slot bottom margin must be 0: the 220px text dock otherwise covers the lower half of the portrait.')
}
if ($interaction -match 'new Thickness\(4, -8, 4, -44\)') {
    $issues.Add('Bottom margin -44 reaches under the text dock and clips the portrait.')
}
# 5 位那种错落是为了避免相邻角色头部撞在一起，别抹平。
if ($interaction -notmatch 'i % 2 == 0 \? 0 : 22') {
    $issues.Add('Five-slot layout must keep the 22px stagger between neighbouring portraits.')
}

# --- 6. 裁剪仍然限制在 Border 内（Uniform 缩放后的左右溢出靠它裁）---
if ($preview -notmatch 'border\.Clip = new RectangleGeometry') {
    $issues.Add('Border clipping was removed: scaled portraits would bleed across slots.')
}

# --- 7. 人物区间常量仍然从规整预设推出来 ---
if ($preview -notmatch 'StoryCharacterBandTop =\s*\r?\n?\s*PortraitCanvasGuidePresets\.Default\.HeadTop') {
    $issues.Add('The portrait band must still come from PortraitCanvasGuidePresets, not a magic number.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story portrait scale checks passed.'
