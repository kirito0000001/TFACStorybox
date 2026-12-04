$ErrorActionPreference = 'Stop'

# 说话人小卡按**角色体型**取景（2026-12-04）。
#
# 【问题】那一格是 9 倍放大，可见高度约一个头。而不同体型的头在画布上位置差很多：
#   青少年头顶 1050/4500 = 0.233
#   小学生头顶 1600/4500 = 0.356
# 写死锚点 0.23，小学生体型只剩脖子以下 —— 脸全在画面之外。
#
# 【两件事配套】
#   ① 体型必须能被记录：ReferencePreset 原来只在"执行规整"时落盘，
#      换了下拉没点规整就丢了（现在是切换即保存）。
#   ② 说话人卡的锚点和系数都由体型推出来：头高 = (脚底-头顶)/头身数，
#      系数让"一个头×余量"填满一屏，锚点让头顶贴住画面顶端。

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

$service = Read-Source 'Services\StorySpeakerService.cs'
$preview = Read-Source 'MainWindow.Story.Preview.cs'
$normalize = Read-Source 'MainWindow.AssetLibrary.Normalize.cs'
$normalizePage = Read-Source 'Controls\PortraitNormalizePage.xaml.cs'

# --- ① 体型能被记录 ---
# 事件参数必须是 string（id），不能是 internal 的 PortraitCanvasGuidePreset ——
# 那样放进 public 事件签名会报 CS7025 可访问性不一致。
if ($normalizePage -notmatch 'public event EventHandler<string>\? PresetChanged;') {
    $issues.Add('PresetChanged must expose the preset id as string: the preset type is internal (CS7025).')
}
if ($normalizePage -match 'public event EventHandler<PortraitCanvasGuidePreset>') {
    $issues.Add('Do not put the internal preset type in a public event signature.')
}
if ($normalizePage -notmatch '(?s)SetSelectedPreset\(PortraitCanvasGuidePreset preset\).*?PresetChanged\?\.Invoke\(this, preset\.Id\)') {
    $issues.Add('SetSelectedPreset must be the single place that raises PresetChanged, passing preset.Id.')
}
if ($normalize -notmatch 'PortraitNormalizePage_PresetChanged') {
    $issues.Add('The window must persist the chosen body type when the preset changes.')
}
# 只写 ReferencePreset，别把 Scale/Offset 覆盖掉。
if ($normalize -notmatch '(?s)PortraitNormalizePage_PresetChanged.*?Scale = existing\?\.Scale \?\? 1.*?ReferencePreset = preset\.Id') {
    $issues.Add('Saving the body type must preserve the existing Scale/Offset values.')
}
# 重复打开时不能累积处理器。
if ($normalize -notmatch 'PresetChanged -= PortraitNormalizePage_PresetChanged;[\s\S]{0,120}?PresetChanged \+= PortraitNormalizePage_PresetChanged;') {
    $issues.Add('The PresetChanged handler must be detached before attaching, or reopening stacks handlers.')
}

# --- ② 取景按体型算 ---
if ($service -notmatch 'GetHeadFraming\(') {
    $issues.Add('StorySpeakerService must expose GetHeadFraming (single place for the head maths).')
}
if ($service -notmatch 'preset\.FootBottom - preset\.HeadTop') {
    $issues.Add('Head height must come from the preset (FootBottom - HeadTop) divided by HeadCount.')
}
if ($service -notmatch 'preset\.HeadCount') {
    $issues.Add('Framing must use the preset head count, not a hardcoded one.')
}
# 锚点必须"头顶贴画面顶端"，不是以头中心为锚 —— 后者会让头顶永远露不进来。
if ($service -notmatch 'headTop \* scale / \(scale - 1\)') {
    $issues.Add('Anchor must be solved for "head top at frame top" (headTop * scale / (scale - 1)).')
}
if ($service -notmatch '1 / \(headFraction \* Headroom\)') {
    $issues.Add('Scale must make one head fill the cell (1 / (headFraction * Headroom)).')
}

# --- ③ 说话人卡用这套，主视图不用 ---
if ($preview -notmatch '(?s)GetStorySpeakerHeadFraming\(CharacterInfo\? character\).*?GetPortraitCanvasProfile.*?ReferencePreset') {
    $issues.Add('The story preview must read the character''s ReferencePreset to frame the speaker cell.')
}
if ($preview -notmatch 'compact\s*\?\s*GetStorySpeakerHeadFraming\(character\)') {
    $issues.Add('Only the speaker cell should use body-type framing.')
}
if ($preview -notmatch 'headFraming\?\.AnchorY \?\? StorySlotPreviewAnchorY') {
    $issues.Add('The speaker cell takes the computed anchor; the main viewport keeps its constant.')
}
if ($preview -notmatch 'headFraming\?\.Scale \?\? 9\.0') {
    $issues.Add('The speaker cell takes the computed scale.')
}
if ($preview -notmatch 'return 1\.75;') {
    $issues.Add('Full-body mode must still use its own fixed scale (1.75).')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story speaker head framing checks passed.'
