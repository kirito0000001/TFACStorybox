$ErrorActionPreference = 'Stop'

# 左栏门禁（项目自包含改造 · 第 4 步）
#
# 只做静态断言，不构建：
#   · 「需要项目才能进」的项必须在模块清单里标出来，且左栏 XAML 真的有这一项
#   · 没选项目时必须**禁用**，不是点了再弹回来
#   · 门禁只有一处实现，导航处理器不许自己写一套判断
#
# 起因：用户 2026-11-30「没有选择项目的话，会直接无法进入后面的」。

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

$modules = Read-Source 'Models\ToolboxModuleModels.cs'
$catalog = Read-Source 'ViewModels\ApplicationViewModel.cs'
$gate = Read-Source 'MainWindow.NavigationGate.cs'
$shell = Read-Source 'MainWindow.Settings.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 模块清单必须表达「要项目」这件事。
if ($modules -notmatch 'RequiresProject') {
    Add-Issue 'ToolboxModuleDefinition must carry RequiresProject so the gate has one source of truth.'
}
if ($modules -notmatch 'ToolboxModuleGroup') {
    Add-Issue 'ToolboxModuleDefinition must carry a navigation Group.'
}

# 2) 左栏八项齐全（项目概览 / 素材 / 剧情 / 语音 / 本地化 / 同步 / 工具箱 / 设置）。
foreach ($tag in @('Workbench', 'Assets', 'Story', 'Voice', 'Localization', 'UnrealSync', 'Toolbox', 'Settings')) {
    if ($catalog -notmatch "`"$tag`"") {
        Add-Issue "ApplicationViewModel module catalog is missing the '$tag' entry."
    }
}

# 3) 不需要项目的三项必须写死为 false，其余默认为 true。
foreach ($key in @('Workbench', 'Toolbox', 'Settings')) {
    $pattern = "ToolboxModuleKey\.$key,[\s\S]{0,400}?RequiresProject = false"
    if ($catalog -notmatch $pattern) {
        Add-Issue "Module '$key' must set RequiresProject = false (it must stay reachable without a project)."
    }
}

# 4) 左栏 XAML 里真的有这些项。
foreach ($name in @('WorkbenchNavItem', 'AssetLibraryNavItem', 'StoryNavItem', 'VoiceNavItem', 'LocalizationNavItem', 'UnrealSyncNavItem', 'ToolboxNavItem', 'GlobalSettingsNavItem')) {
    if ($xaml -notmatch "x:Name=`"$name`"") {
        Add-Issue "MainWindow.xaml is missing navigation item $name."
    }
}

# 5) 门禁必须是「禁用」，不许是「点了再弹回来」。
if ($gate -notmatch 'item\.IsEnabled = enabled') {
    Add-Issue 'Navigation gate must disable items (IsEnabled), not merely refuse on click.'
}
if ($gate -notmatch '先选择一个项目') {
    Add-Issue 'Disabled navigation items must explain why (tooltip).'
}
if ($gate -notmatch 'UpdateNavigationAvailability') {
    Add-Issue 'Navigation gate must expose UpdateNavigationAvailability as the single refresh point.'
}

# 6) 门禁只有一处实现：导航处理器要么调 CanEnterModule，要么不碰启用状态。
if ($shell -notmatch 'CanEnterModule') {
    Add-Issue 'Shell navigation must consult CanEnterModule instead of accepting every click.'
}
if ($shell -match '\.IsEnabled\s*=') {
    Add-Issue 'Shell navigation must not set IsEnabled directly; that belongs to the navigation gate.'
}

# 7) 选项目 / 回列表两处必须翻标志。
$workbench = Read-Source 'MainWindow.Workbench.cs'
$navigation = Read-Source 'MainWindow.Navigation.cs'
if ($workbench -notmatch 'SetNavigationHasProject\(true\)') {
    Add-Issue 'Opening a project must unlock the navigation (SetNavigationHasProject(true)).'
}
# 门禁按「有没有项目」决定，不按「是不是在列表页」。
#
# 2026-11-30 用户报：点分区1 会跑回项目列表，选中的项目像丢了、还得再点一次。
# 根因就是这里原来无条件 SetNavigationHasProject(false)。
if ($navigation -notmatch 'SetNavigationHasProject\(\s*\r?\n?\s*_currentProject is not null') {
    Add-Issue 'The gate must follow whether a project is selected, not whether the list page is shown (see user report 2026-11-30).'
}
if ($navigation -match 'ResetCreateProjectForm\(\);\s*\r?\n\s*_currentAssetLibrary = null;\s*\r?\n\s*SetNavigationHasProject\(false\);') {
    Add-Issue 'Showing the project list must not unconditionally lock the navigation.'
}

# 8) 被拦下时要把选中项拨回去，否则左栏状态和正文对不上。
if ($gate -notmatch 'RestoreShellSelectionToCurrent') {
    Add-Issue 'Gate must restore the shell selection when a navigation is refused.'
}

# 9) 登记必须在启动时发生。
if ($gate -notmatch 'RegisterNavigationItems') {
    Add-Issue 'Navigation items must be registered by tag.'
}

# 10) 左栏的 SymbolIcon 图标名必须真的存在于 Symbol 枚举里。
#
# 【这条是踩出来的】2026-11-30 第 4 步给「剧情」写了 Symbol="ReadingList"，
# 枚举里没有这个值 —— XamlCompiler 报 WMC0055 后**退出码 1 但不打印原因**，
# dotnet build 只给一句 MSB3073「已退出，代码为 1」，完全看不出是哪个图标。
# 花了不少时间才用 MSBuild 定位到。所以在这里静态挡掉。
$validSymbols = @(
    'Accept','Account','Add','AddFriend','Admin','AlignCenter','AlignLeft','AlignRight',
    'AllApps','Attach','AttachCamera','Audio','Back','BackToWindow','BlockContact',
    'Bold','Bookmarks','BrowsePhotos','Bullets','Calendar','CalendarDay','CalendarReply',
    'CalendarWeek','Camera','Cancel','Caption','CellPhone','Character','Clear','ClearSelection',
    'Clock','ClosePane','Cloud','CloudDownload','Comment','Contact','Contact2','ContactInfo',
    'ContactPresence','Copy','Crop','Cut','Delete','Directions','DisableUpdates','DisconnectDrive',
    'Dislike','DockBottom','DockLeft','DockRight','Document','Download','Edit','Emoji','Emoji2',
    'Favorite','Filter','Find','Flag','Folder','Font','FontColor','FontDecrease','FontIncrease',
    'FontSize','Forward','FourBars','FullScreen','Globe','Go','GoToStart','GoToToday','HangUp',
    'Help','HideBcc','Highlight','Home','Import','ImportAll','Important','Italic','Keyboard',
    'LeaveChat','Library','Like','LikeDislike','Link','List','Mail','MailFilled','MailForward',
    'MailReply','MailReplyAll','Manage','Map','MapDrive','MapPin','Memo','Message','Microphone',
    'More','MoveToFolder','MusicInfo','Mute','NewFolder','NewWindow','Next','OpenFile',
    'OpenLocal','OpenPane','OpenWith','Orientation','OtherUser','Page','Page2','Paste','Pause',
    'People','Permissions','Phone','Pictures','Pin','Play','PostUpdate','Preview','PreviewLink',
    'Previous','Print','Priority','ProtectedDocument','ProtectDocument','Quotes','Read','Redo',
    'Refresh','Remote','Remove','Rename','Repair','RepeatAll','RepeatOne','ReportHacked',
    'ReShare','Repair','Rotate','RotateCamera','Save','SaveLocal','Scan','SelectAll','Send',
    'SetLockScreen','SetTile','Setting','Share','Shop','ShowBcc','ShowResults','Shuffle',
    'SlideShow','SolidStar','Sort','Stop','StopSlideShow','Street','Switch','SwitchApps',
    'Sync','SyncFolder','Tag','Target','ThreeBars','TouchPointer','Trim','TwoBars','TwoPage',
    'Underline','Undo','UnFavorite','UnPin','UnSyncFolder','Up','Upload','Video','View',
    'ViewAll','Volume','WebCam','World','ZeroBars','Zoom','ZoomIn','ZoomOut'
)
$iconMatches = [regex]::Matches($xaml, '<SymbolIcon\s+Symbol="([^"]+)"')
foreach ($match in $iconMatches) {
    $symbolName = $match.Groups[1].Value
    if ($validSymbols -notcontains $symbolName) {
        Add-Issue "MainWindow.xaml uses Symbol=`"$symbolName`" which is not in the WinUI Symbol enum (WMC0055 kills the XAML compiler silently)."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Navigation gate checks passed.'
