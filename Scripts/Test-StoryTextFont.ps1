$ErrorActionPreference = 'Stop'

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

$csproj = Read-Source 'GalExcleTools.csproj'
$punctuation = Read-Source 'MainWindow.Story.Punctuation.cs'
$mainWindow = Read-Source 'MainWindow.xaml.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 随包字体文件必须在，并且跟着输出 / 发布走。
$fontPath = Join-Path $root 'Assets\Fonts\SarasaGothicSC-Semibold.ttf'
if (-not (Test-Path -LiteralPath $fontPath)) {
    Add-Issue '随包字体 Assets\Fonts\SarasaGothicSC-Semibold.ttf 不见了。'
}
if ($csproj -notmatch 'Assets\\Fonts\\SarasaGothicSC-Semibold\.ttf') {
    Add-Issue 'csproj 必须把随包字体列为 Content。'
}
if ($csproj -notmatch '<SubType>Font</SubType>') {
    Add-Issue '随包字体必须标 SubType=Font，避免被当成普通文件。'
}
if ($csproj -notmatch 'CopyToOutputDirectory') {
    Add-Issue '随包字体必须复制到输出目录，ms-appx 才能解析。'
}

# 2) 家族名用 typographic family（nameID 16）并带字重；候选要中英各一套，运行时量宽度挑能解析的。
if ($punctuation -notmatch 'StoryTextFontFamilyNames') {
    Add-Issue '字体家族名必须走候选列表，不能写死一套名字。'
}
if ($punctuation -notmatch '"Sarasa Gothic SC"') {
    Add-Issue '字体候选缺少 en-US typographic family（Sarasa Gothic SC）。'
}
if ($punctuation -notmatch '"更纱黑体 SC"') {
    Add-Issue '字体候选缺少 zh-CN typographic family（更纱黑体 SC）。'
}
if ($punctuation -notmatch 'FontWeights\.SemiBold') {
    Add-Issue '必须同时把 FontWeight 设成 SemiBold，否则控件按 Normal 要字重会退回默认字体。'
}
if ($punctuation -notmatch 'MeasureStoryTextWidth') {
    Add-Issue '必须用样例文字宽度自检字体是否真的解析成功。'
}
if ($punctuation -notmatch 'ms-appx:///Assets/Fonts/SarasaGothicSC-Semibold\.ttf') {
    Add-Issue '字体 URI 必须指向随包的 ttf。'
}
if ($punctuation -notmatch 'textBox\.FontFamily = resolution\.Family') {
    Add-Issue '正文 TextBox 必须真的设置 FontFamily。'
}

# 3) 字号入口必须顺手刷字体（切章 / 改设置都走一遍）。
if ($mainWindow -notmatch 'ApplyStoryTextFontFamily\(StoryTextTextBox\)') {
    Add-Issue 'ApplyStoryTextFontSizeToUi 必须调用 ApplyStoryTextFontFamily。'
}
if ($xaml -notmatch 'x:Name="StoryTextTextBox"') {
    Add-Issue '找不到正文 TextBox（StoryTextTextBox）。'
}

# 4) XAML 里不能再写字体 URI：XamlCompiler 会在编译期解析，失败时只报 MSB3073。
if ($xaml -match 'FontFamily="ms-appx:///Assets/Fonts') {
    Add-Issue '正文 TextBox 的字体不能在 XAML 里写 ms-appx URI，必须运行时设置。'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个正文字体检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story text font checks passed.'
