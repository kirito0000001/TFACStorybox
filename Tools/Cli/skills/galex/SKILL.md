---
name: galex
description: TFAC剧情箱 / GalExcleTools 的命令行（galex）使用指南。用于检查和规整项目语音（WAV / 48 kHz / 16-bit、-18 LUFS ±2、真峰值 ≤ -1 dBTP、UVR 降噪、文件名、文件锁、原始版）、读写配音台本，以及浏览、导入、解压、命名规整、去重和整理源文件区（Assets/源文件）；不确定命令时先查 galex schema。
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
- 破坏性操作（去重、删除、移入回收站、改名）先预览、说明影响，再按用户确认执行；不要用直接文件操作绕过 CLI 的安全限制。

## 找项目

用户没有给出项目目录时：

1. 先跑 `galex project current --json`，取返回的 `project` 字段；它是桌面端设置里上次打开的项目。
2. 需要换项目时跑 `galex project list --json`，从 `items` 里选；当前项目带 `isCurrent: true`。然后把项目目录传给其它命令的 `--project`。
3. 两个命令读取 `%APPDATA%\GalExcleTools\settings.json`。不要按 README 默认的 `D:\GalExcelProject` 猜，也不要扫描磁盘；工作区可以被用户改到别的盘。
4. 如果设置缺失或上次项目无效，请用户给出项目目录，或让用户先打开一次桌面端；不要自动创建项目。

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

## 配音台本

台本数据在 `<项目>/Tools/story.voice-script.json`，行里的说话人、台词和译文分别从剧情、本地化文件实时读取。先用 `voice info` 确认章节和语种；语种必须是项目语音设置里的语种。

读取（只读）：

- 列出台词：`galex voice script list --project <P> --chapter <C> --language <L> --json`。每行给出 `rowId`、`stableRowId`、`speaker`、`speakerName`、`roleKey`、`speakerColor`（角色固定色，JSON 里的十六进制色）、`scriptText`、`includeInScript`、`verification`、`effectiveStatus`、`statusText`、`translationMissing` 与 `audio` 状态。
- 单句详情：`galex voice script show --project <P> --chapter <C> --language <L> --row <行键> --json`，包含情境、表演、读音、音效环境、时长、备注、实录、核对备注、参考基准与核对时间。`--row` 接受 `rowId` 或 `stableRowId`。
- 声源授权：`galex voice script cast list --project <P> --language <L> --json`，只列已有登记的角色。
- 读音 / 称谓附录：`galex voice script appendix list --project <P> --language <L> --json`。

写入（不加 `--apply` 只列计划；有待写入项时退出码 1）：

- 行字段：`voice script set --project <P> --chapter <C> --language <L> --row <行键> [--include true|false] [--context <文本>] [--direction <文本>] [--pronunciation <文本>] [--sound-context <文本>] [--limit-seconds <数字>] [--notes <文本>] --apply`。只改台本补充字段，不改剧情正文、说话人或译文。
- 核对：`voice script verify --project <P> --chapter <C> --language <L> --row <行键> --state unchecked|match|differs [--as-recorded <文本>] [--verification-note <文本>] --apply`。`match` 时实录固定为当前台词；`match` / `differs` 会按当前台词和说话人刷新核对基准、核对时间和核对人（相当于页面的“按当前台词重新确认”），`unchecked` 会清空核对记录。
- 声源授权：`voice script cast set --project <P> --language <L> --role <roleKey 或角色名> [--source-type unknown|human|ai] [--performer <文本>] [--provider <文本>] [--recorded-on <文本>] [--authorization <文本>] [--cast-notes <文本>] --apply`；`cast clear --role <roleKey 或角色名> --apply` 删除登记。
- 附录：`voice script appendix add --project <P> --language <L> [--kind pronunciation|appellation] [--term <文本>] [--reading <文本>] [--note <文本>] --apply`；`appendix set --id <ID> ... --apply`；`appendix remove --id <ID> --apply`。

安全规则：

- 读命令不能加 `--apply`；写命令不加 `--apply` 不会落盘。
- 文本字段传空值可清空（最稳的是等号后留空，如 `--context=`；PowerShell 也可传一个空格）；`--limit-seconds` 传空值清除上限。
- 角色键用 list / cast list 输出的 `roleKey`；附录 ID 用 appendix list 输出的 `id`。清空整个声源登记会被拒绝，请显式用 `cast clear`。
- 改台本前先读一遍；同一项目可能同时开着 GUI，写入前提醒用户避开正在编辑的窗口。

## 源文件

处理范围是 `<项目>/Assets/源文件`；所有 `--path` / `--target` 都是相对这个目录的路径。

固定保护：

- 固定第一/二层目录和「规整前原件」（旧名「自动归档」）归档目录：归档只读；固定层不能改名、移动或删除。
- **源工程目录整体保留**：目录里出现 `.uproject`、`.uprojectdirs`、`.sln`、`.csproj`、`.vcxproj`、`project.godot`、`Cargo.toml`、`go.mod`、`pyproject.toml`、`package.json`、`.git`、`.hg`、`.svn`、`ProjectSettings` 等标记时，该目录算源工程。
- 解压出的源工程也整包保留：不拆内部结构、不把内部文件分到不同分类、不对内部改名或去重。`source name fix`、`source tidy` 和 `source duplicate clean` 会自动跳过；手工 `source move` / `source rename` / `source delete` 也不要在工程内部使用。要归类或移动，只在用户确认后整体移动工程目录，优先保持原位。
- **可运行打包也整包保留**：目录里有项目主 `.exe` 且同级有 `Engine`（常见还有 `Manifest_*.txt`），或 Unity `*_Data`、Godot `.pck` 等布局时，视为可运行打包。`source archive list` 用 `packagedBuild: true` 标记这类 ZIP；自动命令同样跳过其内部改名、去重或继续拆包。不要从一个可运行打包里单独移动/删除运行库文件。

### 只读

- 目录结构与归档：`galex source info --project <P> --json`。同时看固定分类名称与子类，分类时以此为准。
- 列当前层：`galex source list --project <P> [--path <相对目录>] --json`（不递归；`--path` 必须指向目录）。
- 看目录树：`galex source tree --project <P> [--path <相对目录>] [--depth 3] --json`。默认显示 2 层；每项带文件数、递归大小、扩展名概要，适合先了解大目录再看要不要整理。
- 查重：`galex source duplicate list --project <P> [--path <相对目录>] --json`。只报告至少含一份源文件区文件的组；涉及源工程或可运行打包的组带 `isProtected: true`。加 `--path` 只显示源文件侧全在该目录的组，跨出范围的组计入 `boundaryGroups`。
- 压缩包清单：`galex source archive list --project <P> [--path <相对目录>] --json`。列出 ZIP/RAR/7Z/TAR 等，带 `supported`、`targetPath`、`sourceProject`、`packagedBuild`、`status`。
- 检查单个压缩包：`galex source archive inspect --project <P> --path <压缩包相对路径> [--target <相对目录>] --json`。看条目数、垃圾条目、顶层目录/扩展名分布；带 `--target` 时按路径和大小对比已有目录，给出新增、同名同大小、同名不同大小、路径冲突和目标额外文件数量。对比不校验内容，真正合并时 `--merge` 才会哈希确认。
- 命名检查：`galex source name check --project <P> [--path <相对目录>] --json`。有问题时返回 `1`。

### 写入（`--apply` 才落盘，不加时只出计划）

- 导入外部文件或目录：`galex source import --project <P> [--path <目标目录>] --file <本地路径> [--file ...] --apply`。保留原名和内容，重名自动 `_2`、`_3`；目录递归复制；不能导入到自身子目录。
- 清除重复：`galex source duplicate clean --project <P> [--path <相对目录>] --apply`。跨区组删源文件区副本，源文件区内部组保留创建时间最早的一份，素材区一律不动；文件移入回收站。涉及源工程或可运行打包的组整组跳过；指定 `--path` 时只清理源文件侧全部在该目录范围内的组，跨出范围的组不碰。
- 解压 ZIP：`galex source archive extract --project <P> --path <相对目录或单个压缩包> [--target <目标目录>] [--merge] --apply`。只支持 ZIP；成功后原压缩包移入回收站。损坏、越界路径、非法文件名、重复条目会整包失败。旧 ZIP 的 GBK 文件名会自动兼容，`__MACOSX`、`._*`、`.DS_Store` 等 macOS 垃圾条目不会解出。
  - `--path` 指向目录时递归处理其中 ZIP，解压到各自同名的文件夹（同名冲突默认 `_2`、`_3`），`--apply` 时会继续处理嵌套 ZIP；指向单个压缩包时只处理该包，不自动处理嵌套包。
  - `--target` 只能和单个压缩包一起用：目标相对源文件根，父目录必须存在；目标已存在时必须加 `--merge`；不能是根目录、固定第一层大类、只读归档或受保护目录。用它把压缩包合并进已有角色/版本目录，避免先解到新目录再删重复。若 ZIP 只有一层顶层目录且目录名等于压缩包名或目标目录名，这一层会自动剥掉。
- 目标同名目录已存在时：如果内容大多是已解压版本、只想补缺失文件，加 `--merge`：相同内容的文件跳过，同名但内容不同的文件或文件/目录冲突自动追加序号，不覆盖已有文件；结果里有 `addedFiles` / `skippedDuplicateFiles` / `renamedConflictFiles`。
- 规整命名：`galex source name fix --project <P> [--path <相对目录>] --apply`。保守清理：Unicode NFC、去控制/零宽格式字符、合并连续空白、非法字符替换为 `_`、去掉结尾空格和点；保留中文、大小写、空格和扩展名。归档、固定层、源工程和可运行打包不参与；重名自动追加 `_2`、`_3`（文件加在扩展名前），规整后为空或不合法才列为 `skipped`。
- 清理空目录：`galex source empty clean --project <P> [--path <相对目录>] --apply`。从最深层向上删空目录；受保护目录、固定分类层和只读归档不删。想保留有含义的空目录时，只把 `--path` 指向确实需要清理的子目录。
- 清理 macOS 垃圾：`galex source junk clean --project <P> [--path <相对目录>] --apply`。清理已有的 `__MACOSX` 目录、`.DS_Store` 和 `._*` 文件，移入回收站；解压时只忽略新条目，不清旧垃圾。
- 新建/重命名/移动/删除：`source mkdir`、`source rename`、`source move`、`source delete`（均需 `--apply`）。规则见各自 `--help`；移动/改名不能拆开源工程。
- **一键整理：** `galex source tidy --project <P> [--path <相对目录>] [--merge] [--keep-empty] --apply`。按固定顺序执行：ZIP 解压（含嵌套）→ 清理 macOS 垃圾 → 命名保守清理 → 清除可删重复 → 清理空目录。不接受 `--file` / `--name` / `--target`；只整理、不自动分类。执行前先不加 `--apply` 看完整计划；加 `--path` 只整理该目录，范围外文件和受保护目录内部不会动；`--merge` 让解压步骤合并到已有同名目录；`--keep-empty` 跳过空目录清理，保留待填写的反馈目录等占位空目录。

`source tidy` 的预览基于当前磁盘状态；解压出的内容只会在 `--apply` 时继续参与垃圾清理、命名、查重和空目录清理。源工程/可运行打包目录内部的 ZIP 不会被解压；RAR/7Z 等不会由 CLI 解压，会保留并让该步返回 `1`。不要在不清楚空目录含义时对整块目录跑 `tidy`；可加 `--keep-empty` 或改用 `source empty clean --path`。

### 非 ZIP 压缩包（交给本机解压软件）

`source archive list` 中 `status: external_tool_required` 的压缩包（RAR/7Z/TAR 等）需要 AI 调用本机已安装的解压软件；不要假装 CLI 能解，也不要用脚本库硬解。先看文件是否在只读归档、源工程或可运行打包目录里：是的话不处理。

1. 找本机工具。常见位置（不同机器/版本不一定都有）：
   - Bandizip：`C:\Program Files\Bandizip\bz.exe`（控制台）或 `Bandizip.exe`
   - 7-Zip：`C:\Program Files\7-Zip\7z.exe`（或 `Program Files (x86)`）
   - WinRAR：`C:\Program Files\WinRAR\WinRAR.exe`、`UnRAR.exe`
   - 也可用 `Get-Command bz,7z,WinRAR,UnRAR -ErrorAction SilentlyContinue` 查 PATH；都没有就问用户用哪个工具，不要自动安装。
2. 先看该工具自己的帮助再决定参数。Bandizip 的控制台工具 `bz.exe x -y -o:"<父目录>" -target:name "<压缩包>"` 会解压到同名文件夹；7-Zip 通常是 `7z x "<压缩包>" "-o<目标目录>"`。目标要与 `source archive list` 的 `targetPath` 一致或是一个新的同名文件夹；不要覆盖已有目录，若压缩包自带同名顶层目录注意避免多套一层。
3. 确认解压完整后，用 `galex source delete --project <P> --path <压缩包相对路径> --apply` 把原压缩包移入回收站；不要用 `rm`/直接删除绕过。
4. 再跑 `galex source tidy --project <P> --apply` 收尾（命名、去重、空目录、剩余 ZIP）；局部整理可加 `--path <相对目录>`。如果外部解压的是源工程/可运行打包，tidy 会自动跳过其内部，不要对内部单独运行名称规整或去重。

### 分类（AI 的最后一步）

`source tidy` 不自动分类。整理干净后如果用户要归类：

1. 先 `source list` 看当前文件，必要时 `source info` 看固定分类与二层名称。
2. 按内容和用途决定归类，不要只看扩展名猜；相关的文件/文件夹尽量整体移动，别拆散。
3. 新建目标目录用 `source mkdir`，移动用 `source move`；目标不能是根、固定第一层大类或归档，不覆盖同名项，不确定归属就留在原位并向用户说明。
4. **源工程和可运行打包不要拆开分类**：不把其内部文件单独移入分类，不对内部改名/去重。整个目录如果确实需要移动，先向用户确认，只能整目录移动。

安全规则：

- 先用 `source info` / `source list` / `source tree` / `name check` / `archive list` / `archive inspect` / `duplicate list` 确认现状；写入前先预览，确认范围后再 `--apply`。不要对 UI 之类已经整齐的交付包强行改名或拆分，除非用户明确要求。
- 归档只读，固定分类层、源工程和可运行打包受保护；遇到拒绝或 `skipped`（如规整后为空）时不要绕过权限、不要直接改磁盘。
- `source duplicate clean` 按扫描结果重新计算现存文件和保留项；素材区不会被动，受保护包涉及的组不会删；加 `--path` 时跨出范围的组不会被动。
- 每次 `--apply` 后看 `summary`、`steps`、`warnings` 和退出码；仍有未解决项时必须如实报告，不能把部分完成说成全部完成。
- CLI 不负责浏览偏好、界面选择状态；不要用源文件 CLI 操作 `Assets` 下的其它素材分类。
