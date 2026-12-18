$ErrorActionPreference = 'Stop'

# 背景图 / 道具图片的「规整」（清晰度上限）静态检查
#
# 口径（用户 2026-12-06）：
#   · 只限**宽度 1920**，等比缩、不裁切、不补边、比上限窄的不放大（目的是省占用）；
#   · 详情页里能规整单张；路径栏 ⚙ 里能一键规整整个分类；
#   · 备份进「源文件/规整前原件/<分类>」，单份永不覆盖；还原会把备份删掉。
#
# 这个脚本钉住四件事，不构建：
#   1. 判据只有宽度上限，没有"统一画布"；
#   2. 备份/还原/改名/重排/删除/替换六条路径都接上了初始文件；
#   3. 界面入口（查看器那行 + ⚙ 里那一段）都在；
#   4. 规整之前必须备份，失败不能动原图。

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Add-Issue([string]$message) {
    $issues.Add($message)
}

function Read-Source([string]$relativePath) {
    $path = Join-Path $root $relativePath
    if (-not (Test-Path -LiteralPath $path)) {
        Add-Issue "Missing file: $relativePath"
        return ''
    }

    return Get-Content -Raw -Encoding UTF8 -LiteralPath $path
}

$service = Read-Source 'Services\AssetImageNormalizationService.cs'
$window = Read-Source 'MainWindow.AssetLibrary.ImageNormalize.cs'
$xaml = Read-Source 'MainWindow.xaml'
$editing = Read-Source 'MainWindow.AssetLibrary.Editing.cs'
$dragDrop = Read-Source 'MainWindow.AssetLibrary.DragDrop.cs'
$browser = Read-Source 'MainWindow.AssetLibrary.Browser.cs'
$viewers = Read-Source 'MainWindow.AssetLibrary.Viewers.cs'
$normalize = Read-Source 'MainWindow.AssetLibrary.Normalize.cs'
$portrait = Read-Source 'MainWindow.AssetLibrary.Portrait.cs'
$variants = Read-Source 'MainWindow.AssetLibrary.Variants.cs'

# 1) 判据：只有宽度上限；不裁切、不补边、不强制 16:9。
if ($service -notmatch 'public const int MaxWidth = 1920;') {
    Add-Issue 'AssetImageSpec.MaxWidth must stay 1920 (1080p width).'
}
if ($service -notmatch 'public static bool NeedsDownscale\(int width\) => width > AssetImageSpec\.MaxWidth;') {
    Add-Issue 'NeedsDownscale must be a pure width comparison — 比上限窄的图不放大。'
}
if ($service -match 'BitmapBounds|\.Bounds\s*=|PortraitCanvasSpec') {
    Add-Issue 'This normalization is a width cap, not a canvas fit: do not crop/pad to 16:9.'
}
if ($service -notmatch 'ScaledWidth = \(uint\)targetWidth' -or
    $service -notmatch 'ScaledHeight = \(uint\)targetHeight') {
    Add-Issue 'The encoder must receive the explicitly computed target size (aspect preserved by GetTargetHeight).'
}

# 2) 备份根：跟音频/视频/立绘同一套「规整前原件」。
if ($window -notmatch 'GetProjectSourceArchiveCategoryFolderPath') {
    Add-Issue 'Image originals must live under 源文件/规整前原件/<分类> like audio/video/portrait originals.'
}
if ($window -notmatch 'private bool BackupImageAssetOriginal') {
    Add-Issue 'BackupImageAssetOriginal is missing.'
}
if ($window -notmatch 'BackupImageAssetOriginal[\s\S]{0,400}?File\.Copy\(imagePath, originalPath, overwrite: false\)') {
    Add-Issue 'The original must be written once and never overwritten (overwrite: false).'
}
if ($window -notmatch 'TryRestoreImageAssetFromOriginal[\s\S]{0,600}?DeleteImageAssetOriginal') {
    Add-Issue 'Restoring must consume the original afterwards (same rule as BGM restore).'
}

# 3) 六条路径都要接上初始文件。
if ($editing -notmatch 'BackupImageAssetOriginal\(imagePath\)[\s\S]{0,900}?ImportBackgroundImageAsPngAsync') {
    Add-Issue 'ReplaceBackgroundImageAsync must back up the original before overwriting.'
}
if ($editing -notmatch 'RenameImageSetAssetAsync[\s\S]{0,3000}?RenameImageAssetOriginal\(imagePath, updatedPath\)') {
    Add-Issue 'Renaming an image must migrate its original (otherwise restore loses the backup).'
}
if ($editing -notmatch 'DeleteImageAssetOriginal\(imagePath\)[\s\S]{0,300}?MigrateImageAssetOriginalsByPosition\(remainingPaths, finalOrderedPaths\)') {
    Add-Issue 'Deleting an image must delete its original and shift the rest by position.'
}
if ($dragDrop -notmatch 'MigrateImageAssetOriginalsByPosition\(beforeOrderedPaths, finalOrderedPaths\)') {
    Add-Issue 'Reordering backgrounds must migrate originals by position.'
}
if ($browser -notmatch 'MigrateImageAssetOriginalsByPosition\(beforeOrderedPaths, finalOrderedPaths\)') {
    Add-Issue 'Reordering prop images must migrate originals by position.'
}

# 4) 界面入口。
if ($xaml -notmatch 'x:Name="ImageSetNormalizeSettingsSection"') {
    Add-Issue 'The ⚙ flyout needs an ImageSetNormalizeSettingsSection (batch normalize/restore).'
}
if ($xaml -notmatch 'x:Name="NormalizeAllImageAssetsButton"' -or
    $xaml -notmatch 'x:Name="RestoreAllImageAssetsButton"') {
    Add-Issue 'The ⚙ flyout needs both batch buttons (规整全部 / 还原全部初始文件).'
}
if ($xaml -notmatch 'x:Name="BackgroundImageViewerNormalizeButton"') {
    Add-Issue 'The viewer must keep the 规整图片 row for single-image normalize.'
}
if ($normalize -notmatch 'BackgroundImageViewerNormalizeButton_Click[\s\S]*?ShowPortraitNormalizePageAsync[\s\S]*?NormalizeViewedImageAssetAsync') {
    Add-Issue 'The 规整图片 row must still route portrait layers to the normalize page and image assets to the width-cap flow.'
}
if ($normalize -notmatch 'GetImageAssetCategoryName\(imagePath\)[\s\S]{0,400}?BackgroundImageViewerEditCard\.Visibility') {
    Add-Issue 'The 编辑 card must open for background/prop images too (otherwise the row is never visible).'
}
# 2026-12-18：「用画世界 / PS / SAI 打开」三行对图集也开放，打开的文件取当前查看的图。
if ($normalize -notmatch 'var openWithVisibility = hasEditEntry \? Visibility\.Visible : Visibility\.Collapsed;') {
    Add-Issue 'The open-with rows must show for image assets too (same hasEditEntry as 规整图片).'
}
if ($normalize -notmatch '_viewingCharacterLayer\?\.Path \?\? _viewingBackgroundImagePath') {
    Add-Issue 'Open-with must resolve the file from the viewed image as well as the character layer.'
}
if ($viewers -notmatch 'UpdateImageViewerRestoreButton\(\)') {
    Add-Issue 'Opening the viewer must refresh the restore row for image assets.'
}
if ($portrait -notmatch 'RestoreViewedImageAssetAsync\(imagePath\)') {
    Add-Issue 'The restore row must dispatch to RestoreViewedImageAssetAsync for image assets.'
}
if ($variants -notmatch 'UpdateImageSetNormalizeSettingsSection\(hasAssetContext\)') {
    Add-Issue 'The ⚙ sections must show/hide the image normalize section by location.'
}

# 5) 事务顺序：先备份，再编码到临时文件，最后原子替换。
if ($window -notmatch 'if \(!BackupImageAssetOriginal\(imagePath\)\)[\s\S]{0,500}?return false;') {
    Add-Issue 'Normalize must abort before touching the file when the backup fails.'
}
if ($window -notmatch 'WriteDownscaledPngAsync\([\s\S]{0,300}?File\.Move\(tempPath, imagePath, overwrite: true\)') {
    Add-Issue 'Normalize must encode to a temp file and then atomically replace the original.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Image normalize checks passed.'
