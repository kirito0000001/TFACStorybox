using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Services;

/// <summary>
/// 剧情正文和配音台本台词共用的一套字体：随包的更纱黑体 SC Semibold。
///
/// <para>
/// 不把 <c>ms-appx:///</c> 的字体 URI 写进 XAML：XamlCompiler 会在编译期解析它，
/// 失败时只报 MSB3073 而没有行号。这里运行时解析，坏字体最多退回默认字体，
/// 不会让整个工程编译不过。
/// </para>
/// <para>
/// 家族名不靠猜：TTF 里的 typographic family（nameID 16）是
/// <c>Sarasa Gothic SC</c> / <c>更纱黑体 SC</c>，legacy full name（nameID 1）是
/// 带 Semibold 的那套。逐个候选量样例文字宽度，挑和默认字体不同的那个。
/// </para>
/// </summary>
internal static class StoryTextTypography
{
    private const string BodyFontUri = "ms-appx:///Assets/Fonts/SarasaGothicSC-Semibold.ttf";

    private static readonly string[] BodyFontFamilyNames =
    [
        "Sarasa Gothic SC",
        "更纱黑体 SC",
        "Sarasa Gothic SC Semibold",
        "更纱黑体 SC Semibold"
    ];

    private static StoryTextFontResolution? _resolution;

    /// <summary>解析正文字体；结果缓存，第一次才真正测量。</summary>
    public static StoryTextFontResolution ResolveBodyFont()
    {
        if (_resolution is { } cached)
        {
            return cached;
        }

        try
        {
            var defaultWidth = MeasureStoryTextWidth(null);
            foreach (var name in BodyFontFamilyNames)
            {
                var family = new FontFamily($"{BodyFontUri}#{name}");
                var width = MeasureStoryTextWidth(family);
                if (Math.Abs(width - defaultWidth) > 0.5)
                {
                    var resolved = new StoryTextFontResolution(family, name, width, defaultWidth, true);
                    _resolution = resolved;
                    return resolved;
                }
            }

            var fallback = new FontFamily($"{BodyFontUri}#{BodyFontFamilyNames[0]}");
            var result = new StoryTextFontResolution(
                fallback,
                BodyFontFamilyNames[0],
                MeasureStoryTextWidth(fallback),
                defaultWidth,
                false);
            _resolution = result;
            return result;
        }
        catch
        {
            // 测量失败也不该影响正文：退回第一个候选，让控件自己走字体回退。
            var fallback = new FontFamily($"{BodyFontUri}#{BodyFontFamilyNames[0]}");
            var result = new StoryTextFontResolution(fallback, BodyFontFamilyNames[0], 0d, 0d, false);
            _resolution = result;
            return result;
        }
    }

    /// <summary>
    /// 量一段样例文字的宽度，用来判断字体是否真的解析成功。
    /// 自定义字体和默认字体量出来一样宽 = 没有生效（不是靠眼睛猜）。
    /// </summary>
    private static double MeasureStoryTextWidth(FontFamily? fontFamily)
    {
        var probe = new TextBlock
        {
            Text = "‘’——Ag17",
            FontSize = 40,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap
        };
        if (fontFamily is not null)
        {
            probe.FontFamily = fontFamily;
        }

        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }
}

/// <summary>正文字体的解析结果；测量信息留给启动日志确认实际用的是哪套名字。</summary>
internal sealed record StoryTextFontResolution(
    FontFamily Family,
    string Name,
    double Width,
    double DefaultWidth,
    bool IsResolved);
