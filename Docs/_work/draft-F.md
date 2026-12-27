# draft-F · Unreal 同步与源文件（采集草稿）

> 采集范围：仅限派单列出的 10 个源文件；只读，未运行、未构建、未联网。状态均为源码逐字核对的 `一手已核`，未实跑。

## Unreal 同步 · 同步前检测与计划

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| F-01 | 同步前检测的结果项包含引擎与工程两项；工程项不合规时直接返回，不再继续目录与资产检查。 | repo:Services/UnrealSync/UnrealSyncPreflightCheck.cs:45 | 一手已核 | `if (!projectCheck.IsCompliant)` | — | 4.0.0 | — |
| F-02 | 资产检查项的合规条件是文件存在且类型匹配。 | repo:Services/UnrealSync/UnrealSyncPreflightCheck.cs:243 | 一手已核 | `var compliant = exists && typeMatches;` | — | 4.0.0 | — |
| F-03 | 背景图写入落点由常量 `BackgroundFolder` 定义为 `PlotImageRoot + "/Background"`（在素材总根下的 ImageS/PlotUse/Background）。 | repo:Services/UnrealSync/UnrealSyncPathPolicy.cs:53 | 一手已核 | `public const string BackgroundFolder = PlotImageRoot + "/Background";` | — | 4.0.0 | — |
| F-04 | 旧同步状态的 `StateVersion` 小于 `CurrentUnrealSyncStateVersion` 时，`requiresVerifiedTableSync` 置真，计划将采用剧情表全量重写分支。 | repo:Services/UnrealSyncService.cs:94 | 一手已核 | `var requiresVerifiedTableSync = syncState.StateVersion < CurrentUnrealSyncStateVersion;` | — | 4.0.0 | — |

- ① 对外入口/API：`UnrealSyncPreflightCheck.Run(string? unrealProjectPath, string? enginePath)`（`Services/UnrealSync/UnrealSyncPreflightCheck.cs:28`）；计划入口 `UnrealSyncService.BuildChangePlan(...)`（`Services/UnrealSyncService.cs:78`）。
- ② 失败或降级分支：工程项不合规即提前返回（`Services/UnrealSync/UnrealSyncPreflightCheck.cs:45`）；资产类型优先读取清单，清单未命中才回退 `UnrealAssetTypeProbe.Detect`，文件不存在时类型返回空串（`Services/UnrealSync/UnrealSyncPreflightCheck.cs:272`、`Services/UnrealSync/UnrealSyncPreflightCheck.cs:278`）。
- ③ 默认值/常量/限制：`ExpectedContentFolders` 列出 10 个要求已存在的相对 Content 目录（`Services/UnrealSync/UnrealSyncPathPolicy.cs:301`）；状态版本常量 `CurrentUnrealSyncStateVersion = 5`（`Services/UnrealSyncService.cs:33`）；另一定义处 `AssetMaterialRoot = "/Game/AssetMaterial"`、`MoviesFolder = "/Game/Movies"`（`Services/UnrealSync/UnrealSyncPathPolicy.cs:45`、`Services/UnrealSync/UnrealSyncPathPolicy.cs:71`）。

## Unreal 同步 · 执行与失败

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| F-05 | 同步流程在调用 Unreal 执行前，对 Unreal 工程目录调用 `UnrealSyncGitCommitService.CommitEverythingAsync` 提交，结果存入 `commitResult` 供后续失败分支检查。 | repo:MainWindow.UnrealSync.Flow.cs:249 | 一手已核 | `commitResult = await UnrealSyncGitCommitService.CommitEverythingAsync(` | — | 4.0.0 | — |
| F-06 | `RunAsync` 判定本轮执行是否产出结果，依据是结果文件是否在本轮启动之后写出（`IsFreshOutput`），不在 verdict 中检查退出码。 | repo:Services/UnrealSyncService.Execution.cs:119 | 一手已核 | `verdict: result => UnrealSyncProcessRunner.IsFreshOutput(resultPath, result.StartedAtUtc)` | — | 4.0.0 | — |
| F-07 | 场景音效目录（与工程共用的目录）构建删除组时传入 `restrictToObjectPaths: managedObjectPaths`，把清理限制在名单内的对象路径。 | repo:Services/UnrealSyncService.DeletePlan.cs:186 | 一手已核 | `restrictToObjectPaths: managedObjectPaths);` | — | 4.0.0 | — |
| F-08 | 同步取消时进入 `OperationCanceledException` 分支并调用 `TryRecordPartialImportsAsync` 记录部分导入；异常分支同样调用。 | repo:MainWindow.UnrealSync.Flow.cs:589 | 一手已核 | `await TryRecordPartialImportsAsync(validation.Context, planForRecovery, unrealExecutionStartedAtUtc);` | — | 4.0.0 | — |

- ① 对外入口/API：执行入口 `UnrealSyncService.RunAsync(...)`（`Services/UnrealSyncService.Execution.cs:46`）；UI 入口 `RunUnrealSyncFlowAsync(bool forceFullSync, string actionName)`（`MainWindow.UnrealSync.Flow.cs:55`），全量入口 `RunUnrealSyncWithFullResyncAsync()`（`MainWindow.UnrealSync.Flow.cs:47`）。
- ② 失败或降级分支：`commitResult.Failed` 时弹 `DialogRequest` 让用户选「仍然继续同步」或「取消同步」（`MainWindow.UnrealSync.Flow.cs:315`）；在线编辑器不可用时 `RunWithOfflineFallbackAsync` 走离线回退（`Services/UnrealSyncService.Execution.cs:102`）；取消与异常分支都调用 `TryRecordPartialImportsAsync`（`MainWindow.UnrealSync.Flow.cs:589`、`MainWindow.UnrealSync.Flow.cs:600`）；退出码只作参考、不作判据（`MainWindow.UnrealSync.Flow.cs:564`）。
- ③ 默认值/常量/限制：`UnrealSyncTimeout` 为 30 分钟（`Services/UnrealSyncService.cs:56`）；结果文件不新鲜时附最近 3000 字符进程输出（`Services/UnrealSyncService.Execution.cs:124`）；成功判定要求 `ProtocolVersion == 1`、`Completed`、`Success` 且各项计数与复扫一致（`MainWindow.UnrealSync.Flow.cs:452`）；结果、清单、脚本落在工程 `Saved/GalExcleTools` 下（`Services/UnrealSyncService.Execution.cs:55`）。

## 源文件浏览与归档

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| F-09 | 源文件分区的当前相对目录经 `RememberSourceFolder` 归一化后写入 `ProjectViewState.SourceFolderPath`。 | repo:MainWindow.SourceFiles.cs:101 | 一手已核 | `UpdateProjectViewState(state => state.SourceFolderPath = normalized);` | — | 4.0.0 | — |
| F-10 | `IsInsideArchive` 取相对路径的第一段，交给 `IsArchiveFolderName` 判断是否位于归档目录下。 | repo:Services/SourceFileRules.cs:32 | 一手已核 | `return IsArchiveFolderName(firstSegment);` | — | 4.0.0 | — |
| F-11 | 导入遇重名文件时不覆盖，`GetUniquePath` 在扩展名前追加 `_2`、`_3` 等序号。 | repo:Services/SourceImportService.cs:357 | 一手已核 | `candidate = Path.Combine(directory, $"{baseName}_{index}{extension}");` | — | 4.0.0 | — |
| F-12 | 导入时单个条目抛 `IOException` 或 `UnauthorizedAccessException` 会被捕获并记入 failures，其余条目继续处理。 | repo:Services/SourceImportService.cs:208 | 一手已核 | `catch (Exception error) when (error is IOException or UnauthorizedAccessException)` | — | 4.0.0 | — |

- ① 对外入口/API：`MainWindow.ShowSourceFilesPage()`（`MainWindow.SourceFiles.cs:141`）；内嵌视图加载 `EmbeddedSourceBrowser.Load(_currentProject.Path, _sourceRelativePath)`（`MainWindow.SourceFiles.cs:60`）；导入服务 `SourceImportService.PrepareImportAsync`、`SourceImportService.ImportAsync`（`Services/SourceImportService.cs:87`、`Services/SourceImportService.cs:157`）。
- ② 失败或降级分支：`_currentProject` 为空时 `ShowSourceFilesPage` 直接 return（`MainWindow.SourceFiles.cs:143`）；独立窗口接管时隐藏内嵌视图并停用其导航事件回写（`MainWindow.SourceFiles.cs:47`、`MainWindow.SourceFiles.cs:51`）；源路径不存在或无法访问时在 Prepare 阶段记为失败（`Services/SourceImportService.cs:135`）；导入单项失败不中断整批（`Services/SourceImportService.cs:208`）。
- ③ 默认值/常量/限制：源文件根目录名常量 `RootFolderName = "源文件"`（`Services/SourceFileRules.cs:10`）；目录深度上限常量 `MaxDepth = 5`（`Services/SourceFileRules.cs:13`）；进度条门槛为 20 MiB 或 4 项（`Services/SourceImportService.cs:81`、`Services/SourceImportService.cs:84`）；重名后缀从 `_2` 起、文件夹不按扩展名拆分（`Services/SourceImportService.cs:331`、`Services/SourceImportService.cs:333`）；归档判定同时接受当前归档名与旧归档名（`Services/SourceFileRules.cs:18`）。

## 缺口

- 执行脚本与清单格式：`RunAsync` 只负责写入 `Saved/GalExcleTools` 下的清单、`gal_sync_import.py` 并读取结果文件（`Services/UnrealSyncService.Execution.cs:55`），脚本内如何导入、删除、改名、写变量、复扫与防止"引用未改先删"不在允许文件内，未能一手核实。建议检索式：`rg "gal_sync_import|write_result|Verification" -g "*.py" -g "*.cs"`。
- 未包含的引用定义：`ValidateUnrealSync`、`ApplyUnrealSyncValidation`、`ApplyUnrealSyncChangePlan`、`TakeReusableSyncPlanAsync`、`RunUnrealSyncPreflightCheck`、`RunUnrealSyncAsync`、`WriteState`、`TryRecordPartialImportsAsync` 等仅在允许文件中被调用（`MainWindow.UnrealSync.Flow.cs:75`、`:163`、`:172`、`:210`、`:409`、`:508`、`:589`），定义不在允许范围，内部条件未核。
- 资产类型探针：`UnrealAssetTypeProbe`、`UnrealAssetTypeManifest` 不在允许文件内；注释称类型读不到当"不判"（`Services/UnrealSync/UnrealSyncPreflightCheck.cs:226`），但 `Matches` 的实际比较逻辑未一手核实。建议检索式：`rg "class UnrealAssetTypeProbe|UnrealAssetTypeManifest" -g "*.cs"`。
- 源文件归档与锁定：`SourceFileRules` 只提供目录名判断（`Services/SourceFileRules.cs:16`）与 `IsLockedFolder` 转发（`Services/SourceFileRules.cs:36`）；归档目录的实际只读拦截、锁定分类清单、`SourceArchiveFolderName` 与 `LegacySourceArchiveFolderName` 的常量值均不在允许文件内。建议检索式：`rg "SourceArchiveFolderName|LegacySourceArchiveFolderName|class SourceFileTaxonomy|class SourceBrowserView" -g "*.cs"`。
- 浏览与独立窗口：`MainWindow.SourceFiles.cs` 注释称浏览与文件操作在 `SourceBrowserView`，该文件与 `_sourceBrowserWindow` 的实现均未在允许清单内，未核。
- 回滚：允许文件内可见的"回退"只有同步前调用 `CommitEverythingAsync`（`MainWindow.UnrealSync.Flow.cs:249`）与提交失败后的确认对话框（`:315`）；未见自动回滚或还原 Unreal 工程的代码，是否存在其他回滚路径未核。建议检索式：`rg "回滚|Rollback|Restore" -g "Services/UnrealSync*.cs" -g "MainWindow.UnrealSync*.cs"`。
- 状态结构与持久化：`UnrealSyncState`、`WriteState` 的定义与写入字段（例如 SourceFingerprints、DirectoryStamps、失败项如何落盘）不在允许文件内，本稿只记录了调用点，未核字段语义。
- 运行证据：本次为只读源码采集，未构建、未运行、未测试，所有"成功/可用"的运行结果均未验证。
- 版本：`4.0.0` 按派单要求填写；允许文件内未见版本声明（建议检索式：`rg "4\\.0\\.0" -g "*.csproj" -g "*.json" -g "*.cs"`）。
