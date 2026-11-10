# 出包产物校验：清单 ↔ zip ↔ sha256.txt ↔ 分卷 ↔ 增量包 ↔ 文件索引 ↔ 台账，全部逐项对账，只读不写。
#
# 位置：出包的**最后一道本地闸门**。Build-GalExcelUpdatePackage.ps1 在产物全部落盘之后调它
# （两个出口都调：全量出包、复用已有包），任何一项对不上就以失败收场 ——
# 保证「能发出去的那一包」就是「离线核对过的那一包」，绝不带着可疑产物上传。
#
# 手工跑：
#   .\Scripts\Test-GalExcelPackage.ps1 -ReleaseAssetRoot .\artifacts\release\v2.5.0 -ExpectedVersion 2.5.0
#   .\Scripts\Test-GalExcelPackage.ps1 -ReleaseAssetRoot <产物目录> -SkipZipInspection   # 不拆包，只对账
#
# 口径说明：
#   · 只读：本脚本不写任何一个字节，也不联网。
#   · 失败一律 throw（信息里说清是哪一项对不上）；成功末尾把 $LASTEXITCODE 置 0，
#     这样被别的脚本 `&` 调用时不会污染调用方的退出码。
#   · 函数前缀用 Gal（不用 Zd）：这份是**新写**的，不是从零境那套移植来的，
#     和 GalExcelPublish.ps1 / Build-GalExcelUpdatePackage.ps1 里那些 Zd 前缀的老助手分开，
#     将来两份被 dot-source 到一起也不会撞名。

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseAssetRoot,
    [string]$ExpectedVersion = '',
    [switch]$SkipZipInspection
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($null -ne (Get-Variable -Name PSStyle -ErrorAction SilentlyContinue)) { $PSStyle.OutputRendering = 'PlainText' }
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$ToolboxStableKey = 'GalExcleTools'
$DisplayName = 'TFAC剧情箱-轮椅版'
$ManifestFileName = 'toolbox-update.json'
$RecordFileName = 'artifacts.json'
$IndexFileName = 'file-index.json'
$PackageManifestFileName = 'update-package.json'
$AttachmentLimitBytes = 100MB
$Runtime = 'win-x64'

# 包内必需载荷：与出包脚本的 Assert-ZdPackageStructure 同一份口径（需求 §3.3 红线）。
# 入口 exe 与 <入口名>.pri 不写死在这里 —— 它们跟着包内体检单的 entryExe 走。
$RequiredPayload = @(
    $PackageManifestFileName
    'App.xbf'
    'MainWindow.xbf'
    'ax-app-version.json'
    'Tools/UnrealBridge/run_remote_unreal_job.py'
    'Tools/UnrealBridge/execute_remote_unreal_job.py'
    'Scripts/update-whitelist.json'
    'Scripts/热更新覆盖.ps1'
)

function Get-GalJsonFile {
    param([Parameter(Mandatory)][string]$Path)
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    return ([IO.File]::ReadAllText($Path, [Text.Encoding]::UTF8) | ConvertFrom-Json)
}

function Get-GalFileSha256 {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-GalJsonProperty {
    # 安全读一个**可能不存在**的 JSON 字段：本脚本开着 StrictMode，
    # 缺字段时要报「清单缺少 X」，而不是「在此对象上找不到属性 X」。
    param(
        [Parameter(Mandatory)][AllowNull()]$InputObject,
        [Parameter(Mandatory)][string]$Name
    )
    if ($null -eq $InputObject) { return $null }
    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Assert-GalFileIdentity {
    # 逐项核对「线上会读到的那份记录」与磁盘上的真实文件。
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Label,
        [AllowNull()]$Sha256,
        [AllowNull()]$SizeBytes,
        [switch]$SkipHash
    )
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "缺少发布资产（$Label）：$Path" }
    $item = Get-Item -LiteralPath $Path
    if ($null -ne $SizeBytes -and [int64]$item.Length -ne [int64]$SizeBytes) {
        throw "$Label 大小与清单不一致：本地 $($item.Length) / 清单 $([int64]$SizeBytes) 字节。"
    }
    if (!$SkipHash -and ![string]::IsNullOrWhiteSpace([string]$Sha256)) {
        $actual = Get-GalFileSha256 -Path $Path
        if (![string]::Equals($actual, [string]$Sha256, [StringComparison]::OrdinalIgnoreCase)) {
            throw "$Label 的 SHA-256 与清单不一致：本地 $actual / 清单 $([string]$Sha256)。"
        }
    }
}

$root = [IO.Path]::GetFullPath($ReleaseAssetRoot)
if (!(Test-Path -LiteralPath $root -PathType Container)) { throw "产物目录不存在：$root" }

# ── 清单 ────────────────────────────────────────────────────────────────
$manifestPath = Join-Path $root $ManifestFileName
if (!(Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw "缺少 $ManifestFileName：$root" }
$manifest = Get-GalJsonFile -Path $manifestPath
$stableKey = [string](Get-GalJsonProperty -InputObject $manifest -Name 'toolboxStableKey')
if ($stableKey -ne $ToolboxStableKey) { throw "toolboxStableKey 不匹配：$stableKey" }
$version = [string](Get-GalJsonProperty -InputObject $manifest -Name 'version')
if ([string]::IsNullOrWhiteSpace($version)) { throw '清单缺少 version。' }
if (![string]::IsNullOrWhiteSpace($ExpectedVersion) -and
    $version -ne $ExpectedVersion.Trim().TrimStart('v', 'V')) {
    throw "版本不匹配：清单 $version / 期望 $ExpectedVersion"
}
$channel = if ($version.Contains('-')) { 'beta' } else { 'stable' }
$manifestChannel = [string](Get-GalJsonProperty -InputObject $manifest -Name 'channel')
if ($manifestChannel -ne $channel) {
    throw "清单通道（$manifestChannel）与版本号判定的 $channel 不一致。"
}

$assets = @(Get-GalJsonProperty -InputObject $manifest -Name 'assets')
if ($assets.Count -eq 0) { throw '清单里没有 assets。' }
$asset = $assets[0]
$assetRuntime = [string](Get-GalJsonProperty -InputObject $asset -Name 'runtime')
if ($assetRuntime -ne $Runtime) { throw "缺少 $Runtime 资产：$assetRuntime" }
if (![string]::IsNullOrWhiteSpace([string](Get-GalJsonProperty -InputObject $asset -Name 'downloadUrl'))) {
    throw '清单里的 downloadUrl 必须留空字符串（客户端自己拼下载地址）。'
}
$zipName = [string](Get-GalJsonProperty -InputObject $asset -Name 'fileName')
if ([string]::IsNullOrWhiteSpace($zipName)) { throw '清单里的资产缺少 fileName。' }
$zipPath = Join-Path $root $zipName
$shaName = [IO.Path]::GetFileNameWithoutExtension($zipName) + '.sha256.txt'
$shaPath = Join-Path $root $shaName
Assert-GalFileIdentity -Path $zipPath -Label '整包 zip' `
    -Sha256 (Get-GalJsonProperty -InputObject $asset -Name 'sha256') `
    -SizeBytes (Get-GalJsonProperty -InputObject $asset -Name 'sizeBytes')
$zipItem = Get-Item -LiteralPath $zipPath
$zipSha = Get-GalFileSha256 -Path $zipPath
if (!(Test-Path -LiteralPath $shaPath -PathType Leaf)) { throw "缺少发布资产：$shaPath" }

# ── 分卷 ────────────────────────────────────────────────────────────────
# 清单里的每一卷都要在、大小与哈希都对，且各卷字节数之和必须等于整包。
$parts = @()
$partsProperty = $asset.PSObject.Properties['parts']
if ($null -ne $partsProperty -and $null -ne $partsProperty.Value) { $parts = @($partsProperty.Value) }
if ($parts.Count -gt 0) {
    $partSum = [int64]0
    foreach ($part in $parts) {
        $partName = [string]$part.fileName
        if ([string]::IsNullOrWhiteSpace($partName)) { throw '清单里的分卷缺少 fileName。' }
        $partPath = Join-Path $root $partName
        Assert-GalFileIdentity -Path $partPath -Label "分卷 $partName" -Sha256 $part.sha256 -SizeBytes $part.sizeBytes
        $partLength = (Get-Item -LiteralPath $partPath).Length
        if ($partLength -gt $AttachmentLimitBytes) {
            throw "分卷 $partName = $([Math]::Round($partLength / 1MB, 2)) MB，超过 Gitee 单附件上限 100 MiB。"
        }
        $partSum += [int64]$partLength
    }
    if ($partSum -ne [int64]$zipItem.Length) {
        throw "各分卷字节数之和（$partSum）与整包（$($zipItem.Length)）不一致。"
    }
}
elseif ([int64]$zipItem.Length -gt $AttachmentLimitBytes) {
    throw ("整包 $([Math]::Round($zipItem.Length / 1MB, 2)) MB 超过 Gitee 单附件上限 100 MiB，" +
        '而清单里没有 parts —— 重新出包（出包脚本会自动分卷）。')
}

# ── sha256.txt ──────────────────────────────────────────────────────────
# 第一行逐字是「整包sha + 两个空格 + 整包名」，其后每行对应一卷（浏览器手工核对也靠这个文件）。
$shaLines = @((([IO.File]::ReadAllText($shaPath, [Text.Encoding]::UTF8)).TrimEnd("`r", "`n")) -split "`r?`n")
if ($shaLines.Count -ne ($parts.Count + 1)) {
    throw "sha256.txt 行数（$($shaLines.Count)）应当是「整包 1 行 + 每卷 1 行」= $($parts.Count + 1) 行。"
}
if ($shaLines[0] -ne "$zipSha  $zipName") {
    throw "sha256.txt 第一行与整包对不上：$($shaLines[0])"
}
for ($i = 1; $i -lt $shaLines.Count; $i++) {
    $expected = "$($parts[$i - 1].sha256)  $($parts[$i - 1].fileName)"
    if ($shaLines[$i] -ne $expected) {
        throw "sha256.txt 第 $($i + 1) 行与清单里的分卷对不上：$($shaLines[$i])"
    }
}

# ── 增量包 ──────────────────────────────────────────────────────────────
# 清单声明了就必须在：文件名唯一、大小/哈希一致、不过 100 MiB、且必须写明基准版本
# （客户端按 baseVersion 与本机版本比对，缺了它就无从判断能不能吃）。
$deltaNode = Get-GalJsonProperty -InputObject $manifest -Name 'delta'
if ($null -ne $deltaNode) {
    $deltaName = [string]$deltaNode.fileName
    if ([string]::IsNullOrWhiteSpace($deltaName)) { throw '清单里的 delta 段没有 fileName。' }
    $deltaBaseVersion = [string](Get-GalJsonProperty -InputObject $deltaNode -Name 'baseVersion')
    if ([string]::IsNullOrWhiteSpace($deltaBaseVersion)) { throw '清单里的 delta 段没有 baseVersion。' }
    if ([int64]$deltaNode.sizeBytes -gt $AttachmentLimitBytes) {
        throw "增量包 $deltaName 超过单附件 100 MiB。"
    }
    Assert-GalFileIdentity -Path (Join-Path $root $deltaName) -Label "增量包 $deltaName" `
        -Sha256 $deltaNode.sha256 -SizeBytes $deltaNode.sizeBytes
}

# ── 文件索引 ────────────────────────────────────────────────────────────
# 下一版算增量时的唯一依据，这里把它的文件表与程序目录逐文件对一遍。
$indexPath = Join-Path $root $IndexFileName
if (Test-Path -LiteralPath $indexPath -PathType Leaf) {
    $index = Get-GalJsonFile -Path $indexPath
    $indexVersion = [string](Get-GalJsonProperty -InputObject $index -Name 'version')
    if ($indexVersion -ne $version) {
        throw "file-index.json 版本（$indexVersion）与清单（$version）不一致。"
    }
    $programDirectory = [string](Get-GalJsonProperty -InputObject $index -Name 'programDirectory')
    $indexFiles = Get-GalJsonProperty -InputObject $index -Name 'files'
    $listed = if ($null -eq $indexFiles) { @() } else { @($indexFiles.PSObject.Properties) }
    $indexCountValue = Get-GalJsonProperty -InputObject $index -Name 'fileCount'
    if ($null -eq $indexCountValue) { throw 'file-index.json 缺少 fileCount。' }
    $indexCount = [int]$indexCountValue
    if ($indexCount -ne $listed.Count) {
        throw "file-index.json 的 fileCount（$indexCount）与实际条目数（$($listed.Count)）不一致。"
    }
    if (![string]::IsNullOrWhiteSpace($programDirectory) -and
        (Test-Path -LiteralPath $programDirectory -PathType Container)) {
        foreach ($property in $listed) {
            $filePath = Join-Path $programDirectory $property.Name
            if (!(Test-Path -LiteralPath $filePath -PathType Leaf)) {
                throw "file-index.json 里的文件在程序目录里不存在：$($property.Name)"
            }
            $item = Get-Item -LiteralPath $filePath
            if ([int64]$item.Length -ne [int64]$property.Value.sizeBytes) {
                throw ("file-index.json 里 $($property.Name) 的大小与实际不符：" +
                    "索引 $($property.Value.sizeBytes) / 实际 $($item.Length)。")
            }
            if ((Get-GalFileSha256 -Path $filePath) -ne [string]$property.Value.sha256) {
                throw "file-index.json 里 $($property.Name) 的 SHA-256 与实际不符。"
            }
        }
        Write-Host "  文件索引核对通过：$($listed.Count) 个文件（与 $programDirectory 逐文件一致）"
    }
    else {
        Write-Host "  提示：程序目录不在了（$programDirectory），file-index.json 只核对了版本与条目数。" -ForegroundColor Yellow
    }
}

# ── 台账 ────────────────────────────────────────────────────────────────
# 存在就必须与三件产物对得上：发布脚本靠它判断「能不能复用已有包」，
# 台账一旦与磁盘脱节，一次重发就会带着错的附件名/分卷表上线。
$recordPath = Join-Path $root $RecordFileName
if (Test-Path -LiteralPath $recordPath -PathType Leaf) {
    $record = Get-GalJsonFile -Path $recordPath
    $recordVersion = [string](Get-GalJsonProperty -InputObject $record -Name 'version')
    if ($recordVersion -ne $version) { throw "artifacts.json 版本（$recordVersion）与清单不一致。" }
    $recordZipName = [string](Get-GalJsonProperty -InputObject $record -Name 'zipFileName')
    if (![string]::IsNullOrWhiteSpace($recordZipName) -and $recordZipName -ne $zipName) {
        throw "artifacts.json 里的 zipFileName（$recordZipName）与清单里的 $zipName 不一致。"
    }
    if (![string]::Equals(
            [string](Get-GalJsonProperty -InputObject $record -Name 'sha256'),
            $zipSha,
            [StringComparison]::OrdinalIgnoreCase)) {
        throw 'artifacts.json 里的 sha256 与整包实际哈希不一致。'
    }
    if ([int64](Get-GalJsonProperty -InputObject $record -Name 'sizeBytes') -ne [int64]$zipItem.Length) {
        throw 'artifacts.json 里的 sizeBytes 与整包实际大小不一致。'
    }
    $recordParts = @(Get-GalJsonProperty -InputObject $record -Name 'parts')
    if ($recordParts.Count -ne $parts.Count) {
        throw "artifacts.json 里的分卷数（$($recordParts.Count)）与清单（$($parts.Count)）不一致。"
    }
    for ($i = 0; $i -lt $parts.Count; $i++) {
        if ([string]$recordParts[$i].fileName -ne [string]$parts[$i].fileName) {
            throw "artifacts.json 第 $($i + 1) 卷（$($recordParts[$i].fileName)）与清单（$($parts[$i].fileName)）不一致。"
        }
    }
}

# ── 包内结构 ────────────────────────────────────────────────────────────
# 前面几项只证明「附件是齐的」，这里才证明「装上去能跑」：
# 客户端与覆盖器真正依赖的载荷必须都在，且包内体检单/旁挂版本文件与清单逐项一致。
if (!$SkipZipInspection) {
    Add-Type -AssemblyName 'System.IO.Compression.FileSystem' -ErrorAction SilentlyContinue
    $archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $names = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        if ($names.Count -eq 0) { throw 'ZIP 是空包。' }

        $entry = $archive.GetEntry($PackageManifestFileName)
        if ($null -eq $entry) { throw "ZIP 缺少包内体检单：$PackageManifestFileName" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $package = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ([string](Get-GalJsonProperty -InputObject $package -Name 'toolboxStableKey') -ne $ToolboxStableKey -or
            [string](Get-GalJsonProperty -InputObject $package -Name 'version') -ne $version -or
            [string](Get-GalJsonProperty -InputObject $package -Name 'runtime') -ne $Runtime) {
            throw '包内体检单身份信息无效（toolboxStableKey / version / runtime）。'
        }
        $entryExe = [string](Get-GalJsonProperty -InputObject $package -Name 'entryExe')
        if ([string]::IsNullOrWhiteSpace($entryExe)) { throw '包内体检单没有 entryExe。' }
        if ($entryExe -notin $names) { throw "ZIP 缺少入口程序：$entryExe" }
        $entryBase = [IO.Path]::GetFileNameWithoutExtension($entryExe)
        $required = @($RequiredPayload) + @("$entryBase.pri")
        foreach ($item in $required) {
            if ($item -notin $names) { throw "ZIP 缺少：$item" }
        }

        # 旁挂版本文件是客户端「我当前是几版」的首选来源，它必须等于本版 ——
        # 否则装完更新，客户端仍自报旧版本，会一直提示有新版本（2026-11-10 踩过：2.3.0 / 2.5.0）。
        $versionEntry = $archive.GetEntry('ax-app-version.json')
        if ($null -eq $versionEntry) { throw 'ZIP 缺少 ax-app-version.json。' }
        $versionReader = [IO.StreamReader]::new($versionEntry.Open())
        try { $versionFile = $versionReader.ReadToEnd() | ConvertFrom-Json } finally { $versionReader.Dispose() }
        $versionFileVersion = [string](Get-GalJsonProperty -InputObject $versionFile -Name 'Version')
        if (![string]::Equals($versionFileVersion, $version, [StringComparison]::OrdinalIgnoreCase)) {
            throw ("包内 ax-app-version.json 是「$versionFileVersion」，与清单版本 $version 不一致" +
                '（客户端会一直自报旧版本）。')
        }

        Write-Host "  包内结构核对通过：$entryExe + $($required.Count) 项必需载荷"
    }
    finally { $archive.Dispose() }
}

$summary = ("PASS: $DisplayName 发布包校验通过（v$version / $channel / " +
    "$([Math]::Round($zipItem.Length / 1MB, 2)) MB" +
    $(if ($parts.Count -gt 0) { " / $($parts.Count) 卷" } else { '' }) +
    $(if ($null -ne $deltaNode) {
            " / 增量 $([Math]::Round([int64]$deltaNode.sizeBytes / 1MB, 2)) MB（基准 v$($deltaNode.baseVersion)）"
        }
        else { '' }) + '）。')
Write-Host $summary -ForegroundColor Green
$global:LASTEXITCODE = 0
