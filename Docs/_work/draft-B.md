# draft-B · GalExcleTools 项目工作流候选素材

## 项目生命周期与身份

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| B-01 | 新建项目的默认英文代号由常量 `DefaultNewProjectCode` 指定为 `"NEW"` | repo:MainWindow.Workbench.cs:279 | 一手已核 | `private const string DefaultNewProjectCode = "NEW";` | — | 4.0.0 | — |
| B-02 | 新建项目的默认名称按 `新项目_yyyyMMdd_HHmmss` 时间戳格式生成，而非固定名 | repo:MainWindow.Workbench.cs:332 | 一手已核 | `var baseName = $"新项目_{DateTime.Now:yyyyMMdd_HHmmss}";` | — | 4.0.0 | — |
| B-03 | 读取项目时 `ProjectName` 或 `ProjectCode` 为空白则回退为项目文件夹名 | repo:Services/ProjectWorkspaceService.cs:84 | 一手已核 | `string.IsNullOrWhiteSpace(meta.ProjectName) ? projectName : meta.ProjectName,` | — | 4.0.0 | — |
| B-04 | 英文代号变更校验抛出 `IOException`/`UnauthorizedAccessException`/`InvalidOperationException` 时，界面提示「无法修改项目英文代号」并中止 | repo:MainWindow.ProjectIdentity.cs:72 | 一手已核 | `ShowFloatingTip(InfoBarSeverity.Warning, "无法修改项目英文代号", error.Message);` | — | 4.0.0 | — |
| B-05 | 代号修改的二次确认要求再次输入新值，英文与中文分别使用「再次输入新的英文代号以确认」「再次输入新的中文代号以确认」 | repo:MainWindow.ProjectIdentity.cs:88 | 一手已核 | `editCode ? "再次输入新的英文代号以确认" : "再次输入新的中文代号以确认",` | — | 4.0.0 | — |

- ① 对外入口/API：项目卡点击更新 `LastOpenedAt` 后重读项目并进入详情（MainWindow.Workbench.cs:209-215）；「新建/导入项目」卡调用 `CreateProjectFromAddCardAsync`（MainWindow.Workbench.cs:270-273、287-327）；详情页「英文代号/中文代号」两行分别调用 `EditProjectIdentityAsync(editCode: true/false)`（MainWindow.ProjectIdentity.cs:19-27）；服务 API `CreateProject`（Services/ProjectWorkspaceService.cs:507）、`RenameProject`（:578）、`UpdateProjectInfo`（:600）、`DeleteProject`（:687）。
- ② 失败或降级分支：修改英文代号前 `ValidateProjectCodeChange` 异常时提示并返回（MainWindow.ProjectIdentity.cs:68-73）；修改中文代号时目标同名文件夹已存在则返回「同名项目文件夹已存在。」（MainWindow.ProjectIdentity.cs:44-49）；`CreateProject` 目标文件夹已存在抛 `IOException`（Services/ProjectWorkspaceService.cs:516-519），创建中途失败调用 `DeleteDirectoryQuietly` 删除半成品后重抛（:542-547）；读取项目 meta 异常时走 `ProjectDataRecoveryService.ReadJson` 并记录警告（:71-80）；删除后目录仍存在则保留详情页，仅目录消失才清空当前项目（MainWindow.Workbench.cs:944-951）；`DeleteProject` 通过 `RecycleBinUtility.DeleteDirectory` 删除（Services/ProjectWorkspaceService.cs:687-690）。
- ③ 默认值/常量/限制：项目文件夹前缀为空字符串（Services/ProjectWorkspaceService.cs:19）；项目按 `<目录>/Tools/project.meta.json` 存在与否枚举（:43-46）；默认名冲突时从 `_2` 开始追加以避重（MainWindow.Workbench.cs:333-339）；读取项目名/代号空白回退文件夹名（Services/ProjectWorkspaceService.cs:84-85）。

## 项目概览资料编辑

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| B-06 | 项目介绍行在一句话简介为空且存在正文非空的分类时显示「已填写 N 个分类」 | repo:MainWindow.ProjectIntro.cs:45 | 一手已核 | `? $"已填写 {filledSections.Count} 个分类"` | — | 4.0.0 | — |
| B-07 | 项目介绍对话框结束时在 `finally` 中调用 `saveDebouncer.Flush()` / `Dispose()`，落盘待保存修改 | repo:MainWindow.ProjectIntro.cs:381 | 一手已核 | `saveDebouncer.Flush();` | — | 4.0.0 | — |
| B-08 | 制作人员行在主创名单为空且存在成员名单非空的分类时显示「已填写 N 个分类」 | repo:MainWindow.ProjectCredits.cs:57 | 一手已核 | `? $"已填写 {filledSections.Count} 个分类"` | — | 4.0.0 | — |
| B-09 | 平台对话框的每次勾选变更都把选中值用 `" / "` 连接后调用 `UpdateProjectPlatform` 保存 | repo:MainWindow.ProjectPlatform.cs:88 | 一手已核 | `var platformText = string.Join(" / ", editor.GetSelectedValues());` | — | 4.0.0 | — |
| B-10 | 项目平台保存最终失败时弹出错误提示「项目平台保存失败」，说明详情见日志 | repo:MainWindow.ProjectPlatform.cs:148 | 一手已核 | `ShowFloatingTip(InfoBarSeverity.Error, "项目平台保存失败", "详情见日志。");` | — | 4.0.0 | — |

- ① 对外入口/API：概览三行点击入口分别打开编辑对话框（MainWindow.ProjectIntro.cs:69-72、MainWindow.ProjectCredits.cs:81-84、MainWindow.ProjectPlatform.cs:34-37），进入项目详情时刷新三行（MainWindow.Workbench.cs:1097-1102）；平台写入服务 `UpdateProjectPlatform`（Services/ProjectWorkspaceService.cs:151），另有 `UpdateProjectTexts`（:137，允许文件内未见界面调用点）。
- ② 失败或降级分支：平台保存捕获 `IOException`/`UnauthorizedAccessException`/`InvalidOperationException` 并写 Error 日志，关闭后仍失败则重试并提示（MainWindow.ProjectPlatform.cs:94-101、126-129、146-149）；介绍/制作人员的加载警告写入 Tooltip 与对话框警告条（MainWindow.ProjectIntro.cs:49-52、128；MainWindow.ProjectCredits.cs:61-64、140）；介绍/制作人员保存结果由 `Save()` 返回值写回自动保存状态（MainWindow.ProjectIntro.cs:145-151；MainWindow.ProjectCredits.cs:157-163）。
- ③ 默认值/常量/限制：介绍推荐分类固定 8 个（MainWindow.ProjectIntro.cs:22-32）；制作人员推荐职位分为 4 组（MainWindow.ProjectCredits.cs:25-44）；对话框宽度下限 `MinWidth = 440`（MainWindow.ProjectIntro.cs:127；MainWindow.ProjectCredits.cs:139；MainWindow.ProjectPlatform.cs:48）；删除分类需连续点击两次（MainWindow.ProjectIntro.cs:329-334；MainWindow.ProjectCredits.cs:341-346）；`UpdateProjectTexts` 对空白值写 `null`、其余 `Trim()` 并刷新 `LastEditedAt`，`UpdateProjectPlatform` 同理（Services/ProjectWorkspaceService.cs:137-160）。

## 项目包导出与导入

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| B-11 | 项目详情导出入口 `ExportProjectWithSelectionAsync` 调用 `ShowProjectPackagePage(project)` 打开整页导出 | repo:MainWindow.Workbench.cs:619 | 一手已核 | `ShowProjectPackagePage(project);` | — | 4.0.0 | — |
| B-12 | 打开导出页时若没有上次记住的勾选则调用 `ResetToDefault()` 应用默认勾选 | repo:MainWindow.PackageExport.cs:97 | 一手已核 | `_packageSelection.ResetToDefault();` | — | 4.0.0 | — |
| B-13 | 自定义口令加密时，口令 `Trim()` 后长度小于 `ExportEncryptionService.MinPassphraseLength` 则中止导出 | repo:MainWindow.PackageExport.cs:957 | 一手已核 | `if (passphrase.Trim().Length < ExportEncryptionService.MinPassphraseLength)` | — | 4.0.0 | — |
| B-14 | 清单存在但工作区找不到同名项目时，导入提示「导入是就地合并/替换，不会新建项目」并中止 | repo:MainWindow.Workbench.cs:754 | 一手已核 | `: $"工作区里没有名为「{manifest.Name}」的项目。导入是就地合并/替换，不会新建项目。");` | — | 4.0.0 | — |
| B-15 | 导入过程任一步抛异常时，`ImportAsync` 在 catch 中调用 `transaction.Rollback()` 回滚本次写入 | repo:Services/ProjectPackageImportService.cs:359 | 一手已核 | `var rollbackError = transaction.Rollback();` | — | 4.0.0 | — |

- ① 对外入口/API：项目详情导出/导入行分别调用 `ExportProjectWithSelectionAsync`（MainWindow.Workbench.cs:624-632）与 `ImportProjectFromUiAsync`（:920-923）；导出页按钮「选择保存位置并导出」调用 `ExportPackageFromPageAsync`（MainWindow.PackageExport.cs:337-345）；导出页三种模式 RadioButton（:210-233）；服务 API `Inspect`（Services/ProjectPackageImportService.cs:37）、`ImportAsync`（:136）、`CountFilesThatReplaceWouldDelete`（:421）。
- ② 失败或降级分支：体积统计失败时允许导出且提示体积显示 0（MainWindow.PackageExport.cs:881-897）；统计进行中或未勾选任何范围时拒绝导出（:930-941）；口令过短提示并返回（:957-964）；加密包头读不出、取消密钥输入则返回，明文临时包在 `finally` 删除（MainWindow.Workbench.cs:666-681、719-723）；包空、无项目清单、或找不到目标项目分别提示并中止（:698-711、747-756）；导入前统计替换删除数失败只记警告不挡导入（:795-799）；路径越界、解压长度不符、SHA-256 校验失败抛出异常（Services/ProjectPackageImportService.cs:214-217、232-236、334-339）；导入异常回滚，回滚失败时把回滚错误并入 `IOException`（:357-367）。
- ③ 默认值/常量/限制：无记住勾选时套默认（MainWindow.PackageExport.cs:93-98）；默认只展开素材节点（:102-103）；加密区默认「随机密钥（推荐）」选中（:534-539）；保存对话框类型为「TFACStorybox 项目包」`.zip`（:980），建议名 `<项目名>_yyyyMMdd_HHmmss`（:978）；替换确认警告阈值为 `Math.Max(20, packageFileCount * 3)`（MainWindow.Workbench.cs:807-810）；解压分块缓冲 1 MiB（Services/ProjectPackageImportService.cs:478）；清单条目名取 `WorkspacePackageManifest.FileName`（:30）。

## 备份恢复与数据迁移

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| B-16 | 素材库卡右键「备份」的处理先弹备注输入框，取消（备注为 `null`）则不创建备份 | repo:MainWindow.Workbench.cs:958 | 一手已核 | `var note = await ShowBackupNoteDialogAsync("备份素材库", assetLibrary.Name);` | — | 4.0.0 | — |
| B-17 | 文件夹备份最多保留 3 份 | repo:Services/FolderBackupService.cs:16 | 一手已核 | `private const int MaxFolderBackupCount = 3;` | — | 4.0.0 | — |
| B-18 | 还原时若所选备份文件不存在则抛出 `FileNotFoundException` | repo:Services/FolderBackupService.cs:115 | 一手已核 | `throw new FileNotFoundException("选择的备份文件不存在。", backup.Path);` | — | 4.0.0 | — |
| B-19 | 还原流程在清空目标文件夹阶段调用 `RecycleBinUtility.DeleteFile` 删除文件 | repo:Services/FolderBackupService.cs:265 | 一手已核 | `RecycleBinUtility.DeleteFile(filePath);` | — | 4.0.0 | — |
| B-20 | 项目 JSON 损坏时自动备份文件名为 `<源文件名>.corrupt-<最后写入时间 yyyyMMdd-HHmmss>.bak` | repo:Services/ProjectDataRecoveryService.cs:77 | 一手已核 | `var fileName = $"{Path.GetFileName(sourcePath)}.corrupt-{stamp}.bak";` | — | 4.0.0 | — |

- ① 对外入口/API：素材库卡右键菜单「备份」「还原」（MainWindow.Workbench.cs:591-592）分别调用 `BackupAssetLibraryFromUiAsync`（:954）与 `RestoreAssetLibraryFromUiAsync`（:988）；服务 API `CreateBackup`（Services/FolderBackupService.cs:32）、`Restore`（:106）、`GetBackups`（:135）；项目 JSON 容错读取 `ReadJson`（Services/ProjectDataRecoveryService.cs:34）；读取项目 meta 时调用恢复服务（Services/ProjectWorkspaceService.cs:71-74）。
- ② 失败或降级分支：目标文件夹不存在时备份/还原抛 `DirectoryNotFoundException`（Services/FolderBackupService.cs:40-43、108-111）；备份文件不存在抛 `FileNotFoundException`（:113-116）；恢复解压到临时目录，`finally` 中递归删除临时目录（:118-132）；无备份时界面提示「没有素材库备份」并返回（MainWindow.Workbench.cs:992-1001）；素材库备份/还原异常时弹错误提示并写日志（:977-985、1023-1033）；项目 JSON 文件缺失返回 `(null, null, null)`，读取/解析失败先备份并返回警告与原始异常，自动备份失败返回「自动备份失败」警告（Services/ProjectDataRecoveryService.cs:41-44、59-68、86-89）；写项目 meta 前经恢复服务读取旧文件，警告只记日志，随后以新 `ProjectMeta` 写回（Services/ProjectWorkspaceService.cs:836-848）。
- ③ 默认值/常量/限制：备份文件名 `<nameSeed>_yyyyMMdd_HHmmss[_note][_n].zip`，同名已存在时追加 `_1`、`_2`…（Services/FolderBackupService.cs:48-58）；备份跳过 `ProjectBackups`、`AssetLibraryBackups`、`ChapterBackups`、`UnrealBackups`、`Backups` 路径段（:187-196）；压缩进度上限 90%，备注写入 94%，清理 97%（:74-99）；`GetBackups` 只枚举顶层 `*.zip` 并按 `CreatedAt` 倒序（:143-147），无备注显示「无备注」（:228）；恢复备份目录为 `<项目>/Tools/RecoveryBackups`（Services/ProjectDataRecoveryService.cs:14-19）；同一损坏版本重复读取只保留一份备份（:79-82）。

## 缺口

- 只被允许读取派单列出的 10 个文件；以下相关实现未核：`ProjectIdentityMigrationService`（`ValidateProjectCodeChange`、`ChangeProjectCode`、`RenameProjectName` 的实际迁移范围与失败模式，MainWindow.ProjectIdentity.cs:68、103-104 仅见调用）、`IdentityChangeDialogs` 中的 `PromptIdentityValueAsync` / `ConfirmIdentityChangeAsync`（输入校验与取消判定）、`ChapterCodeService`、`DeleteProjectAsync` 与 `EnsureProjectRootDirectory` 的定义、`ProjectPlatformCatalog`（平台分组与默认值）。
- 项目概览资料：`ProjectIntroService` / `ProjectCreditsService` 的 `Load` / `Save` 失败规则与实际文件路径未一手核对（`Tools/project.intro.json`、`Tools/project.credits.json` 仅见 MainWindow.ProjectIntro.cs:14、MainWindow.ProjectCredits.cs:14 的注释，属二手线索）；`FinishProjectInfoDialog` 定义与失败重试行为未见；`ProjectRelease.cs`、`ProjectCompletion.cs` 及其服务不在允许文件；`UpdateProjectTexts` 在允许文件内只有定义（Services/ProjectWorkspaceService.cs:137），是否仍被界面调用未确认。
- 项目包：`PackageSelectionService`（`ReadCheckedKeys` / `WriteCheckedKeys` 与默认勾选口径）、`PackageTreeBuilder` / `PackageSelectionState.ResetToDefault`、`ExportEncryptionService` / `ExportEncryption`（加密格式、KDF、`MinPassphraseLength` 数值、恢复码与 `.tfcakey` 弹窗）、`AssetPackService`、`ProjectImportView`（替换/合并默认选项）、`PackageArchiveLayout`（根目录识别）均未读；分卷只在 MainWindow.PackageExport.cs:201 的注释中出现，在 10 个允许文件中检索 `分卷`、`Split`、`spanned`、`MaxVolume` 只命中该注释，未找到实现。
- 备份与数据迁移：`ProjectRootMigrationService`、`ProjectSelfContainedMigrationService`、`LegacyCacheMigrationService` 不在允许文件，启动迁移的触发点与失败降级无法确认；`ShowBackupNoteDialogAsync`、`ShowFolderBackupProgressDialogAsync`、`ShowFolderRestoreDialogAsync` 的定义未见（MainWindow.Workbench.cs:958、964、1003 仅见调用）；章节/项目级备份入口不在允许文件，允许文件内只看到素材库卡右键入口（MainWindow.Workbench.cs:591-592）；MainWindow.Workbench.cs:967、992、1011 使用的 `AssetLibraryBackupsFolderName` 在允许文件中的同名定义为 Services/FolderBackupService.cs:22 的 `private const`，无法从 `MainWindow` 访问，其可见定义需其它文件确认。
- 未构建、未运行、未执行测试；所有 UI 行为仅为源码静态核对，弹窗、进度与真实文件写入结果未实跑。
- 允许文件内未发现可直接对质的矛盾；MainWindow.ProjectIdentity.cs 的代号修改走 `_projectIdentityMigrationService`，它与 `ProjectWorkspaceService.RenameProject` / `UpdateProjectInfo` 的关系未在允许文件内确认。
