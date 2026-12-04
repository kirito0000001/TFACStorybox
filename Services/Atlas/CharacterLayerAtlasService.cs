using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services.Atlas;

/// <summary>
/// 一个**合集**要打的图集：成员、成员在图层数组里的全局下标、图集名。
///
/// <para>「合集」就是卡片折叠出来的那一组差分（<see cref="AssetVariantGroup.IsVariantGroup"/>）。
/// 单张素材不是合集 —— 它继续按普通贴图走，不进图集。</para>
///
/// <para><see cref="LayerIndices"/> 是**全局下标**，不是组内序号：同步时
/// <c>Cloth/Face/Adorn</c> 数组按下标取用，图集里的格子必须能对回原来的位置。
/// 所以同一合集里如果只有 2/5 两张，精灵名仍带 02、05，而不是 00、01。</para>
/// </summary>
internal sealed record CharacterLayerAtlasPlan(
    CharacterLayerKind Kind,
    string GroupKey,
    string AtlasName,
    IReadOnlyList<string> Paths,
    IReadOnlyList<int> LayerIndices);

/// <summary>一份打好的图集，给同步计划用。</summary>
/// <param name="Plan">它对应哪个合集。</param>
/// <param name="Packed">打包器返回的产物信息。</param>
/// <param name="FramesByOrdinal">序号（从 1 起）→ 图集里的那一格；和清单里的下标 + 1 对齐。</param>
/// <param name="TextureSize">
/// 图集贴图的像素尺寸（帧表里带的）。同步写精灵时要把它填进 <c>source_texture_dimension</c>，
/// 而 UE 5.8 的 Texture2D 上没有可在 Python 里读的尺寸属性（<c>imported_size</c> 取不到），
/// 所以这里从打包产物里带出去，别在 Unreal 侧现问。
/// </param>
internal sealed record CharacterLayerAtlasResult(
    CharacterLayerAtlasPlan Plan,
    AtlasCreateResult Packed,
    IReadOnlyDictionary<int, AtlasSequenceFrame> FramesByOrdinal,
    AtlasReportSize? TextureSize);

/// <summary>
/// 立绘画廊的**合集图集**生成器：服装 / 表情 / 装饰，只打"合集"。
///
/// <para><b>它替掉了什么</b>：原来的 <c>FaceAtlasSyncService</c> 是"每个角色整个
/// FC_Face 打一张"—— 那是图集还没有分组概念时的做法。用户的规矩是
/// **只有合集才拼图集**（单张不进），而且三类图层都要能用；所以这里按
/// <see cref="AssetVariantGroupingService"/> 的分组结果逐个合集打。</para>
///
/// <para><b>命名</b>：图集名 <c>&lt;角色代号&gt;_&lt;Cloth|Face|Adorn&gt;_&lt;组名&gt;</c>；
/// 精灵名 <c>&lt;角色代号&gt;_&lt;DN|FC|AD&gt;&lt;全局下标&gt;[_&lt;备注&gt;]</c>。
/// 精灵名里的全局下标是同步时把"图集拆出来的类型"放回数组对应位置的关键 ——
/// 组内序号会让 01/03 变成 00/01，数组就对不上了。</para>
///
/// <para><b>为什么只收 PNG</b>：图集工具有确定的 alpha 语义的前提是 PNG；
/// 合集里混进别的格式时，只把 PNG 打进图集，其余继续按普通贴图同步。</para>
/// </summary>
internal static class CharacterLayerAtlasService
{
    /// <summary>
    /// 立绘图集的**单格上限**（像素，长边）。
    ///
    /// <para>质量优先取 2048：游戏里立绘按 1080p 显示，2048 的单格再被 UI 缩小一次，
    /// 细节仍然够；再往上加只会让图集张数变多、显存变大，画面上看不出来。</para>
    /// </summary>
    public const int AtlasCellMaxSize = 2048;

    /// <summary>
    /// 散图（不属于任何差分合集）合用的组名，出现在图集名里：<c>&lt;代号&gt;_&lt;层&gt;_Misc</c>。
    /// 用 ASCII，免得资产名里再出现中文 —— 精灵名里已经有备注，图集名保持好认即可。
    /// </summary>
    public const string MiscGroupName = "Misc";

    /// <summary>同步前打的一次性缓存目录名（落在角色目录的 <c>tool/</c> 下面）。</summary>
    public const string CacheFolderName = "AtlasCache";

    /// <summary>这三类才走合集图集；Vfx 不在同步链上，也不在这里。</summary>
    public static bool IsSupportedKind(CharacterLayerKind kind) =>
        kind is CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn;

    /// <summary>
    /// 列出这个角色、这一类图层里**所有需要打图集的合集**。
    ///
    /// <para>顺序按合集内第一张的全局下标排 —— 输出目录和日志里的顺序因此是稳定的，
    /// 不会因为字典/文件枚举顺序变了而每次不同。</para>
    ///
    /// <para>只认 <see cref="AssetVariantGroup.IsVariantGroup"/>；单张返回空列表，
    /// 由调用方提示"没有合集"而不是偷偷打一张单图。</para>
    /// </summary>
    public static List<CharacterLayerAtlasPlan> BuildPlans(
        CharacterInfo character,
        CharacterLayerKind kind)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (!IsSupportedKind(kind))
        {
            return [];
        }

        var allPaths = CharacterLayerAssetService.GetLayerPaths(character, kind);
        if (allPaths.Count == 0)
        {
            return [];
        }

        var groups = AssetVariantGroupingService.BuildGroups(
            allPaths,
            path => CharacterLayerAssetService.ParseFileName(path, kind, string.Empty).Remark);

        var plans = new List<CharacterLayerAtlasPlan>();
        // 组名清洗之后可能撞车（例如两个只有符号的组名都退成 "Group"，
        // 或 A+B / A_B 清洗后相同）。同一个角色同类图层里图集名必须唯一，
        // 否则后一份会覆盖前一份的目录。撞了就在后面补 _2、_3 —— 组顺序稳定，
        // 下次生成拿到的还是同一组名字。
        var usedAtlasNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            if (!group.IsVariantGroup)
            {
                continue;
            }

            // 图集工具只认 PNG。合集里混进 JPG 等格式时，那些图继续按普通贴图走，
            // 不能因为"它们在同一个合集里"就塞给 PNG 打包器。
            var packable = group.Paths
                .Where(AtlasFolderPackService.IsSupportedSourceImage)
                .ToList();
            if (packable.Count < 2)
            {
                continue;
            }

            var indices = new List<int>(packable.Count);
            var valid = true;
            foreach (var path in packable)
            {
                var index = FindLayerIndex(allPaths, path);
                if (index < 0)
                {
                    // 理论上走不到：group.Paths 就是从 allPaths 里来的。
                    // 真出现就跳过这一组，宁可少打一张，也不要拿错下标去切图。
                    valid = false;
                    break;
                }

                indices.Add(index);
            }

            if (!valid)
            {
                continue;
            }

            var atlasName = BuildAtlasName(character.Code, kind, group.Key);
            var uniqueAtlasName = atlasName;
            var suffix = 2;
            while (!usedAtlasNames.Add(uniqueAtlasName))
            {
                uniqueAtlasName = $"{atlasName}_{suffix++}";
            }

            plans.Add(new CharacterLayerAtlasPlan(
                kind,
                group.Key,
                uniqueAtlasName,
                packable,
                indices));
        }

        // 散图也收进图集。
        //
        // 【为什么】分组（`A(笑)` / `A(哭)` 折叠成一组）只是"卡片显示"的附加能力，
        // 不该决定一张图要不要进图集。恰恰相反：单张才是浪费的大头 ——
        // 一张表情铺满 5282×4500 画布、内容只有几百像素，不裁边进图集就永远占 95MB。
        //
        // 【怎么放】同角色同层的所有散图合成**一张** `<代号>_<层>_Misc`：
        // 一张一张打图集只会得到一堆一格图集，贴图数量反而更多。
        var variantMembers = groups
            .Where(group => group.IsVariantGroup)
            .SelectMany(group => group.Paths)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var singlePaths = allPaths
            .Where(AtlasFolderPackService.IsSupportedSourceImage)
            .Where(path => !variantMembers.Contains(path))
            .ToList();
        if (singlePaths.Count > 0)
        {
            var singleIndices = new List<int>(singlePaths.Count);
            var singlesValid = true;
            foreach (var path in singlePaths)
            {
                var index = FindLayerIndex(allPaths, path);
                if (index < 0)
                {
                    singlesValid = false;
                    break;
                }

                singleIndices.Add(index);
            }

            if (singlesValid)
            {
                var miscAtlasName = BuildAtlasName(character.Code, kind, MiscGroupName);
                var uniqueMiscName = miscAtlasName;
                var miscSuffix = 2;
                while (!usedAtlasNames.Add(uniqueMiscName))
                {
                    uniqueMiscName = $"{miscAtlasName}_{miscSuffix++}";
                }

                plans.Add(new CharacterLayerAtlasPlan(
                    kind,
                    MiscGroupName,
                    uniqueMiscName,
                    singlePaths,
                    singleIndices));
            }
        }

        return plans
            .OrderBy(plan => plan.LayerIndices[0])
            .ToList();
    }

    /// <summary>
    /// 图集名：<c>&lt;角色代号&gt;_&lt;Cloth|Face|Adorn&gt;_&lt;组名&gt;</c>。
    ///
    /// 组名按资产名规则清洗（空白和符号折下划线，中文保留）；清洗完是空的就退成
    /// <c>Group</c>，至少保证名字可用。组名在同一类里唯一，所以不用再拼哈希。
    /// </summary>
    public static string BuildAtlasName(
        string characterCode,
        CharacterLayerKind kind,
        string groupKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterCode);
        var kindToken = kind switch
        {
            CharacterLayerKind.Cloth => "Cloth",
            CharacterLayerKind.Face => "Face",
            CharacterLayerKind.Adorn => "Adorn",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "只有服装/表情/装饰有合集图集。")
        };
        var groupToken = SanitizeSpriteToken(groupKey);
        if (groupToken.Length == 0)
        {
            groupToken = "Group";
        }

        return $"{TextUtility.SanitizeCharacterFolderName(characterCode)}_{kindToken}_{groupToken}";
    }

    /// <summary>
    /// 合集里每个成员的精灵名：<c>&lt;代号&gt;_&lt;前缀&gt;&lt;全局下标&gt;[_&lt;备注&gt;]</c>。
    ///
    /// 返回的键是**合集内的顺序**（0 起），值和 <see cref="CharacterLayerAtlasPlan.Paths"/>
    /// 一一对应；打包器要的序号从 1 起，调用方负责 +1。
    /// </summary>
    public static IReadOnlyDictionary<int, string> BuildSpriteNames(
        CharacterInfo character,
        CharacterLayerAtlasPlan plan)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(plan);

        var prefix = CharacterLayerAssetService.GetPrefix(plan.Kind);
        var names = new Dictionary<int, string>(plan.Paths.Count);
        for (var position = 0; position < plan.Paths.Count; position++)
        {
            var parsed = CharacterLayerAssetService.ParseFileName(
                plan.Paths[position],
                plan.Kind,
                string.Empty);
            var remark = SanitizeSpriteToken(parsed.Remark);
            var indexToken = plan.LayerIndices[position].ToString("00");
            names[position] = remark.Length == 0
                ? $"{character.Code}_{prefix}{indexToken}"
                : $"{character.Code}_{prefix}{indexToken}_{remark}";
        }

        return names;
    }

    /// <summary>
    /// 图集落点：手动导出 = <c>&lt;素材库&gt;/Tools/Atlas/&lt;图集名&gt;</c>；
    /// 同步缓存 = <c>&lt;角色&gt;/tool/AtlasCache/&lt;图集名&gt;</c>。
    /// </summary>
    public static string ResolveOutputDirectory(
        CharacterInfo character,
        CharacterLayerAtlasPlan plan,
        AtlasDestination destination,
        string? libraryRootPath = null)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(plan);

        return destination switch
        {
            AtlasDestination.Export => AtlasFolderPackService.ResolveDefaultOutputFolder(
                libraryRootPath ?? throw new ArgumentNullException(nameof(libraryRootPath), "手动导出必须给素材库根目录。"),
                plan.AtlasName),
            AtlasDestination.Cache => Path.Combine(
                character.Path,
                "tool",
                CacheFolderName,
                plan.AtlasName),
            _ => throw new ArgumentOutOfRangeException(nameof(destination), destination, "未知的图集落点。")
        };
    }

    /// <summary>
    /// 给这个角色、这一类的所有合集打图集。
    ///
    /// <para>返回按合集顺序排好的结果；没有合集时返回空列表（不是错误）。</para>
    ///
    /// <para><b>缓存模式每份先清再打</b>：图集产物无法自证对应哪一版素材，
    /// 复用上一轮的矩形就是拿旧框切新图。手动导出不整目录清 —— 那是交付物，
    /// 同名会覆盖，别的合集不该被顺手删掉。</para>
    /// </summary>
    public static async Task<IReadOnlyList<CharacterLayerAtlasResult>> PackAllAsync(
        CharacterInfo character,
        CharacterLayerKind kind,
        AtlasDestination destination,
        string? libraryRootPath = null,
        string? configuredPythonPath = null,
        IProgress<AtlasPackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var plans = BuildPlans(character, kind);
        if (plans.Count == 0)
        {
            return [];
        }

        var results = new List<CharacterLayerAtlasResult>(plans.Count);
        for (var index = 0; index < plans.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var plan = plans[index];
            var outputDirectory = ResolveOutputDirectory(character, plan, destination, libraryRootPath);

            if (destination == AtlasDestination.Cache)
            {
                ClearCache(outputDirectory);
            }

            // 多份图集时，进度条上要能看出"第几份"，否则用户只看到同一句"正在打包"。
            var label = plans.Count > 1
                ? $"[{index + 1}/{plans.Count}] {plan.AtlasName} · "
                : string.Empty;
            IProgress<AtlasPackProgress>? scopedProgress = null;
            if (progress is not null)
            {
                // 先取到非空局部变量：lambda 里直接捕获可空的 progress，
                // 可空分析会在捕获处判它可能为 null。
                var targetProgress = progress;
                scopedProgress = new Progress<AtlasPackProgress>(update => targetProgress.Report(
                    new AtlasPackProgress(update.Stage, label + update.Message)));
            }

            results.Add(await PackOneAsync(
                character,
                plan,
                outputDirectory,
                configuredPythonPath,
                scopedProgress,
                cancellationToken));
        }

        return results;
    }

    /// <summary>打一份合集图集，并读回帧表（切格要用的矩形）。</summary>
    ///
    /// <para><b>internal 而不是 private</b>：同步那边只补"变了的合集"，
    /// 需要按份打，而不是走 <see cref="PackAllAsync"/> 把这一类的所有合集重打一遍。
    /// 它吃调用方算好的落点，绕过了 <see cref="ResolveOutputDirectory"/> 的规则 ——
    /// 所以只给同步缓存这条内部线路用，界面侧仍然一律走 PackAllAsync。</para>
    internal static async Task<CharacterLayerAtlasResult> PackOneAsync(
        CharacterInfo character,
        CharacterLayerAtlasPlan plan,
        string outputDirectory,
        string? configuredPythonPath,
        IProgress<AtlasPackProgress>? progress,
        CancellationToken cancellationToken)
    {
        var spriteNames = BuildSpriteNames(character, plan);
        var packedAt = DateTime.UtcNow;
        var sourceFolder = Path.GetDirectoryName(plan.Paths[0]) ?? string.Empty;

        var packed = await new AtlasFolderPackService().PackAsync(
            new AtlasCreateRequest(
                sourceFolder,
                outputDirectory,
                plan.AtlasName,
                AtlasFolderPackService.PackMode,
                Columns: 0,
                Padding: 2,
                // 裁掉透明边：这是图集唯一的价值来源。
                //
                // 立绘归一化画布固定 5282×4500，而表情真正有内容的地方往往只有几百像素 ——
                // 不裁边的话每格仍是整张画布，图集里全是空白，等于把浪费换了个容器。
                //
                // 裁边带来的"位置丢失"由 GALPaperSprite.AtlasRect 补回来：
                // 同步时把「内容框归一化矩形」写进精灵，UI 用它设锚点就能摆回原位，
                // 所以不需要在材质里做遮罩（那是"整张画布一个 quad"才需要的做法）。
                Trim: true,
                MaxSize: AtlasFolderPackService.DefaultMaxSize,
                // 单格上限 2048（质量优先）：裁完透明边之后，再按**内容**等比缩到 2048。
                // 不缩的话，服装这种"内容接近整幅画布"的一组两三格就顶满一页、只能降级回贴图；
                // 表情内容本来就只有几百像素，裁完不会被缩，细节保留。
                MaxCellSize: AtlasCellMaxSize)
            {
                SourceImages = plan.Paths
            },
            configuredPythonPath,
            progress,
            cancellationToken,
            spriteNameForIndex: ordinal => spriteNames.TryGetValue(ordinal - 1, out var name)
                ? name
                : $"{plan.AtlasName}_{ordinal:00}",
            sourceImages: plan.Paths);

        // 帧表只认这一轮写出来的：旧帧表的矩形不能拿来切新图。
        var manifest = AtlasSequenceManifestReader.Read(
            AtlasSequenceManifestReader.GetManifestPath(packed.OutputDirectory, plan.AtlasName),
            packedAt);
        var frames = AtlasSequenceManifestReader.IndexByOrdinal(manifest);
        if (frames.Count != plan.Paths.Count)
        {
            // 少一帧就说明有图没进图集；后续按序号切图会整体错位。
            // 宁可在这里失败，也不要把一份缺格的图集交给同步。
            throw new InvalidOperationException(
                $"图集 {plan.AtlasName} 的帧表有 {frames.Count} 格，合集却有 {plan.Paths.Count} 张图。"
                + $"产物目录：{packed.OutputDirectory}");
        }

        return new CharacterLayerAtlasResult(plan, packed, frames, manifest.Texture);
    }

    /// <summary>
    /// 清掉一份缓存图集里的文件。清不掉只记一条，**不中止** ——
    /// 打包本来就会覆盖同名产物，清不干净最多是留着上一轮的多余页。
    /// </summary>
    public static void ClearCache(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory))
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(cacheDirectory))
            {
                AtomicFileWriter.TryDelete(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AtlasLog.Warn($"图集缓存目录没有清干净：{cacheDirectory}", error);
        }
    }

    /// <summary>在图层列表里找这一张的下标；找不到返回 -1。</summary>
    private static int FindLayerIndex(IReadOnlyList<string> allPaths, string path)
    {
        for (var index = 0; index < allPaths.Count; index++)
        {
            if (FileSystemUtility.PathsExactlyEqual(allPaths[index], path))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// 把备注/组名变成能放进资产名的一段：空白与其它符号折成下划线，
    /// 连续下划线合并，首尾下划线去掉。字母（含中日文）、数字、下划线、连字符保留。
    ///
    /// 和原来 <c>FaceAtlasSyncService</c> 里那份是同一套规则 —— 精灵名要和
    /// 清单、以及以后拆出来的资产名对得上，规则只能有一份。
    /// </summary>
    private static string SanitizeSpriteToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value.Trim())
        {
            var keep = char.IsLetterOrDigit(ch) || ch == '_' || ch == '-';
            if (keep)
            {
                builder.Append(ch);
                continue;
            }

            if (builder.Length > 0 && builder[^1] != '_')
            {
                builder.Append('_');
            }
        }

        while (builder.Length > 0 && builder[^1] == '_')
        {
            builder.Length--;
        }

        return builder.ToString();
    }
}
