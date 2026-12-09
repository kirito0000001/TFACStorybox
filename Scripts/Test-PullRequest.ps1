$ErrorActionPreference = 'Stop'

# 合并请求（P5 · Gitee）
#
# 只做静态断言，不构建：
#   · provider 接口有列表/创建/合并/评论；
#   · Gitee 实现用 v5 REST（pulls / merge / issue comments），token 放参数不拼日志；
#   · 页面有列表、创建、改动（文件级审阅）、合并；
#   · 本地 git 能建工作分支、能算两分支之间的文件差异。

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

$provider = Read-Source 'Services/GiteePullRequestProvider.cs'
$contract = Read-Source 'Services/IPullRequestProvider.cs'
$service = Read-Source 'Services/GitRepositoryService.cs'
$page = Read-Source 'MainWindow.Collaboration.cs'
$models = Read-Source 'Models/PullRequestModels.cs'
$xaml = Read-Source 'MainWindow.xaml'

# 1) 接口。
foreach ($method in @('ListAsync', 'CreateAsync', 'MergeAsync', 'CommentAsync', 'ParseRepository')) {
    if (-not $contract.Contains($method)) {
        Add-Issue "IPullRequestProvider must declare $method."
    }
}

# 2) Gitee 端点与请求方式。
foreach ($token in @(
    'gitee.com/api/v5',
    '/pulls',
    '/merge',
    '/issues/{number}/comments',
    'FormUrlEncodedContent',
    'access_token'
)) {
    if (-not $provider.Contains($token)) {
        Add-Issue "GiteePullRequestProvider must implement $token."
    }
}
if ($provider -notmatch 'ReadOrThrowAsync') {
    Add-Issue 'GiteePullRequestProvider must surface HTTP errors instead of silently succeeding.'
}

# 3) 本地分支与差异。
foreach ($token in @('CreateAndCheckoutBranch', 'GetChangesBetween', 'Commands.Checkout', 'Compare<TreeChanges>')) {
    if (-not $service.Contains($token)) {
        Add-Issue "GitRepositoryService must support PR through $token."
    }
}

# 4) 页面入口。
foreach ($handler in @(
    'CollaborationRefreshPullRequestButton_Click',
    'CollaborationCreatePullRequestButton_Click',
    'CollaborationCreateBranchButton_Click',
    'MergePullRequestAsync',
    'ShowPullRequestChangesAsync'
)) {
    if (-not $page.Contains($handler)) {
        Add-Issue "The collaboration page must implement $handler."
    }
}
if (-not $page.Contains('TryPreparePullRequest')) {
    Add-Issue 'The collaboration page must validate remote/token/owner-repo before PR calls.'
}

# 5) XAML 控件。
foreach ($name in @(
    'CollaborationPullRequestStatus',
    'CollaborationPullRequestList',
    'CollaborationRefreshPullRequestButton',
    'CollaborationPullRequestTitleBox',
    'CollaborationPullRequestBodyBox',
    'CollaborationWorkBranchBox',
    'CollaborationCreateBranchButton',
    'CollaborationCreatePullRequestButton'
)) {
    if (-not $xaml.Contains("x:Name=`"$name`"")) {
        Add-Issue "MainWindow.xaml must declare $name."
    }
}

# 6) 模型。
foreach ($record in @('PullRequestSummary', 'PullRequestCreateResult', 'PullRequestMergeResult', 'GitChangedFile')) {
    if (-not $models.Contains($record)) {
        Add-Issue "PullRequestModels must declare $record."
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Pull request checks passed.'
