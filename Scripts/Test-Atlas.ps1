param()

# 图集功能的静态检查：把「-stranded 的关键约定」钉成断言，防止以后改回去。
# 只读源码，不起进程、不碰素材库。

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
Set-Location $repoRoot

$issues = [System.Collections.Generic.List[string]]::new()

function Read-Source([string]$relativePath) {
    $full = Join-Path $repoRoot $relativePath
    if (-not (Test-Path -LiteralPath $full)) {
        $issues.Add("missing source: $relativePath")
        return ""
    }

    return [System.IO.File]::ReadAllText($full, [System.Text.Encoding]::UTF8)
}

$models = Read-Source "Models/AtlasModels.cs"
$toolModels = Read-Source "Models/AtlasToolModels.cs"
$jsonContext = Read-Source "Services/Atlas/AtlasJsonContext.cs"
$locator = Read-Source "Services/Atlas/AtlasPythonLocator.cs"
$packService = Read-Source "Services/Atlas/AtlasPackService.cs"
$folderPack = Read-Source "Services/Atlas/AtlasFolderPackService.cs"
$extract = Read-Source "Services/Atlas/AtlasExtractService.cs"
$sequenceReader = Read-Source "Services/Atlas/AtlasSequenceManifestReader.cs"
$layerAtlas = Read-Source "Services/Atlas/CharacterLayerAtlasService.cs"
$page = Read-Source "MainWindow.AssetLibrary.Atlas.cs"
$pathBarXaml = Read-Source "Controls/PathBar.xaml"
$pathBarCs = Read-Source "Controls/PathBar.xaml.cs"
$browser = Read-Source "MainWindow.AssetLibrary.Browser.cs"
$script = Read-Source "Tools/Atlas/ue_atlas.py"

# 打包器本体必须在：它才是真正干活的东西，找不到就是安装不完整。
if ($script -notmatch "def run_atlas") {
    $issues.Add("Tools/Atlas/ue_atlas.py is missing or truncated (run_atlas not found).")
}

# report 判定口径：新鲜度 + ok，缺一不可。
if ($packService -notmatch "IsFreshOutput" -or
    $packService -notmatch "report\.Ok" -or
    $packService -notmatch "SuggestLargerMaxSize" -or
    $packService -notmatch "MaximumMaxSize") {
    $issues.Add("AtlasPackService must judge success by fresh report + ok, and auto-grow max size.")
}

# 清单必须走 camelCase 上下文，否则 Python 侧读不到字段（静默丢弃）。
if ($jsonContext -notmatch "JsonKnownNamingPolicy\.CamelCase" -or
    $jsonContext -notmatch "AtlasReport" -or
    $jsonContext -notmatch "AtlasSequenceManifest") {
    $issues.Add("AtlasJsonContext must be camelCase and cover report + sequence types.")
}

# 内置 Python 必须先探 import PIL，不能只看文件在不在。
if ($locator -notmatch "import PIL" -or
    $locator -notmatch "Tools\\\\?Atlas\\\\?python\\\\?python\.exe" -or
    $locator -notmatch "UnrealSyncProcessRunner") {
    $issues.Add("AtlasPythonLocator must probe 'import PIL' and reuse UnrealSyncProcessRunner.")
}

# 进程编排不许在服务层重写（和仓库既有守卫同一条纪律）。
if ($folderPack -notmatch "UnrealSyncProcessRunner\.RunAsync") {
    $issues.Add("AtlasFolderPackService must reuse UnrealSyncProcessRunner instead of its own process loop.")
}

if ($folderPack -notmatch "PYTHONUTF8" -or $folderPack -notmatch "PYTHONPATH") {
    $issues.Add("AtlasFolderPackService must pin UTF-8 and clear PYTHONPATH.")
}

# 一页装不下要自动调大重打，且最多 3 趟。
if ($folderPack -notmatch "MaximumPackAttempts" -or
    $folderPack -notmatch "SuggestLargerMaxSize") {
    $issues.Add("AtlasFolderPackService must retry with a larger max size.")
}

# 拆图集不许引 System.Drawing（本项目没有那个引用）。只看 using / 类型用法，
# 注释里提到它不算 —— 那段注释正是在解释"为什么不用它"。
if ($extract -match "using System\.Drawing" -or
    $extract -match "new Bitmap\(" -or
    $extract -match "Graphics\.FromImage") {
    $issues.Add("AtlasExtractService must not use System.Drawing; use Windows.Graphics.Imaging.")
}

if ($extract -notmatch "BitmapDecoder" -or $extract -notmatch "BitmapEncoder") {
    $issues.Add("AtlasExtractService should read/write PNG via Windows.Graphics.Imaging.")
}

# 帧表必须只认本轮写的，否则会拿旧矩形切新图。
if ($sequenceReader -notmatch "IsFreshOutput") {
    $issues.Add("AtlasSequenceManifestReader must reject stale sequence manifests.")
}

# 合集图集：只认 IsVariantGroup（单张不打包）；缓存每轮先清；
# 精灵名带**全局图层下标**，同步时才能放回数组对应位置。
if ($layerAtlas -notmatch "!group.IsVariantGroup" -or
    $layerAtlas -notmatch "packable.Count < 2" -or
    $layerAtlas -notmatch "ClearCache" -or
    $layerAtlas -notmatch "AtlasCache" -or
    $layerAtlas -notmatch "BuildSpriteNames" -or
    $layerAtlas -notmatch "LayerIndices") {
    $issues.Add("CharacterLayerAtlasService must pack only variant groups, clear cache per run, and keep global layer indices.")
}

# UI：图集按钮在服装 / 表情 / 装饰三类图层浏览层出现。
if ($pathBarXaml -notmatch 'x:Name="AtlasButton"' -or
    $pathBarCs -notmatch "SetAtlasVisible" -or
    $pathBarCs -notmatch "AtlasRequested") {
    $issues.Add("PathBar must expose the atlas button and its event.")
}

if ($browser -notmatch "SetAtlasVisible" -or
    $browser -notmatch "CharacterLayerKind\.Cloth" -or
    $browser -notmatch "CharacterLayerKind\.Face" -or
    $browser -notmatch "CharacterLayerKind\.Adorn" -or
    $browser -notmatch "PackCurrentLayerCollectionsAtlasAsync") {
    $issues.Add("Atlas button must show on cloth / face / adorn layer browse and pack collections.")
}

if ($page -notmatch "PackCurrentLayerCollectionsAtlasAsync" -or
    $page -notmatch "ShowGlobalProgress" -or
    $page -notmatch "CharacterLayerAtlasService") {
    $issues.Add("Collection atlas packing must run with the global progress bar.")
}

# 模型和工具请求要有必需字段。
if ($models -notmatch "AtlasReport" -or
    $models -notmatch "AtlasReportPage" -or
    $models -notmatch "AtlasSequenceFrame" -or
    $toolModels -notmatch "AtlasCreateRequest" -or
    $toolModels -notmatch "AtlasExtractRequest") {
    $issues.Add("Atlas models must keep report/page/sequence/create/extract contracts.")
}

if ($issues.Count -gt 0) {
    foreach ($issue in $issues) {
        Write-Host "  - $issue"
    }

    Write-Error "$($issues.Count) atlas checks failed."
}

Write-Host "Atlas checks passed."
