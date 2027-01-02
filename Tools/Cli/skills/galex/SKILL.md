---
name: galex
description: TFAC剧情箱 / GalExcleTools 的命令行（galex）使用指南。用于检查和规整项目语音（WAV / 48 kHz / 16-bit、-18 LUFS ±2、真峰值 ≤ -1 dBTP、UVR 降噪、文件名、文件锁、原始版），以及浏览、导入、整理和查重源文件区（Assets/源文件）；不确定命令时先查 galex schema。
---

# galex 命令行

先确认命令能运行：

```powershell
galex --version
```

- 如果 PATH 里已有 `galex`，直接用。
- 找不到时看工具箱的 `Tools\Cli\galex.cmd`，或已安装程序的 `Tools\Cli\bin\galex.exe`。
- 仍然找不到就告诉用户“galex 还没编译或没安装”；除非用户明确要求，不要自动编译、改 PATH 或安装文件。

完整命令和参数先查 `galex schema`（始终输出 JSON）；不要猜参数。

通用约定：

- 退出码：`0` 完成；`1` 有不合规、待处理计划或处理失败；`2` 参数/环境错误；`130` 已取消。
- 写入命令不加 `--apply` 时只出计划或只读取；有待处理项时返回 `1`，这是正常的预览。
- 用户只是问“看看 / 检查 / 有没有问题”时，不要加 `--apply`。
- 同一项目可能同时开着 GUI；写入前提醒用户避开或关闭正在编辑的窗口。

## 语音

1. 先跑 `galex voice info --project "<项目目录>" --json`，从 `chapters` 和 `languages` 里取章节与语种。`--chapter` 可以填章节代号或章节名，`--language` 填语种原名。
2. 先只读：`voice check`（格式 + 响度/峰值），或者更小的 `format check` / `loudness check`。
3. 看 `items` / `summary` / `reasons` 和退出码。`0` = 全部通过/完成；`1` = 有不合规、待处理计划或步骤失败；`2` = 参数/环境错误；`130` = 已取消。
4. 只有用户明确要求执行修改时，才给写入命令加 `--apply`。

常用操作：

- 检查整个章节：`galex voice check --project <P> --chapter <C> --language <L> --json`
- 只检查单个文件：在上面的命令后加 `--file <文件名>`。
- 检查规范后规整（格式 + 响度）：`galex voice fix --project <P> --chapter <C> --language <L> [--file <F>] --apply`
- 整章一键规整：`galex voice normalize --project <P> --chapter <C> --language <L> --apply`。它不接受 `--file`，顺序是：清孤儿 → 统一格式 → 规范文件名 → 清理无主原始版 → 规整响度 → UVR 去噪（设置开启且 UVR 可用时）。
- 单个动作：`format fix`、`loudness fix`、`filename check|fix`、`orphan list|clean`、`lock list|set|clear`、`original list|restore|purge`、`denoise`。

安全规则：

- 不加 `--apply` 不会改音频、映射、文件锁或原始版；但 `voice check` / `voice loudness check` 会更新可再生的响度缓存。
- 锁定文件不会被修改；遇到锁定项要如实报告，不要绕过。`voice lock clear` 只在用户明确要求解锁对应文件时才用。
- 自动格式、响度、去噪只处理 `.wav`。非 WAV 可以被 `check` 报告，但不要自行改扩展名或映射。
- `voice normalize` 是整章级命令，会清理未映射文件和部分原始版，并可能调用 UVR。向用户确认范围后才加 `--apply`。

口径：

- 处理范围是 `<项目>/Voice/<章节>/<语种>` 顶层的语音文件。
- 规范：`.wav`、48 kHz、16-bit PCM；目标 -18 LUFS ±2 LU，真峰值 ≤ -1 dBTP。
- ffmpeg：按 `--ffmpeg` → 桌面端整体设置 → 命令行/程序旁的随包目录查找；不读取 PATH。
- UVR：`voice denoise` 是原子命令，不受语音设置里的自动去噪开关限制；默认查找 Pymss Studio，也可用 `--uvr-cli` / `--uvr-model`。`voice normalize` 遵循自动开关，UVR 不可用时会跳过并在步骤结果中说明。
- 导入、删除、复制其他语种、备注、试听、影视化、语种设置不是语音 CLI 的能力，不要假装能用命令行完成。

## 源文件

处理范围是 `<项目>/Assets/源文件`；所有 `--path` / `--target` 都是相对这个目录的路径。固定第一/二层和「规整前原件」归档目录受保护；归档只读，固定层不能改名、移动或删除。

只读：

- 看目录结构与归档：`galex source info --project <P> --json`
- 列当前层：`galex source list --project <P> [--path <相对目录>] --json`（不递归；`--path` 必须指向目录）
- 查重：`galex source duplicate list --project <P> --json`（只报告至少含一份源文件区文件的组）

写入（`--apply` 才落盘，不加时只出计划）：

- 导入外部文件或目录到当前源文件目录：`galex source import --project <P> [--path <目标目录>] --file <本地路径> [--file ...] --apply`。保留原名和内容，重名自动 `_2`、`_3`；目录递归复制；不能导入到自身子目录。
- 清除重复：`galex source duplicate clean --project <P> --apply`。跨区组删源文件区副本，源文件区内部组保留创建时间最早的一份，素材区一律不动；文件移入回收站。
- 新建文件夹：`galex source mkdir --project <P> --path <新目录相对路径> --apply`。父目录必须存在，最多 5 层（含根）。
- 重命名：`galex source rename --project <P> --path <相对路径> --name <新名称> --apply`。文件不能改扩展名；目标已存在时报错。
- 移动：`galex source move --project <P> --path <相对路径> --target <目标目录> --apply`。目标是已存在目录，不能是根目录、固定第一层大类或归档；不能移动到自身子目录；不覆盖同名项。
- 删除：`galex source delete --project <P> --path <相对路径> --apply`。移入回收站；归档和固定层不可删。

安全规则：

- 先用 `source info` / `source list` 确认路径和结构；写入前确认范围。
- 归档只读，固定分类层受保护；遇到拒绝时不要绕过权限或直接改磁盘。
- `source duplicate clean` 按扫描结果重新计算现存文件和保留项，素材区不会被动。
- CLI 不负责浏览偏好、界面选择状态或素材分类；不要用源文件 CLI 操作 `Assets` 下的其它素材分类。
- 写入失败必须如实报告；不要用直接文件操作绕过 CLI 的安全限制。
