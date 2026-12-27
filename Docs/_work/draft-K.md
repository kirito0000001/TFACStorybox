# 子代理 K 采集草稿

## 音频素材管理与响度规整 · 补采

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| K-01 | ProfileFor 把音乐口径设为按响度判定：目标 −12 LUFS、容差 2 LU | repo:MainWindow.AssetLibrary.AudioLoudness.cs:113 | 一手已核 | `ByLoudness: true, TargetLufs: -12, LufsTolerance: 2,` | — | 4.0.0 | — |
| K-02 | BgmCheckButton_Click 在测不出电平时把状态文案写成「这条测不出电平（可能是纯静音或文件损坏）。」 | repo:MainWindow.AssetLibrary.AudioLoudness.cs:472 | 一手已核 | `SetBgmText(BgmStatusText, "这条测不出电平（可能是纯静音或文件损坏）。");` | — | 4.0.0 | — |
| K-03 | 音频规整滤镜的 alimiter 段设置 attack=12、release=50、level=false | repo:MainWindow.AssetLibrary.AudioLoudness.cs:811 | 一手已核 | `+ ":attack=12:release=50:level=false";` | — | 4.0.0 | — |
| K-04 | 规整时备份初始文件失败会写「备份初始文件失败，已中止」，删除已生成临时文件并返回 | repo:MainWindow.AssetLibrary.AudioLoudness.cs:845 | 一手已核 | `AppendLog(LogKind.Warning, $"规整{displayName}：{fileName} 备份初始文件失败，已中止");` | — | 4.0.0 | — |
| K-05 | 非项目自包含素材库的音频原始版路径为 DerivedDataRoot/BgmOriginals/<类别>/<文件名> | repo:MainWindow.AssetLibrary.AudioOriginals.cs:79 | 一手已核 | `: Path.Combine(library.DerivedDataRoot, "BgmOriginals", kindName);` | — | 4.0.0 | — |
| K-06 | BgmEchoButton_Click 的声效模拟在预设滤镜末尾统一追加 alimiter，attack=5、release=50、level=false | repo:MainWindow.AssetLibrary.AudioEffects.cs:181 | 一手已核 | `+ ":attack=5:release=50:level=false";` | — | 4.0.0 | — |
| K-07 | 音乐口径的 LRA 告警线为 7.5 LU、上限为 14 LU | repo:MainWindow.AssetLibrary.AudioLoudness.cs:116 | 一手已核 | `LraWarnLu: 7.5, LraMaxLu: 14,` | 有 | 4.0.0 | — |
| K-08 | PrepareInputsAsync 为非 WAV 另存同名 WAV 时，若目标已存在则改名为 <stem>-<序号>.wav | repo:Services/Audio/AudioNormalizeService.cs:255 | 一手已核 | `target = Path.Combine(folder, $"{stem}-{index++}.wav");` | — | 4.0.0 | — |

- **① 对外入口/API**：检查按钮 `BgmCheckButton_Click`（MainWindow.AssetLibrary.AudioLoudness.cs:413）、规整按钮 `BgmNormalizeButton_Click`（MainWindow.AssetLibrary.AudioLoudness.cs:723）、声效模拟按钮 `BgmEchoButton_Click`（MainWindow.AssetLibrary.AudioEffects.cs:141）、声音种类按钮 `BgmCategoryButton_Click`（MainWindow.AssetLibrary.AudioLoudness.cs:1044）；服务层 `AudioNormalizeService.MeasureAsync`（Services/Audio/AudioNormalizeService.cs:151）、`NormalizeAsync`（Services/Audio/AudioNormalizeService.cs:168）、`PrepareInputsAsync`（Services/Audio/AudioNormalizeService.cs:213）、`BackupFiles`（Services/Audio/AudioNormalizeService.cs:285）。
- **② 失败或降级分支**：检查测不出时规整按钮置只读并显示「无法规整」（MainWindow.AssetLibrary.AudioLoudness.cs:458-472）；规整取消按 `contentWritten` 分别提示「原文件未改动」或「新文件已写入，尚未复测」（MainWindow.AssetLibrary.AudioLoudness.cs:917-931）；备份失败中止并删除临时文件（MainWindow.AssetLibrary.AudioLoudness.cs:841-852）；ffmpeg/ffprobe 缺失分别抛异常（MainWindow.AssetLibrary.AudioProcess.cs:271-272、MainWindow.AssetLibrary.AudioProcess.cs:311-314）；loudnorm 无结果时退回 ebur128 真峰值，仍无峰则返回原结果（MainWindow.AssetLibrary.AudioProcess.cs:432-450）；服务层规整失败项判为 `Unmeasurable` 并带失败原因（Services/Audio/AudioNormalizeService.cs:196-203）。
- **③ 默认值/常量/限制**：音乐口径目标 −12 LUFS ±2、真峰值目标 −1/告警 −1.3/上限 −0.7 dBTP、LRA 7.5/14（MainWindow.AssetLibrary.AudioLoudness.cs:112-119）；音效可听度底线按种类 Impact −20/−18、Crowd −26/−24、Movement −28/−26、默认 −30/−28，环境音目标 −5.3 dBTP（MainWindow.AssetLibrary.AudioLoudness.cs:87-110）；仅非响度口径、时长 ≥1 s、LUFS 低于底线且补足增益大于峰值增益时采纳可听度补偿（MainWindow.AssetLibrary.AudioLoudness.cs:795-805）；位深 >16 用 `pcm_s24le`，否则 `pcm_s16le`（MainWindow.AssetLibrary.AudioProcess.cs:247-248）；限幅器响度口径固定 0.89，峰值口径 `10^((目标+0.1)/20)` 夹在 0.2–0.999（MainWindow.AssetLibrary.AudioProcess.cs:251-254）；输出统一 48 kHz，临时 WAV ≤44 字节判无效（MainWindow.AssetLibrary.AudioProcess.cs:280、MainWindow.AssetLibrary.AudioProcess.cs:289）；批量备份目录 `_AudioNormalizeBackups/<时间戳>/`（Services/Audio/AudioNormalizeService.cs:298）；允许文件中检索超时/并发关键词零命中（见缺口）。

## 视频素材管理与音轨处理 · 补采

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| K-09 | EnsureVideoAudioExtractedAsync 用 pcm_s16le、48000 Hz 抽取视频音轨（带 -vn） | repo:MainWindow.AssetLibrary.VideoNormalize.cs:61 | 一手已核 | `"-vn", "-c:a", "pcm_s16le", "-ar", "48000",` | — | 4.0.0 | — |
| K-10 | CheckVideoAudioAsync 在抽出的音轨 WAV 不存在时写「这条视频没有抽出的音轨。」并返回 | repo:MainWindow.AssetLibrary.VideoAudio.cs:226 | 一手已核 | `SetBgmText(VideoAudioStatusText, "这条视频没有抽出的音轨。");` | — | 4.0.0 | — |
| K-11 | 音轨规整增益由视频音轨口径的目标 LUFS 减去内存中的 _videoAudioLufs 得出 | repo:MainWindow.AssetLibrary.VideoAudio.cs:379 | 一手已核 | `var gain = VideoAudioLevelProfile.TargetLufs - lufs;` | — | 4.0.0 | — |
| K-12 | 音轨规整尚未写入内容时被取消，若本次新建了原始版备份则删除该备份 | repo:MainWindow.AssetLibrary.VideoAudio.cs:523 | 一手已核 | `if (!backupExistedBefore && File.Exists(backupPath))` | — | 4.0.0 | — |
| K-13 | 还原按钮用原始音轨备份原子替换当前音轨 WAV | repo:MainWindow.AssetLibrary.VideoAudio.cs:611 | 一手已核 | `await ReplaceFileAtomicallyAsync(backup, audioPath);` | — | 4.0.0 | — |
| K-14 | StripVideoAudioAsync 只复制视频流并去掉音轨（-map 0:v:0、-c:v copy、-an），不重编码画面 | repo:MainWindow.AssetLibrary.VideoNormalize.cs:120 | 一手已核 | `"-map", "0:v:0", "-c:v", "copy", "-an",` | — | 4.0.0 | — |
| K-15 | 非 H.264 MP4 转码参数为所选 H.264 编码器、preset medium、CRF 20、yuv420p | repo:MainWindow.AssetLibrary.VideoNormalize.cs:253 | 一手已核 | `"-c:v", h264Encoder, "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p",` | — | 4.0.0 | — |
| K-16 | 非项目自包含素材库的视频音轨原始版落在 DerivedDataRoot/VideoAudioOriginals 下 | repo:MainWindow.AssetLibrary.VideoOriginals.cs:139 | 一手已核 | `: Path.Combine(library.DerivedDataRoot, "VideoAudioOriginals");` | — | 4.0.0 | — |

- **① 对外入口/API**：音轨检查 `VideoAudioCheckButton_Click`（MainWindow.AssetLibrary.VideoAudio.cs:204，转调 `CheckVideoAudioAsync` MainWindow.AssetLibrary.VideoAudio.cs:209）、音轨规整 `VideoAudioNormalizeButton_Click`（MainWindow.AssetLibrary.VideoAudio.cs:337）、音轨还原 `VideoAudioRestoreButton_Click`（MainWindow.AssetLibrary.VideoAudio.cs:564）；视频规整 `NormalizeVideoFormatAsync`（MainWindow.AssetLibrary.VideoNormalize.cs:158），内部调用 `EnsureVideoAudioExtractedAsync`（MainWindow.AssetLibrary.VideoNormalize.cs:25）与 `StripVideoAudioAsync`（MainWindow.AssetLibrary.VideoNormalize.cs:96）；编码器探测 `ResolveVideoH264EncoderAsync`（MainWindow.AssetLibrary.VideoNormalize.cs:421）。
- **② 失败或降级分支**：抽出的音轨不存在时检查返回并提示「这条视频没有抽出的音轨。」（MainWindow.AssetLibrary.VideoAudio.cs:222-230）；音轨规整要求 WAV 存在且 `_videoAudioLufs` 非 NaN（MainWindow.AssetLibrary.VideoAudio.cs:351-354），无有效产物或备份失败均不改原音轨（MainWindow.AssetLibrary.VideoAudio.cs:396-428）；取消时若已写入则提示「已规整，但取消时复测未完成」（MainWindow.AssetLibrary.VideoAudio.cs:506-521），未写入则清理本次新备份并恢复按钮（MainWindow.AssetLibrary.VideoAudio.cs:523-533）；视频规整在抽轨失败（MainWindow.AssetLibrary.VideoNormalize.cs:186-200）、目标 MP4 已存在（MainWindow.AssetLibrary.VideoNormalize.cs:209-216）、缺 H.264 编码器（MainWindow.AssetLibrary.VideoNormalize.cs:221-229）、备份失败（MainWindow.AssetLibrary.VideoNormalize.cs:234-241）、转码产物 ≤1024 字节（MainWindow.AssetLibrary.VideoNormalize.cs:263-272）、去音轨失败（MainWindow.AssetLibrary.VideoNormalize.cs:328-335）时中止；取消会删除本次新抽出的音轨（MainWindow.AssetLibrary.VideoNormalize.cs:389-398）；音轨还原前弹确认框（MainWindow.AssetLibrary.VideoAudio.cs:583-592）。
- **③ 默认值/常量/限制**：视频音轨合规用音乐口径 `ProfileFor(AudioAssetKind.Music)`（MainWindow.AssetLibrary.VideoAudio.cs:17）；抽取命令用 `pcm_s16le`、48000 Hz（MainWindow.AssetLibrary.VideoNormalize.cs:61），已有音轨 >44 字节直接复用（MainWindow.AssetLibrary.VideoNormalize.cs:37）；去音轨用 `-c:v copy -an`（MainWindow.AssetLibrary.VideoNormalize.cs:120）；转码为 H.264、preset medium、CRF 20、yuv420p、`+faststart`（MainWindow.AssetLibrary.VideoNormalize.cs:253-255）；编码器优先 libx264 再 libopenh264，结果按 ffmpeg 路径缓存（MainWindow.AssetLibrary.VideoNormalize.cs:436、MainWindow.AssetLibrary.VideoNormalize.cs:459）；原始版路径：视频 `DerivedDataRoot/VideoOriginals` 或项目「视频」分区（MainWindow.AssetLibrary.VideoOriginals.cs:106），音轨 `DerivedDataRoot/VideoAudioOriginals` 或项目「视频/VideoAudio」（MainWindow.AssetLibrary.VideoOriginals.cs:139），已有备份不覆盖（MainWindow.AssetLibrary.VideoOriginals.cs:145-154、MainWindow.AssetLibrary.VideoOriginals.cs:170-179）；临时目录名 `VideoAudioNormalize`（MainWindow.AssetLibrary.VideoAudio.cs:361）、`VideoSilence`（MainWindow.AssetLibrary.VideoNormalize.cs:110）、`VideoNormalize`（MainWindow.AssetLibrary.VideoNormalize.cs:165）。

## 缺口

- 缓存服务 `BgmLoudnessCacheService` 的存储结构、签名与失效规则，`SoundEffectCategoryInfo.TargetPeakDbtp` 的取值，`VideoAssetService.GetAudioPath` 的音轨目录/命名规则，`ReplaceFileAtomicallyAsync` 的原子替换实现，`CreateOperationTempFolder`/`DeleteOperationTempFolder` 的根目录与清理策略，`VoiceBatchProcessor` 的批量实现，均不在允许的 8 个文件内，无法确认。
- 音频原始版「还原」按钮的点击处理与界面入口不在允许文件；允许文件只出现 `RefreshBgmRestoreRow` 调用（MainWindow.AssetLibrary.AudioLoudness.cs:226、MainWindow.AssetLibrary.AudioLoudness.cs:890），音频还原流程、确认框与还原后缓存处理未能确认。
- 视频规整按钮、批量规整/队列入口、取消按钮绑定不在允许文件；允许文件中检索 `Timeout|CancelAfter|Task.WhenAll|Parallel.|Semaphore|MaxDegree|超时|并发` 零命中，无法确认是否存在超时或并发控制。
- 未运行程序或测试，所有条目为源码一手已核，无实跑证据；XAML 实际绑定与界面显示未核。
- `AudioNormalizeService` 的调用方/界面不在允许文件；无法确认它与「音频素材管理」页面还是一键规整按钮直接对应。
- 完整格式支持范围与 ffprobe/ffmpeg 版本要求不在允许文件；只看到 pcm_s16le/pcm_s24le 与 48000 Hz 等局部常量。

## 矛盾说明

- K-07：MainWindow.AssetLibrary.AudioLoudness.cs:344 的注释写「响度范围：> 10 LU＝红；> 8 LU＝黄」，同文件 MainWindow.AssetLibrary.AudioLoudness.cs:116 的代码却是 `LraWarnLu: 7.5, LraMaxLu: 14,`，FillBgmLoudness 按 14/7.5 两档染色（MainWindow.AssetLibrary.AudioLoudness.cs:397-400）。账本按代码记，注释未与代码同步。
