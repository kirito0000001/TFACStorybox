$ErrorActionPreference = 'Stop'

# 打包勾选树（项目自包含改造 · 第 7 步）
#
# 只做静态断言，不构建、不跑程序：
#   · 默认勾选口径必须写死在那份唯一清单里（项目数据/素材/语音 勾，源文件/派生 不勾）
#   · 包装配置不能把「备份」和「派生数据」漏进来（备份会套娃、派生会让包虚胖）
#   · 清单只有一处，不许别处再抄一份分类名
#
# 起因：设计 §8.2 / §8.3。备份套娃在合并素材之后会放大成几百 M 的套娃包。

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

$catalog = Read-Source 'Models\PackageSelectionModels.cs'
$treeModels = $catalog
$service = Read-Source 'Services\PackageSelectionService.cs'
$backup = Read-Source 'Services\FolderBackupService.cs'
$ignore = Read-Source 'Services\ExportIgnoreRules.cs'
$workbench = Read-Source 'MainWindow.Workbench.cs'

# 1) 五项顶层分类必须齐，key 也要对得上。
foreach ($key in @('project', 'assets', 'voice', 'sources', 'derived')) {
    if ($catalog -notmatch "`"$key`"") {
        Add-Issue "Package selection catalog is missing the '$key' entry."
    }
}

# 2) 默认勾选口径：源文件与派生数据默认不勾。
if ($catalog -notmatch 'SourceFilesKey,\s*\r?\n\s*"源文件",\s*\r?\n\s*\["Assets/源文件"\],\s*\r?\n\s*DefaultChecked:\s*false') {
    Add-Issue 'Source files must default to unchecked (they can be huge and are an archive, not a deliverable).'
}

if ($catalog -notmatch 'DerivedKey,\s*\r?\n\s*"派生数据",\s*\r?\n\s*\["Derived"\],\s*\r?\n\s*DefaultChecked:\s*false') {
    Add-Issue 'Derived data must default to unchecked (it is regenerable and can be very large).'
}

# 项目数据 / 素材 / 语音 默认勾上。
foreach ($key in @('ProjectDataKey', 'AssetsKey', 'VoiceKey')) {
    $pattern = "$key,\s*\r?\n[^;]*?DefaultChecked:\s*true"
    if ($catalog -notmatch $pattern) {
        Add-Issue "$key must default to checked."
    }
}

# 3) 备份默认全勾：AllKeys 必须从 Entries 投影出来，不许手写第二份清单。
if ($catalog -notmatch 'AllKeys\s*\{[^}]*\}\s*=\s*Entries\.Select') {
    Add-Issue 'AllKeys must be projected from Entries, not written by hand.'
}

# 4) 打包服务必须跳过备份目录（否则备份套娃）。
if ($service -notmatch 'ShouldSkipInPackage') {
    Add-Issue 'PackageSelectionService must skip backup folders.'
}
if ($service -notmatch '"Backups"') {
    Add-Issue 'PackageSelectionService must recognize the "Backups" folder name.'
}
if ($service -notmatch 'EndsWith\("Backups"') {
    Add-Issue 'PackageSelectionService must also skip *_Backups folders.'
}

# 5) 成败判据看产物，不看异常之外的返回值。
if ($service -notmatch 'info\.Exists\s*&&|!info\.Exists') {
    Add-Issue 'Package build must verify the produced file exists (do not trust the write call alone).'
}

# 6) 备份服务也要跳 Derived 与 Backups。
if ($backup -notmatch 'string\.Equals\(segment,\s*"Backups"') {
    Add-Issue 'FolderBackupService must skip the unified "Backups" folder (otherwise backups nest).'
}

# 7) 勾选状态要按项目记住。
$paths = Read-Source 'Services\WorkspacePathUtility.cs'
if ($paths -notmatch 'GetProjectPackageSelectionPath') {
    Add-Issue 'Package selection state must have a per-project path.'
}

# 8) 服务不许在视图层直接造（ViewModel/MainWindow 应当通过依赖注入拿）。
if ($service -match 'Microsoft\.UI\.Xaml') {
    Add-Issue 'PackageSelectionService must stay UI-free (it is a Service, not a View).'
}

# 9) 分类 key 只能拼一次前缀。
#
# 【这条是模拟跑出来的真 bug】AssetSubCategories 的投影已经带了 "assets."，
# BuildEntries 里又拼了一次 → "assets.assets.背景图"，
# 结果勾了分类却打不进包（导出的 zip 里一个素材文件都没有）。
if ($catalog -match '\$"assets\.\{key\}"') {
    Add-Issue 'Sub-category key must not be prefixed twice (it already comes from AssetSubCategories as "assets.{folder}").'
}

# 10) 导出/导入的完整性判定必须是哈希，不能只看大小。
#
# 【这条是 2026-11-30 模拟出来的】同大小不同内容是真实存在的
# （改几个字节的文本/图片），只比大小会漏检。
$importSource = Join-Path $root 'Services\ProjectPackageImportService.cs'
if (Test-Path -LiteralPath $importSource) {
    $importText = Get-Content -Raw -Encoding UTF8 -LiteralPath $importSource
    if ($importText -notmatch 'HashesEqual') {
        Add-Issue 'Import verification must compare SHA-256, not just file size.'
    }
    if ($importText -notmatch 'TryResolveInside') {
        Add-Issue 'Import must guard against zip-slip (entries with ".." must not escape the project directory).'
    }
}
if ($service -notmatch 'tempFullPath') {
    Add-Issue 'Export must build into a temp file and atomically replace the target (a failed export must not destroy the previous package).'
}
if ($service -notmatch 'ZipFile\.OpenRead\(tempFullPath\)') {
    Add-Issue 'Export must re-open the produced zip and verify its entry count before replacing the target.'
}

# 11) 「素材」不许顺手带走源文件（2026-12-08 实测：Assets 21 G，源文件 19 G）。
#
# 起因：AssetsKey 原来写成 ["Assets"]，而 Assets/源文件 是同一个父目录下的另一个勾选项。
# 勾「素材」就把源文件一起打了 —— 设计 §8.3 明确源文件默认不勾、发给协作者不该带 PSD。
# 删除范围读的是同一份路径（导入的替换模式），所以这里也必须是"逐个分类目录"。
if ($catalog -notmatch 'BuildAssetCategoryRelativePaths') {
    Add-Issue 'The "assets" entry must be projected into category paths instead of the whole Assets folder.'
}
if ($catalog -match 'AssetsKey,\s*\r?\n\s*"素材",\s*\r?\n\s*\["Assets"\]') {
    Add-Issue 'The "assets" entry must not cover all of Assets: source files would ride along by default.'
}
if ($catalog -notmatch '\$"Assets/\{category\.FolderName\}"') {
    Add-Issue 'Asset category paths must come from the unique category list (Assets/{category}), not hand-written names.'
}

# 12) 本机工件（同步状态 / 中间产物 / AI 备份 / 语音映射迁移备份）不许进包。
#
# 判据只有一份：Services\ExportIgnoreRules.cs。两处各写一份就会漂成
# 「导出」和「备份」对同一个目录给出不同结果。
foreach ($artifact in @(
        'UnrealSync',
        'AIStoryFillBackups',
        '.story-csv-export-transaction',
        'unreal-sync-state.json',
        'ai-story-import-state.json',
        'story.voice-map.')) {
    if ($ignore -notmatch [regex]::Escape($artifact)) {
        Add-Issue "Export ignore rules must list '$artifact' (machine-local artifacts must not travel)."
    }
}
if ($service -notmatch 'ExportIgnoreRules\.ShouldSkipLocalArtifact') {
    Add-Issue 'PackageSelectionService must reuse ExportIgnoreRules instead of keeping its own artifact list.'
}

# 13) 本机工件的判据按"相对路径段"算，不许从盘符算（上层目录同名会整份跳空）。
if ($ignore -notmatch 'Split\(' -or $ignore -notmatch 'segments\[\^1\]') {
    Add-Issue 'Export ignore rules must decide by relative path segments, not by absolute drive paths.'
}

# 14) 层级勾选 + 整页（2026-12-08 用户：「不做弹窗，详情页一整个页面，勾选做详细一些」）。
$treeBuilder = Read-Source 'Services\PackageTreeBuilder.cs'
$page = Read-Source 'MainWindow.PackageExport.cs'
$pageShell = Read-Source 'MainWindow.PageShell.cs'
$xamlText = Read-Source 'MainWindow.xaml'

foreach ($key in @('package', 'project', 'assets', 'voice', 'sources', 'derived')) {
    if ($treeBuilder -notmatch "`"$key`"") {
        Add-Issue "Package tree is missing the '$key' node key."
    }
}
if ($treeBuilder -notmatch 'AssetLibraryCategoryFolderNames') {
    Add-Issue 'The asset categories must come from the unique folder-name list.'
}

# 素材必须是纯分组：它自己的 OwnPaths 为空，路径全挂在十个分类子项上。
# 一旦它自己拥有 Assets，勾「素材」就会把源文件一起带走（2026-12-08 的实测）。
$assetsIndex = $treeBuilder.IndexOf('Key = AssetsKey')
if ($assetsIndex -lt 0) {
    Add-Issue 'The 素材 node key (AssetsKey) is missing from the tree builder.'
}
else {
    $assetsWindow = $treeBuilder.Substring($assetsIndex, [Math]::Min(1200, $treeBuilder.Length - $assetsIndex))
    $loopIndex = $assetsWindow.IndexOf('foreach')
    $assetsNode = if ($loopIndex -ge 0) { $assetsWindow.Substring(0, $loopIndex) } else { $assetsWindow }
    if ($assetsNode -match 'OwnPaths') {
        Add-Issue 'The 素材 node must be a pure group (its children carry the category paths, not the whole Assets folder).'
    }
}
if ($treeBuilder -notmatch 'SourceArchiveKey' -or
    $treeBuilder -notmatch 'SourceArchiveKey[\s\S]{0,400}?DefaultChecked = false') {
    Add-Issue '规整前原件 must be its own node under 源文件 and default to unchecked.'
}
if ($treeBuilder -notmatch 'LegacySourceArchiveFolderName') {
    Add-Issue 'The tree must still pick up the legacy 自动归档 folder until the rename has run.'
}
if ($treeModels -notmatch 'Indeterminate' -or $treeModels -notmatch 'ExpandPaths') {
    Add-Issue 'The selection state must support tri-state nodes and path expansion.'
}

# 半选分支不许碰父项自己的 OwnPaths —— 它同时是导入替换模式的删除范围。
$expandIndex = $treeModels.IndexOf('private void Expand(PackageNode node')
if ($expandIndex -lt 0) {
    Add-Issue 'PackageSelectionState.Expand is missing.'
}
else {
    $expandWindow = $treeModels.Substring($expandIndex, [Math]::Min(1600, $treeModels.Length - $expandIndex))
    $cut = $expandWindow.IndexOf('private static void AddSubtreePaths')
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

# 整页：宿主在 XAML、注册在 PageShell、入口走页面（不再有弹窗）。
if ($xamlText -notmatch 'x:Name="ProjectPackagePage"') {
    Add-Issue 'ProjectPackagePage host is missing from MainWindow.xaml.'
}
if ($pageShell -notmatch 'ProjectPackagePage') {
    Add-Issue 'ProjectPackagePage must be registered in GetShellPages (visibility lives in one list).'
}
if ($page -notmatch 'ShowProjectPackagePage' -or $page -notmatch 'PackageTreeRowFactory\.BuildRow') {
    Add-Issue 'The export page must show the tree rows.'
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

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Package selection checks passed.'
