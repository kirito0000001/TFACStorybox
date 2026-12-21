using System;
using System.Collections.Generic;
using System.Linq;

namespace GalExcleTools.Services;

/// <summary>
/// 剧情编辑器里「这个角色现在能用哪些素材」的唯一判定。
///
/// <para><b>为什么需要它</b>：别名角色（<see cref="CharacterInfo.IsLinked"/>）自己的目录里
/// 只有一个 <c>character.json</c>，图层全在被绑定的那个角色下。剧情编辑器要在三个地方
/// 用到"能不能用"这件事，而这三处的后果完全不同、以前也各写各的：</para>
/// <list type="number">
/// <item><b>预览 / 读图层</b>：一定要能读，而且是读本体那份 —— 这靠
/// <see cref="CharacterLayerAssetService.GetCharacterFolderPath"/> 用
/// <c>ResolvedAssetPath</c> 已经自动成立。</item>
/// <item><b>「换角色 / 换图层」的候选列表</b>：别名必须<b>一起列出来</b>。
/// 表格里 <c>TalkChar</c> 存的是代号，`绮` 和 `绮-twilight` 是两个不同的值、
/// 各自匹配自己的角色记录 —— 这正是别名的意义（同一个人的两种称呼）</item>
/// <item><b>连续更换 / 素材索引</b>：别名和本体指向同一批文件，
/// <b>不能为别名再算一遍</b>，否则同一张图被统计两次、同一批文件被导入两个 Unreal 路径。</item>
/// </list>
///
/// <para>前两条要"看见别名"，第三条要"看不见别名"。这里把两种口径分开成两个方法，
/// 名字直说用途，免得调用方自己猜该不该过滤 <c>IsLinked</c>。</para>
/// </summary>
internal static class StoryCharacterAvailabilityService
{
    /// <summary>
    /// 给**选择类**界面用的角色列表：本体和别名都在，保持传入的顺序（调用方按文件夹/名字排过）。
    ///
    /// <para>用于：剧情编辑器换角色、说话人弹窗、AI 填充的说话人白名单、
    /// 章节包校验的"这个代号存不存在"。</para>
    /// </summary>
    public static List<CharacterInfo> ForSelection(IReadOnlyList<CharacterInfo> characters)
    {
        return characters is null ? [] : characters.ToList();
    }

    /// <summary>
    /// 给**按文件干活**的地方用的角色列表：别名全部剔除，只留本体。
    ///
    /// <para>用于"有哪些目录里真的有图层"这类问题 —— 别名目录里只有一个
    /// <c>character.json</c>，不剔就会把同一批文件数两遍
    /// （立绘预览图导入清单、缺预览清单、图层导入文件清单）。</para>
    ///
    /// <para>⚠️ <b>别拿它去算立绘信息表 / 同步计划的人物列表</b>：别名在那两个地方
    /// <b>必须存在</b>，因为它要有自己的数据行（游戏里 <c>TalkChar = QiTwilight</c> 要查得到），
    /// 只是行里的贴图引用要指向本体目录。那件事由
    /// <c>UnrealSyncService.EffectiveAssetCode</c> 负责（行用别名 Code、目录用本体 Code）。</para>
    ///
    /// <para>顺序保持传入顺序。这个方法是<b>幂等</b>的：已经过滤过的列表再传进来没有副作用。</para>
    /// </summary>
    public static List<CharacterInfo> ForAssetScan(IReadOnlyList<CharacterInfo> characters)
    {
        if (characters is null)
        {
            return [];
        }

        // 没有别名时直接原样返回（多数素材库都没有别名，这条省掉一次 LINQ 分配）。
        if (!characters.Any(character => character.IsLinked))
        {
            return characters as List<CharacterInfo> ?? characters.ToList();
        }

        return characters.Where(character => !character.IsLinked).ToList();
    }

    /// <summary>
    /// 一次性列出所有"绑定失效"的别名，给同步前校验 / 状态条这类**批量提示**用。
    ///
    /// <para>提示语复用 <see cref="DescribeBrokenLink"/> —— 界面、编辑器、同步台看到的
    /// 应该是同一句话，别在调用方再拼一套。正常角色和绑定正常的别名不会出现在结果里。</para>
    /// </summary>
    /// <param name="characters">要检查的角色列表（通常来自 <see cref="ForSelection"/>）。</param>
    /// <param name="resolveByCode">按代号查角色；找不到返回 null。</param>
    public static List<string> DescribeBrokenLinks(
        IReadOnlyList<CharacterInfo> characters,
        Func<string, CharacterInfo?>? resolveByCode)
    {
        var result = new List<string>();
        if (characters is null)
        {
            return result;
        }

        foreach (var character in characters)
        {
            var message = DescribeBrokenLink(character, resolveByCode);
            if (!string.IsNullOrWhiteSpace(message))
            {
                result.Add(message);
            }
        }

        return result;
    }

    /// <summary>
    /// 这一位（0 = 说话人，1~5 = 立绘位）现在读不读得到图层。
    ///
    /// <para>和"能不能编辑"是两件事：别名<b>能读</b>（共用本体的图层）、
    /// <b>不能编辑</b>（只读，见 <c>IsCharacterLayerAssetEditable</c>）。
    /// 剧情编辑器只关心读，所以这里判的是"目录里有没有图"，不判 IsLinked。</para>
    /// </summary>
    /// <param name="row">要判的那一行。</param>
    /// <param name="slotIndex">0 = 说话人，1~5 = 立绘位。</param>
    /// <param name="resolveCharacter">按代号/名字查角色；没有素材库时传 <c>null</c>（一律判为"读不到"）。</param>
    public static bool HasUsableLayerAssets(
        StoryRow row,
        int slotIndex,
        Func<string, CharacterInfo?>? resolveCharacter)
    {
        if (resolveCharacter is null)
        {
            return false;
        }

        var character = resolveCharacter(row.Get(StoryCharacterSlotService.GetCharacterColumn(slotIndex)));
        if (character is null)
        {
            return false;
        }

        // 只看服装层：一个角色连服装都没有，其它层有也没意义（预览就是空的）。
        return CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Cloth).Count > 0;
    }

    /// <summary>
    /// 别名**绑不上**了：绑定目标被删掉，或旧数据里的代号没同步。
    ///
    /// <para>这种情况要能说清楚，否则用户只看到"这个角色突然没图了"。
    /// <c>ResolveCharacterLinks</c> 的现有策略是"找不到就当没绑定"（<b>不清 LinkedToCode</b>），
    /// 好处是数据不丢、把主角色找回来就能自动恢复；代价是界面上看起来和独立空角色一样。
    /// 这个方法就是用来补上"说清楚"这一半的。</para>
    /// </summary>
    /// <param name="character">要判的角色（通常已经从 <see cref="ForSelection"/> 里拿到）。</param>
    /// <param name="resolveByCode">按代号查角色；找不到返回 null。</param>
    /// <returns>绑不上时返回那条提示语；正常角色（含绑定正常的别名）返回 <c>null</c>。</returns>
    public static string? DescribeBrokenLink(
        CharacterInfo character,
        Func<string, CharacterInfo?>? resolveByCode)
    {
        // 没记绑定代号 = 独立角色，没这回事。
        // 注意读的是 LinkedToCode 而不是 IsLinked：坏绑定的特征正是
        // "LinkedToCode 有值，但 AssetPath 没解析出来（IsLinked 仍为 true）" ——
        // IsLinked 判的是"记录了绑定"，不是"绑定成功"。
        if (string.IsNullOrWhiteSpace(character.LinkedToCode))
        {
            return null;
        }

        var target = resolveByCode?.Invoke(character.LinkedToCode);
        if (target is not null)
        {
            // 绑定还在，只是没解析出路径（理论上不该发生）。仍然提示，但说清楚是解析问题。
            return string.IsNullOrWhiteSpace(character.AssetPath)
                ? $"别名“{character.Name}（{character.Code}）”绑定的“{character.LinkedToCode}”存在，但素材目录没解析出来。"
                : null;
        }

        return $"别名“{character.Name}（{character.Code}）”绑定的角色“{character.LinkedToCode}”已经不在了，素材全部为空。"
             + "把它改绑到一个现存角色，或者改成独立角色。";
    }
}
