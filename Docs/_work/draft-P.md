## 函数素材与分支 · 定义与模板

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| P-01 | ResolveKind 在 Kind 为 Auto 时先取 typeKind = FunctionTypeIds.ToKind(function.Type)；结果非 Auto 即直接返回该种类，排在后续模板/旧代号推断之前 | repo:Services/StoryFunctionService.Templates.cs:48 | 一手已核 | `var typeKind = FunctionTypeIds.ToKind(function.Type);` <br> `if (typeKind != FunctionKind.Auto)` | — | 4.0.0 | — |
| P-02 | BranchMode 为 Numeric 时 ResolveKind 返回 FunctionKind.Numeric | repo:Services/StoryFunctionService.Templates.cs:88 | 一手已核 | `return FunctionKind.Numeric;` | — | 4.0.0 | — |
| P-03 | 归一化时 BranchMode 为 Numeric、Text、Toggle 的原样保留，不按有无分支重推 | repo:Services/StoryFunctionService.Catalog.Normalize.cs:189 | 一手已核 | `or FunctionBranchMode.Numeric` <br> `or FunctionBranchMode.Text` <br> `or FunctionBranchMode.Toggle` | — | 4.0.0 | — |
| P-04 | ResolveKind 最终兜底：Branches 非空或 BranchMode 为 Fixed 时返回 FixedBranch，否则返回 Value | repo:Services/StoryFunctionService.Templates.cs:109 | 一手已核 | `return function.Branches.Count > 0 ｜｜ function.BranchMode == FunctionBranchMode.Fixed` <br> `? FunctionKind.FixedBranch` <br> `: FunctionKind.Value;` | — | 4.0.0 | — |
| P-05 | CreateChoiceFunctionTemplate 创建的选项模板带 Id、名称、指示器、分类、空分支和描述，并设置 Kind=Choice、BranchMode=System | repo:Services/StoryFunctionService.Templates.cs:284 | 一手已核 | `return new FunctionEntry(ChoiceFunctionTemplateId, "创建触发选项", ChoiceFunctionTemplateIndicator, ChoiceFunctionCategory, [], "创建一组剧情选项，具体行为由项目函数决定。") { Kind = FunctionKind.Choice, BranchMode = FunctionBranchMode.System };` | — | 4.0.0 | — |
| P-06 | CreateBgmFunctionTemplate 将内置 BGM 模板设为 Kind=FixedBranch、BranchMode=Fixed | repo:Services/StoryFunctionService.Templates.cs:302 | 一手已核 | `Kind = FunctionKind.FixedBranch,` <br> `BranchMode = FunctionBranchMode.Fixed,` | — | 4.0.0 | — |
| P-07 | FunctionDefinitionRegistry 中 system 类型定义为 BranchesVisible=false、BranchesEditable=false、AllLocked=true | repo:Services/Functions/FunctionDefinitionRegistry.cs:73 | 一手已核 | `BranchesVisible: false,` <br> `BranchesEditable: false,` <br> `AllLocked: true),` | — | 4.0.0 | — |
| P-08 | 非 BGM 模板路径下，主代号含下划线时归一化用 Split('_', 2, TrimEntries) 拆段，并把 parts[0] 设为规范后的主代号 | repo:Services/StoryFunctionService.Catalog.Normalize.cs:148 | 一手已核 | `else if (mainCode.Contains('_'))` <br> `var parts = mainCode.Split('_', 2, StringSplitOptions.TrimEntries);` <br> `mainCode = parts[0];` | — | 4.0.0 | — |
| P-09 | BGM 模板的主代号含斜杠时，归一化把它改回 "BGM" | repo:Services/StoryFunctionService.Catalog.Normalize.cs:138 | 一手已核 | `if (mainCode.Contains('/'))` <br> `{` <br> `mainCode = "BGM";` | — | 4.0.0 | — |
| P-10 | 归一化后的分支列表按 Code 用 NaturalSortComparer 排序 | repo:Services/StoryFunctionService.Catalog.Normalize.cs:163 | 一手已核 | `OrderBy(branch => branch.Code, NaturalSortComparer.Instance)` | 有 | 4.0.0 | — |
| P-11 | BuildFunctionCacheStamp 对每个文件追加 Length 与 LastWriteTimeUtc.Ticks，中间以冒号分隔 | repo:Services/StoryFunctionService.Catalog.Cache.cs:19 | 一手已核 | `.Append(info.Length)` <br> `.Append(':')` <br> `.Append(info.LastWriteTimeUtc.Ticks);` | — | 4.0.0 | — |
| P-12 | ReadFunctions 仅在 files.Count > 0 且 TryReadFunctionCache(cacheStamp) 命中时直接返回缓存 | repo:Services/StoryFunctionService.Catalog.cs:37 | 一手已核 | `var cacheStamp = BuildFunctionCacheStamp(folderPath, files);` <br> `if (files.Count > 0 && TryReadFunctionCache(cacheStamp) is { } cached)` | — | 4.0.0 | — |
| P-13 | 写盘条件为 changed 为真，或排序后条目数 sorted.Count 与文件数 files.Count 不一致 | repo:Services/StoryFunctionService.Catalog.cs:154 | 一手已核 | `var writeNeeded = changed ｜｜ sorted.Count != files.Count;` <br> `if (writeNeeded)` | — | 4.0.0 | — |
| P-14 | WriteFunctions 末尾调用 InvalidateFunctionCache 作废内存缓存 | repo:Services/StoryFunctionService.Catalog.cs:208 | 一手已核 | `InvalidateFunctionCache();` | — | 4.0.0 | — |

矛盾说明：P-10 的注释（Normalize.cs:161-162）称分支配序规则要认数字，但同文件 :213 在合并重复条目时用 `StringComparer.OrdinalIgnoreCase` 排序分支，未使用 `NaturalSortComparer`。

### 三问

1. **① 对外入口/API**：目录读写 `StoryFunctionService.ReadFunctions`（Services/StoryFunctionService.Catalog.cs:28）、`WriteFunctions`（:176）、`WriteFunction`（:212）；判定与样式 `ResolveKind`（Services/StoryFunctionService.Templates.cs:39）、`SwitchValueStyle`（:124）、`ResolveSemantics`（:210）；类型规则 `FunctionDefinitionRegistry.For`（Services/Functions/FunctionDefinitionRegistry.cs:92）；稳定类型串 `FunctionTypeIds.Resolve`（Services/Functions/FunctionTypeIds.cs:24）、`ToKind`（:119）。诊断出口为 `DiagnosticLog`（Services/StoryFunctionService.Catalog.cs:21，日志前缀见 :25）。
2. **② 失败或降级分支**：`ReadFunctionFile` 捕获反序列化异常后返回 null（Services/StoryFunctionService.Catalog.cs:329-332），`ReadFunctions` 跳过该文件、记“跳过无法读取的文件”日志并置 changed（Services/StoryFunctionService.Catalog.cs:53-57）；`WriteFunctions` 对账时不删除读不动的 JSON（Services/StoryFunctionService.Catalog.cs:200-203）；空目录改走 `ReadLegacyOrCreateDefaults`（Services/StoryFunctionService.Catalog.cs:67-70）；`FunctionDefinitionRegistry.For` 对空/未知 type 回退 generic（Services/Functions/FunctionDefinitionRegistry.cs:94-96）。
3. **③ 默认值/常量/限制**：文件名格式 `{safeCode}__{idPart}.json`，safeCode 由 Indicator 去掉非法字符与下划线、空则 `Function`、截断 40 字符，idPart 取 Id 前 8 位（Services/StoryFunctionService.Catalog.cs:257-274）；缓存戳为文件夹路径加每个 JSON 的 Name、Length、LastWriteTimeUtc.Ticks（Services/StoryFunctionService.Catalog.Cache.cs:11-20），仅 files.Count>0 才查缓存（Services/StoryFunctionService.Catalog.cs:37），未写盘时写缓存（:168）、写盘后作废（:208、:251）；选项模板 Id 为 `default-choice`（Services/StoryFunctionService.Templates.cs:21）、BGM 模板 Id 为 `default-bgm-control`（:28）；system 类型 AllLocked=true（Services/Functions/FunctionDefinitionRegistry.cs:74）。

## 缺口

- 未读 `FunctionEntry`、`FunctionKind`、`FunctionBranchMode` 的定义，枚举完整取值与 JSON 字段只从调用处见到部分；检索式：`rg "enum FunctionKind|enum FunctionBranchMode|record FunctionEntry" Services`。
- 未读 `CreateDefaultFunctions`、`EnsureBuiltInFunctionTemplates`、`GetFunctionFolderPath`、`GetFunctionIndexPath`、`NaturalSortComparer`、`FunctionBranchRoles`、`GetBackgroundTransitionModeRemark` 的实现（仅见调用）；检索式：`rg "CreateDefaultFunctions|EnsureBuiltInFunctionTemplates|GetFunctionFolderPath|NaturalSortComparer" Services`。
- 注释称四条内置卡读取时自动补回、详情页和右键菜单不提供删除，对应实现不在允许读取的六个文件内；检索式：`rg "EnsureBuiltInFunctionTemplates|IsRequiredBuiltInFunction" Services`。
- 未查看 git 提交信息，版本按任务统一填 4.0.0；未构建、运行或测试；UI CRUD 不在本稿范围。
