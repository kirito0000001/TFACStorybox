# draft-C · Story 剧情与文本（子代理 C 草稿）

> 只读采集；范围限于派单列出的 9 个文件。ID 待主线重编。证据均为源码原文单行摘录（已去掉行首缩进），未做改动；状态均为静态阅读的「一手已核」，未实跑。

## Story 文档编辑与保存（Q3）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| C-01 | `ShowStoryEditorPageAsync` 在无当前项目时以 Warning 提示「无法打开章节 / 请先打开一个项目。」并返回，不加载文档 | repo:MainWindow.Story.cs:64 | 一手已核 | `ShowChapterStatus(InfoBarSeverity.Warning, "无法打开章节", "请先打开一个项目。");` | — | 4.0.0 | — |
| C-02 | `QueueCurrentStoryDocumentSave` 把文档交给 `_storySaveCoordinator.QueueSave` 后，将状态文本设为「等待保存...」，随后提交撤销状态 | repo:MainWindow.Story.Persistence.cs:68 | 一手已核 | `_storyEditorViewModel.SaveStatusText = "等待保存...";` | — | 4.0.0 | — |
| C-03 | 关闭章节编辑器时先保存当前行、章节进度并等待保存队列 `FlushAsync`；异常被捕获后提示「保存失败」，且直接返回、不关闭编辑器 | repo:MainWindow.Story.cs:181 | 一手已核 | `"未能完成保存，暂时不能关闭编辑器；请查看 Log。",` | — | 4.0.0 | — |
| C-04 | 删除当前句的修复流程调用 `NormalizeContiguousSections` 补小节号空洞，其返回值 `sectionsRenumbered` 决定后续是否执行 Choice 函数名前缀迁移 | repo:Services/StoryEditorService.cs:504 | 一手已核 | `var sectionsRenumbered = NormalizeContiguousSections(document.Rows, document.RowSections);` | — | 4.0.0 | — |

- ① 对外入口/API：章节卡入口 `OpenStoryEditorFromUi(ChapterInfo)`（`MainWindow.Story.cs:47`），打开流程 `ShowStoryEditorPageAsync`（`MainWindow.Story.cs:60`）；保存入口 `QueueCurrentStoryDocumentSave`（`MainWindow.Story.Persistence.cs:44`）；行编辑由 `StoryEditorService.InsertAtCurrent` / `InsertAfterCurrent` / `DeleteCurrentRowWithRepair` 承担（`Services/StoryEditorService.cs:66`、`:74`、`:450`）；撤销/重做入口 `UndoStoryEditorOperation` / `RedoStoryEditorOperation`（`MainWindow.Story.cs:348`、`:381`）。
- ② 失败或降级分支：打开异常被捕获并显示「打开章节失败」+ Error 日志（`MainWindow.Story.cs:53-56`）；无章节或无行时保存入口直接返回（`MainWindow.Story.Persistence.cs:52-55`）；关闭编辑器保存失败时拒绝关闭（`MainWindow.Story.cs:176-185`）；调试模式只读，改数据被 `CanEditStoryData` 拦下、插入按钮隐藏（`MainWindow.Story.cs:232-254`、`:690-694`）。
- ③ 默认值/常量/限制：编辑器最小内容宽 `StoryEditorBodyMinWidth = 1000`（`MainWindow.Story.cs:45`、`:163`）；插入行克隆当前行、换新 StableId 并清空 Tesxt/Custom（`Services/StoryEditorService.cs:96-104`）；小节号下限 1（`Services/StoryEditorService.cs:39-40`）；退出前 `FlushStoryBeforeExit` 先保存当前行，再以 `Task.Run(...).GetAwaiter().GetResult()` 同步等待保存队列（`MainWindow.Story.Persistence.cs:99-107`）。

## Story 预览与媒体播放（Q3）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| C-05 | `RefreshStoryPreviewAsync` 每次进入先取消并释放上一次的 `_storyPreviewRefreshCancellation`；被取消的刷新在 `catch (OperationCanceledException)` 中静默结束且不记耗时 | repo:MainWindow.Story.Preview.cs:49 | 一手已核 | `_storyPreviewRefreshCancellation?.Cancel();` | — | 4.0.0 | — |
| C-06 | 道具图预览显示的索引由前缀状态 `_storyPersistentState.GetVisibleItemIndex(_storyRows, _currentStoryRowIndex)` 决定，不只看当前行字段 | repo:MainWindow.Story.Preview.cs:69 | 一手已核 | `_storyPersistentState.GetVisibleItemIndex(_storyRows, _currentStoryRowIndex),` | — | 4.0.0 | — |
| C-07 | 道具图预览的最大宽高在宿主尺寸变化及加载后设为画布实际宽高的 1/3；宿主宽高不大于 0 时不更新 | repo:MainWindow.Story.Preview.cs:42 | 一手已核 | `StoryItemImage.MaxWidth = hostWidth / 3;` | — | 4.0.0 | — |
| C-08 | `LoadStoryRowIntoUi` 中当前句 StableId 与 `_lastStoryVoiceRowId` 不同时才调用 `PlayCurrentStoryVoiceFromUiAsync`；`playMedia=false` 时提前返回，不触发语音与媒体/函数应用 | repo:MainWindow.Story.cs:465 | 一手已核 | `if (!string.Equals(_lastStoryVoiceRowId, activeRowId, StringComparison.OrdinalIgnoreCase))` | — | 4.0.0 | — |

- ① 对外入口/API：切句入口 `LoadStoryRowIntoUi(bool playMedia = true)`（`MainWindow.Story.cs:414`），预览以 `_ = RefreshStoryPreviewAsync(...)` 启动（`MainWindow.Story.cs:455`），随后按行调用 `PlayCurrentStoryVoiceFromUiAsync` 与 `ApplyCurrentStoryRowMediaAndFunctionAsync`（`MainWindow.Story.cs:468-470`）；预览本体 `RefreshStoryPreviewAsync`（`MainWindow.Story.Preview.cs:46`）；媒体播放实际实现不在可读清单。
- ② 失败或降级分支：章节 0 行时 `RefreshStoryPreviewAsync` 直接返回（`MainWindow.Story.Preview.cs:54-57`），`LoadStoryRowIntoUi` 停止语音（`MainWindow.Story.cs:416-419`）；无素材库时清空背景预览（`MainWindow.Story.Preview.cs:152-155`）；背景索引解析为 null 时清空（`:159-163`）；道具索引越界或小于 0 时隐藏道具图并清空 Source（`:124-129`）；被取消的刷新静默退出（`:101-103`）；`playMedia=false` 跳过语音和媒体（`MainWindow.Story.cs:459-462`）。
- ③ 默认值/常量/限制：道具图最大宽高为宿主 1/3（`MainWindow.Story.Preview.cs:42-43`）；同一路径且已有 Source 时跳过重载（`:134-138`、`:167-171`）；状态文案在无素材库时为「当前项目未关联素材库。」（`:95-97`）；预览图缓存按项目保留、换章不清空（`MainWindow.Story.cs:99-108`）；当前句画完后预热相邻句（`MainWindow.Story.Preview.cs:99`）。

## 选项、函数触发与素材字段（Q3）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| C-09 | Choice 类型函数以当前文档目标选项打开选项编辑器；用户取消返回 null，确认后调用 `SaveChoiceFunctionDefinition` 保存定义并返回 choiceIndicator | repo:MainWindow.Story.FunctionValues.cs:34 | 一手已核 | `SaveChoiceFunctionDefinition(choiceIndicator, choiceResult);` | — | 4.0.0 | — |
| C-10 | 函数 `BranchMode` 为 Fixed 或 AssetIndex 且分支表为空时，提示「函数没有可用分支」并引导去素材库添加分支，返回 null | repo:MainWindow.Story.FunctionValues.cs:172 | 一手已核 | `ShowStoryStatus(InfoBarSeverity.Warning, "函数没有可用分支", $"请先到素材库为 {function.Name} 添加分支。");` | — | 4.0.0 | — |
| C-11 | 「播放视频」候选在调用时由当前素材库视频路径构建；素材库为空直接返回 null，无视频时提示「没有视频」并返回 null | repo:MainWindow.Story.FunctionValues.cs:326 | 一手已核 | `ShowStoryStatus(InfoBarSeverity.Warning, "没有视频", "当前素材库里还没有导入视频。");` | — | 4.0.0 | — |
| C-12 | 文本取值输入若为空、含斜杠或含任意空白字符，则提示「取值不合法」并返回 null（斜杠是 Custom 多函数分隔符） | repo:MainWindow.Story.FunctionValues.cs:529 | 一手已核 | `"文本不能为空，也不能包含斜杠或空格（斜杠是多个函数之间的分隔符）。");` | — | 4.0.0 | — |

- ① 对外入口/API：取值构建入口 `BuildStoryFunctionValueAsync(FunctionEntry, IReadOnlyList<FunctionEntry>?)`（`MainWindow.Story.FunctionValues.cs:16`）；Choice 走 `ShowStoryChoiceEditorAsync`（`:26`）与 `SaveChoiceFunctionDefinition`（`:34`）；简单选择走 `_storyDialogService.SelectSimpleChoiceAsync`（`:121`、`:165`），数字/文本输入走 `ToolboxDialog.ShowWithResultAsync`（`:442`、`:502`）；「本句工具 / 编辑选项 / 更换素材」的其余实现不在可读清单。
- ② 失败或降级分支：取消返回 null（`MainWindow.Story.FunctionValues.cs:29-32`）；无可用分支（`:170-174`）；无视频（`:324-327`）、无道具图（`:347-353`）、无特殊音效（`:563-566`）、无运镜（`:236-243`）、无章节（`:267-272`）、未打开章节（`:280-284`）、无素材库（`:309-311`、`:546-548`）均提示并返回 null；VFXOFF 无可关闭分支返回 null（`:113-116`）；数字非法（`:461-464`）与文本非法（`:522-531`）提示后返回 null。
- ③ 默认值/常量/限制：视频/音效/道具值为 `{indicator}_{下标}`（`MainWindow.Story.FunctionValues.cs:52`、`:62`、`:86`），数值/文本为 `{indicator}_{值}`（`:132`、`:139`），开关为 `_ON` / `_OFF`（`:147-148`），运镜勾选「反向播放」在值后加 `B`（`:247-256`）；道具图显示与关闭互斥，先移除同类项再以 `/` 拼接（`:370-405`）；文本禁 `/` 与空白（`:522-524`），数字须为不小于 0 的整数（`:461-463`）；运镜候选只留当前章节与通用分支（`:208-220`）。

## 剧本文本体检与修复（Q3）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| C-13 | 章节 0 行时点击文本体检：清空问题列表与 ItemsSource、禁用一键修正，汇总文本设为「当前章节没有内容。」并返回 | repo:MainWindow.Story.Punctuation.cs:139 | 一手已核 | `StoryPunctuationSummary.Text = "当前章节没有内容。";` | — | 4.0.0 | — |
| C-14 | 一键修正入口先校验 `CanEditStoryData`（调试模式只读时直接返回）；问题列表为空时汇总提示「先点「检查本章」。」并返回 | repo:MainWindow.Story.Punctuation.cs:175 | 一手已核 | `StoryPunctuationSummary.Text = "先点「检查本章」。";` | — | 4.0.0 | — |
| C-15 | 一键修正只处理 CanFix 且当前行 Tesxt 与检查时 Original 完全相等的项；不一致的计为陈旧，全部陈旧时不写回并提示「…行在检查后又被改过，已跳过；请重新检查。」 | repo:MainWindow.Story.Punctuation.cs:204 | 一手已核 | `? $"{staleCount} 行在检查后又被改过，已跳过；请重新检查。"` | — | 4.0.0 | — |
| C-16 | 修正写回后重新扫描问题；仍有不可自动修正项时汇总提示「已修正 N 行，还有 M 行需要手动处理。」，并保留剩余问题 | repo:MainWindow.Story.Punctuation.cs:224 | 一手已核 | `: $"已修正 {toApply.Count} 行，还有 {remaining} 行需要手动处理。"` | — | 4.0.0 | — |

- ① 对外入口/API：检查 `StoryPunctuationCheckButton_Click`（`MainWindow.Story.Punctuation.cs:132`）、一键修正 `StoryPunctuationFixButton_Click`（`:166`）、列表刷新 `RefreshStoryPunctuationIssues`（`:231`）、点击问题跳句 `StoryPunctuationListItem_Click`（`:240`）；扫描与修复规则委托 `StoryPunctuationCheckService.Scan`（`:233`），该服务文件不在可读清单。
- ② 失败或降级分支：空章节提示（`MainWindow.Story.Punctuation.cs:134-140`）；调试模式被 `CanEditStoryData` 拦截（`:168-171`）；未检查先提示（`:173-177`）；陈旧行跳过与重新检查提示（`:191-205`）；无任何可修项时提示「没有可以自动修正的行，请按列表手动处理。」（`:200-206`）；修完后不可修项保留在列表（`:218-225`）。
- ③ 默认值/常量/限制：一键修正仅在存在 `CanFix` 问题时启用（`MainWindow.Story.Punctuation.cs:236`）；扫描输入只取各行的 Tesxt 列（`:233-234`）；检查前先保存当前句（`:144`），修正前再保存一次（`:180`）；修正前记录撤销快照「一键修正标点」（`:209`）；同文件正文字体候选 4 个、宽度差超过 0.5 才算解析成功，失败记 Warning 回退默认字体（`:22-28`、`:84`、`:63-66`）。

## 剧情 TODO 备注（Q3）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| C-17 | `StoryTodoStore.ResolvePath` 把备注文件定位为 `<projectPath>/Tools/story-todos.json`；`projectPath` 为空时返回空串 | repo:Services/StoryTodoStore.cs:44 | 一手已核 | `return Path.Combine(projectPath, ToolsFolderName, FileName);` | — | 4.0.0 | — |
| C-18 | `StoryTodoStore.Save` 先写 `<path>.tmp`，再以 `File.Move(..., overwrite: true)` 覆盖目标；异常一律吞掉并返回 false | repo:Services/StoryTodoStore.cs:99 | 一手已核 | `File.Move(temporaryPath, path, overwrite: true);` | — | 4.0.0 | — |
| C-19 | 备注匹配先按章节代码 + StableId；只有 `!HasStoryTodoStableId(note)` 的旧备注才退化为章节 + 行号匹配 | repo:MainWindow.Story.Todo.cs:147 | 一手已核 | `!HasStoryTodoStableId(note) &&` | — | 4.0.0 | — |
| C-20 | `SaveStoryTodosIfDirty` 调用 `StoryTodoStore.Save` 后不检查其 bool 返回值，直接把编辑器保存状态写成「已保存 HH:mm:ss」 | repo:MainWindow.Story.Todo.cs:421 | 一手已核 | `_storyEditorViewModel.SaveStatusText = $"已保存 {DateTime.Now:HH:mm:ss}";` | — | 4.0.0 | — |

- ① 对外入口/API：备注框 `StoryTodoTextBox_TextChanged` 只标脏并调用共用的 `ScheduleStoryRowSave()`（`MainWindow.Story.Todo.cs:518-549`）；载入 `LoadStoryTodos`（`:177`）、落盘 `SaveStoryTodosIfDirty`（`:399`）、跳转 `JumpToStoryTodo`（`:594`）及上一条/下一条（`:560-565`）；存储 API `StoryTodoStore.ResolvePath` / `Load` / `Save`（`Services/StoryTodoStore.cs:37`、`:48`、`:70`）。XAML 与 ViewModel 不在可读清单。
- ② 失败或降级分支：文件缺失、读不动或 JSON 坏时 `Load` 返回空列表且不删除文件（`Services/StoryTodoStore.cs:51-66`）；无路径或写入异常时 `Save` 返回 false（`:72-76`、`:102-106`）；UI 忽略该返回值仍显示「已保存」（`MainWindow.Story.Todo.cs:420-421`）；清空文本框会删除该条备注（`:463-473`）；有 StableId 但找不到行时跳转提示「这一句已经没有了」且不跳（`:626-634`）；跨章跳转先调 `ShowStoryEditorPageAsync` 切章（`:601-619`）。
- ③ 默认值/常量/限制：目录与文件名常量 `Tools` / `story-todos.json`（`Services/StoryTodoStore.cs:27-28`）；无项目路径返回空串（`:39-44`）；保存时按 `ChapterCodeTextComparer(projectCode)` 再按 RowNumber 排序（`:88-90`）；旧备注在打开所属章节时按行号补 StableId（`MainWindow.Story.Todo.cs:198-221`）；列表按项目章节顺序、章节代码、行号排序（`:292-297`）；上一条/下一条到顶/底时绕回（`:589-591`）。

## AI 剧情补全（Q3）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| C-21 | `CreateConfiguredTaskPackage` 只接受 append / patch-empty 两种模式（trim 后转小写）；其他值抛 `InvalidDataException`「不支持的 AI 剧情任务模式：…」 | repo:Services/AiStoryFillService.cs:98 | 一手已核 | `throw new InvalidDataException($"不支持的 AI 剧情任务模式：{options.Mode}");` | — | 4.0.0 | — |
| C-22 | 两种模式都写 `manifest.json`、`speaker-catalog.json`、`AI-INSTRUCTIONS.md`；仅 patch-empty 调用 `WritePatchSource` 生成 `source.jsonl`，append 模式返回的 source 路径为 null | repo:Services/AiStoryFillService.cs:167 | 一手已核 | `? WritePatchSource(packageDirectory, document, manifest.PatchFields)` | — | 4.0.0 | — |
| C-23 | 读取 `result.jsonl` 时，include 记录若 Tesxt 为空会被降为 Invalid 并追加 Error 级问题「include 记录的 Tesxt 不能为空。」 | repo:Services/AiStoryFillService.cs:514 | 一手已核 | `issues.Add(new AiStoryFillIssue(AiStoryFillIssueSeverity.Error, "include 记录的 Tesxt 不能为空。", lineNumber));` | — | 4.0.0 | — |
| C-24 | append 导入在保存前把当前 StoryDocument 备份为 `AIStoryFillBackups/story.document.before-<yyyyMMdd-HHmmssfff>-<PackageId>.json`；写文档或导入状态抛异常时用该备份覆盖还原并重新抛出 | repo:Services/AiStoryFillService.cs:311 | 一手已核 | `$"story.document.before-{DateTime.Now:yyyyMMdd-HHmmssfff}-{preview.Manifest.PackageId}.json");` | — | 4.0.0 | — |

- ① 对外入口/API：内部部分类 `AiStoryFillService` 的 `CreateTaskPackage`（`Services/AiStoryFillService.cs:37`、`:55`）、`CreateConfiguredTaskPackage`（`:77`）、`LoadImportPreview`（`:172`）、`ApplyImport`（`:221`）；UI 入口文件 `MainWindow.Workbench.AiStoryFill.cs`、协议定义 `AiStoryFillProtocol` 与 patch-empty 实现文件不在可读清单（见缺口）。
- ② 失败或降级分支：协议未开放时 `InvalidOperationException`（`Services/AiStoryFillService.cs:85-89`）；模式、修补字段、空章节、缺文档等校验异常（`:96-118`）；预览缺 manifest/source/result 时 `FileNotFoundException`（`:181-192`）；manifest 协议/版本/章节/字段校验记 Error（`:350-399`）；include 空文本、review 记录记 Error，未知说话人仅记 Warning（`:511-523`）；应用前校验 `CanImport`、章节代号、文档 SHA、锚点、已导入记录并抛异常（`:237-273`）；写盘失败用备份还原后重新抛出（`:320-329`）。
- ③ 默认值/常量/限制：固定文件名常量（`Services/AiStoryFillService.cs:14-19`）；manifest 校验 `SchemaVersion != 1` 或 `PackageType != "TFAC.AIStoryFill"` 记 Error（`:355`）；六参 `CreateTaskPackage` 默认协议版本 1（`:52`）；模式 trim 后小写、修补字段去空白去重（`:90-95`）；锚点取最后一行（`:121`）并记录文档 SHA-256（`:133`）；起始段落 `Math.Max(0, ...)`（`:134`）；result.jsonl 仅允许 `id / TalkChar / Tesxt / status / confidence` 五个属性（`:457-458`）；导入状态文件 `ai-story-import-state.json` 位于章节目录（`:306`）；生成的 AI-INSTRUCTIONS 模板声明只填 TalkChar/Tesxt、只输出 result.jsonl（`:641-643`）；allowedFields 必须等于协议字段（校验消息写 TalkChar/Tesxt，`:383-385`）。

## 缺口

- 保存链路实现未读：去抖计时器 `_storyEditSaveTimer`、`ScheduleStoryRowSave`、`StorySaveCoordinator` 的 `QueueSave` / `FlushAsync`、`StoryDocumentRepository.Load/Save/GetDocumentPath` 均不在可读清单；`MainWindow.Story.Todo.cs:435` 注释称「350 毫秒」，未见到对应常量。检索式：`rg -n "class StorySaveCoordinator|QueueSave\\(|FlushAsync\\(|class StoryDocumentRepository" -g "*.cs"`。
- 媒体播放实现未读：`MainWindow.Story.Media.cs`、`MainWindow.Story.Preview.Character.cs`、`MainWindow.Story.Preview.Preload.cs`、`MainWindow.Story.Speaker.cs`、`Services/StoryAudioPlaybackService.cs` 不在可读清单；BGM/环境音/语音/视频播放、音量、停止与立绘槽位布局无法核实。检索式：`rg -n "PlayCurrentStoryVoiceFromUiAsync|ApplyCurrentStoryRowMediaAndFunctionAsync|StopStoryEditorAudio|ScheduleStoryPreviewPreload" -g "*.cs"`。
- 选项与函数写入主流程未读：`MainWindow.Story.Functions.cs`、`MainWindow.Story.ChoiceEditor.cs`、`MainWindow.Story.AssetActions.cs`、`MainWindow.Story.FunctionChoices.cs`、`Services/StoryChoiceFunctionService.cs`、`Services/StoryFunctionService.cs` 不在可读清单；Custom 字段写入、编辑选项界面、更换素材入口、函数卡片结构无法核实。检索式：`rg -n "SaveChoiceFunctionDefinition|ShowStoryChoiceEditorAsync|ApplyStoryItemToggleExclusion|BuildStoryFunctionValueAsync" -g "*.cs"`。
- 文本体检规则未读：`Services/StoryPunctuationCheckService.cs`、`MainWindow.Story.Replacements.cs`、`MainWindow.Workbench.ChapterCheck.cs`、`Services/ChapterRepairService.cs` 不在可读清单；具体检测项、自动修复规则、章节级检查与一键修正无法核实。检索式：`rg -n "class StoryPunctuationCheckService|static .* Scan\\(|class ChapterRepairService|ChapterCheck" -g "*.cs"`。
- TODO 的 UI 与计时器未读：`MainWindow.xaml`、`ViewModels/StoryTodoRowViewModel.cs`、`Models/StoryTodoModels.cs`、`ScheduleStoryRowSave` 定义不在可读清单；面板绑定、完成勾选交互、保存计时器间隔无法核实。检索式：`rg -n "ScheduleStoryRowSave|StoryTodoRowViewModel|StoryTodoNote" -g "*.xaml" -g "*.cs"`。
- AI 补全的 UI、协议与 patch-empty 实现未读：`MainWindow.Workbench.AiStoryFill.cs`、`Services/AiStoryFillService.Patch.cs`、`Services/AiStoryFillProtocol.cs`、`Models/AiStoryFillModels.cs` 不在可读清单；UI 入口、协议版本与 AllowedFields 定义、patch-empty 导入流程、其 AI 说明生成差异无法核实。检索式：`rg -n "AiStoryFillService|LoadPatchPreview|ApplyPatchImport|class AiStoryFillProtocol" -g "*.cs"`。
- 待确认的内部不一致：`CreateConfiguredTaskPackage` 仅在 patch-empty 模式调用 `WritePatchSource`（`Services/AiStoryFillService.cs:166-168`），而 `LoadImportPreview` 对任意模式都先要求 `source.jsonl` 存在（`Services/AiStoryFillService.cs:185-188`）；append 模式下 `source.jsonl` 由谁生成在可读清单内无法确认。检索式：`rg -n "SourceFileName|source.jsonl|WritePatchSource" Services/AiStoryFillService*.cs MainWindow.Workbench.AiStoryFill.cs`。
- 默认素材与设置未读：`DefaultAssetService.EnsureDefaults` 的具体素材清单（`MainWindow.Story.cs:84-87` 仅见调用）与 `_appSettings.ShowFullStoryChapterLength` 的默认值不在可读清单。检索式：`rg -n "class DefaultAssetService|EnsureDefaults|ShowFullStoryChapterLength" -g "*.cs"`。
- 未实跑：以上全部为对源码的静态阅读（一手已核），未运行程序或测试；UI 按钮、绑定与运行期行为未做运行时验证（XAML 不在可读清单）。
