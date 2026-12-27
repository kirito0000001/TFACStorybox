# draft-I · 热更新（Q7）候选素材账本

> 采集范围：派单允许的 10 个文件（只读）；未构建、未运行、未联网。状态均为源码逐字核对 `一手已核`，不含自测。证据中的全角 `｜｜` 为规避表格竖线，对应源码里的 `||`。

## 热更新 · 检查与版本

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| I-01 | `MainWindow.CheckUpdateOnStartupAsync` 在非 DEBUG 编译下先 `Task.Run(RunStartupCleanup)`，延时 `UpdateStartupCheckDelay`（5 秒）后调用 `Update.CheckOnStartupAsync()`；`catch (Exception)` 只写 `ToolboxLog.Warn` 并弹 Error 浮动提示，不向启动流程抛出；DEBUG 分支仅 `await Task.CompletedTask`。 | repo:MainWindow.Update.cs:299 | 一手已核 | `await Task.Delay(UpdateStartupCheckDelay);` | — | 4.0.0 | — |
| I-02 | `CheckForUpdateAsync` 在联网前用 `UpdateVersion.TryParse(request.CurrentVersion)` 解析本机版本；解析失败直接返回 `UpdateCheckStatus.Failed`，提示「本机版本号（…）读不出来，无法比较，请到 Gitee 手动下载。」，Detail 为「本机版本号解析失败。」。 | repo:UpdateKit/Core/UpdateService.cs:74 | 一手已核 | `if (!UpdateVersion.TryParse(request.CurrentVersion, out _))` | — | 4.0.0 | — |
| I-03 | 清单版本经 `UpdateVersion.CompareSemantic(version, request.CurrentVersion)` 与当前版本比较，结果小于等于 0 时返回 `UpdateCheckStatus.Latest`（文案「当前已是最新版本：…」），不返回 UpdateAvailable。 | repo:UpdateKit/Core/UpdateService.cs:404 | 一手已核 | `if (comparison <= 0)` | — | 4.0.0 | — |
| I-04 | 取到 Release 附件后按文件名 `toolbox-update.json`（`StringComparison.OrdinalIgnoreCase`）定位更新清单；附件没有可用 `BrowserDownloadUrl` 时返回 `UpdateCheckStatus.ManifestMissing`，消息带 Release 标签、Detail 记录附件数量。 | repo:UpdateKit/Core/UpdateService.cs:203 | 一手已核 | `UpdateCheckStatus.ManifestMissing,` | — | 4.0.0 | — |

## 热更新 · 下载与校验

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| I-05 | 仅当清单 `delta` 非空、`fileName`/`baseVersion` 非空、`sizeBytes > 0`、`sha256` 归一化后长 64、`baseVersion` 与当前版本 Trim 后不区分大小写相等、且整包大小未知或增量更小时才置 `useDelta = true`；任一不满足则记日志并改走整包。 | repo:UpdateKit/Core/UpdateService.cs:293 | 一手已核 | `&& string.Equals(delta.BaseVersion.Trim(), request.CurrentVersion?.Trim(), StringComparison.OrdinalIgnoreCase)` | — | 4.0.0 | — |
| I-06 | 每卷下载前调用 `HeadContentLengthAsync(payload.DownloadUrl, preflightTimeoutSeconds, …)`；远端 `Content-Length` 有值且不等于清单 `payload.SizeBytes` 时，立即 `_store.DeleteDownloadLeftovers()` 并返回 Failure，不进入该卷 GET。 | repo:UpdateKit/Core/UpdateDownloader.cs:115 | 一手已核 | `var remoteLength = await _client.HeadContentLengthAsync(payload.DownloadUrl, preflightTimeoutSeconds, cancellationToken);` | — | 4.0.0 | — |
| I-07 | 进入下载流程后，包文件只有在逐卷与整包校验（大小、zip magic、整包 SHA-256、包结构）全过后才执行 `File.Move(downloadPath, packagePath, overwrite: true)` 落为正式包名；try 内各失败返回、取消/异常 catch 与成功分支均调用 `_store.DeleteDownloadLeftovers()`，成功后另调 `TrimPackages()`。 | repo:UpdateKit/Core/UpdateDownloader.cs:203 | 一手已核 | `File.Move(downloadPath, packagePath, overwrite: true);` | — | 4.0.0 | — |
| I-08 | `ValidatePackage` 遍历 zip 条目时先把条目名归一化（`/` 转为 `\`）再调 `IsUnsafeEntryName`，命中即返回 `Fail`（不进入清单校验）；该守卫拒绝空名、以 `\` 开头或第二位为 `:`、任一段为 `.`/`..`、段尾为空格或点、含 `Path.GetInvalidFileNameChars()` 的条目。 | repo:UpdateKit/Core/UpdatePackageValidator.cs:103 | 一手已核 | `if (IsUnsafeEntryName(name))` | — | 4.0.0 | — |
| I-09 | `UpdatePackageValidator.Validate` 对 `manifest.Delta` 为真的增量包要求：`BaseVersion` 非空、`Files` 非空、每项 `Path` 非空且 `sha256` 归一化后长 64、可选 `baseSha256` 一旦给出也须长 64，否则返回 Fail；通过后直接 `Pass`（不检查主程序 exe）。 | repo:UpdateKit/Core/UpdatePackageValidator.cs:200 | 一手已核 | `if (string.IsNullOrWhiteSpace(manifest.BaseVersion))` | — | 4.0.0 | — |

## 热更新 · 覆盖器与退出

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| I-10 | `UpdateApplyPlan.Compute` 的删除阶段只把「安装目录有、包内无」且 `whitelist.IsMirrored(path)` 为真的文件加入 delete，白名单外或包内已有的文件进入 skipped；包内文件阶段同样跳过白名单外与内容相同的文件；结果回滚后缀为 `.old-` 加目标版本。 | repo:UpdateKit/Core/UpdateApplyPlan.cs:81 | 一手已核 | `if (!whitelist.IsMirrored(path) ｜｜ package.ContainsKey(path))` | — | 4.0.0 | — |
| I-11 | `UpdateLaunchService.WaitForReadyAsync` 轮询 READY 信号：信号文件含 `READY` 即返回成功；updater 进程提前退出（`IsProcessAlive` 为假）返回失败并提示日志目录；等待达到 `ReadyTimeout`（90 秒）返回「预检超时」；取消返回「已取消等待…」。方法只返回 Ready 结果与原因。 | repo:UpdateKit/Core/UpdateLaunchService.cs:302 | 一手已核 | `if (started.Elapsed >= ReadyTimeout)` | — | 4.0.0 | — |
| I-12 | 覆盖脚本在参数检查、信号目录可写探测、磁盘空间（需包大小×3）、SHA-256 复核、解压与包清单、增量前置、白名单、运行时检查（若清单声明）均通过后才写 READY 信号文件（UTF-8 无 BOM，内容以 READY 开头，含 version、updaterPid、at），随后以 30000ms 超时调用 `Wait-ZdMainProcessExit` 等主程序退出，超时抛 `New-ZdFailure 6`。 | repo:UpdateKit/Assets/热更新覆盖.ps1:988 | 一手已核 | `[System.IO.File]::WriteAllText($ReadySignalPath, $readyText, (New-Object System.Text.UTF8Encoding($false)))` | — | 4.0.0 | — |
| I-13 | `IUpdateHost.ExitForUpdate` 记录「主程序即将退出以完成热更新。」后调用 `FlushStoryBeforeExit()`；刷写异常只写 `ToolboxLog.Warn` 并继续，最后调用 `Application.Current.Exit()`；方法注释称只能在覆盖器写出 READY 之后调用。 | repo:MainWindow.Update.cs:252 | 一手已核 | `ToolboxLog.Warn("退出前刷写章节保存失败，仍然继续退出。", error);` | — | 4.0.0 | — |

## 热更新 · 失败面与界面

| 候选ID | 断言 | 定位 | 状态 | 证据 | 矛盾 | 版本 | 变更 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| I-14 | 点击下载安装器行时，用固定 `UpdateInstallerUrl` 发 GET（`HttpClient.Timeout = 30 秒`、`ResponseHeadersRead`），读完字节后先写 `<install.cmd>.download` 再 `File.Move(..., overwrite: true)` 落到 `%UserProfile%\Downloads\install.cmd`；已下载中时直接 return 防重入；catch 仅接住 HttpRequestException、TaskCanceledException、IOException、UnauthorizedAccessException、NotSupportedException，弹「安装器下载失败」Error 提示，finally 恢复按钮与文案 `install.cmd`。 | repo:MainWindow.Update.cs:68 | 一手已核 | `var destinationPath = Path.Combine(downloadsDirectory, "install.cmd");` | — | 4.0.0 | — |

## 三个短答

① 对外入口/API
- 窗口宿主实现 `IUpdateHost`、`IUpdaterProcessLauncher`、`IToolboxLogSink`、`IUpdateKitLogSink`（`MainWindow.Update.cs:26`）；安装器行点击 `DownloadInstallerRow_Click`（`MainWindow.Update.cs:45`）；设置面板以两个依赖属性接收 `Update`/`Settings`（`UpdateSettingsPanel.xaml.cs:20`、`:27`），更新源下拉变化写回 `Settings?.SetUpdateSourceIndex(combo.SelectedIndex)`（`UpdateSettingsPanel.xaml.cs:60`）。
- 服务入口：`UpdateService.CheckForUpdateAsync`（`UpdateKit/Core/UpdateService.cs:69`）、`TestConnectionAsync`（`:117`）、`DownloadAndVerifyAsync`（`:154`）、`CleanUpdateCache`（`:162`）；覆盖器启动与等待 `UpdateLaunchService.RunAsync`（`UpdateKit/Core/UpdateLaunchService.cs:183`）。
- 脚本对外参数：`-AppProcessId`、`-InstallDir`、`-PackagePath`、`-ExpectedSha256`、`-TargetVersion`、`-ReadySignalPath`、`-ToolboxStableKey` 必填，`-CurrentVersion`、`-WorkingRoot`、`-RuntimeInstallerPath`、`-SkipRuntimeCheck`、`-KeepBackup`、`-NoPause`、`-NoStart` 可选（`UpdateKit/Assets/热更新覆盖.ps1:21`–`:52`）。

② 失败或降级分支
- `UpdateService.cs:74` 本机版本不可解析 → Failed；`:180` 无可用 Release → NoRelease；`:447` 清单反序列化失败 → Failed；`:466`–`:483` Gitee 异常映射为 RateLimited / RepositoryForbidden / RepositoryMissing / Failed。
- `UpdateDownloader.cs:213`–`:225` 取消清理后重抛、其余异常清理并返 Failure；`:309`–`:319` 用户取消不重试、远端大小不符不重试；`:337`–`:339` 重试耗尽返 Failure。
- `UpdateLaunchService.cs:297`–`:313` 提前退出/90 秒超时/取消均返回 `Ready=false`；`UpdateWhitelist.cs:192`/`:200` `FromJson` 缺字段或非字符串抛 `InvalidDataException`（不回落默认）；`热更新覆盖.ps1:159` 找不到白名单抛 `New-ZdFailure 1`，`:1067`–`:1083` 未带 `ZdExitCode` 默认退出码 6 并把错误留在窗口。
- 界面失败分支：`MainWindow.Update.cs:302`–`:307` 启动自动检查异常只记日志并弹 Error 提示；`:79`–`:89` 安装器下载异常弹「安装器下载失败」；`:169`–`:197` 按 Phase 映射提示（Failed → Error「热更新失败」）。

③ 默认值/常量/限制
- `MainWindow.Update.cs:29` 启动检查延时 5 秒；`:36` 安装器 HttpClient 超时 30 秒；`:31`–`:32` 安装器 URL 固定为 GitHub `releases/latest/download/install.cmd`。
- `UpdateDownloader.cs:30` 缓冲 128 KiB；`:33` 重试上限 3 次；`:36` 进度节流 350ms；`:39` 重试间隔单位 500ms；`:42` 连续 30 秒无字节判卡死；`:45`–`:50` 进度刻度 8/70/72/82/92/100；`:298` 第 n 次重试延迟为 `RetryDelayUnit * (attempt - 1)`。
- `UpdateLaunchService.cs:52` READY 超时 90 秒；`:54` 轮询间隔 250ms；`:41` 覆盖脚本名；`:380` 复制脚本最多 3 次、每次间隔 `100 * attempt` 毫秒；`:88`–`:91` 信号文件名为 `UpdaterReady-{yyyyMMdd-HHmmss}-{guid}.signal`。
- `热更新覆盖.ps1:57` 默认退出码 6；`:895`–`:897` 可用空间需不少于包大小×3；`:993` 等主程序退出 30000ms；`UpdateWhitelist.cs:58`–`:67` 内置 Default 扩展名 11 项、目录 Assets/Tools/Scripts、排除 `__pycache__`/`pyc`/`.old-`/`.download`；`UpdateService.cs:25` 清单固定名 `toolbox-update.json`；`UpdatePackageValidator.cs:28` 包内清单固定名 `update-package.json`；`UpdateApplyPlan.cs:90` 回滚后缀 `.old-<targetVersion>`。

## 缺口

- 手动检查/下载/取消更新的调用入口（检查按钮、下载并更新、取消命令）位于 `UpdateViewModel` 等未授权文件，未核实；允许文件内只见到确认对话框 `IUpdateHost.ConfirmUpdateAsync`（`MainWindow.Update.cs:262`）。检索式：`rg -n "CheckForUpdateAsync|CheckOnStartupAsync|DownloadAndVerifyAsync|CancelUpdate|ConfirmUpdateAsync" --glob "*.cs"`（因授权限制未执行）。
- `MainWindow.xaml`、`UpdateSettingsPanel.xaml` 未读：自动检查开关、更新源下拉选项、超时设置默认值与界面绑定未核实；`UpdateSettingsPanel.xaml.cs:53`–`:60` 仅证实选中项变化会调用 `Settings?.SetUpdateSourceIndex`。
- 启动清理的删除规则在 `UpdateKit/Core/UpdateCleanup.cs`（未授权），只证实 `MainWindow.Update.cs:298` 先 `Task.Run(RunStartupCleanup)` 且 `:316`–`:331` 会吞异常；`.old-*`、`PendingCleanup.txt`、过期包的实际清理边界未核实。检索式：`rg -n "PreviousRunProven|PendingCleanup|TrimPackages|old-" UpdateKit --glob "*.cs"`（未执行）。
- `UpdateCacheStore`、`UpdateWhitelistLoader`、`GiteeReleaseClient`、`UpdateChannelSelector`、`UpdateVersion`、`UpdateViewModel` 未授权，未核实：`ResolvePackagePath` 对非法包名的具体规则、缓存「只留最近两个包」的实现、生效白名单加载失败时如何回落内置规则、Gitee 请求分页/限流/超时细节、Release 渠道选择规则、语义版本比较算法；依据仅限允许文件内调用点或注释（例如 `UpdateService.cs:317`–`:353` 的分卷逻辑）。检索式：`rg -n "ResolvePackagePath|TrimPackages|UpdateWhitelistLoader|CompareSemantic|SelectRelease" --glob "*.cs"`（未执行）。
- `Scripts/update-whitelist.json:3` 的 `toolboxStableKey` 为空字符串；`UpdateWhitelist.FromJson`（`UpdateKit/Core/UpdateWhitelist.cs:87`）只读六个数组字段，该字段由谁校验/使用未在本清单证实。
- 按派单约束未构建、未运行、未执行测试，本文件不含 `自测`；所有断言仅来自允许文件的静态源码字面量。版本列按派单统一填 `4.0.0`，未在允许文件中核实版本号来源。
