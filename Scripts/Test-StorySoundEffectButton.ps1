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

$xaml = Read-Source 'MainWindow.xaml'
$viewModel = Read-Source 'ViewModels\StoryEditorViewModel.cs'
$mainWindow = Read-Source 'MainWindow.xaml.cs'
$functions = Read-Source 'MainWindow.Story.Functions.cs'
$storyDialog = Read-Source 'Services\StoryDialogService.cs'

# 1) 「基础素材」里常驻一个「特殊音效」按钮。
if ($xaml -notmatch 'Content="特殊音效"[\s\S]{0,300}?Command="\{Binding ChangeSoundEffectCommand\}"') {
    Add-Issue '基础素材里必须有常驻的「特殊音效」按钮，并绑定 ChangeSoundEffectCommand。'
}

# 2) 命令：可执行条件与另外三个素材按钮一致，调试模式 / 空行时不可用。
if ($viewModel -notmatch 'ChangeSoundEffectCommand') {
    Add-Issue 'StoryEditorViewModel 必须提供 ChangeSoundEffectCommand。'
}
if ($viewModel -notmatch 'Func<Task> changeSoundEffect') {
    Add-Issue 'ConfigureCommands 必须接收 changeSoundEffect。'
}
if ($viewModel -notmatch 'ChangeSoundEffectCommand = new AsyncRelayCommand\(changeSoundEffect') {
    Add-Issue 'ChangeSoundEffectCommand 必须接到 changeSoundEffect。'
}
if ($viewModel -notmatch 'ChangeSoundEffectCommand\.NotifyCanExecuteChanged') {
    Add-Issue 'ChangeSoundEffectCommand 必须跟随行/调试状态刷新可执行性。'
}
if ($mainWindow -notmatch 'ChooseStorySoundEffectFunctionAsync') {
    Add-Issue '主窗口必须把 ChangeSoundEffectCommand 接到 ChooseStorySoundEffectFunctionAsync。'
}

# 3) 点按钮 → 带搜索的素材弹窗 → 只留一条函数（有就替换，没有就追加）。
if ($functions -notmatch 'ChooseStorySoundEffectFunctionAsync[\s\S]*?IsSoundEffectFunctionTemplate[\s\S]*?SelectAssetChoiceAsync\(\s*"特殊音效"') {
    Add-Issue '特殊音效按钮必须找内置音效函数，并打开带搜索的素材弹窗。'
}
if ($functions -notmatch 'ChooseStorySoundEffectFunctionAsync[\s\S]*?TryParseSoundEffectIndex[\s\S]*?existingIndex') {
    Add-Issue '必须先找出当前句已有的音效函数，才能替换而不是重复追加。'
}
if ($functions -notmatch 'values\[existingIndex\] = newValue') {
    Add-Issue '已有音效函数时必须就地替换值。'
}
if ($functions -notmatch 'values\.RemoveAt') {
    Add-Issue '旧数据里多条音效函数时必须删掉多余的，只留一条。'
}
if ($functions -notmatch 'CaptureStoryUndoState\("设置特殊音效"\)') {
    Add-Issue '设置特殊音效必须进入撤销栈。'
}
if ($functions -notmatch 'ApplyCurrentStoryRowMediaAndFunctionAsync\(\)') {
    Add-Issue '设置后必须刷新本句媒体，选中就试听得到。'
}

# 4) 弹窗必须是带搜索的那个。
if ($storyDialog -notmatch 'EnableSearch: true') {
    Add-Issue '素材弹窗必须保留搜索框（EnableSearch）。'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个特殊音效按钮检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story sound effect button checks passed.'
