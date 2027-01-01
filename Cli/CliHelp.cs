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
          voice format check      检查语音格式（WAV / 48 kHz / 16-bit）
          voice loudness check    测量语音响度与真峰值
          voice check             检查规范：格式 + 响度/峰值

        通用选项：
          --project <目录>         项目根目录（含 Tools/project.meta.json）；必填
          --chapter <代号>         章节代号或章节名；语音文件命令必填
          --language <语种>        语音语种；语音文件命令必填
          --file <文件名>          只处理指定语音文件，可重复；必须是语音目录顶层文件
          --json                  输出 JSON；无输出时退出码仍有效
          --ffmpeg <路径>          指定 ffmpeg.exe（优先于整体设置里的路径）
          --help, -h              查看帮助

        说明：
          · 处理范围是 <项目>/Voice/<章节>/<语种> 顶层的语音文件。
          · 非 wav 音频会列出来并报告格式问题，但不会自动改扩展名。
          · 不读取 PATH 里的 ffmpeg；只认 --ffmpeg、整体设置、命令行与桌面程序旁的随包副本。

        退出码：
          0  通过 / 完成
          1  有不合规项、待处理项或处理失败
          2  参数、项目环境或前置条件错误
        """;

    private const string Voice = """
        galex voice — 语音检查与规整

        用法：
          galex voice <子命令> [选项]

        只读：
          voice info
          voice list
          voice format check
          voice loudness check
          voice check

        通用选项：
          --project <目录>   --chapter <代号>   --language <语种>
          --file <文件名>   --json   --ffmpeg <路径>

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

    private const string LoudnessCheck = """
        galex voice loudness check --project <目录> --chapter <代号> --language <语种>
                                   [--file <文件名>]... [--json]

        调用 ffmpeg 测量积分响度、真峰值与 LRA，按 -18 LUFS ±2 LU、真峰值 ≤ -1 dBTP 判定。
        测量结果会写回该章节/语种的响度缓存（和界面里的「检查DB规范」同一份数据）。
        全部达标返回 0，否则返回 1。
        """;

    private const string Check = """
        galex voice check --project <目录> --chapter <代号> --language <语种>
                          [--file <文件名>]... [--json]

        「检查规范」的只读组合：格式检查 + 响度/峰值检查。
        测量结果会写回响度缓存。
        全部合规返回 0，否则返回 1。
        """;

    private static readonly Dictionary<string, string> Texts = new(StringComparer.OrdinalIgnoreCase)
    {
        [""] = Top,
        ["voice"] = Voice,
        ["voice info"] = Info,
        ["voice list"] = List,
        ["voice format"] = "galex voice format check 是当前唯一的 format 子命令。",
        ["voice format check"] = FormatCheck,
        ["voice loudness"] = "galex voice loudness check 是当前唯一的 loudness 子命令。",
        ["voice loudness check"] = LoudnessCheck,
        ["voice check"] = Check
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
