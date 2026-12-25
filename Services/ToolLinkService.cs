using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services.Atlas;

namespace GalExcleTools.Services;

/// <summary>「工具连结」里的每一项。</summary>
internal enum ToolLinkKind
{
    Ffmpeg,
    AtlasPython,
    Audition,
    SoundCraft,
    Photoshop,
    Sai,
    Huashijie
}

internal sealed record ToolLinkDownload(string Label, string Url);

internal sealed record ToolLinkDefinition(
    ToolLinkKind Kind,
    string Title,
    string Description,
    IReadOnlyList<ToolLinkDownload> Downloads);

/// <summary>一项工具的当前连结状态（绿 = 可用，红 = 未连结 / 失效）。</summary>
internal sealed record ToolLinkState(
    bool IsUsable,
    string? ExecutablePath,
    string Value,
    string Detail);

internal sealed record ToolLinkConfig(
    string FfmpegPath,
    string AtlasPythonPath,
    string AuditionPath,
    string SoundCraftPath);

internal sealed record ToolFolderSearchResult(
    bool Found,
    string? ExecutablePath,
    string Detail);

/// <summary>
/// 「工具连结」的目录、路径解析与文件夹扫描。
///
/// 界面只管画行：每行左侧是工具名，右侧是当前使用的 exe 路径；能用就染绿，未连结或路径失效就染红。
/// 左键选择安装文件夹后由这里递归寻找对应的 exe；音视频运行时（FFmpeg / 图集 Python）扫描到候选后
/// 还会真的运行一次功能探针，不能用的同名文件不会被误连结。
/// </summary>
internal static class ToolLinkService
{
    public static IReadOnlyList<ToolLinkDefinition> Definitions { get; } =
    [
        new(
            ToolLinkKind.Ffmpeg,
            "FFmpeg",
            "音视频处理引擎。工具箱的语音响度检查与规整、批量转码、视频音轨处理都会用到它。工具箱已经随包附带一份（Tools\\Audio\\ffmpeg\\ffmpeg.exe），通常不需要另外连结；如果点击这一行选择别的文件夹，会查找其中可用的 ffmpeg.exe 作为覆盖。",
            [
                new("FFmpeg 官方下载页", "https://ffmpeg.org/download.html"),
                new("Windows 构建（gyan.dev）", "https://www.gyan.dev/ffmpeg/builds/")
            ]),
        new(
            ToolLinkKind.AtlasPython,
            "图集 Python",
            "图集打包使用的 Python 运行时。立绘合集图集与同步前的图集打包会通过它运行打包脚本，环境里必须能 import PIL（Pillow）。工具箱已经随包附带一份（Tools\\Atlas\\python\\python.exe）；点击这一行可选择别的文件夹里的可用 python.exe 作为覆盖。",
            [
                new("Python 官方 Windows 下载", "https://www.python.org/downloads/windows/"),
                new("Pillow（PyPI）", "https://pypi.org/project/pillow/")
            ]),
        new(
            ToolLinkKind.Audition,
            "Adobe Audition",
            "专业音频编辑软件。语音页和素材库音频详情的「编辑音频」可以用它打开当前语音或音频，进行精细剪辑、频谱修复和批处理。工具箱不自带，需要在本机另行安装；左键选择它的安装文件夹即可自动寻找程序。",
            [
                new("Adobe Audition 免费试用下载", "https://www.adobe.com/products/audition/free-trial.html")
            ]),
        new(
            ToolLinkKind.SoundCraft,
            "SoundCraft",
            "ArtCraft SoundCraft，开源的音频录制、编辑与混音软件。语音页和音频详情的「编辑音频」可以用它打开当前文件，适合快速剪辑、波形编辑与多轨处理。工具箱不自带，需要在本机另行安装；左键选择它的安装文件夹即可自动寻找程序。",
            [
                new("SoundCraft 官网", "https://getartcraft.com/apps/soundcraft"),
                new("SoundCraft GitHub Releases", "https://github.com/storytold/soundcraft/releases")
            ]),
        new(
            ToolLinkKind.Photoshop,
            "Photoshop",
            "图像处理与立绘编辑软件。可用于打开分层 PSD、角色立绘图层以及背景图与道具图，立绘规整时也可通过它做高质量重采样。工具箱不自带，需要在本机另行安装；左键选择它的安装文件夹即可自动寻找 Photoshop.exe。",
            [
                new("Adobe Photoshop 免费试用下载", "https://www.adobe.com/products/photoshop/free-trial.html")
            ]),
        new(
            ToolLinkKind.Sai,
            "SAI",
            "PaintTool SAI，轻量的绘画软件。可用于打开 PSD 与编辑角色立绘图层。工具箱不自带，需要在本机另行安装；左键选择它的安装文件夹，工具箱会在其中寻找 SAI 的主程序。",
            [
                new("PaintTool SAI 官方页面", "https://www.systemax.jp/en/sai/"),
                new("SAI 开发室 / 下载", "https://www.systemax.jp/en/sai/devdept.html")
            ]),
        new(
            ToolLinkKind.Huashijie,
            "画世界",
            "画世界 Pro，插画与角色立绘绘制软件。可用于打开 PSD、角色立绘图层以及背景图与道具图。工具箱不自带，需要在本机另行安装；左键选择它的安装文件夹，工具箱会在其中寻找主程序。",
            [
                new("画世界 Pro（Microsoft Store）", "https://apps.microsoft.com/detail/xp8j4fhg0gx509?hl=zh-CN&gl=CN"),
                new("画世界官网下载", "https://huashijie.art/download/hsj")
            ])
    ];

    public static ToolLinkDefinition Get(ToolLinkKind kind) =>
        Definitions.First(definition => definition.Kind == kind);

    public static ToolLinkState Resolve(ToolLinkKind kind, ToolLinkConfig config)
    {
        return kind switch
        {
            ToolLinkKind.Ffmpeg => ResolveFfmpeg(config.FfmpegPath),
            ToolLinkKind.AtlasPython => ResolveAtlasPython(config.AtlasPythonPath),
            ToolLinkKind.Audition => ResolveConfiguredEditor(config.AuditionPath, "Adobe Audition"),
            ToolLinkKind.SoundCraft => ResolveConfiguredEditor(config.SoundCraftPath, "SoundCraft"),
            ToolLinkKind.Photoshop => ResolvePaintingApp(PaintingApp.Photoshop),
            ToolLinkKind.Sai => ResolvePaintingApp(PaintingApp.Sai),
            _ => ResolvePaintingApp(PaintingApp.Huashijie)
        };
    }

    /// <summary>这个工具当前是否有可清除的手动连结（含路径已失效的画图软件配置）。</summary>
    public static bool HasManualOverride(ToolLinkKind kind, ToolLinkConfig config) => kind switch
    {
        ToolLinkKind.Ffmpeg => !string.IsNullOrWhiteSpace(config.FfmpegPath),
        ToolLinkKind.AtlasPython => !string.IsNullOrWhiteSpace(config.AtlasPythonPath),
        ToolLinkKind.Audition => !string.IsNullOrWhiteSpace(config.AuditionPath),
        ToolLinkKind.SoundCraft => !string.IsNullOrWhiteSpace(config.SoundCraftPath),
        ToolLinkKind.Photoshop => PaintingAppLauncher.HasConfiguredExecutablePath(PaintingApp.Photoshop),
        ToolLinkKind.Sai => PaintingAppLauncher.HasConfiguredExecutablePath(PaintingApp.Sai),
        ToolLinkKind.Huashijie => PaintingAppLauncher.HasConfiguredExecutablePath(PaintingApp.Huashijie),
        _ => false
    };

    /// <summary>
    /// 在用户选中的文件夹及其子目录里寻找对应的 exe。
    /// FFmpeg 与图集 Python 会额外验证 -version / import PIL；同一个文件夹里存在多个同名 exe 时逐个试。
    /// </summary>
    public static async Task<ToolFolderSearchResult> FindInFolderAsync(
        ToolLinkKind kind,
        string folderPath,
        CancellationToken cancellationToken)
    {
        var definition = Get(kind);
        if (!Directory.Exists(folderPath))
        {
            return new(false, null, $"所选文件夹不存在：{folderPath}");
        }

        var candidates = await Task.Run(
            () => FindCandidates(kind, folderPath, cancellationToken),
            cancellationToken);
        if (candidates.Count == 0)
        {
            return new(
                false,
                null,
                $"在所选文件夹里没有找到 {definition.Title} 对应的 exe：{folderPath}\n右键这一行可以查看该工具应寻找的程序名与下载链接。");
        }

        if (kind == ToolLinkKind.Ffmpeg)
        {
            var locator = new FfmpegLocator(() => null);
            string? failure = null;
            foreach (var candidate in candidates.Take(16))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var probe = await locator.ProbeAsync(candidate, cancellationToken);
                if (probe.IsUsable)
                {
                    return new(true, candidate, $"已找到可用的 FFmpeg：{candidate}（{probe.VersionText}）");
                }

                failure = probe.FailureReason ?? "探测失败。";
            }

            return new(
                false,
                null,
                $"文件夹里找到了 ffmpeg.exe，但没有一个能通过功能校验：{failure}\n位置：{folderPath}");
        }

        if (kind == ToolLinkKind.AtlasPython)
        {
            string? failure = null;
            foreach (var candidate in candidates.Take(16))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (ok, reason) = await Task.Run(() =>
                {
                    var usable = AtlasPythonLocator.Probe(candidate, out _, out var probeFailure);
                    return (usable, probeFailure);
                }, cancellationToken);
                if (ok)
                {
                    return new(true, candidate, $"已找到可用的图集 Python（可 import PIL）：{candidate}");
                }

                failure = reason;
            }

            return new(
                false,
                null,
                $"文件夹里找到了 python.exe，但不能用于图集打包（需要能 import PIL）：{failure}\n位置：{folderPath}");
        }

        return new(true, candidates[0], $"已找到 {definition.Title}：{candidates[0]}");
    }

    private static ToolLinkState ResolveFfmpeg(string configuredPath)
    {
        var locator = new FfmpegLocator(() => configuredPath);
        var resolution = locator.Resolve();
        if (resolution.IsFound && resolution.ExecutablePath is { } executable)
        {
            var source = string.IsNullOrWhiteSpace(configuredPath) ? "随包内置 / 自动发现" : "手动连结";
            return new(true, executable, executable, $"当前使用：{executable}\n来源：{source}");
        }

        var value = string.IsNullOrWhiteSpace(configuredPath) ? "未找到" : "路径失效";
        return Failure(value, resolution.Detail);
    }

    private static ToolLinkState ResolveAtlasPython(string configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (!File.Exists(configuredPath))
            {
                return Failure("路径失效", $"指定的图集 Python 不在了：{configuredPath}");
            }

            if (!AtlasPythonLocator.Probe(configuredPath, out var version, out var failure))
            {
                return Failure(
                    "不可用",
                    $"指定的 Python 不能用于图集打包：{failure}\n路径：{configuredPath}");
            }

            return new(
                true,
                configuredPath,
                configuredPath,
                $"当前使用：{configuredPath}\n来源：手动连结 · Python {version}");
        }

        try
        {
            var candidate = AtlasPythonLocator.Resolve(null);
            return new(
                true,
                candidate.FilePath,
                candidate.FilePath,
                $"当前使用：{candidate.FilePath}\n来源：{candidate.Source}");
        }
        catch (Exception error) when (error is InvalidOperationException or IOException)
        {
            return Failure("未找到", error.Message);
        }
    }

    private static ToolLinkState ResolveConfiguredEditor(string configuredPath, string displayName)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return Failure("未连结", $"还没有连结 {displayName}。左键点击这一行选择安装文件夹，或右键查看说明与下载链接。");
        }

        if (!File.Exists(configuredPath) ||
            !string.Equals(Path.GetExtension(configuredPath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return Failure("路径失效", $"{displayName} 之前记录的路径不存在或不是 exe：{configuredPath}");
        }

        return new(true, configuredPath, configuredPath, $"当前使用：{configuredPath}\n来源：手动连结");
    }

    private static ToolLinkState ResolvePaintingApp(PaintingApp app)
    {
        var configured = PaintingAppLauncher.GetConfiguredExecutablePath(app);
        var resolved = configured ?? PaintingAppLauncher.Resolve(app);
        if (resolved is not null)
        {
            var source = configured is not null ? "手动连结" : "自动探测";
            return new(true, resolved, resolved, $"当前使用：{resolved}\n来源：{source}");
        }

        var name = PaintingAppLauncher.DisplayName(app);
        return Failure(
            "未连结",
            $"还没有找到 {name}。左键点击这一行选择安装文件夹，或右键查看说明与下载链接。");
    }

    private static ToolLinkState Failure(string value, string detail) =>
        new(false, null, value, detail);

    private static List<string> FindCandidates(
        ToolLinkKind kind,
        string folderPath,
        CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MaxRecursionDepth = 7,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
        };

        var candidates = new List<string>();
        var visited = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folderPath, "*.exe", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++visited > 8000)
                {
                    break;
                }

                if (!IsCandidate(kind, Path.GetFileName(file)))
                {
                    continue;
                }

                try
                {
                    if (new FileInfo(file).Length > 0)
                    {
                        candidates.Add(file);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 某些系统目录读到最后会跳访问错误；保留已经找到的候选。
        }

        return candidates
            .OrderBy(path => CandidateRank(kind, Path.GetFileName(path)))
            .ThenBy(path => RelativeDepth(folderPath, path))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsCandidate(ToolLinkKind kind, string fileName)
    {
        if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var lower = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        string[] noise = ["unins", "uninst", "setup", "install", "upgrade", "update", "crash", "report", "helper", "redist"];
        if (noise.Any(word => lower.Contains(word, StringComparison.Ordinal)))
        {
            return false;
        }

        return kind switch
        {
            ToolLinkKind.Ffmpeg => lower == "ffmpeg",
            ToolLinkKind.AtlasPython => lower == "python",
            ToolLinkKind.Audition => lower.Contains("audition", StringComparison.Ordinal),
            ToolLinkKind.SoundCraft => lower == "soundcraft",
            ToolLinkKind.Photoshop => lower == "photoshop" || lower.StartsWith("photoshop", StringComparison.Ordinal),
            ToolLinkKind.Sai => lower is "sai" or "sai2" or "painttoolsai" ||
                                (lower.StartsWith("sai", StringComparison.Ordinal) &&
                                 lower.Skip(3).All(character => char.IsDigit(character))),
            _ => lower is "hsjpro" or "huashijie" or "画世界pro" or "画世界" ||
                 lower.Contains("hsj", StringComparison.Ordinal) ||
                 lower.Contains("huashijie", StringComparison.Ordinal) ||
                 lower.Contains("画世界", StringComparison.Ordinal)
        };
    }

    private static int CandidateRank(ToolLinkKind kind, string fileName)
    {
        var lower = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        return kind switch
        {
            ToolLinkKind.Audition => lower == "adobe audition" ? 0 : 1,
            ToolLinkKind.Sai => lower switch
            {
                "sai2" => 0,
                "sai" => 1,
                "painttoolsai" => 2,
                _ => 3
            },
            ToolLinkKind.Huashijie => lower switch
            {
                "hsjpro" => 0,
                "画世界pro" => 1,
                "huashijie" => 2,
                _ => 3
            },
            _ => 0
        };
    }

    private static int RelativeDepth(string root, string filePath)
    {
        try
        {
            var relative = Path.GetRelativePath(root, filePath);
            return relative.Count(character =>
                character == Path.DirectorySeparatorChar || character == Path.AltDirectorySeparatorChar);
        }
        catch (ArgumentException)
        {
            return int.MaxValue;
        }
    }
}
