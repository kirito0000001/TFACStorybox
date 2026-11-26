using System;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace GalExcleTools.Services;

/// <summary>
/// 标签颜色的唯一出口：12 个默认色、颜色校验、自动分配、按主题把文字色调到可读。
///
/// 用户 2026-11-26 定：标签是扁平的，颜色**只作用于文字**，不铺整块底色。
/// 颜色存 <c>#RRGGBB</c>；深浅主题下不另存颜色，只把同一个色值往黑/白方向调一点，
/// 保证文字始终看得清。
/// </summary>
internal static class TagColorUtility
{
    public static readonly string[] Palette =
    [
        "#C0392B",
        "#D35400",
        "#B8860B",
        "#2E8B57",
        "#008B8B",
        "#2C6FBB",
        "#7D5FFF",
        "#C2185B",
        "#5D6D7E",
        "#8D6E63",
        "#1E8449",
        "#6C5CE7"
    ];

    public static string NormalizeColor(string? color, string tagName)
    {
        var value = (color ?? string.Empty).Trim();
        if (value.StartsWith('#'))
        {
            value = value[1..];
        }

        if (value.Length == 6 &&
            int.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out _))
        {
            return $"#{value.ToUpperInvariant()}";
        }

        return GetAutoColor(tagName);
    }

    /// <summary>没有指定颜色的新标签按名字稳定分配一个，不必每次打开都换颜色。</summary>
    public static string GetAutoColor(string tagName)
    {
        var hash = 2166136261u;
        foreach (var character in tagName)
        {
            hash ^= character;
            hash *= 16777619u;
        }

        return Palette[(int)(hash % (uint)Palette.Length)];
    }

    public static Color ParseColor(string color)
    {
        var normalized = NormalizeColor(color, color).TrimStart('#');
        return Color.FromArgb(
            255,
            Convert.ToByte(normalized[..2], 16),
            Convert.ToByte(normalized.Substring(2, 2), 16),
            Convert.ToByte(normalized.Substring(4, 2), 16));
    }

    public static Color GetReadableTextColor(string color, ElementTheme theme)
    {
        var value = ParseColor(color);
        var luminance = GetRelativeLuminance(value);

        // 深色主题下太暗、浅色主题下太亮时，只把文字色往可读方向挪；
        // 存进元数据的仍是用户选的原色。
        if (theme == ElementTheme.Dark && luminance < 0.42)
        {
            return Blend(value, Color.FromArgb(255, 255, 255, 255), 0.42);
        }

        if (theme == ElementTheme.Light && luminance > 0.62)
        {
            return Blend(value, Color.FromArgb(255, 0, 0, 0), 0.38);
        }

        return value;
    }

    private static double GetRelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            var normalized = value / 255d;
            return normalized <= 0.03928
                ? normalized / 12.92
                : Math.Pow((normalized + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) +
            (0.7152 * Channel(color.G)) +
            (0.0722 * Channel(color.B));
    }

    private static Color Blend(Color color, Color target, double amount)
    {
        static byte Mix(byte from, byte to, double ratio) =>
            (byte)Math.Clamp(Math.Round(from + ((to - from) * ratio)), 0, 255);

        return Color.FromArgb(
            255,
            Mix(color.R, target.R, amount),
            Mix(color.G, target.G, amount),
            Mix(color.B, target.B, amount));
    }
}
