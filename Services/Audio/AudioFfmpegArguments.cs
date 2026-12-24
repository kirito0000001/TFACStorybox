using System;
using System.Collections.Generic;
using System.Globalization;

namespace GalExcleTools.Services;

/// <summary>
/// 拼装 ffmpeg 命令行：纯函数，不访问磁盘、不启动进程。
/// 测量与写出分离；规整写出按测量值套一次增益并用限幅器保证真峰值。
/// 输出必须显式指定 <c>-ar</c> 与 <c>-c:a pcm_s16le</c>。
/// </summary>
internal static class AudioFfmpegArguments
{
    /// <summary>
    /// 响度范围目标（LU）。语音是短素材，实测 LRA 通常 0~3，这个值只在
    /// 「线性增益会把峰值顶穿天花板、只能退化成动态压缩」时起作用 ——
    /// 取 11（EBU R128 对一般节目的默认）意味着**尽量少压**，保住语气起伏。
    /// </summary>
    public const double TargetLra = 11d;

    private const string NullSink = "-";

    /// <summary>日志里不刷帧、不留版本横幅 —— 但**不静音**，我们要从 stderr 里读测量值。</summary>
    private static readonly string[] CommonLeadingArguments =
    [
        "-hide_banner",
        "-nostats",
        "-nostdin"
    ];

    /// <summary>
    /// ① 测量：只读。产出 JSON 落在 stderr，调用方用
    /// <see cref="AudioLoudnormJson.Parse"/> 解。
    /// <c>-f null -</c> 表示只走一遍滤镜、什么都不写。
    /// </summary>
    public static IReadOnlyList<string> BuildLoudnessProbe(string inputPath, VoiceLoudnessPreset preset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentNullException.ThrowIfNull(preset);

        var arguments = new List<string>(CommonLeadingArguments)
        {
            "-i", inputPath,
            "-af", BuildLoudnormFilter(preset, printJson: true),
            "-f", "null",
            NullSink
        };
        return arguments;
    }

    /// <summary>
    /// ② 落盘：按量到的值套增益。输出一律 <c>pcm_s16le</c>（Unreal SoundWave 导入后
    /// 内部就是这个形态，最稳的一档）。
    ///
    /// <paramref name="measurement"/> 为 null 时退化成<b>单遍动态模式</b>
    /// （loudnorm 自己边测边调）—— 精度差一档，但不会因为一次测量失败就整条不做。
    /// </summary>
    public static IReadOnlyList<string> BuildWritePass(
        string inputPath,
        string outputPath,
        VoiceLoudnessPreset preset,
        VoiceLoudnessMeasurement? measurement,
        int sampleRate,
        bool compressFirst = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(preset);

        var arguments = new List<string>(CommonLeadingArguments)
        {
            "-y",
            "-i", inputPath,
            "-af", compressFirst
                ? BuildCompressThenLoudnormFilter(preset)
                : measurement is { IsUsable: true } usable
                    ? BuildGainLimitFilter(preset, usable)
                    : BuildLoudnormFilter(preset, printJson: false)
        };

        if (sampleRate > 0)
        {
            arguments.Add("-ar");
            arguments.Add(sampleRate.ToString(CultureInfo.InvariantCulture));
        }

        arguments.Add("-c:a");
        arguments.Add("pcm_s16le");
        arguments.Add(outputPath);
        return arguments;
    }

    /// <summary>
    /// 「先压缩再归一」的串联滤镜。
    ///
    /// 【什么时候用】被峰值天花板卡住的素材：平均电平很轻、峰值却贴着上限
    /// （峰均比 &gt; 9 dB 左右）。只套增益必然撞顶，唯一出路是把动态压下来。
    ///
    /// 【为什么这时不走两遍法】<c>measured_*</c> 是在**压缩之前**量的，
    /// 压完电平全变了，再拿旧值套线性增益就是错的。
    /// 所以这里用单遍动态模式，让 loudnorm 自己边测边调 —— 精度差一档，但结果自洽。
    /// </summary>
    private static string BuildCompressThenLoudnormFilter(VoiceLoudnessPreset preset)
    {
        return string.Concat(
            "acompressor=threshold=", FormatNumber(CompressThresholdLinear),
            ":ratio=", FormatNumber(CompressRatio),
            ":attack=", FormatNumber(CompressAttackMs),
            ":release=", FormatNumber(CompressReleaseMs),
            ",loudnorm=I=", FormatNumber(preset.TargetLufs),
            ":TP=", FormatNumber(preset.PeakCeilingDbtp),
            ":LRA=", FormatNumber(TargetLra));
    }

    // 压缩参数：对话素材的保守档。threshold 低到只压"过响的那几下"，
    // ratio 2.5 不会听出抽吸感，attack 8ms 保住字头，release 100ms 让句子之间的呼吸不被拽。
    //
    // ⚠️ ffmpeg 的 acompressor.threshold 是**线性幅度**（0.000976563–1），
    // 不是 dB。0.125 ≈ −18 dBFS —— 写成 "-18dB" 会直接报参数错误。
    private const double CompressThresholdLinear = 0.125d;
    private const double CompressRatio = 2.5d;
    private const double CompressAttackMs = 8d;
    private const double CompressReleaseMs = 100d;

        private static string BuildLoudnormFilter(VoiceLoudnessPreset preset, bool printJson)
    {
        var parts = new List<string>
        {
            "loudnorm=I=" + FormatNumber(preset.TargetLufs),
            ":TP=" + FormatNumber(preset.PeakCeilingDbtp),
            ":LRA=" + FormatNumber(TargetLra)
        };

        if (printJson)
        {
            parts.Add(":print_format=json");
            return string.Concat(parts);
        }

        return string.Concat(parts);
    }

    /// <summary>一次增益加前瞻限幅器；语音规整落盘主链路。</summary>
    private static string BuildGainLimitFilter(VoiceLoudnessPreset preset, VoiceLoudnessMeasurement measurement)
    {
        var gain = preset.TargetLufs - measurement.IntegratedLufs;

        // limit=0.89 ≈ −1.0 dBFS，匹配 −1 dBTP 上限。
        return string.Concat(
            "volume=", FormatNumber(gain), "dB,",
            "alimiter=limit=0.89:attack=12:release=50:level=false");
    }

    /// <summary>
    /// 按**真峰值**归一的落盘链（音效用）：测到的峰值 → 平移一次增益 → 前瞻限幅器兜底。
    ///
    /// 【为什么不用 loudnorm】短音效（0.1~1 秒）的积分响度会被门控算不准，
    /// 项目规范里音效也是按峰值定标的（剧情内 −4.5 dBTP、系统 −8 dBTP）。
    /// 所以这里只动峰值：一次增益 + 限幅器，音色几乎不动。
    ///
    /// <paramref name="measurement"/> 为空时只挂限幅器（不增益）—— 没有测量值就不猜增益。
    /// </summary>
    public static IReadOnlyList<string> BuildPeakWritePass(
        string inputPath,
        string outputPath,
        double targetPeakDbtp,
        VoiceLoudnessMeasurement? measurement,
        int sampleRate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        // alimiter 的 limit 是线性幅度（0.0625~1），不是 dB：
        //   −4.5 dBTP → 0.596，−8 dBTP → 0.398。
        var limit = Math.Clamp(Math.Pow(10d, targetPeakDbtp / 20d), 0.0625d, 1d);
        var filter = measurement is { IsUsable: true } usable
            ? string.Concat(
                "volume=", FormatNumber(targetPeakDbtp - usable.TruePeakDb), "dB,",
                "alimiter=limit=", FormatNumber(limit), ":attack=12:release=50:level=false")
            : string.Concat(
                "alimiter=limit=", FormatNumber(limit), ":attack=12:release=50:level=false");

        var arguments = new List<string>(CommonLeadingArguments)
        {
            "-y",
            "-i", inputPath,
            "-af", filter
        };

        if (sampleRate > 0)
        {
            arguments.Add("-ar");
            arguments.Add(sampleRate.ToString(CultureInfo.InvariantCulture));
        }

        arguments.Add("-c:a");
        arguments.Add("pcm_s16le");
        arguments.Add(outputPath);
        return arguments;
    }

    /// <summary>
    /// 数字一律用不变文化格式化。
    /// <b>这是必须的</b>：中文区域设置下 <c>double.ToString()</c> 会吐 <c>-12,5</c>，
    /// 而 ffmpeg 只认小数点 —— 整批滤镜参数会全部解析失败。
    /// </summary>
    internal static string FormatNumber(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}
