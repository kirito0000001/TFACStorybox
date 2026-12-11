$ErrorActionPreference = 'Stop'

# 文本语音页的「加载」路径（2026-12-11）
#
# 只做静态断言，不构建。用户报「语音块加载卡顿」之后，加载路径改成了：
#   进页立刻出占位 → 后台读全项目文档 → 指纹没变就复用 → 铺行分帧。
# 这个脚本守的就是这几条，防止以后有人图省事改回"一口气同步铺完"。
#
# 起因：用户 2026-12-11「下一个准备解决的问题首先是加载卡顿」。
# 实际项目：7 章 / 5.5 MB / 约 3800 行，其中一章 1008 行。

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

# 方法体断言：从访问修饰符行开始，截到下一个成员声明之前。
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

$textTool = 'MainWindow.Workbench.TextTool.cs'

# --- 1. 铺行必须分帧 ---------------------------------------------------------

Test-MethodPattern $textTool 'RefreshProjectTextToolPage' `
    'var renderGeneration = \+\+_projectTextRowRenderGeneration' `
    '重铺页面必须换一个铺行代号（旧批次靠它停手）。'

Test-MethodPattern $textTool 'RefreshProjectTextToolPage' `
    'RenderProjectTextRows\(rows, chapterRows\.Count, renderGeneration, 0\)' `
    '整表铺行必须交给 RenderProjectTextRows 分帧执行，不能在 Refresh 里一口气 for 完。'

Test-MethodPattern $textTool 'RenderProjectTextRows' `
    'generation != _projectTextRowRenderGeneration' `
    '分帧批次必须先核对代号：切章节 / 切本地化后旧批次要自己停。'

Test-MethodPattern $textTool 'RenderProjectTextRows' `
    'DispatcherQueue\.TryEnqueue' `
    '剩余行必须通过 DispatcherQueue 让出 UI 线程再排下一批。'

Test-MethodPattern $textTool 'RenderProjectTextRows' `
    'UpdateVoiceNormalizeButtonsState\(\)' `
    '「规整语音」按钮状态必须等最后一批铺完再判（半张表判断会判错）。'

Test-SourcePattern $textTool 'ProjectTextFirstBatchRows|ProjectTextNextBatchRows' `
    '首帧批次与后续批次必须是具名常量，方便调。'

Test-SourcePattern $textTool 'RenderRemainingProjectTextRows' `
    '队列排不进时必须有同步兜底，不能留半张表。'

# --- 2. 读盘必须离开 UI 线程 -------------------------------------------------

Test-SourcePattern $textTool 'private async void OpenProjectTextTool\(' `
    'OpenProjectTextTool 必须是 async：进页后要 await 后台读取。'

Test-MethodPattern $textTool 'OpenProjectTextTool' `
    'ShowProjectTextToolLoadingState\(\)' `
    '进页必须先摆「正在读取」占位，不能对着白屏等数据。'

Test-MethodPattern $textTool 'OpenProjectTextTool' `
    'await LoadProjectTextRowsForToolAsync\(\)' `
    '进页必须走后台读取，不能同步读全项目文档。'

Test-MethodPattern $textTool 'LoadProjectTextRowsForToolAsync' `
    'Task\.Run' `
    '逐章读 story.document.json 必须在后台线程做。'

Test-MethodPattern $textTool 'LoadProjectTextRowsForToolAsync' `
    'ShowFloatingTip' `
    '读取失败要给用户看得见的提示，不能只写日志。'

Test-MethodPattern $textTool 'RefreshProjectTextToolPage' `
    '_projectTextToolLoading = false' `
    '开始铺行时必须结束加载态，否则跨页定位会一直等。'

Test-MethodPattern $textTool 'TryLocatePendingVoiceRow' `
    '_projectTextToolLoading' `
    '数据还没回来时，定位意图必须保留（不能被当成"这一行不存在"清掉）。'

# --- 3. 指纹复用：文档没变过就别重读 -----------------------------------------

Test-SourcePattern $textTool '_projectTextRowsFingerprint' `
    '缺了 _projectTextRowsFingerprint：反复进同一页会每次都重读全项目。'

Test-MethodPattern $textTool 'BuildProjectTextRowsFingerprint' `
    'LastWriteTimeUtc' `
    '指纹必须包含文档最后写入时间，否则改了文本也判不出来。'

Test-MethodPattern $textTool 'BuildProjectTextRowsFingerprint' `
    '\.Length' `
    '指纹必须包含文档长度（同一秒内两次保存也能区分）。'

Test-MethodPattern $textTool 'LoadProjectTextRowsForToolAsync' `
    '_projectTextRowsFingerprint == BuildProjectTextRowsFingerprint' `
    '读盘前必须比对指纹，相同就直接复用内存里的行。'

Test-MethodPattern $textTool 'LoadProjectTextRowsForToolAsync' `
    '_projectTextRowsFingerprint = null' `
    '读取失败必须把指纹置空，否则会一直复用坏数据。'

Test-MethodPattern $textTool 'ReloadProjectTextRowsForChapter' `
    '_projectTextRowsFingerprint =' `
    '只重载一章之后必须重算指纹，否则从剧情编辑器跳过来会白读全项目。'

# --- 4. 角色目录按页面会话缓存 -----------------------------------------------

Test-SourcePattern $textTool '_speakerDirectoryCache' `
    '缺了角色目录缓存：每次切章节都会重新扫角色文件夹。'

Test-MethodPattern $textTool 'BuildSpeakerDirectory' `
    '_speakerDirectoryCache is \{ \} cached' `
    '角色目录必须优先走缓存。'

Test-MethodPattern $textTool 'OpenProjectTextTool' `
    '_speakerDirectoryCache = null' `
    '进页必须清角色目录缓存（用户可能刚改过角色颜色）。'

Test-MethodPattern $textTool 'ReloadProjectTextToolButton_Click' `
    '_speakerDirectoryCache = null' `
    '「重新加载」必须把角色目录缓存一起作废。'

# --- 5. 每行少建临时对象 -----------------------------------------------------

Test-SourcePattern $textTool '_voiceRowTransparentHitBrush' `
    '透明命中画刷必须共享，不能每行 new。'

Test-SourcePattern $textTool '_voiceProgressTrackBrush' `
    '播放进度条白条画刷必须共享。'

Test-SourcePattern $textTool '_voiceSelectOverlayBrush' `
    '批量选择渐变条必须共享。'

Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' `
    'EnsureVoiceRowMenu' `
    '右键菜单必须延迟创建（七项菜单 × 上千行不值得全建）。'

Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' `
    'PointerEntered' `
    '右键菜单要有悬停预热，否则右键那一刻现建菜单可能来不及弹。'

Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' `
    'grid\.Background = _voiceRowTransparentHitBrush' `
    '行的透明命中背景必须用共享画刷。'

Test-MethodPattern $textTool 'CreateProjectTextVoiceTableRow' `
    'VoiceFileExistsCached\(value\)' `
    '建行时的存在性判断必须走缓存（同一路径一屏内会问好几次）。'

Test-MethodPattern $textTool 'ApplyVoiceRowFilter' `
    'VoiceFileExistsCached' `
    '筛选时的存在性判断必须走缓存。'

Test-MethodPattern $textTool 'ResolveSpeakerBrush' `
    '_speakerBrushCache' `
    '说话人颜色画刷必须按说话人缓存，不能每行 new 一只同色画刷。'

Test-MethodPattern $textTool 'RefreshProjectTextToolPage' `
    '_voiceFileExistenceCache\.Clear\(\)' `
    '存在性缓存必须每次重铺清空（两次重铺之间文件可能被换掉）。'

# --- 6. 不许回退的旧写法 -----------------------------------------------------

$textToolSource = Read-Source $textTool
if ($textToolSource -ne '') {
    # 原来每行 new 一只透明画刷（0,0,0,0）；现在必须用共享字段。
    $transparentNew = [regex]::Matches(
        $textToolSource,
        'new SolidColorBrush\(Windows\.UI\.Color\.FromArgb\(0, 0, 0, 0\)\)')
    if ($transparentNew.Count -gt 0) {
        Add-Issue '不允许再每行 new 透明命中画刷（用 _voiceRowTransparentHitBrush）。'
    }

    # 原来每行 new 一只渐变画刷；现在必须用共享字段。
    if ($textToolSource -match 'Background = new LinearGradientBrush') {
        Add-Issue '不允许再每行 new 选择遮罩的渐变画刷（用 _voiceSelectOverlayBrush）。'
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个语音页加载检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Text voice loading checks passed.'
