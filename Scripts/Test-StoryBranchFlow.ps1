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

# --- 共通线的推断口径（2026-12-12）---
#
# 共通线 = 本节之后**第一个不属于本组分支的小节**。
# 以前分两种情况，有显式分支时取"最后一个分支目标之后" —— 那要求分支紧跟在后面。
# 第五章 M5-21-Choice8 的分支在 25/26，中间隔着 22-24，旧规则把共通线推到 27，
# 结果 22 永远走不到（UE 里就成了 WHK-M5-27）。
$serviceSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'Services/StoryBranchFlowService.cs')
if ($serviceSource -match 'explicitTargets\[\^1\]') {
    throw '共通线又回去取"最后一个分支之后"了：分支不紧跟在后面时会跳过头。'
}
if ($serviceSource -notmatch '!explicitTargets\.Contains') {
    throw '共通线必须跳过本组的分支小节（!explicitTargets.Contains）。'
}

Write-Host 'Story branch-flow checks passed.'
