$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$models = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Models\AssetLibraryModels.cs')
$detail = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.AssetLibrary.Functions.cs')
$loading = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.AssetLibrary.Loading.cs')
$dialog = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Views\EditorDialogContentFactory.cs')

# 函数详情页（2026-11-25 起）是"基础信息 + 分支"两张卡：三行文本 + 分支行都在详情页里，
# 旧的函数大弹窗编辑器已经删掉 —— 这条检查跟着从旧对话框改成详情页。
if ($models -notmatch 'FunctionEditorInput[\s\S]*?MainCode[\s\S]*?BranchMode[\s\S]*?List<FunctionBranch>') {
    throw 'Function editor input must carry main code and branch records.'
}
if ($detail -notmatch 'AddFunctionTextRow\s*\(\s*"主函数代号"') {
    throw 'Function detail must expose an editable main-code row.'
}
if ($detail -notmatch 'EditFunctionBranchAsync[\s\S]*?"实际代号"[\s\S]*?"备注"[\s\S]*?FunctionBranch') {
    throw 'Function detail must expose branch code and remark rows.'
}
if ($detail -notmatch 'TryDetectBranchRename') {
    throw 'Branch code changes must be migrated (rename detection).'
}
# 字段名只画一遍：BuildField 已经给了标签，输入框再设 Header 就成了「实际代号」写两遍
#（用户 2026-11-25 报的重复）。框里的灰字只能是 PlaceholderText（例子）。
if ($detail -match 'Header\s*=\s*"') {
    throw 'Branch editor inputs must not repeat the field label in a TextBox header.'
}
if ($detail -notmatch 'SaveFunctionEntryAsync[\s\S]*?Indicator = indicator[\s\S]*?Branches[\s\S]*?WriteFunction') {
    throw 'Function save must normalize the main code and branches before writing one JSON file.'
}
# 2026-12-08：新建函数只要求「主函数代号」，中文名称留空就用代号顶上。
# 之前要求两项都填才落盘，用户填了代号返回列表什么都没有（「无法创建代号为 END 的函数」），
# 而读取那边（ReadFunctions）本来就把空名称显示成代号 —— 两边口径必须一致。
if ($detail -notmatch 'if \(_isCreatingFunction && string\.IsNullOrWhiteSpace\(indicator\)\)') {
    throw 'Creating a function must only require the main code; the name may stay empty.'
}
if ($detail -notmatch 'name = indicator;') {
    throw 'An empty function name must fall back to the main code (same rule as ReadFunctions).'
}
if ($dialog -match 'FunctionEditorDialogContent|CreateFunctionEditorContent|选项备注') {
    throw 'The legacy function dialog editor (and choice-note editing) must stay removed.'
}

Write-Host 'Function branch-editor checks passed.'
