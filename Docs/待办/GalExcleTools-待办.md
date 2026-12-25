# GalExcleTools 剩余待办（TODO 备注 / 素材标签 / 协作）

> 更新：2026-12-25　基线：`main @ 0523fb6`　仓库：`D:\UnrealMap\GalExcleTools`
>
> 口径：这三项都不是从零开始，主体功能已经在代码里。下面只记录**还剩什么、现状信息、接手约束**。
> 未包含非功能性的性能优化（同步台图集成员哈希增量、C# 同步阶段计时、文本分区可选项等）。

## 总览

| 模块 | 已有主体 | 真正剩余 |
|---|---|---|
| 剧情 TODO 备注 | 右栏当前句备注、全项目列表、跨章跳转、StableId 定位与老数据迁移、自动保存、已处理勾选、已删句提示 | 列表搜索/过滤、导出、TODO 一键升级为 Issue；以及必须绕开的旧时序坑 |
| 素材标签 | 项目级扁平标签、6 类素材打标、标签筛选/搜索、分类标签管理、改名/重排迁移、颜色 | 批量改名/改色一次原子落盘；错误文案仍写旧文件名；是否扩到其它分类未定 |
| 协作 | P0–P8 客户端主链路（本地 git、账号/远端、清单、增量包、Gitee PR/Issue、冲突/认领、可选服务器与手动 GitHub 镜像） | 协作页与素材增量包的「待发/待收」接线、PR 审阅与评论入口、TODO→Issue 升级、Gitee 实测、其它平台 PR/Issue、可选服务端本身 |

---

## 一、剧情 TODO 备注

### 已实现（别重做）

- 位置：剧情编辑器右栏「TODO 备注」Expander。当前句的多行文本框、上一条/下一条按钮、全项目备注列表（带「跳过去」）。
- 落盘：`<项目>/Tools/story-todos.json`，一个项目一份，**不进剧情 CSV、不进 Unreal 同步**。
- 结构（当前 Version 2；旧文件 Version 1 可能没有 `StableId`）：

```json
{
  "Version": 2,
  "Notes": [
    {
      "ChapterCode": "WHK-M1",
      "RowNumber": 45,
      "Section": 2,
      "Text": "备注正文",
      "Done": false,
      "UpdatedAt": "2026-10-14T14:24:45+08:00",
      "StableId": "每句的稳定 32 位 id"
    }
  ]
}
```

- 定位认 `StableId`（章节 + 行号/小节只显示和兜底）。打开老备注所属章节时，会按旧行号补 `StableId`；找不到句子的备注不删，列表标「该句已删除」并灰显、不能跳。
- 行为口径：回车是换行；清空文本框 = 删这条备注；勾「已处理」只灰显不重排；排序是章节顺序 → 章节代号 → `RowNumber`。
- 关键代码：
  - `Models/StoryTodoModels.cs`、`Services/StoryTodoStore.cs`、`ViewModels/StoryTodoRowViewModel.cs`
  - `MainWindow.Story.Todo.cs`（全部接线）、`MainWindow.xaml`（右栏面板）
  - 文本分区显示备注数：`Services/TextTableService.cs` 的 TODO 计数（按章节 + StableId 的 Key）。
- 自动保存复用剧情编辑器自己的 350ms debounce：`StoryTodoTextBox_TextChanged` 只标脏并启动 `ScheduleStoryRowSave`；真正写入在 `SaveCurrentStoryRow()` 开头的 `SaveStoryTodosIfDirty()`。

### 剩余待办

- [ ] **P1　备注列表搜索 / 过滤**（项目级列表，不是只当前句）
  - 建议最小集：关键词（正文，可含章节/行号）、只看未处理（`Done == false`）、只看当前小节/当前章；面板若太窄可收进一个小工具条。
  - 过滤只影响视图，不改数据、不重排原始顺序；保留「已删除句」和已处理项的可见策略要明确（至少默认能找回未处理项）。
  - 关键字匹配需兼容中英文；不要每次按键重建整个列表几十次，可按现有事件防抖/直接按内存列表筛选。
- [ ] **P1　导出备注清单**
  - 文档里的原始需求是「以后写 README 时可能想把待办导成一份清单」；格式没定，建议 Markdown 任务清单（`- [ ] / - [x]`，带章节、行号、小节、已删除标记）。
  - 若做文件导出，走保存位置选择 + UTF-8；导出的是排序后的全项目快照，包括已处理和孤儿项。
- [ ] **P1　一键升级为 Issue（跨到协作模块）**
  - 设计写过「本地待办是我自己的，Issue 是团队要跟的，可一键升级」，当前代码没有入口、没有映射。
  - 可用现有 Issue 创建链路：标题取备注摘要（或让用户改），正文附备注正文，章节标记走 `<!--tfac:chapter=章节代号-->`；离线失败走现有 Issue 草稿。
  - 需要先定：升级后本地备注是删掉、标已处理，还是保留并记录 Issue 编号（防重复升级）。
- [ ] **P2　可选**：列表内直接新增一条无句备注暂不需要；当前只支持挂在「某一章的某一句」上。

### 接手必须守住的约束（这个功能返工过六次）

1. **`_storyTodoNotes` 是唯一数据源**。列表行 `TodoItems` 是刷新时的快照，保存时绝对不能拿行里的 `Note` 整体覆盖 `_storyTodoNotes`；行里唯一允许回写的是双向绑定的 `Done`（`MergeStoryTodoDoneStateFromRows`，按 StableId/老键找回去）。
2. **控件事件早于绑定推值**：`TextChanged` 里不能立刻读 `_storyEditorViewModel.TodoText`。要在 `TextChanged` 里直接从 `TextBox` 抓 `_pendingStoryTodoText`，保存时读它；程序设置 VM 属性时要同步 `_pendingStoryTodoText`。
3. **写回目标只认载入时记下的那一句**：`_storyTodoEditingChapterCode / _storyTodoEditingStableId / _storyTodoEditingRowNumber`，不要用保存时的 `_currentStoryRowIndex`（换句时它已是新句）。
4. 只在 `LoadStoryRowIntoUi` 这条中心入口调 `LoadStoryTodoIntoUi`（换句/撤销/重做都能覆盖）；`RefreshStoryTodoPanel` 里不要存盘。
5. 列表只在「载入章节 / 真正存盘成功」时重建；换句只刷文本框和归属记录，不重建整个列表（否则快速切句会卡）。
6. **只保留一个保存状态**：用编辑器右上角的 `SaveStatusText`，不要给备注另造「已保存」指示灯。
7. 写入若失败返回 false 不抛；别为了新功能改成把编辑器搞挂。老备注迁移标记为脏但不立即在载入过程中写盘，等下一次真实保存。

### 最小回归

- 输入后 350ms 内切句/换章/关窗，备注不丢且不写到下一句。
- 插句/删句后备注仍跟着原句；被删句的备注保留且「该句已删除」；老行号备注首次打开会补 StableId。
- 勾已处理即时落盘、只灰显；过滤/搜索下手动勾选仍能正确保存、导出结果与当前数据一致。
- 一键升级 Issue 后不重复，离线时进草稿，联网重试成功；原备注状态符合最终定下的口径。

---

## 二、素材标签

### 已实现（别重做）

- 设计是**扁平标签**：没有维度、没有分组；标签定义全库共用；颜色只影响文字（不铺底色）；同一标签名不区分大小写去重，空白折叠。
- 数据落点：
  - 项目自包含（新结构）：`<项目>/Tools/asset-index.json`
  - 旧独立素材库：`<素材库>/Tools/asset-metadata.json`
  - 统一由 `WorkspacePathUtility.GetAssetMetadataPath` 分流，不要在调用方自己判断。
- 文档形状（`AssetMetadataDocument`，`version = 1`）：

```json
{
  "version": 1,
  "tags": {
    "紧张": { "color": "#RRGGBB" }
  },
  "assets": {
    "Assets/背景图/示例.png": ["紧张", "夜"]
  }
}
```

  - `assets` 的键是相对当前素材库根的路径（自包含项目相对项目根，实际通常以 `Assets/...` 开头）；生成/查键的唯一出口是 `AssetMetadataService.GetAssetKey`。
  - 文件已删除时条目仍留在 `assets` 里方便恢复；标签定义也不因没有文件而删。分类筛选计数只统计**文件仍存在**的条目。
  - 读：损坏 JSON 抛带路径的 `InvalidDataException`，绝不覆盖原文件；文件缺失/空文件按空文档。写：先同目录 `.<guid>.tmp` 再覆盖（`AssetMetadataService.Write`）。
- 支持标签的分类（`SupportsTags`）：**背景图、道具图片、音乐、环境音、特殊音效、视频** 共 6 类。
  - 不支持：函数、立绘、角色滤镜、项目图标（函数/立绘/滤镜不走文件标签体系；不露标签菜单和筛选）。
- 入口：
  - 打标：图片查看器（背景图/道具图）、音频详情（音乐/环境音/特殊音效共用 BGM 详情）、视频详情里的 `AssetTagStrip`。弹窗里勾选/新建标签+颜色。
  - 管理：分类卡右键「标签」→ `ShowAssetCategoryTagManagerAsync`（改多名、改色、合并到已有标签；同批交换/链式改名会被拦截提示）。
  - 筛选：路径栏漏斗，`MainWindow.AssetTags.cs`。搜索按空白分词，词首 `#` 会被去掉；同时选多个标签是 AND；搜索覆盖名称/编号/标签；筛选按分类隔离，换分类清空。人像分类等不露筛选。
- 改名/删除/重排：所有素材改名/重排链路必须调 `MigrateAssetTagPath(s)`；`MigratePaths` 按旧→新路径字典迁移并合并去重。旧/新数量对不上又没有 `preNormalizeOrder` 时故意不迁移，宁可留成丢失键也不错配。
- 主要代码：`Services/AssetMetadataService.cs`、`Services/TagColorUtility.cs`、`MainWindow.AssetTags.cs`、`Controls/AssetTagStrip.xaml(.cs)`、`MainWindow.AssetLibrary.Browser.cs`（`SupportsTags` 和筛选按钮可见性）。

### 剩余待办

- [ ] **P0　批量改名/改色改成一次原子写**（当前唯一明确功能缺口）
  - 现状：`MainWindow.AssetTags.cs` 的 `ShowAssetCategoryTagManagerAsync` 保存时对每一行循环调用 `RenameTag` / `SetTagColor`；每次都 `Read → Write` 整份 JSON。中途 IO 失败会留下前几行已改、后几行没改的部分结果。
  - 建议：在 `AssetMetadataService` 增加一次批处理入口（例如接收 `Renames` + `Colors`）：读一次文档 → 统一校验/规整名字（保留现有「改名到已有标签 = 合并、保留目标颜色」语义）→ 全部应用到内存 → 只 `Write` 一次。
  - UI 层仍保留现在的冲突预检（同批目标名撞到另一条正被改名的旧名：交换/链式改名拦截；改空名按原名）。失败不刷新界面也不报成功，保持原文件不变。
  - 验收：正常批量改名+改色只发生一次文件替换；中间失败（只读/占用）文件内容完全不变；改名到已有标签合并去重；普通改名和改色仍生效。
- [ ] **P1　修正新结构下的错误文案和旧注释**
  - `ReportAssetMetadataError` 的提示仍写「asset-metadata.json 没有被覆盖」；自包含项目实际文件是 `Tools/asset-index.json`。应按 `GetAssetMetadataPath` 的实际路径提示（老库仍可显示旧名）。
  - `MainWindow.AssetTags.cs` 顶部注释、`AssetMetadataService` 顶部注释、报错日志里的旧文件名同样过期。
- [ ] **P2　是否扩展标签范围（需要产品拍板，不是 bug）**
  - 目前明确不支持函数、立绘、角色滤镜、项目图标；如果以后要支持立绘（角色/图层）等，需要先定数据键和 UI 入口，不要直接复用文件路径到非文件素材。
  - 标签管理弹窗目前只列出「当前分类正在用且文件仍存在」的标签；已丢失文件仍在用的标签、或只存在于其它分类的标签不会列出。若要做「全库标签清理/全局管理」需另加界面；现有 `GetAllTagNames` / 文档结构已支持全量读取。
- [ ] **P2　补测试**：旧文档提过 `Scripts/Test-AssetVariantsAndTags.ps1`，当前 `Scripts/` 已没有这个脚本。可在 `Tests/LogicSelfTest` 或新的静态脚本补：改名单写、合并语义、颜色、迁移（含数量不等不迁移）、损坏 JSON 不覆盖、批量失败原子性。

### 约束

- 保持 JSON 字段/版本和路径键口径，不要改存到文件名或其它 meta；旧独立素材库仍要能读。
- 所有新建/改名/重排/删除素材入口都要走标签迁移；详情页保存标签后要刷新当前标签条、筛选标签面板和筛选结果。
- 标签颜色按主题做可读文字色（`TagColorUtility.GetReadableTextColor`）；存储颜色不随主题改。

---

## 三、协作（多人协作与版本管理）

### 已实现（P0–P8 客户端主干都在代码里）

代码主入口 `MainWindow.Collaboration.cs`（约 2569 行）+ `Controls/CollaborationLoginPage.*`、`CollaborationSetupPage.*`；服务主要在 `Services/Git*.cs / Gitee*.cs / IssueService.cs / ChapterClaimService.cs / AssetManifestService.cs / AssetPackService.cs / HttpAssetTransport.cs / HttpClaimService.cs / ServerSettingsService.cs / TeamRoleService.cs`。设计原文：`Docs/2026-12-09-多人协作与版本管理-设计.md`（头部「未开工」过期，看 §16 已落地）。

- **P0 本地 git**：LibGit2Sharp。初始化 `main`、生成 `.gitignore`/`.gitattributes`、状态/勾选提交、历史、单文件还原、建工作分支。
  - 进 git：`Chapters/`（JSON 等文本）、`Tools/` 配置/清单、认领、角色表、`.team/roles.json` 等。
  - 不进 git：`Assets/`、`Voice/`、`Derived/`、各种 `*Backups/`、CSV、本机缓存（`.asset-hash-cache.json`、`.asset-cache`、`.issue-cache.json`、`.issue-drafts.json`、`.server.json`、last-view/package-selection 等）；文本统一 LF。
- **P1 账号**：Gitee / GitHub / 自建服务器（Gitea/Forgejo）私人令牌验证；Windows 凭据管理器保存 token（资源名 `GalExcleTools.Git`，按平台+账号区分）；Gitee / GitHub 都在浏览器官方令牌页生成后粘贴回来（2026-12-25 移除 GitHub OAuth App `client_id` 与设备码入口）；git remote 只存账号名不落 token。
- **P2 远端**：连接/测试、fetch、pull（已允许普通合并）、push、建仓/克隆到项目、对象级传输进度；`GitService` 统一后台线程调用。
- **P3 素材清单**：`Tools/asset-manifest.json`（路径 → 大小 + sha256），哈希缓存 `.asset-hash-cache.json`（按大小+mtime），首次扫 21GB 会慢；扫描写盘与前后数量提示。
- **P4 素材增量包**：并进「项目包导出与导入」整页（`ProjectPackagePage` / `MainWindow.PackageExport.AssetPack.cs`），按「上次导出提交」的清单差异打包，可加密/分卷/校验；导入走事务回滚。包是一次性传输物，成功导入后删包（旧版本不可从包回滚，是已定取舍）。
- **P5 Gitee 合并请求**：PR 列表、创建（需非 main 的工作分支）、合并、查看文件级改动（本地两分支差异，最多显示 40 条后提示去网页）。
- **P6 Gitee Issue**：未关闭列表、创建、评论、离线草稿重试、正文隐藏章节标记 `<!--tfac:chapter=章节代号-->`、章节缓存；章节卡悬停追加未关闭 Issue 数。
- **P7 冲突/认领**：
  - 冲突页：文件级「用我的 / 用对方的」；`story.document.json` 可「语义合并」（按 StableId 合并，同一格两边都改才列为冲突，最多展示 20 条）。
  - 故事文档等合并由冲突 UI 解决；拉取后的 `MergeStatus.Conflicts` 会提示。
  - 章节认领：`Tools/claims.json`，24 小时 TTL，过期清理；被占时界面询问是否强制接管；项目英文代号改时同步迁移认领记录。
- **P8 可选服务器 / 镜像**：
  - 客户端接口已留：`IAssetTransport` → `HttpAssetTransport`（`HEAD/GET/PUT {base}/objects/{sha256}`，Bearer token 可选）；`IClaimService` → `HttpClaimService`（`GET {base}/claims`、`POST {base}/claims` `{chapterCode,member,note,force}`、`DELETE {base}/claims/{code}?member=...`）。没有配服务器就用 `FileClaimService` 读写 `claims.json`、素材走增量包。
  - 项目配置 `Tools/.server.json`（机器本地、忽略）：`Url / MirrorUrl / MirrorAccount`；服务器 token 存凭据管理器 `server:主机`，GitHub 镜像 token 存 `github:账号`。
  - 页面上可选「测试服务器 / 上传缺失素材 / 下载缺失素材 / 保存并连接 / 同步 GitHub 镜像」。上传/下载按清单 sha256 逐个对象，现有文件跳过、本地缺失计数。
  - GitHub 镜像：只有 `.team/roles.json` 里角色为 `admin` 或 `主策` 的账号能手动点同步；推到名为 `github` 的独立 remote，不改 origin 上游；GitHub 侧只增不删（设计口径）。

### 剩余待办

- [ ] **P0　协作页 ↔ 素材增量包页的「推送后待发 / 更新后待收」没有接线**
  - 设计：推送 = 推 git + 把有新素材的情况提示「待发」并跳「项目包/素材增量包」页；更新 = 拉 git + 对清单显示「待同步」并跳同一页导入。协作页不另造导出 UI。
  - 现状：`MainWindow.Collaboration.cs` 里没有任何对 `ShowProjectPackagePage` / `ProjectPackagePage` 的调用，也没有「待发/待同步/有包要收」状态；`CollaborationPushButton_Click` 只是 `GitService.Push`，清单扫描是单独的「扫描素材」按钮，增量包导出/导入只能自己从别处打开项目包页。
  - 要做：推送前/后检查 `AssetManifestService.Compare` / 上次导出记录，有新/改素材时把「待发」显示出来并提供跳到增量包导出；拉取成功/启动时用本地清单对账 `MissingPaths` 显示「待同步 N」，跳到增量包导入。注意清单可能过期：先扫描或明确提示，不要把「没清单」误报成没素材。
- [ ] **P1　TODO 备注一键升级成 Issue**（与第一节同一项）
  - 协作侧已有 `_issueService` 草稿、`IssueChapterMarker.Append`、Gitee Issue 创建；缺的是从 `StoryTodoNote` 发起入口和创建后回写本地备注状态的约定。
- [ ] **P1　PR 审阅流程未完成**
  - `IPullRequestProvider` 注释明说：正式的 **Approve / Request changes** 要等 Gitee 端点实测后再补；目前模型只有待审/已合并/已关闭，没有「已通过 / 需修改」。
  - `GiteePullRequestProvider.CommentAsync` 已实现接口，但 `MainWindow.Collaboration.cs` 没有调用（只接了 Issue 评论）；PR 评论按钮/流程未接。
  - 先实测 Gitee PR 审阅/评论端点，再补 provider 与界面。
- [ ] **P1　Gitee 真实链路待实测**
  - 文档说 Gitee PR/Issue 端点「以实测为准」，HTTP 错误只展示状态码+正文、不静默重试。需要真实 Gitee 私有仓 + token 跑：建仓/克隆、PR 列表/创建/合并/改动、Issue 列表/创建/评论、断网草稿与重试、章节角标缓存。
  - 仓库内无自动化测试覆盖这些 HTTP 链路。
- [ ] **P1　其它平台只做到 git，没有 PR / Issue**
  - `IPullRequestProvider` / `IIssueProvider` 只有 Gitee 实现（`GiteePullRequestProvider` / `GiteeIssueProvider`）；GitHub、自建 Gitea/Forgejo 能登录/克隆/推拉（自建视配置），不能用应用内 PR/Issue。需要更多 provider 就按这两个接口加。
  - PR / Issue 列表现在都只取一页 `per_page=50`，没有翻页/下一页（超过 50 条会漏）。
- [ ] **P2　Issue 能力仍是最小集**
  - 有：未关闭列表、创建、评论、离线草稿、章节标记/角标。
  - 没有：关闭/重开、指派、标签、搜索/筛选、和 PR 的显式关联、附件等。按需加，不是当前阻塞。
- [ ] **P2　章节认领未进章节卡/编辑器**
  - 现在只能在协作页手工填章节代号认领/释放，读取也只在该页列表；章节卡不显示谁认领、进剧情编辑器不提醒。它是软锁，**设计上不会也不能强行拦编辑**；若要减少撞车，可把认领状态加到章节卡/编辑器顶部提示。
- [ ] **P2　可选服务端本身不在仓库**
  - 客户端协议已留好，但仓库没有 server 实现、部署脚本、鉴权体系；不配服务器现有纯 Gitee + 增量包流程就是完整主线。
  - 没有标准 git-lfs batch 适配层（`IAssetTransport` 只有简单对象接口）；没有服务端自动 GitHub 镜像（当前按设计为管理员手动）；HTTP 下载后目前没有再复算 sha256（代码核对发现，建议加校验）；服务端传输没有字节级进度条，只有逐对象进度。
- [ ] **P2　陈旧文案/注释**
  - `MainWindow.Collaboration.cs` 顶部注释还写「P0 范围…后续接入」，`ShowCollaborationPage` 的副标题仍是 `{项目名} · 本地版本管理（P0）`。
  - `GitRepositoryService.Pull` 遇到冲突返回的摘要还写「冲突页在 P7 接入」，但冲突页已经存在；更新为当前行为即可。

### 已知边界 / 取舍（不是待办，但别当 bug 改）

- Gitee 免费配额：私有仓协作人数、单仓约 500MB；素材本体不进 git，只进清单/增量包/可选服务器。
- Gitee 附件/下载不支持 Range、无断点续传；网络失败会展示服务端 HTTP 状态与正文。
- 素材包导入成功即删；旧版本素材不可由应用恢复（本机若仍有旧文件或接了服务器除外）。
- GitHub 镜像只作备份/展示，普通成员只推 Gitee；管理员角色缺失时一律按非管理员。
- 远程合并文本会走冲突页，但非故事 JSON / 二进制/大文件并不做自动语义合并；素材本体按清单/包比较，不走 git。
- 提交身份优先读仓库本地 `.git/config`，缺的字段由当前登录账号派生并在首次提交写回仓库配置；不再提供本机默认身份设置，也不要恢复「提交署名单页」。

### 最小回归

1. 新仓初始化 → 勾选提交 → 历史/还原 → 建工作分支 → 连远端测试 → 推/拉；本地与远端都改同一 JSON 时冲突页三键（我的/对方/语义合并）。
2. 素材新增/修改后：扫描清单数量正确；增量包导出→导入回滚/校验；**验证待补的协作页待发/待收提示**。
3. Gitee 真仓：PR 创建/列表/合并/改动/评论；Issue 创建/评论/断网草稿重试/章节角标；PR/Issue 超过 50 条时确认截断是否可接受。
4. 认领冲突与 24 小时过期/强制接管/释放/项目英文代号迁移。
5. 可选服务器：配置/清空、测试（404 视为可达）、上传缺失、下载缺失、token 不落仓库/日志；管理员/非管理员镜像权限。

---

## 交接提醒

- 生成本清单前工作树干净，`Docs/` 里旧文档仍可查；但多数旧文档的状态头已过期，以本清单和当前源码为准。
- 仓库约定：改代码后按 README 的命令自行构建/运行，不要把「静态检查通过」当成已编译/已实测。
- 建议施工顺序：**素材标签批量原子性（小而闭环） → TODO 搜索/过滤/导出 → 协作 PR 实测与待发接线 / TODO→Issue**；服务端与其它平台 provider 属可选扩展。
