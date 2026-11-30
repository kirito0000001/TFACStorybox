$ErrorActionPreference = 'Stop'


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

$portrait = Read-Source 'MainWindow.AssetLibrary.Portrait.cs'
$detail = Read-Source 'MainWindow.AssetLibrary.CharacterDetail.cs'
$browser = Read-Source 'MainWindow.AssetLibrary.Browser.cs'
$viewers = Read-Source 'MainWindow.AssetLibrary.Viewers.cs'
$editing = Read-Source 'MainWindow.AssetLibrary.Editing.cs'
$twoPartRemarkDialog = Read-Source 'Views\TwoPartRemarkDialog.cs'
$references = Read-Source 'MainWindow.AssetLibrary.References.cs'
$utilities = Read-Source 'MainWindow.AssetLibrary.Utilities.cs'
$sync = Read-Source 'Services\StoryAssetIndexSyncService.cs'
$editor = Read-Source 'Views\EditorDialogContentFactory.cs'
$settingRow = Read-Source 'Controls\SettingRowButton.cs'
$normalize = Read-Source 'MainWindow.AssetLibrary.Normalize.cs'
$normalizeDialog = Read-Source 'Controls\PortraitNormalizePage.xaml.cs'
$normalizeDialogXaml = Read-Source 'Controls\PortraitNormalizePage.xaml'
$normalizeService = Read-Source 'Services\PortraitCanvasNormalizationService.cs'
$characterService = Read-Source 'Services\CharacterWorkspaceService.cs'
$xaml = Read-Source 'MainWindow.xaml'

if ($portrait -notmatch 'ApplyCharacterLayerOrderAsync' -or
    $portrait -notmatch 'SyncStoryCharacterLayerIndexesWithProgressAsync') {
    Add-Issue 'Reordering portrait layers must sync story layer indexes.'
}
if ($portrait -notmatch 'DeleteCharacterLayerAsync' -or
    $portrait -notmatch 'deletedAssetIndex' -or
    $portrait -notmatch 'RemovePortraitPreview' -or
    $portrait -notmatch 'MigrateCostumeHash') {
    Add-Issue 'Deleting a portrait layer must remove preview metadata and sync story indexes.'
}
if ($portrait -notmatch 'BackupCharacterLayerOriginal' -or
    $portrait -notmatch 'RestoreCharacterLayerAsync' -or
    $sync -notmatch 'CollectCharacterLayerReferences') {
    Add-Issue 'Portrait replacement must keep an original and expose restore/reference support.'
}
if ($detail -notmatch 'CreateAddCharacterCard' -or
    $browser -notmatch 'DeleteCharacterAsync') {
    Add-Issue 'Portrait category must expose create/delete character entry points.'
}
if ($detail -match 'CreateAddCharacterLayerCard') {
    Add-Issue 'Portrait layer browse must not render the add-card placeholder; import stays in the path bar/drag.'
}
if ($detail -notmatch 'ComputeBackgroundCardWidth\(AssetBrowserHost\)' -or
    $detail -notmatch 'cardHeight = Math\.Round\(isFace \? cardWidth : cardWidth \* 2\)' -or
    $detail -notmatch 'DecodePixelWidth = 1080' -or
    $detail -notmatch 'CreateBackgroundCardTitleBand') {
    Add-Issue 'Portrait layer cards must use the 1:2 card at five columns with a 1080px preview.'
}
if ($detail -notmatch 'ImageBrush' -or
    $detail -notmatch 'AlignmentX = AlignmentX\.Center' -or
    $detail -notmatch 'AlignmentY = AlignmentY\.Center') {
    Add-Issue 'Portrait layer card images must center-crop via ImageBrush instead of Image anchor.'
}
if ($detail -notmatch 'ConfigureMoveAsset' -or
    $detail -notmatch '移动素材') {
    Add-Issue 'Layer browse must expose the shared move-asset flow.'
}
if ($browser -notmatch 'GetCurrentCharacterLayerBrowseKind' -or
    $utilities -notmatch 'GetCurrentCharacterLayerBrowseKind' -or
    $references -notmatch 'RefreshCharacterLayerReferencesAsync') {
    Add-Issue 'Layer browse import/reference lookup is not wired.'
}
if ($editor -notmatch 'IsReadOnly\s*=\s*character\s+is\s+not\s+null') {
    Add-Issue 'Character English code must be read-only after creation.'
}
if ($xaml -notmatch 'x:Name="BackgroundImageViewerRestoreButton"' -or
    $xaml -notmatch 'BackgroundImageViewerRestoreButton_Click') {
    Add-Issue 'The restore-original action is missing from the layer viewer operation card.'
}
if ($sync -notmatch 'ResetDeletedStoryLayerReference' -or
    $sync -notmatch 'CollectCharacterReferences') {
    Add-Issue 'Story index service must support character references and deleted-layer reset.'
}
if ($xaml -notmatch 'x:Name="PortraitNormalizePage"' -or
    $xaml -notmatch 'ApplyCurrentRequested="PortraitNormalizePage_ApplyCurrentRequested"' -or
    $xaml -notmatch 'ApplyAllRequested="PortraitNormalizePage_ApplyAllRequested"') {
    Add-Issue 'Portrait normalization must be a full page with separate current/all buttons.'
}
if ($xaml -notmatch 'x:Name="BackgroundImageViewerRenameButton"' -or
    $xaml -notmatch 'x:Name="BackgroundImageViewerPreviewCard"' -or
    $xaml -notmatch 'x:Name="BackgroundImageViewerSetPreviewButton"' -or
    $xaml -notmatch 'x:Name="CharacterPreviewRangeRow"') {
    Add-Issue 'Viewer must provide rename, current-as-preview and character preview range.'
}
if ($detail -notmatch 'isFace' -or
    $detail -notmatch 'ApplyFaceCardCropAsync' -or
    $detail -notmatch 'ReadOpaqueBoundsAsync' -or
    $detail -notmatch 'cardWidth \* 2') {
    Add-Issue 'Face layer cards must be square and crop to their real alpha bounds in card preview only.'
}
if ($editing -notmatch 'RenameCharacterLayerWithDialogAsync' -or
    $editing -notmatch 'TwoPartRemarkDialog\.ShowAsync' -or
    $twoPartRemarkDialog -notmatch 'SplitRemarkParts' -or
    $twoPartRemarkDialog -notmatch 'ComposeRemark' -or
    $twoPartRemarkDialog -notmatch 'chineseBox' -or
    $twoPartRemarkDialog -notmatch 'englishBox' -or
    $twoPartRemarkDialog -notmatch 'ToolboxDialog') {
    Add-Issue 'Audio and portrait rename must share the two-field English/Chinese dialog.'
}
if ($detail -notmatch 'CharacterPreviewRange' -or
    $detail -notmatch 'ApplyCharacterPreviewRange' -or
    ($viewers -notmatch '0\.1, 32')) {
    Add-Issue 'Character preview range and 3200% viewer zoom must be wired.'
}
if ($viewers -notmatch 'SetAssetLibraryPath\(updatedPath\)') {
    Add-Issue 'Viewer renames must refresh the path bar to the renamed file.'
}
if ($settingRow -notmatch 'ValueSwatch' -or
    $detail -notmatch 'CharacterColorButton.ValueSwatch' -or
    $detail -notmatch 'UpdateCharacterLayerButtonValue') {
    Add-Issue 'Character detail must render the color swatch and the current layer values.'
}
if ($detail -match 'CharacterDetailInfoBar' -or
    $xaml -match 'x:Name="CharacterDetailInfoBar"') {
    Add-Issue 'Character detail must use component tips instead of the old status InfoBar.'
}
if ($normalizeService -notmatch '5282' -or
    $normalizeService -notmatch '4500' -or
    $normalizeService -notmatch 'PortraitCanvasGuidePresets' -or
    $normalizeService -notmatch '小学生' -or
    $normalizeService -notmatch 'FootBottom' -or
    $normalizeService -notmatch 'HeadCount' -or
    $normalizeDialogXaml -notmatch 'Slider' -or
    $normalizeDialogXaml -notmatch 'x:Name="PresetRow"' -or
    $normalizeDialogXaml -notmatch 'x:Name="ReferenceRow"' -or
    $normalizeDialogXaml -notmatch 'x:Name="ViewRangeRow"' -or
    $normalizeDialogXaml -notmatch 'x:Name="ReferenceOpacitySlider"' -or
    $normalizeDialogXaml -notmatch 'StepFrequency="0.0005"' -or
    $normalizeDialogXaml -notmatch 'x:Name="SaveCheckpointRow"' -or
    $normalizeDialogXaml -notmatch '应用整个角色' -or
    $normalizeDialog -notmatch 'PointerMoved' -or
    $normalizeDialog -notmatch 'PointerWheelChanged' -or
    $normalizeDialog -notmatch 'ResetView' -or
    $normalizeDialog -notmatch 'ZoomOutButton_Click' -or
    $normalizeDialog -notmatch 'StepZoom\(-0\.0005\)' -or
    $normalizeDialog -notmatch 'NudgeStep' -or
    $normalizeDialog -notmatch 'NudgeAccelerator_Invoked' -or
    $normalizeDialogXaml -notmatch 'NudgeUpButton_Click' -or
    $normalizeDialog -notmatch 'SetReferenceOptions' -or
    $normalizeDialog -notmatch 'ReferenceOpacitySlider_ValueChanged' -or
    $normalizeDialog -notmatch 'UndoAccelerator_Invoked' -or
    $normalizeDialog -notmatch 'SaveAccelerator_Invoked' -or
    $normalizeDialog -notmatch 'SaveCheckpointRequested' -or
    $normalizeDialog -notmatch '头部' -or
    $normalizeDialog -notmatch '脚部（最小/最大）' -or
    $normalize -notmatch 'ShowPortraitNormalizePageAsync' -or
    $normalize -notmatch 'ApplyAllRequested' -or
    $normalize -notmatch 'SavePortraitCanvasProfile' -or
    $normalize -notmatch 'CollectPortraitNormalizeTargets' -or
    $characterService -notmatch 'GetPortraitCanvasProfile' -or
    $characterService -notmatch 'SavePortraitCheckpoint' -or
    $characterService -notmatch 'ClearPortraitCheckpoints' -or
    $xaml -notmatch 'x:Name="BackgroundImageViewerNormalizeButton"') {
    Add-Issue 'Portrait normalization must provide 5282×4500 editor, head-count regions, wheel/reset, stepper, component buttons and profile persistence.'
}
if ($viewers -notmatch 'AssetLibraryLayerKind\.CharacterLayerDetail' -or
    $viewers -notmatch 'closingViewerLayer' -or
    $viewers -notmatch 'GoBackOneAssetLayerAsync' -or
    $viewers -notmatch 'SetAssetLibraryPath\(layerPath\)' -or
    $browser -notmatch '/select') {
    Add-Issue 'Layer viewer must be a return-stack layer, pop on close, and point the path bar at the file.'
}

# 服装的文件名带角色代号前缀（Wei_DN00_校服.png）。
#
# 【这条是补出来的】三合一之后，取目标路径时漏传了 characterCode，
# 算出来的是 DN00_校服.png —— 和 RenameEntries 实际改出来的名字对不上：
# 原始版会被改到错误的名字，选中项也会指向不存在的路径。
if ($editing -notmatch 'layerKind == CharacterLayerKind\.Cloth \? _currentCharacter\.Code : null') {
    Add-Issue 'Cloth rename must pass the character code to GetTargetPath (cloth file names carry the code prefix).'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) portrait asset checks failed."
    exit 1
}

Write-Host 'Portrait asset checks passed.'
