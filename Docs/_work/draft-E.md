# 采集子代理 E 草稿

## 角色立绘分层与预览（Q4）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| E-01 | 角色详情页入口为私有方法 ShowCharacterDetailPage，参数含 CharacterInfo、replaceCurrentLayer 与 fromReplay | repo:MainWindow.AssetLibrary.CharacterDetail.cs:47 | 一手已核 | `private void ShowCharacterDetailPage(` | — | 4.0.0 | — |
| E-02 | 图层浏览层由 OpenCharacterLayerBrowse 以 pushLayer: true 调用 ShowCharacterLayerBrowse 进入 | repo:MainWindow.AssetLibrary.CharacterDetail.Layers.cs:54 | 一手已核 | `ShowCharacterLayerBrowse(layerKind, pushLayer: true);` | — | 4.0.0 | — |
| E-03 | 服装层文件识别正则为可选的“前缀_”加 DN 与数字，忽略大小写（ClothKindPattern） | repo:Services/CharacterLayerAssetService.cs:17 | 一手已核 | `private static readonly Regex ClothKindPattern = new(@"^(?:.+_)?DN\d+", RegexOptions.IgnoreCase);` | — | 4.0.0 | — |
| E-04 | 先前选中的图层路径失效时，ResolveSelectedCharacterLayerPath 的最终兜底是返回 paths[0] | repo:MainWindow.AssetLibrary.CharacterDetail.cs:309 | 一手已核 | `return paths[0];` | — | 4.0.0 | — |
| E-05 | 可编辑图层类型限于 Cloth、Face、Adorn 三类，Vfx 不在此列 | repo:MainWindow.AssetLibrary.CharacterDetail.Layers.cs:167 | 一手已核 | `return layerKind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn;` | — | 4.0.0 | — |

- **① 对外入口/API**：角色详情入口 `ShowCharacterDetailPage`（MainWindow.AssetLibrary.CharacterDetail.cs:47），加载 `LoadCharacterDetailLayersAsync`（MainWindow.AssetLibrary.CharacterDetail.cs:94）并在末尾调用 `UpdateCharacterLayerPreviewAsync`（MainWindow.AssetLibrary.CharacterDetail.cs:152）；图层浏览入口 `OpenCharacterLayerBrowse`、`ShowCharacterLayerBrowse`（MainWindow.AssetLibrary.CharacterDetail.Layers.cs:51、61），四个图层按钮在 MainWindow.AssetLibrary.CharacterDetail.Layers.cs:394–400。服务层公开方法有 `CreateImportEntries`（Services/CharacterLayerAssetService.cs:56）、`NormalizeFiles`（Services/CharacterLayerAssetService.cs:94）、`IsCompatibleWithCloth`（Services/CharacterLayerAssetService.cs:230）。
- **② 失败或降级分支**：选中路径失配时 `ResolveSelectedCharacterLayerPath` 兜底 `paths[0]`（MainWindow.AssetLibrary.CharacterDetail.cs:309）；`ShowCharacterLayerBrowse` 在 `_currentCharacter` 或 `AssetBrowserHost` 为 null 时直接返回（MainWindow.AssetLibrary.CharacterDetail.Layers.cs:63）；临时文件删除异常被空 catch 吞掉（Services/CharacterLayerAssetService.cs:342–345）；尺寸读取失败计入 `unreadable`（MainWindow.AssetLibrary.CharacterDetail.cs:243–245）。
- **③ 默认值/常量/限制**：四类识别正则（Services/CharacterLayerAssetService.cs:17–20）；滤镜 `NormalizeFiles` 范围传字面量 `"ALL"`，表情/装饰用服装数推出的 `defaultCostumeScope`（MainWindow.AssetLibrary.CharacterDetail.cs:119、122）；仅非别名且 Cloth/Face/Adorn 可编辑（MainWindow.AssetLibrary.CharacterDetail.Layers.cs:160–167）；缩略卡解码宽度钳制为 256–1080（MainWindow.AssetLibrary.CharacterDetail.Layers.cs:282）；`IsCompatibleWithCloth` 对空/不存在路径返回 false，Cloth/Vfx 或类型识别为 null 时返回 true（Services/CharacterLayerAssetService.cs:235–244）。

## 函数素材与分支（Q4）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| E-06 | 函数详情页入口为私有异步方法 ShowFunctionDetailPageAsync，参数含可空 functionId 与 isNew、fromReplay | repo:MainWindow.AssetLibrary.Functions.cs:25 | 一手已核 | `private async Task ShowFunctionDetailPageAsync(string? functionId, bool isNew = false, bool fromReplay = false)` | — | 4.0.0 | — |
| E-07 | 新建函数草稿默认 Type=Generic、Kind=Value、BranchMode=None | repo:MainWindow.AssetLibrary.Functions.cs:50 | 一手已核 | `Kind = FunctionKind.Value,` | — | 4.0.0 | — |
| E-08 | 分支型函数的取值由 CreateFunctionBranchChoices 拼成“主函数代号_分支码” | repo:Services/StoryFunctionService.cs:228 | 一手已核 | `$"{function.Indicator}_{branch.Code}"` | — | 4.0.0 | — |
| E-09 | 按 functionId 找不到函数时，弹出 Warning“函数不存在”并直接返回，不进入详情页 | repo:MainWindow.AssetLibrary.Functions.cs:61 | 一手已核 | `ShowFloatingTip(InfoBarSeverity.Warning, "函数不存在", "可能已经被删除，返回列表刷新。");` | — | 4.0.0 | — |
| E-10 | 删除不可用判定同时考虑 definition.AllLocked 与 StoryFunctionService.IsRequiredBuiltInFunction(entry) 两个条件 | repo:MainWindow.AssetLibrary.Functions.cs:125 | 一手已核 | `StoryFunctionService.IsRequiredBuiltInFunction(entry);` | — | 4.0.0 | — |

- **① 对外入口/API**：函数详情入口 `ShowFunctionDetailPageAsync`（MainWindow.AssetLibrary.Functions.cs:25），取值方式菜单 `FunctionStyleRow_Click`（MainWindow.AssetLibrary.Functions.cs:291），排序写入 `ApplyFunctionOrderAsync`（MainWindow.AssetLibrary.Functions.cs:373）。服务层公开静态方法 `CreateDefaultFunctions`（Services/StoryFunctionService.cs:15）、`BuildCollectedFunctionEntries`（Services/StoryFunctionService.cs:50）、`MergeCollectedFunctionEntries`（Services/StoryFunctionService.cs:104）、`CollectFunctionsFromChapters`（Services/StoryFunctionService.cs:139）、`CreateFunctionBranchChoices`（Services/StoryFunctionService.cs:218）。
- **② 失败或降级分支**：函数不存在 → Warning 提示并返回（MainWindow.AssetLibrary.Functions.cs:61–62）；扫描收录时跳过 BGMStart、BGMStop、`-\d{2}-Choice\d+$`、IntoChapter_、IntoSegment_、`^Scene_\d+$` 以及已登记取值（Services/StoryFunctionService.cs:57–67）；合并结果与现有序列化相同则不写盘并返回 0（Services/StoryFunctionService.cs:158–161）；`_currentAssetLibrary` 为 null 时入口直接返回（MainWindow.AssetLibrary.Functions.cs:27–30）。
- **③ 默认值/常量/限制**：新建草稿 Type=Generic、Kind=Value、BranchMode=None，Order 取当前最大 Order+1（无函数时为 1）（MainWindow.AssetLibrary.Functions.cs:49–52）；“取值方式”菜单只提供 Fixed/Numeric/Text/Toggle/None 五项（MainWindow.AssetLibrary.Functions.cs:304–311），AssetIndex/System 只在显示名映射中出现（MainWindow.AssetLibrary.Functions.cs:271–282）；Numeric/Text/Toggle 时分支卡隐藏（MainWindow.AssetLibrary.Functions.cs:228–233）；VFXOFF 分支表只读（MainWindow.AssetLibrary.Functions.cs:221–225）。

## 图集构建与小预览（Q4）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| E-11 | 合集图集打包入口为私有异步方法 PackCurrentLayerCollectionsAtlasAsync | repo:MainWindow.AssetLibrary.Atlas.cs:35 | 一手已核 | `private async Task PackCurrentLayerCollectionsAtlasAsync()` | — | 4.0.0 | — |
| E-12 | 图集名由清洗后的角色代号、层类型 token 与清洗后的组名用下划线拼接 | repo:Services/Atlas/CharacterLayerAtlasService.cs:255 | 一手已核 | `return $"{TextUtility.SanitizeCharacterFolderName(characterCode)}_{kindToken}_{groupToken}";` | — | 4.0.0 | — |
| E-13 | 立绘图集的单格上限常量 AtlasCellMaxSize 值为 2048 | repo:Services/Atlas/CharacterLayerAtlasService.cs:67 | 一手已核 | `public const int AtlasCellMaxSize = 2048;` | — | 4.0.0 | — |
| E-14 | 当前 BuildPlans 会把不属于任何差分组的可打包散图收进一张 `<代号>_<层>_Misc` 图集，并非跳过单张 | repo:Services/Atlas/CharacterLayerAtlasService.cs:208 | 一手已核 | `var miscAtlasName = BuildAtlasName(character.Code, kind, MiscGroupName);` | 有：类注释（:44–57）与 BuildPlans 注释（:88–89）称只打合集/单张不进图集，代码 :175–223 却收散图进 Misc | 4.0.0 | — |
| E-15 | PackOneAsync 在读取帧表后校验 frames.Count 必须等于 plan.Paths.Count，不一致则走抛错分支 | repo:Services/Atlas/CharacterLayerAtlasService.cs:434 | 一手已核 | `if (frames.Count != plan.Paths.Count)` | — | 4.0.0 | — |

- **① 对外入口/API**：入口 `PackCurrentLayerCollectionsAtlasAsync`（MainWindow.AssetLibrary.Atlas.cs:35）调用 `BuildPlans` 与 `PackAllAsync`（Services/Atlas/CharacterLayerAtlasService.cs:91、325）；单份打包 `PackOneAsync`（Services/Atlas/CharacterLayerAtlasService.cs:384）；底层 `AtlasFolderPackService.PackAsync`（Services/Atlas/AtlasFolderPackService.cs:270）；输出根目录由 `ResolveDefaultOutputFolder`（Services/Atlas/AtlasFolderPackService.cs:35）给出，调用处传 `atlasName: null`（MainWindow.AssetLibrary.Atlas.cs:58），单图集目录由 `ResolveOutputDirectory` 生成（Services/Atlas/CharacterLayerAtlasService.cs:293–314）。
- **② 失败或降级分支**：无合集 → Warning“没有可打包的合集”并返回（MainWindow.AssetLibrary.Atlas.cs:46–53）；`OperationCanceledException` 显示“打包已取消”，其它异常显示“打包失败”并写 Log（MainWindow.AssetLibrary.Atlas.cs:114–128）；帧数与图片数不一致抛 `InvalidOperationException`（Services/Atlas/CharacterLayerAtlasService.cs:434–441）；缓存清理失败只记 Warn（Services/Atlas/CharacterLayerAtlasService.cs:464–467）；脚本缺失抛 `FileNotFoundException`（Services/Atlas/AtlasFolderPackService.cs:287–290）；无有效 report 尺寸/图集图片缺失时抛异常（Services/Atlas/AtlasFolderPackService.cs:414–424）。
- **③ 默认值/常量/限制**：`AtlasCellMaxSize=2048`（Services/Atlas/CharacterLayerAtlasService.cs:67）、`DefaultMaxSize=2048`（Services/Atlas/AtlasFolderPackService.cs:55）、最多 3 次重试（Services/Atlas/AtlasFolderPackService.cs:46）、5 分钟超时（Services/Atlas/AtlasFolderPackService.cs:41）、源图只认 `.png`（Services/Atlas/AtlasFolderPackService.cs:58）、每格上限 `MaxCellSize` 仅三类图层使用（Services/Atlas/CharacterLayerAtlasService.cs:79–80）；`PackOneAsync` 请求固定 `Columns: 0`、`Padding: 2`、`Trim: true`、`MaxSize: DefaultMaxSize`（Services/Atlas/CharacterLayerAtlasService.cs:402–417）；Export 模式缺 `libraryRootPath` 抛 `ArgumentNullException`（Services/Atlas/CharacterLayerAtlasService.cs:304–311）；空图集名时默认名先取文件名第一个下划线前的前缀，否则目录名，再否则 `atlas`（Services/Atlas/AtlasFolderPackService.cs:538–564、597）。

## 缺口

- **预览实现**：`UpdateCharacterLayerPreviewAsync` 仅见调用（MainWindow.AssetLibrary.CharacterDetail.cs:152），定义不在允许文件；`ShowCharacterLayerViewerPage`、`SetCharacterPortraitPreviewAsync` 只见调用/菜单项（MainWindow.AssetLibrary.CharacterDetail.Layers.cs:298、404），预览页生成与合成行为无法确认。检索式：`rg -n "UpdateCharacterLayerPreviewAsync|ShowCharacterLayerViewerPage|SetCharacterPortraitPreviewAsync" -g "*.cs"`。
- **图层 Service 的另一半**：`CharacterLayerAssetService` 为 partial，`GetLayerPaths`、`GetCharacterFolderPath`、`ParseFileName`、`GetPrefix`、`GetTargetPath`、`GetDefaultScope`、`GetDisplayFileName`、`GetKindFromPath`、`IsValidImagePath` 的定义不在允许文件，默认范围计算与文件名拼装规则无法确认。检索式：`rg -n "GetTargetPath|GetDefaultScope|ParseFileName|GetPrefix|GetDisplayFileName" -g "*.cs"`。
- **画布数值**：`PortraitCanvasSpec.Width/Height` 的实际值不在允许文件；5282×4500 只在注释中出现（MainWindow.AssetLibrary.CharacterDetail.cs:187），不作为事实。检索式：`rg -n "PortraitCanvasSpec" -g "*.cs"`。
- **函数模板与判定规则**：注释称内置模板与种类判定在 StoryFunctionService.Templates.cs（Services/StoryFunctionService.cs:12–13），该文件及 `CreateChoiceFunctionTemplate`、`SwitchValueStyle`、`CanChangeValueStyle`、`IsRequiredBuiltInFunction`、`ResolveKind` 的定义不在允许文件，内置函数清单与默认值无法确认。检索式：`rg -n "SwitchValueStyle|CanChangeValueStyle|IsRequiredBuiltInFunction|ResolveKind" -g "*.cs"`。
- **函数定义注册表**：`FunctionDefinitionRegistry`、`FunctionDefinition`（`AllLocked`、`NameEditable` 等）与 `FunctionTypeIds` 的定义不在允许文件，字段语义只从调用处推断。检索式：`rg -n "FunctionDefinitionRegistry|FunctionDefinition|FunctionTypeIds" -g "*.cs"`。
- **函数采集触发入口**：`CollectFunctionsFromChapters` 定义可见（Services/StoryFunctionService.cs:139），哪些界面/命令调用它不在允许文件。检索式：`rg -n "CollectFunctionsFromChapters" -g "*.cs"`。
- **图集底层**：`AtlasPythonLocator` 解析顺序、`AtlasPackService` 的 `SuggestLargerMaxSize`、`EnsureMaxSizeForSources`、`ReadReport`、`PagesTooMany`，以及 `UnrealSyncProcessRunner` 超时/杀进程实现、`AtlasSequenceManifestReader`、`AtlasCreateRequest/AtlasCreateResult/AtlasReport` 字段均不在允许文件，自动放大算法与 report 校验细节无法确认。检索式：`rg -n "AtlasPythonLocator|SuggestLargerMaxSize|EnsureMaxSizeForSources|AtlasSequenceManifestReader|UnrealSyncProcessRunner" -g "*.cs"`。
- **分组合集规则**：`AssetVariantGroupingService.BuildGroups` 不在允许文件，何种文件名折叠成一个合集、组名如何产生无法确认。检索式：`rg -n "AssetVariantGroupingService|BuildGroups" -g "*.cs"`。
- **“小预览”**：允许的 8 个文件内 `rg -n "小预览"` 0 命中，图集侧只读到进度、日志、提示与打开目录（MainWindow.AssetLibrary.Atlas.cs:60–128），没有预览图生成或展示代码，无法确认“小预览”的入口与行为。检索式：`rg -n "小预览|AtlasPreview" -g "*.cs" -g "*.xaml"`。
- **图集按钮与页面 XAML**：`PackCurrentLayerCollectionsAtlasAsync` 的调用处（按钮/命令）不在允许文件，只有注释提到路径栏按钮（MainWindow.AssetLibrary.Atlas.cs:29–33）；按钮可见性与权限限制无法确认。检索式：`rg -n "PackCurrentLayerCollectionsAtlasAsync" -g "*.cs" -g "*.xaml"`。
- **注释/代码冲突未裁决**：E-14 的“只打合集/单张不进图集”注释（Services/Atlas/CharacterLayerAtlasService.cs:44–57、88–89）与散图收 Misc 的代码（:175–223）冲突，未在允许文件内找到第三源；账本行按代码记事实并在矛盾列标“有”。
