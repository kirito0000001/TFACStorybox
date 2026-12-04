using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services.Atlas;

/// <summary>一份图集打完之后的结果：身份（<see cref="Group"/>）+ 产物（<see cref="Result"/>）。</summary>
internal sealed record LustrationAtlasPackResult(LustrationAtlasGroup Group, CharacterLayerAtlasResult Result);

/// <summary>
/// 一份图集**放弃打包**的原因。
///
/// <para>图集是省贴图的优化，不是正确性的前提：一组立绘大到一张图装不下时，
/// 让它继续按普通贴图走，比卡死整次同步合理 —— 但必须说出来，不能悄悄降级。</para>
/// </summary>
internal sealed record LustrationAtlasSkip(string AtlasName, string Reason);

/// <summary>打包一轮的结果：打成功的 + 主动跳过的。</summary>
internal sealed record LustrationAtlasPackOutcome(
    IReadOnlyList<LustrationAtlasPackResult> Packed,
    IReadOnlyList<LustrationAtlasSkip> Skipped);

/// <summary>
/// 同步前准备好的图集数据：索引、这一轮真打出来的产物、成员哈希、跳过的合集。
///
/// <para>四样东西一起给，是因为它们是同一个决定的不同面：索引回答"该有哪些资产"、
/// 产物回答"png 和矩形在哪"、哈希回答"下一轮要不要重打"、
/// 跳过清单回答"哪些合集退回成普通贴图了"。分开算就会出现
/// "计划按新索引、清单按旧产物"这种撕裂。</para>
/// </summary>
internal sealed record LustrationAtlasPreparation(
    LustrationAtlasIndex Index,
    IReadOnlyList<LustrationAtlasPackResult> Packed,
    IReadOnlyDictionary<string, string> MemberHashes,
    IReadOnlyList<LustrationAtlasSkip> Skipped)
{
    /// <summary>纯图片模式 / 没有合集时的空准备结果。</summary>
    public static LustrationAtlasPreparation Empty { get; } = new(
        LustrationAtlasIndex.Empty,
        Array.Empty<LustrationAtlasPackResult>(),
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        Array.Empty<LustrationAtlasSkip>());
}

/// <summary>
/// 同步前的图集打包：把索引里那些**需要重打的**合集交给图集生成器。
///
/// <para><b>为什么打包单独一步、不塞进计划里</b>：计划、差异、校验是"只读磁盘"的，
/// 进同步台页面就会跑一遍；把 Pillow 塞进去会让进页面就要等几秒、而且每改一张图
/// 都要重打。打包只在**真的要同步**时才做，进页面不受影响。</para>
///
/// <para><b>为什么一份一份打</b>：同步是增量的 —— 这一轮可能只有一个角色的一个合集变了。
/// 打成批会把没变的也重打一遍，白等；而且 <see cref="CharacterLayerAtlasService.PackAllAsync"/>
/// 每份都会先清缓存，对没变的合集做这件事纯属浪费。</para>
/// </summary>
internal static class LustrationAtlasPacker
{
    /// <summary>
    /// 依次打包给定的合集，返回每一份的结果与跳过的清单。
    ///
    /// <para>调用方负责决定"哪些要打"（筛过的集合传进来）。这里不做增量判断 ——
    /// 增量要看上一轮同步状态，而状态是同步服务的事，不是打包的事。</para>
    ///
    /// <para><b>装不下就跳过，不抛</b>：先按文件头判断这一组有没有可能进一页，
    /// 不可能就直接记进 <see cref="LustrationAtlasPackOutcome.Skipped"/>。
    /// 真让打包器跑一遍的话，它会分页、我们会据此调大边长、再跑、再看页数 ——
    /// 来回几趟得出的还是同一个结论，而其中任何一趟失败都可能带着一堆看不懂的输出。</para>
    /// </summary>
    public static async Task<LustrationAtlasPackOutcome> PackAsync(
        IReadOnlyList<LustrationAtlasGroup> groups,
        string? configuredPythonPath,
        IProgress<AtlasPackProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);

        var packed = new List<LustrationAtlasPackResult>(groups.Count);
        var skipped = new List<LustrationAtlasSkip>();

        // 不去事前猜"装不装得下"：这批图集是**裁边**的，源图 5282×4500 的量级
        // 和裁完的内容（常常几百像素）没关系，按原图尺寸预判会把能打的也拦掉。
        // 真装不下时打包器会给页数，这里按 AtlasPackFitException 兜住并降级。

        // 先取到非空局部变量：lambda 里直接捕获可空的 progress，可空分析会在捕获处判它可能为 null。
        // 和 CharacterLayerAtlasService.PackAllAsync 里那段是同一个写法。
        var targetProgress = progress;

        for (var index = 0; index < groups.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var group = groups[index];

            // 多份时把"第几份"写进进度文案，否则界面上一直是同一句"正在打包"。
            var label = groups.Count > 1 ? $"[{index + 1}/{groups.Count}] {group.AtlasName} · " : string.Empty;
            IProgress<AtlasPackProgress>? scopedProgress = null;
            if (targetProgress is not null)
            {
                scopedProgress = new Progress<AtlasPackProgress>(update => targetProgress.Report(
                    new AtlasPackProgress(update.Stage, label + update.Message)));
            }

            var result = await PackOneOrSkipAsync(
                group,
                configuredPythonPath,
                scopedProgress,
                skipped,
                cancellationToken);
            if (result is null)
            {
                continue;
            }

            // 帧数在 PackOneAsync 里已经校验过（格数 != 成员数会直接抛）。
            // 这里再确认 png 真的在：导入组要拿它当源文件，文件不在的话
            // Unreal 那边会以一个看不懂的错误收场，不如在这儿说清楚。
            var atlasImagePath = result.Packed.AtlasImagePath;
            if (string.IsNullOrWhiteSpace(atlasImagePath) || !File.Exists(atlasImagePath))
            {
                throw new InvalidOperationException(
                    $"图集打包完成但找不到产物图片：{atlasImagePath}（图集：{group.AtlasName}）。");
            }

            packed.Add(new LustrationAtlasPackResult(group, result));
        }

        return new LustrationAtlasPackOutcome(packed, skipped);
    }

    /// <summary>
    /// 打一份；**只有"装不下"这一类失败**转成跳过，其他异常照常往上抛。
    ///
    /// <para>区分这两者很重要：装不下是素材尺寸的问题，降级成贴图还能用；
    /// 而 Python 没装好、脚本缺了、源图坏了，是环境/数据的问题 ——
    /// 那种情况悄悄降级会让整次同步"看起来成功"，下次还得再查一遍。</para>
    /// </summary>
    private static async Task<CharacterLayerAtlasResult?> PackOneOrSkipAsync(
        LustrationAtlasGroup group,
        string? configuredPythonPath,
        IProgress<AtlasPackProgress>? progress,
        List<LustrationAtlasSkip> skipped,
        CancellationToken cancellationToken)
    {
        try
        {
            return await CharacterLayerAtlasService.PackOneAsync(
                group.Character,
                group.Plan,
                group.CacheDirectory,
                configuredPythonPath,
                progress,
                cancellationToken);
        }
        catch (AtlasPackService.AtlasPackFitException fitError)
        {
            // 预判（读文件头）是粗筛，这里是实测兜底：真打了才发现一页放不下。
            skipped.Add(new LustrationAtlasSkip(group.AtlasName, fitError.Message));
            return null;
        }
    }

    /// <summary>
    /// 这一份图集要不要重打：缓存产物缺失就一定要打；否则交给调用方按"成员哈希变没变"决定。
    ///
    /// <para>单独抽出来是因为"缺产物"是**与状态无关**的硬条件：缓存被手删、
    /// 换机器、清理空间都可能让它没了，这时不管哈希对不对都必须重打。</para>
    /// </summary>
    public static bool NeedsRepack(LustrationAtlasGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return !File.Exists(group.AtlasImagePath)
            || !File.Exists(AtlasSequenceManifestReader.GetManifestPath(
                group.CacheDirectory,
                group.AtlasName));
    }
}
