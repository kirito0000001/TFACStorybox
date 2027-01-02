using System;
using System.Collections.Generic;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>为 AI/脚本提供稳定的机器可读命令与服务清单。</summary>
internal static class CliSchemaCommands
{
    public static CliResult Execute(CliInvocation invocation)
    {
        if (invocation.Apply)
        {
            throw new CliUsageException("`schema` 是只读命令，不能加 --apply。");
        }

        var commands = new List<CliCommandSchema>
        {
            new(
                "voice info",
                "查看项目、章节、语种、语音设置与映射位置。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false),
            new(
                "voice list",
                "列出语音文件格式、锁定、映射与断链映射。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice check",
                "检查规范：格式 + 响度/峰值。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: true),
            new(
                "voice fix",
                "检查规范规整：格式统一 + 响度规整（原子命令的组合）。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: true),
            new(
                "voice normalize",
                "整章一键规整：清孤儿、格式、文件名、原始版、响度、UVR。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: true,
                Notes: "不接受 --file；UVR 不可用时按桌面端行为跳过。"),
            new(
                "voice format check",
                "检查 WAV / 48 kHz / 16-bit 格式。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice format fix",
                "把非统一规格的 .wav 转为 WAV / 48 kHz / 16-bit。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: true),
            new(
                "voice loudness check",
                "测量响度/峰值并写回响度缓存。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: true),
            new(
                "voice loudness fix",
                "测量并规整超差/峰值超标的 .wav。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: true),
            new(
                "voice denoise",
                "调用 Pymss UVR 对 .wav 去噪。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: true,
                Notes: "原子命令不受语音设置里的自动去噪开关影响。"),
            new(
                "voice filename check",
                "检查文件名里的 Unreal 非法字符。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice filename fix",
                "规范文件名并同步映射、原始版、去噪与响度缓存。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: true),
            new(
                "voice orphan list",
                "列出没有映射的语音文件。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice orphan clean",
                "把未映射语音文件移到 VoiceOrphans 备份。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice lock list",
                "查看文件锁状态。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice lock set",
                "锁定指定语音文件。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: true,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice lock clear",
                "解除指定语音文件的锁。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: true,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice original list",
                "查看原始版是否存在及路径。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice original restore",
                "把原始版复制回工作文件。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "voice original purge",
                "清理没有对应工作文件的原始版（移入回收站）。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: true,
                RequiresLanguage: true,
                UpdatesDerivedCache: false),
            new(
                "source info",
                "查看源文件目录、分类结构与归档状态。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false),
            new(
                "source list",
                "列出源文件目录的直接子项。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false,
                Notes: "--path 必须指向目录；默认根目录。"),
            new(
                "source duplicate list",
                "按内容哈希检查源文件区内部及与素材区的重复。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false),
            new(
                "source duplicate clean",
                "清除可删的源文件区重复副本（移入回收站）。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false,
                Notes: "素材区不动；内部组保留创建时间最早的一份。"),
            new(
                "source import",
                "把外部文件或目录复制到源文件区。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: true,
                RequiresFile: true,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false,
                Notes: "--path 是目标目录（默认根目录）；--file 是本地源路径，可重复；重名追加 _2。"),
            new(
                "source mkdir",
                "在源文件区新建文件夹。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false,
                Notes: "--path 是新文件夹的相对路径；父目录必须存在。"),
            new(
                "source rename",
                "重命名源文件文件或文件夹。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false,
                Notes: "--path + --name；文件不能改扩展名。"),
            new(
                "source move",
                "移动源文件文件或文件夹。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false,
                Notes: "--path + --target；目标不能是根目录、固定第一层大类或归档。"),
            new(
                "source delete",
                "把源文件文件或文件夹移入回收站。",
                ReadOnly: false,
                RequiresApply: true,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: true,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false),
            new(
                "skill",
                "打印内置 AI skill 的 Markdown 全文。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: false,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false),
            new(
                "skill install",
                "把内置 AI skill 安装到检测到的宿主技能目录。",
                ReadOnly: false,
                RequiresApply: false,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: false,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false,
                Notes: "直接写 AI 技能目录，不使用 --apply；--dir 指定 skills 根目录，内容不同时需 --force。"),
            new(
                "schema",
                "输出这份机器可读命令清单。",
                ReadOnly: true,
                RequiresApply: false,
                AcceptsFile: false,
                RequiresFile: false,
                RequiresProject: false,
                RequiresChapter: false,
                RequiresLanguage: false,
                UpdatesDerivedCache: false)
        };

        var data = new Dictionary<string, object?>
        {
            ["description"] = "TFAC剧情箱 / GalExcleTools 的命令行（galex）：语音规范与源文件管理。",
            ["commands"] = commands,
            ["globalOptions"] = new[]
            {
                new CliOptionSchema("--project", "<目录>", "项目根目录（含 Tools/project.meta.json）；必填。"),
                new CliOptionSchema("--chapter", "<代号>", "章节代号或章节名；语音文件命令必填。"),
                new CliOptionSchema("--language", "<语种>", "语音语种；语音文件命令必填。"),
                new CliOptionSchema("--file", "<路径>", "语音命令：指定语音文件（可重复，必须位于语音目录顶层）；source import：指定要导入的本地文件或目录（可重复）。"),
                new CliOptionSchema("--path", "<相对路径>", "源文件命令：相对 Assets/源文件 的路径；list 可为目录，其余见命令说明。"),
                new CliOptionSchema("--name", "<名称>", "source rename：新名称。"),
                new CliOptionSchema("--target", "<相对目录>", "source move：目标目录，相对 Assets/源文件。"),
                new CliOptionSchema("--json", null, "以 JSON 输出。"),
                new CliOptionSchema("--apply", null, "实际处理音频/文件；语音写入命令不加时只出计划。"),
                new CliOptionSchema("--ffmpeg", "<路径>", "指定 ffmpeg.exe。"),
                new CliOptionSchema("--uvr-cli", "<路径>", "指定 Pymss UVR CLI。"),
                new CliOptionSchema("--uvr-model", "<目录>", "指定 UVR 模型目录。"),
                new CliOptionSchema("--dir", "<skills 根目录>", "skill install：显式指定 AI 技能根目录。"),
                new CliOptionSchema("--force", null, "skill install：覆盖内容不同的已安装 skill。"),
                new CliOptionSchema("--version, -V", null, "显示 galex 版本。"),
                new CliOptionSchema("--help, -h", null, "显示帮助。")
            },
            ["exitCodes"] = new Dictionary<string, string>
            {
                ["0"] = "全部通过 / 完成。",
                ["1"] = "存在不合规、待处理计划或处理步骤失败。",
                ["2"] = "参数、项目环境或前置条件错误。",
                ["130"] = "已取消。"
            },
            ["preset"] = new
            {
                Name = VoiceLoudnessPreset.GameDialogue.DisplayName,
                TargetLufs = VoiceLoudnessPreset.GameDialogue.TargetLufs,
                ToleranceLu = VoiceLoudnessPreset.GameDialogue.ToleranceLu,
                PeakCeilingDbtp = VoiceLoudnessPreset.GameDialogue.PeakCeilingDbtp
            },
            ["recommendedWorkflows"] = new[]
            {
                new CliWorkflowSchema(
                    "检查单个文件或整章",
                    "galex voice check --project <目录> --chapter <代号> --language <语种> [--file <文件名>] --json"),
                new CliWorkflowSchema(
                    "检查并规整（格式 + 响度）",
                    "galex voice fix --project <目录> --chapter <代号> --language <语种> [--file <文件名>] --apply"),
                new CliWorkflowSchema(
                    "整章一键规整",
                    "galex voice normalize --project <目录> --chapter <代号> --language <语种> --apply"),
                new CliWorkflowSchema(
                    "查看源文件结构",
                    "galex source info --project <目录> --json"),
                new CliWorkflowSchema(
                    "列出源文件目录",
                    "galex source list --project <目录> [--path <相对路径>] --json"),
                new CliWorkflowSchema(
                    "检查并清理源文件重复",
                    "galex source duplicate list --project <目录> --json；确认后 galex source duplicate clean --project <目录> --apply"),
                new CliWorkflowSchema(
                    "导入外部资料到源文件区",
                    "galex source import --project <目录> --path <目标目录> --file <本地路径> [--file ...] --apply")
            },
            ["skill"] = new
            {
                Name = CliSkillCommands.SkillName,
                PrintCommand = "galex skill",
                InstallCommand = "galex skill install [--dir <skills 根目录>] [--force]",
                DefaultHostRoots = new[]
                {
                    "~/.dsh/skills",
                    "~/.codex/skills",
                    "~/.claude/skills",
                    "~/.agents/skills"
                },
                Note = "只写入已存在的宿主目录；不想自动写入可用 --dir 指定一个明确的根目录。"
            },
            ["jsonEnvelope"] = new
            {
                SchemaVersion = 1,
                Fields = new[]
                {
                    "schemaVersion",
                    "tool",
                    "version",
                    "command",
                    "ok",
                    "exitCode",
                    "logs",
                    "error"
                },
                Note = "命令自己的字段与 logs 同级；error 只在整体失败时出现；ok=false 表示 exitCode 非 0。"
            },
            ["notes"] = new[]
            {
                "readOnly=true 仍可能写回派生响度缓存（见 updatesDerivedCache）。",
                "语音写入命令不加 --apply 时只出计划；有待办项时返回退出码 1。",
                "skill install 是显式安装命令，直接写技能目录，不使用 --apply。",
                "格式、响度与去噪只自动处理 WAV；格式检查会报告非 WAV，但不会自动改扩展名。",
                "文件锁会被规整与写入类命令跳过；不要用本 CLI 绕过锁。",
                "源文件路径均相对 Assets/源文件；规整前原件目录只读，固定第一/二层不能改名、移动或删除。",
                "source 写入命令不加 --apply 只列出计划；source list/info/duplicate list 是只读命令。"
            }
        };

        return new CliResult
        {
            ExitCode = 0,
            Text = string.Empty,
            Data = data
        };
    }

    private sealed record CliCommandSchema(
        string Name,
        string Summary,
        bool ReadOnly,
        bool RequiresApply,
        bool AcceptsFile,
        bool RequiresFile,
        bool RequiresProject,
        bool RequiresChapter,
        bool RequiresLanguage,
        bool UpdatesDerivedCache,
        string? Notes = null);

    private sealed record CliOptionSchema(
        string Name,
        string? Value,
        string Description);

    private sealed record CliWorkflowSchema(
        string Name,
        string Command);
}
