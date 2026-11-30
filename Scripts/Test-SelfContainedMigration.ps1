$ErrorActionPreference = 'Stop'

# 项目自包含 · 迁移与素材库解析（施工计划第 8 步）
#
# 只做静态断言，不构建：
#   · 项目里有 Assets/ 时，素材库必须能**从项目合成**出来
#     （否则删掉老素材库目录后素材页会全空 —— 素材明明还在项目里）
#   · 迁移必须**只复制不删除**旧素材库，删旧由人确认
#   · 迁移必须搬小预览开关，否则删库就等于丢掉用户的开关
#   · 迁移必须排除 VoiceDenoise/work 这类临时目录
#   · 校验（SHA-256）必须真的存在，且失败要停住
#
# 起因：用户 2026-11-30「迁移后就删掉了」＋ 设计 §4.5/§4.6。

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

$workspace = Read-Source 'Services\ProjectWorkspaceService.cs'
$migration = Read-Source 'Services\ProjectSelfContainedMigrationService.cs'

# 1) 自包含素材库必须能从项目合成。
if ($workspace -notmatch 'BuildSelfContainedAssetLibrary') {
    Add-Issue 'ProjectWorkspaceService must be able to synthesize an asset library from the project (otherwise deleting the old library empties the asset page).'
}

# 2) 判据必须是「项目里有 Assets/」，不要依赖即将被删的素材库目录。
if ($workspace -notmatch 'GetProjectAssetsFolderPath\(project\)') {
    Add-Issue 'ResolveProjectAssetLibrary must key on <project>/Assets existing.'
}

# 3) 迁移绝不删旧素材库目录。
if ($migration -match 'Directory\.Delete\(\s*assetLibraryPath') {
    Add-Issue 'Migration must never delete the old asset library directory; deletion is a manual, human-confirmed step.'
}

# 4) 迁移必须做 SHA-256 校验，且失败要抛。
if ($migration -notmatch 'SHA256\.HashData') {
    Add-Issue 'Migration must verify copies with SHA-256.'
}
if ($migration -notmatch '迁移校验失败') {
    Add-Issue 'Migration must throw (not warn) when verification fails.'
}

# 5) 小预览开关必须搬。
if ($migration -notmatch 'IsPortraitPreviewEnabled') {
    Add-Issue 'Migration must carry IsPortraitPreviewEnabled over to project.meta.json (otherwise deleting the library silently loses the setting).'
}

# 6) VoiceDenoise/work 必须排除（临时目录不是数据）。
if ($migration -notmatch '\{?\s*"work"\s*\}?') {
    Add-Issue 'Migration must skip VoiceDenoise/work (temp leftovers, not data).'
}

# 7) 可续跑：目标已存在且大小一致要跳过。
if ($migration -notmatch 'skipped\+\+') {
    Add-Issue 'Migration must be resumable (skip files already copied with the same size).'
}

# 8) 已经迁过的项目不能重复搬。
if ($migration -notmatch '已经是新结构') {
    Add-Issue 'Migration must detect an already-migrated project and no-op.'
}

# 9) 迁移器不能被主工程编进去（会与自动生成的 AssemblyInfo 冲突）。
$csproj = Read-Source 'GalExcleTools.csproj'
if ($csproj -notmatch 'Compile Remove="Tools\\MigrateRunner') {
    Add-Issue 'Main project must exclude Tools/MigrateRunner from compilation.'
}

# 10) BGM 响度缓存必须落在 Derived/Loudness 下**直接一层**。
#
# 【这条是补出来的】第一版迁移把它放进了 Derived/Loudness/Assets/，
# 而 BgmLoudnessCacheService 找的是 Derived/Loudness/{类别}.json —— 对不上，
# 表现为所有 BGM 检查结果要重量一遍（不丢数据，但白等）。
if ($migration -match 'Add\(Path\.Combine\(rootTools, "BgmLoudness"\),\s*null,\s*"Loudness",\s*"Assets"\)') {
    Add-Issue 'BgmLoudness must migrate straight into Derived/Loudness, not into an Assets subfolder.'
}
if ($migration -notmatch 'BgmLoudness') {
    Add-Issue 'Migration must still handle the drift-zone BgmLoudness folder.'
}

# 11) 新产生的语音快照也要落到同一处。
#
# 【这条是补出来的】迁移把历史快照搬进了 Derived/Snapshots，
# 但 VoiceTool 原来还往 Tools/Backups 写 —— 时间一长就有两个快照目录。
$voiceTool = Read-Source 'MainWindow.VoiceTool.cs'
if ($voiceTool -notmatch 'GetProjectVoiceSnapshotFolderPath') {
    Add-Issue 'New voice snapshots must use GetProjectVoiceSnapshotFolderPath so they land next to the migrated ones.'
}
if ($voiceTool -match 'ToolsFolderName,\s*\r?\n\s*"Backups"') {
    Add-Issue 'VoiceTool must not build Tools/Backups paths by hand any more.'
}

# 12) 标签键必须按新基准重写。
#
# 【这条是补出来的】标签键是相对素材库根的路径。迁移后基准变成项目根、
# 素材在 Assets/ 下，原样拷贝会让所有键对不上 —— 表现就是「标签全没了」。
if ($migration -notmatch 'RewriteAssetIndexKeys') {
    Add-Issue 'Migration must rewrite asset-index keys (relative-path base changes from library root to project root).'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Self-contained migration checks passed.'
