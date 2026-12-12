using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Services;

/// <summary>
/// 语音 / 音频规整共用的**显示口径**：时长格式与 DB 三列（LUFS · dBTP · LRA）的染色。
///
/// 【为什么抽出来】同一个文件在语音页和工具箱的音频规整表里必须长得一样 ——
/// 两边颜色/数字不一致，用户就没法判断"到底规整好没有"
///（2026-12-12 用户原话：「你这个显示样式和规整那边不一样，所以我无法判断是好了还是没好」）。
/// 染色规则只有这一份：语音页的 DB 列、工具箱的结果表都调它。
///
/// 判定逻辑（谁超差）仍归 <see cref="VoiceLoudnessCompliance"/>；
/// 这里只负责"怎么显示"，不重新判。
/// </summary>
internal static class VoiceLoudnessDisplay
{
    /// <summary>响度范围（LRA）的显示阈值：超过上限=红，接近上限=黄，其余不染色。</summary>
    public const double MaxLoudnessRangeLu = 10d;

    public const double WarnLoudnessRangeLu = 8d;

    private static Brush? Resource(string key) => Application.Current.Resources[key] as Brush;

    /// <summary>
    /// 时长的显示口径：60 秒以内报「3.2s」（语音几乎都在这一档），更长的退回「1:23」。
    /// 没读到就一条横线，不拿 0 秒冒充。
    /// </summary>
    public static string FormatDuration(TimeSpan? duration)
    {
        if (duration is not { } value || value <= TimeSpan.Zero)
        {
            return "—";
        }

        return value.TotalSeconds < 60d
            ? value.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s"
            : $"{(int)value.TotalMinutes}:{value.Seconds:00}";
    }

    /// <summary>
    /// LUFS 染色：容差内（Pass/Near）统一绿；超出容差才分方向 ——
    /// 比目标响=红（混音里容易盖住别人），比目标轻=黄（听不见，但通常抬一点就好）。
    ///
    /// 语音页 2026-11-04 定的规矩：三列里**只有 LUFS 给绿**，
    /// 否则三列全绿，红色就淹没在绿色里了。
    /// </summary>
    public static Brush? LoudnessBrush(VoiceComplianceItem item, VoiceLoudnessPreset preset)
    {
        if (item.LoudnessVerdict != VoiceLoudnessVerdict.Off)
        {
            return Resource("SystemFillColorSuccessBrush");
        }

        return item.Measurement.IntegratedLufs > preset.TargetLufs
            ? Resource("SystemFillColorCriticalBrush")
            : Resource("SystemFillColorCautionBrush");
    }

    /// <summary>真峰值染色：超过天花板=红；余量只剩量化带=黄；否则不染色。</summary>
    public static Brush? PeakBrush(VoiceComplianceItem item)
    {
        if (item.PeakVerdict == VoicePeakVerdict.Over)
        {
            return Resource("SystemFillColorCriticalBrush");
        }

        return item.PeakHeadroomDb <= VoicePeakTolerance.QuantizationDb
            ? Resource("SystemFillColorCautionBrush")
            : null;
    }

    /// <summary>LRA 染色：超过上限=红，接近上限=黄，其余不染色。</summary>
    public static Brush? RangeBrush(VoiceComplianceItem item)
    {
        if (item.Measurement.LoudnessRangeLu > MaxLoudnessRangeLu)
        {
            return Resource("SystemFillColorCriticalBrush");
        }

        return item.Measurement.LoudnessRangeLu > WarnLoudnessRangeLu
            ? Resource("SystemFillColorCautionBrush")
            : null;
    }
}
