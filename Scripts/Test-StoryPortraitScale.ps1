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

# --- 3. 锚点：横向必须 0.5，纵向必须"头顶对顶端"（不切头、不露腿）---
if ($preview -notmatch 'Point\(0\.5, StoryCharacterBandBottom\)') {
    $issues.Add('Full-body portraits must anchor at the portrait band bottom.')
}
# 上半身锚点必须由 scale 解出来：y - y/scale = BandTop → y = BandTop*scale/(scale-1)
# 写死一个数（比如 0.62）会随系数变化而跑偏 —— 那正是"露出腿"的那一版。
if ($preview -notmatch 'StoryCharacterBandTop \* scale / \(scale - 1\)') {
    $issues.Add('Upper-body anchor must be solved from scale so the head lands exactly at the frame top.')
}
if ($preview -match 'bandHeight \* 0\.62') {
    $issues.Add('A hardcoded 0.62 anchor frames the legs instead of the torso.')
}
if ($preview -notmatch 'Math\.Clamp\(raised, StoryCharacterBandTop, StoryCharacterBandBottom\)') {
    $issues.Add('The solved anchor must be clamped into the portrait band.')
}
# 头顶上方要留一点空白（"抬高一点点"）。写成可见高度的比例，各档观感一致。
if ($preview -notmatch 'headAligned - \(1 / scale\) \* StoryCharacterUpperBodyHeadroom') {
    $issues.Add('Upper-body anchor must add headroom above the head, as a fraction of visible height.')
}
if ($preview -match 'StoryCharacterUpperBodyHeadroom = 0;') {
    $issues.Add('Zero headroom puts the head flush against the frame top.')
}
# 锚点函数体里每一处 Point 的 X 都必须是字面量 0.5（横向居中是硬要求）。
# 只在这个函数体内查，避免被别处的 Point 误伤。
if ($preview -match '(?s)GetStoryCharacterPreviewAnchor\(bool compact, bool showFull, double scale\).*?(?=private |\z)') {
    $anchorBody = $Matches[0]
    $xs = [regex]::Matches($anchorBody, 'Point\(\s*([^,\r\n]+),')
    if ($xs.Count -eq 0) {
        $issues.Add('The anchor helper must return at least one Point.')
    }
    foreach ($x in $xs) {
        if ($x.Groups[1].Value.Trim() -ne '0.5') {
            $issues.Add("Anchor X must be the literal 0.5 (found '$($x.Groups[1].Value.Trim())'): otherwise the character shifts sideways.")
        }
    }
}
else {
    $issues.Add('GetStoryCharacterPreviewAnchor signature changed without updating this check.')
}
# 锚点和缩放必须用同一个 scale（各档系数不同）。
if ($preview -notmatch 'GetStoryCharacterPreviewAnchor\(compact, showFull, scale\)') {
    $issues.Add('The anchor must receive the same scale used for the transform.')
}

# --- 4. 系数按位数分开，且 5 位最大（格子最窄）---
# 2026-12-04 用户两次调大：先 ×1.6（2.0→3.2），确认取景没问题后再 ×1.4（3.2→4.48）。
if ($preview -notmatch '<= 3 => showFull \? 1\.45 : 4\.48') {
    $issues.Add('Three-slot upper-body scale must be 4.48 (the second x1.4 bump).')
}
if ($preview -notmatch '_ => showFull \? 2\.4 : 7\.39') {
    $issues.Add('Five-slot (narrowest) must keep the largest scale pair (2.4 / 7.39).')
}
if ($preview -notmatch 'if \(compact\)[\s\S]{0,160}?return showFull \? 1\.0 : 3\.64;') {
    $issues.Add('The compact speaker column must keep its own scale pair (1.0 / 3.64).')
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
