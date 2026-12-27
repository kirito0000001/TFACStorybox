# draft-N · Story 媒体预览与素材字段（采集子代理 N）

## Story 媒体预览与角色槽位

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| N-01 | `PlayStoryVideoFunctionsAsync` 对 `Custom` 拆出的函数值逐个尝试解析，命中后调用 `PlayStoryVideoAsync`，随后立即 `return`：一句只处理第一个成功解析的视频下标，后续函数值不再处理。 | repo:MainWindow.Story.Media.cs:218 | 一手已核 | `await PlayStoryVideoAsync(paths[index]);`<br>`return; // 一句里只播第一个视频` | — | 4.0.0 | — |
| N-02 | 剧情视频播放器的 `MediaFailed` 事件经 `DispatcherQueue.TryEnqueue` 转回 UI 线程，先 `StopStoryVideoPlayback()`，再以 `InfoBarSeverity.Warning` 显示「视频播放失败」及 `args.ErrorMessage`。 | repo:MainWindow.Story.Media.cs:378 | 一手已核 | `StopStoryVideoPlayback();`<br>`ShowStoryStatus(InfoBarSeverity.Warning, "视频播放失败", args.ErrorMessage);` | — | 4.0.0 | — |
| N-03 | 立绘预加载对每条路径用 `GetStoryPreviewImageCacheKey(path, StoryCharacterPreviewDecodeWidth)` 生成缓存键；`_storyPreviewImageCache` 已含该键就跳过解码。 | repo:MainWindow.Story.Preview.Preload.cs:138 | 一手已核 | `var cacheKey = GetStoryPreviewImageCacheKey(path, StoryCharacterPreviewDecodeWidth);`<br>`if (_storyPreviewImageCache.ContainsKey(cacheKey))` | — | 4.0.0 | — |
| N-04 | 当前句命中 BGM 停止函数分支时，把 `_storyBgmPlaybackSuppressed` 置为 `true` 并调用 `PauseStoryBgm()`。 | repo:MainWindow.Story.Media.cs:446 | 一手已核 | `_storyBgmPlaybackSuppressed = true;`<br>`PauseStoryBgm();` | — | 4.0.0 | — |
| N-05 | 语音播放从 `_projectVoiceMapState.GetPath(rowKey, StoryVoiceLanguage)` 取当前语言的语音路径；路径为空或文件不存在时直接 `return`，不播放也不报错。 | repo:MainWindow.Story.Media.cs:58 | 一手已核 | `var voicePath = _projectVoiceMapState.GetPath(rowKey, StoryVoiceLanguage);`<br>`if (string.IsNullOrWhiteSpace(voicePath) ｜｜ !File.Exists(voicePath))` | — | 4.0.0 | — |
| N-06 | 环境音索引没有匹配到素材时，以 `InfoBarSeverity.Warning` 显示「环境音未播放」，文案为「Scene 索引 {rawIndex} 没有匹配到素材。」 | repo:MainWindow.Story.Media.cs:660 | 一手已核 | `ShowStoryStatus(InfoBarSeverity.Warning, "环境音未播放", $"Scene 索引 {rawIndex} 没有匹配到素材。");` | — | 4.0.0 | — |
| N-07 | 仅当该立绘位已记录的 previewKey 与新算出的 previewKey 相同且 `slot.Child` 非空时，`SetStoryCharacterPreviewAsync` 跳过重绘直接返回。 | repo:MainWindow.Story.Preview.Character.cs:128 | 一手已核 | `if (_storyCharacterPreviewKeys.TryGetValue(previewSlotIndex, out existingKey) &&`<br>`string.Equals(existingKey, previewKey, StringComparison.Ordinal) &&`<br>`slot.Child is not null)` | — | 4.0.0 | — |
| N-08 | `UpdateStorySpeakerButton` 固定按钮标签为「说话人」，局部变量 `name` 为空串时 Value 显示「（旁白）」、否则显示该名字；调试模式下把按钮设为只读。 | repo:MainWindow.Story.Speaker.cs:45 | 一手已核 | `StorySpeakerButton.Label = "说话人";`<br>`StorySpeakerButton.Value = string.IsNullOrEmpty(name) ? "（旁白）" : name;`<br>`StorySpeakerButton.IsReadOnly = _isStoryDebugModeEnabled;` | — | 4.0.0 | — |

### ① 对外入口/API
- 单句媒体统一入口 `ApplyCurrentStoryRowMediaAndFunctionAsync`（MainWindow.Story.Media.cs:417）；分媒体入口：语音 `PlayCurrentStoryVoiceFromUiAsync`（:45）、BGM `PlayCurrentStoryBgmFromUiAsync`（:152）、环境音 `PlayCurrentStorySceneFromUiAsync`（:627）、视频 `PlayStoryVideoFunctionsAsync`（:193）、总停 `StopStoryEditorAudio`（:674）。
- 音频播放服务 API：`PlayAsync`（Services/StoryAudioPlaybackService.cs:40）、`Pause`（:71）、`Stop`（:82）、`IsPlaying`（:26）、`PlaybackStateChanged`（:29）、`Volume`（:32）、`CurrentPath`（:38）。
- 说话人弹窗入口 `StorySpeakerButton_Click`（MainWindow.Story.Speaker.cs:50）、落盘应用 `ApplyStorySpeakerSelection`（:183）；立绘预热入口 `ScheduleStoryPreviewPreload`（MainWindow.Story.Preview.Preload.cs:21）。

### ② 失败或降级分支
- 视频：启动/准备阶段异常回调 `StopStoryVideoPlayback()` 并以 Error「视频播放失败」提示（MainWindow.Story.Media.cs:259-273）；MediaFailed 转 Warning（:375-379）；音轨同步/起播失败只 `ToolboxLog.Warn`（:251-254、:355-362）。
- 语音：文件缺失静默返回（MainWindow.Story.Media.cs:58-61）；`PlayAsync` 抛异常时显示 Error「语音播放失败」并写日志（:67-75）。
- BGM/环境音：无绑定素材库或无素材时 `StopStoryBgm()` + Warning「BGM未播放」（MainWindow.Story.Media.cs:590-604）；环境音无匹配时 `StopStoryScene()`，仅在 `rawIndex > 0` 或素材列表非空时 Warning（:655-662）。
- 播放服务与预加载：空路径/文件不存在→`Stop()` 且返回 false（Services/StoryAudioPlaybackService.cs:42-46）；同路径正在播放且 `restartCurrent=false` 返回 false（:48-54）；`MediaEnded`/`MediaFailed` 经 `ReportPlaybackStopped` 清零播放状态（:21-22、:102-108）；预加载异常全部吞掉（MainWindow.Story.Preview.Preload.cs:147-153）。

### ③ 默认值/常量/限制
- 预加载延迟 `StoryPreviewPreloadDelay = 250ms`（MainWindow.Story.Preview.Preload.cs:14）；注释称只预热立绘不预热背景，避免挤占 48 张缓存上限（:19，仅注释可见）。
- 可见角色槽位默认 3 个，Slot4/Slot5 复选框勾选各 +1（MainWindow.Story.Preview.Art.cs:152-166）；主视口默认取景锚点 `StorySlotPreviewAnchorY = 0.34`（:173）；槽位数 ≤3 时缩放 showFull 2.05 / 普通 4.4，4 个 1.85/3.85，5 个 1.7/3.4（:207-212）；说话人卡默认缩放 9.0（:193-204）。
- 播放器 `Volume` 用 `Math.Clamp(value, 0d, 1d)` 限制在 0–1（Services/StoryAudioPlaybackService.cs:32-36）；视频外挂音轨同步计时器间隔 500 ms（MainWindow.Story.Media.cs:387）、位置偏差 ≤80 ms 不校正（:350）；语音按钮空值文案「（旁白）」（MainWindow.Story.Speaker.cs:45）。

## 选项编辑与素材字段

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| N-09 | `ShowStoryChoiceEditorAsync` 在未传 `initialOptions` 或其中没有选项时，补一条文本与目标都为空的默认选项（`StoryChoiceEditorOption(string.Empty, string.Empty)`）。 | repo:MainWindow.Story.ChoiceEditor.cs:38 | 一手已核 | `var sourceOptions = initialOptions is { Count: > 0 }`<br>`? initialOptions`<br>`: [new StoryChoiceEditorOption(string.Empty, string.Empty)];` | — | 4.0.0 | — |
| N-10 | 「进入共通线」目标取 `Section > sourceSection` 且不在显式分支目标小节集合中的目标，按 `Section` 升序取第一个；找不到返回 null。 | repo:MainWindow.Story.ChoiceEditor.cs:358 | 一手已核 | `.Where(target => target.Section > sourceSection && !explicitSections.Contains(target.Section))`<br>`.OrderBy(target => target.Section)`<br>`.FirstOrDefault();` | — | 4.0.0 | — |
| N-11 | `BuildBgmActionRow` 按当前句的 `IsBgmSuppressed` 决定「更换BGM」置顶动作行文案：被抑制时「播放BGM」，否则「暂停BGM」。 | repo:MainWindow.Story.AssetActions.cs:320 | 一手已核 | `var label = _storyPersistentState.IsBgmSuppressed(_storyRows, _currentStoryRowIndex)`<br>`? "播放BGM"`<br>`: "暂停BGM";` | 有 | 4.0.0 | — |
| N-12 | 添加函数时若当前 `Custom` 非空，就用 `/` 把新函数值拼在原值后，再经 `ApplyStoryItemToggleExclusion(merged, functionValue, functions)` 处理并写回 `Custom`。 | repo:MainWindow.Story.Functions.cs:293 | 一手已核 | `var merged = string.IsNullOrWhiteSpace(currentValue) ? functionValue : $"{currentValue}/{functionValue}";`<br>`row.Set("Custom", ApplyStoryItemToggleExclusion(merged, functionValue, functions));` | — | 4.0.0 | — |
| N-13 | `ReplaceStoryFunctionValueAsync` 遇到 `IsChoiceFunctionTemplate` 为真的选项函数时显示 Warning「选项请用选项编辑器改」并直接返回，不改 `Custom`。 | repo:MainWindow.Story.Functions.cs:433 | 一手已核 | `ShowStoryStatus(InfoBarSeverity.Warning, "选项请用选项编辑器改", "这是选项函数，取值对应一组选项，请用「选项与分支」修改。");`<br>`return;` | — | 4.0.0 | — |
| N-14 | `ValidateForwardReplacement` 仅放行 `BGindex`、`BGM`、`Scene` 或 `IsCharacterLayerIndexField(fieldName)` 为真的字段。 | repo:Services/StoryAssetFieldService.cs:442 | 一手已核 | `if (fieldName is not ("BGindex" or "BGM" or "Scene") &&`<br>`!IsCharacterLayerIndexField(fieldName))` | — | 4.0.0 | — |
| N-15 | `ApplyForwardContiguousPlan` 在写入前逐句重校验素材索引仍等于 `plan.OriginalIndex`，不等则抛 `InvalidOperationException("连续素材替换范围已经变化，请重新选择素材。")`。 | repo:Services/StoryAssetFieldService.cs:171 | 一手已核 | `throw new InvalidOperationException("连续素材替换范围已经变化，请重新选择素材。");` | — | 4.0.0 | — |
| N-16 | `ChooseStoryAssetIndexAsync` 在连续更换素材成功后，以不 await 的即发即忘方式调用 `RefreshStoryMediaAfterAssetChangeAsync(fieldName)` 刷新媒体。 | repo:MainWindow.Story.AssetActions.cs:282 | 一手已核 | `_ = RefreshStoryMediaAfterAssetChangeAsync(fieldName);` | — | 4.0.0 | — |

N-11 矛盾双方定位：注释在 `repo:MainWindow.Story.AssetActions.cs:114-116` 称置顶动作行「目前只有 BGM 的『停止BGM』」；代码在 `repo:MainWindow.Story.AssetActions.cs:319-321` 按抑制状态返回「播放BGM」/「暂停BGM」两种文案，且选中动作行后分别走 `StartStoryBgmWithFunction` / `StopStoryBgmWithFunction`（`repo:MainWindow.Story.AssetActions.cs:155-164`）。

### ① 对外入口/API
- 选项编辑器 `ShowStoryChoiceEditorAsync`（MainWindow.Story.ChoiceEditor.cs:28）；确认返回 `StoryChoiceEditorResult(Options)`（:219-225）；取消、Esc、点遮罩返回 null（:227-238、:270-288）。
- 函数编辑：`ChooseStoryFunctionAsync`（MainWindow.Story.Functions.cs:255）、`RemoveStoryFunctionAsync`（:301）、`StoryFunctionRow_Click` 行菜单（:339）、`ReplaceStoryFunctionValueAsync`（:416）、`ClearStoryFunction`（:212）。
- 素材更换：`ChooseStoryAssetIndexAsync`（MainWindow.Story.AssetActions.cs:118）、`ChooseStorySoundEffectFunctionAsync`（:22）、`StoryTransitionRow_Click`（:498）；服务层 `BuildForwardContiguousPlan` / `BuildForwardContiguousValuePlan` / `BuildForwardContiguousCharacterSlotPlan` / `CreateClipboard`（Services/StoryAssetFieldService.cs:10、:200、:301、:397）。

### ② 失败或降级分支
- 编辑前 `CanEditStoryData()`、无当前文档或无行时静默 return（MainWindow.Story.Functions.cs:214、:257、:303；MainWindow.Story.AssetActions.cs:24、:124、:500）。
- 字段校验不支持时抛 `InvalidOperationException("素材字段不支持向后连续修改：{fieldName}")`（Services/StoryAssetFieldService.cs:442-446）；应用计划前范围/角色/服装变化分别抛「连续素材替换计划范围无效」「…范围已经变化，请重新选择素材」「…的角色范围已经变化」「…的服装范围已经变化」（:161-188）；立绘连续粘贴范围变化抛「连续粘贴立绘的范围已经变化，请重新复制」（:367-382）。
- 选项函数不允许在函数行改取值（MainWindow.Story.Functions.cs:354、:431-435）；特殊音效/转场函数卡缺失或没有可用分支时弹 Warning（MainWindow.Story.AssetActions.cs:32-39、:506-513、:532-538）。
- 换素材后的媒体刷新异常只 `AppendLog(LogKind.Error, "切换素材后的媒体刷新失败。", ex)`（MainWindow.Story.AssetActions.cs:302-305）；选项目标找不到时显示「目标小节已不存在」（MainWindow.Story.ChoiceEditor.cs:411-422）。

### ③ 默认值/常量/限制
- 选项初始为空补一条空选项（MainWindow.Story.ChoiceEditor.cs:37-39）；删到 0 条自动补 OptionKey 为 `A` 的空选项（:200-204）；选项键由 `StoryBranchService.GetOptionKey(index)` 生成（:44、:215）。
- 动作行下标取 `StoryAssetChoice.ActionIndex`（MainWindow.Story.AssetActions.cs:322）；注释称动作行号是负的（:311），但本批文件未见该常量数值定义。
- 注释称道具图开关（ItemShow / ItemOFF）互斥，先摘旧再追加（MainWindow.Story.Functions.cs:290-291），代码在添加/原位更换后都调用 `ApplyStoryItemToggleExclusion`（:293、:457）。
- 连续替换停止原因枚举为 `NoChange` / `DifferentValue` / `DifferentContext` / `EndOfChapter`（Services/StoryAssetFieldService.cs:495-501）；角色字段仅接受 `TalkChar` / `Chara1`–`Chara5`（:483-492）；图层索引字段为 `Talk` + `Body/Face/Adorn/Vfx` 或 `Body/Face/Adorn/Vfx` + `1`–`5`（:453-464）。

## 缺口

- 音频播放器实例 `_storyVoicePlayback`、`_storyBgmPlayback`、`_storyScenePlayback`、`_storySoundEffectPlayback` 的声明与 `StoryAudioPlaybackService(looping)` 构造参数不在本批 10 个文件内；在这 10 个文件内执行 `rg -n "new StoryAudioPlaybackService|_story(Bgm|Scene|Voice|SoundEffect)Playback"` 只命中 Media.cs 的调用点（如 :65、:614、:666）和抑制标志，未见字段声明，故 BGM/环境音/语音各自是否循环播放未核。
- 48 张图片缓存上限只出现在注释（MainWindow.Story.Preview.Preload.cs:19）；`rg -n "48" MainWindow.Story.Preview.Preload.cs` 仅命中该注释行，未找到常量定义。
- 视频混音 `ApplyMixerVolumes` 在 MainWindow.Story.Media.cs:319、:389 被调用，其音量定义不在这 10 个文件内；检索式 `rg -n "ApplyMixerVolumes"`（限这 10 个文件）只见调用点。
- `StoryFunctionService`（`ResolveSemantics`、`TryParseVideoIndex`、`IsSoundEffectFunctionTemplate` 等）、`StoryBranchService.GetOptionKey`、`StoryCharacterSlotService.MatchesClipboard`、`StoryRowInspectorService.ResolveAssetIndex` 等被调用实现均在允许范围外，本批只能确认调用点与返回值用途；检索式 `rg -n "ResolveSemantics|GetOptionKey|MatchesClipboard|ResolveAssetIndex"`（限这 10 个文件）只见调用。
- 未读取仓库其它文件，无法确认这些方法是否还有本批 10 个文件之外的调用入口或未展示分支。
