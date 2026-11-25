$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$xamlPath = Join-Path $root 'MainWindow.xaml'
$xaml = Get-Content -Raw -Encoding UTF8 -LiteralPath $xamlPath
$issues = [System.Collections.Generic.List[string]]::new()

$toolsStart = $xaml.IndexOf('x:Name="StoryInspectorToolsScrollViewer"', [StringComparison]::Ordinal)
$canvasStart = $xaml.IndexOf('x:Name="StoryEditorCanvasHost"', [StringComparison]::Ordinal)
# 边界用"剧情编辑器页面之后的那一页"来定：原来这里用的是 StoryFloatingTipsPanel，
# 那块提示面板 2026-11-25 删掉了（统一走 TipToast），所以换成素材库页面的起点。
$pageEnd = $xaml.IndexOf('x:Name="AssetLibraryPage"', [StringComparison]::Ordinal)
if ($toolsStart -lt 0 -or $canvasStart -le $toolsStart -or $pageEnd -le $canvasStart) {
    $issues.Add('Could not isolate the story tools and bottom-editor XAML regions.')
}
else {
    $toolsBlock = $xaml.Substring($toolsStart, $canvasStart - $toolsStart)
    $editorBlock = $xaml.Substring($canvasStart, $pageEnd - $canvasStart)

    if ($toolsBlock -notmatch 'Header="行与小节"[\s\S]*?AddSectionCommand[\s\S]*?DeleteRowCommand') {
        $issues.Add('Create-section and delete-row commands must live in the collapsed tools panel.')
    }
    if ($editorBlock -match 'AddSectionCommand|DeleteRowCommand') {
        $issues.Add('Low-frequency create-section and delete-row commands must be removed from the bottom editor controls.')
    }
    if ($editorBlock -notmatch '<ColumnDefinition Width="224"\s*/>') {
        $issues.Add('The bottom navigation column should shrink to 224 pixels to give text editing more width.')
    }
    if ($editorBlock -notmatch 'InsertStoryRowBeforeButton[\s\S]*?InsertStoryRowAfterButton') {
        $issues.Add('The bottom editor must retain both left and right insertion commands.')
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story editor tool-placement checks passed.'
