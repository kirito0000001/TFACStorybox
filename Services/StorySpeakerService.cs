using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GalExcleTools.Services;

/// <summary>
/// 说话人（剧情表的 <c>TalkChar</c> 列）的全部规则。
///
/// <para><b>为什么单独有这一个文件</b>：说话人原来是"散着写的"，同一件事有好几份口径，
/// 而且已经各有各的毛病 ——</para>
/// <list type="number">
/// <item>
/// <b>键怎么算，两套。</b> 文本语音页的 <c>ToSpeakerKey</c> 做 NFKC 归一（全角 → 半角）+
/// 折叠空白，剧情编辑器查角色走 <see cref="CharacterWorkspaceService.ResolveCharacter"/>
/// （只 trim + 忽略大小写）。于是同一个「？」的全角写法在语音页能合并、在编辑器里被当成两个人。
/// 现在只有 <see cref="NormalizeKey"/> 一份。
/// </item>
/// <item>
/// <b>换人之后那四列图层怎么办，三套。</b> 弹窗换说话人不清图层、
/// 预览区 Ctrl+←/→ 清、右键「角色 → 连续更换」也清。弹窗那条会留下上一个角色的
/// 服装 / 表情 / 装饰 / 滤镜号 —— 新角色上这些号要么越界（
/// <see cref="CharacterLayerAssetService.GetStoryLayerPath"/> 返回 null，立绘直接不显示），
/// 要么被兼容性检查滤掉，表现就是"换个说话人，立绘少了半截"。
/// 判定收在 <see cref="ClassifyIntent"/> + <see cref="CreateWritePlan"/>。
/// </item>
/// <item>
/// <b>候选从哪来，太窄。</b> 原来的列表只扫"本章已经出现过的名字"，素材库里还没出场的角色
/// 永远搜不到，只能凭记忆手打。现在 <see cref="BuildCandidates"/> 把素材库整份并进来
/// （没用过的排在后面、计数记 0）。
/// </item>
/// </list>
///
/// <para><b>分工</b>：本文件只认"数据该怎么算"，不碰界面也不碰撤销栈；
/// 窗口那边（<c>MainWindow.Story.TextEditing.cs</c>）负责取数据、弹窗、拍撤销快照、落盘。
/// 想知道"换个说话人会发生什么"，看这个文件就够了。</para>
/// </summary>
internal static class StorySpeakerService
{
    /// <summary>
    /// 说话人的**归一化键**：NFKC 归一（全角 → 半角）+ 去首尾空白 + 折叠内部空白。
    ///
    /// <para>归一的目的只有一个：<b>同一种写法的不同形式要合并</b>。同一章里同时存在
    /// `？`(U+FF1F) 和 `?`(U+003F)，不归一列表里会出现两个长得一模一样的「？」，谁也分不清。</para>
    ///
    /// <para>⚠️ 但 `?` 和 `???` 是<b>两个不同的角色</b>（用户明确说过），所以只归一化，
    /// <b>不做"纯标点合并"</b> —— 那会把人家两个角色并成一个。</para>
    ///
    /// <para><b>性能</b>：这条在"按行算键"的地方会跑几百上千次（筛选、竖线、候选聚合），
    /// 所以正则实例挂在静态字段上（<see cref="Regex.Replace(string, string, string)"/> 那种
    /// 字符串重载每次调用都会重新解析一遍模式）。</para>
    /// </summary>
    public static string NormalizeKey(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        text = text.Normalize(NormalizationForm.FormKC);
        return WhitespaceRunRegex.Replace(text, " ").Trim();
    }

    /// <summary>连续空白（含全角空格，NFKC 之后已经变成普通空格）。缓存实例，见 <see cref="NormalizeKey"/>。</summary>
    private static readonly Regex WhitespaceRunRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// 把用户选/写下的名字翻成**要落进 CSV 的值**：能对上角色就是英文代号，否则原样保留。
    ///
    /// <para>留空 = 旁白（空串）。查不到的角色名<b>不报错也不改</b> —— 那是用户有意写的
    /// 临时名字（`？`、`店员`），引擎侧不需要角色卡，只要后面四列图层是空的就行。</para>
    /// </summary>
    public static string ResolveStorageValue(
        string? chosenName,
        Func<string, CharacterInfo?>? resolveCharacter)
    {
        var trimmed = (chosenName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var character = resolveCharacter?.Invoke(trimmed);
        return character is null ? trimmed : character.Code;
    }

    /// <summary>
    /// 这一次"改说话人"到底是哪一种，决定要不要动那四列图层。
    /// </summary>
    /// <param name="previousValue">这一行现在的 <c>TalkChar</c>。</param>
    /// <param name="chosenValue">用户选 / 写下的新值（显示名或代号都行）。</param>
    /// <param name="resolveCharacter">按显示名 / 代号查角色；没有素材库时传 <c>null</c>。</param>
    public static StorySpeakerIntent ClassifyIntent(
        string? previousValue,
        string? chosenValue,
        Func<string, CharacterInfo?>? resolveCharacter)
    {
        var previousKey = NormalizeKey(previousValue);
        var chosenKey = NormalizeKey(chosenValue);
        if (string.Equals(previousKey, chosenKey, StringComparison.OrdinalIgnoreCase))
        {
            // 同一个键 = 同一个说话人（只可能差在全角/半角或大小写）。
            return StorySpeakerIntent.None;
        }

        // ⚠️ 查角色要用**原值**，不能用归一化后的键 ——
        // NormalizeKey 做的是 NFKC，中文名原样传进去才查得到角色卡。
        // （键只用来判"是不是同一个"，不拿来查表。）
        var previousCharacter = resolveCharacter?.Invoke(previousValue?.Trim() ?? string.Empty);
        if (previousCharacter is null)
        {
            // 原来没有角色（旁白）或原来就是自定义名字 —— 那四列图层本来就不该有值，
            // 顺手清一遍既无害又省得留下脏数据。
            return StorySpeakerIntent.ReplaceSlot;
        }

        var chosenCharacter = resolveCharacter?.Invoke(chosenValue?.Trim() ?? string.Empty);
        if (chosenCharacter is not null &&
            string.Equals(previousCharacter.Code, chosenCharacter.Code, StringComparison.OrdinalIgnoreCase))
        {
            // 换了个写法，但仍然是同一个角色（中文名 ↔ 代号）→ 图层全都还有效，别清。
            return StorySpeakerIntent.SetNameOnly;
        }

        // 换成另一个角色 / 换成一个自定义名字：旧角色的服装号对新角色没意义。
        return StorySpeakerIntent.ReplaceSlot;
    }

    /// <summary>
    /// 把"改说话人"这件事算成一份可执行计划：写什么值、要不要清那四列图层。
    ///
    /// <para>窗口那边照着 <see cref="StorySpeakerWritePlan"/> 执行即可，不需要再判一次 ——
    /// 判定散成两份的话，迟早一边清图层一边不清（这正是重构前的样子）。</para>
    /// </summary>
    public static StorySpeakerWritePlan CreateWritePlan(
        string? previousValue,
        string? chosenValue,
        Func<string, CharacterInfo?>? resolveCharacter)
    {
        var intent = ClassifyIntent(previousValue, chosenValue, resolveCharacter);
        if (intent == StorySpeakerIntent.None)
        {
            // 没变化：把**原来那一行的值**原样带回去，调用方据此直接 return。
            // 这里刻意不用 NormalizeKey —— 那是"用来比对"的键（会做 NFKC），
            // 拿它当写入值会把表里的原写法悄悄改掉。
            return new StorySpeakerWritePlan(intent, (previousValue ?? string.Empty).Trim(), false);
        }

        return new StorySpeakerWritePlan(
            intent,
            ResolveStorageValue(chosenValue, resolveCharacter),
            intent == StorySpeakerIntent.ReplaceSlot);
    }

    /// <summary>
    /// 「本句 → 说话人」分区要显示的三段文字（2026-12-04）。
    ///
    /// <para>为什么单独一个方法：这一行要同时说清"是谁 / 是什么身份 / 为什么没图"，
    /// 而这三件事的判据分散在角色解析、别名绑定、旁白语义里。
    /// 收在这里，窗口那边只负责把三个字符串贴上去。</para>
    /// </summary>
    /// <param name="storedValue">这一行 <c>TalkChar</c> 里真正存的值（代号或自定义名字）。</param>
    /// <param name="resolveCharacter">按显示名 / 代号查角色；没有素材库时传 <c>null</c>。</param>
    /// <param name="describeBrokenLink">别名绑不上时的说明；正常角色传 <c>null</c> 或返回 <c>null</c>。</param>
    public static StorySpeakerDisplay Describe(
        string? storedValue,
        Func<string, CharacterInfo?>? resolveCharacter,
        Func<CharacterInfo, string?>? describeBrokenLink = null)
    {
        var trimmed = (storedValue ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            // 空 = 旁白。这是项目里的既有语义（CSV 空串 = 旁白），不是"没填"。
            return new StorySpeakerDisplay("（旁白）", "旁白", "这一句没有说话人，按旁白处理。");
        }

        var character = resolveCharacter?.Invoke(trimmed);
        if (character is null)
        {
            // 素材库里没有的名字：用户有意写的临时角色（`？`、`店员`）。
            // 不报错 —— 只要那四列图层是空的，引擎侧就按注释处理。
            return new StorySpeakerDisplay(trimmed, "自定义", "素材库里没有这个角色，按自定义名字使用。");
        }

        var displayName = string.IsNullOrWhiteSpace(character.Name) ? character.Code : character.Name;
        var tip = $"代号：{character.Code}";

        // 别名：说清楚共用谁的素材 —— 否则用户会奇怪"为什么这个角色改不了图层"。
        if (!string.IsNullOrWhiteSpace(character.LinkedToCode))
        {
            tip += $"\n别名：素材共用 {character.LinkedToCode}（只读）";
        }

        // 别名绑不上（主角色被删 / 改代号）：必须显式说出来，不然就是"莫名其妙没图"。
        var broken = describeBrokenLink?.Invoke(character);
        if (!string.IsNullOrWhiteSpace(broken))
        {
            tip += $"\n⚠ {broken}";
        }

        // 右侧小字：这是个身份标记，不是数量。旁白/自定义已经在上面分支处理过了。
        var badge = string.IsNullOrWhiteSpace(character.LinkedToCode) ? "角色" : "别名";
        return new StorySpeakerDisplay(displayName, badge, tip);
    }

    /// <summary>
    /// 说话人小卡的取景：**按角色体型算出「一个头」在画布上的位置**（2026-12-04）。
    ///
    /// <para><b>为什么不能写死一个锚点</b>：说话人卡是 9 倍放大，可见高度只有画布高度的
    /// 1/9 ≈ 0.111 —— 差不多正好一个头。而不同体型的头在画布上是不同高度：</para>
    /// <list type="bullet">
    /// <item>青少年：头顶 1050 / 4500 = 0.233</item>
    /// <item>小学生：头顶 1600 / 4500 = 0.356</item>
    /// </list>
    /// <para>写死 0.23 的锚点，小学生体型的人就只剩脖子以下 —— 脸全在画面上方之外。</para>
    ///
    /// <para><b>算法（方案 C）</b>：体型预设里已经记了头顶、脚底和头身数，
    /// 头高 = (脚底 - 头顶) / 头身数，把锚点放在头的中心即可，不用手维护五组数字。</para>
    /// </summary>
    /// <param name="presetId">角色记的体型预设 id；为空或认不出时用默认体型。</param>
    /// <param name="canvasHeight">画布高度（<see cref="PortraitCanvasSpec.Height"/>）。</param>
    /// <returns>
    /// <c>AnchorY</c> = RenderTransformOrigin.Y；<c>Scale</c> = 该把这个头的放大倍数。
    /// </returns>
    public static StorySpeakerHeadFraming GetHeadFraming(string? presetId, int canvasHeight)
    {
        var preset = PortraitCanvasGuidePresets.Find(presetId);
        var bodyHeight = preset.FootBottom - preset.HeadTop;
        // 头身数兜底成 6.5：真读坏了也不至于算出负数 / 无穷大。
        var headCount = preset.HeadCount > 0 ? preset.HeadCount : 6.5;
        var headHeight = bodyHeight / headCount;

        if (canvasHeight <= 0 || headHeight <= 0)
        {
            // 折回旧值，别让脏数据把预览搞成空白。
            return new StorySpeakerHeadFraming(0.29, 9.0);
        }

        var headTop = preset.HeadTop / (double)canvasHeight;
        var headFraction = headHeight / canvasHeight;

        // ① 系数：让"一个头 × Headroom"正好填满一屏。
        //    可见高度 = 1/scale → scale = 1 / (头高占比 × 余量)。
        const double Headroom = 1.15;
        var scale = 1 / (headFraction * Headroom);

        // ② 锚点：**把头顶对齐到画面顶端**，不是以头中心为准。
        //    解 y - y/scale = headTop → y = headTop × scale / (scale - 1)。
        //    （以头中心为锚点会让头顶永远差一点露不进来 —— 2026-12-04 试过。）
        var anchorY = scale > 1.001
            ? headTop * scale / (scale - 1)
            : headTop;

        return new StorySpeakerHeadFraming(anchorY, scale);
    }

    /// <summary>
    /// 这一行 <c>TalkChar</c> 里出现过的说话人原始写法（按行序，含重复，空行已剔除）。
    /// </summary>
    public static List<string> CollectUsedNames(IEnumerable<StoryRow> rows)
    {
        return rows
            .Select(row => row.Get("TalkChar").Trim())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
    }

    /// <summary>
    /// 弹窗里的候选列表。
    ///
    /// <para><b>排序口径</b>：本章用得多的排前面（<see cref="StorySpeakerCandidate.UsageCount"/> 降序），
    /// 次数一样时按本章首次出现的行号；素材库里还没出场的角色排在最后、计数记 0。
    /// 这样"常搭戏的那几个"永远在最上面，翻角色也不用往下滚。</para>
    ///
    /// <para><b>去重口径</b>：按 <see cref="NormalizeKey"/> 的键去重 ——
    /// 同一个角色在表里既写成中文名又写成代号时只留一条（值统一成代号）。</para>
    /// </summary>
    /// <param name="usedNames">本章出现过的原始值（<see cref="CollectUsedNames"/> 的产出）。</param>
    /// <param name="resolveCharacter">按显示名 / 代号查角色；没有素材库时传 <c>null</c>。</param>
    /// <param name="libraryCharacters">
    /// 素材库里的全部角色（用来补上"本章还没用过"的那些）；没有素材库时传空集合。
    /// </param>
    public static List<StorySpeakerCandidate> BuildCandidates(
        IEnumerable<string> usedNames,
        Func<string, CharacterInfo?>? resolveCharacter,
        IReadOnlyList<CharacterInfo>? libraryCharacters)
    {
        var candidates = new List<StorySpeakerCandidate>();
        var addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ── 第一轮：本章用过的名字 ──────────────────────────────────────────
        // 先按键聚合成 (次数, 首次出现位置, 第一次出现的原始写法)。
        // 原始写法的用处：同名不同写法时，用它去查角色（中文名只有按原样才查得到）。
        var usage = new Dictionary<string, (int Count, int FirstIndex, string Raw)>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        foreach (var raw in usedNames)
        {
            var trimmed = (raw ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var key = NormalizeKey(trimmed);
            if (key.Length == 0)
            {
                continue;
            }

            usage[key] = usage.TryGetValue(key, out var existing)
                ? (existing.Count + 1, existing.FirstIndex, existing.Raw)
                : (1, position, trimmed);
            position++;
        }

        foreach (var key in usage
                     .OrderByDescending(pair => pair.Value.Count)
                     .ThenBy(pair => pair.Value.FirstIndex)
                     .Select(pair => pair.Key))
        {
            var entry = usage[key];
            var character = resolveCharacter?.Invoke(entry.Raw);
            var value = character is null ? entry.Raw : character.Code;
            if (!addedKeys.Add(NormalizeKey(value)))
            {
                continue;
            }

            candidates.Add(new StorySpeakerCandidate(
                value,
                // 显示名优先用角色的中文名；认不出来的（`？`、`店员`）原样显示。
                character is null ? entry.Raw : character.Name,
                // 副行写代号；自定义名字没有代号，写 nullptr 提示"这不是素材库里的角色"。
                character?.Code ?? "nullptr",
                entry.Count));
        }

        // ── 第二轮：素材库里剩下的角色（本章还没用过）────────────────────────
        if (libraryCharacters is not null)
        {
            foreach (var character in libraryCharacters)
            {
                if (string.IsNullOrWhiteSpace(character.Code))
                {
                    continue;
                }

                if (!addedKeys.Add(NormalizeKey(character.Code)))
                {
                    continue;
                }

                candidates.Add(new StorySpeakerCandidate(
                    character.Code,
                    string.IsNullOrWhiteSpace(character.Name) ? character.Code : character.Name,
                    character.Code,
                    // 0 = 本章还没说过话，排在用过的人后面。
                    0));
            }
        }

        return candidates;
    }
}

/// <summary>
/// 一次"改说话人"的性质，决定要不要清那四列图层。
/// </summary>
internal enum StorySpeakerIntent
{
    /// <summary>没变化（只差全角/半角或大小写也一样算没变化）。</summary>
    None,

    /// <summary>还是同一个角色，只是写法变了（中文名 ↔ 代号）→ 图层全都还有效。</summary>
    SetNameOnly,

    /// <summary>换成了另一个角色 / 自定义名字 / 从旁白开始 → 旧图层号作废，要清。</summary>
    ReplaceSlot
}

/// <summary>
/// <see cref="StorySpeakerService.CreateWritePlan"/> 算出来的执行计划：
/// 写什么值、要不要清 <c>TalkBody / TalkFace / TalkAdorn / TalkVfx</c>。
/// </summary>
internal sealed record StorySpeakerWritePlan(
    StorySpeakerIntent Intent,
    string StorageValue,
    bool ResetLayerColumns);

/// <summary>
/// 说话人弹窗里的一条候选。
/// </summary>
/// <param name="Value">写进 <c>TalkChar</c> 的值（角色是英文代号，自定义名字是原样）。</param>
/// <param name="DisplayName">列表主行显示的名字（角色优先用中文名）。</param>
/// <param name="SecondaryText">副行：代号；自定义名字是 <c>nullptr</c>。</param>
/// <param name="UsageCount">本章用了几次；0 = 素材库里有、本章还没用过。</param>
internal sealed record StorySpeakerCandidate(
    string Value,
    string DisplayName,
    string SecondaryText,
    int UsageCount);

/// <summary>
/// 「本句 → 说话人」分区要显示的三段文字，由
/// <see cref="StorySpeakerService.Describe"/> 产出。
/// </summary>
/// <param name="Value">整行按钮右侧的值：显示名，旁白是「（旁白）」，自定义名字是原样。</param>
/// <param name="Badge">标题右侧的小字：旁白 / 自定义 / 角色 / 别名。</param>
/// <param name="Tip">鼠标悬停的提示：代号、别名指向、绑定失效原因。</param>
internal sealed record StorySpeakerDisplay(
    string Value,
    string Badge,
    string Tip);

/// <summary>
/// 说话人小卡的取景参数，由 <see cref="StorySpeakerService.GetHeadFraming"/> 算出。
/// </summary>
/// <param name="AnchorY">RenderTransformOrigin.Y —— 把这个值对准「头顶贴画面顶端」解出来的。</param>
/// <param name="Scale">该角色的放大倍数：让一个头正好填满那一格。</param>
internal sealed record StorySpeakerHeadFraming(
    double AnchorY,
    double Scale);
