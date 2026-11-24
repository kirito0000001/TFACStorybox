using System;
using System.Collections.Generic;

namespace GalExcleTools.Services;

/// <summary>
/// 剧情行的**数据归一**规则（打开章节、粘贴、保存当前句时都会用到）。
///
/// 收进来的理由：这两条都不是"界面怎么显示"，而是"这一格该写什么"——
/// 角色列存英文代号、分层列只在角色还认得出来的时候才算数。
/// 放在窗口分部里时，要验证它们得先把整个编辑器跑起来；搬进 Service 之后
/// 传一个"按名字查角色"的委托就能单独跑。
/// </summary>
internal static class StoryRowNormalizationService
{
    /// <summary>
    /// 把 <c>TalkChar</c> / <c>Chara1~5</c> 里"用户填的中文名 / 大小写不对的代号"
    /// 归一成角色的英文代号（CSV 和引擎那边只认代号）。
    ///
    /// <paramref name="resolveCharacter"/> 为 <c>null</c> = 当前没有绑定素材库，
    /// 什么都认不出来，直接返回 false（不猜、不改）。
    /// </summary>
    /// <returns>是否改动了任何一格。</returns>
    public static bool NormalizeCharacterCodes(
        IReadOnlyList<StoryRow> rows,
        Func<string, CharacterInfo?>? resolveCharacter)
    {
        if (resolveCharacter is null)
        {
            return false;
        }

        var changed = false;
        foreach (var row in rows)
        {
            var talkCharacter = resolveCharacter(row.Get("TalkChar"));
            if (talkCharacter is not null &&
                !string.Equals(row.Get("TalkChar"), talkCharacter.Code, StringComparison.OrdinalIgnoreCase))
            {
                row.Set("TalkChar", talkCharacter.Code);
                changed = true;
            }

            for (var slotIndex = 1; slotIndex <= 5; slotIndex++)
            {
                var column = $"Chara{slotIndex}";
                var value = row.Get(column);
                var character = resolveCharacter(value);
                if (character is not null &&
                    !string.Equals(value, character.Code, StringComparison.OrdinalIgnoreCase))
                {
                    row.Set(column, character.Code);
                    changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// 清掉"角色已经不在了"的立绘分层（服装 / 表情 / 装饰 / 滤镜索引）。
    ///
    /// 什么时候算"不在了"：
    /// - 角色列是空的（这一位没角色，分层留着没意义）；
    /// - 角色列里是中文（那种是残留的名字，引擎侧认不出来）；
    /// - 有素材库、但按名字查不到这个角色（角色被删了或改代号了）。
    ///
    /// ⚠️ **没有素材库时，认不出的名字不清** —— 那不是"角色不存在"，
    /// 而是"这会儿没法判断"，删掉就是丢用户数据（和 <see cref="NormalizeCharacterCodes"/> 一个口径）。
    /// </summary>
    /// <returns>是否清掉了任何一列。</returns>
    public static bool NormalizeDetachedCharacterLayers(
        StoryRow row,
        Func<string, CharacterInfo?>? resolveCharacter)
    {
        var changed = false;
        for (var slotIndex = 0; slotIndex <= 5; slotIndex++)
        {
            var characterValue = row.Get(StoryCharacterSlotService.GetCharacterColumn(slotIndex));
            var trimmed = characterValue.Trim();
            var detached =
                string.IsNullOrWhiteSpace(trimmed) ||
                StoryCharacterSlotService.ContainsCjk(trimmed) ||
                (resolveCharacter is not null && resolveCharacter(trimmed) is null);
            if (!detached)
            {
                continue;
            }

            changed |= StoryCharacterSlotService.ResetLayerColumnsIfNeeded(row, slotIndex);
        }

        return changed;
    }
}
