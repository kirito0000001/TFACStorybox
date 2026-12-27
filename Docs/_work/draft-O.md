# draft-O · AI 剧情填表（UI 工作流 / 协议与补丁）

## AI 剧情补全 · UI 工作流

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| O-01 | 工作流收到对话框 Primary 结果后调用 `ExportAiStoryFillTaskAsync(chapter, taskContent.CreateOptions())`。 | repo:MainWindow.Workbench.AiStoryFill.cs:40 | 一手已核 | `await ExportAiStoryFillTaskAsync(chapter, taskContent.CreateOptions());` | — | 4.0.0 | — |
| O-02 | 主按钮点击时若 `taskContent.CanExport` 为 false，则 `args.Cancel = true` 并调用 `taskContent.ShowValidation()`。 | repo:MainWindow.Workbench.AiStoryFill.cs:33 | 一手已核 | `args.Cancel = true;` | — | 4.0.0 | — |
| O-03 | 协议版本下拉中 V2 项「角色与立绘层（尚未开放）」设 `isEnabled: false`，V3 项「函数与剧情控制（尚未开放）」同样禁用；V1 可启用。 | repo:Views/AiStoryFillDialogContentFactory.cs:31 | 一手已核 | `_protocolBox.Items.Add(CreateProtocolItem("V2", "角色与立绘层（尚未开放）", 2, isEnabled: false));` | — | 4.0.0 | — |
| O-04 | 任务类型下拉提供「续写章节」（Tag=`append`）与「补齐已有内容」（Tag=`patch-empty`）两项。 | repo:Views/AiStoryFillDialogContentFactory.cs:41 | 一手已核 | `_modeBox.Items.Add(new ComboBoxItem { Content = "补齐已有内容", Tag = "patch-empty" });` | — | 4.0.0 | — |
| O-05 | 切换到 `patch-empty` 时 `_patchFieldsPanel` 设为可见、`_sourceStartBox` 禁用；非修补模式则面板隐藏、起点框启用。 | repo:Views/AiStoryFillDialogContentFactory.cs:135 | 一手已核 | `_patchFieldsPanel.Visibility = isPatch ? Visibility.Visible : Visibility.Collapsed;` | — | 4.0.0 | — |
| O-06 | 导入预览仅在对话框返回 Primary 且 `preview.CanImport` 为 true 时继续；否则提前返回。 | repo:MainWindow.Workbench.AiStoryFill.cs:99 | 一手已核 | `if (result != DialogResultKind.Primary` | — | 4.0.0 | — |
| O-07 | 导出任务包目录由所选文件夹加上 `TFAC-AI-Story-{safeCode}-{yyyyMMdd-HHmmss}` 拼成，`safeCode` 来自 `SanitizeBackupFileName(chapter.Code)`。 | repo:MainWindow.Workbench.AiStoryFill.cs:66 | 一手已核 | `var packagePath = Path.Combine(selectedFolder.Path, $"TFAC-AI-Story-{safeCode}-{DateTime.Now:yyyyMMdd-HHmmss}");` | — | 4.0.0 | — |

- ① 对外入口/API：工作流入口 `ShowAiStoryFillWorkflowAsync(ChapterInfo)`（`MainWindow.Workbench.AiStoryFill.cs:17`）用 `AiStoryFillDialogContentFactory.CreateTaskContent`（`Views/AiStoryFillDialogContentFactory.cs:159`）生成弹窗内容，标题「AI 剧情填表」、按钮「导出任务 / 取消 / 导入填写结果」（`MainWindow.Workbench.AiStoryFill.cs:22-27`）；Primary 走 `ExportAiStoryFillTaskAsync`（40），Secondary 走 `ImportAiStoryFillResultAsync`（44）。
- ② 失败或降级分支：主按钮校验失败取消点击并调用 `ShowValidation()`（`MainWindow.Workbench.AiStoryFill.cs:31-35`）；`PickAiStoryFillFolderAsync` 返回 null 时导出与导入直接返回（同文件 57-61、84-88）；预览结果非 Primary 或 `!preview.CanImport` 时返回（同文件 99-102）；工作流捕获异常后弹出 `InfoBarSeverity.Error`「AI 剧情填表失败」（同文件 47-50）。
- ③ 默认值/常量/限制：协议与任务类型下拉 `SelectedIndex = 0`（`Views/AiStoryFillDialogContentFactory.cs:28,38`）；「原稿起点」NaN 取 0 且下限 0（同文件 93-95）；`patch-empty` 未勾选 TalkChar/Tesxt 时 `CanExport` 为 false（同文件 97），校验文案「至少选择一个需要补齐的字段。」（同文件 62-65）；预览最多展开 300 条（同文件 180-187）；导出目录命名见 O-07（`MainWindow.Workbench.AiStoryFill.cs:66`）。

## AI 剧情补全 · 协议与补丁

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| O-08 | 协议 V1 定义：`IsImplemented: true`，Capabilities 为 `story.text`、`story.speaker`，AllowedFields 为 `TalkChar`、`Tesxt`。 | repo:Services/AiStoryFillProtocol.cs:15 | 一手已核 | `["story.text", "story.speaker"],` | — | 4.0.0 | — |
| O-09 | 协议 V2 的 AllowedFields 在 `TalkChar`、`Tesxt` 之外，按 `Chara1`/`Body1`/`Face1`/`Adorn1`/`Vfx1` 的形式加入 5 组立绘字段（Chara1–Chara5）。 | repo:Services/AiStoryFillProtocol.cs:24 | 一手已核 | `"Chara1", "Body1", "Face1", "Adorn1", "Vfx1",` | — | 4.0.0 | — |
| O-10 | `AiStoryFillTaskOptions` 默认 `ProtocolVersion = 1`、`Mode = "append"`、`SourceStartParagraph = 0`。 | repo:Models/AiStoryFillModels.cs:31 | 一手已核 | `public string Mode { get; set; } = "append";` | — | 4.0.0 | — |
| O-11 | `AiStoryFillImportPreview.CanImport` 要求 `PendingIncludeCount > 0`、`ReviewCount == 0`，且所有 Issues 的 Severity 均非 Error。 | repo:Models/AiStoryFillModels.cs:117 | 一手已核 | `public bool CanImport => PendingIncludeCount > 0 && ReviewCount == 0 &&` | — | 4.0.0 | — |
| O-12 | `WritePatchSource` 收集完修补源后若 `items.Count == 0`，抛 `InvalidDataException("当前章节没有符合所选字段的空白内容。")`。 | repo:Services/AiStoryFillService.Patch.cs:42 | 一手已核 | `throw new InvalidDataException("当前章节没有符合所选字段的空白内容。");` | — | 4.0.0 | — |
| O-13 | `ApplyPatchImport` 在写入每个 Include 项前，重算当前行的 `ComputePatchRowBaseline` 并与 `source.RowBaselineSha256` 做忽略大小写比较。 | repo:Services/AiStoryFillService.Patch.cs:125 | 一手已核 | `if (!string.Equals(ComputePatchRowBaseline(row), source.RowBaselineSha256, StringComparison.OrdinalIgnoreCase))` | — | 4.0.0 | — |
| O-14 | 保存文档或写入导入状态抛异常时，catch 中把备份文件复制回 `documentPath`（`overwrite: true`）并重新抛出。 | repo:Services/AiStoryFillService.Patch.cs:155 | 一手已核 | `File.Copy(backupPath, documentPath, overwrite: true);` | — | 4.0.0 | — |

- ① 对外入口/API：`AiStoryFillProtocol.GetDefinition(int)`（`Services/AiStoryFillProtocol.cs:7`）按 version 分支返回协议定义；V1/V2/V3 中仅 V1 的 `IsImplemented` 为 true，V2/V3 为 false（同文件 14、20、33），V3 追加 `story.functions` 能力与 `Custom` 字段（同文件 34、41）；修补流程入口为 `WritePatchSource` / `LoadPatchPreview` / `ApplyPatchImport`（`Services/AiStoryFillService.Patch.cs:13,58,88`）。
- ② 失败或降级分支：未知协议版本抛 `ArgumentOutOfRangeException`（`Services/AiStoryFillProtocol.cs:43`）；`source.jsonl` 条目无效或解析失败记 Error（`Services/AiStoryFillService.Patch.cs:188,193`）；`ApplyPatchImport` 在 `!CanImport`（92-95）、章节不匹配（96-99）、source 重读失败（103-106）、重复导入（113-116）、行基线变化（125-128）时抛异常；保存或写状态失败用备份回滚（153-156）；Review 记录记 Error（323-326），未知说话人仅记 Warning（327-330）。
- ③ 默认值/常量/限制：Manifest 默认 SchemaVersion=1、ProtocolVersion=1、Profile=`V1`、PackageType=`TFAC.AIStoryFill`、Mode=`append`（`Models/AiStoryFillModels.cs:9-17`），AllowedFields 默认 `TalkChar`/`Tesxt`（24）、PatchFields 默认空（25）、AiInstructionsFile=`AI-INSTRUCTIONS.md`（23）；补丁行基线为对 `StableId`、`TalkChar`、`Tesxt` 以 U+001F（源码写作 `'\u001f'`）连接后取 SHA-256 的十六进制（`Services/AiStoryFillService.Patch.cs:414-418`）；result 顶层允许字段为 `id`/`patch`/`status`/`confidence`/`sourceParagraph`（同文件 210-212）；补丁字段受 `Manifest.PatchFields` 限制（同文件 213、284-289）。

## 缺口

- 未获准读取服务主文件与其它文件，`CreateConfiguredTaskPackage`、`LoadImportPreview`、`ApplyImport`、`WriteJsonAtomic` 及 `SourceFileName`/`ResultFileName`/`ImportStateFileName` 的定义与写入行为未一手核对；主线补查检索式：`rg -n "CreateConfiguredTaskPackage|LoadImportPreview|ApplyImport|WriteJsonAtomic|SourceFileName|ResultFileName|ImportStateFileName" -g "*.cs"`。
- 备份目录与文件名只在 `Services/AiStoryFillService.Patch.cs:135-140` 见到生成；本清单内未见手动还原备份的 UI/API 入口，是否有其它入口待检索：`rg -n "AIStoryFillBackups|before-patch" -g "*.cs"`。
- 未运行程序（只读采集），对话框、预览列表与补丁预览的实际渲染和交互未自测；相关代码在 `Views/AiStoryFillDialogContentFactory.cs:164-254`。
- 允许的 5 个文件内无代码注释，未发现注释/代码冲突，全部条目 `矛盾 = —`。备注：任务对话框固定动作摘要「导入填写结果 / 读取 result.jsonl，预览后追加 TalkChar 与 Tesxt。」（`Views/AiStoryFillDialogContentFactory.cs:81-83`）在 `patch-empty` 下与补空字段的 `ApplyPatchImport` 行为（`Services/AiStoryFillService.Patch.cs:384-402`）表述不一致，按规则未记为注释/代码矛盾。
