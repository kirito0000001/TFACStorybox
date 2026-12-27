# 采集子代理 J 草稿：工具箱音频规整与运行日志

只读源码核对；未构建、未运行、未做测试。版本 `4.0.0` 为派单给定，本次未从源码核实。

## 工具箱音频规整

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| J-01 | 工具箱音频规整页由宿主私有入口 `ShowAudioToolPage` 设置回调后，调用 `ShowShellPage` 切到该页 | repo:MainWindow.AudioTool.cs:41 | 一手已核 | `ShowShellPage(AudioNormalizePage, ToolboxNavItem);` | — | 4.0.0 | — |
| J-02 | 内置口径集合 `AudioNormalizeProfiles.All` 固定包含 5 项（Voice、BgmWithSlider、BgmWithoutSlider、SeStory、SeSystem）；Custom 由工厂另建，不在 All 中 | repo:Services/Audio/AudioNormalizeService.cs:92 | 一手已核 | `[Voice, BgmWithSlider, BgmWithoutSlider, SeStory, SeSystem];` | — | 4.0.0 | — |
| J-03 | 服务层 `MeasureAsync` 把文件列表和 `profile.Preset` 交给 `_batch.MeasureAsync`，随后用 `Judge(profile, item)` 为每项生成 AudioNormalizeItem | repo:Services/Audio/AudioNormalizeService.cs:159 | 一手已核 | `.MeasureAsync(ffmpegPath, files, profile.Preset, progress, cancellationToken)` | — | 4.0.0 | — |
| J-04 | `VoiceLoudnessCompliance.ClassifyLoudness` 只在差值绝对值不超过半个容差时判 Pass，不超过整个容差判 Near，其余判 Off；测量值或目标为 NaN、容差小于等于 0 时判 Off | repo:Services/Audio/VoiceLoudnessCompliance.cs:71 | 一手已核 | `if (delta <= toleranceLu * 0.5d)` | — | 4.0.0 | — |
| J-05 | `AudioNormalizeService.Judge` 对 PeakOnly 口径不看 LUFS：测量不可用判 Unmeasurable，PeakVerdict.Over 判 PeakOver，真峰值余量小于等于 0.5 dB 判 Near，否则判 Pass | repo:Services/Audio/AudioNormalizeService.cs:345 | 一手已核 | `return item.PeakHeadroomDb <= 0.5d` | — | 4.0.0 | — |
| J-06 | 服务层 `NormalizeAsync` 按 `profile.PeakOnly` 选择峰值规整链或常规规整链；逐条 outcome 重新调 `VoiceLoudnessCompliance.Evaluate` 判定，失败项判 Unmeasurable，FailureReason 缺省为「规整失败」 | repo:Services/Audio/AudioNormalizeService.cs:176 | 一手已核 | `var result = profile.PeakOnly` | — | 4.0.0 | — |
| J-07 | `PrepareInputsAsync` 把非 WAV 转到同目录 `<stem>.wav`（重名追加 `-N`）并保留原文件；不合规 WAV 用临时文件转换后覆盖原路径；单文件转换异常计 failed、写 ToolboxLog.Warn 并把原路径继续带入后续测量 | repo:Services/Audio/AudioNormalizeService.cs:251 | 一手已核 | `var target = Path.Combine(folder, stem + ".wav");` | — | 4.0.0 | — |
| J-08 | `BackupFiles` 逐文件备份到源目录 `_AudioNormalizeBackups/<timestamp>/`，同名冲突追加 `-N` 且 `overwrite:false`；IOException 或 UnauthorizedAccessException 写 Warn 后继续，不中断整批 | repo:Services/Audio/AudioNormalizeService.cs:298 | 一手已核 | `var backupFolder = Path.Combine(folder, "_AudioNormalizeBackups", timestamp);` | 有：`Controls/AudioNormalizePage.xaml.cs:510` 注释称「没有回退点就不动手」，但 `:511-518` 未检查 `backups.Count` 即继续规整 | 4.0.0 | — |
| J-09 | `CheckButton_Click` 对 `OperationCanceledException` 单独捕获并只更新完成进度为「已取消」；其他异常才同时写 Error 日志并弹错误提示 | repo:Controls/AudioNormalizePage.xaml.cs:441 | 一手已核 | `catch (OperationCanceledException)` | — | 4.0.0 | — |
| J-10 | `FfmpegLocator.Resolve` 只要设置里给出了路径就只校验该路径：存在即 Found，不存在直接返回 ConfiguredPathMissing，不回落随包候选；只有未配置时才枚举随包候选 | repo:Services/Audio/FfmpegLocator.cs:92 | 一手已核 | `if (configured is not null)` | — | 4.0.0 | — |

- ① 对外入口/API：宿主 `ShowAudioToolPage` 注入页面回调后切到音频规整页（`MainWindow.AudioTool.cs:15,18-30,41`）；服务层公开 `MeasureAsync`/`NormalizeAsync`/`PrepareInputsAsync`/`BackupFiles`/`Judge`（`Services/Audio/AudioNormalizeService.cs:151,168,213,285,329`），ffmpeg 入口 `FfmpegLocator.Resolve`/`ProbeAsync`（`Services/Audio/FfmpegLocator.cs:89,130`）。
- ② 失败或降级分支：无文件/未检查/无可规整项仅提示，ffmpeg 为空直接返回（`Controls/AudioNormalizePage.xaml.cs:376,474,488,383,500`）；取消只更新进度、其他异常写 Error 日志并弹错（`:441-450,541-550`）；转换失败保留原路径继续、备份失败仅 Warn 后继续，测量或规整失败记 Unmeasurable（`Services/Audio/AudioNormalizeService.cs:266-272,314-317,331-334`）；文件锁目标跳过，ffmpeg 配置路径缺失不回落随包版本（`Controls/AudioNormalizePage.xaml.cs:397,483-495`；`Services/Audio/FfmpegLocator.cs:91-100`）。
- ③ 默认值/常量/限制：内置目标为语音 −18 LUFS、BGM −12/−24 LUFS、剧情/系统音效仅按峰值 −4.5/−8 dBTP，容差均 ±2（`Services/Audio/AudioNormalizeService.cs:30-37,45-50,58-63,71-76,83-89`）；自定义数值为 NaN 时回落 −18/2/−1（`Controls/AudioNormalizePage.xaml.cs:193-195`）；输出固定 `pcm_s16le`，loudnorm 链 LRA 目标 11，常规增益链限幅写死 0.89 而不读口径峰值，音效限幅夹在 0.0625–1（`Services/Audio/AudioFfmpegArguments.cs:19,87-88,144-152,175,196-198`）；探测超时 30 秒，随包目录 `Tools\Audio\ffmpeg`（`Services/Audio/FfmpegLocator.cs:64,71`）。

## 运行日志与诊断

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| J-11 | 运行日志 `LogFilePath` 由 LocalApplicationData 下的 `GalExcleTools/Logs` 与 `RuntimeLogFile.FileName` 拼接，指向 `runtime.log` | repo:MainWindow.Logging.cs:155 | 一手已核 | `Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),` | — | 4.0.0 | — |
| J-12 | `RotateIfNeeded` 在当前文件存在且非空时，若长度大于 maxBytes 或文件最后写入日期不等于 now.Date 就轮转；归档名使用文件自身的最后写入日期，未触发返回 null | repo:Services/RuntimeLogFile.cs:58 | 一手已核 | `var crossedDay = lastWrite.Date != now.Date;` | — | 4.0.0 | — |
| J-13 | 轮转归档默认保留上限常量 `DefaultMaxArchives` 为 5 | repo:Services/RuntimeLogFile.cs:25 | 一手已核 | `public const int DefaultMaxArchives = 5;` | — | 4.0.0 | — |
| J-14 | `AppendLine` 先创建目录，再以无 BOM UTF-8 追加一行；写入异常由空 `catch(Exception)` 全部吞掉，方法无返回值可报告失败 | repo:Services/RuntimeLogFile.cs:107 | 一手已核 | `File.AppendAllText(path, line + Environment.NewLine, Utf8NoBom);` | — | 4.0.0 | — |
| J-15 | `AppendLog` 在非 UI 线程只把自身递归调用交给 `DispatcherQueue.TryEnqueue` 后立即返回，不检查入队结果 | repo:MainWindow.Logging.cs:284 | 一手已核 | `DispatcherQueue.TryEnqueue(() => AppendLog(kind, message, exception));` | — | 4.0.0 | — |

- ① 对外入口/API：UI 日志入口 `AppendLog`（`MainWindow.Logging.cs:269`）；Service 门面 `ToolboxLog.Info/Warn/Error/SetSink`（`Services/ToolboxLog.cs:40-48`）；文件层 `RotateIfNeeded`/`AppendLine`/`ReadRunLines`/`ListArchives`（`Services/RuntimeLogFile.cs:38,71,86,99`）。
- ② 失败或降级分支：轮转异常被吞（`MainWindow.Logging.cs:176-183`）；`AppendLine` 与归档删除失败静默（`Services/RuntimeLogFile.cs:104-112,135-142`）；`ToolboxLog.Write` 无 sink 或 sink 抛错都丢弃（`Services/ToolboxLog.cs:51-65`）；非 UI 线程只 `TryEnqueue` 且不检查结果（`MainWindow.Logging.cs:282-285`）。
- ③ 默认值/常量/限制：日志名 `runtime.log`、归档前缀 `runtime-`、阈值 8 MiB、默认留 5 份、`maxArchives<=0` 抛错（`Services/RuntimeLogFile.cs:23-30,45-47,56-67`）；无 BOM UTF-8 追加（`:32,107`）；首次写前轮转一次（`MainWindow.Logging.cs:168-183`）；内存队列上限 300 条（`:296-305`）。

## 缺口

- `VoiceAudioFormat.ImportableExtensions` 的实际扩展名集合、`IsCanonicalWav` 的规范判定、`Convert` 的返回值与失败清理逻辑均不在可读清单内，无法确认；本页只见到元数据引用（`Controls/AudioNormalizePage.xaml.cs:66`）与文案列举（`:366`）。
- `VoiceBatchProcessor`、`VoiceLoudnessPreset`、`VoiceLoudnessMeasurement`、`VoicePeakTolerance.QuantizationDb` 不在可读清单内，无法确认规整是否真正就地覆盖、测量与取消在各文件间的传播、`IsUsable` 定义、峰值量化带数值及 `After` 测量来源。
- XAML 不可读，无法确认 `UnifyFormatsCheckBox`、`BackupCheckBox`、`OnlyNeedsFixCheckBox` 的初始勾选状态，自定义三个 NumberBox 的默认值、范围与步进，以及按钮启用/禁用逻辑。
- `ResolveFfmpegPathAsync` 的宿主实现不在可读清单内（`MainWindow.AudioTool.cs:19` 只把方法组传入），无法确认它是否调用 `FfmpegLocator.Resolve`、`ProbeAsync`，以及找不到时如何弹设置提示；`ShowAudioToolPage` 的用户侧触发控件也不可见。
- 组合根是否调用 `ToolboxLog.SetSink`、sink 的具体实现及是否再写入文件不可确认（仅见 `Services/ToolboxLog.cs:37-40,50-65`）；`MainWindow.Logging.cs` 中日志的落盘/内存队列与 `ToolboxLog` 的 sink 关系未在可读文件中出现。
- 受只读范围限制未构建、未运行、未做测试，本稿全部 15 条仅为源码逐字核对，不存在运行期证据。
- 版本号 `4.0.0` 来自派单说明，未在可读源码中核到版本声明。
