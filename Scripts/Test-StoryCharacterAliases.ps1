$ErrorActionPreference = 'Stop'

# 角色别名（绑定）在**剧情编辑器**这一侧的适配检查。
#
# 别名 = 同一个人的第二个名字：自己的目录里只有一个 character.json，
# 图层全部留在被绑定的那个角色目录下（Code 稳定、Name 可改）。
# 剧情编辑器要做到三件事：
#   ① 读素材走 ResolvedAssetPath（否则别名读到空目录）；
#   ② 选择类界面**要列别名**（表格里 Qi 和 QiTwilight 是两个不同的值）；
#   ③ 按文件干活的地方**不要别名**（否则同一批图被算两次 / 导两份 Unreal 资产）。
# 下面每一条都钉住其中之一。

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

$models = Read-Source 'Models\AssetLibraryModels.cs'
$workspace = Read-Source 'Services\CharacterWorkspaceService.cs'
$layerAsset = Read-Source 'Services\CharacterLayerAssetService.cs'
$pathUtility = Read-Source 'Services\WorkspacePathUtility.cs'
$availability = Read-Source 'Services\StoryCharacterAvailabilityService.cs'
$storyAssets = Read-Source 'MainWindow.Story.Assets.cs'
$storyPreview = Read-Source 'MainWindow.Story.Preview.cs'
$syncRunner = Read-Source 'MainWindow.UnrealSync.Runner.cs'
$syncService = Read-Source 'Services\UnrealSyncService.cs'
$repair = Read-Source 'Services\ChapterRepairService.cs'
$detail = Read-Source 'MainWindow.AssetLibrary.CharacterDetail.cs'
$portrait = Read-Source 'MainWindow.AssetLibrary.Portrait.cs'

# --- 1. 模型：四个字段 + 两个派生属性 ---
if ($models -notmatch 'record CharacterInfo\(') {
    $issues.Add('CharacterInfo must stay a record so alias fields flow through with-expressions.')
}
if ($models -notmatch 'string\? LinkedToCode = null') {
    $issues.Add('CharacterInfo must carry LinkedToCode for alias detection.')
}
if ($models -notmatch 'string\? AssetPath = null') {
    $issues.Add('CharacterInfo must carry AssetPath (the bound target directory).')
}
if ($models -notmatch 'ResolvedAssetPath => string\.IsNullOrWhiteSpace\(AssetPath\) \? Path : AssetPath') {
    $issues.Add('ResolvedAssetPath must fall back to Path for normal characters.')
}
if ($models -notmatch 'IsLinked => !string\.IsNullOrWhiteSpace\(LinkedToCode\)') {
    $issues.Add('IsLinked must mean "a binding is recorded", not "the binding resolved".')
}

# --- 2. 读素材一律 ResolvedAssetPath ---
# 这条是硬规则：别名目录里没有任何图层子目录，用 Path 拼出来必然是空目录。
if ($layerAsset -notmatch 'GetCharacterFolderPath\(CharacterInfo character, CharacterLayerKind layerKind\)[\s\S]{0,600}?character\.ResolvedAssetPath') {
    $issues.Add('Layer folder paths must be built from ResolvedAssetPath, otherwise aliases read an empty folder.')
}
if ($layerAsset -match 'Path\.Combine\(character\.Path') {
    $issues.Add('CharacterLayerAssetService must not build layer paths from character.Path.')
}
# asset-map.json / Log_Preview 也是"图层那一边"的东西，同一条规则。
if ($pathUtility -notmatch 'GetCharacterAssetMapPath\(CharacterInfo character\)[\s\S]{0,400}?character\.ResolvedAssetPath') {
    $issues.Add('asset-map.json must live next to the layers (ResolvedAssetPath), otherwise aliases lose outfit compatibility.')
}
if ($pathUtility -notmatch 'GetCharacterPortraitPreviewFolderPath\(CharacterInfo character\)[\s\S]{0,400}?character\.ResolvedAssetPath') {
    $issues.Add('Portrait preview cache must live next to the layers (ResolvedAssetPath).')
}

# --- 3. 选择类界面要列别名 ---
# 剧情编辑器换角色 / 说话人弹窗 / 循环换角色都走这两个取数方法。
if ($storyAssets -notmatch 'GetStoryCharacters\(\)[\s\S]{0,600}?StoryCharacterAvailabilityService\.ForSelection') {
    $issues.Add('Story editor character choices must include aliases (ForSelection).')
}
if ($storyAssets -notmatch 'GetStoryCharactersByFolderOrder\(\)[\s\S]{0,600}?StoryCharacterAvailabilityService\.ForSelection') {
    $issues.Add('Story editor keyboard cycling must include aliases (ForSelection).')
}
if ($storyAssets -match 'GetStoryCharacters\(\)[\s\S]{0,400}?Where\(character => !character\.IsLinked\)') {
    $issues.Add('Story editor choices must NOT filter out aliases: TalkChar stores the alias code on purpose.')
}

# --- 4. 按文件干活的地方不要别名 ---
if ($availability -notmatch 'ForAssetScan\([\s\S]*?characters\.Where\(character => !character\.IsLinked\)') {
    $issues.Add('ForAssetScan must drop aliases so shared files are not counted or imported twice.')
}
# ⚠️ 但**同步计划**要拿全量角色：别名得有自己的立绘信息行，
# 否则游戏里 TalkChar = 别名代号 查不到立绘。目录那侧由 EffectiveAssetCode 收口。
if ($syncRunner -notmatch 'var characters = GetCharactersForAssetLibrary\(context\.AssetLibrary\);') {
    $issues.Add('Unreal change planning must receive ALL characters: aliases need their own lustration row so the game can look them up.')
}
if ($syncRunner -match 'var characters = GetAssetScanCharacters\(context\.AssetLibrary\);') {
    $issues.Add('Do not feed the alias-free list into change planning: aliases would vanish from the lustration table.')
}
# 别名行有、但贴图落到本体目录 —— 这是"省一份素材"的关键。
if ($syncService -notmatch 'GetLustrationLayerDestinationPath[\s\S]{0,900}?EffectiveAssetCode\(character\)') {
    $issues.Add('Unreal layer destinations must resolve alias codes to the bound character (EffectiveAssetCode).')
}
if ($syncService -notmatch '(?:private|internal) static string EffectiveAssetCode\(CharacterInfo character\)[\s\S]{0,400}?character\.LinkedToCode') {
    $issues.Add('EffectiveAssetCode must return LinkedToCode for aliases and Code otherwise.')
}
# 预览目录现在是平铺，但取目录也按本体代号：以后改成分角色目录时别名不会多一套。
if ($syncService -notmatch 'GetPortraitPreviewDestinationPath[\s\S]{0,800}?EffectiveAssetCode\(character\)') {
    $issues.Add('Portrait preview destinations must resolve alias codes to the bound character too.')
}
# 同一目标目录只能一组：别名和本体算出来是同一个 destination。
if ($syncService -notmatch 'AddImportGroup[\s\S]{0,1200}?FirstOrDefault\(group =>[\s\S]{0,200}?string\.Equals\(group\.Destination, destination') {
    $issues.Add('Import groups must merge by destination, otherwise alias and host import the same files twice.')
}
if ($syncRunner -notmatch 'GetProjectCharacterLayerImportPaths[\s\S]{0,400}?GetAssetScanCharacters') {
    $issues.Add('Layer import list must be built from the alias-free list.')
}
if ($syncRunner -notmatch 'GetProjectPortraitPreviewImportPaths[\s\S]{0,400}?GetAssetScanCharacters') {
    $issues.Add('Portrait preview import list must be built from the alias-free list.')
}
# Change planning 拿的是全量角色（别名要有行），所以**服务内部**必须自己再过一遍
# ForAssetScan：否则 BuildImportGroups 仍然会把同一批图层按别名再列一遍。
if ($syncService -notmatch 'BuildImportGroups[\s\S]{0,1800}?StoryCharacterAvailabilityService\.ForAssetScan\(characters\)') {
    $issues.Add('BuildImportGroups must drop aliases internally; change planning passes ALL characters in.')
}
if ($syncService -notmatch 'BuildPortraitPreviewImportGroups[\s\S]{0,1200}?StoryCharacterAvailabilityService\.ForAssetScan\(characters\)') {
    $issues.Add('Portrait preview import groups must drop aliases internally as well.')
}
# 清理侧：Unreal 角色目录按本体代号建，别名代号目录只可能是历史遗留。
if ($syncService -notmatch 'AddPortraitPreviewDeleteGroups[\s\S]{0,2800}?var activeCharacterCodes = assetScanCharacters') {
    $issues.Add('Preview cleanup must treat only host codes as active; alias-named folders are stale.')
}
# 预览扫描按 ResolvedAssetPath 缓存：别名和本体指同一份目录，应该只扫一遍。
if ($syncRunner -notmatch 'portraitPreviewCache[\s\S]{0,900}?ResolvedAssetPath') {
    $issues.Add('Portrait preview scanning must share cache by ResolvedAssetPath between alias and host.')
}
# 孤儿别名要能提前说清楚，否则同步完只是"这个角色没图了"。
if ($syncRunner -notmatch 'DescribeBrokenLinks') {
    $issues.Add('Unreal sync validation must warn about broken alias links.')
}

# --- 5. 表格匹配不改（TalkChar 里别名是独立的值）---
# 这条是"反向断言"：确保没人为了"合并别名和本体"去改匹配逻辑。
if ($workspace -match 'ResolveCharacter[\s\S]{0,600}?LinkedToCode') {
    $issues.Add('ResolveCharacter must match Code/Name only; aliases are separate rows, not merged.')
}
if ($repair -notmatch 'characterAliases\[character\.Name\] = character\.Code') {
    $issues.Add('Chapter repair must keep registering every character Code and Name, aliases included.')
}

# --- 6. 只读边界 ---
if ($detail -notmatch 'IsCharacterLayerAssetEditable\(CharacterLayerKind layerKind\)[\s\S]{0,500}?IsLinked: true') {
    $issues.Add('Alias read-only must stay inside IsCharacterLayerAssetEditable so every entry point inherits it.')
}
if ($detail -match 'CreateLinkedCharacter\(_currentAssetLibrary, input, linkedCode\);') {
    if ($detail -notmatch 'GetCharactersByName[\s\S]{0,300}?Where\(character => !character\.IsLinked\)') {
        $issues.Add('Create dialog must only offer independent characters as binding targets (no chained aliases).')
    }
}

# --- 7. 三条保护 ---
# 删主角色要提醒有哪些别名绑着它
if ($portrait -notmatch 'GetLinkedAliases\(library, character\)') {
    $issues.Add('Deleting a character must warn about aliases bound to it.')
}
if ($workspace -notmatch 'GetLinkedAliases[\s\S]{0,500}?candidate\.IsLinked') {
    $issues.Add('GetLinkedAliases must scan for aliases pointing at the character code.')
}
# 别名不能再被绑定
if ($workspace -notmatch 'CreateLinkedCharacter[\s\S]{0,900}?if \(target\.IsLinked\)') {
    $issues.Add('Creating an alias bound to another alias must be rejected.')
}
# 别名不建图层子目录
if ($workspace -notmatch 'EnsureCharacterSubfolders\(characterPath\)') {
    $issues.Add('Independent character creation must still create layer subfolders.')
}
if ($workspace -notmatch 'var linkedCode = ReadLinkedCodeFromMeta\(newPath\);[\s\S]{0,200}?if \(string\.IsNullOrWhiteSpace\(linkedCode\)\)') {
    $issues.Add('Renaming must skip EnsureCharacterSubfolders for aliases (no layer folders of their own).')
}

# --- 8. 孤儿别名要说得出来 ---
# 主角色被删后 ResolveCharacterLinks 会"当作没绑定"，界面看起来和空角色一样。
if ($availability -notmatch 'DescribeBrokenLink') {
    $issues.Add('Broken alias bindings must produce an explicit explanation.')
}
if ($storyPreview -notmatch 'DescribeStoryCharacterBrokenLink') {
    $issues.Add('The story preview must surface broken alias bindings instead of a blank slot.')
}
# 绑定状态要进预览缓存 key，否则修好绑定后不重画。
if ($storyPreview -notmatch 'brokenLinkMarker[\s\S]{0,900}?GetVisibleStoryCharacterSlotCount\(\)') {
    $issues.Add('Preview cache key must include the alias binding state so repairing a link repaints.')
}

# --- 9. 单元格括号平衡（六个文件）---
foreach ($file in @(
    'Services\StoryCharacterAvailabilityService.cs',
    'Services\StorySpeakerService.cs',
    'Services\CharacterWorkspaceService.cs',
    'Services\WorkspacePathUtility.cs',
    'Services\UnrealSyncService.cs',
    'MainWindow.Story.Preview.cs',
    'MainWindow.UnrealSync.Runner.cs')) {
    $text = Read-Source $file
    if ($text.Length -eq 0) { continue }

    $open = ([regex]::Matches($text, '\{')).Count
    $close = ([regex]::Matches($text, '\}')).Count
    if ($open -ne $close) {
        $issues.Add("Unbalanced braces in ${file}: $open open vs $close close.")
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story character alias checks passed.'
