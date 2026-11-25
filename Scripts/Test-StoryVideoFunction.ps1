$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Require-Pattern([string]$path, [string]$pattern, [string]$message) {
    if (-not (Test-Path -LiteralPath $path) -or
        (Get-Content -Raw -Encoding UTF8 -LiteralPath $path) -notmatch $pattern) {
        $issues.Add($message)
    }
}

# 「播放视频」函数（MedPlay_n，n = 视频分类顺序下标）在剧情编辑器里真的播出来：
#   预览区上层有一块视频层 + 独立播放器；换句/离开编辑器会收掉；点一下可提前关。
Require-Pattern `
    (Join-Path $root 'MainWindow.xaml') `
    'x:Name="StoryVideoOverlay"[\s\S]*?Tapped="StoryVideoOverlay_Tapped"[\s\S]*?x:Name="StoryVideoPlayerElement"' `
    'The story editor needs a video overlay element with a tap-to-dismiss handler.'

Require-Pattern `
    (Join-Path $root 'Services\StoryFunctionService.cs') `
    'TryParseVideoIndex[\s\S]*?Regex\.Escape\(prefix\)[\s\S]*?\(\?<index>' `
    'Video function parsing must use the function''s current indicator.'

Require-Pattern `
    (Join-Path $root 'Services\StoryFunctionService.Templates.cs') `
    'default-medplay[\s\S]*?video = function\.Indicator' `
    'The video indicator must come from the MedPlay function card (its code is editable).'

# 视频和特殊音效同一套：取值来自素材目录，函数卡不带分支表；取值弹窗按名字列视频。
Require-Pattern `
    (Join-Path $root 'Services\StoryFunctionService.Templates.cs') `
    'IsVideoFunctionTemplate[\s\S]*?default-medplay' `
    'The video function must be recognized by its stable template id.'

Require-Pattern `
    (Join-Path $root 'Services\StoryFunctionService.Catalog.cs') `
    'IsVideoFunctionTemplate[\s\S]*?Kind = FunctionKind\.AssetIndex[\s\S]*?Branches = \[\]' `
    'Video functions must normalize to asset-index values instead of stored branches.'

Require-Pattern `
    (Join-Path $root 'Services\Functions\FunctionTypeIds.cs') `
    'Video = "video"[\s\S]*?IsVideoFunctionTemplate' `
    'The video function type must be a first-class type id.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'ChooseStoryVideoIndexAsync[\s\S]*?VideoAssetService\.GetFilePaths[\s\S]*?BuildCardText' `
    'Choosing a video value must list the video category by name.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'IsVideoFunctionTemplate[\s\S]*?ChooseStoryVideoIndexAsync[\s\S]*?indicator' `
    'Adding a video function must produce <indicator>_<index> from the live list.'

# 视频换序会改下标：必须像特殊音效一样同步剧情里的 MedPlay_n。
Require-Pattern `
    (Join-Path $root 'Services\StoryAssetIndexSyncService.cs') `
    'SyncVideoIndexes[\s\S]*?TryParseVideoIndex[\s\S]*?\{indicator\}_\{newIndex\}' `
    'Video index sync must rewrite MedPlay values with the current indicator.'

Require-Pattern `
    (Join-Path $root 'MainWindow.AssetLibrary.Video.cs') `
    'ApplyVideoOrderAsync[\s\S]*?BuildPositionalAssetIndexRemap[\s\S]*?SyncStoryVideoIndexesWithProgressAsync' `
    'Reordering videos must sync story MedPlay indexes.'

Require-Pattern `
    (Join-Path $root 'Models\AssetLibraryModels.cs') `
    'string TransitionIndicator[\s\S]*?string VideoIndicator' `
    'Story function semantics must carry the video indicator.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Media.cs') `
    'PlayStoryVideoFunctionsAsync[\s\S]*?TryParseVideoIndex[\s\S]*?VideoAssetService\.GetFilePaths[\s\S]*?PlayStoryVideoAsync' `
    'Triggering a video function must resolve the video folder by index and play it.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Media.cs') `
    'EnsureStoryVideoPlayer[\s\S]*?StoryVideoPlayerElement\.SetMediaPlayer' `
    'The story video overlay must own its MediaPlayer instance.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Media.cs') `
    'ApplyCurrentStoryRowMediaAndFunctionAsync[\s\S]*?StopStoryVideoPlayback\(\)[\s\S]*?PlayStoryVideoFunctionsAsync' `
    'Switching rows must stop the previous video before a row can play a new one.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Media.cs') `
    'StopStoryEditorAudio[\s\S]*?StopStoryVideoPlayback' `
    'Leaving the story editor must stop story video playback.'

Require-Pattern `
    (Join-Path $root 'MainWindow.xaml.cs') `
    '_storyVideoPlayer\?\.Dispose' `
    'The story video player must be disposed with the window.'

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story video-function checks passed.'
