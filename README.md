# TFAC剧情箱-轮椅版

## 版本更新

### 3.3.0（2026-12-21）

`3.3.0` 的项目概览数据安全与交互修补：

- 项目包 / 素材增量包导入改为文件事务：写入、覆盖、替换删除失败会回滚到导入前；回滚备份与失败信息保留在日志。
- 项目 meta、介绍、制作人员、发行信息 JSON 损坏时先自动备份到 `Tools/RecoveryBackups/` 并弹警告，不再静默按空内容覆盖；恢复备份不进项目包。
- 英文代号迁移先快照 `Chapters/` 与受影响的 Tools JSON，迁移中途失败会反向移动语音目录 / 派生缓存并恢复快照。
- 项目介绍、制作人员、发行信息弹窗的自由文本自动保存加 400ms 防抖，关闭弹窗前强制落盘；完成度保存后同步刷新项目列表。
- 项目「上次打开」与「上次修改」分开记录：点项目卡只更新 `LastOpenedAt`，列表按最近活动排序，详情仍显示真实的「上次修改时间」。
- 公共弹窗组件 `Controls/ToolboxDialog.cs` 补齐各类弹窗 / 表单 / 分组勾选样式与适用场景注释；项目平台、类型标签、语言、内容提示共用分组勾选编辑器。
- 修正项目头图悬停提示中的存放路径（`Assets/项目图标`）。
- 工具箱缓存、处理中转与热更新工作文件统一迁入工作区 `.GalExcleTools/`，不再写入 `%LOCALAPPDATA%\GalExcleTools` 或 `%TEMP%`；旧版缓存会在启动时后台搬到当前工作区。
- 储存管理新增「热更新缓存」行：统计并清理已下载的更新包与解包暂存，保留更新运行器、更新日志和启动标记；同时移除卡片底部显示的 `settings.json` 系统盘路径。
- 设置清理收尾：移除「协作 · 默认身份」卡及 `GitUserName` / `GitUserEmail` / `GitHubOAuthClientId` 应用配置；协作提交身份只取仓库本地 Git 配置，缺失字段由当前登录账号派生；GitHub 登录统一走官方令牌页后粘贴私人令牌。
- 整体设置页复查：热更新下载中或覆盖器仍在运行时拒绝清理缓存；工作区迁移防重入、迁移/储存统计固定同一份布局；音频合成器移除 3 个无播放器消费的滑块，BGM ducking 改为按剧情语音/试听语音真实播放状态生效并在暂停/结束/停止后恢复，关窗前强制落盘防抖中的音量；工具连结右键可清除手动连结恢复随包/自动探测，连结失败不再误染旧状态；旧 `ShowWorkspacePath` / `ShowSourceArchive` 隐藏开关和项目页底部整个操作栏（工作区路径、搜索、排序、刷新）均已移除，素材库页底部路径展示及相关属性移除，只读「规整前原件」固定隐藏；储存占用扫描失败显示读取失败而不是异步异常。

### 2.3.0

`2.3.0` 是 Unreal 同步可靠性、语音工作流和剧情编辑体验的功能版本。

- Unreal 同步改为结构化结果和真实阶段进度，使用源文件 SHA-256 检测变化，并校验资产实际保存结果。
- 修复剧情表与素材索引表保存失败仍被记录为成功的问题，补充保存重试和旧同步状态迁移。
- 完善文本语音导入、试听、筛选、相对路径存储，以及剧情编辑中的语音播放。
- 基础素材支持从当前句向后连续替换，直到遇到不同素材为止。

**同一批（2026-10-12）Unreal 同步台重建：**

- **落点整体换到新工程结构**：固定在 `Content/AssetMaterial` 下的 ImageS / Sound / Lustration_Image / LustrationPreview_Image / ExcelTexts。不再手选「目标内容夹」，`Narrative` 那条硬校验也一并退休。
- **背景图、BGM、环境音改成直接写变量列表**（`UI_Story.BGMaps`、MusicActor 的 `BGMaps` / `BGMapsLoopStart` / `SceneMaps`），不再经过 ExcelTexts 的索引表。**特殊音效没有目标变量**，仍走 `ExsIndexMap` —— 它是唯一保留下来的索引表。
- **新增在线执行**：编辑器开着时走 Python 远程执行，比冷启无头实例快约十倍；连不上才退回离线，并在日志里留痕。**建议保持编辑器开着。**
- **同步前改为全量本地提交**（取代给工程打 zip）：只提交、不推送；工程不在 git 仓库里时提示，但不拦路。
- **判成败改为「结果文件是不是这一轮写的」**，不再看退出码 —— commandlet 只要工程别处有编译错误就会返回非 0。
- **进度条按阶段耗时加权分配**，并修掉三个老坑：取消时进程杀不掉（编辑器成孤儿占着工程锁）、子进程输出没固定 UTF-8（中文日志乱码）、长时间阶段进度条冻住。
- **同步台多了「同步前检测」一层**：按 检查项 / 期望 / 实际 / 状态 / 问题 列表显示，只读磁盘、不跑 Unreal。
- 蓝图自建变量（`UI_Story` 那类）改由 GALLibrary 的 C++ 写入器处理：写 `FBPVariableDescription::DefaultValue` 后编译、保存、丢包重载再验 —— 只改 CDO 会被下次编译盖回去。

### 2.1.0

`2.1.0` 是 2026-05-26 小预览与文本工具功能版本。

- 素材库详情第一栏新增“素材库元数据”，可启用“本素材库是否启用小预览”，并显示当前素材库目录占用大小。
- 启用小预览后，立绘角色卡、服装、表情和装饰卡会在缺少小预览时显示右下角黄色感叹号，点击会弹出缺少预览的提示。
- 服装、表情、装饰右键菜单新增“设置预览”，预览图会以 `Preview-角色英文代号-DN00/FC00/AD00` 命名并保存到角色的 `Log_Preview` 文件夹；修改素材备注不会丢失映射。
- Unreal 同步会导入小预览贴图并写入 `Narrative/Lustration/DA_Portraits`，其 `Infor` Map 结构与 `DA_LustrationInfor` 保持一致。
- 同步预检会提示未设置小预览的立绘素材；同步清理会覆盖工具箱管理的 `Log_Preview` 资产，但不会清理角色数据资产里的滤镜索引或 VFX 配置。
- 项目详情新增“文本语音”和“文本本地化”卡片，按章节打开二级表格；左侧剧情文本只读，右侧分别维护 wav 语音映射或目标语言文本。
- 文本语音按**语种**分开存：每一行在每种语言下各有一条 wav，落在 `Voice/<ChapterCode>/<语种>/`，按 `Vo-<行号>-<备注>.wav` 规范自动命名。语种列表存在 `Tools/voice.settings.json`（默认一个「默认」语种，可自由新建，最多 8 个）；工具栏「语种：X」切换，切到哪个语种，语音列、DB 列、检查 / 规整 / 批量就只对哪一套文件生效。
- 语音映射存在 `Tools/story.voice-map.json`（v2：行 Id → 语种 → 路径）。语音原件跟工作文件同一个「章节 / 语种」结构，在 `Assets/源文件/规整前原件/语音/<ChapterCode>/<语种>/`。
- Unreal 同步只导入 wav 到 `Content/AssetMaterial/Sound/Voice/<章>/<语种>/`，不生成语音 DataTable；`VoiceMaps` 变量按**当前语种**写入（一张表只能对应一套映射，切语种后再同步一次即可）。
- 项目数据会显示剧情总字数。

### 2.0.1

`2.0.1` 是 2026-05-26 修补版本。

- 音频分类加载和归一化时会自动删除 Adobe Audition 生成的 `.pkf` 元数据文件，覆盖音乐、环境音、特殊音效以及后续新增的语音等音频分类。
- `.pkf` 不会进入素材卡片、音频数量、Story 索引或 Unreal 同步计划。
- Unreal 同步启动后会持续显示引擎加载、资源导入和保存资产阶段；耗时统一显示在进度面板右侧，避免主标题重复。
- 取消 Unreal 同步时会把取消令牌传到备份和 Unreal 命令执行阶段；如果 Unreal 命令进程已经启动，工具箱会尝试终止进程树。
- 差异检测说明补充：同名源文件内容重新导出时，只要源文件写入时间晚于目标 `.uasset`，就会进入同步计划。
- Unreal 目标 `Narrative` 下由工具箱管理的背景、音频、剧情表和立绘贴图会按源数据镜像同步；目标里多余的旧 `.uasset` 会在同步时删除。
- 立绘详情里的整套分层预览，以及服装、表情、装饰卡，支持左键点击进入图片查看。
- 图片查看页打开后会聚焦查看页本身，`Esc`、左右方向键、`A/D` 和小键盘 `4/6` 等快捷键更稳定生效。
- 背景图和立绘图层等图片次级查看页支持右键退出。
- 背景图、音频和立绘图层等可导入素材右键支持“替换素材”，选择同类文件后会保留原文件名并直接替换文件内容。
- 背景图和立绘图层的图片查看页底部也提供“替换素材”按钮。

### 2.0.0

`2.0.0` 是结构整理版本。

- 统一打包流程，发布产物为可直接运行的文件夹。
- 引入底部全局进度条，长时间操作集中显示阶段、耗时、百分比和补充信息。
- 补充项目、素材库、章节的备份、还原、导出和拖入导入流程。
- 完善 Unreal 同步页，支持路径校验、差异计划、同步完成提示和日志结果收集。
- Story 编辑器使用原子 StoryDocument、稳定行 ID、选项备注、函数触发提示、内部复制粘贴和撤回/重做。
- 角色立绘支持服装、表情、装饰、滤镜分层管理，并在 Story 编辑器中按兼容范围预览。
- 开始并完成第二轮结构整理，代码已拆分到 `Models`、`Services`、`ViewModels` 和 `Views`。

版本命名采用 `主版本.功能版本.修订版本`：

- 小修复递增修订版本，例如 `2.0.1`。
- 成组功能递增功能版本，例如 `2.1.0`。
- 破坏性重构或大版本更新递增主版本，例如 `3.0.0`。

## 工具介绍

TFAC剧情箱-轮椅版是一个面向 Unreal Engine 视觉小说 / 剧情项目的 WinUI 3 桌面工具。它以 StoryDocument 保存章节编辑数据，在同步前生成 Unreal CSV，并把项目、素材库、角色立绘分层、函数触发和 Unreal 同步整理到同一套稳定索引规则中。

当前版本：`3.3.0`

## 核心功能

- 项目工作台：「新建/导入项目」点一下先建空项目（时间戳命名）、进详情页，再问要不要从项目包导入；英文代号 / 中文代号在详情页点开修改（单字段两步确认），删除在卡片右键。
- 项目介绍：概览「项目介绍」行点开弹窗，一句话简介 + 自定义分类正文（可加推荐分类），输入即自动保存到 `Tools/project.intro.json`。
- 制作人员：概览「制作人员」行点开弹窗，主创 + 自定义分类（职位/组别标题 + 成员名单，带分组推荐职位菜单），输入即自动保存到 `Tools/project.credits.json`。
- 平台：概览「平台」行点开弹窗，按 PC / 主机 / 移动 / VR 分组多选并支持自定义平台，勾选即写回项目 meta 的 `Platform`。
- 发行信息：概览新增「发行信息」卡，类型 / 标签、预计游玩时长、语言、预计发售 / 上线、分级 / 内容提示、售价 / 商业模式、相关链接、系统需求逐行点开弹窗编辑；修改即自动保存到 `Tools/project.release.json`。
- 素材库：管理背景图、音乐、环境音、特殊音效、函数卡、角色滤镜和分层立绘。
- 音频素材：仅加载 `.wav` 文件，加载音频分类时会自动清理 Adobe Audition 生成的 `.pkf` 元数据文件。
- 文本工具：按章节维护文本语音和文本本地化，剧情文本只读，映射数据保存在项目 `Tools` 目录。
- Story 编辑器：编辑 Unreal `FStoryStruct` 对应的 StoryDocument，支持分小节、稳定行、后台自动保存、背景 / BGM / 环境音 / 角色预览。
- 函数与选项：维护剧情函数与触发选项备注，和剧情行一起保存在章节 `story.document.json`。
- 角色立绘：按 `DN_Cloth`、`FC_Face`、`AD_Adorn`、`VFX` 分层管理，支持导入、排序、备注、服装适用范围和小预览。
- 备份与还原：素材库、章节支持右键备份 / 还原（zip 落在各自的 `Tools/*Backups/`，留 3 份）；项目不再提供备份 / 还原。
- 项目包导出与导入：只有项目详情页这一对入口（2026-12-08 收敛，其余导出导入路径已退役）。
- Unreal 同步：校验 Unreal 路径，生成差异同步计划，可备份 Unreal 项目，调用 Unreal Editor 命令行导入素材、剧情表和立绘信息。
- 工具箱：目前是「音频规整」——按项目音频规范（语音 / BGM 有或无滑块 / 音效剧情或系统 / 自定义口径）测量 LUFS、真峰值、LRA 并规整任意音频；不依赖项目、章节或语音映射。可统一成 wav / 48 kHz / 16 bit（非 wav 另存一份，原文件保留），规整前默认备份到源目录 `_AudioNormalizeBackups/`。
- 整体设置：支持程序偏好设置（工作区路径、启动后打开页面、界面主题的选择弹窗、开启日志显示）、热更新、工具连结（FFmpeg / 图集 Python / Audition / SoundCraft / Photoshop / SAI / 画世界；左键选安装文件夹自动寻找程序，右键看用途、下载链接并在手动连结时清除回自动）、音频合成器（主音量 × 语音 / BGM / 语音时 BGM / 剧情音效 / 影像 / 环境音；支持语音播放时压低或保持 BGM）、储存管理（缩略图缓存 / 视频海报缓存位于工作区 `.GalExcleTools/Cache`，热更新缓存位于 `.GalExcleTools/Update`，运行日志归档仍在系统应用数据目录；四者左键清理、右键打开位置）。不再提供本机默认提交身份或 GitHub OAuth Client ID 设置。
- 协作提交身份：优先读取仓库本地 `.git/config` 的 `user.name` / `user.email`，缺的字段由当前登录账号派生（Gitee `users.noreply.gitee.com`、GitHub `users.noreply.github.com`、自建服务器用账号登录主机名），首次提交时写回仓库本地配置；不再写应用级默认身份。登录令牌仍只保存在 Windows 凭据管理器，Gitee / GitHub 都在浏览器官方令牌页生成私人令牌后粘贴回来，不再提供 GitHub Device Flow 的 OAuth App Client ID 配置。

## 项目包导出与导入

2026-12-08 起，**导出 / 导入只保留项目详情页的这一对**。项目卡右键的整包导出、
项目网格与素材库网格的拖入导入、章节卡上的「导出章节 / 导入章节」都已退役（逻辑一并删除）。

### 导出项目

- 入口：项目详情 →「导出项目」→ 进入**一整页**（不是弹窗）：左树勾选、右详情、右侧加密与导出。
- 树是层级勾选，三态（全选 / 半选 / 未选）：
  - 项目数据（Chapters + Tools，不拆）；
  - 素材：十个分类目录，纯分组，不含 `Assets/源文件`；
  - 语音；
  - 源文件：按磁盘上的用途目录展开（设定 / 立绘 / 图像…），
    「规整前原件」单列、默认不勾、只读；
  - 派生数据：按磁盘子目录展开；
  - 缓存数据：图集构建缓存（`立绘/<角色>/tool`）单独一项，默认不勾；
  - 孤儿数据：分类里认不出来的文件（`.bak`、压缩包…）单独一项，默认不勾。
- 语义：全选 = 自己 + 所有子项；半选 = 只要勾中的子项（不含父项自己的散文件）。
  勾「源文件」全选会带上「规整前原件」。
- 每行给文件数 / 体积 / 占整包比例；右侧详情给体积、子项、直属文件、路径、
  扩展名分布、示例文件，**每一行都有「打开到位置」**（分组行打开子项的共同上级目录）；
  工具条支持搜索 / 只看已勾 / 展开全部。
- 整行都能点选（不只名字）。
- 「净素材大小」与默认勾选（项目数据 + 素材 + 语音）口径一致：都刨掉源文件、缓存与孤儿数据。
- 本机工件永远不进包：`unreal-sync-state.json`、`UnrealSync/`、`AIStoryFillBackups/`、
  `story.voice-map.*` 迁移备份（判据在 `Services/ExportIgnoreRules.cs`）。
- 可选加密：`TFACPKG1` 容器（AES-256-GCM 分块）。随机密钥给恢复码 / `.tfcakey`，
  或自定义口令（至少 12 位）。
- 打包先写临时文件 → 回读条目数校验 → 原子替换目标；中途失败不会毁掉旧包。

### 导入项目

- 入口：① 项目详情 →「导入项目」；② 首页「新建/导入项目」卡建完项目后会直接问「要不要导入」。加密包会先要密钥（恢复码或 `.tfcakey`）。
- **就地导入**：详情页入口按包清单里的名字 / 文件夹名找同名项目；「新建/导入项目」那条路导进刚建的项目，导完再改成包里的名字。
- 勾选树按**包里的条目**建：只列包里真有的节点；未知分类 / 未知顶层目录单独成节点，
  不会并进「素材」整体。别人右键压出来的「多一层根目录」会自动识别并剥掉。
- 勾选 + 替换 / 合并：两种都会用包里的同名文件覆盖目标；替换会删掉**勾选范围内**、
  包里没有的文件，合并不删任何东西。
- 顺序：解到临时目录 → 逐文件 SHA-256 比对写入 → 整体校验 → **最后才删**多余文件；
  删除走回收站。任何一步失败都停在原地，不会留下半截项目。

## 工作区规则

默认工作区位于：

```text
D:\GalExcelProject
```

项目和素材库都以真实文件夹保存。

- **项目**：文件夹名就是项目名。「新建/导入项目」建出来的默认叫 `新项目_年月日_时分秒`，
  之后在项目详情页点「英文代号 / 中文代号」两行分别改（两步确认；改中文代号会改文件夹名，
  改英文代号会连同章节、语音/本地化索引、TODO、认领、浏览记忆和完成度阶段目标一起迁移）。
- **素材库**：只在旧工作区里还有，名字带 `素材库-` 前缀；新项目是自包含的，素材住在
  项目自己的 `Assets/` 下，不再绑定外部素材库。

常见结构：

```text
GalExcelProject/
  .GalExcleTools/               ← 工具箱私有工作数据（跨项目，不是项目，不进项目列表/导出/同步）
    Cache/
      ThumbnailCache/           ← 全局缩略图缓存
      VideoPosters/             ← 视频海报缓存
      Python/                   ← 图集 Python 的字节码缓存（__pycache__）
    Temp/                       ← 导入、音频/视频规整、Git 克隆、回滚备份等处理中转
    Update/                     ← 热更新包缓存、UpdateRunners、UpdateLogs、UpdateStaging、启动标记

  新项目_20261209_120600/       ← 项目名就是文件夹名（导入后会改成包里的名字）
    Tools/project.meta.json
    Tools/story.voice-map.json
    Tools/story.localization.json
    Tools/package-selection.json
    Chapters/
      WHK-M2/
        chapter.meta.json
        story.document.json
        WHK-M2.csv             # Unreal 同步/显式导出时生成
    Voice/
      WHK-M2/
        Vo-001-备注.wav
    Assets/                    ← 素材在自己身上（不再有外部素材库）
      背景图/ 道具图片/ 音乐/ 环境音/ 特殊音效/ 视频/ 立绘/ 函数/ 角色滤镜/ 项目图标/
      源文件/
        规整前原件/            ← 工具在规整 / 替换前留下的原件（只读、默认隐藏）
    Derived/                   ← 可丢弃的派生数据（默认不导出、不备份）

  # 旧工作区里可能还有未迁移的 素材库-xxx/ 目录；新项目不再绑定它。
```

### 缓存、临时文件与更新工作区

- **统一落在工作区**：工具箱级缓存与处理中转全部在 `<工作区>/.GalExcleTools`，不写系统盘的 `%LOCALAPPDATA%\GalExcleTools` 或 `%TEMP%`。项目自己的可丢弃数据（响度、图集构建缓存、剧情预览等）仍在项目内 `Derived/` 或 `Assets/立绘/<角色>/tool/`，不混进这里。
- **旧缓存自动搬迁**：首次启动新版本时，旧 `%LOCALAPPDATA%\GalExcleTools` 下的 `ThumbnailCache`、`VideoPosters`、`Updates`、`UpdateRunners`、`UpdateLogs`、`UpdateStaging` 和更新启动标记会后台搬到当前工作区，完成后清理旧文件；搬不走的（被占用等）下次启动重试，不影响启动。缓存丢失只会按需重建。
- **改工作区不搬缓存**：`.GalExcleTools` 是机器级可丢弃数据，且缩略图/海报缓存键含源文件绝对路径；更改工作区位置时迁移会跳过它，到新工作区按需重建，省掉复制大量缓存及文件占用风险。热更新工作根随工作区切换实时更新。
- **仍留在系统应用数据目录的内容**：`settings.json`、协作账号列表、画图工具路径配置属于配置；`runtime.log` 及其归档、`crash.log` 属于诊断数据，分别在 `%LOCALAPPDATA%\GalExcleTools\Logs` 与 `%APPDATA%\GalExcleTools`，不随工作区迁移。这样工作区所在盘暂时不可用时程序仍能读到设置并在日志/崩溃记录里留下原因，它们不是缓存。
- **储存管理**：左键清理缩略图缓存 / 视频海报缓存 / 热更新缓存 / 历史日志归档（不删当前正在写的 `runtime.log`）；右键打开对应位置。缩略图与海报行显示同一份工作区快照内各缓存的实际大小；热更新缓存汇总 `Update/Updates` 与 `Update/UpdateStaging`，清理时只删更新包与解包暂存，保留 `UpdateRunners`、`UpdateLogs`、`update-startup.json`、`PendingCleanup.txt`，更新下载中或已启动的覆盖器仍在预检/解包时会拒绝清理。热更新缓存、缩略图、海报和日志归档都只删除各自对应目录内的文件，不碰项目素材。
- **没有单列的缓存**：`Cache/Python` 是自动重建的 Python 字节码缓存（目前约 0.2 MB），`Temp` 是各操作自己收尾清理的中转目录（当前为空，崩溃才可能遗留）；两者太小/太技术化，不单独占储存管理的行，避免设置页冗长和误清正在处理的临时文件。项目自己的 `Derived/`、`Log_Preview`、图集 `tool/` 等属于项目级数据，仍由对应功能按需清理。储存管理卡片不再展示 `settings.json` 路径。

## Story 数据规则

- 章节代号格式：`[项目代号-]类型字母+顺序号[-自定义代号]`；类型字母为 `M / I / S / A / W / MC`。主线顺序号是整数，非主线是 `主线号.小数`；自定义代号以英文字母开头，后面只能跟英文字母或数字。生成函数名、Choice 前缀和运镜分支码时，`.` 与 `-` 会换成 `_`。
- `story.document.json` 是章节唯一可编辑主数据；普通编辑不会重写 CSV。
- Story CSV 是 Unreal 派生文件，字段以 Unreal 结构体为准，并保留字段拼写 `Tesxt`。
- 第一列为 Unreal 行名列，工具内部按 `Name` 处理，导出时写作 `---`。
- 行名使用纯数字，例如 `1`、`2`、`3`。
- 背景、BGM、环境音、服装、表情、滤镜索引从 `0` 开始。
- `Adorn=0` 表示无装饰，装饰资源从故事索引 `1` 开始引用。
- `Chara1` 到 `Chara5` 保存角色英文代号；`TalkChar` 可保存角色英文代号，也可保留无法识别的原始输入。
- `Custom` 可用 `/` 分隔多个函数。
- 选项备注、小节边界和稳定行 ID 都保存在 `story.document.json`。
- 主 CSV 例如 `WHK-M2.csv`，后续小节 CSV 例如 `WHK-M2-01.csv`，只在 Unreal 同步或显式导出时生成。

## Unreal 同步

### 目标落点

目标落点**由 `.uproject` 推导，不需要手选**：固定在工程的 `Content/AssetMaterial` 下。

```text
Content/AssetMaterial/
  ImageS/Background_Image/PlotUse/        背景图
  Sound/BGM/PlotUse/                      BGM
  Sound/Scene_Effect/                     环境音与特殊音效（共用同一目录）
  Sound/Voice/                            项目文本语音
  Lustration_Image/                       立绘图层，以及 DA_LustrationInfor
  LustrationPreview_Image/                小预览，以及 DA_LustrationPreviewInfor
  ExcelTexts/                             剧情表、ExsIndexMap、AllRoad
```

工具箱只**检查**这些目录在不在（在「同步前检测」那一层逐条列出），**不会替你创建** ——
缺什么请先在 Unreal 内容浏览器里建好。

### 写什么

- **背景图 / BGM / 环境音直接写变量列表**，不再经过 ExcelTexts 的索引表：
  - 背景图 → `UI_Story` 的 `BGMaps`
  - BGM → MusicActor 的 `BGMaps`，以及**等长**的 `BGMapsLoopStart`（默认全 0，防止索引缺失）
  - 环境音 → MusicActor 的 `SceneMaps`
- **特殊音效没有目标变量**，所以它仍然写 `ExcelTexts/ExsIndexMap` —— 唯一保留下来的索引表。
- 剧情 CSV 写入 `ExcelTexts` 下的章节目录；剧情选项分支写入 `ExcelTexts/AllRoad`。
- 立绘与小预览分别写入 `DA_LustrationInfor` 与 `DA_LustrationPreviewInfor` 的 `Infor` 表。
- 差异检测比较源文件的 SHA-256；文件名不变但内容重新导出时，也会进入同步计划。

### 执行方式

- **编辑器开着**：走 Python 远程执行，在你打开的那个编辑器里跑，比冷启无头实例快约十倍。
  **建议保持编辑器开着。**
- **编辑器没开 / 连不上**：退回离线执行，冷启 `UnrealEditor-Cmd.exe`，慢十几到 40 秒；
  日志里会留一行痕说明本次走了离线。
- 判成败看**结果文件是不是这一轮写的**，不看退出码。
- 同步前会做一次**全量本地提交**当回退点（只提交、不推送）；
  工程不在 git 仓库里时会提示，但不拦路。

### 清理

- 同步会清理目标目录里多余的工具箱素材，让它们与当前素材库 / 项目数据对应。
- ⚠️ `Sound/Voice` 与 `ExcelTexts` 这两个是**递归清理**：目录下凡不在期望集合里的资产都会被删。
  别往这两个目录里放工具箱不认识的东西。
- 角色数据资产里的 `Vfx` 数组与滤镜索引不由清理流程删除，它们属于数据资产内部配置。

### Unreal 侧需要提前具备

- `/Script/GALLibrary.StoryStruct`：剧情表 RowStruct，对应 C++ `FStoryStruct`
- `/Script/GALLibrary.WaveTable`：特殊音效索引表 RowStruct，对应 `FWaveTable`
- `/Script/GALLibrary.FLustrationStruct`：立绘信息 Map 的值类型，对应 C++ `FLustrationStruct`
- `Lustration_Image/DA_LustrationInfor` 与 `LustrationPreview_Image/DA_LustrationPreviewInfor`：
  各含一个名为 `Infor` 的 Map 属性，Key 用角色英文代号，Value 用 `FLustrationStruct`

> `FTexture2DTable` 不再需要 —— 背景图改成写变量之后，那张索引表退休了。
> 文本语音不生成 DataTable，只导入 wav 文件。

## 界面与交互样式规范

- 长时间操作统一使用底部全局进度条，不新增一次性进度弹窗。
- 页面由多个折叠区组成时，使用整页滚动，不给每个区块单独加纵向滚动条。
- 常用确认 / 取消弹窗保留统一快捷键：`Enter` 确认，`Esc` 或右键取消。
- 图片查看页保留 `Esc` 退出，`Left/Right`、`A/D` 或小键盘 `4/6` 切换。
- 图片次级查看页支持右键退出。
- Story 编辑器内部复制粘贴使用悬停目标和 `Ctrl+C` / `Ctrl+V`，不占用系统剪贴板。
- `F12` 打开快捷键帮助。
- 长说明挂在功能标题旁的帮助按钮上，短提示放在悬停提示里，不把大段说明写进普通页面正文。
- 图标按钮必须有悬停提示；文字不够自解释的按钮也要补悬停提示。
- 新增 UI 优先复用已有卡片、弹窗、折叠区、代码块、素材网格和底部进度条样式。

## 打包发布

使用仓库内脚本：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "D:\UnrealMap\GalExcleTools\Scripts\Package-App.ps1"
```

默认行为：

- 发布 `Release / win-x64`
- 输出到 `D:\DabaoV`
- 文件夹命名类似 `TFAC剧情箱-轮椅版V2.3.0`
- 产物包含程序文件夹和根目录快捷方式
- 不额外生成压缩包或安装器 `.exe`

可选参数示例：

```powershell
.\Scripts\Package-App.ps1 -Runtime win-arm64 -OutputRoot "D:\DabaoV" -Version "2.3.0" -Clean
```

## 开发环境

推荐环境：

- Windows 10 17763 或更高
- .NET 8 SDK
- Visual Studio 2022 或 Rider
- Windows App SDK / WinUI 3 依赖会通过 NuGet 还原

打开解决方案：

```text
GalExcleTools.sln
```

命令行构建：

```powershell
dotnet build GalExcleTools.csproj `
  --configuration Release `
  --runtime win-x64 `
  -p:Platform=x64 `
  -p:WindowsPackageType=None `
  -p:WindowsAppSDKSelfContained=true
```

纯逻辑自测（独立小工程，不编译/启动 WinUI 主程序）：

```powershell
dotnet run --project Tests\LogicSelfTest\LogicSelfTest.csproj
```

## 项目目录说明

```text
Assets/       应用图标、默认缩略图等静态资源
Controls/     可复用控件与公共弹窗组件（ToolboxDialog 等）
Docs/         内部维护说明
Models/       项目、素材库、Story、同步等数据模型
Services/     文件工作区、CSV、素材、同步、弹窗、音效等服务
Tests/        不依赖 WinUI 的纯逻辑自测工程
ViewModels/   可绑定状态、命令和基础命令类
Views/        可复用 UI 工厂、卡片、弹窗内容
Scripts/      打包与热更新脚本
```

## 许可

当前仓库未声明开源许可证。除非后续补充 `LICENSE`，否则默认保留所有权利。
