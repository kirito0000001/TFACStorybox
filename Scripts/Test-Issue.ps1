$ErrorActionPreference = 'Stop'

# 任务（P6 · Gitee Issue）
#
# 只做静态断言，不构建：
#   · Issue 列表/创建/评论接口存在，token 走参数不拼日志；
#   · 章节标记可写可读，章节卡尾行会带未关闭 Issue 数；
#   · 断网时创建失败会落草稿，草稿可重试；
#   · 本地缓存/草稿都在 .gitignore 里。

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

$provider = Read-Source 'Services/GiteeIssueProvider.cs'
$contract = Read-Source 'Services/IIssueProvider.cs'
$service = Read-Source 'Services/IssueService.cs'
$page = Read-Source 'MainWindow.Collaboration.cs'
$chapterCard = Read-Source 'MainWindow.Workbench.Chapters.cs'
$textToolCard = Read-Source 'MainWindow.ChapterBrowser.cs'
$models = Read-Source 'Models/IssueModels.cs'
$git = Read-Source 'Services/GitRepositoryService.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 接口与端点。
foreach ($method in @('ListOpenAsync', 'CreateAsync', 'CommentAsync')) {
    if (-not $contract.Contains($method)) {
        Add-Issue "IIssueProvider must declare $method."
    }
}
foreach ($token in @('/issues', '/comments', 'FormUrlEncodedContent', 'access_token', 'gitee.com/api/v5')) {
    if (-not $provider.Contains($token)) {
        Add-Issue "GiteeIssueProvider must implement $token."
    }
}
if ($provider -notmatch 'ReadOrThrowAsync') {
    Add-Issue 'GiteeIssueProvider must surface HTTP errors.'
}

# 2) 章节标记与缓存/草稿。
foreach ($token in @('IssueChapterMarker', 'OpenCounts', 'IssueDraft', 'SaveDraft', 'RemoveDraft', 'GetChapterBadgeText')) {
    if (-not $models.Contains($token) -and -not $service.Contains($token)) {
        Add-Issue "Issue models/service must provide $token."
    }
}

# 3) 页面入口。
foreach ($handler in @(
    'CollaborationRefreshIssueButton_Click',
    'CollaborationCreateIssueButton_Click',
    'CollaborationRetryIssueDraftButton_Click',
    'CommentIssueAsync',
    'UpdateIssueStatus',
    'BuildChapterCardStatusLine'
)) {
    if (-not $page.Contains($handler)) {
        Add-Issue "The collaboration page must implement $handler."
    }
}

# 4) XAML 控件。
foreach ($name in @(
    'CollaborationIssueStatus',
    'CollaborationIssueList',
    'CollaborationRefreshIssueButton',
    'CollaborationIssueChapterBox',
    'CollaborationIssueTitleBox',
    'CollaborationIssueBodyBox',
    'CollaborationCreateIssueButton',
    'CollaborationRetryIssueDraftButton'
)) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name."
    }
}

# 5) 章节卡角标：两处章节卡都要经过同一个尾行函数。
foreach ($pair in @(@($chapterCard, 'MainWindow.Workbench.Chapters.cs'), @($textToolCard, 'MainWindow.ChapterBrowser.cs'))) {
    if (-not $pair[0].Contains('BuildChapterCardStatusLine')) {
        Add-Issue "$($pair[1]) must append the issue badge through BuildChapterCardStatusLine."
    }
}

# 6) 本机工件不进仓库。
foreach ($pattern in @('Tools/.issue-cache.json', 'Tools/.issue-drafts.json')) {
    if (-not $git.Contains($pattern)) {
        Add-Issue "GitIgnoreContent must exclude $pattern."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Issue checks passed.'
