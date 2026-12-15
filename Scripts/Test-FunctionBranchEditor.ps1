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

# 2026-12-13：「有没有对应的关闭」。用户举例 WaterOnce 是一次性特效、没有 VFXOFF 的对应触发，
# 所以分支上要有一个开关，并且真的影响三处：分支编辑弹窗、VFXOFF 分支表同步、持续中函数列表。
$models = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Models\AssetLibraryModels.cs')
$templates = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Services\StoryFunctionService.Templates.cs')
$catalog = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'Services\StoryFunctionService.Catalog.cs')
$textEditing = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.Story.TextEditing.cs')
$storyFunctions = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'MainWindow.Story.Functions.cs')
if ($models -notmatch 'public bool HasClose \{ get; init; \} = true;') {
    throw 'FunctionBranch must carry HasClose (default true), otherwise one-shot branches cannot be marked.'
}
if ($detail -notmatch 'bool showHasClose' -or
    $detail -notmatch 'Content = "有对应的关闭"') {
    throw 'The branch editor must offer a "有对应的关闭" toggle.'
}
if ($detail -notmatch 'var askHasClose = StoryFunctionService\.IsVfxOnFunctionTemplate\(entry\);') {
    throw 'Only the paired VFX-ON card should ask for HasClose; BGM/other branch lists have no counterpart.'
}
if ($templates -notmatch 'SyncVfxOffBranches[\s\S]{0,700}?Where\(branch => branch\.HasClose\)') {
    throw 'VFXOFF branch sync must skip branches without a counterpart.'
}
if ($textEditing -notmatch 'if \(branch is \{ HasClose: false \}\)') {
    throw 'The persistent-function inspector must not list one-shot effects as still active.'
}
if ($storyFunctions -notmatch 'Where\(branch => branch\.HasClose\)') {
    throw 'The VFXOFF value picker must only offer branches that can actually be closed.'
}
if ($catalog -notmatch 'HasClose = branch\.HasClose' -or
    $catalog -notmatch 'HasClose = copies\.All\(branch => branch\.HasClose\)') {
    throw 'Catalog normalization and branch merging must preserve HasClose.'
}

# 2026-12-15：分支右键「创建副本」。
# 副本走同一个编辑弹窗（预填、代号自动避重），插在原分支后面；Role 不复制 ——
# 那是程序语义（BGM 的 start/stop），复制出来只会有一个能生效。
if ($detail -notmatch 'CreateMenuItem\("创建副本"') {
    throw 'The branch context menu must offer 创建副本.'
}
if ($detail -notmatch 'private async Task DuplicateFunctionBranchAsync\(') {
    throw 'DuplicateFunctionBranchAsync is missing.'
}
if ($detail -notmatch 'branches\.Insert\(sourceIndex \+ 1, edited\)') {
    throw 'A duplicated branch must be inserted right after its source.'
}
if ($detail -notmatch 'Role: string\.Empty\)') {
    throw 'A duplicated branch must not copy the program role.'
}
if ($detail -notmatch 'private static string BuildDuplicateBranchCode\(') {
    throw 'Duplicate branch codes must be generated uniquely (BuildDuplicateBranchCode).'
}

Write-Host 'Function branch-editor checks passed.'
