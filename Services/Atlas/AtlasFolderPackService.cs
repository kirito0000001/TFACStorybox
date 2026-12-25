using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services.Atlas;

/// <summary>
/// 「创建图集」这个工具：**任意一个装 PNG 的目录** → 一张图集 + 坐标 json。
///
/// 底层是 <c>Tools/Atlas/ue_atlas.py</c> ＋ <c>Tools/Atlas/python/</c> 里的内置解释器。
/// 成败**看 report 文件，不看退出码**。
/// </summary>
internal sealed class AtlasFolderPackService
{
    private const string ToolScriptRelativePath = @"Tools\Atlas\ue_atlas.py";
    private const string ManifestFileName = "_atlas_manifest.json";
    private const string ReportFileName = "_atlas_report.json";

    public const string PackMode = "pack";
    public const string GridMode = "grid";

    /// <summary>素材库里放这个工具输出的目录名（<c>&lt;素材库&gt;\Tools\Atlas</c>）。</summary>
    public const string OutputFolderName = "Atlas";

    /// <summary>
    /// 默认落点：<c>&lt;素材库&gt;\Tools\Atlas\&lt;图集名&gt;</c>（图集名空着就只到 <c>Tools\Atlas</c>）。
    /// </summary>
    public static string ResolveDefaultOutputFolder(string libraryRootPath, string? atlasName) =>
        ToolOutputLayout.Resolve(libraryRootPath, OutputFolderName, atlasName);

    /// <summary>清单里认的两种模式名（和 ue_atlas.py 的 --mode 一致）。</summary>
    public static IReadOnlyList<string> SupportedModes => [PackMode, GridMode];

    private static readonly TimeSpan PackTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 一页装不下时最多跑几趟（首趟 + 自动调大的重试）。实测一趟约一秒，给足余量也别无限试。
    /// </summary>
    private const int MaximumPackAttempts = 3;

    /// <summary>
    /// 「最大边长」的**起步值**。
    ///
    /// 界面上**不给这个框**：一页装不下时 <see cref="AtlasPackService.SuggestLargerMaxSize"/>
    /// 会按实测的每页尺寸与密度往上翻倍重打，所以用户不需要、也不该去猜该填多少。
    /// 这个常量只是**第一趟**用多大。
    /// </summary>
    public const int DefaultMaxSize = 2048;

    /// <summary>素材认的扩展名：只认 PNG（PNG 才有确定的 alpha 语义）。</summary>
    public const string SourceImageExtension = ".png";

    /// <summary>源目录里能打包的图：只认 PNG、只看这一层（一层图 = 一套图集）、按文件名排序。</summary>
    public static IReadOnlyList<string> EnumerateSourceImages(string sourceFolderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        if (!Directory.Exists(sourceFolderPath))
        {
            return [];
        }

        return SortByFileName(Directory.EnumerateFiles(sourceFolderPath).Where(IsSupportedSourceImage));
    }

    /// <summary>这张图是不是能打的（只认 PNG，不看是否存在）。</summary>
    public static bool IsSupportedSourceImage(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        string.Equals(Path.GetExtension(path), SourceImageExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 这一趟要打的是哪几张图：请求里点名了散图就只打那几张，没点名才扫源目录。
    ///
    /// **顺序一律按文件名** —— 序号就是帧号，所以"拖进来的几张"和"扫目录扫出来的几张"
    /// 必须是同一个顺序，否则同一个目录换个进法就打出一套错位的帧。
    /// </summary>
    public static IReadOnlyList<string> ResolveSourceImages(AtlasCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.SourceImages is { Count: > 0 } files
            ? SortByFileName(files.Where(IsSupportedSourceImage))
            : EnumerateSourceImages(request.SourceFolderPath);
    }

    /// <summary>
    /// 把拖进来的一堆路径认成"要打哪几张图"（纯函数）。
    ///
    /// 规矩：
    /// <list type="bullet">
    /// <item>有 PNG 散图就**只打这几张**（按文件名排序）；</item>
    /// <item>只拖了一个目录就扫这个目录 —— 打包那一刻现扫；</item>
    /// <item>拖了**好几个目录**就把它们的 PNG 合起来当散图打（同样按文件名排）；</item>
    /// <item>散图和目录混着拖时以散图为准，目录算没认出来（宁可少打，不要打错一套）；</item>
    /// <item>其它路径（非 PNG、已经不在了的）一律算"没认出来"，只报个数。</item>
    /// </list>
    /// </summary>
    public static AtlasDropSelection ClassifyDrop(IEnumerable<string>? droppedPaths)
    {
        var paths = (droppedPaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        var files = paths.Where(File.Exists).Where(IsSupportedSourceImage).ToArray();
        if (files.Length > 0)
        {
            return new AtlasDropSelection(
                ResolveParentFolder(files[0]),
                SortByFileName(files),
                paths.Length - files.Length);
        }

        var folders = paths.Where(Directory.Exists).ToArray();
        return folders.Length switch
        {
            1 => new AtlasDropSelection(folders[0], [], paths.Length - 1),
            > 1 => new AtlasDropSelection(
                folders[0],
                SortByFileName(folders.SelectMany(EnumerateSourceImages)),
                paths.Length - folders.Length),
            _ => new AtlasDropSelection(string.Empty, [], paths.Length)
        };
    }

    /// <summary>日志里那句"素材是哪来的"：目录写目录，散图写张数和头几个名字。</summary>
    public static string DescribeSource(AtlasCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SourceImages is not { Count: > 0 } files)
        {
            return $"目录 {request.SourceFolderPath}";
        }

        var names = string.Join('、', files.Take(3).Select(Path.GetFileName));
        return files.Count > 3
            ? $"{files.Count} 张散图（{names}…）"
            : $"{files.Count} 张散图（{names}）";
    }

    /// <summary>按文件名排序：同名的（不同目录）再用全路径兜底，结果永远一样。</summary>
    private static IReadOnlyList<string> SortByFileName(IEnumerable<string> paths) =>
        paths
            .OrderBy(path => Path.GetFileName(path) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>散图所在的目录 —— 拖散图时"源目录"就是它（只用来起默认图集名）。</summary>
    private static string ResolveParentFolder(string filePath) =>
        Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? string.Empty;

    /// <summary>
    /// 读 PNG 头里的宽高（IHDR）。读 24 个字节比加载整张图便宜得多。
    /// </summary>
    public static (int Width, int Height) ReadPngSize(string pngPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pngPath);
        using var stream = File.OpenRead(pngPath);
        Span<byte> header = stackalloc byte[24];
        if (stream.Read(header) < 24)
        {
            throw new InvalidOperationException($"这张图不是完整的 PNG：{pngPath}");
        }

        var width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
        var height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
        return (width, height);
    }

    /// <summary>
    /// 生成给打包器的清单（纯函数）。
    ///
    /// **不给每帧写名字**：让打包器按 <c>spritePrefix</c> + 补零序号生成（<c>图集名_0001</c>），
    /// 少一处"名字规则"分散在两个地方。拆分时用的就是这些名字。
    /// </summary>
    public static string BuildManifestJson(
        AtlasCreateRequest request,
        IReadOnlyList<string> sourceImages,
        Func<int, string>? spriteNameForIndex = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sourceImages);
        if (sourceImages.Count == 0)
        {
            throw new InvalidOperationException("这里没有 PNG，没什么可打包的。");
        }

        var atlasName = ResolveAtlasName(request);
        var payload = new Dictionary<string, object?>
        {
            ["atlas"] = atlasName,
            ["spritePrefix"] = atlasName,
            ["mode"] = ResolveMode(request),
            ["trim"] = request.Trim,
            ["padding"] = Math.Max(0, request.Padding),
            ["extrude"] = 0,
            ["crop"] = true,
            ["frames"] = sourceImages
                .Select((path, position) => new Dictionary<string, object?>
                {
                    ["file"] = Path.GetFullPath(path),
                    ["index"] = position + 1,
                    // 没给命名规则就让打包器按 spritePrefix + 序号自己起名。
                    ["name"] = spriteNameForIndex?.Invoke(position + 1)
                })
                .ToArray()
        };
        if (IsGridMode(request))
        {
            payload["cols"] = Math.Max(0, request.Columns);
        }
        else
        {
            payload["maxSize"] = Math.Max(64, request.MaxSize);
        }

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>打包器的命令行（纯函数）。</summary>
    public static string BuildArguments(
        string scriptPath,
        string manifestPath,
        string reportPath,
        AtlasCreateRequest request)
    {
        var arguments = new List<string>
        {
            Quote(scriptPath),
            "--manifest", Quote(manifestPath),
            "--report", Quote(reportPath),
            "-o", Quote(Path.GetFullPath(request.OutputDirectory)),
            "--name", ResolveAtlasName(request),
            "--mode", ResolveMode(request)
        };

        if (IsGridMode(request))
        {
            if (request.Columns > 0)
            {
                arguments.Add("--cols");
                arguments.Add(request.Columns.ToString(CultureInfo.InvariantCulture));
            }
        }
        else
        {
            arguments.Add("--max-size");
            arguments.Add(Math.Max(64, request.MaxSize).ToString(CultureInfo.InvariantCulture));
        }

        arguments.Add("--padding");
        arguments.Add(Math.Max(0, request.Padding).ToString(CultureInfo.InvariantCulture));
        if (request.MaxCellSize > 0)
        {
            arguments.Add("--max-cell");
            arguments.Add(request.MaxCellSize.ToString(CultureInfo.InvariantCulture));
        }

        if (request.Trim)
        {
            arguments.Add("--trim");
        }

        return string.Join(' ', arguments);
    }

    public async Task<AtlasCreateResult> PackAsync(
        AtlasCreateRequest request,
        string? configuredPythonPath = null,
        IProgress<AtlasPackProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<int, string>? spriteNameForIndex = null,
        IReadOnlyList<string>? sourceImages = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 调用方给清单就用清单：**格子的顺序就是这个列表的顺序**，
        // 而精灵名是按顺序贴上去的，扫目录扫出多一张就会整条错位。
        // 自己没有这份清单的工具（用户拖进来的图 / 手选目录）才按请求自己算。
        sourceImages ??= ResolveSourceImages(request);
        var atlasName = ResolveAtlasName(request);

        var python = AtlasPythonLocator.Resolve(configuredPythonPath);
        var scriptPath = Path.Combine(AppContext.BaseDirectory, ToolScriptRelativePath);
        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException("工具箱内置的图集脚本不存在，安装可能不完整。", scriptPath);
        }

        var outputDirectory = Path.GetFullPath(request.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var manifestPath = Path.Combine(outputDirectory, ManifestFileName);
        var reportPath = Path.Combine(outputDirectory, ReportFileName);

        // ── 最大边长：请求里填的值从此是**起点**，不是硬上限 ───────────────────
        //
        // 一页装不下时，打包器会把内容分成几页，而报告里因此**没有顶层尺寸** ——
        // 旧版本到这里只会报一句「报了成功但没有给出有效尺寸」，用户看不出该动哪里。
        // 现在：拿实测的每页尺寸与密度算出「全部内容占多少像素」，按它把边长翻大重打。
        var requestedMaxSize = Math.Max(64, request.MaxSize);
        // 起点先抬到"至少装得下最大那张图"：打包器对「单张超过 max-size」直接抛错、
        // 不写 report，而下面读页数的逻辑靠 report。不先抬的话，一张 5000 像素的图
        // 会让整个流程停在"没有结果文件"，连该调到多大都看不出来。
        var packMaxSize = AtlasPackService.EnsureMaxSizeForSources(
            sourceImages,
            requestedMaxSize,
            request.MaxCellSize,
            Math.Max(0, request.Padding));
        var attemptedMaxSizes = new List<int>();
        var lastProcessOutput = string.Empty;

        // 被放弃那一趟分出来的页（`<图集名>_0` 那一套）—— 成功之后要收掉，
        // 否则目录里会同时躺着新的单页和上一趟的几页，用户分不清哪份是这次的。
        var abandonedPageStems = new List<string>();

        AtlasReport? lastReport = null;
        while (true)
        {
            attemptedMaxSizes.Add(packMaxSize);

            // 清单与命令行这两个函数照旧只认 request.MaxSize（回归直接断言它们的行为），
            // 所以这里 `with` 一份换了边长的请求，不给它们加参数。
            var attempt = request with { MaxSize = packMaxSize };

            progress?.Report(new AtlasPackProgress(
                AtlasPackStage.Preparing,
                $"正在清点 {sourceImages.Count} 张图…（最大边长 {packMaxSize}）"));

            await File.WriteAllTextAsync(
                manifestPath,
                BuildManifestJson(attempt, sourceImages, spriteNameForIndex),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
            UnrealSyncProcessRunner.TryClearStaleFile(reportPath);

            progress?.Report(new AtlasPackProgress(AtlasPackStage.Packing, $"正在打包 {sourceImages.Count} 张…"));
            var startInfo = new ProcessStartInfo
            {
                FileName = python.FilePath,
                Arguments = BuildArguments(scriptPath, manifestPath, reportPath, attempt),
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = outputDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.Environment["PYTHONUTF8"] = "1";
            startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
            startInfo.Environment["PYTHONPATH"] = string.Empty;
            // Python 的 __pycache__ 是纯加速缓存：统一落到工作区，不写程序目录或系统盘用户目录。
            startInfo.Environment["PYTHONPYCACHEPREFIX"] = AppCachePathService.PythonCacheDirectory;
            // 输出一律按 UTF-8 解：中文 Windows 的控制台代码页是 936，而 Python 侧写的是 UTF-8，
            // 不固定就必然乱码 —— 偏偏这些输出只在出错时才会被翻出来看。
            startInfo.StandardOutputEncoding = Encoding.UTF8;
            startInfo.StandardErrorEncoding = Encoding.UTF8;

            // 进程编排走 UnrealSyncProcessRunner（超时、杀进程树、编码都在它那儿一份），
            // 不要在服务里再写一遍。
            var processResult = await UnrealSyncProcessRunner.RunAsync(
                startInfo,
                PackTimeout,
                startFailureMessage: $"无法启动图集打包进程：{python.FilePath}",
                timeoutMessage: $"图集打包超时（{PackTimeout.TotalMinutes:0} 分钟）：{atlasName}",
                onPoll: elapsed => progress?.Report(new AtlasPackProgress(
                    AtlasPackStage.Packing,
                    $"正在打包 {sourceImages.Count} 张…（{elapsed.TotalSeconds:0} 秒）")),
                cancellationToken: cancellationToken);
            lastProcessOutput = processResult.Output;

            // 多页**不算失败**：先把 report 拿回来，看能不能靠调大边长救回来。
            // 进程输出一起带进去：万一根本没写出 report，异常里才有真实原因。
            lastReport = AtlasPackService.ReadReport(
                reportPath,
                processResult.StartedAtUtc,
                atlasName,
                allowMultiplePages: true,
                processOutput: $"退出码 {processResult.ExitCode}{Environment.NewLine}{processResult.Output}");

            var larger = AtlasPackService.SuggestLargerMaxSize(lastReport, packMaxSize);
            if (larger is null || attemptedMaxSizes.Count >= MaximumPackAttempts)
            {
                break;
            }

            AtlasLog.Warn(
                $"图集 {atlasName}：最大边长 {packMaxSize} 一页装不下"
                + $"（被打包器分成 {lastReport.Pages!.Count} 页），已自动改按 {larger.Value} 重打。");
            // 记下这一趟分出来的页名，等最终成功后一起收掉（只收自己刚写的那几页）。
            foreach (var page in lastReport.Pages!)
            {
                if (page.Image is { Length: > 0 } image)
                {
                    abandonedPageStems.Add(Path.GetFileNameWithoutExtension(image));
                }
            }

            progress?.Report(new AtlasPackProgress(
                AtlasPackStage.Packing,
                $"最大边长 {packMaxSize} 装不下，改按 {larger.Value} 重打…"));
            packMaxSize = larger.Value;
        }

        // 循环体一定先赋值再 break，所以这里走不到；留着是为了让「拿不到结果」也有话说。
        if (lastReport is null)
        {
            throw new InvalidOperationException(
                $"图集 {atlasName} 没有拿到结果文件（{reportPath}）。");
        }

        // 走到这里还拿不到尺寸 = 自动调大也没救回来（或者已经到上限）——
        // 这时候才失败，并且把**试过哪几个边长**一并说出来。
        if (lastReport.Size is null || lastReport.Size.W <= 0 || lastReport.Size.H <= 0)
        {
            throw AtlasPackService.PagesTooMany(atlasName, lastReport.Pages ?? [], attemptedMaxSizes);
        }

        var atlasImagePath = Path.Combine(outputDirectory, $"{atlasName}.png");
        if (!File.Exists(atlasImagePath))
        {
            throw new InvalidOperationException(
                $"打包器没有写出图集图片（{atlasImagePath}）。{Environment.NewLine}{lastProcessOutput}");
        }

        var dataFilePath = Path.Combine(outputDirectory, $"{atlasName}.json");
        var fileSize = new FileInfo(atlasImagePath);

        // 单页已经拿到了，那几页就是**这一趟自己刚写出来的**中间产物 —— 收掉。
        // 不收的话目录里会同时有 `<图集名>.png` 和 `<图集名>_0.png` / `_1.png`，
        // 看目录的人根本分不清哪份是这次的。
        CleanupAbandonedPages(outputDirectory, abandonedPageStems);

        progress?.Report(new AtlasPackProgress(
            AtlasPackStage.Finished,
            packMaxSize > requestedMaxSize
                ? $"图集已生成（最大边长自动调到 {packMaxSize}）"
                : "图集已生成"));
        return new AtlasCreateResult(
            outputDirectory,
            atlasImagePath,
            File.Exists(dataFilePath) ? dataFilePath : reportPath,
            sourceImages.Count,
            $"{fileSize.Length / 1024.0 / 1024.0:0.##} MB")
        {
            MaxSizeUsed = packMaxSize,
            MaxSizeRequested = requestedMaxSize,
        };
    }

    /// <summary>
    /// 收掉「被放弃那一趟」分出来的页文件（<c>&lt;图集名&gt;_0.png</c> 那一套）。
    ///
    /// ⚠️ 只删**这一趟自己刚写出来的**那几页：页名取自打包器刚给出的 report，
    /// 而且都落在本次的输出目录里 —— 不碰上一轮留下的、更不碰用户自己放进来的东西。
    /// 删不掉只记一条，**绝不让清理影响这次已经成功的产物**。
    /// </summary>
    private static void CleanupAbandonedPages(string outputDirectory, IReadOnlyList<string> pageStems)
    {
        if (pageStems.Count == 0)
        {
            return;
        }

        var removed = new List<string>();
        foreach (var stem in pageStems.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(stem))
            {
                continue;
            }

            // 一页的产物四个一组：PNG、TexturePacker json、paper2dsprites、sequence。
            foreach (var name in new[]
                     {
                         $"{stem}.png",
                         $"{stem}.json",
                         $"{stem}.paper2dsprites",
                         $"{stem}_sequence.json",
                     })
            {
                var path = Path.Combine(outputDirectory, name);
                try
                {
                    // ⚠️ `TryDelete` 对「文件本来就不存在」也返回 true，
                    // 所以必须先自己确认它在，否则日志里会冒出没删过的名字。
                    if (File.Exists(path) && AtomicFileWriter.TryDelete(path))
                    {
                        removed.Add(name);
                    }
                }
                catch (Exception error)
                    when (error is IOException or UnauthorizedAccessException
                          or ArgumentException or NotSupportedException)
                {
                    AtlasLog.Warn($"上一趟分页的中间产物没删掉：{path}", error);
                }
            }
        }

        if (removed.Count > 0)
        {
            AtlasLog.Info(
                $"图集改用单页之后，已收掉上一趟分页的中间产物：{string.Join("、", removed)}");
        }
    }

    private static bool IsGridMode(AtlasCreateRequest request) =>
        string.Equals(ResolveMode(request), GridMode, StringComparison.OrdinalIgnoreCase);

    private static string ResolveMode(AtlasCreateRequest request) =>
        string.Equals(request.Mode, GridMode, StringComparison.OrdinalIgnoreCase) ? GridMode : PackMode;

    /// <summary>
    /// 图集名：用户填的；没填就用**素材所在目录**的名字（拖散图时就是那几张图所在的目录）。
    /// </summary>
    public static string ResolveAtlasName(AtlasCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return !string.IsNullOrWhiteSpace(request.AtlasName)
            ? SanitizeName(request.AtlasName)
            : ResolveDefaultAtlasName(request.SourceFolderPath, request.SourceImages);
    }

    /// <summary>
    /// 名字框空着时该填什么。
    ///
    /// 顺序：
    /// <list type="number">
    /// <item><b>文件名里第一个下划线之前那段</b> —— <c>Xia_DN00_JK（JK）.png</c> → <c>Xia</c>；</item>
    /// <item>文件名里没有下划线 → 退回**素材目录名** —— 也就是老规矩，一个字没动；</item>
    /// <item>两个都没有 → <c>atlas</c>。</item>
    /// </list>
    ///
    /// 为什么第一档是文件名而不是目录名：同一套动作素材全都躺在叫 <c>Effects</c> 的目录里，
    /// 按目录名起，每个动作的默认名都是 <c>Effects</c> —— 等于没有默认值，还得手敲一遍。
    /// </summary>
    public static string ResolveDefaultAtlasName(
        string? sourceFolderPath,
        IReadOnlyList<string>? sourceImages = null)
    {
        // 第一档：文件名前缀。取**按文件名排序后的第一张**，和帧序同一个顺序，结果永远一样。
        var fromFileName = sourceImages is { Count: > 0 } files
            ? ResolveDefaultAtlasNameFromFile(SortByFileName(files).FirstOrDefault(IsSupportedSourceImage))
            : string.Empty;
        if (fromFileName.Length > 0)
        {
            return fromFileName;
        }

        if (!string.IsNullOrWhiteSpace(sourceFolderPath))
        {
            return SanitizeName(new DirectoryInfo(Path.GetFullPath(sourceFolderPath)).Name);
        }

        var first = sourceImages?.FirstOrDefault(IsSupportedSourceImage);
        if (first is null)
        {
            return SanitizeName(string.Empty);
        }

        var folder = ResolveParentFolder(first);
        return SanitizeName(string.IsNullOrWhiteSpace(folder) ? string.Empty : new DirectoryInfo(folder).Name);
    }

    /// <summary>
    /// 从素材文件名里取图集名：**第一个下划线之前那一段**。
    ///
    /// <c>Xia_FC00_Wink.png</c> → <c>Xia</c>。
    ///
    /// 拿不出来（空路径、没有下划线、下划线就在开头）时返回**空串** ——
    /// 调用方据此退回目录名。
    /// </summary>
    public static string ResolveDefaultAtlasNameFromFile(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return string.Empty;
        }

        var name = Path.GetFileNameWithoutExtension(imagePath);
        var cut = name.IndexOf('_');
        if (cut <= 0)
        {
            return string.Empty;
        }

        var prefix = name[..cut];
        return string.IsNullOrWhiteSpace(prefix) ? string.Empty : SanitizeName(prefix);
    }

    /// <summary>去掉文件名里不能用的字符，免得打包时直接失败。</summary>
    private static string SanitizeName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "atlas" : cleaned;
    }

    /// <summary>Windows 命令行参数加引号；内部的引号按 cmd 的规矩翻倍。</summary>
    private static string Quote(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}
