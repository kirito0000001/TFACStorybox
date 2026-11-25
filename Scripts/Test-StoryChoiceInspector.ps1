$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Require-Pattern([string]$path, [string]$pattern, [string]$message) {
    if (-not (Test-Path -LiteralPath $path) -or
        (Get-Content -Raw -Encoding UTF8 -LiteralPath $path) -notmatch $pattern) {
        $issues.Add($message)
    }
}

# 「本句」面板里「函数」下面那一组「选项」：
#   有选项才出现；一行 = 一个分支（左=选项字母，右=选项文字），点一行去改那一组。
Require-Pattern `
    (Join-Path $root 'Models\StoryModels.cs') `
    'StoryChoiceInspectorItem\([\s\S]*?ChoiceValue[\s\S]*?Label[\s\S]*?Display[\s\S]*?Tip\)' `
    'A choice row must carry its owning Choice value plus the label/value/tip shown by the row button.'

# 选项文字在 ChoiceNotes、去向在 BranchRoutes —— 两边对齐的那份口径只能在 Service 里有一份。
Require-Pattern `
    (Join-Path $root 'Services\StoryBranchService.cs') `
    'GetOptionsForChoices[\s\S]*?ChoiceNotes\.Choices\.TryGetValue[\s\S]*?BranchRoutes[\s\S]*?GetOptionKey' `
    'Choice rows must be derived from choice notes plus branch routes inside the branch service.'

Require-Pattern `
    (Join-Path $root 'Services\StoryBranchService.cs') `
    'GetOptionsForChoices[\s\S]*?进入共通线[\s\S]*?ResolveSectionDisplayText' `
    'A choice without a target must read as the common route, with a real section name otherwise.'

Require-Pattern `
    (Join-Path $root 'Services\StoryRowInspectorService.cs') `
    'IReadOnlyList<StoryChoiceInspectorItem> ChoiceItems' `
    'The inspector snapshot must expose the choice rows.'

Require-Pattern `
    (Join-Path $root 'Services\StoryRowInspectorService.cs') `
    'StoryBranchService\.GetOptionsForChoices\(document, choiceValues\)' `
    'The inspector must fill choice rows through the branch service, not by re-deriving them in the window.'

Require-Pattern `
    (Join-Path $root 'ViewModels\StoryEditorViewModel.cs') `
    'CurrentChoiceItems[\s\S]*?CurrentChoiceCountText[\s\S]*?HasCurrentChoiceItems' `
    'The editor view model must expose choice rows, their count and the section visibility flag.'

Require-Pattern `
    (Join-Path $root 'ViewModels\StoryEditorViewModel.cs') `
    'SetCurrentChoiceItems[\s\S]*?CurrentChoiceItems\.Clear\(\)[\s\S]*?HasCurrentChoiceItems = values\.Count > 0' `
    'Setting choice rows must drive the whole group''s visibility from the row count.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'SetCurrentChoiceItems\(snapshot\.ChoiceItems\)' `
    'Loading a row must push the choice rows into the view model.'

Require-Pattern `
    (Join-Path $root 'MainWindow.xaml') `
    'Text="选项"[\s\S]*?ItemsSource="\{Binding CurrentChoiceItems\}"[\s\S]*?Click="StoryChoiceRow_Click"' `
    'The 本句 panel must show an 「选项」 section under 「函数」 with one row button per option.'

Require-Pattern `
    (Join-Path $root 'MainWindow.xaml') `
    'Visibility="\{Binding HasCurrentChoiceItems[\s\S]*?Text="选项"' `
    'The 「选项」 section must only appear when the row actually triggers choices.'

# 点一行 = 直接进那一组选项的编辑器；和「工具 → 编辑选项」只能有一条落地路径。
Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'StoryChoiceRow_Click[\s\S]*?EditStoryChoiceAsync\(item\.ChoiceValue\)' `
    'Clicking a choice row must open that choice group''s editor.'

Require-Pattern `
    (Join-Path $root 'MainWindow.Story.Functions.cs') `
    'ShowCurrentStoryChoicesAsync[\s\S]*?await EditStoryChoiceAsync\(choice\)[\s\S]*?private async Task EditStoryChoiceAsync' `
    'Both the 编辑选项 button and the choice row must save through one flow.'

$functionsSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.Story.Functions.cs')
if (([regex]::Matches($functionsSource, 'CaptureStoryUndoState\("编辑触发选项"\)')).Count -ne 1) {
    $issues.Add('Editing a choice group must capture undo state in exactly one place.')
}

# 窗口里不许自己拼选项行（那会让面板和编辑器各算一套）。
$windowFiles = Get-ChildItem -LiteralPath $root -Filter 'MainWindow*.cs' -File
foreach ($file in $windowFiles) {
    $text = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName
    if ($text -match 'new StoryChoiceInspectorItem') {
        $issues.Add("$($file.Name) must not build StoryChoiceInspectorItem by hand.")
    }
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

$assemblyPath = Join-Path $root 'bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\TFAC剧情箱-轮椅版.dll'
if (Test-Path -LiteralPath $assemblyPath) {
    $assembly = [System.Reflection.Assembly]::LoadFrom((Resolve-Path $assemblyPath))
    $serviceType = $assembly.GetType('GalExcleTools.Services.StoryBranchService', $true)
    $optionsMethod = $serviceType.GetMethod('GetOptionsForChoices')
    if ($null -eq $optionsMethod) {
        Write-Host '(skip choice-row reflection: 当前 DLL 还没有 GetOptionsForChoices，重新编译后会做这一项。)'
    }
    else {
        $documentType = $assembly.GetType('GalExcleTools.StoryDocument', $true)
        $rowType = $assembly.GetType('GalExcleTools.StoryRow', $true)
        $routeType = $assembly.GetType('GalExcleTools.StoryChoiceRoute', $true)
        $document = [System.Activator]::CreateInstance($documentType, $true)
        $rows = $documentType.GetProperty('Rows').GetValue($document)
        $sections = $documentType.GetProperty('RowSections').GetValue($document)
        $setCell = $rowType.GetMethod('Set')
        $createdRows = @()
        foreach ($entry in @(@('1', 1), @('2', 2))) {
            $row = [System.Activator]::CreateInstance($rowType, $true)
            [void]$setCell.Invoke($row, @('Name', $entry[0]))
            [void]$rows.Add($row)
            $sections.Add($entry[0], $entry[1])
            $createdRows += $row
        }

        $choiceNotes = $documentType.GetProperty('ChoiceNotes').GetValue($document)
        $choices = $choiceNotes.GetType().GetProperty('Choices').GetValue($choiceNotes)
        $notes = [System.Collections.Generic.List[string]]::new()
        $notes.Add('「はい」と答える')
        $notes.Add('首を横に振る')
        $choices.Add('M2-00-Choice1', $notes)
        $targetId = $rowType.GetProperty('StableId').GetValue($createdRows[1])
        $routes = $documentType.GetProperty('BranchRoutes').GetValue($document)
        [void]$routes.Add([System.Activator]::CreateInstance(
                $routeType,
                @('M2-00-Choice1', 1, 'B', $targetId, $true)))

        $singleGroup = [System.Collections.Generic.List[string]]::new()
        $singleGroup.Add('M2-00-Choice1')
        $optionRows = @($optionsMethod.Invoke($null, @($document, $singleGroup)))
        if ($optionRows.Count -ne 2) {
            throw "A choice with two notes must expose two rows (got $($optionRows.Count))."
        }
        if ($optionRows[0].Label -ne '选项 A' -or
            $optionRows[0].Display -ne '「はい」と答える' -or
            $optionRows[0].ChoiceValue -ne 'M2-00-Choice1' -or
            $optionRows[0].Tip -notmatch '进入共通线') {
            throw 'An option without a route must read as the common route and keep its own text.'
        }
        if ($optionRows[1].Label -ne '选项 B' -or
            $optionRows[1].Tip -notmatch '第 1 小节') {
            throw 'A routed option must show the target section it jumps to.'
        }

        $twoGroups = [System.Collections.Generic.List[string]]::new()
        $twoGroups.Add('M2-00-Choice1')
        $twoGroups.Add('M2-00-Choice2')
        $groupedRows = @($optionsMethod.Invoke($null, @($document, $twoGroups)))
        if ($groupedRows[0].Label -ne '选项1-A') {
            throw 'Rows must be prefixed with the group number when one row triggers several Choice groups.'
        }
    }
}

Write-Host 'Story choice-inspector checks passed.'
