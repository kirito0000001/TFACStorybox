$ErrorActionPreference = 'Stop'

# 分区一（项目概览）质量修补的静态检查（2026-12-21）：
#   · 公共弹窗样式/勾选列表编辑器迁入 ToolboxDialog，各样式有适用场景注释；
#   · 自动保存弹窗自由文本防抖 + 关窗前 flush；
#   · 损坏 JSON 备份/警告/防误覆盖；
#   · 项目包/素材增量包导入事务与回滚、英文代号迁移回滚；
#   · 完成度保存后刷新列表、LastEditedAt/LastOpenedAt 分离、旧文案与 README 漂移修正；
#   · 纯逻辑自测项目存在。
#
# 只做静态断言，不构建主程序。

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

$toolbox = Read-Source 'Controls/ToolboxDialog.cs'
$checklist = Read-Source 'Controls/ToolboxDialog.Checklist.cs'
$debouncer = Read-Source 'Controls/AutosaveDebouncer.cs'
$intro = Read-Source 'MainWindow.ProjectIntro.cs'
$credits = Read-Source 'MainWindow.ProjectCredits.cs'
$platform = Read-Source 'MainWindow.ProjectPlatform.cs'
$release = Read-Source 'MainWindow.ProjectRelease.cs'
$releaseDetails = Read-Source 'MainWindow.ProjectReleaseDetails.cs'
$completion = Read-Source 'MainWindow.ProjectCompletion.cs'
$workbench = Read-Source 'MainWindow.Workbench.cs'
$identity = Read-Source 'Services/ProjectIdentityMigrationService.cs'
$identityBackup = Read-Source 'Services/IdentityMigrationRollbackBackup.cs'
$import = Read-Source 'Services/ProjectPackageImportService.cs'
$assetPack = Read-Source 'Services/AssetPackService.cs'
$transaction = Read-Source 'Services/ImportFileTransaction.cs'
$recovery = Read-Source 'Services/ProjectDataRecoveryService.cs'
$introService = Read-Source 'Services/ProjectIntroService.cs'
$creditsService = Read-Source 'Services/ProjectCreditsService.cs'
$releaseService = Read-Source 'Services/ProjectReleaseService.cs'
$workspace = Read-Source 'Services/ProjectWorkspaceService.cs'
$ignoreRules = Read-Source 'Services/ExportIgnoreRules.cs'
$xaml = Read-Source 'MainWindow.xaml'
$readme = Read-Source 'README.md'

# 1) 公共弹窗组件：样式注释 + 勾选列表编辑器迁入。
if ($toolbox -notmatch 'internal static partial class ToolboxDialog') {
    Add-Issue 'ToolboxDialog must be a partial class so shared dialog styles can live in companion files.'
}
foreach ($token in @(
        'BuildAutoSaveStatusText', 'SetAutoSaveStatus', 'BuildWarningText', 'SetWarningText',
        'BuildField', 'BuildForm', 'BuildSection', 'BuildRow', 'BuildDivider', 'BuildSectionedForm')) {
    if ($toolbox -notmatch [regex]::Escape($token)) {
        Add-Issue "ToolboxDialog is missing shared dialog style helper $token."
    }
}
$scenarioHints = ([regex]::Matches($toolbox, '适用场景')).Count
if ($scenarioHints -lt 8) {
    Add-Issue "ToolboxDialog must document the applicable scenario for every style (found $scenarioHints hints)."
}
if ($checklist -notmatch 'internal sealed class ChecklistEditor') {
    Add-Issue 'ChecklistEditor must live in ToolboxDialog.Checklist.cs.'
}
if ($checklist -notmatch '适用场景') {
    Add-Issue 'ChecklistEditor must document its applicable scenario.'
}
if ($release -match 'class ProjectChecklistEditor') {
    Add-Issue 'The old project-local ProjectChecklistEditor must stay removed.'
}
if (([regex]::Matches($release, 'ToolboxDialog\.ChecklistEditor')).Count -lt 3) {
    Add-Issue 'Type/Languages/Rating dialogs must use the shared ToolboxDialog.ChecklistEditor.'
}
if ($platform -notmatch 'ToolboxDialog\.ChecklistEditor') {
    Add-Issue 'Platform dialog must use the shared ToolboxDialog.ChecklistEditor.'
}
foreach ($source in @(@('intro', $intro), @('credits', $credits), @('release', $release), @('platform', $platform))) {
    if ($source[1] -match '自动保存失败，详情见日志') {
        Add-Issue "$($source[0]) must use ToolboxDialog.SetAutoSaveStatus instead of hand-rolled autosave error text."
    }
}

# 2) 自动保存防抖：自由文本输入 + 关窗 flush。
foreach ($token in @('class AutosaveDebouncer', 'Schedule()', 'Flush()', 'CancelPending()')) {
    if ($debouncer -notmatch [regex]::Escape($token)) {
        Add-Issue "AutosaveDebouncer is missing $token."
    }
}
foreach ($source in @(@('intro', $intro), @('credits', $credits), @('release details', $releaseDetails))) {
    if ($source[1] -notmatch 'AutosaveDebouncer') {
        Add-Issue "$($source[0]) must use AutosaveDebouncer for free-text autosave."
    }
    if ($source[1] -notmatch 'debounce\.Flush\(\)') {
        Add-Issue "$($source[0]) must flush pending autosave before leaving the dialog."
    }
}
if (([regex]::Matches($intro, 'debounce\.Schedule\(\)')).Count -lt 3 -or
    ([regex]::Matches($credits, 'debounce\.Schedule\(\)')).Count -lt 3 -or
    ([regex]::Matches($releaseDetails, 'debounce\.Schedule\(\)')).Count -lt 5) {
    Add-Issue 'Not all free-text inputs in intro/credits/release dialogs route through debounce.Schedule().'
}

# 3) 损坏 JSON：备份、警告、防误覆盖。
foreach ($token in @('RecoveryBackups', 'corrupt-', 'File.Copy', 'warning')) {
    if ($recovery -notmatch [regex]::Escape($token)) {
        Add-Issue "ProjectDataRecoveryService is missing $token."
    }
}
foreach ($service in @(@('intro', $introService), @('credits', $creditsService), @('release', $releaseService))) {
    if ($service[1] -notmatch 'LastLoadWarning') {
        Add-Issue "$($service[0]) service must expose LastLoadWarning."
    }
    if ($service[1] -notmatch 'ProjectDataRecoveryService\.ReadJson') {
        Add-Issue "$($service[0]) service must read through ProjectDataRecoveryService."
    }
}
if (([regex]::Matches($workspace, 'ProjectDataRecoveryService\.ReadJson<ProjectMeta>')).Count -lt 2) {
    Add-Issue 'ReadProjectInfo and WriteProjectMeta must both back up corrupt project.meta.json before overwrite.'
}
if ($ignoreRules -notmatch '"RecoveryBackups"') {
    Add-Issue 'RecoveryBackups must be skipped when exporting project packages.'
}
if ($ignoreRules -notmatch '\.galexcle-import-rollback-') {
    Add-Issue 'Leftover import rollback folders must be skipped when exporting.'
}
foreach ($source in @(@('intro', $intro), @('credits', $credits), @('release', $release), @('release details', $releaseDetails))) {
    if ($source[1] -notmatch 'ToolboxDialog\.BuildWarningText') {
        Add-Issue "$($source[0]) dialog must show a persistent warning for corrupt input data."
    }
}
if ($workbench -notmatch 'ShowProjectDataLoadWarnings\(project\)') {
    Add-Issue 'ShowProjectDetailPage must surface corrupt project data warnings.'
}

# 4) 导入事务与回滚。
foreach ($token in @('class ImportFileTransaction', 'Rollback()', 'Commit()', 'RecycleBinUtility.DeleteFile', 'Added', 'Overwritten', 'Deleted')) {
    if ($transaction -notmatch [regex]::Escape($token)) {
        Add-Issue "ImportFileTransaction is missing $token."
    }
}
foreach ($source in @(@('project import', $import), @('asset pack import', $assetPack))) {
    if ($source[1] -notmatch 'new ImportFileTransaction') {
        Add-Issue "$($source[0]) must use ImportFileTransaction."
    }
    if ($source[1] -notmatch 'transaction\.Rollback\(\)') {
        Add-Issue "$($source[0]) must roll back on failure."
    }
    if ($source[1] -notmatch 'transaction\.Commit\(\)') {
        Add-Issue "$($source[0]) must commit after success."
    }
}
if ($import -match 'RecycleBinUtility\.DeleteFile\(') {
    Add-Issue 'ProjectPackageImportService must delete through the rollback transaction, not directly.'
}
$writeIdx = $import.IndexOf('transaction.WriteFile(file, targetFile')
$deleteIdx = $import.IndexOf('DeleteFilesOutsidePackage(projectPath')
$commitIdx = $import.IndexOf('transaction.Commit()')
if ($writeIdx -lt 0 -or $deleteIdx -lt 0 -or $commitIdx -lt 0 -or $writeIdx -gt $deleteIdx -or $commitIdx -lt $deleteIdx) {
    Add-Issue 'Import order must be: transactional writes -> scoped deletions -> commit.'
}

# 5) 英文代号迁移回滚。
foreach ($token in @('IdentityMigrationRollbackBackup', 'backup.Restore(moves', 'IdentityPathMove', 'moves.Add')) {
    if ($identity -notmatch [regex]::Escape($token)) {
        Add-Issue "ProjectIdentityMigrationService rollback is missing $token."
    }
}
foreach ($token in @('class IdentityMigrationRollbackBackup', 'Create(', 'Restore(', 'failed-Chapters')) {
    if ($identityBackup -notmatch [regex]::Escape($token)) {
        Add-Issue "IdentityMigrationRollbackBackup is missing $token."
    }
}

# 6) 完成度保存后刷新项目列表。
$updateCompletionIdx = $completion.IndexOf('UpdateProjectCompletion(_currentProject, updatedCompletion)')
$loadAfterCompletionIdx = if ($updateCompletionIdx -ge 0) { $completion.IndexOf('LoadProjects();', $updateCompletionIdx) } else { -1 }
if ($updateCompletionIdx -lt 0 -or $loadAfterCompletionIdx -lt 0) {
    Add-Issue 'Saving completion settings must reload the project list.'
}

# 7) LastOpenedAt / LastEditedAt 分离与文案修正。
if ((Read-Source 'Models/AppSettingsModels.cs') -notmatch 'LastOpenedAt' -or
    (Read-Source 'Models/CoreModels.cs') -notmatch 'LastOpenedAt') {
    Add-Issue 'ProjectMeta and ProjectInfo must carry LastOpenedAt separately from LastEditedAt.'
}
if ($workspace -notmatch 'TouchProjectLastOpenedAt' -or $workspace -notmatch 'LastActivityAt') {
    Add-Issue 'ProjectWorkspaceService must track LastOpenedAt and sort by last activity.'
}
if ($workbench -notmatch 'TouchProjectLastOpenedAt\(project\)' -or $workbench -notmatch '上次修改' -or $workbench -notmatch '上次打开') {
    Add-Issue 'Opening a project card must update LastOpenedAt and the tooltip must distinguish last modified vs last opened.'
}
if ($xaml -match '拷进项目 Tools 目录' -or $xaml -notmatch 'Assets/项目图标') {
    Add-Issue 'Header image tooltip must point to Assets/项目图标 (not the stale Tools path).'
}
if ($readme -notmatch '### 3\.3\.0' -or $readme -notmatch '当前版本：`3\.3\.0`') {
    Add-Issue 'README version section is stale (expected 3.3.0).'
}
foreach ($token in @('x:Name="ProjectSearchBox"', 'x:Name="ProjectSortBox"', 'TextChanged="ProjectSearchBox_TextChanged"', 'SelectionChanged="ProjectSortBox_SelectionChanged"')) {
    if ($xaml -notmatch [regex]::Escape($token)) {
        Add-Issue "Project list toolbar is missing $token."
    }
}
foreach ($token in @('ProjectSearchBox_TextChanged', 'ProjectSortBox_SelectionChanged', 'project.Code.Contains(query', 'sortMode')) {
    if ($workbench -notmatch [regex]::Escape($token)) {
        Add-Issue "Project list search/sort implementation is missing $token."
    }
}

# 8) 纯逻辑自测项目存在。
foreach ($file in @('Tests/LogicSelfTest/LogicSelfTest.csproj', 'Tests/LogicSelfTest/Program.cs')) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $file))) {
        Add-Issue "Missing pure-logic self-test file: $file"
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Project overview quality checks passed.'
