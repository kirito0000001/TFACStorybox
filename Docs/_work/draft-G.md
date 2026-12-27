# draft-G

## 文本工具、语音映射与本地化（Q3）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| G-01 | 进入文本分区前先调用 `_storySaveCoordinator.FlushAsync()` 落盘当前剧情修改，再读取章节表格 | repo:MainWindow.TextTable.cs:56 | 一手已核 | `await _storySaveCoordinator.FlushAsync();` | — | 4.0.0 | — |
| G-02 | 语音映射文件名为 `story.voice-map.json`，本地化文件名为 `story.localization.json`，两者都放在项目下 `Tools` 目录 | repo:Services/ProjectTextDataService.cs:13 | 一手已核 | `private const string VoiceMapFileName = "story.voice-map.json";` | — | 4.0.0 | — |
| G-03 | 本地化表格文本框触发 `TextChanged` 且 `_currentProject` 非空时立即调用 `WriteLocalization` 写盘 | repo:MainWindow.Workbench.TextTool.cs:882 | 一手已核 | `_projectTextDataService.WriteLocalization(_currentProject, _projectLocalizationState);` | — | 4.0.0 | — |
| G-04 | 替换预览上限常量 `MaxReplacePreview` 为 200 条 | repo:Services/TextTableService.Replace.cs:13 | 一手已核 | `public const int MaxReplacePreview = 200;` | — | 4.0.0 | — |
| G-05 | 替换前任一章节备份失败即报「为安全起见一处都没改」并返回替换 0 行，不进入逐章改写 | repo:Services/TextTableService.Replace.cs:209 | 一手已核 | `error = $"备份 {chapter.Code} 失败，为安全起见一处都没改：{exception.Message}";` | — | 4.0.0 | — |

① 对外入口/API：`ShowTextTablePage()` 与 `LoadTextTableAndShowAsync(int)`（MainWindow.TextTable.cs:37,48）；`TextTablePage.Initialize(...)` 与事件 `ChapterChanged / OpenRowRequested / TextSaved / OpenVoiceRequested / SetVoiceRequested`（Controls/TextTablePage.xaml.cs:200-215,225）；文本工具/本地化共用 `OpenProjectTextTool(ProjectTextToolMode, ChapterInfo, bool)`（MainWindow.Workbench.TextTool.cs:47）；`LoadRows / LoadAllRows`（Services/TextTableService.cs:46,75）；`BuildReplacePreview / ApplyReplace / RestoreBackups`（Services/TextTableService.Replace.cs:45,169,276）；`ReadVoiceMap / WriteVoiceMap / ReadLocalization / WriteLocalization`（Services/ProjectTextDataService.cs:115,121,169,174）。

② 失败或降级分支：打开文本分区前 flush 失败则提示「没能打开文本分区」并返回（MainWindow.TextTable.cs:59-66）；`LoadAllRows` 捕获单章 IOException、InvalidDataException、FormatException、UnauthorizedAccessException、JsonException 后跳过该章并写入 `failedChapters`（Services/TextTableService.cs:100-120）；语音/本地化用的 `LoadTextRows` 遇任一章节异常则整批抛出、不返回半截行（Services/ProjectTextDataService.cs:56-59）；`ReadJson` 读或解析异常时记警告并返回 `default`（Services/ProjectTextDataService.cs:210-213）；替换前备份失败返回 0 行且错误文案写明一处未改（Services/TextTableService.Replace.cs:206-211）；替换中途异常返回已替换行数并提示可撤销（Services/TextTableService.Replace.cs:257-263）。

③ 默认值/常量/限制：搜索命中上限 `MaxSearchHits = 2000`（Services/TextTableService.cs:31）；搜索输入防抖 150 ms（Controls/TextTablePage.xaml.cs:23）；正则匹配超时 200 ms、非法表达式记警告并返回 null 按普通文本处理（Services/TextTableService.cs:236-244）；替换预览上限 200 条、超出置 `truncated = true` 并停止收集（Services/TextTableService.Replace.cs:13,68-71）；单行编辑撤销栈上限 100 步（Controls/TextTablePage.xaml.cs:151）；本地化页首帧铺 40 行、之后每帧 20 行（MainWindow.Workbench.TextTool.cs:528,531）；本地化输入空白时移除该行键、非空时写入（MainWindow.Workbench.TextTool.cs:871-878）；`WriteVoiceMap` 把项目内绝对路径写成相对路径、项目外保持绝对路径（Services/ProjectTextDataService.cs:157-163）；语音映射/本地化 JSON 位于 `Tools/`（Services/ProjectTextDataService.cs:12-14,189-197）；同项目重进保留搜索词、换项目清空（Controls/TextTablePage.xaml.cs:282-285）；文本页语音标识默认 `_voiceLanguage = null`、`_voiceMark = None`（Controls/TextTablePage.xaml.cs:117,252-253）。

## 语音试听、检查与批量规整（Q3）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| G-06 | 语音模式表头调用开启 `includeVoicePreview: true` 与 `includeLoudness: true`，表格包含「试听」和响度列 | repo:MainWindow.Workbench.TextTool.cs:666 | 一手已核 | `includeVoicePreview: true,` | — | 4.0.0 | — |
| G-07 | 章节语音文件由递归枚举目录下全部 `*.wav` 得到，并按文件名不区分大小写排序 | repo:MainWindow.VoiceTool.cs:335 | 一手已核 | `.EnumerateFiles(folderPath, "*.wav", SearchOption.AllDirectories)` | — | 4.0.0 | — |
| G-08 | 响度判定偏差不超过容差一半判 Pass，超过一半但不超过容差判 Near，超出判 Off | repo:Services/Audio/VoiceLoudnessCompliance.cs:71 | 一手已核 | `if (delta <= toleranceLu * 0.5d)` | — | 4.0.0 | — |
| G-09 | 规整成功产出临时文件后以 `File.Move(..., overwrite: true)` 覆盖原音频 | repo:Services/Audio/VoiceBatchProcessor.cs:349 | 一手已核 | `File.Move(temporaryPath, filePath, overwrite: true);` | — | 4.0.0 | — |
| G-10 | 规整前测量结果不可用（`IsUsable` 非 true）时返回失败并跳过该文件，原文件不改动 | repo:Services/Audio/VoiceBatchProcessor.cs:320 | 一手已核 | `return Failure(filePath, null, "没有量出响度，已跳过（原文件未改动）", TailLines(probe.Output, 3));` | — | 4.0.0 | — |

① 对外入口/API：语音/本地化共用 `OpenProjectTextTool`（MainWindow.Workbench.TextTool.cs:47）；语音模式才显示过滤、设置、轨、`VoiceLoudnessCheckButton`、`VoiceLoudnessNormalizeButton`（MainWindow.Workbench.TextTool.cs:595-602）；语音表头开「试听」与响度列（MainWindow.Workbench.TextTool.cs:664-667）；`VoiceBatchProcessor.MeasureAsync`、`NormalizeAsync`、`NormalizePeakAsync`（Services/Audio/VoiceBatchProcessor.cs:49,96,212）；`VoiceLoudnessCompliance.Evaluate`（Services/Audio/VoiceLoudnessCompliance.cs:26）；试听相关字段 `_voicePreviewButtons`、`_voicePlayingRowId`、`_voicePreviewPaused`、`_voiceProgressTimer`（MainWindow.VoiceTool.cs:71-94）。

② 失败或降级分支：找不到 ffmpeg 时弹「没有找到 ffmpeg」对话框并给出随包目录与设置入口，返回 null（MainWindow.VoiceTool.cs:442-456）；单文件测量异常或量不出仅记警告并返回 null，其余文件继续（Services/Audio/VoiceBatchProcessor.cs:70-85），`Evaluate` 对 null 测量以 NaN 占位且响度判 Off、峰值判 Over（Services/Audio/VoiceLoudnessCompliance.cs:41,64-67,85-87）；规整写失败或产物 ≤ 44 字节时删除临时件并返回失败（Services/Audio/VoiceBatchProcessor.cs:335-345）；取消时删除临时件后重新抛出（Services/Audio/VoiceBatchProcessor.cs:364-368）；测量不可用则跳过且原文件不动（Services/Audio/VoiceBatchProcessor.cs:318-321）。

③ 默认值/常量/限制：批量并发上限 `MaxConcurrentFiles = 3`（Services/Audio/VoiceBatchProcessor.cs:24）；单文件超时 10 分钟（Services/Audio/VoiceBatchProcessor.cs:27，`PerFileTimeout`）；临时文件后缀 `.galvoice-tmp.wav`（Services/Audio/VoiceBatchProcessor.cs:30）；同类一致性容差 `ConsistencyToleranceLu = 2.0` LU（Services/Audio/VoiceLoudnessCompliance.cs:18）；可用样本少于 2 判 NotApplicable，一致性极差上限为容差 ×2（Services/Audio/VoiceLoudnessCompliance.cs:110-121）；语音文件按 `*.wav` 递归枚举（MainWindow.VoiceTool.cs:335）；行视觉回收池常量 `VoiceRowPoolRowRatio = 0.1`、`VoiceRowPoolMinCapacity = 32`、`VoiceRowPoolMaxCapacity = 160`（MainWindow.VoiceTool.cs:118-120）；常量 `CinematicLightFilter` 写死 highpass、EQ、deesser、acompressor、`loudnorm=I=-12:TP=-3`、alimiter 链（MainWindow.VoiceTool.cs:348-356）；注释称规整落盘一律 48 kHz / 16 bit，代码取 `VoiceAudioFormat.SampleRate`（Services/Audio/VoiceBatchProcessor.cs:323-326）。

## 缺口

- 试听播放与暂停的具体实现（MediaPlayer、进度推进、起播看门狗）不在允许文件；本稿只确认语音表头「试听」列与 `_voicePreviewButtons`、`_voicePlayingRowId`、`_voicePreviewPaused`、`_voiceProgressTimer` 等状态字段存在（MainWindow.Workbench.TextTool.cs:664-667；MainWindow.VoiceTool.cs:71-94）。检索式：`rg -n "_voicePreviewPaused|_voiceProgressTimer|StartVoiceLoudnessPrefillTask|StopProjectVoicePreview" -g "*.cs"`。
- 「检查DB规范」「规整语音」按钮的点击处理器与整体流程不在允许文件；本稿只能确认按钮可见性开关、`MeasureAsync`/`NormalizeAsync`、判定规则与原子写实现（MainWindow.Workbench.TextTool.cs:595-602；Services/Audio/VoiceBatchProcessor.cs:49,96,318-349）。检索式：`rg -n "VoiceLoudnessCheckButton|VoiceLoudnessNormalizeButton" -g "*.cs"`。
- 文本分页的搜索与替换 UI 流程（`ApplySearchAsync`、替换确认、`UndoReplaceButton`）在其它 partial 中；本稿只能确认搜索防抖常量、搜索事件字段、`MaxSearchHits` 常量、替换服务实现与撤销入口（Controls/TextTablePage.xaml.cs:23,225,291-304；Services/TextTableService.cs:31；Services/TextTableService.Replace.cs:45,169,276）。检索式：`rg -n "ApplySearchAsync|UndoReplaceButton|MaxSearchHits" -g "*.cs"`。
- `_selectedLocalizationLanguage` 的初始默认值、可选语种来源，以及 `ProjectVoiceMapState`、`ProjectLocalizationState` 的字段与 JSON 结构不在允许文件；本稿只能确认缺语种时会新建空映射（MainWindow.Workbench.TextTool.cs:798-807）。检索式：`rg -n "_selectedLocalizationLanguage|class ProjectLocalizationState|class ProjectVoiceMapState" -g "*.cs"`。
- 规整的目标格式与 loudnorm 参数由 `VoiceAudioFormat`、`AudioFfmpegArguments` 与 `VoiceLoudnessPreset` 定义，均不在允许文件；本稿只确认代码取 `VoiceAudioFormat.SampleRate`、注释称 48 kHz / 16 bit，且 `VoiceLoudnessPreset.GameDialogue` 被响度染色引用（Services/Audio/VoiceBatchProcessor.cs:323-326；MainWindow.VoiceTool.cs:309-311）。检索式：`rg -n "class VoiceAudioFormat|BuildWritePass|GameDialogue" -g "*.cs"`。
- 本地化/语音映射写盘失败时的界面降级不在允许文件：`WriteJson` 本身不捕获异常，只有 `ReadJson` 捕获并降级为空数据（Services/ProjectTextDataService.cs:199-229）；调用方是否另行提示无法确认。检索式：`rg -n "WriteLocalization\\(|WriteVoiceMap\\(" -g "*.cs"`。
- 当前语种与语音设置的存储实现不在允许文件；MainWindow.VoiceTool.cs:38 注释称语种来自 `Tools/voice.settings.json`，代码只体现 `_voiceTrackSettings.GetActiveLanguage()` 与 `GetStoryPlaybackLanguage()`（MainWindow.VoiceTool.cs:39,42）。检索式：`rg -n "class VoiceTrackSettingsStore|voice.settings.json" -g "*.cs"`。
- `LoadAllRows` 的 `failedChapters` 在界面何处提示、是否计入统计，调用方不在允许文件（本稿只确认异常时收集该列表，Services/TextTableService.cs:75-131）。检索式：`rg -n "failedChapters|LoadAllRows\\(" -g "*.cs"`。
