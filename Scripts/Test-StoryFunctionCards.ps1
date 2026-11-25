$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Require-Pattern([string]$path, [string]$pattern, [string]$message) {
    if (-not (Test-Path -LiteralPath $path) -or
        (Get-Content -Raw -Encoding UTF8 -LiteralPath $path) -notmatch $pattern) {
        $issues.Add($message)
    }
}

Require-Pattern `
    (Join-Path $root 'MainWindow.AssetLibrary.Loading.cs') `
    'CreateFunctionCard\(FunctionEntry function\)[\s\S]*?CardShell\.CreateFlatCard\(function,\s*content\)[\s\S]*?ShowFunctionDetailPageAsync\(function\.Id\)' `
    'Function cards must be flat cards that open the function detail page.'

Require-Pattern `
    (Join-Path $root 'MainWindow.AssetLibrary.Functions.cs') `
    'FunctionEditorHost[\s\S]*?SettingRowButton[\s\S]*?StoryFunctionService\.WriteFunction\(' `
    'Function detail must edit through SettingRowButton rows and save one JSON file.'

Require-Pattern `
    (Join-Path $root 'MainWindow.xaml') `
    'x:Name="FunctionDetailPage"[\s\S]*?x:Name="FunctionEditorHost"' `
    'Function detail page must exist in the asset library XAML.'

Require-Pattern `
    (Join-Path $root 'Services\Functions\FunctionDefinitionRegistry.cs') `
    'FunctionKind|FunctionTypeIds[\s\S]*?BranchesVisible[\s\S]*?BranchesEditable' `
    'Function type rules must live in the definition registry.'

$loadingSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.AssetLibrary.Loading.cs')
if ($loadingSource -match 'CreateFunctionCardContent|FunctionEditorDialogContent') {
    $issues.Add('Function cards must not use the old dialog/card content factory.')
}

$editorSource = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Views\EditorDialogContentFactory.cs')
if ($editorSource -match 'FunctionEditorDialogContent|CreateFunctionEditorContent') {
    $issues.Add('The old function dialog editor must stay removed.')
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Story function card checks passed.'
