using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GalExcleTools.Services.Atlas;

/// <summary>
/// 图集模式下资产落在哪 —— 这套路径只在这里算。
///
/// <para><b>为什么要单拎一个类</b>：清单、导入组、删除组、校验、内嵌 Python 五处
/// 都要拼同样的路径。各拼各的，改一次落点就会有四处漏改。所以路径规则收在这里，
/// 其它地方只调方法。</para>
/// </summary>
internal static class LustrationAtlasPaths
{
    /// <summary>
    /// 某个角色放图集的目录：<c>/Game/AssetMaterial/Lustration_Image/&lt;代号&gt;/Atlas</c>。
    ///
    /// <para>和贴图放在同一个角色目录下，是为了让人在内容浏览器里一眼看到
    /// "这个角色的图集在哪"，而不用去翻别的类目。图集名里带层和组名，
    /// 三类（服装 / 表情 / 装饰）共用这一个目录也不会撞名。</para>
    /// </summary>
    public static string GetAtlasFolder(string characterCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterCode);
        return $"{UnrealSyncPathPolicy.LustrationRoot}/{characterCode}/Atlas";
    }

    /// <summary>
    /// 精灵目录：<c>&lt;角色&gt;/Atlas/Frames</c>。
    ///
    /// <para>精灵单独一层子目录，不和图集贴图挤在一起：一个合集拆出几十只精灵是常态，
    /// 混在一起会把图集 PNG 淹掉。名字沿用 Paper2D 精灵表导入器的 <c>Frames</c>，
    /// 以后真要看官方导入的结果时，结构是对得上的。</para>
    /// </summary>
    public static string GetSpriteFolder(string characterCode)
    {
        return GetAtlasFolder(characterCode) + "/Frames";
    }

    /// <summary>
    /// 图集贴图的对象路径：<c>…/Atlas/&lt;图集名&gt;.&lt;图集名&gt;</c>。
    /// 导入时资产名取文件名（不带扩展名），所以两段同名。
    /// </summary>
    public static string GetAtlasObjectPath(string characterCode, string atlasName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(atlasName);
        return $"{GetAtlasFolder(characterCode)}/{atlasName}.{atlasName}";
    }

    /// <summary>精灵的对象路径：<c>…/Atlas/Frames/&lt;精灵名&gt;.&lt;精灵名&gt;</c>。</summary>
    public static string GetSpriteObjectPath(string characterCode, string spriteName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spriteName);
        return $"{GetSpriteFolder(characterCode)}/{spriteName}.{spriteName}";
    }
}

/// <summary>
/// 一个合集在图集模式下的完整身份：它会被打成哪张图、图放哪、成员拆成哪些精灵。
///
/// <para><b>这里没有打包产物里的矩形</b>：矩形只有真打包之后才知道
/// （见 <see cref="CharacterLayerAtlasResult"/>）。计划、清单、差异、校验这些
/// "只要知道有哪些资产"的地方不该为此先去跑一遍 Pillow —— 所以这个类只描述
/// 身份与落点，要矩形的地方另外拿打包结果。</para>
/// </summary>
internal sealed class LustrationAtlasGroup
{
    /// <summary>
    /// 属于哪个角色（**本体**，不是别名）。打包时要用它去调图集生成器；
    /// 索引本身只用 <see cref="CharacterCode"/> 拼路径。
    /// </summary>
    public required CharacterInfo Character { get; init; }

    /// <summary>这一份图集的计划（成员、成员在图层里的下标）。打包时原样交回去。</summary>
    public required CharacterLayerAtlasPlan Plan { get; init; }

    /// <summary>角色**目录**代号（别名已折成本体代号，见 <c>UnrealSyncService.EffectiveAssetCode</c>）。</summary>
    public required string CharacterCode { get; init; }

    /// <summary>同步缓存目录（打完的 png / json 在这儿）。</summary>
    public required string CacheDirectory { get; init; }

    /// <summary>图集 PNG 的本地路径。导入组直接拿它当源文件。</summary>
    public required string AtlasImagePath { get; init; }

    /// <summary>
    /// 帧表序号（1 起）→ 精灵名。
    ///
    /// <para>序号 = 成员在这份图集里是第几张（打包器按清单顺序编号），
    /// 和 <c>&lt;图集名&gt;_sequence.json</c> 里的 <c>index</c> 是同一个数。
    /// **不是**图层全局下标 —— 那个数字在精灵名里，用来避免跨合集撞名。</para>
    /// </summary>
    public required IReadOnlyDictionary<int, string> SpriteNames { get; init; }

    /// <summary>哪一层：服装 / 表情 / 装饰。</summary>
    public CharacterLayerKind Kind => Plan.Kind;

    /// <summary>图集名，形如 <c>Qi_Cloth_初始</c>。</summary>
    public string AtlasName => Plan.AtlasName;

    /// <summary>成员源图（按图层顺序）。</summary>
    public IReadOnlyList<string> SourcePaths => Plan.Paths;

    /// <summary>图集贴图在 Unreal 里的对象路径。</summary>
    public string AtlasObjectPath => LustrationAtlasPaths.GetAtlasObjectPath(CharacterCode, AtlasName);

    /// <summary>精灵在 Unreal 里的目录。</summary>
    public string SpriteFolderPath => LustrationAtlasPaths.GetSpriteFolder(CharacterCode);

    /// <summary>某个序号的精灵对象路径；序号不在这个合集里时返回 null。</summary>
    public string? GetSpriteObjectPath(int ordinal)
    {
        return SpriteNames.TryGetValue(ordinal, out var name)
            ? LustrationAtlasPaths.GetSpriteObjectPath(CharacterCode, name)
            : null;
    }
}

/// <summary>某一张源图在图集里的身份：属于哪个合集、是第几格、精灵叫什么。</summary>
internal sealed record LustrationAtlasMember(LustrationAtlasGroup Group, int Ordinal, string SpriteName)
{
    /// <summary>这个成员在 Unreal 里对应的资产对象路径（精灵）。</summary>
    public string SpriteObjectPath => LustrationAtlasPaths.GetSpriteObjectPath(Group.CharacterCode, SpriteName);
}

/// <summary>
/// 「源图 → 图集格子」的索引，图集模式的地基。
///
/// <para><b>它解决唯一一个问题</b>：给一张源图，回答"它在 Unreal 里该是个精灵还是贴图、
/// 是哪个精灵"。清单要靠它把数组元素从贴图换成精灵，导入组要靠它把成员图从
/// 单张导入里剔掉，删除组要靠它知道哪些精灵已经过期。</para>
///
/// <para><b>为什么按源文件全路径查</b>：立绘数组本来就是按图层文件的顺序排的，
/// 索引只做"同一个文件"的翻译，不重排、不推断。这样数组下标天然不会错位 ——
/// 精灵名里带图层全局下标（DN01/FC03）是为了跨合集不撞名，而"第几张"这件事只用于
/// 和帧表对齐，两者不要混。</para>
/// </summary>
internal sealed class LustrationAtlasIndex
{
    private readonly Dictionary<string, LustrationAtlasMember> _membersBySourcePath;

    private LustrationAtlasIndex(
        IReadOnlyList<LustrationAtlasGroup> groups,
        Dictionary<string, LustrationAtlasMember> membersBySourcePath)
    {
        Groups = groups;
        _membersBySourcePath = membersBySourcePath;
    }

    /// <summary>空索引。纯图片模式用它，省得每处都判 null。</summary>
    public static LustrationAtlasIndex Empty { get; } = new([], new Dictionary<string, LustrationAtlasMember>(StringComparer.OrdinalIgnoreCase));

    /// <summary>所有合集，顺序与构建时一致（角色顺序 → 层顺序 → 合集顺序）。</summary>
    public IReadOnlyList<LustrationAtlasGroup> Groups { get; }

    public bool IsEmpty => Groups.Count == 0;

    /// <summary>这张源图是不是某个合集的成员（是的话，图集模式下它不该再按单张导入）。</summary>
    public bool IsAtlasSource(string sourcePath)
    {
        return !string.IsNullOrWhiteSpace(sourcePath) && _membersBySourcePath.ContainsKey(NormalizePath(sourcePath));
    }

    /// <summary>查这张源图对应的图集格子。</summary>
    public bool TryGetMember(string sourcePath, out LustrationAtlasMember member)
    {
        if (!string.IsNullOrWhiteSpace(sourcePath) &&
            _membersBySourcePath.TryGetValue(NormalizePath(sourcePath), out var found))
        {
            member = found;
            return true;
        }

        member = null!;
        return false;
    }

    /// <summary>
    /// 某个源图在 Unreal 里的资产对象路径。
    ///
    /// <para>合集的成员 → 精灵；其余 → 贴图（沿用 <c>BuildAssetObjectPath</c> 的命名规则：
    /// 资产名 = 文件名去扩展名并归一化）。两种形态共用这一个入口，
    /// 调用方不需要知道自己在哪种模式下。</para>
    /// </summary>
    public string BuildAssetObjectPath(string sourcePath, string textureDestinationPath)
    {
        return TryGetMember(sourcePath, out var member)
            ? member.SpriteObjectPath
            : UnrealSyncService.BuildAssetObjectPath(textureDestinationPath, sourcePath);
    }

    /// <summary>所有图集贴图的对象路径。删除组与校验都要它。</summary>
    public IReadOnlyList<string> GetAtlasObjectPaths()
    {
        return Groups
            .Select(group => group.AtlasObjectPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>所有精灵的对象路径。删除组与校验都要它。</summary>
    public IReadOnlyList<string> GetSpriteObjectPaths()
    {
        // 每个合集可能属于不同角色，所以代号必须**按组合**取，
        // 不能拿 Groups[0] 的代号套全表 —— 那样多角色时路径会指到第一个角色目录下。
        return Groups
            .SelectMany(group => group.SpriteNames.Select(pair =>
                LustrationAtlasPaths.GetSpriteObjectPath(group.CharacterCode, pair.Value)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 路径归一化成查表用的键。
    ///
    /// 用 <see cref="Path.GetFullPath(string)"/> 而不是原样字符串：同一张图在
    /// 图层列表、清单、缓存里可能是相对/绝对两种写法。万一路径非法（比如含非法字符），
    /// 退回原串 —— 查不到就是"不是图集成员"，按普通贴图走，不会炸。
    /// </summary>
    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    /// <summary>构建用：把成员塞进索引（同一个源图出现在两个合集里直接报错）。</summary>
    internal static LustrationAtlasIndex Build(
        IReadOnlyList<LustrationAtlasGroup> groups,
        IEnumerable<(string SourcePath, LustrationAtlasMember Member)> members)
    {
        var membersBySourcePath = new Dictionary<string, LustrationAtlasMember>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sourcePath, member) in members)
        {
            var key = NormalizePath(sourcePath);
            if (membersBySourcePath.TryGetValue(key, out var existing))
            {
                // 同一张图进了两个合集：这是分组逻辑出了错，不能"后一个覆盖前一个"糊过去。
                // 覆盖的结果是其中一张图永远显示另一张，而且没有任何提示。
                throw new InvalidOperationException(
                    $"源图同时属于两个图集：「{existing.Group.AtlasName}」与「{member.Group.AtlasName}」（{sourcePath}）。");
            }

            membersBySourcePath[key] = member;
        }

        return new LustrationAtlasIndex(groups, membersBySourcePath);
    }
}

/// <summary>
/// 从"角色 + 图层分组"生成图集索引 —— 只读磁盘上的分组结果，**不打包**。
///
/// <para><b>为什么不打包也能建索引</b>：图集名、精灵名、落点都由分组和文件名算出来，
/// 只有"哪一格在图上的什么位置"需要真打包。而位置只影响 Python 建精灵那一步，
/// 不影响清单要不要变、删哪些资产。把打包从计划里分出去，进页面、看差异这些
/// 只读操作就不用等 Pillow 了。</para>
/// </summary>
internal static class LustrationAtlasIndexBuilder
{
    /// <summary>图集模式照顾的三层。演出特效（Vfx）是材质，不进图集。</summary>
    private static readonly CharacterLayerKind[] AtlasKinds =
    [
        CharacterLayerKind.Cloth,
        CharacterLayerKind.Face,
        CharacterLayerKind.Adorn
    ];

    /// <summary>
    /// 给这批角色建索引。
    ///
    /// <para><b>只收本体角色</b>（<see cref="StoryCharacterAvailabilityService.ForAssetScan"/>）：
    /// 别名和本体共用同一批图层文件，给别名也建一份索引就会拿同一张源图打出
    /// 第二张同名图集、并在"同一个源图属于两个图集"那条检查上炸掉。
    /// 别名行的贴图引用照旧走 <c>EffectiveAssetCode</c> 指到本体目录，
    /// 所以它取到的就是本体那套精灵。</para>
    /// </summary>
    /// <param name="characters">全量角色（含别名，内部会剔掉）。</param>
    /// <param name="excludedAtlasNames">
    /// 这一次**不参与图集**的合集名（已经判断为装不进一页的那些）。
    /// 被排除的合集，成员会退回成普通贴图 —— 图集是优化，不该让整次同步卡住。
    /// </param>
    public static LustrationAtlasIndex Build(
        IReadOnlyList<CharacterInfo> characters,
        IReadOnlySet<string>? excludedAtlasNames = null)
    {
        ArgumentNullException.ThrowIfNull(characters);

        var groups = new List<LustrationAtlasGroup>();
        var members = new List<(string SourcePath, LustrationAtlasMember Member)>();

        foreach (var character in StoryCharacterAvailabilityService.ForAssetScan(characters))
        {
            var characterCode = UnrealSyncService.EffectiveAssetCode(character);
            foreach (var kind in AtlasKinds)
            {
                foreach (var plan in CharacterLayerAtlasService.BuildPlans(character, kind))
                {
                    if (plan.Paths.Count == 0)
                    {
                        continue;
                    }

                    if (excludedAtlasNames is not null && excludedAtlasNames.Contains(plan.AtlasName))
                    {
                        continue;
                    }

                    // 精灵名里的数字是**图层全局下标**（DN01/FC03），这样两份合集
                    // 拆出来的精灵不会同名；但帧表里的「序号」用的是**合集内顺序**：
                    // 清单是 BuildManifestJson 写的，那里 `index = position + 1`
                    // （和零境 AtlasManifestWriter 一样，把序号写死，不靠打包器补），
                    // 所以 _sequence.json 的编号 = 成员在这份图集里的第几张。
                    // 两者必须分开：
                    //   · 键 = 帧表序号 = 成员在这份图集里的第几张（1 起）；
                    //   · 值 = 精灵名（里面已经带了全局下标，保证跨合集不撞名）。
                    // 拿全局下标当键的话，成员在图层里不连续时（0 和 2 同组）
                    // 第 2 张就会查不到名字，整份图集的精灵全部错位。
                    var spriteNames = CharacterLayerAtlasService.BuildSpriteNames(character, plan);
                    var spriteNamesByOrdinal = new Dictionary<int, string>(plan.Paths.Count);
                    for (var position = 0; position < plan.Paths.Count; position++)
                    {
                        spriteNamesByOrdinal[position + 1] = spriteNames[position];
                    }

                    var cacheDirectory = CharacterLayerAtlasService.ResolveOutputDirectory(
                        character,
                        plan,
                        AtlasDestination.Cache);

                    var group = new LustrationAtlasGroup
                    {
                        Character = character,
                        Plan = plan,
                        CharacterCode = characterCode,
                        CacheDirectory = cacheDirectory,
                        AtlasImagePath = Path.Combine(cacheDirectory, plan.AtlasName + ".png"),
                        SpriteNames = spriteNamesByOrdinal
                    };
                    groups.Add(group);

                    for (var position = 0; position < plan.Paths.Count; position++)
                    {
                        var ordinal = position + 1;
                        var spriteName = spriteNames[position];
                        members.Add((plan.Paths[position], new LustrationAtlasMember(group, ordinal, spriteName)));
                    }
                }
            }
        }

        return LustrationAtlasIndex.Build(groups, members);
    }
}
