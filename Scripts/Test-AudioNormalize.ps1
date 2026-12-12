$ErrorActionPreference = 'Stop'

# 工具箱 → 音频规整（2026-12-12）
#
# 只做静态断言，不构建。
#
# 用户口径：只做「音频规整」这一个工具 —— 按项目音频规范测量（LUFS / 真峰值 / LRA）
# 并规整任意音频；不依赖项目、章节、语音映射。口径分语音 / BGM（有/无滑块）/
# 音效（剧情/系统）/ 自定义；音效按真峰值定标，不看 LUFS。
#
# 这个脚本守的是：页面入口接线、口径目录、音效的峰值规整链、统一格式与备份。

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

function Test-SourcePattern(
    [string]$file,
    [string]$pattern,
    [string]$description) {
    $source = Read-Source $file
    if ($source -eq '') {
        return
    }

    if ($source -notmatch $pattern) {
        Add-Issue $description
    }
}

function Test-MethodPattern(
    [string]$file,
    [string]$methodName,
    [string]$pattern,
    [string]$description) {
    $source = Read-Source $file
    if ($source -eq '') {
        return
    }

    $methodPattern = '(?ms)^\s*(?:public|private|internal|protected)[^\r\n]*\b' +
        [regex]::Escape($methodName) + '(?:<[^>]+>)?\s*\(.*?(?=^\s*(?:public|private|internal|protected)\s+|\z)'
    $match = [regex]::Match($source, $methodPattern)
    if (-not $match.Success) {
        Add-Issue "$description（找不到方法 $methodName）"
        return
    }

    if ($match.Value -notmatch $pattern) {
        Add-Issue $description
    }
}

$pageXaml = 'Controls/AudioNormalizePage.xaml'
$pageCode = 'Controls/AudioNormalizePage.xaml.cs'
$service = 'Services/Audio/AudioNormalizeService.cs'
$ffmpegArgs = 'Services/Audio/AudioFfmpegArguments.cs'
$processor = 'Services/Audio/VoiceBatchProcessor.cs'
$hostFile = 'MainWindow.AudioTool.cs'

# --- 1. 页面与入口 ----------------------------------------------------------

Test-SourcePattern 'MainWindow.xaml' 'x:Name="AudioNormalizePage"' `
    '主窗口里必须注册 AudioNormalizePage（shell 页集合也要有）。'
Test-SourcePattern 'MainWindow.PageShell.cs' 'AudioNormalizePage' `
    'AudioNormalizePage 必须进 GetShellPages()：否则切页时别的页面收不干净。'
Test-MethodPattern $hostFile 'ShowAudioToolPage' 'ShowShellPage\(AudioNormalizePage, ToolboxNavItem\)' `
    '工具箱入口必须切到音频规整页，并同步左栏选中项。'
Test-MethodPattern $hostFile 'ShowAudioToolPage' 'ResolveFfmpegPathAsync' `
    '页面要用宿主的 ffmpeg 定位（含"找不到就弹设置提示"）。'
Test-MethodPattern 'MainWindow.Settings.cs' 'ShellNavigation_SelectionChanged' 'ShowAudioToolPage' `
    '左栏「工具箱」必须打开音频规整（不能还是占位提示）。'

# --- 2. 页面结构 ------------------------------------------------------------

Test-SourcePattern $pageXaml 'x:Name="DropZone"' `
    '页面必须有拖放区（音频文件/文件夹拖进来）。'
Test-SourcePattern $pageXaml 'x:Name="ProfileColumnLeft"' `
    '页面必须有口径选择（代码按目录生成单选，两列排）。'
Test-SourcePattern $pageXaml 'x:Name="ToolList"' `
    '工具箱必须有左侧工具清单（参考隔壁工具集的版式）。'
Test-SourcePattern $pageXaml 'x:Name="ResultList"' `
    '页面必须有结果表（文件名 / 时长 / LUFS / dBTP / LRA / 判定）。'
Test-SourcePattern $pageXaml 'Click="CheckButton_Click"' `
    '页面必须有「检查」按钮。'
Test-SourcePattern $pageXaml 'Click="NormalizeButton_Click"' `
    '页面必须有「规整」按钮。'
Test-SourcePattern $pageXaml 'Click="ForceNormalizeButton_Click"' `
    '页面必须有「全部重规整」按钮。'
Test-SourcePattern $pageCode 'AllowDrop|DropZone_Drop' `
    '拖放必须真的接进文件收集流程。'
Test-SourcePattern $pageCode '_AudioNormalizeBackups' `
    '收集文件时要跳过 _AudioNormalizeBackups（否则第二次进来会把自己的备份也当素材）。'

# --- 3. 口径目录 ------------------------------------------------------------

Test-SourcePattern $service 'AudioNormalizeProfile' `
    '缺 AudioNormalizeProfile：口径要能分语音 / BGM / 音效 / 自定义。'
foreach ($needle in @('Voice', 'BgmWithSlider', 'BgmWithoutSlider', 'SeStory', 'SeSystem')) {
    Test-SourcePattern $service $needle `
        "口径目录缺 $needle（按项目音频规范应有这一档）。"
}
Test-SourcePattern $service 'PeakOnly' `
    '口径必须能标记「只看峰值」（音效用）。'
Test-MethodPattern $service 'Judge' 'PeakOnly' `
    '音效判定必须走峰值分支（不看 LUFS）。'
Test-SourcePattern $service 'public static AudioNormalizeProfile Custom\(' `
    '必须有自定义口径（目标 LUFS / 容差 / 峰值）。'

# --- 4. 音效峰值规整链 ------------------------------------------------------

Test-SourcePattern $ffmpegArgs 'BuildPeakWritePass' `
    '缺 BuildPeakWritePass：音效按真峰值归一（不是 loudnorm）。'
Test-MethodPattern $ffmpegArgs 'BuildPeakWritePass' 'alimiter=limit=' `
    '峰值规整必须挂限幅器（目标峰值之上兜底）。'
Test-SourcePattern $processor 'NormalizePeakAsync' `
    '缺 VoiceBatchProcessor.NormalizePeakAsync：音效批量规整要复用同一套执行器。'
Test-MethodPattern $processor 'NormalizePeakAsync' 'RunWorkersAsync' `
    '峰值规整必须复用现有的并行执行与进度编排。'

# --- 5. 统一格式与备份 ------------------------------------------------------

Test-MethodPattern $service 'PrepareInputsAsync' 'IsCanonicalWav' `
    '统一格式必须先判断"是不是已经统一规格"。'
Test-MethodPattern $service 'PrepareInputsAsync' 'VoiceAudioFormat\.Convert' `
    '统一格式要复用 VoiceAudioFormat.Convert（ffmpeg 转 wav/48k/16bit）。'
Test-MethodPattern $service 'BackupFiles' '_AudioNormalizeBackups' `
    '规整前必须能备份到源目录 _AudioNormalizeBackups。'
Test-MethodPattern $pageCode 'RunNormalizeAsync' 'BackupFiles' `
    '页面在规整前必须真的调备份（没有回退点不动手）。'

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个音频规整检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Audio normalize checks passed.'
