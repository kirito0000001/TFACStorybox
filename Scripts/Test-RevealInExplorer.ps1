$ErrorActionPreference = 'Stop'

# 「在资源管理器里定位 / 打开」的静态检查。
#
# 用户 2026-12-13：「素材详情页的『在资源管理器中打开』，能顺便选中素材吗？
# 现在只是单纯打开文件夹，还得找素材」。
#
# 两条口径：
#   1. 定位走 shell32 的 SHOpenFolderAndSelectItems（"在资源管理器中显示"的标准做法），
#      不再用 explorer.exe /select —— 那是命令行参数，对格式敏感、某些状态会被忽略成"只开文件夹"。
#   2. 详情页必须优先选中"正在看的那一个文件"（图片 / 立绘单层 / BGM / 视频 / 函数卡 JSON），
#      只有分类页、角色目录这种没有单个文件的层级才打开文件夹。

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

# 1) 服务层：标准接口 + 正确的调用方式（cidl = 0，结束时 ILFree）。
$service = Read-Source 'Services\ShellRevealService.cs'
foreach ($pattern in @('SHOpenFolderAndSelectItems', 'ILCreateFromPath', 'ILFree', 'TryRevealFile', 'TryOpenFolder')) {
    if ($service -notmatch [regex]::Escape($pattern)) {
        Add-Issue "ShellRevealService must use $pattern."
    }
}
if ($service -notmatch 'SHOpenFolderAndSelectItems\(pidl,\s*0,') {
    Add-Issue 'ShellRevealService must pass cidl = 0 (the PIDL itself is the item to select).'
}

# 2) 代码里不许再出现 explorer.exe /select。
foreach ($file in Get-ChildItem -LiteralPath $root -Filter '*.cs' -File) {
    $text = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName
    if ($text -match 'Arguments\s*=\s*\$?"/select' -or $text -match 'ProcessStartInfo\("explorer\.exe",\s*\$?"/select') {
        Add-Issue "$($file.Name) still calls explorer.exe /select; use ShellRevealService instead."
    }
}
foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root 'Controls') -Filter '*.cs' -File) {
    $text = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName
    if ($text -match 'Arguments\s*=\s*\$?"/select' -or $text -match 'ProcessStartInfo\("explorer\.exe",\s*\$?"/select') {
        Add-Issue "Controls/$($file.Name) still calls explorer.exe /select; use ShellRevealService instead."
    }
}

# 3) 素材详情：优先选中当前文件，再退回路径栏那个目录。
$browser = Read-Source 'MainWindow.AssetLibrary.Browser.cs'
if ($browser -notmatch 'private string\? ResolveExplorerRevealPath\(\)') {
    Add-Issue 'AssetBrowser must resolve the currently viewed file before falling back to the folder.'
}
if ($browser -notmatch 'if \(ResolveExplorerRevealPath\(\) is \{ \} revealPath\)') {
    Add-Issue 'The explorer button must try ResolveExplorerRevealPath first.'
}
foreach ($marker in @('_viewingBackgroundImagePath', '_viewingCharacterLayer', '_playingMusicPath', '_playingVideoPath', '_currentFunctionEntry')) {
    if ($browser -notmatch [regex]::Escape($marker)) {
        Add-Issue "ResolveExplorerRevealPath must cover $marker (each detail page has its own 'currently open file')."
    }
}
if ($browser -notmatch 'ShellRevealService\.TryRevealFile') {
    Add-Issue 'The asset explorer button must reveal through ShellRevealService.'
}

# 4) 函数卡详情：路径栏指向那张卡的 JSON（新函数还没落盘时退回目录）。
$functions = Read-Source 'MainWindow.AssetLibrary.Functions.cs'
if ($functions -notmatch 'GetFunctionFilePath\(_currentAssetLibrary, entry\)') {
    Add-Issue 'Function detail must point the path bar at the card JSON file.'
}
if ($functions -notmatch 'SetAssetLibraryPath\(StoryFunctionService\.GetFunctionFilePath\(_currentAssetLibrary, normalized\)\)') {
    Add-Issue 'Saving a function (new/rename) must refresh the path bar to the new JSON file name.'
}

# 5) 其它"在资源管理器里显示"的入口统一走同一个服务。
foreach ($entry in @(
    @{ File = 'MainWindow.SourceFiles.cs'; Method = 'private void RevealInExplorer' },
    @{ File = 'MainWindow.VoiceTool.cs'; Method = 'private void RevealProjectVoiceFile' },
    @{ File = 'MainWindow.PackageExport.cs'; Method = 'private void RevealPackageNodePath' },
    @{ File = 'Controls\SourceBrowserView.xaml.cs'; Method = 'private void RevealInExplorer' }
)) {
    $text = Read-Source $entry.File
    $index = $text.IndexOf($entry.Method, [StringComparison]::Ordinal)
    if ($index -lt 0) {
        Add-Issue "$($entry.Method) was not found in $($entry.File)."
        continue
    }

    $body = $text.Substring($index, [Math]::Min(2000, $text.Length - $index))
    if ($body -notmatch 'ShellRevealService\.') {
        Add-Issue "$($entry.File) must reveal through ShellRevealService (one implementation, one behavior)."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Reveal-in-explorer checks passed.'
