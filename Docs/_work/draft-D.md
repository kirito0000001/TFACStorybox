# 素材库章节候选素材账本（子代理 D 草稿）

范围：仅基于下列源码文件只读采集，未联网、未构建、未运行。
`MainWindow.AssetLibrary.cs`、`MainWindow.AssetLibrary.Browser.cs`、`MainWindow.AssetLibrary.BackgroundViewer.cs`、`MainWindow.AssetLibrary.AudioDetail.cs`、`MainWindow.AssetLibrary.Video.cs`、`MainWindow.AssetTags.cs`、`Services/AssetMetadataService.cs`、`Services/AudioAssetService.cs`、`Services/VideoAssetService.cs`、`Services/ImageSetService.cs`。

## 素材库浏览与通用操作（Q4）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| D-01 | 分类卡的 Click 事件调用 OpenAssetCategoryAsync(key)。 | repo:MainWindow.AssetLibrary.Browser.cs:148 | 一手已核 | `card.Click += async (_, _) => await OpenAssetCategoryAsync(key);` | — | 4.0.0 | — |
| D-02 | OpenAssetCategoryAsync 的 switch 对不匹配的 key 走 default 分支，把 AssetLibraryStatusText.Text 设为「这个分类还没迁移到新骨架。」。 | repo:MainWindow.AssetLibrary.Browser.cs:299 | 一手已核 | `AssetLibraryStatusText.Text = "这个分类还没迁移到新骨架。";` | — | 4.0.0 | — |
| D-03 | 处于角色图层浏览时调用 ImportFilesIntoCurrentAssetCategoryAsync 并传入路径，路径交给 ImportCharacterLayerFilesAsync(layerBrowseKind, filePaths)。 | repo:MainWindow.AssetLibrary.Browser.cs:821 | 一手已核 | `await ImportCharacterLayerFilesAsync(layerBrowseKind, filePaths);` | — | 4.0.0 | — |
| D-04 | 分类导入 switch 的 default 分支提示「这个分类没有导入入口」，正文说明函数、角色滤镜、立绘在各自卡片里新增/导入。 | repo:MainWindow.AssetLibrary.Browser.cs:893 | 一手已核 | `"函数、角色滤镜、立绘在各自的卡片里新增/导入。");` | — | 4.0.0 | — |
| D-05 | RefreshCurrentAssetCategoryAsync 在 IsAssetDetailLayerOnTop 为真时直接返回，不重铺分类卡。 | repo:MainWindow.AssetLibrary.Browser.cs:353 | 一手已核 | `if (IsAssetDetailLayerOnTop)` | — | 4.0.0 | — |

### 三问补注

- ①对外入口/API：创建素材库按钮 `CreateAssetLibraryButton_Click`（`MainWindow.AssetLibrary.cs:127`）；分类第二层 `OpenAssetCategoryAsync(key)`（`MainWindow.AssetLibrary.Browser.cs:210`）；分类根层 `FillAssetBrowserWithCategories`（`MainWindow.AssetLibrary.Browser.cs:760`）；统一导入入口 `ImportFilesIntoCurrentAssetCategoryAsync`（`MainWindow.AssetLibrary.Browser.cs:806`）；重铺当前分类 `RefreshCurrentAssetCategoryAsync`（`MainWindow.AssetLibrary.Browser.cs:341`）。
- ②失败或降级分支：分类 switch 的 default 只写状态文本（`MainWindow.AssetLibrary.Browser.cs:299`）；不支持的导入分类弹提示（`MainWindow.AssetLibrary.Browser.cs:890`）；无当前素材库时图集导入直接返回 0（`MainWindow.AssetLibrary.cs:221`）；创建素材库捕获 IOException 并显示「无法创建素材库」（`MainWindow.AssetLibrary.cs:138`、`MainWindow.AssetLibrary.cs:152`）；导入异常弹错误浮层（`MainWindow.AssetLibrary.cs:200`）；详情层在栈顶时 refresh 直接返回（`MainWindow.AssetLibrary.Browser.cs:353`）。
- ③默认值/常量/限制：`KnownAssetCategoryKeys` 为 10 个 key（`MainWindow.AssetLibrary.Browser.cs:170`）；`BuildAssetCategoryEntries` 生成 9 个分类条目，`SupportsTags: true` 只给背景图、道具图片、音乐、环境音、特殊音效、视频（`MainWindow.AssetLibrary.Browser.cs:80`、`MainWindow.AssetLibrary.Browser.cs:82`）；选素材库缩略图仅允许 .png/.jpg/.jpeg/.bmp/.webp（`MainWindow.AssetLibrary.cs:83`）；图集导入仅允许 .png/.jpg/.jpeg/.webp（`MainWindow.AssetLibrary.cs:117`、`Services/ImageSetService.cs:13`）。

## 图片素材查看与规整（Q4）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| D-06 | 项目图标卡的 Click 事件调用 ShowBackgroundImageViewerPage(path)，复用大图查看器。 | repo:MainWindow.AssetLibrary.Browser.cs:659 | 一手已核 | `card.Click += (_, _) => ShowBackgroundImageViewerPage(path);` | — | 4.0.0 | — |
| D-07 | 图片查看器在源文件区或项目图标场景下把 showMaterialActions 置为 false，从而隐藏标签条、替换与查找引用按钮。 | repo:MainWindow.AssetLibrary.BackgroundViewer.cs:63 | 一手已核 | `var showMaterialActions = !isSourceFile && !isProjectIcon;` | — | 4.0.0 | — |
| D-08 | ImageSetService.ImportFilesAsync 为每个通过 IsValidSourcePath 的源文件生成 __img_import_{guid}.png 临时路径，作为 importAsPngAsync 的输出目标。 | repo:Services/ImageSetService.cs:69 | 一手已核 | `var tempPngPath = Path.Combine(folderPath, $"__img_import_{Guid.NewGuid():N}.png");` | — | 4.0.0 | — |
| D-09 | NormalizeFilesAsync 遇到 ConvertibleExtensions 内的扩展名时生成 __bg_convert_{guid}.png 临时路径并调用 convertToPngAsync 转换。 | repo:Services/ImageSetService.cs:118 | 一手已核 | `pngPath = Path.Combine(folderPath, $"__bg_convert_{Guid.NewGuid():N}.png");` | — | 4.0.0 | — |
| D-10 | GetFilePaths 只枚举目录下的 *.png；目录不存在时返回空列表。 | repo:Services/ImageSetService.cs:218 | 一手已核 | `.EnumerateFiles(folderPath, "*.png")` | — | 4.0.0 | — |

### 三问补注

- ①对外入口/API：大图查看 `ShowBackgroundImageViewerPage`（`MainWindow.AssetLibrary.BackgroundViewer.cs:23`）；前后翻图 `ShowAdjacentBackgroundImage`（`MainWindow.AssetLibrary.BackgroundViewer.cs:490`）；图集导入 `ImageSetService.ImportFilesAsync`（`Services/ImageSetService.cs:48`）；规整 `NormalizeFilesAsync`（`Services/ImageSetService.cs:100`）；改备注 `UpdateRemark`（`Services/ImageSetService.cs:134`）；删除并规整 `DeleteAndNormalize`（`Services/ImageSetService.cs:151`）。
- ②失败或降级分支：无素材库或文件不存在时查看器直接返回（`MainWindow.AssetLibrary.BackgroundViewer.cs:28`）；源文件区/项目图标收起标签条、替换、查找引用（`MainWindow.AssetLibrary.BackgroundViewer.cs:63`）；受保护默认图禁用编辑（`MainWindow.AssetLibrary.BackgroundViewer.cs:85`）；翻到列表边界直接返回（`MainWindow.AssetLibrary.BackgroundViewer.cs:505`）；目录不存在时 `GetFilePaths` 返回空表（`Services/ImageSetService.cs:212`）；查看器加载以 `shouldApply` 校验路径仍是当前项（`MainWindow.AssetLibrary.BackgroundViewer.cs:125`）。
- ③默认值/常量/限制：允许扩展名 `.png/.jpg/.jpeg/.webp`（`Services/ImageSetService.cs:13`）；可转换集合 `.jpg/.jpeg/.webp`（`Services/ImageSetService.cs:15`）；`GetNormalizeSourcePaths` 排序时把 jpg/webp 也算入（`Services/ImageSetService.cs:93`）；`RenameEntries` 编号位宽最小 2（`Services/ImageSetService.cs:169`）；命名由条目 Prefix + 补零序号组成，备注非空时追加 `_备注`，扩展名固定 .png（`Services/ImageSetService.cs:175`）；`GetFilePaths` 只列 `*.png`（`Services/ImageSetService.cs:218`）；文件名正则 `^{prefix}\d+(?:_(?<remark>.+))?$`（`Services/ImageSetService.cs:252`）；`GetAssetIndex` 只识别 `BG` 编号（`Services/ImageSetService.cs:19`、`Services/ImageSetService.cs:36`）。

## 音频素材管理与响度规整（Q4）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| D-11 | 音频详情播放源加载抛异常且请求仍为当前时，显示标题「无法打开{displayName}详情」的错误提示并写日志。 | repo:MainWindow.AssetLibrary.AudioDetail.cs:98 | 一手已核 | `$"无法打开{displayName}详情",` | — | 4.0.0 | — |
| D-12 | 打开音频详情（非回放）压入 AudioDetail 层条目时传入 replaceSameKind: true。 | repo:MainWindow.AssetLibrary.AudioDetail.cs:143 | 一手已核 | `replaceSameKind: true);` | — | 4.0.0 | — |
| D-13 | 音频详情的下一首按钮只在 index >= 0 且 index < paths.Count - 1 时启用，列表末条置灰。 | repo:MainWindow.AssetLibrary.AudioDetail.cs:184 | 一手已核 | `BgmNextButton.IsEnabled = index >= 0 && index < paths.Count - 1;` | — | 4.0.0 | — |
| D-14 | BgmDetailRemarkButton_Click 在改名未拿到有效新路径且仍为同一详情时，调用 ReloadBgmPlayerSourceAsync(path) 重挂播放源。 | repo:MainWindow.AssetLibrary.AudioDetail.cs:338 | 一手已核 | `await ReloadBgmPlayerSourceAsync(path);` | — | 4.0.0 | — |
| D-15 | BgmRestoreButton_Click 的 catch 分支把 BgmStatusText 设为「还原失败：{error.Message}」并写警告日志。 | repo:MainWindow.AssetLibrary.AudioDetail.cs:521 | 一手已核 | `SetBgmText(BgmStatusText, $"还原失败：{error.Message}");` | — | 4.0.0 | — |

### 三问补注

- ①对外入口/API：音频详情 `ShowBgmDetailPageAsync`（`MainWindow.AssetLibrary.AudioDetail.cs:65`）；上一首/下一首 `ShowAdjacentMusicAsync`（`MainWindow.AssetLibrary.AudioDetail.cs:584`）；服务导入 `AudioAssetService.ImportFiles`（`Services/AudioAssetService.cs:51`）；规整 `NormalizeFiles`（`Services/AudioAssetService.cs:96`）；改备注 `UpdateRemark`（`Services/AudioAssetService.cs:113`）；删除 `DeleteAndNormalize`（`Services/AudioAssetService.cs:130`）；响度规整入口未见于允许读取的文件（见缺口）。
- ②失败或降级分支：无素材库或文件不存在时详情直接返回（`MainWindow.AssetLibrary.AudioDetail.cs:67`）；播放源加载异常时弹「无法打开{displayName}详情」并返回（`MainWindow.AssetLibrary.AudioDetail.cs:92`、`MainWindow.AssetLibrary.AudioDetail.cs:98`）；`LoadBgmMediaSourceAsync` 在文件不存在时返回 null（`MainWindow.AssetLibrary.AudioDetail.cs:544`）；改名未得有效路径时重挂原播放源（`MainWindow.AssetLibrary.AudioDetail.cs:334`、`MainWindow.AssetLibrary.AudioDetail.cs:338`）；删除失败且文件仍在时重开详情（`MainWindow.AssetLibrary.AudioDetail.cs:384`）；还原异常写入状态文本（`MainWindow.AssetLibrary.AudioDetail.cs:521`）；未配置外部音频编辑器时提示（`MainWindow.AssetLibrary.AudioDetail.cs:436`）；释放播放器异常只写日志（`MainWindow.AssetLibrary.AudioDetail.cs:420`）。
- ③默认值/常量/限制：落盘扩展名仅 `.wav`（`Services/AudioAssetService.cs:17`）；导入候选扩展名 `ImportExtensions` 共 16 项（`Services/AudioAssetService.cs:23`）；`ImportFiles` 源过滤用 `IsValidAudioPath`，扩展名判断只认 `.wav`（`Services/AudioAssetService.cs:54`、`Services/AudioAssetService.cs:429`、`Services/AudioAssetService.cs:444`）；临时前缀 `__audio_`/`__bgm_`/`__sc_`/`__se_` 被 `GetFilePaths` 排除（`Services/AudioAssetService.cs:13`、`Services/AudioAssetService.cs:146`）；`GetFilePaths` 只枚举 `*.wav`（`Services/AudioAssetService.cs:145`）；前缀 BGM/Sc/SE（`Services/AudioAssetService.cs:40`）；文件名正则 `^{Prefix}\d+(?:_(?<remark>.+))?$`（`Services/AudioAssetService.cs:173`）；`RenameEntries` 编号位宽最小 2（`Services/AudioAssetService.cs:335`）；目标已存在抛 IOException「目标音频已存在：…」（`Services/AudioAssetService.cs:375`）；`NormalizeFiles` 先删 `*.pkf`（`Services/AudioAssetService.cs:98`、`Services/AudioAssetService.cs:449`）。

## 视频素材管理与音轨处理（Q4）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| D-16 | ShowVideoDetailPageAsync 获取 StorageFile 失败且请求仍为当前时，显示「打开视频失败」提示并写日志「打开视频详情失败：{fileName}」。 | repo:MainWindow.AssetLibrary.Video.cs:63 | 一手已核 | `$"打开视频详情失败：{fileName}");` | — | 4.0.0 | — |
| D-17 | 视频详情的已规整判定 isCompliant 要求 IsMp4H264Video(videoPath, info.Codec) 为真且 !hasAudioStream。 | repo:MainWindow.AssetLibrary.Video.cs:187 | 一手已核 | `var isCompliant = IsMp4H264Video(videoPath, info.Codec) && !hasAudioStream;` | — | 4.0.0 | — |
| D-18 | ProbeVideoInfoCoreAsync 在 ResolveFfprobePath() 返回空时抛出 InvalidOperationException，消息为「找不到 ffprobe.exe（应和 ffmpeg 放在一起）。」 | repo:MainWindow.AssetLibrary.Video.cs:301 | 一手已核 | `?? throw new InvalidOperationException("找不到 ffprobe.exe（应和 ffmpeg 放在一起）。");` | — | 4.0.0 | — |
| D-19 | GetVideoProbeAsync 在内存缓存未命中后调用 VideoProbeCacheService.Find(library, videoPath, length, ticks) 查磁盘缓存，命中即返回。 | repo:MainWindow.AssetLibrary.Video.cs:240 | 一手已核 | `if (VideoProbeCacheService.Find(library, videoPath, length, ticks) is { } diskEntry)` | — | 4.0.0 | — |
| D-20 | VideoAssetService.GetAudioPath 返回视频目录下「音轨」子目录中与视频同名的 .wav 路径。 | repo:Services/VideoAssetService.cs:98 | 一手已核 | `return Path.Combine(GetAudioFolderPath(videoFolderPath), $"{baseName}.wav");` | — | 4.0.0 | — |

### 三问补注

- ①对外入口/API：视频详情 `ShowVideoDetailPageAsync`（`MainWindow.AssetLibrary.Video.cs:27`）；重命名/替换/删除/规整按钮（`MainWindow.AssetLibrary.Video.cs:425`、`MainWindow.AssetLibrary.Video.cs:452`、`MainWindow.AssetLibrary.Video.cs:473`、`MainWindow.AssetLibrary.Video.cs:499`）；探测 `GetVideoProbeAsync`（`MainWindow.AssetLibrary.Video.cs:217`）；服务导入 `ImportFiles`（`Services/VideoAssetService.cs:128`）；改备注 `UpdateRemark`（`Services/VideoAssetService.cs:171`）；删除 `DeleteAndNormalize`（`Services/VideoAssetService.cs:191`）；重排 `NormalizeFiles`（`Services/VideoAssetService.cs:197`）；音轨处理实现不在允许文件（见缺口）。
- ②失败或降级分支：无素材库或文件不存在时详情直接返回（`MainWindow.AssetLibrary.Video.cs:29`）；`StorageFile` 获取异常弹「打开视频失败」（`MainWindow.AssetLibrary.Video.cs:54`、`MainWindow.AssetLibrary.Video.cs:60`）；设播放源异常弹「视频播放源加载失败」（`MainWindow.AssetLibrary.Video.cs:87`、`MainWindow.AssetLibrary.Video.cs:94`）；详情读取异常把多行值设为「读取失败」（`MainWindow.AssetLibrary.Video.cs:198`、`MainWindow.AssetLibrary.Video.cs:205`）；ffprobe 不存在抛 InvalidOperationException（`MainWindow.AssetLibrary.Video.cs:301`）；ffprobe 非零退出或空输出抛「读取视频信息失败：…」（`MainWindow.AssetLibrary.Video.cs:310`）；移动目标重复抛异常、目标已存在抛 IOException 并回滚（`Services/VideoAssetService.cs:265`、`Services/VideoAssetService.cs:290`、`Services/VideoAssetService.cs:301`）；`TryDeleteFile` 清理异常只写日志（`Services/VideoAssetService.cs:355`）。
- ③默认值/常量/限制：允许扩展名六项 `.mp4/.mov/.m4v/.mkv/.webm/.avi`（`Services/VideoAssetService.cs:22`）；前缀 `MV`、音轨目录 `音轨`、临时前缀 `__mv_`（`Services/VideoAssetService.cs:25`、`Services/VideoAssetService.cs:26`、`Services/VideoAssetService.cs:30`）；`GetFilePaths` 排除 `__mv_` 并按文件名排序（`Services/VideoAssetService.cs:48`）；`BuildCardText` 备注为空时标题与副标题都取代号（`Services/VideoAssetService.cs:74`、`Services/VideoAssetService.cs:76`）；视频探测缓存键含长度与 `LastWriteTimeUtc.Ticks`（`MainWindow.AssetLibrary.Video.cs:229`、`MainWindow.AssetLibrary.Video.cs:232`）；`IsMp4H264Video` 且无音频流才算已规整（`MainWindow.AssetLibrary.Video.cs:187`）；`RenameEntries` 编号位宽最小 2（`Services/VideoAssetService.cs:209`）；导入用 `File.Copy` 到 `__mv_import_*` 并保留源扩展名（`Services/VideoAssetService.cs:147`、`Services/VideoAssetService.cs:153`）。

## 素材标签与元数据（Q4）

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| D-21 | UpdateAssetLibraryFilterAvailability 在当前分类 key 为 portraits 时使 visible 为 false，隐藏筛选按钮。 | repo:MainWindow.AssetTags.cs:74 | 一手已核 | `!string.Equals(_currentAssetCategoryKey, "portraits", StringComparison.OrdinalIgnoreCase);` | — | 4.0.0 | — |
| D-22 | 筛选文本拆出的每个 token 先 TrimStart('#') 后再做子串匹配。 | repo:MainWindow.AssetTags.cs:277 | 一手已核 | `var normalized = token.TrimStart('#');` | — | 4.0.0 | — |
| D-23 | AssetMetadataService.Read 在 JSON 反序列化抛异常时抛出 InvalidDataException，消息提示原文件没有被覆盖、先修好 JSON 再操作。 | repo:Services/AssetMetadataService.cs:89 | 一手已核 | `$"标签元数据读取失败：{metadataPath}。原文件没有被覆盖，先修好 JSON 再操作。",` | — | 4.0.0 | — |
| D-24 | ReportAssetMetadataError 在 _assetMetadataErrorReported 已为 true 时直接返回，不再弹提示。 | repo:MainWindow.AssetTags.cs:426 | 一手已核 | `if (_assetMetadataErrorReported)` | — | 4.0.0 | — |
| D-25 | AssetMetadataService.Write 的临时文件路径为 {metadataPath}.{guid}.tmp。 | repo:Services/AssetMetadataService.cs:106 | 一手已核 | `var tempPath = $"{metadataPath}.{Guid.NewGuid():N}.tmp";` | — | 4.0.0 | — |

### 三问补注

- ①对外入口/API：筛选按钮可见性 `UpdateAssetLibraryFilterAvailability`（`MainWindow.AssetTags.cs:61`）；文本筛选 `AssetLibraryFilterSearchBox_TextChanged`（`MainWindow.AssetTags.cs:97`）；详情打标 `EditAssetTagsAsync`（`MainWindow.AssetTags.cs:493`）；分类标签管理 `ShowAssetCategoryTagManagerAsync`（`MainWindow.AssetTags.cs:650`）；服务 `Read`/`Write`（`Services/AssetMetadataService.cs:60`、`Services/AssetMetadataService.cs:96`）、`SetTags`（`Services/AssetMetadataService.cs:161`）、`EnsureTag`（`Services/AssetMetadataService.cs:178`）、`SetTagColor`（`Services/AssetMetadataService.cs:205`）、`RenameTag`（`Services/AssetMetadataService.cs:225`）、`MigratePaths`（`Services/AssetMetadataService.cs:270`）。
- ②失败或降级分支：元数据反序列化失败抛 InvalidDataException（`Services/AssetMetadataService.cs:88`）；UI 读取失败最多上报一次（`MainWindow.AssetTags.cs:426`、`MainWindow.AssetTags.cs:432`）；打标保存失败弹「标签保存失败」（`MainWindow.AssetTags.cs:633`）；分类标签管理保存失败弹「标签管理保存失败」（`MainWindow.AssetTags.cs:807`）；同批改名与另一旧标签重名时弹「同一批改名冲突」（`MainWindow.AssetTags.cs:771`）；路径迁移失败弹「标签迁移失败」（`MainWindow.AssetTags.cs:912`、`MainWindow.AssetTags.cs:995`）；无目录映射的分类显示「这个分类暂不支持标签，可以直接用上面的搜索框。」（`MainWindow.AssetTags.cs:156`）；数量不一致且无目标顺序时放弃迁移（`MainWindow.AssetTags.cs:965`）。
- ③默认值/常量/限制：文档版本默认 `1`（`Services/AssetMetadataService.cs:16`）；标签默认色 `TagColorUtility.Palette[0]`（`Services/AssetMetadataService.cs:28`、`MainWindow.AssetTags.cs:886`）；元数据文件缺失或空白时返回空文档（`Services/AssetMetadataService.cs:70`、`Services/AssetMetadataService.cs:76`）；标签目录映射仅六类：backgrounds、props、music、ambient、soundeffects、videos（`MainWindow.AssetTags.cs:376`）；筛选按空白拆词、去前导 `#`、须全部命中（`MainWindow.AssetTags.cs:273`、`MainWindow.AssetTags.cs:277`）；选中的标签须全部存在（`MainWindow.AssetTags.cs:285`）；无 `Tag` 的占位卡不参与筛选（`MainWindow.AssetTags.cs:266`）；`GetTagsInFolder` 跳过磁盘上不存在的路径（`Services/AssetMetadataService.cs:356`）；`GetAssetKey` 用相对素材库路径并把分隔符转为 `/`（`Services/AssetMetadataService.cs:380`）；`NormalizeTagName` 修剪并折叠空白（`Services/AssetMetadataService.cs:479`）；写入用临时文件后 `File.Move(..., overwrite: true)`（`Services/AssetMetadataService.cs:106`、`Services/AssetMetadataService.cs:113`）。

## 缺口

- 音频响度规整：允许读取的文件只有 `MainWindow.AssetLibrary.AudioDetail.cs` 与 `Services/AudioAssetService.cs`，未包含响度测量、目标 LUFS、规整写入等实现；仓库目录中可见 `MainWindow.AssetLibrary.AudioLoudness.cs`、`MainWindow.AssetLibrary.AudioProcess.cs` 等文件名但未获准读取。建议检索式：`rg -n "Loudness|LUFS|NormalizeLoudness|IIRFilter" -g "*.cs"`（未执行）。
- 视频音轨处理与视频规整实现：`ConfigureVideoAudioPlaybackAsync`、`IsMp4H264Video`、`NormalizeVideoFormatAsync`、`ResolveFfprobePath` 在允许文件中只见调用，定义不在允许文件；`MainWindow.AssetLibrary.VideoAudio.cs`、`MainWindow.AssetLibrary.VideoNormalize.cs` 等文件名存在但未读。建议检索式：`rg -n "ConfigureVideoAudioPlaybackAsync|IsMp4H264Video|NormalizeVideoFormatAsync|ResolveFfprobePath" -g "*.cs"`（未执行）。
- 音频非 wav 导入转换链路：`AudioAssetService.ImportFiles` 用 `IsValidAudioPath` 过滤（只认 `.wav`），而 `ImportExtensions` 列出 16 种格式；把其他格式转成 wav 的入口不在允许文件；`MainWindow.AssetLibrary.AudioProcess.cs` 等未读。建议检索式：`rg -n "ImportAudioFilesAsync|ImportExtensions|ffmpeg" -g "*.cs"`（未执行）。
- 图片导入转换与卡片刷新：`ImportBackgroundImageAsPngAsync`、`FillImageSetBrowser`、`QueuePropCardWidthRefresh`、`FillAssetBrowserWithBackgroundsAsync` 的定义不在允许的 10 个文件内，转换细节与失败分支未核。建议检索式：`rg -n "ImportBackgroundImageAsPngAsync|FillImageSetBrowser|QueuePropCardWidthRefresh" -g "*.cs"`（未执行）。
- 分类导航与 `projecticons` 入口：`KnownAssetCategoryKeys` 含 `projecticons` 且 `OpenAssetCategoryAsync` 有对应 case，但 `BuildAssetCategoryEntries` 未生成对应分类卡；其用户可达入口与恢复逻辑在未允许的 `MainWindow.AssetLibrary.Navigation.cs` 等文件中，未核。建议检索式：`rg -n "projecticons|OpenAssetCategoryAsync|KnownAssetCategoryKeys" -g "*.cs"`（未执行）。
- 素材库创建服务与缩略图默认：`CreateAssetLibrary` 的实现、素材库名称校验与默认缩略图逻辑不在允许文件；`MainWindow.AssetLibrary.cs` 只看到调用点与错误提示文案。建议检索式：`rg -n "CreateAssetLibrary\\(|PickThumbnailPathAsync" -g "*.cs"`（未执行）。
- 标签元数据路径与配色工具：`GetAssetMetadataPath`、`TagColorUtility` 的定义不在允许文件；类注释称元数据在 `Tools/asset-metadata.json`，实际解析规则未核。建议检索式：`rg -n "GetAssetMetadataPath|TagColorUtility" -g "*.cs"`（未执行）。
- 未运行验证：未构建、未运行程序、未执行测试；所有条目均为源码静态读取，涉及界面实际呈现、实际导入/规整结果的行为未实跑。
