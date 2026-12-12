$ErrorActionPreference = 'Stop'

# 整页可见性只有一份清单（MainWindow.PageShell.cs）
#
# 起因：用户 2026-12-05「函数卡的返回栈没写好，出现页面重叠了，我是切到了别的分区出现的重叠」。
# 真因不是返回栈，是可见性被当成了导航状态：
#   · 每个 Show*Page 各抄一份 Collapsed 列表，全项目十二处；
#   · 函数详情、视频详情长期漏在这些列表外面，只是父级 AssetLibraryDetailPage
#     一般会被一起收起才没露馅；
#   · 可这个壳还会被源文件分区、章节卡页借走 —— 一借就叠在一起。
#
# 这个脚本钉住三件事，不构建：
#   1. 整页清单只在 MainWindow.PageShell.cs 里存在；
#   2. 别处不许直接写整页可见性，一律走 ShowShellPage；
#   3. 共享壳的三个入口都必须走 EnterAssetDetailShell()（进壳先把素材详情层归零）。

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Add-Issue([string]$message) {
    $issues.Add($message)
}

function Get-MethodBody([string]$source, [string]$signature) {
    $index = $source.IndexOf($signature, [StringComparison]::Ordinal)
    if ($index -lt 0) {
        return $null
    }

    $rest = $source.Substring($index + $signature.Length)
    # 下一个成员（4~8 空格缩进的 private/public/internal）就是本方法体的结尾。
    $next = [regex]::Match($rest, "\n\s{4,8}(?:private|public|internal)\s")
    if ($next.Success) {
        return $rest.Substring(0, $next.Index)
    }

    return $rest
}

$pageNames = @(
    'WorkbenchPage',
    'ProjectDetailPage',
    'StoryEditorPage',
    'AssetLibraryPage',
    'AssetLibraryDetailPage',
    'ProjectPackagePage',
    'CollaborationPage',
    'TextTableHost',
    'CreateAssetLibraryPage',
    'ProjectTextToolPage',
    'SyncPanel',
    'SettingsPage'
)

$pageShellName = 'MainWindow.PageShell.cs'
$pageShellPath = Join-Path $root $pageShellName
if (-not (Test-Path -LiteralPath $pageShellPath)) {
    Add-Issue "$pageShellName is missing — page visibility needs exactly one owner."
} else {
    $pageShell = Get-Content -Raw -Encoding UTF8 -LiteralPath $pageShellPath

    foreach ($name in $pageNames) {
        if ($pageShell -notmatch "\b$name\b") {
            Add-Issue "GetShellPages must list $name, otherwise switching away from it leaves it on screen."
        }
    }

    if ($pageShell -notmatch 'private void ShowShellPage\(FrameworkElement page, NavigationViewItem navItem\)') {
        Add-Issue 'ShowShellPage(FrameworkElement page, NavigationViewItem navItem) is the only allowed way to switch whole pages.'
    }

    $showBody = Get-MethodBody $pageShell 'private void ShowShellPage(FrameworkElement page, NavigationViewItem navItem)'
    if ($null -eq $showBody) {
        Add-Issue 'ShowShellPage(FrameworkElement page, NavigationViewItem navItem) was not found.'
    } else {
        if ($showBody -notmatch 'Visibility\.Visible[\s\S]*?Visibility\.Collapsed') {
            Add-Issue 'ShowShellPage must show the target page and collapse every other one.'
        }
        if ($showBody -notmatch 'SelectShellNavigationItem\(navItem\)') {
            Add-Issue 'ShowShellPage must move the left rail selection too — page and highlight are one switch.'
        }
    }

    $enterBody = Get-MethodBody $pageShell 'private void EnterAssetDetailShell(NavigationViewItem navItem)'
    if ($null -eq $enterBody) {
        Add-Issue 'EnterAssetDetailShell(NavigationViewItem navItem) was not found.'
    } else {
        if ($enterBody -notmatch 'ShowShellPage\(AssetLibraryDetailPage, navItem\)') {
            Add-Issue 'EnterAssetDetailShell must switch to the shared shell page.'
        }
        if ($enterBody -notmatch 'CollapseAssetDetailLayers\(\)') {
            Add-Issue 'EnterAssetDetailShell must collapse every asset detail layer (BGM / video / function / character / viewer / normalize).'
        }
    }
}

# 除了清单本身，任何文件都不许再直接写整页可见性。
$writePattern = '(?:' + ($pageNames -join '|') + ')\.Visibility\s*=[^=]'
foreach ($file in Get-ChildItem -LiteralPath $root -Filter 'MainWindow*.cs' -File) {
    if ($file.Name -eq $pageShellName) {
        continue
    }

    $text = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName
    $match = [regex]::Match($text, $writePattern)
    if ($match.Success) {
        $line = ($text.Substring(0, $match.Index) -split "`n").Count
        Add-Issue "$($file.Name):$line writes page visibility directly; go through ShowShellPage instead."
    }
}

# 共享壳的三个入口：素材库自己、章节卡页、源文件分区。
$entries = @(
    @{ File = 'MainWindow.Navigation.cs'; Signature = 'private void ShowAssetLibraryDetailPage(' },
    @{ File = 'MainWindow.ChapterBrowser.cs'; Signature = 'private void ShowChapterBrowser(' },
    @{ File = 'MainWindow.SourceFiles.cs'; Signature = 'private void ShowSourceFilesPage()' }
)

foreach ($entry in $entries) {
    $path = Join-Path $root $entry.File
    if (-not (Test-Path -LiteralPath $path)) {
        Add-Issue "Missing file: $($entry.File)"
        continue
    }

    $source = Get-Content -Raw -Encoding UTF8 -LiteralPath $path
    $body = Get-MethodBody $source $entry.Signature
    if ($null -eq $body) {
        Add-Issue "$($entry.Signature) was not found in $($entry.File)."
        continue
    }

    if ($body -notmatch 'EnterAssetDetailShell\(') {
        Add-Issue "$($entry.File) must enter the shared shell through EnterAssetDetailShell(<navItem>), otherwise asset detail layers overlap the next partition."
    }
}

# 每一次整页切换都必须带上"这一页属于哪个分区"——不带就编译不过，这里再兜一层文本检查，
# 防止有人用老的单参数写法绕过（2026-12-12：从素材库引用跳剧情，页面切了、左栏没切）。
foreach ($file in Get-ChildItem -LiteralPath $root -Filter 'MainWindow*.cs' -File) {
    if ($file.Name -eq $pageShellName) {
        continue
    }

    $text = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName
    $match = [regex]::Match($text, 'ShowShellPage\([A-Za-z0-9_]+\)')
    if ($match.Success) {
        $line = ($text.Substring(0, $match.Index) -split "`n").Count
        Add-Issue "$($file.Name):$line calls ShowShellPage without a nav item; the left rail would stay on the old partition."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Page shell checks passed.'
