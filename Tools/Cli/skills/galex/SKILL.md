---
name: galex
description: TFAC剧情箱 / GalExcleTools 的语音命令行（galex）使用指南。用于检查或规整项目语音：WAV / 48 kHz / 16-bit 格式、-18 LUFS ±2、真峰值 ≤ -1 dBTP、响度/峰值规整、UVR 降噪、Unreal 非法文件名、未映射语音、文件锁和原始版；不确定命令时先查 galex schema。用户提到语音规范、检查DB规范、检查规范、规整语音、语音格式、文件名、响度、峰值、去噪、原始版、文件锁，或要按项目/章节/语种检查语音时使用。
---

# galex 语音命令行

先确认命令能运行：

```powershell
galex --version
```

- 如果 PATH 里已有 `galex`，直接用。
- 找不到时看工具箱的 `Tools\Cli\galex.cmd`，或已安装程序的 `Tools\Cli\bin\galex.exe`。
- 仍然找不到就告诉用户“galex 还没编译或没安装”；除非用户明确要求，不要自动编译、改 PATH 或安装文件。

完整命令和参数先查 `galex schema`（始终输出 JSON）；不要猜参数。

## 标准流程

1. 先跑 `galex voice info --project "<项目目录>" --json`，从 `chapters` 和 `languages` 里取章节与语种。`--chapter` 可以填章节代号或章节名，`--language` 填语种原名。
2. 先只读：`voice check`（格式 + 响度/峰值），或者更小的 `format check` / `loudness check`。
3. 看 `items` / `summary` / `reasons` 和退出码。`0` = 全部通过/完成；`1` = 有不合规、待处理计划或步骤失败；`2` = 参数/环境错误；`130` = 已取消。
4. 只有用户明确要求执行修改时，才给写入命令加 `--apply`。不加 `--apply` 时只出计划；有改动待办会返回 `1`，这是正常的预览，不是程序坏了。
5. 写入后再用 `voice check` 复核；有不合规或失败项要如实告诉用户，不要说成已经全部完成。

## 常用操作

- 检查整个章节：`galex voice check --project <P> --chapter <C> --language <L> --json`
- 只检查单个文件：在上面的命令后加 `--file <文件名>`。
- 检查规范后规整（格式 + 响度）：`galex voice fix --project <P> --chapter <C> --language <L> [--file <F>] --apply`
- 整章一键规整：`galex voice normalize --project <P> --chapter <C> --language <L> --apply`。它不接受 `--file`，顺序是：清孤儿 → 统一格式 → 规范文件名 → 清理无主原始版 → 规整响度 → UVR 去噪（设置开启且 UVR 可用时）。
- 单个动作：`format fix`、`loudness fix`、`filename check|fix`、`orphan list|clean`、`lock list|set|clear`、`original list|restore|purge`、`denoise`。语音写入动作都要 `--apply`。

## 安全规则

- 用户只是问“看看 / 检查 / 有没有问题”时，不要加 `--apply`。
- 不加 `--apply` 不会改音频、映射、文件锁或原始版；但 `voice check` / `voice loudness check` 会更新可再生的响度缓存。
- 锁定文件不会被修改；遇到锁定项要如实报告，不要绕过。`voice lock clear` 只在用户明确要求解锁对应文件时才用。
- 自动格式、响度、去噪只处理 `.wav`。非 WAV 可以被 `check` 报告，但不要自行改扩展名或映射。
- `voice normalize` 是整章级命令，会清理未映射文件和部分原始版，并可能调用 UVR。向用户确认范围后才加 `--apply`。
- 同一项目可能同时开着 GUI；写入前提醒用户避开或关闭正在编辑的窗口。
- 失败时退出码是 `1` 或 `2`，JSON 里会带 `exitCode`、`error` 或失败的 `items`。同样的失败不要循环重试，先报告。

## 口径与技术细节

- 处理范围是 `<项目>/Voice/<章节>/<语种>` 顶层的语音文件。
- 规范：`.wav`、48 kHz、16-bit PCM；目标 -18 LUFS ±2 LU，真峰值 ≤ -1 dBTP。
- ffmpeg：按 `--ffmpeg` → 桌面端整体设置 → 命令行/程序旁的随包目录查找；不读取 PATH。
- UVR：`voice denoise` 是原子命令，不受语音设置里的自动去噪开关限制；默认查找 Pymss Studio，也可用 `--uvr-cli` / `--uvr-model`。`voice normalize` 遵循自动开关，UVR 不可用时会跳过并在步骤结果中说明。
- 导入、删除、复制其他语种、备注、试听、影视化、语种设置不是本 CLI 的能力，不要假装能用命令行完成。
