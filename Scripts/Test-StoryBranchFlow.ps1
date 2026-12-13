$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$servicePath = Join-Path $root 'Services\StoryBranchFlowService.cs'
$modelPath = Join-Path $root 'Models\StoryBranchFlowModels.cs'
if (!(Test-Path -LiteralPath $servicePath) -or !(Test-Path -LiteralPath $modelPath)) {
    throw 'Shared story branch-flow service is missing.'
}

$assemblyPath = Join-Path $root 'bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\TFAC剧情箱-轮椅版.dll'
if (Test-Path -LiteralPath $assemblyPath) {
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $assemblyPath))
    $serviceType = $assembly.GetType('GalExcleTools.Services.StoryBranchFlowService', $true)
    $documentType = $assembly.GetType('GalExcleTools.StoryDocument', $true)
    $rowType = $assembly.GetType('GalExcleTools.StoryRow', $true)
    $routeType = $assembly.GetType('GalExcleTools.StoryChoiceRoute', $true)
    $document = [Activator]::CreateInstance($documentType, $true)
    $rows = $documentType.GetProperty('Rows').GetValue($document)
    $sections = $documentType.GetProperty('RowSections').GetValue($document)
    $set = $rowType.GetMethod('Set')
    $created = @()
    foreach ($section in 1..5) {
        $row = [Activator]::CreateInstance($rowType, $true)
        [void]$set.Invoke($row, @('Name', $section.ToString()))
        [void]$set.Invoke($row, @('Tesxt', "Section $section first line"))
        [void]$set.Invoke($row, @('Custom', $(if ($section -eq 1) { 'M1-00-Choice1' } else { '' })))
        [void]$rows.Add($row)
        $sections.Add($section.ToString(), $section)
        $created += $row
    }

    $choices = $documentType.GetProperty('ChoiceNotes').GetValue($document).Choices
    $notes = [Collections.Generic.List[string]]::new()
    foreach ($text in @('A text', 'B text', 'C text', 'D text')) { [void]$notes.Add($text) }
    $choices.Add('M1-00-Choice1', $notes)
    $routes = $documentType.GetProperty('BranchRoutes').GetValue($document)
    [void]$routes.Add([Activator]::CreateInstance($routeType, @('M1-00-Choice1', 0, 'A', $created[1].StableId, $true)))
    [void]$routes.Add([Activator]::CreateInstance($routeType, @('M1-00-Choice1', 2, 'C', $created[2].StableId, $true)))
    [void]$documentType.GetProperty('CustomBranchSectionFirstRowIds').GetValue($document).Add($created[3].StableId)

    $flow = $serviceType.GetMethod('Build').Invoke($null, @($document))
    $bySection = @{}
    foreach ($sectionFlow in $flow.Sections) { $bySection[$sectionFlow.Section] = $sectionFlow }
    if ($flow.Sections.Count -ne 5 -or
        $bySection[1].Kind.ToString() -ne 'Choice' -or
        $bySection[1].Options.Count -ne 4 -or
        $bySection[1].Options[0].EffectiveTargetSection -ne 2 -or
        $bySection[1].Options[1].EffectiveTargetSection -ne 4 -or
        !$bySection[1].Options[1].UsesInferredCommon -or
        $bySection[1].Options[2].EffectiveTargetSection -ne 3 -or
        $bySection[2].DefaultTargetSection -ne 4 -or
        $bySection[3].DefaultTargetSection -ne 4 -or
        $bySection[4].Kind.ToString() -ne 'Custom' -or
        $bySection[5].Kind.ToString() -ne 'Terminal' -or
        $bySection[2].FirstSentencePreview -ne 'Section 2 first line') {
        throw 'Shared branch flow did not model choice, inferred common, custom, and terminal sections correctly.'
    }
}

# --- 共通线的推断口径（2026-12-13 定稿）---
#
# 这里必须分成**两个**值，别再合成一个：
#   ① 选项留空（进入共通线）→ 本节之后第一个不属于本组分支的小节
#   ② 支线走完的汇合点      → 分支块结束后的那一节
#
# 第五章 M5-21-Choice8 是两者分离的实例：本节 22（内部），分支落在 26/27，
# 选项共通线是 23，而支线走完该去 28。合成一个值时支线被指回 23，
# 第 28 节就成了没有任何入边的孤岛（同步报「WHK-M5-27 不可达」）。
$serviceSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'Services/StoryBranchFlowService.cs')
if ($serviceSource -notmatch '!explicitTargets\.Contains') {
    throw '选项共通线必须跳过本组的分支小节（!explicitTargets.Contains）。'
}
if ($serviceSource -notmatch 'var optionCommonSection') {
    throw '选项共通线要单独一个变量（optionCommonSection）。'
}
if ($serviceSource -notmatch 'var branchConvergenceSection') {
    throw '支线汇合点要单独一个变量（branchConvergenceSection），不能和选项共通线共用。'
}
if ($serviceSource -notmatch 'branchTargetToCommon\[branchSection\] = branchConvergenceSection') {
    throw '支线汇合点必须来自 branchConvergenceSection（分支块之后），不是选项共通线。'
}
if ($serviceSource -match 'branchTargetToCommon\[branchSection\] = optionCommonSection') {
    throw '不能把选项共通线当成支线汇合点：分支落在本节之后时会指回去，末尾小节就没有入边了。'
}

Write-Host 'Story branch-flow checks passed.'