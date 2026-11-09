namespace GalExcleTools;

/// <summary>
/// 音效的声音种类。**分类依据来自参考作品的命名前缀**（解包后还原的真名）：
///
///   ★ 打击（殴る / ぶつかる / 倒れる）      19 条，峰值中位 −0.3 dBTP
///   ◇ 人群（ガヤ / 歓声と拍手）             57 条，峰值中位 −4.0
///   → 移动（走る / 歩く / ドア）            16 条，峰值中位 −5.0
///   其余（UI / 纸 / 雨 / ♪ 短句等）         115 条，峰值中位 −5.8
///
/// 目标值取各组中位并做了一点工程修正（打击留 0.5 dB 余量，其余取整）。
/// </summary>
internal enum SoundEffectCategory
{
    /// <summary>打击、碰撞、倒地 —— 最响的一类，靠峰值"砸"出来。</summary>
    Impact = 0,

    /// <summary>人群、欢呼、掌声 —— 底噪型，叠在场景上。</summary>
    Crowd = 1,

    /// <summary>脚步、开门、衣物摩擦 —— 频繁重复，压低一点避免烦。</summary>
    Movement = 2,

    /// <summary>
    /// 其余：UI 点击、手机提示音、闹钟、雨声、吉他/贝斯短句。
    /// 参考作品里这些**都放在同一个音效池**，没有单独归类 —— 它们的峰值中位也确实一致（−5.8 ~ −5.9）。
    /// </summary>
    Normal = 3
}

internal static class SoundEffectCategoryInfo
{
    public static readonly SoundEffectCategory[] All =
    [
        SoundEffectCategory.Impact,
        SoundEffectCategory.Crowd,
        SoundEffectCategory.Movement,
        SoundEffectCategory.Normal
    ];

    public static string DisplayName(SoundEffectCategory category) => category switch
    {
        SoundEffectCategory.Impact => "打击",
        SoundEffectCategory.Crowd => "人群",
        SoundEffectCategory.Movement => "移动",
        _ => "普通"
    };

    /// <summary>目标真峰值（dBTP）。数字见枚举注释里的实测中位。</summary>
    public static double TargetPeakDbtp(SoundEffectCategory category) => category switch
    {
        SoundEffectCategory.Impact => -0.5,
        SoundEffectCategory.Crowd => -4.0,
        SoundEffectCategory.Movement => -5.0,
        _ => -6.0
    };

    /// <summary>给用户看的例子 —— 选种类时最需要的不是数值，是"这条算哪类"。</summary>
    public static string Examples(SoundEffectCategory category) => category switch
    {
        SoundEffectCategory.Impact => "拳头、摔倒、玻璃碎、摔门、爆炸、重物落地",
        SoundEffectCategory.Crowd => "教室嘈杂、街道人声、欢呼、掌声、餐厅背景",
        SoundEffectCategory.Movement => "脚步、开门关门、衣物摩擦、翻书、拉椅子",
        _ => "UI 点击、手机提示音、闹钟、雨声、吉他/贝斯短句"
    };

    public static string Hint(SoundEffectCategory category) => category switch
    {
        SoundEffectCategory.Impact => "最响的一类：参考中位 −0.3 dBTP，目标留 0.5 dB 余量取 −0.5",
        SoundEffectCategory.Crowd => "底噪型，铺在场景下面：参考中位 −4.0 dBTP",
        SoundEffectCategory.Movement => "出现频繁，压低一点免得烦：参考中位 −5.0 dBTP",
        _ => "其余都归这里：参考中位 −5.8 dBTP，目标取整 −6.0"
    };

    public static SoundEffectCategory Parse(string? name)
    {
        foreach (var category in All)
        {
            if (string.Equals(DisplayName(category), name, System.StringComparison.Ordinal))
            {
                return category;
            }
        }

        return SoundEffectCategory.Normal;
    }
}
