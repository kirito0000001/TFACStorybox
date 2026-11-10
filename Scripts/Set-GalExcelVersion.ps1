# 把版本号写进 csproj 的四个版本属性（只许前进）。

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [Parameter(Mandatory = $true)]
    [string]$ProjectRoot,
    [switch]$AllowDowngrade,
    [switch]$Preview
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$versionPattern = '^(?<major>\d+)\.(?<minor>\d+)\.(?<build>\d+)(?:-(?<suffix>[0-9A-Za-z][0-9A-Za-z.\-]*))?$'
function Assert-ZdVersionText {
    param([Parameter(Mandatory)][string]$Text, [Parameter(Mandatory)][string]$Field)
    if ($Text -notmatch $versionPattern) {
        throw "$Field 必须形如 1.0.1 或 1.0.1-Beta：$Text"
    }
}
function Get-ZdProjectPath {
    param([Parameter(Mandatory)][string]$Root)
    $full = [IO.Path]::GetFullPath($Root)
    $path = Join-Path $full 'GalExcleTools.csproj'
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "找不到项目文件：$path"
    }
    return $path
}
function Get-ZdProjectText {
    param([Parameter(Mandatory)][string]$Path)
    $bytes = [IO.File]::ReadAllBytes($Path)
    $detected = [Text.Encoding]::UTF8.GetString($bytes)
    if ($detected.IndexOf([char]0xFFFD) -ge 0) {
        throw "项目文件不是有效的 UTF-8：$Path"
    }
    return $detected
}
function Write-ZdProjectText {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Text)
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($false))
}
function Get-ZdVersionFilePath {
    <#
        「我当前是几版」的**首选**来源：exe 同级的 ax-app-version.json
        （见 Services/AppVersionService.cs，它优先于程序集元数据）。
        所以版本号必须与 csproj 一起写掉：只改 csproj 的话，跑起来的程序自报的仍是这份旁挂文件的旧值。
        2026-11-10 实测到的实情：csproj 已经是 2.5.0，这份还停在 2.3.0。
    #>
    param([Parameter(Mandatory)][string]$Root)
    return (Join-Path $Root 'ax-app-version.json')
}
function Get-ZdVersionFileVersion {
    # 读不出 / 字段缺失 / JSON 坏了，一律当作「没有这个值」——
    # 它只是旁挂文件，不值得为它中断写版本；后面按目标值补齐即可。
    param([Parameter(Mandatory)][string]$Path)
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return '' }
    try {
        $json = [IO.File]::ReadAllText($Path, [Text.Encoding]::UTF8) | ConvertFrom-Json
        $property = $json.PSObject.Properties['Version']
        if ($null -eq $property -or $null -eq $property.Value) { return '' }
        return ([string]$property.Value).Trim()
    }
    catch { return '' }
}
function Write-ZdVersionFile {
    <#
        与 Package-App.ps1 写进程序目录的那份保持同一形状：字段名 Version、无 BOM、结尾换行。
        C# 侧按 "Version" 取值，两边形状不一致就等于没写（它会静默回退到程序集元数据）。
    #>
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Value)
    $json = @{ Version = $Value } | ConvertTo-Json
    [IO.File]::WriteAllBytes($Path, [Text.Encoding]::UTF8.GetBytes($json + "`n"))
}
function Get-ZdVersionProperty {
    param([Parameter(Mandatory)][string]$Text, [Parameter(Mandatory)][string]$Name)
    $match = [regex]::Match($Text, "<$Name>([^<]*)</$Name>")
    return $(if ($match.Success) { $match.Groups[1].Value.Trim() } else { '' })
}
function Set-ZdVersionProperty {
    param(
        [Parameter(Mandatory)][string]$Text,
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$Value
    )
    $pattern = "<$Name>[^<]*</$Name>"
    if ($Text -notmatch $pattern) {
        throw "项目文件里没有 <$Name> 属性，无法写入版本号。"
    }
    return [regex]::Replace($Text, $pattern, "<$Name>$Value</$Name>", 1)
}
function Compare-ZdVersionText {
    param([Parameter(Mandatory)][string]$Left, [Parameter(Mandatory)][string]$Right)
    $leftMatch = [regex]::Match($Left, $versionPattern)
    $rightMatch = [regex]::Match($Right, $versionPattern)
    $leftParts = @([int64]$leftMatch.Groups['major'].Value, [int64]$leftMatch.Groups['minor'].Value, [int64]$leftMatch.Groups['build'].Value)
    $rightParts = @([int64]$rightMatch.Groups['major'].Value, [int64]$rightMatch.Groups['minor'].Value, [int64]$rightMatch.Groups['build'].Value)
    for ($index = 0; $index -lt 3; $index++) {
        if ($leftParts[$index] -ne $rightParts[$index]) {
            return $leftParts[$index].CompareTo($rightParts[$index])
        }
    }
    $leftSuffix = [string]$leftMatch.Groups['suffix'].Value
    $rightSuffix = [string]$rightMatch.Groups['suffix'].Value
    if ([string]::IsNullOrEmpty($leftSuffix) -and ![string]::IsNullOrEmpty($rightSuffix)) { return 1 }
    if (![string]::IsNullOrEmpty($leftSuffix) -and [string]::IsNullOrEmpty($rightSuffix)) { return -1 }
    if ([string]::IsNullOrEmpty($leftSuffix)) { return 0 }
    return [string]::Compare($leftSuffix, $rightSuffix, [StringComparison]::OrdinalIgnoreCase)
}
$projectRoot = [IO.Path]::GetFullPath($ProjectRoot)
$projectPath = Get-ZdProjectPath -Root $projectRoot
$versionFilePath = Get-ZdVersionFilePath -Root $projectRoot
$requested = $Version.Trim()
Assert-ZdVersionText -Text $requested -Field '目标版本'
$requestedMatch = [regex]::Match($requested, $versionPattern)
$numeric = '{0}.{1}.{2}' -f $requestedMatch.Groups['major'].Value, $requestedMatch.Groups['minor'].Value, $requestedMatch.Groups['build'].Value
$text = Get-ZdProjectText -Path $projectPath
$currentVersion = Get-ZdVersionProperty -Text $text -Name 'Version'
$currentInformational = Get-ZdVersionProperty -Text $text -Name 'InformationalVersion'
$currentVersionFileVersion = Get-ZdVersionFileVersion -Path $versionFilePath

# 两处真相源各判各的，不再"csproj 相等就整体 return"：
#   · csproj 四个属性（编进程序集）—— 只许前进；
#   · ax-app-version.json（客户端读版本时的首选）—— 与目标不一致就补齐。
# 原先比对完 csproj 相等就 return，于是「csproj 已是 2.5.0、旁挂文件还停在 2.3.0」这种
# 状态永远修不回来（2026-11-10 实测就是这状态）。
$projectUpToDate = $false
if (![string]::IsNullOrWhiteSpace($currentVersion)) {
    Assert-ZdVersionText -Text $currentVersion -Field '当前 <Version>'
    $comparison = Compare-ZdVersionText -Left $requested -Right $currentVersion
    if ($comparison -lt 0 -and !$AllowDowngrade) {
        throw "新版本号必须不低于当前版本。当前：$currentVersion；要求：$requested。确实要回退请加 -AllowDowngrade。"
    }
    $projectUpToDate = ($comparison -eq 0) -and
        [string]::Equals($currentVersion, $requested, [StringComparison]::OrdinalIgnoreCase)
    if ($projectUpToDate) {
        Write-Host "项目文件已是 $currentVersion，四个版本属性不用改。" -ForegroundColor DarkGray
    }
}
$versionFileName = Split-Path -Leaf $versionFilePath
$versionFileUpToDate =
    [string]::Equals($currentVersionFileVersion, $requested, [StringComparison]::OrdinalIgnoreCase)
if ($projectUpToDate -and $versionFileUpToDate) {
    Write-Host "$versionFileName 已是 $requested。" -ForegroundColor DarkGray
    Write-Host '版本号已就位，没有需要改的东西。' -ForegroundColor DarkGray
    return
}

$updates = [ordered]@{
    Version              = $requested
    AssemblyVersion      = "$numeric.0"
    FileVersion          = "$numeric.0"
    InformationalVersion = $requested
}
if (!$projectUpToDate) {
    foreach ($name in $updates.Keys) {
        $text = Set-ZdVersionProperty -Text $text -Name $name -Value $updates[$name]
    }
    $before = "当前：Version=$currentVersion；InformationalVersion=$currentInformational"
    Write-Host $before -ForegroundColor DarkGray
    Write-Host ("写入：Version={0}；AssemblyVersion={1}；FileVersion={2}；InformationalVersion={3}" -f `
        $updates.Version, $updates.AssemblyVersion, $updates.FileVersion, $updates.InformationalVersion)
}
if ($versionFileUpToDate) {
    Write-Host "$versionFileName 已是 $requested，不用改。" -ForegroundColor DarkGray
}
else {
    Write-Host "$versionFileName：「$currentVersionFileVersion」→「$requested」" -ForegroundColor Yellow
}
if ($Preview) {
    Write-Host "Preview：未写入项目文件。" -ForegroundColor Yellow
    if (!$versionFileUpToDate) { Write-Host "Preview：未写入 $versionFileName。" -ForegroundColor Yellow }
    return
}
if (!$projectUpToDate) {
    Write-ZdProjectText -Path $projectPath -Text $text
    $verdict = Get-ZdProjectText -Path $projectPath
    foreach ($name in $updates.Keys) {
        $written = Get-ZdVersionProperty -Text $verdict -Name $name
        if (![string]::Equals($written, $updates[$name], [StringComparison]::Ordinal)) {
            throw "写入校验失败：<$name> 期望 $($updates[$name])，实际 $written。"
        }
    }
    if ($verdict -notmatch '<Product>[^<]*TFAC剧情箱-轮椅版</Product>') {
        throw "写入后 <Product> 产品名异常，疑似编码损坏。请用 git 还原 $projectPath。"
    }
    Write-Host "版本已写入：$projectPath" -ForegroundColor Green
}
if (!$versionFileUpToDate) {
    Write-ZdVersionFile -Path $versionFilePath -Value $requested
    $writtenVersion = Get-ZdVersionFileVersion -Path $versionFilePath
    if (![string]::Equals($writtenVersion, $requested, [StringComparison]::OrdinalIgnoreCase)) {
        throw "写入校验失败：$versionFileName 期望 $requested，实际「$writtenVersion」。"
    }
    Write-Host "$versionFileName 已写入：$requested（客户端读版本以它为准）" -ForegroundColor Green
}
