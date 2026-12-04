using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services.Atlas;

/// <summary>图集打包过程中的阶段，只为进度条文案服务。</summary>
internal enum AtlasPackStage
{
    Preparing,
    Packing,
    Finished,
}

internal sealed record AtlasPackProgress(AtlasPackStage Stage, string Message);

/// <summary>
/// 图集打包的共用部分：读 report、判成败、算「一页装不下时该用多大边长」。
///
/// **判定成败看 report 文件，不看退出码。** 和 Unreal 侧同一个道理：
/// 退出码不可靠，所以要用 <see cref="UnrealSyncProcessRunner.IsFreshOutput"/>
/// 确认「这个 report 是这一轮写的」，再确认 <c>ok:true</c>。
/// 缺任一条都算失败 —— 否则会拿着上一轮的结果当成功。
/// </summary>
internal static class AtlasPackService
{
    /// <summary>
    /// 最大边长的**上限**。再大就超出常见贴图规格了 ——
    /// 到顶还装不下，就**宁可失败让人看见**，不要悄悄出一张 16k 贴图。
    /// </summary>
    public const int MaximumMaxSize = 8192;

    /// <summary>
    /// 算「一页要多大」时按这个密度反推（留装箱余量，不贴着走）。
    ///
    /// 实测两页的密度是 89.37% 与 78.10%，所以 70% 是**保守**的：
    /// 宁可把边长算大一号（大不了贴图松一点），也不要算小了再白跑一趟。
    /// </summary>
    private const double TargetDensity = 0.70;

    /// <summary>
    /// 单页**理论上**最多能装多少像素（按 <see cref="MaximumMaxSize"/> 见方 × 90% 算）。
    ///
    /// <para>给"这组合集根本装不进一页"做**事前**判断用：真让打包器跑一遍，
    /// 它会分页、我们会拿分页结果把边长往上调，来回好几趟才得出同一个结论。
    /// 尺寸读文件头就够了，先把不可能的挡掉。</para>
    ///
    /// <para>为什么取 90% 而不是 <see cref="TargetDensity"/> 的 70%：
    /// 这里判的是"**绝对装不下**"，宁可漏判（让它去跑一趟）也不能误判
    /// （把真能装下的组合集踢回普通贴图）。实测装箱密度出现过 89.37%，
    /// 所以 90% 是"再多就真的塞不进去"的那条线。</para>
    /// </summary>
    public static long MaximumContentArea =>
        (long)(MaximumMaxSize * (double)MaximumMaxSize * 0.90);

    /// <summary>
    /// 读 PNG 的像素尺寸，只解文件头 24 字节，不解码。
    ///
    /// <para>用来在起进程之前算"最大的一张有多大"。之所以不交给打包器：
    /// 它对「单张图超过 <c>--max-size</c>」是**直接抛异常、不写 report**，
    /// 而 C# 侧的自动调大逻辑恰恰要读 report —— 拿不到就卡死在第一步。</para>
    /// </summary>
    /// <returns>不是 PNG、读不到、文件损坏都返回 false（调用方按"不知道"处理）。</returns>
    public static bool TryReadPngSize(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[24];
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
            {
                return false;
            }

            // PNG 签名 89 50 4E 47 0D 0A 1A 0A，然后是 4 字节块长 + "IHDR"，
            // 接着 4 字节宽、4 字节高（都是大端）。
            if (header[0] != 0x89 || header[1] != 0x50 || header[2] != 0x4E || header[3] != 0x47)
            {
                return false;
            }

            if (header[12] != (byte)'I' || header[13] != (byte)'H' ||
                header[14] != (byte)'D' || header[15] != (byte)'R')
            {
                return false;
            }

            width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
            height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
            return width > 0 && height > 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// 把最大边长抬到"至少装得下最大那张图"。
    ///
    /// <para>用户填的 2048 是**起点**：一批 5000 像素的立绘，2048 一开局就会被打包器拒绝，
    /// 而拒绝时它不写 report，我们连页数都看不到。所以先按文件头里的真实尺寸抬上去，
    /// 让打包器进得去，后面再按页数决定要不要继续抬。</para>
    /// </summary>
    public static int EnsureMaxSizeForSources(IEnumerable<string> paths, int currentMaxSize)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var largest = 0;
        foreach (var path in paths)
        {
            if (!TryReadPngSize(path, out var width, out var height))
            {
                continue;
            }

            largest = Math.Max(largest, Math.Max(width, height));
        }

        if (largest <= 0)
        {
            return currentMaxSize;
        }

        var needed = 64;
        while (needed < largest && needed < MaximumMaxSize)
        {
            needed *= 2;
        }

        return Math.Min(Math.Max(currentMaxSize, needed), MaximumMaxSize);
    }

    /// <summary>几张图合计占多少像素（读不到尺寸的按 0 算）。</summary>
    public static long EstimateContentArea(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var area = 0L;
        foreach (var path in paths)
        {
            if (TryReadPngSize(path, out var width, out var height))
            {
                area += (long)width * height;
            }
        }

        return area;
    }

    /// <summary>
    /// 装不下时，下一趟该用多大的最大边长；**不用再试就返回 null**。
    ///
    /// 判据全部来自**实测**，不做预估：打包器分了几页，每页给出自己的尺寸与密度，
    /// 于是「全部内容占多少像素」是算得出来的 ——
    /// <c>Σ(每页 宽×高×密度÷100)</c>，再按 <see cref="TargetDensity"/> 反推边长。
    ///
    /// 为什么不按源图尺寸预估：<c>trim</c> 会把每格裁到实际内容，源图的外框往往远大于内容。
    /// **量一遍比猜一遍准。**
    /// </summary>
    public static int? SuggestLargerMaxSize(AtlasReport report, int currentMaxSize)
    {
        ArgumentNullException.ThrowIfNull(report);

        // 单页 = 装下了，没什么可建议的。
        if (report.Pages is not { Count: > 1 } pages)
        {
            return null;
        }

        // 已经到顶：再建议也没有意义，交给调用方去报错。
        if (currentMaxSize >= MaximumMaxSize)
        {
            return null;
        }

        var content = 0.0;
        foreach (var page in pages)
        {
            if (page.Size is not { } size || size.W <= 0 || size.H <= 0)
            {
                // 有一页没给尺寸就估不出来 —— 不猜，交给调用方报错。
                return null;
            }

            var density = page.Density > 0 ? page.Density / 100.0 : 1.0;
            content += size.W * (double)size.H * density;
        }

        if (content <= 0)
        {
            return null;
        }

        var required = (int)Math.Ceiling(Math.Sqrt(content / TargetDensity));

        // 从当前值往上翻倍（不要求当前值是 2 的幂，用户可能填了 3000）。
        var next = currentMaxSize;
        while (next < required && next < MaximumMaxSize)
        {
            next *= 2;
        }

        next = Math.Min(next, MaximumMaxSize);
        return next > currentMaxSize ? next : null;
    }

    /// <summary>
    /// 把进程输出的**尾部**摘出来，塞进异常文案里。
    ///
    /// <para>只留尾部：Python 的 traceback 最后几行才是原因，
    /// 前面几十行是无头无尾的调用栈。整段贴进去反而看不到重点。</para>
    /// </summary>
    private static string DescribeProcessOutput(string? processOutput)
    {
        if (string.IsNullOrWhiteSpace(processOutput))
        {
            return string.Empty;
        }

        var lines = processOutput.Replace("\r\n", "\n").Split('\n');
        var kept = lines.Length <= 20 ? lines : lines[^20..];
        var text = string.Join(Environment.NewLine, kept).Trim();
        return text.Length == 0
            ? string.Empty
            : $"{Environment.NewLine}打包器输出（尾部）：{Environment.NewLine}{text}";
    }

    /// <summary>
    /// 「这一组装不进一页」的专用异常。
    ///
    /// <para>单独一个类型是为了让调用方能**按类型**决定"降级还是失败"：
    /// 同步那边把装不下的合集退回普通贴图（图集只是优化），
    /// 而其他失败（环境没装好、源图坏了）要照常冒出来，不能被一起吃成"降级"。</para>
    /// </summary>
    public sealed class AtlasPackFitException : InvalidOperationException
    {
        public AtlasPackFitException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// 「一页装不下」这一类失败的**唯一**文案出处 —— 免得两处各写一份、慢慢说岔。
    /// </summary>
    public static AtlasPackFitException PagesTooMany(
        string atlasName,
        IReadOnlyList<AtlasReportPage> pages,
        IReadOnlyList<int>? triedMaxSizes = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentException.ThrowIfNullOrWhiteSpace(atlasName);

        var each = string.Join(
            "、",
            pages.Select(page => page.Size is { } size
                ? $"{page.Name} {size.W}×{size.H}（{page.Sprites} 个）"
                : $"{page.Name}（{page.Sprites} 个）"));

        var tried = triedMaxSizes is { Count: > 1 }
            ? $"已经按最大边长 {string.Join(" → ", triedMaxSizes)} 各试过一次；"
            : string.Empty;

        var advice = triedMaxSizes is { Count: > 0 } && triedMaxSizes[^1] >= MaximumMaxSize
            ? $"最大边长已经到上限 {MaximumMaxSize}，再大就超出常见贴图规格了 —— 请把这批素材分两批打。"
            : "把这批素材分两批打。";

        return new AtlasPackFitException(
            $"图集 {atlasName} 一页装不下，被打包器分成了 {pages.Count} 页：{each}。{tried}{advice}");
    }

    /// <summary>
    /// 读回 report 并判定成败。
    ///
    /// 三个条件缺一不可，任何一个不满足都算失败，且**失败原因里要带上进程输出**
    /// ——图集工具出错时的线索全在 stdout 里，不带出去就等于让人盲查。
    /// </summary>
    /// <param name="allowMultiplePages">
    /// true = 打包器分成多页时**照样把 report 返回**，由调用方自己决定怎么办
    /// （《创建图集》拿它调大边长重打）；false = 多页算失败，直接抛
    /// <see cref="PagesTooMany"/>。默认 false。
    /// </param>
    public static AtlasReport ReadReport(
        string reportPath,
        DateTime startedAtUtc,
        string atlasName,
        bool allowMultiplePages = false,
        string? processOutput = null)
    {
        if (!File.Exists(reportPath))
        {
            // ⚠️ 必须把进程输出带出去。打包器出错（单张图超过 max-size、源图损坏、
            // 清单路径不对……）时它只往 stdout 打一行中文，report 根本不会产生；
            // 不带输出的话，所有失败都长成同一句"没有写出结果文件"，只能盲猜。
            throw new InvalidOperationException(
                $"图集工具没有写出结果文件（{reportPath}）。{DescribeProcessOutput(processOutput)}");
        }

        if (!UnrealSyncProcessRunner.IsFreshOutput(reportPath, startedAtUtc))
        {
            throw new InvalidOperationException(
                $"图集 {atlasName} 的结果文件不是本轮写出的（{reportPath}）。"
                + "上一次的旧结果不能被当作这次的产出，请重试。");
        }

        AtlasReport? report;
        try
        {
            report = JsonSerializer.Deserialize(
                File.ReadAllText(reportPath),
                AtlasJsonContext.Default.AtlasReport);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"图集 {atlasName} 的结果文件读不出来（{reportPath}）：{error.Message}", error);
        }

        if (report is null)
        {
            throw new InvalidOperationException(
                $"图集 {atlasName} 的结果文件是空的（{reportPath}）。");
        }

        if (!report.Ok)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(report.Error)
                    ? $"图集 {atlasName} 打包失败，图集工具没有给出原因。"
                    : $"图集 {atlasName} 打包失败：{report.Error}");
        }

        if (report.Size is null || report.Size.W <= 0 || report.Size.H <= 0)
        {
            // 先分辨「一页装不下」和「工具真的没给尺寸」——这两件事的处置完全不同。
            //
            // 多页时 report 里**没有顶层 size**（ue_atlas.py 只在单页时才把
            // size / image / density 提到顶层），所以不分辨就会报出一句
            // 「报了成功但没有给出有效尺寸」——把「内容太大」说成了工具故障。
            if (report.Pages is { Count: > 1 } pages)
            {
                // 调用方会**自己调大边长重打**，所以它需要先把 report 拿到手。
                if (allowMultiplePages)
                {
                    return report;
                }

                throw PagesTooMany(atlasName, pages);
            }

            throw new InvalidOperationException(
                $"图集 {atlasName} 报了成功但没有给出有效尺寸（{reportPath}）。");
        }

        return report;
    }
}
