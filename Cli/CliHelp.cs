using System;
using System.Collections.Generic;

namespace GalExcleTools.Cli;

internal static class CliHelp
{
    private const string Top = """
        galex — TFAC剧情箱 命令行工具

        用法：
          galex <命令> [选项]

        当前命令：
          project current         查看桌面端设置里的当前项目
          project list            列出工作区里的项目
          voice info              查看项目、章节、语种与语音设置
          voice list              列出语音文件、格式、锁与映射状态
          voice check             检查规范：格式 + 响度/峰值
          voice fix               检查规范规整：格式 + 响度（组合，需 --apply）
          voice normalize         整章一键规整（组合，需 --apply）
          voice format check      检查语音格式（WAV / 48 kHz / 16-bit）
          voice format fix        统一语音格式（需 --apply）
          voice loudness check    测量语音响度与真峰值
          voice loudness fix      测量并规整响度/峰值（需 --apply）
          voice denoise           UVR 去噪（需 --apply）
          voice filename check    检查 Unreal 非法文件名字符
          voice filename fix      规范文件名并同步映射/原始版（需 --apply）
          voice orphan list       列出没有映射的语音文件
          voice orphan clean      把未映射文件移到备份目录（需 --apply）
          voice lock list         查看文件锁
          voice lock set|clear    设置/解除文件锁（需 --file 与 --apply）
          voice original list     查看原始版
          voice original restore  用原始版还原工作文件（需 --apply）
          voice original purge    清理没有工作文件的原始版（需 --apply）
          voice script list|show  查看配音台本台词与单句字段（只读）
          voice script set|verify 修改一句台本 / 核对（需 --apply）
          voice script cast|appendix  声源授权与读音称谓附录（写入需 --apply）
          source info             查看源文件目录结构与归档状态
          source list             列出源文件目录
          source tree             查看目录树、大小与扩展名概要
          source duplicate list   检查源文件重复
          source duplicate clean  清除源文件区重复副本（需 --apply）
          source archive list     查看源文件压缩包
          source archive extract  解压 ZIP 到同名目录（需 --apply）
          source archive inspect  检查单个 ZIP 的内容并与已有目录对比
          source name check       检查需要清理的命名
          source name fix         保守清理文件名/文件夹名（需 --apply）
          source tidy             一键整理：解压→清垃圾→命名→去重→清空目录（需 --apply）
          source empty clean      清理空目录（需 --apply）
          source junk clean       清理 macOS 垃圾（需 --apply）
          source import           导入外部文件/目录到源文件区（需 --apply）
          source mkdir            新建源文件夹（需 --apply）
          source rename           重命名源文件或文件夹（需 --apply）
          source move             移动源文件或文件夹（需 --apply）
          source delete           把源文件或文件夹移入回收站（需 --apply）
          schema                  输出机器可读命令清单（JSON）
          skill                   打印内置 AI skill（`skill install` 安装/更新）

        通用选项：
          --project <目录>         项目根目录（含 Tools/project.meta.json）；除 project 命令外必填
          --chapter <代号>         章节代号或章节名；语音文件命令和台本台词命令必填
          --language <语种>        语音语种；语音文件命令和台本命令必填
          --file <路径>            语音：语音文件名；source import：要导入的本地路径，可重复
          --path <相对路径>        source：相对 Assets/源文件 的路径或目录范围
          --depth <层数>          source tree：显示层数（默认 2，0~16）
          --name <名称>            source rename：新名称
          --target <相对目录>      source move：目标目录；archive extract：单包解压目标；inspect：对比目录
          --keep-empty            source tidy：跳过空目录清理
          --row <行键>             voice script show/set/verify：rowId 或 stableRowId
          --role <角色键>          voice script cast：角色分组键或角色名
          --id <附录 ID>           voice script appendix set/remove：条目 ID
          --json                  输出 JSON；无输出时退出码仍有效
          --apply                 实际处理音频/文件/台本；不加时只出计划
          --merge                 source archive extract / tidy：合并到已存在的同名目录
          --ffmpeg <路径>          指定 ffmpeg.exe（优先于整体设置里的路径）
          --uvr-cli <路径>         指定 Pymss UVR CLI（voice denoise / normalize）
          --uvr-model <目录>       指定 UVR 模型目录（voice denoise / normalize）
          --dir <目录>             skill install：指定 AI 技能根目录
          --force                 skill install：覆盖内容不同的已有文件
          --version, -V           显示 galex 版本
          --help, -h              查看帮助

        说明：
          · 不知道项目目录时先 `galex project current --json` 或 `galex project list --json`；不要按默认工作区路径猜。
          · 语音处理范围是 <项目>/Voice/<章节>/<语种> 顶层的语音文件。
          · 源文件路径均相对 <项目>/Assets/源文件；归档目录只读，固定分类层不能改名/移动/删除。
          · 源工程与可运行打包目录整体保留；source 多数命令可用 --path 限定范围，source tidy 也支持局部整理。
          · 配音台本的字段选项、清空方式和核对规则见 `galex voice script --help`。
          · 自动规整只处理 wav；格式检查会列出非 wav，但不会自动改扩展名。
          · 不读取 PATH 里的 ffmpeg；只认 --ffmpeg、整体设置和程序/仓库旁的工具目录。
          · AI 先看 `galex skill` 或 `galex schema`，再决定用哪条命令。

        退出码：
          0  通过 / 完成
          1  有不合规项、待处理项、未应用的计划或处理失败
          2  参数、项目环境或前置条件错误
        """;

    private const string Schema = """
        galex schema [--json]

        输出机器可读清单：所有命令、参数性质、读写标记、退出码、响度口径和建议工作流。
        总是以 JSON 输出；供 AI 或脚本发现 galex 的实际能力。
        """;

    private const string Skill = """
        galex skill [--json]

        打印内置 AI skill 的 Markdown 全文（含标准流程与安全规则）。
        用 galex skill install 安装可以避免每次手工复制。
        --json 时内容放在 JSON 的 content 字段。
        """;

    private const string SkillInstall = """
        galex skill install [--dir <skills 根目录>] [--force]

        安装内置 skill 到已存在的 AI 宿主技能目录：
          DSH（~/.dsh/skills）、Codex（~/.codex/skills）、
          Claude（~/.claude/skills）、Agent Skills（~/.agents/skills）。
        用 --dir 指定一个明确的父目录；用 GALEX_SKILLS_DIR 也可指定（支持分号分隔多个）。
        目标文件：<skills 根目录>/galex/SKILL.md。
        已存在且内容不同时需 --force；内容相同则不重写。
        这是显式的安装命令，不使用 --apply。
        """;

    private const string Project = """
        galex project — 查找桌面端工作区与项目

        用法：
          galex project current [--json]   读取桌面端设置里的当前项目
          galex project list [--json]      列出工作区里的项目

        读取 %APPDATA%\GalExcleTools\settings.json 里的 ProjectRootPath 与 LastProjectPath。
        不需要 --project；只读，不接受 --apply。
        不知道项目目录时先用这两个命令，再把得到的项目目录传给其它命令的 --project。
        """;

    private const string ProjectCurrent = """
        galex project current [--json]

        读取桌面端界面记住的上次打开项目（settings.json 的 LastProjectPath），
        校验它是项目根目录后，输出项目名、代号、目录、工作区和源文件目录。
        项目目录放在 JSON 的 project 字段。
        如果没打开过桌面端、设置缺失或上次项目已不可用，会明确报错；此时用 project list 或直接给 --project。
        """;

    private const string ProjectList = """
        galex project list [--json]

        列出桌面端设置的工作区（ProjectRootPath）下所有含 Tools/project.meta.json 的项目，
        标记当前项目（isCurrent），并给出项目名、代号、目录与源文件目录。
        只读；工作区路径以桌面端设置为准，不按程序默认路径猜。
        """;

    private const string Voice = """
        galex voice — 语音检查、规整与配音台本

        用法：
          galex voice <子命令> [选项]

        组合：
          voice check            格式 + 响度检查（只读）
          voice fix              格式规整 + 响度规整
          voice normalize        整章：清孤儿 → 格式 → 文件名 → 原始版清理 → 响度 → UVR 去噪

        只读：
          voice info
          voice list
          voice format check
          voice loudness check
          voice filename check
          voice orphan list
          voice lock list
          voice original list

        写入（不带 --apply 只预览）：
          voice format fix
          voice loudness fix
          voice filename fix
          voice orphan clean
          voice lock set / voice lock clear
          voice original restore / voice original purge
          voice denoise

        配音台本（读）：
          voice script list
          voice script show
          voice script cast list
          voice script appendix list

        配音台本（写，不带 --apply 只预览）：
          voice script set
          voice script verify
          voice script cast set / voice script cast clear
          voice script appendix add / set / remove

        通用选项：
          --project <目录>   --chapter <代号>   --language <语种>
          --file <文件名>   --apply   --json   --ffmpeg <路径>
          --uvr-cli <路径>   --uvr-model <目录>

        用 `galex voice <子命令> --help` 查看具体说明。
        """;

    private const string Source = """
        galex source — 源文件分区浏览、导入、整理与查重

        用法：
          galex source <子命令> [选项]

        只读：
          source info              查看源文件目录、分类结构与归档状态
          source list              列出某一层目录内容
          source tree              递归统计目录树、文件数、大小与扩展名
          source duplicate list    按内容哈希检查重复文件
          source archive list      查看压缩包清单
          source archive inspect   检查单个 ZIP 的内容并与已有目录对比
          source name check        检查需要保守清理的名称

        写入（不带 --apply 只预览）：
          source import            把外部文件/目录导入当前源文件目录
          source duplicate clean   清除可删的源文件区重复副本
          source archive extract   解压 ZIP 到同名目录
          source name fix          保守清理文件/文件夹名
          source empty clean       清理空目录
          source junk clean        清理 macOS 垃圾
          source mkdir             新建文件夹
          source rename            重命名文件或文件夹
          source move              移动到另一个目录
          source delete            移入回收站

        组合（需 --apply）：
          source tidy              ZIP 解压（含嵌套）→ 清 macOS 垃圾 → 命名 → 去重 → 清空目录

        通用选项：
          --project <目录>   --path <相对路径>   --depth <层数>   --name <新名称>
          --target <目标目录>   --file <本地路径>   --apply   --merge   --keep-empty   --json

        所有路径都相对 <项目>/Assets/源文件。
        归档目录只读；固定第一/二层不能改名、移动或删除。
        源工程和可运行打包目录整体保留；source duplicate/tidy/empty/junk 也接受 --path 局部范围。
        RAR/7Z 等非 ZIP 压缩包交给 AI 用本机解压软件处理（见 galex skill）。
        用 `galex source <子命令> --help` 查看具体说明。
        """;

    private const string SourceInfo = """
        galex source info --project <目录> [--json]

        查看源文件根目录、九大类及固定二层是否存在、归档目录位置与只读状态。
        不修改项目。
        """;

    private const string SourceList = """
        galex source list --project <目录> [--path <相对路径>] [--json]

        列出指定源文件目录的直接子项，默认根目录。
        --path 必须指向目录；输出每项的 kind、大小、是否固定层、是否位于只读归档。
        不递归。返回 0（列表本身不算失败）。
        """;

    private const string SourceTree = """
        galex source tree --project <目录> [--path <相对目录>] [--depth <层数>] [--json]

        递归统计范围内的目录树，默认显示 2 层（--depth 0~16，0 只显示范围本身）。
        每项给出递归文件数、递归子目录数、递归总大小、直属文件数与直属文件的扩展名统计；
        data.extensions 是整个范围的递归扩展名汇总。只读，返回 0；允许查看归档/受保护目录内部。
        """;

    private const string SourceDuplicate = """
        source duplicate 子命令：
          source duplicate list   只读检查重复
          source duplicate clean  清除可删的重复副本（需 --apply）
        """;

    private const string SourceDuplicateList = """
        galex source duplicate list --project <目录> [--path <相对目录>] [--json]

        按大小分组后比较 SHA-256，列出源文件区内部以及源文件区与素材区的重复组。
        只报告至少包含一份源文件区文件的组；涉及受保护源工程或可运行打包目录的组标记 isProtected。
        --path 只显示源文件侧全部位于该目录的组；跨出范围的组计数在 boundaryGroups，不列出。
        不修改任何文件，返回 0。
        """;

    private const string SourceDuplicateClean = """
        galex source duplicate clean --project <目录> [--path <相对目录>] [--apply]

        跨区组删除源文件区副本；源文件区内部组保留创建时间最早的一份，其余删除。
        只处理仍存在的源文件区副本，素材区一律不动；移入回收站。
        只清理源文件侧全部位于 --path 范围的组；涉及源工程或可运行打包目录的组整组跳过。
        跨出范围的组计数在 boundaryGroups，不删除其中任何源文件。
        不加 --apply 只列出计划；有待处理项时返回 1。
        """;

    private const string SourceImport = """
        galex source import --project <目录> [--path <目标目录>]
                            --file <本地路径> [--file <本地路径>]... [--apply]

        把外部文件/目录复制到源文件区的目标目录（默认根目录）。
        保留原文件名和内容；重名自动追加 _2、_3，不覆盖已有文件。目录递归复制。
        --file 可重复，路径按命令行当前目录解析；目标必须位于源文件区内且不能是只读归档。
        不能把目录导入到它自己或子目录。不加 --apply 只列出计划。
        """;

    private const string SourceMkdir = """
        galex source mkdir --project <目录> --path <相对路径> [--apply]

        在源文件区创建文件夹；父目录必须已存在，深度不超过 5 层（含根目录）。
        名称不能是固定分类层或只读归档；不加 --apply 只列出计划。
        """;

    private const string SourceRename = """
        galex source rename --project <目录> --path <相对路径> --name <新名称> [--apply]

        重命名源文件文件或文件夹（--name 为新名称，文件需保留原扩展名）。
        固定第一/二层与归档目录不能改名；目标名称已存在时报错，不覆盖。
        不加 --apply 只列出计划。
        """;

    private const string SourceMove = """
        galex source move --project <目录> --path <相对路径> --target <目标目录> [--apply]

        把源文件文件或文件夹移动到已有目录；目标不能是根目录、固定第一层大类或归档。
        不能移动到自身或子目录；目标中已有同名项时报错，不覆盖。
        不加 --apply 只列出计划。
        """;

    private const string SourceDelete = """
        galex source delete --project <目录> --path <相对路径> [--apply]

        把源文件文件或文件夹移入回收站。
        固定第一/二层目录和归档内的项目不能删除；不加 --apply 只列出计划。
        """;

    private const string SourceArchive = """
        source archive 子命令：
          source archive list     只读列出压缩包
          source archive extract  解压 ZIP 到同名目录（需 --apply）
          source archive inspect  只读查看单个 ZIP 内容并与目标目录对比

        内置只支持 ZIP；RAR/7Z/TAR 等交给 AI 用本机解压软件处理。
        用 `galex source archive <子命令> --help` 查看具体说明。
        """;

    private const string SourceArchiveList = """
        galex source archive list --project <目录> [--path <相对目录>] [--json]

        递归列出范围内的压缩包（ZIP/RAR/7Z/TAR/GZ 等），标记格式是否可解、目标目录、
        是否包含源工程或可运行打包；ZIP 会校验条目路径和重名，损坏时标为 invalid_archive。
        只读，返回 0。--path 可选目录范围，默认源文件根；源工程、可运行打包和只读归档内部不会列出。
        """;

    private const string SourceArchiveExtract = """
        galex source archive extract --project <目录> --path <相对目录或单个压缩包>
                                     [--target <目标目录>] [--merge] [--apply]

        仅用内置能力把 ZIP 解压到同目录下的同名文件夹；同名冲突时追加 _2、_3。
        --path 默认源文件根；指向目录时递归处理其中的 ZIP；指向单个压缩包时只处理该包。
        --target 只在单包模式有效：相对源文件根的目录；父目录必须存在；目录已存在时必须加 --merge；
        不能是源文件根、固定第一层大类、只读归档或受保护目录。
        读取旧 ZIP 时自动兼容 GBK 文件名，并忽略 __MACOSX、._*、.DS_Store 等 macOS 垃圾条目。
        --merge：已有同名目录时直接合并；内容相同的文件跳过，同名不同内容或文件/目录冲突追加序号，不覆盖。
        条目路径越界、非法文件名、重复文件或目标冲突会整包失败，不覆盖已有文件。
        若压缩包只有一层顶层目录，且名称等于压缩包名或 --target 的目录名，会去掉重复的一层，内容直接进入目标目录。
        成功后原压缩包移入回收站；目录模式下 --apply 会继续处理解压得到的嵌套 ZIP；单包模式不递归。
        源工程和可运行打包压缩包整包解压、内部不拆分；后续命名和查重会跳过该目录。
        RAR/7Z/TAR 等不内置解压，只登记为 external_tool_required；请按 galex skill 用本机软件处理。
        不加 --apply 只列出计划；有未完成项时返回 1。
        """;

    private const string SourceArchiveInspect = """
        galex source archive inspect --project <目录> --path <压缩包相对路径>
                                     [--target <相对目录>] [--json]

        只读检查单个压缩包：格式、是否可读、文件数、忽略的 macOS 垃圾数、解压后大小、
        顶层目录分布、扩展名汇总和文件样例。
        --target 可选已有或未来的目录：按相对路径和文件大小比较，给出新增、同名同大小、
        同名不同大小、路径冲突和目标额外文件数量及样例；不校验文件内容。
        --merge 解压时才会用哈希确认同名文件是否真正相同。RAR/7Z 等只报告需外部工具。
        """;

    private const string SourceName = """
        source name 子命令：
          source name check  只读检查需要保守清理的名称
          source name fix    执行保守清理（需 --apply）
        """;

    private const string SourceNameCheck = """
        galex source name check --project <目录> [--path <相对目录>] [--json]

        递归检查文件/文件夹名：Unicode NFC、去控制与零宽格式字符、合并连续空白、
        非法文件名字符替换为 _、去结尾空格和点；保留中文、大小写、原扩展名。
        不改名；只读归档、固定分类层和受保护源工程/可运行打包目录不参与；有问题时返回 1。
        """;

    private const string SourceNameFix = """
        galex source name fix --project <目录> [--path <相对目录>] [--apply]

        按保守清理规则改名；固定分类层、只读归档、源工程和可运行打包目录不参与。
        重名自动追加 _2、_3（文件加在扩展名前）；规整后为空才列为 skipped。
        不加 --apply 只列出计划；仍有待处理项或跳过项时返回 1。
        """;

    private const string SourceTidy = """
        galex source tidy --project <目录> [--path <相对目录>] [--merge] [--keep-empty] [--apply]

        组合整理源文件区；--path 可只处理某个目录，不接受 --file/--name/--target。顺序：
          ZIP 解压（含嵌套）→ 清理 macOS 垃圾 → 命名保守清理 → 清除可删的重复副本 → 清理空目录。
        读取旧 ZIP 时自动兼容 GBK 文件名，并跳过 macOS 垃圾条目；--merge 让解压步骤合并到已有同名目录。
        --keep-empty 跳过空目录清理，用来保留有含义的空目录（如待填写的反馈目录）。
        不自动分类；要归类先用 source list 查看，再用 source move 移动。
        源工程目录（.uproject/.sln/project.godot/.git 等）和可运行打包（Engine + exe/Manifest 等）整体保留：
        不拆内部结构、不改内部名称、不删内部重复；源工程/可运行打包压缩包仍会整包解压。
        只清理源文件侧全部在范围内的重复组；受保护目录和跨出范围的组跳过。
        RAR/7Z 等外部压缩包不会被解压，请按 galex skill 用本机解压软件处理。
        预览基于当前磁盘状态；解压得到的内容在 --apply 时继续参与后续步骤。
        不加 --apply 只预览；仍有待处理或失败步骤时返回 1。
        """;

    private const string SourceEmptyClean = """
        galex source empty clean --project <目录> [--path <相对目录>] [--apply]

        清理范围内的空目录：从最深层向上删除；受保护目录、固定分类层、只读归档不删除。
        --path 可选目录范围，默认源文件根；不加 --apply 只列出计划。适合只清理某些子目录，
        避免误删想保留的空目录。有待处理项时返回 1。
        """;

    private const string SourceJunkClean = """
        galex source junk clean --project <目录> [--path <相对目录>] [--apply]

        清理已有的 macOS 垃圾：名为 __MACOSX 的目录，以及 .DS_Store、._* 文件。
        受保护目录和只读归档内部不处理；移入回收站。不加 --apply 只列出计划。
        ZIP 解压本身已自动忽略这些条目；本命令用于清理以前手动解压留下的垃圾。
        """;

    private const string SourceEmpty = """
        source empty 子命令：
          source empty clean  清理范围内的空目录（需 --apply）
        """;

    private const string SourceJunk = """
        source junk 子命令：
          source junk clean   清理已有的 __MACOSX、.DS_Store、._*（需 --apply）
        """;

    private const string Info = """
        galex voice info --project <目录> [--json]

        查看项目名称/路径、章节、语种、当前语种、UVR 降噪设置与映射文件位置。
        不修改项目。
        """;

    private const string List = """
        galex voice list --project <目录> --chapter <代号> --language <语种>
                         [--file <文件名>]... [--json]

        列出语音文件及其格式、锁定、映射行数、是否未映射；另外列出指向不存在文件的映射。
        不测量响度。返回 0（列表本身不算失败）。
        """;

    private const string FormatCheck = """
        galex voice format check --project <目录> --chapter <代号> --language <语种>
                                 [--file <文件名>]... [--json]

        只读检查：接受 .wav 且必须是 WAV / 48 kHz / 16-bit PCM。
        非 wav 文件也会作为不合规项返回，但不算“可自动修复”。
        全部合规返回 0，否则返回 1。
        """;

    private const string FormatFix = """
        galex voice format fix --project <目录> --chapter <代号> --language <语种>
                               [--file <文件名>]... [--apply]

        把选中的非统一规格 .wav 转为 WAV / 48 kHz / 16-bit PCM。
        每个被转换文件的原始版会备份到 Derived/Snapshots/VoiceFormat（老结构为 Tools/Backups/VoiceFormat）。
        非 wav 与锁定文件跳过；不加 --apply 只列出计划。
        """;

    private const string LoudnessCheck = """
        galex voice loudness check --project <目录> --chapter <代号> --language <语种>
                                   [--file <文件名>]... [--json]

        调用 ffmpeg 测量积分响度、真峰值与 LRA，按 -18 LUFS ±2 LU、真峰值 ≤ -1 dBTP 判定。
        测量结果会写回该章节/语种的响度缓存（和界面里的「检查DB规范」同一份数据）。
        全部达标返回 0，否则返回 1。
        """;

    private const string LoudnessFix = """
        galex voice loudness fix --project <目录> --chapter <代号> --language <语种>
                                 [--file <文件名>]... [--apply]

        测量选中 wav，并把超差/峰值超标的条目规整到目标；只处理 .wav。
        会先补原始版；锁定、测不出或规整后仍未达标的条目不会被计为完成。
        测量结果写回响度缓存；不加 --apply 只列出计划。
        """;

    private const string Check = """
        galex voice check --project <目录> --chapter <代号> --language <语种>
                          [--file <文件名>]... [--json]

        「检查规范」的只读组合：格式检查 + 响度/峰值检查。
        测量结果会写回响度缓存。
        全部合规返回 0，否则返回 1。
        """;

    private const string Fix = """
        galex voice fix --project <目录> --chapter <代号> --language <语种>
                        [--file <文件名>]... [--apply]

        「检查规范后规整」的组合：格式统一 → 响度规整。
        不含文件名、孤儿清理和 UVR 去噪；这些分别有独立命令，整章一键组合用 voice normalize。
        不加 --apply 只列出计划。
        """;

    private const string Normalize = """
        galex voice normalize --project <目录> --chapter <代号> --language <语种> [--apply]

        整章一键规整，顺序与界面「规整语音」一致：
          1. 未映射文件移入备份
          2. 统一格式（VoiceFormat 快照）
          3. 规范文件名（同步映射/原始版/缓存）
          4. 清理无主原始版
          5. 测量并规整响度
          6. 语音设置开启 UVR 时去噪
        不接受 --file。UVR 未安装时按桌面端行为跳过去噪并记录原因。
        每个步骤的详情在 JSON 的 steps 里；最终是否全部达标可用 voice check 再验一次。
        """;

    private const string Denoise = """
        galex voice denoise --project <目录> --chapter <代号> --language <语种>
                            [--file <文件名>]... [--apply]

        用 Pymss UVR-DeNoise 处理未去噪的 .wav；已去噪且文件未变的会跳过。
        会先补原始版；锁定文件跳过。去噪后重新测量并更新响度缓存。
        原子命令不受语音设置里的自动去噪开关限制；voice normalize 才遵循该开关。
        默认查找 Pymss Studio 路径，可用 --uvr-cli / --uvr-model 覆盖。
        不加 --apply 只列出计划。
        """;

    private const string FilenameCheck = """
        galex voice filename check --project <目录> --chapter <代号> --language <语种>
                                   [--file <文件名>]... [--json]

        检查文件名是否含 Unreal 不接受或会被替换的字符（空格、标点、斜杠等）。
        只检查，不改文件。有需要改名的返回 1。
        """;

    private const string FilenameFix = """
        galex voice filename fix --project <目录> --chapter <代号> --language <语种>
                                 [--file <文件名>]... [--apply]

        按桌面端同一规则把非法字符替换为 _；同步语音映射、原始版、去噪标记和响度缓存中的文件名。
        锁定文件不碰；目标名已存在或多个文件会改成同一个名字时跳过并说明原因。
        不加 --apply 只列出计划。
        """;

    private const string OrphanList = """
        galex voice orphan list --project <目录> --chapter <代号> --language <语种>
                                [--file <文件名>]... [--json]

        列出该语种映射里没有任何行引用的音频文件。
        不移动文件；返回 0（列表本身不算失败）。
        """;

    private const string OrphanClean = """
        galex voice orphan clean --project <目录> --chapter <代号> --language <语种>
                                 [--file <文件名>]... [--apply]

        把未映射文件移到 Derived/Snapshots/VoiceOrphans（老结构为 Tools/Backups/VoiceOrphans）。
        锁定文件跳过；不加 --apply 只列出计划。
        """;

    private const string LockList = """
        galex voice lock list --project <目录> --chapter <代号> --language <语种>
                              [--file <文件名>]... [--json]

        列出选中语音文件的锁定状态。锁定文件不会被统一格式、改名、清理、响度规整或去噪修改。
        """;

    private const string LockSet = """
        galex voice lock set --project <目录> --chapter <代号> --language <语种>
                             --file <文件名> [--file <文件名>]... [--apply]

        锁定指定语音文件。必须至少给一个 --file，避免误锁整章。
        不加 --apply 只列计划。
        """;

    private const string LockClear = """
        galex voice lock clear --project <目录> --chapter <代号> --language <语种>
                               --file <文件名> [--file <文件名>]... [--apply]

        解除指定语音文件的锁。必须至少给一个 --file。
        不加 --apply 只列计划。
        """;

    private const string OriginalList = """
        galex voice original list --project <目录> --chapter <代号> --language <语种>
                                  [--file <文件名>]... [--json]

        列出选中语音文件是否有原始版及原始版路径。只读。
        """;

    private const string OriginalRestore = """
        galex voice original restore --project <目录> --chapter <代号> --language <语种>
                                     [--file <文件名>]... [--apply]

        用原始版覆盖选中语音文件。锁定文件跳过；没有原始版的条目也会报告。
        不加 --apply 只列计划。
        """;

    private const string OriginalPurge = """
        galex voice original purge --project <目录> --chapter <代号> --language <语种> [--apply]

        把原始版目录里没有对应工作文件（同章 / 同语种递归 .wav）的原始版移入回收站。
        不接受 --file；不加 --apply 只列出计划。
        """;

    private const string VoiceScript = """
        galex voice script — 配音台本读写

        只读：
          voice script list --project <目录> --chapter <代号> --language <语种> [--json]
          voice script show --project <目录> --chapter <代号> --language <语种> --row <行键> [--json]
          voice script cast list --project <目录> --language <语种> [--json]
          voice script appendix list --project <目录> --language <语种> [--json]

        写入（不带 --apply 只出计划）：
          voice script set --row <行键> [台词字段] --apply
          voice script verify --row <行键> --state <unchecked|match|differs> [...] --apply
          voice script cast set --role <角色键> [...] --apply
          voice script cast clear --role <角色键> --apply
          voice script appendix add [...] --apply
          voice script appendix set --id <ID> [...] --apply
          voice script appendix remove --id <ID> --apply

        说明：
          · 台本行命令的 --chapter / --language 必填；声源授权、附录按项目 + 语种。
          · 行键用 list 输出的 rowId 或 stableRowId；角色键用 list / cast list 里的 roleKey；
            附录 ID 用 appendix list 里的 id。
          · 字段、清空方式和核对规则见对应子命令 --help。
          · 写入加 --apply 才落盘；不加时列出改动并返回 1（没有变化时返回 0）。
          · 语种以项目语音设置的语种列表为准，不区分大小写。
        """;

    private const string VoiceScriptList = """
        galex voice script list --project <目录> --chapter <代号> --language <语种> [--json]

        只读列出本章、本语种的所有台词行：行键、说话人、角色键 / 角色色、台词、
        纳入状态、核对状态、缺译文和音频映射状态；JSON 里附带统计。
        """;

    private const string VoiceScriptShow = """
        galex voice script show --project <目录> --chapter <代号> --language <语种>
                               --row <行键> [--json]

        只读查看一句台本的全部字段：台词、说话人与角色色、纳入、核对、实录、参考基准、
        情境 / 表演 / 读音 / 环境 / 时长 / 备注、音频路径和文件状态。
        --row 可以是 list 输出里的 rowId 或 stableRowId。
        """;

    private const string VoiceScriptSet = """
        galex voice script set --project <目录> --chapter <代号> --language <语种> --row <行键>
                               [--include <true|false>] [--context <文本>]
                               [--direction <文本>] [--pronunciation <文本>]
                               [--sound-context <文本>] [--limit-seconds <数字>]
                               [--notes <文本>] [--apply]

        修改一句台本的补充字段；不带 --apply 只列出差异。
        只改台词字段，不改剧情正文、说话人或译文；核对请用 voice script verify。
        字符串字段传空值可清空（--context= 这种等号后留空的写法最稳）；
        PowerShell 不保留空字符串时，也可以传一个空格（如 --context " "）来清空。
        --limit-seconds 传空值可清除时长上限。
        """;

    private const string VoiceScriptVerify = """
        galex voice script verify --project <目录> --chapter <代号> --language <语种>
                                  --row <行键> --state <unchecked|match|differs>
                                  [--as-recorded <文本>] [--verification-note <文本>] [--apply]

        记录一句台本的核对结果；不带 --apply 只列出差异。
        state=match 时实录文本固定为当前台词；其它状态默认保留已有实录文本。
        state 为 match / differs 时，按当前台词和说话人刷新核对基准、核对时间与核对人
        （等价于页面的“按当前台词重新确认”）；state=unchecked 时清空基准与核对记录。
        实录文本和核对备注都可以传空值清空（如 --as-recorded=）。
        """;

    private const string VoiceScriptCast = """
        galex voice script cast — 声源与授权登记

        按语种、角色登记。角色键用 voice script list / cast list 输出的 roleKey；
        传角色名时，已有登记优先精确匹配，找不到会归到角色键再匹配或新建。
        只读：
          voice script cast list --project <目录> --language <语种> [--json]
        写入（不带 --apply 只出计划）：
          voice script cast set --role <角色键> [字段] --apply
          voice script cast clear --role <角色键> --apply

        字段见 `galex voice script cast set --help`。
        """;

    private const string VoiceScriptCastList = """
        galex voice script cast list --project <目录> --language <语种> [--json]

        只读列出该语种已登记的声源与授权条目：角色键、角色名、角色色、来源类型、
        演员 / 配音员、供应商、录制日期、授权 / 合同和备注。
        没有登记的角色不在这里；先从 `voice script list` 取到 roleKey，再用 cast set 建立。
        """;

    private const string VoiceScriptCastSet = """
        galex voice script cast set --project <目录> --language <语种> --role <角色键>
                                    [--source-type <unknown|human|ai>]
                                    [--performer <文本>] [--provider <文本>]
                                    [--recorded-on <文本>] [--authorization <文本>]
                                    [--cast-notes <文本>] [--apply]

        新增或修改某个角色的声源与授权登记；不带 --apply 只列出差异。
        字符串字段传空值可清空；清空后整个登记为空会被拒绝，删除请用 cast clear。
        --role 可以是角色键或角色名；不清楚时先用 list / cast list 查看。
        """;

    private const string VoiceScriptCastClear = """
        galex voice script cast clear --project <目录> --language <语种>
                                      --role <角色键> [--apply]

        删除某个角色的声源与授权登记；不带 --apply 只出计划。找不到登记时报错。
        --role 可以是角色键或角色名。
        """;

    private const string VoiceScriptAppendix = """
        galex voice script appendix — 读音 / 称谓附录

        按语种保存的读音 / 称谓条目。
        只读：
          voice script appendix list --project <目录> --language <语种> [--json]
        写入（不带 --apply 只出计划）：
          voice script appendix add [字段] --apply
          voice script appendix set --id <ID> [字段] --apply
          voice script appendix remove --id <ID> --apply

        ID 从 appendix list 获取。
        """;

    private const string VoiceScriptAppendixList = """
        galex voice script appendix list --project <目录> --language <语种> [--json]

        只读列出该语种的读音 / 称谓附录：ID、类型、词条、读音 / 称谓和备注。
        """;

    private const string VoiceScriptAppendixAdd = """
        galex voice script appendix add --project <目录> --language <语种>
                                        [--kind <pronunciation|appellation>]
                                        [--term <文本>] [--reading <文本>]
                                        [--note <文本>] [--apply]

        为语种新增一条附录；不带 --apply 只出计划。
        --term、--reading、--note 至少给一个非空值；--kind 默认 pronunciation。
        字段传空值即留空（如 --term=）；生成的 ID 在结果的 item.id 里。
        """;

    private const string VoiceScriptAppendixSet = """
        galex voice script appendix set --project <目录> --language <语种> --id <ID>
                                        [--kind <pronunciation|appellation>]
                                        [--term <文本>] [--reading <文本>]
                                        [--note <文本>] [--apply]

        修改一条已有附录；不带 --apply 只列出差异。--id 从 appendix list 获取。
        至少给一个要改的字段；字段传空值可清空（如 --term=）。
        改到空条目会被拒绝，删除请用 appendix remove。
        """;

    private const string VoiceScriptAppendixRemove = """
        galex voice script appendix remove --project <目录> --language <语种>
                                           --id <ID> [--apply]

        删除一条附录；不带 --apply 只出计划。
        """;

    private static readonly Dictionary<string, string> Texts = new(StringComparer.OrdinalIgnoreCase)
    {
        [""] = Top,
        ["project"] = Project,
        ["project current"] = ProjectCurrent,
        ["project list"] = ProjectList,
        ["voice"] = Voice,
        ["voice info"] = Info,
        ["voice list"] = List,
        ["voice format"] = "format 子命令：check（只读）与 fix（需 --apply）。用 `galex voice format <子命令> --help` 查看。",
        ["voice format check"] = FormatCheck,
        ["voice format fix"] = FormatFix,
        ["voice loudness"] = "loudness 子命令：check（只读）与 fix（需 --apply）。",
        ["voice loudness check"] = LoudnessCheck,
        ["voice loudness fix"] = LoudnessFix,
        ["voice check"] = Check,
        ["voice fix"] = Fix,
        ["voice normalize"] = Normalize,
        ["voice denoise"] = Denoise,
        ["voice filename"] = "filename 子命令：check（只读）与 fix（需 --apply）。",
        ["voice filename check"] = FilenameCheck,
        ["voice filename fix"] = FilenameFix,
        ["voice orphan"] = "orphan 子命令：list（只读）与 clean（需 --apply）。",
        ["voice orphan list"] = OrphanList,
        ["voice orphan clean"] = OrphanClean,
        ["voice lock"] = "lock 子命令：list / set / clear。set 与 clear 必须明确给 --file。",
        ["voice lock list"] = LockList,
        ["voice lock set"] = LockSet,
        ["voice lock clear"] = LockClear,
        ["voice original"] = "original 子命令：list / restore（需 --apply）/ purge（需 --apply）。",
        ["voice original list"] = OriginalList,
        ["voice original restore"] = OriginalRestore,
        ["voice original purge"] = OriginalPurge,
        ["voice script"] = VoiceScript,
        ["voice script list"] = VoiceScriptList,
        ["voice script show"] = VoiceScriptShow,
        ["voice script set"] = VoiceScriptSet,
        ["voice script verify"] = VoiceScriptVerify,
        ["voice script cast"] = VoiceScriptCast,
        ["voice script cast list"] = VoiceScriptCastList,
        ["voice script cast set"] = VoiceScriptCastSet,
        ["voice script cast clear"] = VoiceScriptCastClear,
        ["voice script appendix"] = VoiceScriptAppendix,
        ["voice script appendix list"] = VoiceScriptAppendixList,
        ["voice script appendix add"] = VoiceScriptAppendixAdd,
        ["voice script appendix set"] = VoiceScriptAppendixSet,
        ["voice script appendix remove"] = VoiceScriptAppendixRemove,
        ["source"] = Source,
        ["source info"] = SourceInfo,
        ["source list"] = SourceList,
        ["source tree"] = SourceTree,
        ["source duplicate"] = SourceDuplicate,
        ["source duplicate list"] = SourceDuplicateList,
        ["source duplicate clean"] = SourceDuplicateClean,
        ["source archive"] = SourceArchive,
        ["source archive list"] = SourceArchiveList,
        ["source archive extract"] = SourceArchiveExtract,
        ["source archive inspect"] = SourceArchiveInspect,
        ["source name"] = SourceName,
        ["source name check"] = SourceNameCheck,
        ["source name fix"] = SourceNameFix,
        ["source tidy"] = SourceTidy,
        ["source empty"] = SourceEmpty,
        ["source empty clean"] = SourceEmptyClean,
        ["source junk"] = SourceJunk,
        ["source junk clean"] = SourceJunkClean,
        ["source import"] = SourceImport,
        ["source mkdir"] = SourceMkdir,
        ["source rename"] = SourceRename,
        ["source move"] = SourceMove,
        ["source delete"] = SourceDelete,
        ["schema"] = Schema,
        ["skill"] = Skill,
        ["skill install"] = SkillInstall
    };

    public static string Get(string command)
    {
        var key = string.Join(" ", command.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (Texts.TryGetValue(key, out var text))
        {
            return text;
        }

        return $"没有找到 `{key}` 的帮助。\n\n{Top}";
    }
}
