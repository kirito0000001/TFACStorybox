# wiki-collect-v2 采集草稿 M：项目发行信息 / 项目完成度

## 项目发行信息

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| M-01 | 发行信息文档的文件名常量为 project.release.json，Load/Save/GetPath 均把 FileName 传给 ProjectJsonFile | repo:Services/ProjectReleaseService.cs:17 | 一手已核 | `private const string FileName = "project.release.json";` | — | 4.0.0 | — |
| M-02 | 项目概览的 8 个发行信息行各有一个 Click 处理方法，标签行调用 ShowProjectTagsDialogAsync，其余行分别打开各自弹窗 | repo:MainWindow.ProjectRelease.cs:195 | 一手已核 | `private async void ProjectDetailTagsRow_Click(object sender, RoutedEventArgs e)` | — | 4.0.0 | — |
| M-03 | Load 在 result.Warning 非空时把警告记入 LastLoadWarning、调用 ToolboxLog.Warn 并返回空 ProjectReleaseDocument | repo:Services/ProjectReleaseService.cs:41 | 一手已核 | `ToolboxLog.Warn(result.Warning, result.Error);` | — | 4.0.0 | — |
| M-04 | Save 开头对 document 执行 ArgumentNullException.ThrowIfNull，传入 null 文档会抛出 ArgumentNullException | repo:Services/ProjectReleaseService.cs:56 | 一手已核 | `ArgumentNullException.ThrowIfNull(document);` | 有 | 4.0.0 | — |
| M-05 | SaveProjectReleaseDocument 调用 ProjectReleaseService.Save，把同一布尔结果交给 ToolboxDialog.SetAutoSaveStatus 并作为返回值 | repo:MainWindow.ProjectRelease.cs:190 | 一手已核 | `var saved = _projectReleaseService.Save(project, document);` | — | 4.0.0 | — |
| M-06 | 相关链接弹窗用 AutosaveDebouncer 延迟执行 Save，标题和 URL 的 TextChanged 调用 Schedule()，弹窗 finally 中 Flush() 后 Dispose() | repo:MainWindow.ProjectReleaseFreeText.cs:110 | 一手已核 | `saveDebouncer = new AutosaveDebouncer(DispatcherQueue, () => { Save(); });` | — | 4.0.0 | — |
| M-07 | 发行信息固定选项由 ProjectReleaseCatalog 常量给出：TagGroups 3 组、LanguageGroups 3 组、ContentTags 11 项、AgeRatings 5 档、BusinessModels 6 项、PlaytimePresets 5 档 | repo:Services/ProjectReleaseCatalog.cs:15 | 一手已核 | `public static readonly (string Group, string[] Items)[] TagGroups =` | — | 4.0.0 | — |
| M-08 | 发售日期选择变更时 ReleaseDate 写为 yyyy-MM-dd（InvariantCulture）字符串，清空日期写 null | repo:MainWindow.ProjectReleaseDetails.cs:224 | 一手已核 | `? newDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)` | — | 4.0.0 | — |

- ① 对外入口/API：概览行 Click 处理在 `MainWindow.ProjectRelease.cs:195`、`:200`、`:205`，`MainWindow.ProjectReleaseDetails.cs:17`、`:22`、`:27`，`MainWindow.ProjectReleaseFreeText.cs:15`、`:20`；服务侧 GetPath/Load/Save 在 `Services/ProjectReleaseService.cs:29`、`:34`、`:54`，最近读取警告在 `Services/ProjectReleaseService.cs:27`。
- ② 失败或降级分支：result.Warning 非空时 `Services/ProjectReleaseService.cs:38-42` 记 LastLoadWarning、写日志并返回空文档；弹窗用 `ToolboxDialog.BuildWarningText` 显示警告（`MainWindow.ProjectReleaseFreeText.cs:35`），概览把警告并入 8 行 tooltip（`MainWindow.ProjectRelease.cs:113-128`）；保存结果由 `MainWindow.ProjectRelease.cs:191` 传给状态文本。
- ③ 默认值/常量/限制：固定选项在 `Services/ProjectReleaseCatalog.cs:15`、`:32`、`:43`、`:54`、`:56`、`:62`；游玩时长下拉默认「未设置」，自定义标记 `CustomPlaytimeOption = "自定义…"`（`Services/ProjectReleaseCatalog.cs:72`，`MainWindow.ProjectReleaseDetails.cs:54`、`:60-64`）；日期留空显示「未定」（`MainWindow.ProjectRelease.cs:37-39`）；自定义名称按 `NameSeparators` 拆分重组（`Services/ProjectReleaseCatalog.cs:74-75`、`:109-118`）；空值及名称与 URL 均为空的链接在规整时被丢弃（`Services/ProjectReleaseService.cs:74-77`）。

**矛盾说明（M-04）**：`Services/ProjectReleaseService.cs:12` 的类注释称「读写不抛」，但同文件 `:56` 的 `Save` 对 `document` 调用 `ArgumentNullException.ThrowIfNull`，传入 null 时会抛出异常；类注释中「读坏文件先备份原文件」的备份动作在允许文件内也看不到调用（见缺口）。

## 项目完成度

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| M-09 | 概览的完成度行与当前状态行各有一个 Click 处理方法，均 await ShowProjectCompletionDialogAsync 打开同一设置弹窗 | repo:MainWindow.ProjectCompletion.cs:209 | 一手已核 | `await ShowProjectCompletionDialogAsync();` | — | 4.0.0 | — |
| M-10 | 自动估算四项权重常量为：剧情字数 35、素材数量/素材新增 30、配音 25、本地化 10 | repo:Services/ProjectCompletionService.cs:23 | 一手已核 | `public const int StoryWeight = 35;` | — | 4.0.0 | — |
| M-11 | 综合值只取 HasData 为真的分项：先求这些分项的权重和 activeWeight，再按权重求和后除以 activeWeight 并夹到 0–100；无有数据分项时为 null | repo:Services/ProjectCompletionService.cs:103 | 一手已核 | `var active = components.Where(component => component.HasData).ToList();` | — | 4.0.0 | — |
| M-12 | 配音目标 VoicePercent 归一化只保留大于 0 的值并夹到 1–100，否则归 null | repo:Models/ProjectCompletionModels.cs:115 | 一手已核 | `return value is > 0 ? Math.Clamp(value.Value, 1, 100) : null;` | — | 4.0.0 | — |
| M-13 | 加载章节时单章出现 IOException、InvalidDataException、FormatException、UnauthorizedAccessException 或 JsonException 会被逐章捕获，写 ToolboxLog.Warn 后跳过该章 | repo:Services/ProjectCompletionService.cs:129 | 一手已核 | `catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or JsonException)` | — | 4.0.0 | — |
| M-14 | 素材目录扫描出现所列异常时，素材分项返回 Percent=null、Detail 为「素材目录读取失败」的降级分项 | repo:Services/ProjectCompletionService.cs:248 | 一手已核 | `return new ProjectCompletionComponent("assets", label, AssetReferenceWeight, null, "素材目录读取失败");` | — | 4.0.0 | — |
| M-15 | 持续更新型且 StageChapterCode 为空白时，EvaluateCore 直接返回 BuildMissingStageEvaluation() 构造的四个 null 分项与 null 综合值 | repo:Services/ProjectCompletionService.cs:79 | 一手已核 | `return BuildMissingStageEvaluation();` | — | 4.0.0 | — |
| M-16 | 完成度弹窗只有在 confirmed 为真且当前项目路径未变时才调用 _projectWorkspaceService.UpdateProjectCompletion 写回；确认值为假时直接 return，不做保存 | repo:MainWindow.ProjectCompletion.cs:379 | 一手已核 | `var saved = _projectWorkspaceService.UpdateProjectCompletion(_currentProject, updatedCompletion);` | — | 4.0.0 | — |

- ① 对外入口/API：概览完成度行与当前状态行统一进入 `ShowProjectCompletionDialogAsync`（`MainWindow.ProjectCompletion.cs:207-215`、`:251`）；自动估算入口 `ProjectCompletionService.Evaluate`（`Services/ProjectCompletionService.cs:54`），`:60-63` 用 `_evaluateGate` 串行；设置保存调用 `_projectWorkspaceService.UpdateProjectCompletion`（`MainWindow.ProjectCompletion.cs:379`）。
- ② 失败或降级分支：单章读失败跳过并 Warn（`Services/ProjectCompletionService.cs:129-133`）；素材目录异常降级为 null 分项（`Services/ProjectCompletionService.cs:245-249`）；后台估算异常时移除缓存并把概览显示为「计算失败」（`MainWindow.ProjectCompletion.cs:72-75`、`:152-153`）；写回抛 IOException/UnauthorizedAccessException 时弹「保存项目完成度失败」（`MainWindow.ProjectCompletion.cs:403-410`）；预览异常只记日志，`BuildAutoEstimatePanel(null)` 显示「暂不可用」（`MainWindow.ProjectCompletion.cs:293-296`、`:655`）。
- ③ 默认值/常量/限制：权重 35/30/25/10（`Services/ProjectCompletionService.cs:23-29`）；各项达成率夹到 0–100 后参与加权（`Services/ProjectCompletionService.cs:157`、`:239`、`:463`、`:510`）；目标数小于等于 0 或为空即不参与（`Models/ProjectCompletionModels.cs:108-116`）；设置默认 Kind=finite、Source=auto、CurrentState=production（`Models/ProjectCompletionModels.cs:131-138`），认不出的 Kind/Source 回落默认（`Models/ProjectCompletionModels.cs:163-164`）；持续更新型无阶段时四项 Percent 与综合值均为 null（`Services/ProjectCompletionService.cs:77-79`、`:567-577`）；弹窗目标框最小 0、百分比框最大 100、空值占位「无」（`MainWindow.ProjectCompletion.cs:604-620`）；改动只触发预览重算，点「保存」才写回，无自动保存（`MainWindow.ProjectCompletion.cs:344-355`、`:363-379`）。

## 缺口

- JSON 实际路径前缀与原子写：`Services/ProjectReleaseService.cs:31` 调 `ProjectJsonFile.GetPath(project, FileName)`，`:57` 调 `ProjectJsonFile.Save`；`Tools/` 前缀与“先写临时文件再替换”未在允许文件内确认（`Models/ProjectReleaseModels.cs:6`、`Services/ProjectReleaseService.cs:53` 仅为注释说法）。检索式：`rg -n "class ProjectJsonFile|GetPath\(|File\.Replace|WriteAllText" -g "*.cs"`。
- 损坏文件自动备份：`Services/ProjectReleaseService.cs:12-13` 注释称先备份原文件（`ProjectDataRecoveryService`），但备份调用不在允许清单内，未能一手核实。检索式：`rg -n "ProjectDataRecoveryService|LastLoadWarning" -g "*.cs"`。
- 防抖与弹窗组件细节：`AutosaveDebouncer` 的间隔与 `Schedule/Flush/CancelPending` 语义、`ChecklistEditor` 的选中与自定义规则、`ToolboxDialog.BuildWarningText/BuildAutoSaveStatusText/ShowAsync` 的参数与文案，均不在允许文件内。检索式：`rg -n "class AutosaveDebouncer|class ChecklistEditor" -g "*.cs"`。
- 完成度设置的实际落盘：`Models/ProjectCompletionModels.cs:120` 注释称存 `Tools/project.meta.json` 的 `Completion` 对象，但 `ProjectWorkspaceService.UpdateProjectCompletion` 实现不在允许清单内，字段写入与损坏处理未核实。检索式：`rg -n "UpdateProjectCompletion|Completion" Services/ProjectWorkspaceService.cs`。
- 完成度统计的数据源实现：`ProjectWorkspaceService.GetChapters`、`StoryDocumentRepository`、`ProjectTextDataService.ReadVoiceMap/ReadLocalization`、`VoiceTrackSettingsStore.Read`、`CharacterWorkspaceService`、`DefaultAssetService.IsProtectedDefault` 被调用但不在允许清单内，其默认素材、别名与语言口径无法确认。检索式：`rg -n "IsProtectedDefault|ReadVoiceMap|ReadLocalization|ResolveCharacter" -g "*.cs"`。
- 完成度概览控件 `ProjectDetailCompletionRow`、`ProjectDetailStatusRow` 及 8 个发行信息行的 XAML 与事件绑定不在允许文件内，入口可见性、禁用条件未核实。检索式：`rg -n "ProjectDetailCompletionRow|ProjectDetailTagsRow" -g "*.xaml" -g "*.cs"`。
- 未实跑：任务禁止构建、运行与测试，本稿没有运行输出、界面截图或测试结果，行为只到源码字面量层面。测试覆盖检索式：`rg -n "ProjectReleaseService|ProjectCompletionService" -g "*Test*.cs"`。
- 冲突待核：M-04 涉及的「读写不抛」在 `ProjectJsonFile` 内部 IO 路径是否成立无法核实（该类不在允许文件内）。
