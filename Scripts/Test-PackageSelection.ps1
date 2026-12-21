$ErrorActionPreference = 'Stop'

# 打包勾选树（2026-12-08 整页版）
#
# 钉住的几件事：
#   · 树的结构：项目数据 / 素材十分类 / 语音 / 源文件（含规整前原件）/ 派生（按磁盘展开）
#   · 三态语义：全选 = 自己 + 子项；半选 = 只要勾中的子项（不含父项直属文件）；未选 = 空
#   · 展开只有一份实现，导出打包和导入删除范围共用它
#   · 「素材」不许把源文件顺带带走；「规整前原件」默认不勾
#   · 本机工件不进包；备份目录不许套娃；打包要原子、要回读校验
#   · 导入按包建树、剥掉多出来的一层根目录、删除范围只来自勾选展开
#   · 导出是整页（不是弹窗），旧弹窗文件必须已删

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

$treeModels = Read-Source 'Models\PackageSelectionModels.cs'
$treeBuilder = Read-Source 'Services\PackageTreeBuilder.cs'
$service = Read-Source 'Services\PackageSelectionService.cs'
$importService = Read-Source 'Services\ProjectPackageImportService.cs'
$archiveLayout = Read-Source 'Services\PackageArchiveLayout.cs'
$backup = Read-Source 'Services\FolderBackupService.cs'
$ignore = Read-Source 'Services\ExportIgnoreRules.cs'
$paths = Read-Source 'Services\WorkspacePathUtility.cs'
$page = Read-Source 'MainWindow.PackageExport.cs'
$pageShell = Read-Source 'MainWindow.PageShell.cs'
$workbench = Read-Source 'MainWindow.Workbench.cs'
$xaml = Read-Source 'MainWindow.xaml'
$rowFactory = Read-Source 'Views\PackageTreeRowFactory.cs'

# ───────────────────────── 1. 树的形状 ─────────────────────────
foreach ($key in @('RootKey', 'ProjectKey', 'AssetsKey', 'VoiceKey', 'SourceFilesKey', 'DerivedKey')) {
    if ($treeBuilder -notmatch $key) {
        Add-Issue "Package tree builder is missing $key."
    }
}

if ($treeBuilder -notmatch 'AssetLibraryCategoryFolderNames') {
    Add-Issue 'Asset categories must come from the unique folder-name list.'
}

# 素材必须是纯分组：它自己不许拥有 Assets（否则源文件会被顺带带走）。
$assetsIndex = $treeBuilder.IndexOf('Key = AssetsKey')
if ($assetsIndex -lt 0) {
    Add-Issue 'The 素材 node (AssetsKey) is missing.'
}
else {
    $assetsWindow = $treeBuilder.Substring($assetsIndex, [Math]::Min(1200, $treeBuilder.Length - $assetsIndex))
    $loopIndex = $assetsWindow.IndexOf('foreach')
    $assetsNode = if ($loopIndex -ge 0) { $assetsWindow.Substring(0, $loopIndex) } else { $assetsWindow }
    if ($assetsNode -match 'OwnPaths') {
        Add-Issue 'The 素材 node must be a pure group (its children carry the category paths).'
    }
}

if ($treeBuilder -notmatch 'SourceArchiveKey') {
    Add-Issue '规整前原件 must be its own key under 源文件.'
}
if ($treeBuilder -notmatch 'SourceArchiveKey[\s\S]{0,500}?DefaultChecked = false') {
    Add-Issue '规整前原件 must default to unchecked.'
}
if ($treeBuilder -notmatch 'LegacySourceArchiveFolderName') {
    Add-Issue 'The tree must still pick up the legacy 自动归档 folder until the rename has run.'
}
if ($treeBuilder -notmatch 'EnumerateChildFolderNames') {
    Add-Issue '源文件 / 派生 must expand their on-disk subfolders.'
}

# 导入树：未知目录单列、不并进「素材」整体（否则替换模式会删掉整片 Assets）。
if ($treeBuilder -notmatch 'BuildImportTree') {
    Add-Issue 'Import must build its own tree from the package entries.'
}
if ($treeBuilder -notmatch 'other\.') {
    Add-Issue 'Unknown top-level folders must become their own "other" node.'
}
if ($archiveLayout -notmatch 'DetectRootPrefix' -or $archiveLayout -notmatch 'StripPrefix') {
    Add-Issue 'Import must detect and strip a single extra root folder in the package.'
}

# ───────────────────────── 2. 三态与展开 ─────────────────────────
if ($treeModels -notmatch 'PackageNodeState' -or $treeModels -notmatch 'ExpandPaths') {
    Add-Issue 'Selection state must support tri-state nodes and path expansion.'
}
if ($treeModels -notmatch 'CheckedKeys') {
    Add-Issue 'Selection state must normalize the checked keys before persisting.'
}

$expandIndex = $treeModels.IndexOf('private void Expand(PackageNode node')
if ($expandIndex -lt 0) {
    Add-Issue 'PackageSelectionState.Expand is missing.'
}
else {
    $expandWindow = $treeModels.Substring($expandIndex, [Math]::Min(1600, $treeModels.Length - $expandIndex))
    # 只截到 Expand 本体：后面紧跟的 ExpandScopes / AddSubtreePaths 都会出现 OwnPaths。
    $cut = $expandWindow.IndexOf('private void ExpandScopes')
    if ($cut -lt 0) {
        $cut = $expandWindow.IndexOf('private static void AddSubtreePaths')
    }
    if ($cut -lt 0) {
        $cut = [Math]::Min(1200, $expandWindow.Length)
    }

    $expandBody = $expandWindow.Substring(0, $cut)
    if ($expandBody -match 'OwnPaths') {
        Add-Issue 'Half-checked parents must not contribute their own paths (the import delete scope reads this).'
    }
    if ($expandBody -notmatch 'AddSubtreePaths') {
        Add-Issue 'Fully checked nodes must collect the whole subtree.'
    }
}

# ───────────────────────── 3. 导出服务 ─────────────────────────
if ($service -notmatch 'ShouldSkipInPackage') {
    Add-Issue 'PackageSelectionService must skip backup folders.'
}
if ($service -notmatch '"Backups"') {
    Add-Issue 'PackageSelectionService must recognize the "Backups" folder name.'
}
if ($service -notmatch 'EndsWith\("Backups"') {
    Add-Issue 'PackageSelectionService must also skip *_Backups folders.'
}
if ($service -notmatch 'ExportIgnoreRules\.ShouldSkipLocalArtifact') {
    Add-Issue 'PackageSelectionService must reuse ExportIgnoreRules instead of keeping its own artifact list.'
}
if ($service -match 'Microsoft\.UI\.Xaml') {
    Add-Issue 'PackageSelectionService must stay UI-free (it is a Service, not a View).'
}
if ($service -notmatch 'tempFullPath') {
    Add-Issue 'Export must build into a temp file and atomically replace the target.'
}
if ($service -notmatch 'ZipFile\.OpenRead\(tempFullPath\)') {
    Add-Issue 'Export must re-open the produced zip and verify its entry count before replacing the target.'
}
if ($service -notmatch 'info\.Exists\s*&&|!info\.Exists') {
    Add-Issue 'Package build must verify the produced file exists.'
}
if ($service -notmatch 'shouldEncrypt' -or $service -notmatch 'TryDeleteTempFile\(tempFullPath\)') {
    Add-Issue 'Encryption must stay optional and the plaintext temp zip must be deleted after encrypting.'
}
if ($paths -notmatch 'GetProjectPackageSelectionPath') {
    Add-Issue 'Package selection state must have a per-project path.'
}

# 本机工件：判据只有一份。
foreach ($artifact in @('UnrealSync', 'AIStoryFillBackups', '.story-csv-export-transaction', 'unreal-sync-state.json', 'ai-story-import-state.json', 'story.voice-map.')) {
    if ($ignore -notmatch [regex]::Escape($artifact)) {
        Add-Issue "Export ignore rules must list '$artifact' (machine-local artifacts must not travel)."
    }
}
if ($backup -notmatch 'string\.Equals\(segment,\s*"Backups"') {
    Add-Issue 'FolderBackupService must skip the unified "Backups" folder (otherwise backups nest).'
}
if ($backup -match 'ExportToZip') {
    Add-Issue 'The old whole-folder export (ExportToZip) must stay retired.'
}

# ───────────────────────── 4. 导入服务 ─────────────────────────
if ($importService -notmatch 'ProjectPackageInspection Inspect') {
    Add-Issue 'Import must inspect the package first.'
}
if ($importService -notmatch 'ReplaceMode|replaceMode') {
    Add-Issue 'Import must support the replace/merge switch.'
}
if ($importService -notmatch 'IsEncryptedPackage') {
    Add-Issue 'Import must detect the encrypted container before trying to open it as a zip.'
}
if ($importService -notmatch 'IsUnderAnyScope') {
    Add-Issue 'Import must restrict the written entries to the checked scope.'
}
if ($importService -notmatch 'HashesEqual') {
    Add-Issue 'Import verification must compare SHA-256, not just file size.'
}
if ($importService -notmatch 'TryResolveInside') {
    Add-Issue 'Import must guard against zip-slip.'
}
if ($importService -notmatch 'selection\.ExpandPaths\(\)') {
    Add-Issue 'Import write selection and delete scope must come from ExpandPaths.'
}
$writeIdx = $importService.IndexOf('transaction.WriteFile(file, targetFile')
$deleteIdx = $importService.IndexOf('DeleteFilesOutsidePackage(projectPath')
if ($writeIdx -lt 0 -or $deleteIdx -lt 0) {
    Add-Issue 'Import needs both transactional writing and the final delete step.'
}
elseif ($writeIdx -gt $deleteIdx) {
    Add-Issue 'Import must write everything before deleting anything (先写后删).'
}
if ($importService -notmatch 'transaction\.Commit\(\)') {
    Add-Issue 'Import must commit the file transaction only after writes/verification/deletion succeed.'
}
if ($importService -notmatch 'transaction\.Rollback\(\)') {
    Add-Issue 'Import must roll back the file transaction when any step fails.'
}
$transactionService = Read-Source 'Services/ImportFileTransaction.cs'
foreach ($token in @('class ImportFileTransaction', 'Rollback()', 'Commit()', 'RecycleBinUtility.DeleteFile')) {
    if ($transactionService -notmatch [regex]::Escape($token)) {
        Add-Issue "ImportFileTransaction is missing $token."
    }
}

# ───────────────────────── 5. 整页 ─────────────────────────
if ($xaml -notmatch 'x:Name="ProjectPackagePage"') {
    Add-Issue 'ProjectPackagePage host is missing from MainWindow.xaml.'
}
if ($pageShell -notmatch 'ProjectPackagePage') {
    Add-Issue 'ProjectPackagePage must be registered in GetShellPages (visibility lives in one list).'
}
if ($page -notmatch 'ShowProjectPackagePage' -or $page -notmatch 'PackageTreeRowFactory\.BuildRow') {
    Add-Issue 'The export page must show the tree rows.'
}
if ($page -notmatch 'PackageTreeRowFactory\.BuildDetail') {
    Add-Issue 'The export page must show the per-node detail panel.'
}
if ($page -notmatch '搜索节点' -or $page -notmatch '只看已勾' -or $page -notmatch '展开全部') {
    Add-Issue 'The export page must offer search / only-checked / expand-all in the tree toolbar.'
}
if ($page -match 'ToolboxDialog') {
    Add-Issue 'Export must not open a dialog any more.'
}
if (Test-Path -LiteralPath (Join-Path $root 'Views\PackageSelectionView.cs')) {
    Add-Issue 'The old export dialog (Views/PackageSelectionView.cs) must be deleted.'
}
if ($workbench -notmatch 'ExportProjectWithSelectionAsync[\s\S]{0,400}?ShowProjectPackagePage') {
    Add-Issue 'The detail page export row must lead to the new page.'
}
if ($rowFactory -notmatch 'IsThreeState' -or $rowFactory -notmatch 'ToggleChecked') {
    Add-Issue 'Tree rows must expose a tri-state checkbox and a checked callback.'
}

# ───────────────────────── 6. 缓存 / 孤儿数据分离（2026-12-09） ─────────────────────────
$extraData = Read-Source 'Services\AssetExtraDataService.cs'

if ($treeBuilder -notmatch 'CacheKey' -or $treeBuilder -notmatch 'OrphanKey') {
    Add-Issue '缓存数据与孤儿数据必须是导出树里单独的两项。'
}
if ($treeBuilder -notmatch 'ExcludedPaths') {
    Add-Issue '素材分类要把缓存/孤儿从自己的范围里刨出去（否则勾素材还是会把它们带走）。'
}
if ($extraData -notmatch 'AtlasCache' -and $extraData -notmatch 'tool') {
    Add-Issue 'AssetExtraDataService must locate the atlas cache folders.'
}
if ($extraData -notmatch '\.bak' -and $extraData -notmatch 'IsRecognizedAsset') {
    Add-Issue '孤儿数据要按"这个分类认不认这个扩展名"判，.bak / 压缩包才算孤儿。'
}
if ($service -notmatch 'PackagePathScope' -or $service -notmatch 'IsPathExcluded') {
    Add-Issue '打包与统计必须按"范围 + 排除"处理，缓存不该因为勾了素材而被打进去。'
}

# 整行可点：Grid 背景必须给透明画刷，否则点空白处不会命中。
if ($rowFactory -notmatch 'Colors\.Transparent') {
    Add-Issue '树行要给透明背景，整行（含空白处）才点得中。'
}
if ($rowFactory -notmatch '打开到位置') {
    Add-Issue '详情面板要提供「打开到位置」。'
}
if ($rowFactory -notmatch 'BuildLocationPaths' -or $rowFactory -notmatch 'GetCommonDirectory') {
    Add-Issue '「打开到位置」每一行都要有：分组行没有直属路径时用子项的共同上级目录。'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Package selection checks passed.'
