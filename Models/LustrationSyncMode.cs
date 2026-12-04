namespace GalExcleTools;

/// <summary>
/// 同步台把立绘搬进虚幻时用哪套形态。
///
/// 【为什么要有两种】
/// 原来一张 PNG 进 UE 就是一张 UTexture2D，立绘数组里全是贴图。
/// 但服装 / 表情 / 装饰是「合集」—— 同组那几张图尺寸和位置是一致的，
/// 分成几百个贴图在引擎里既占显存又难管。图集模式把同组合成一张图，
/// 每个成员变成图集里的一格（UPaperSprite），贴图数量压到一张。
///
/// 【两种形态不能同时存在】
/// 同一张 PNG 在两种模式下对应**不同的资产路径**（贴图 vs 精灵），
/// 所以形态必须进同步状态哈希：切了形态就得全量重来一次，
/// 否则上一形态的资产会一直留在目标工程里当孤儿。
///
/// 【非合集怎么办】图集只管合集。单张素材没有「同组」可拼，
/// 图集模式下它仍然是一张 UTexture2D —— 于是同一个数组里会贴图和精灵混住，
/// 这也是结构体元素类型收在 UObject 上的原因。
/// </summary>
internal enum LustrationSyncMode
{
    /// <summary>纯图片：一张图一张 UTexture2D。原有行为，也是默认值。</summary>
    ImageOnly = 0,

    /// <summary>图集：合集打成图集，成员是图集贴图上的一格（UPaperSprite）。</summary>
    Atlas = 1
}

internal static class LustrationSyncModeExtensions
{
    /// <summary>
    /// 从设置里读回来的字符串解析形态。
    ///
    /// 认不出来一律回 <see cref="LustrationSyncMode.ImageOnly"/>：那是原有行为，
    /// 也是不会凭空往目标工程里多塞资产的那一边。宁可退回旧样子，也不要因为
    /// 一个拼错的配置就把整个工程切成图集。
    /// </summary>
    public static LustrationSyncMode Parse(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "atlas" => LustrationSyncMode.Atlas,
            _ => LustrationSyncMode.ImageOnly
        };
    }

    /// <summary>
    /// 写回设置用的值。存字符串而不是枚举数字：以后枚举加值、调顺序时，
    /// 老配置里的 "Atlas" 还认得出来，存数字就会指到别的形态上。
    /// </summary>
    public static string ToSettingValue(this LustrationSyncMode mode)
    {
        return mode == LustrationSyncMode.Atlas ? "Atlas" : "ImageOnly";
    }

    /// <summary>
    /// 进同步状态哈希用的短标记。
    /// 它进哈希的唯一目的：**切形态时让哈希变**，从而触发一次全量同步。
    /// </summary>
    public static string ToHashToken(this LustrationSyncMode mode)
    {
        return mode == LustrationSyncMode.Atlas ? "atlas" : "image";
    }

    /// <summary>界面上给人看的名字。日志和提示里也用这个词，别各写各的。</summary>
    public static string ToDisplayName(this LustrationSyncMode mode)
    {
        return mode == LustrationSyncMode.Atlas ? "图集" : "纯图片";
    }
}
