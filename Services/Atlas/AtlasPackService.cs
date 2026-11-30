using System;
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
    /// 「一页装不下」这一类失败的**唯一**文案出处 —— 免得两处各写一份、慢慢说岔。
    /// </summary>
    public static InvalidOperationException PagesTooMany(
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

        return new InvalidOperationException(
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
        bool allowMultiplePages = false)
    {
        if (!File.Exists(reportPath))
        {
            throw new InvalidOperationException(
                $"图集工具没有写出结果文件（{reportPath}）。");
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
