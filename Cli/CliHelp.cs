using System;
using System.Collections.Generic;

namespace GalExcleTools.Cli;

internal static class CliHelp
{
    private const string Top = """
        galex — TFAC剧情箱 语音命令行工具

        用法：
          galex <命令> [选项]

        当前命令：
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
          schema                  输出机器可读命令清单（JSON）
          skill                   打印内置 AI skill（`skill install` 安装/更新）

        通用选项：
          --project <目录>         项目根目录（含 Tools/project.meta.json）；必填
          --chapter <代号>         章节代号或章节名；语音文件命令必填
          --language <语种>        语音语种；语音文件命令必填
          --file <文件名>          只处理指定语音文件，可重复；必须是语音目录顶层文件
          --json                  输出 JSON；无输出时退出码仍有效
          --apply                 实际处理音频/文件；不加时只出计划
          --ffmpeg <路径>          指定 ffmpeg.exe（优先于整体设置里的路径）
          --uvr-cli <路径>         指定 Pymss UVR CLI（voice denoise / normalize）
          --uvr-model <目录>       指定 UVR 模型目录（voice denoise / normalize）
          --dir <目录>             skill install：指定 AI 技能根目录
          --force                 skill install：覆盖内容不同的已有文件
          --version, -V           显示 galex 版本
          --help, -h              查看帮助

        说明：
          · 处理范围是 <项目>/Voice/<章节>/<语种> 顶层的语音文件。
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

    private const string Voice = """
        galex voice — 语音检查与规整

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

        通用选项：
          --project <目录>   --chapter <代号>   --language <语种>
          --file <文件名>   --apply   --json   --ffmpeg <路径>
          --uvr-cli <路径>   --uvr-model <目录>

        用 `galex voice <子命令> --help` 查看具体说明。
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

    private static readonly Dictionary<string, string> Texts = new(StringComparer.OrdinalIgnoreCase)
    {
        [""] = Top,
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
