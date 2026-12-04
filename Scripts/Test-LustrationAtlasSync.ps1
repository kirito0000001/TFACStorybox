param()

# 立绘图集同步的静态检查：把「换了就会静默出错」的约定钉成断言。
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

$mode = Read-Source "Models/LustrationSyncMode.cs"
$settings = Read-Source "Models/AppSettingsModels.cs"
$syncModels = Read-Source "Models/UnrealSyncModels.cs"
$sync = Read-Source "Services/UnrealSyncService.cs"
$panelXaml = Read-Source "Controls/UnrealSyncPanel.xaml"
$panelCs = Read-Source "Controls/UnrealSyncPanel.xaml.cs"
$window = Read-Source "MainWindow.UnrealSync.cs"
$runner = Read-Source "MainWindow.UnrealSync.Runner.cs"
$index = Read-Source "Services/Atlas/LustrationAtlasIndex.cs"
$packer = Read-Source "Services/Atlas/LustrationAtlasPacker.cs"
$layerAtlas = Read-Source "Services/Atlas/CharacterLayerAtlasService.cs"
$folderPack = Read-Source "Services/Atlas/AtlasFolderPackService.cs"
$atlasPack = Read-Source "Services/Atlas/AtlasPackService.cs"
$atlasScript = Read-Source "Tools/Atlas/ue_atlas.py"

# 形态默认必须是纯图片：那是原有行为，也是不会凭空往工程里多塞资产的那一边。
# 认不出来的配置值同样回落到它。
if ($mode -notmatch "ImageOnly = 0" -or
    $mode -notmatch '"atlas" => LustrationSyncMode\.Atlas' -or
    $mode -notmatch "_ => LustrationSyncMode\.ImageOnly") {
    $issues.Add("LustrationSyncMode must default to ImageOnly and fall back to it on unknown values.")
}

# 形态必须进立绘哈希：不进就没有"切形态 -> 全量重来"，上一形态的资产会留在工程里当孤儿。
if ($sync -notmatch 'lustration-dataasset-v4-\{lustrationModeToken\}' -or
    $sync -notmatch "context\.LustrationMode\.ToHashToken\(\)") {
    $issues.Add("Lustration hash must include the sync mode token (v4-<mode>).")
}

# 一次同步只能有一个口径：形态随上下文走，四处各自读设置迟早半路换口径。
if ($syncModels -notmatch "LustrationSyncMode LustrationMode" -or
    $runner -notmatch "LustrationSyncModeExtensions\.Parse\(_appSettings\.LustrationSyncMode\)") {
    $issues.Add("UnrealSyncContext must carry LustrationMode, built from settings.")
}

# 设置里存字符串：枚举数字在以后加值/换序时会指到别的形态上。
if ($settings -notmatch "public string\? LustrationSyncMode") {
    $issues.Add("AppSettings must persist LustrationSyncMode as a string.")
}

# 面板要有两个单选，且窗口要把它写回设置 —— 只加界面不写设置，切了等于没切。
if ($panelXaml -notmatch 'x:Name="LustrationModeImageRadio"' -or
    $panelXaml -notmatch 'x:Name="LustrationModeAtlasRadio"' -or
    $window -notmatch "_appSettings\.LustrationSyncMode = SyncPanel\.LustrationMode\.ToSettingValue\(\)") {
    $issues.Add("Sync panel must expose both modes and the window must persist the choice.")
}

# 面板类是 public、枚举是 internal：属性必须是 internal，否则 CS0053。
# （同一个文件里 ReplaceCheckRequested 用的就是这套写法。）
if ($panelCs -match 'public LustrationSyncMode LustrationMode') {
    $issues.Add("Panel must expose LustrationMode as internal; the enum is internal (CS0053).")
}

# 程序化设置形态时不能当成"用户切换"，否则铺设置会反过来再存一次、再刷一轮检测。
if ($panelCs -notmatch "_isApplyingLustrationMode") {
    $issues.Add("Panel must suppress Checked events while applying the mode programmatically.")
}

# 落点：图集跟角色走，精灵再下一层 Frames。
if ($index -notmatch 'UnrealSyncPathPolicy\.LustrationRoot\}/\{characterCode\}/Atlas' -or
    $index -notmatch 'GetAtlasFolder\(characterCode\) \+ "/Frames"') {
    $issues.Add("Atlas sprites must land in <LustrationRoot>/<code>/Atlas/Frames.")
}

# 帧表序号 = 成员在这份图集里的第几张（打包器按清单顺序编号，**不是**图层全局下标）。
# 键用全局下标的话，成员在图层里不连续时（0 和 2 同组）第 2 张就查不到名字，
# 整份图集拆出来的精灵会全部错位 —— 而且没有任何报错。
if ($index -notmatch 'spriteNamesByOrdinal\[position \+ 1\] = spriteNames\[position\]') {
    $issues.Add("Sprite ordinal must follow the packer's per-atlas order, not the global layer index.")
}

if ($index -match 'spriteNamesByOrdinal\[plan\.LayerIndices\[position\] \+ 1\]') {
    $issues.Add("Sprite ordinal must not be keyed by plan.LayerIndices; the frame table numbers by position.")
}

# 清单必须自己把帧序号写死（position + 1），不能等打包器补 ——
# 零境那边（AtlasManifestWriter）也是显式写 Index。两边编号规则必须同一个来源，
# 否则帧表和精灵名对不上，而且是静默错位。
if ($folderPack -notmatch '\["index"\] = position \+ 1') {
    $issues.Add("Atlas manifest must write the frame index explicitly (position + 1).")
}

# 打包器对「单张图超过 --max-size」是直接抛错、不写 report；所以起点必须按真实尺寸抬，
# 不能等读页数那一步再调 —— 那一步读的正是 report。
if ($atlasPack -notmatch "TryReadPngSize" -or
    $atlasPack -notmatch "EnsureMaxSizeForSources" -or
    $folderPack -notmatch "EnsureMaxSizeForSources") {
    $issues.Add("Packer must raise the starting max size from real PNG sizes before running.")
}

# report 不存在时要把进程输出（尾部）带进异常，否则所有失败都长成同一句"没有结果文件"。
if ($atlasPack -notmatch "DescribeProcessOutput" -or
    $folderPack -notmatch "processOutput:") {
    $issues.Add("Missing report must surface the packer output, not just the path.")
}

# 装不进一页的合集要**降级成普通贴图**并记警告，不能让整次同步失败；
# 降级后必须从索引里摘掉，否则计划仍当它是图集、不再单张导入。
if ($packer -notmatch "AtlasPackFitException" -or
    $packer -notmatch "LustrationAtlasPackOutcome" -or
    $sync -notmatch "LustrationAtlasIndexBuilder\.Build\(characters, skippedNames\)" -or
    $window -notmatch "atlasPreparation\.Skipped") {
    $issues.Add("Atlases that cannot fit must degrade to plain textures with a visible warning.")
}

# 裁边之后不能再按"原图面积"预判装不装得下：裁完常常只有几百像素。
# 这条规则如果回头，服装组会被永久判成"太大"，一张都打不出来。
if ($packer -match "TryDescribeOversize|MaximumContentArea") {
    $issues.Add("Do not pre-judge atlas fit from raw source size when packing trims borders.")
}

# 散图也要进图集：分组只是卡片显示，不该决定一张图要不要进图集。
if ($layerAtlas -notmatch "MiscGroupName" -or
    $layerAtlas -notmatch "singlePaths") {
    $issues.Add("Single (ungrouped) images must also be packed into a _Misc atlas.")
}

# 纯图片模式必须把整套图集判成多余：删除组按磁盘扫 Atlas 目录，先精灵后图集
# （引用从叶子往上断）。这条如果掉了，切回纯图片会留下一整批没人用的图集。
if ($sync -notmatch "AddLustrationAtlasDeleteGroups\(groups, context, atlasIndex\)" -or
    $sync -notmatch "GetSpriteFolder\(characterCode\)") {
    $issues.Add("Image-only mode must delete atlas sprites and textures (sprites first).")
}

# 图集贴图被精灵引用，而精灵本轮已先删：注册表里的依赖要等 GC 才消失，
# 不做"引用方是否还在磁盘"这一层过滤，图集贴图就永远删不掉。
if ($sync -notmatch "alive_referencers") {
    $issues.Add("Purge must ignore referencers that were already deleted this run (atlas textures).")
}

# 旧资产被编辑器占用时应当**跳过**清理而不是判失败，否则关着页签的人永远同步不完。
if ($sync -notmatch "被编辑器占用，本次跳过清理") {
    $issues.Add("Locked assets must degrade to a skipped cleanup, not fail the whole sync.")
}

# 裁边 + 单格上限：不缩格的话服装那组两格就顶满一页，会一直降级成贴图。
if ($layerAtlas -notmatch "AtlasCellMaxSize = 2048" -or
    $layerAtlas -notmatch "MaxCellSize: AtlasCellMaxSize" -or
    $folderPack -notmatch '"--max-cell"' -or
    $atlasScript -notmatch "max_cell" -or
    $atlasScript -notmatch 'add_argument\("--max-cell"') {
    $issues.Add("Character atlases must cap each cell at 2048 and pass --max-cell to the packer.")
}

# 别名不能自己再建一套图集：它们和本体共用同一批源图，会打出第二张同名图集。
if ($index -notmatch "StoryCharacterAvailabilityService\.ForAssetScan") {
    $issues.Add("Atlas index must only scan body characters (ForAssetScan) and skip aliases.")
}

# 同一张源图进了两个合集是分组逻辑出错，必须报错，不能后一个覆盖前一个。
if ($index -notmatch "源图同时属于两个图集") {
    $issues.Add("Atlas index must reject a source image that belongs to two atlases.")
}

# 打包必须按份打（增量）并且确认产物真的在；文件不在还继续，Unreal 那边会以一个
# 看不懂的错误收场。
if ($packer -notmatch "PackOneAsync" -or
    $packer -notmatch "File\.Exists\(atlasImagePath\)" -or
    $packer -notmatch "NeedsRepack") {
    $issues.Add("Atlas packer must pack per collection and verify the produced png exists.")
}

if ($layerAtlas -notmatch "internal static async Task<CharacterLayerAtlasResult> PackOneAsync") {
    $issues.Add("CharacterLayerAtlasService.PackOneAsync must be internal for the sync packer.")
}

# 立绘图集**必须裁透明边**：图集的价值就在删空白。裁边后的位置由精灵子类
# 的归一化内容框（atlas_rect）还原，不靠材质遮罩。
if ($layerAtlas -notmatch "Trim: true") {
    $issues.Add("Character layer atlases must trim transparent borders (space is the whole point).")
}

# 裁边后的位置数据要跟着精灵走：脚本建 GALPaperSprite 并写 atlas_rect。
if ($sync -notmatch "GALPaperSprite" -or $sync -notmatch "atlas_rect") {
    $issues.Add("Trimmed sprites must carry GALPaperSprite.atlas_rect so UI can place them back.")
}

# 图集模式下成员图不能再按单张导：否则每轮都会"导入一个没人用的贴图"，下一轮又被删掉。
if ($sync -notmatch 'Where\(path => !atlasIndex\.IsAtlasSource\(path\)\)' -or
    $sync -notmatch "AddLustrationAtlasImportGroups") {
    $issues.Add("Atlas mode must drop atlas members from the layer import group and import the atlas png.")
}

# 删除组必须先精灵、后图集：反过来的话中途会出现"精灵指向一张已被删掉的贴图"。
$spriteDeleteIndex = $sync.IndexOf("GetSpriteFolder(characterCode)")
$atlasDeleteIndex = $sync.IndexOf("GetAtlasFolder(characterCode)")
if ($spriteDeleteIndex -lt 0 -or $atlasDeleteIndex -lt 0 -or $spriteDeleteIndex -gt $atlasDeleteIndex) {
    $issues.Add("Atlas delete groups must remove sprites before the atlas texture.")
}

# 状态里要记"成员内容哈希"，否则永远拿第一次打的那张图去切，改了素材也不生效。
if ($syncModels -notmatch "public Dictionary<string, string> AtlasHashes" -or
    $sync -notmatch "state\.AtlasHashes = changePlan\.AtlasHashes\.ToDictionary") {
    $issues.Add("Sync state must record per-atlas member hashes so only changed atlases are repacked.")
}

# 同步前必须**先打包再建计划**：导入组要按图集 png 在不在决定列哪些文件。
if ($window -notmatch "PrepareLustrationAtlasesAsync\(validation\.Context, atlasCancellationToken\)" -or
    $window -notmatch "BuildUnrealSyncChangePlan\(validation\.Context, forceFullSync, atlasPreparation\)") {
    $issues.Add("Sync flow must pack atlases before building the change plan.")
}

# 清单要有图集段；脚本要按格子建精灵、写区域、显式保存。
if ($sync -notmatch "LustrationAtlas = BuildLustrationAtlasManifestPayload" -or
    $sync -notmatch "def ensure_paper_sprite" -or
    $sync -notmatch "unreal\.PaperSpriteFactory\(\)" -or
    $sync -notmatch "save_asset_path_with_retry\(sprite_path\)") {
    $issues.Add("Manifest must carry atlas frames and the script must create + save Paper2D sprites.")
}

# 精灵数必须对账：少建一只就是数组里的一个空引用，导入计数看不出来。
if ($window -notmatch "AtlasSpritesComplete|atlasSpritesComplete" -or
    $sync -notmatch '"SpritesConfirmed": sprites_confirmed') {
    $issues.Add("Sync must reconcile the created sprite count with the planned frame count.")
}

# 图集路径只有一份实现：清单、导入、删除、校验、Python 五处都该调它。
if ((Read-Source "Services/UnrealSyncService.cs") -match '"/Atlas"') {
    $issues.Add("Sync service must not hardcode the Atlas folder; use LustrationAtlasPaths.")
}

if ($issues.Count -gt 0) {
    foreach ($issue in $issues) {
        Write-Host "  - $issue"
    }

    Write-Error "$($issues.Count) lustration atlas sync checks failed."
}

Write-Host "Lustration atlas sync checks passed."
