using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 音频规整的一档口径。
///
/// 【为什么单独一套，不直接复用语音的 preset】语音那一套只有一档（−18 LUFS），
/// 而工具箱要能处理**不属于语音**的音频：BGM、环境音、音效，以及还没归档的散文件。
/// 项目规范（Docs/GAL音频规范-素材电平与混音.md）里这几类的电平口径不一样，
/// 而且音效是**按峰值**定标的，不走 LUFS。
/// </summary>
internal sealed record AudioNormalizeProfile(
    string Name,
    string Summary,
    VoiceLoudnessPreset Preset,
    bool PeakOnly);

internal static class AudioNormalizeProfiles
{
    /// <summary>语音：单句对白。</summary>
    public static AudioNormalizeProfile Voice { get; } = new(
        "语音（单句对白）",
        "−18 LUFS ±2 · 真峰值 ≤ −1 dBTP",
        new VoiceLoudnessPreset(
            "语音（单句对白）",
            -18d,
            2d,
            -1d,
            "语音口径：−18 LUFS ±2 LU，真峰值 ≤ −1 dBTP",
            "【惯】Wwise/IESD 分层标准：便携 −18 LUFS；独立对白参考值 −18 LUFS"),
        PeakOnly: false);

    /// <summary>BGM：引擎里有独立 BGM 滑块（默认 50%）。</summary>
    public static AudioNormalizeProfile BgmWithSlider { get; } = new(
        "BGM（有独立滑块）",
        "−12 LUFS ±2 · 真峰值 ≤ −1 dBTP",
        new VoiceLoudnessPreset(
            "BGM（有独立滑块）",
            -12d,
            2d,
            -1d,
            "BGM（有滑块）口径：−12 LUFS ±2 LU，真峰值 ≤ −1 dBTP（引擎里按 50% 播）",
            "【实测】参考作品 BGM 中位 −11.95 LUFS；游戏内 BGM 滑块 50% → 听感 ≈ −18"),
        PeakOnly: false);

    /// <summary>BGM：引擎里没有 BGM 滑块 —— 素材自己要留出 6 dB 余量。</summary>
    public static AudioNormalizeProfile BgmWithoutSlider { get; } = new(
        "BGM（无独立滑块）",
        "−24 LUFS ±2 · 真峰值 ≤ −1 dBTP",
        new VoiceLoudnessPreset(
            "BGM（无独立滑块）",
            -24d,
            2d,
            -1d,
            "BGM（无滑块）口径：−24 LUFS ±2 LU，真峰值 ≤ −1 dBTP",
            "【规范】没有滑块就把 6 dB 余量做进素材，否则一定盖住语音"),
        PeakOnly: false);

    /// <summary>剧情内音效：按峰值定标。</summary>
    public static AudioNormalizeProfile SeStory { get; } = new(
        "音效（剧情内）",
        "真峰值 ≤ −4.5 dBTP（不看 LUFS）",
        new VoiceLoudnessPreset(
            "音效（剧情内）",
            -18d,
            2d,
            -4.5d,
            "音效（剧情内）口径：真峰值 ≤ −4.5 dBTP（短音效不看 LUFS）",
            "【实测】参考作品音效峰值中位 −4.50 dBTP；短音效 LUFS 门控不可靠"),
        PeakOnly: true);

    /// <summary>系统 / 按键音效：峰值再低 3~4 dB。</summary>
    public static AudioNormalizeProfile SeSystem { get; } = new(
        "音效（系统 / 按键）",
        "真峰值 ≤ −8 dBTP（不看 LUFS）",
        new VoiceLoudnessPreset(
            "音效（系统 / 按键）",
            -18d,
            2d,
            -8d,
            "音效（系统 / 按键）口径：真峰值 ≤ −8 dBTP",
            "【规范】系统音效在剧情音效基础上再低 3~4 dB"),
        PeakOnly: true);

    public static IReadOnlyList<AudioNormalizeProfile> All { get; } =
        [Voice, BgmWithSlider, BgmWithoutSlider, SeStory, SeSystem];

    /// <summary>自定义口径：目标 LUFS、容差、峰值天花板三项自己填。</summary>
    public static AudioNormalizeProfile Custom(double targetLufs, double toleranceLu, double peakCeilingDbtp) => new(
        "自定义",
        $"{targetLufs:0.#} LUFS ±{toleranceLu:0.#} · 真峰值 ≤ {peakCeilingDbtp:0.#} dBTP",
        new VoiceLoudnessPreset(
            "自定义",
            targetLufs,
            toleranceLu,
            peakCeilingDbtp,
            "自定义口径",
            "用户自填"),
        PeakOnly: false);
}

/// <summary>一条检查的结果。</summary>
internal enum AudioNormalizeVerdict
{
    Pass,
    Near,
    Off,
    PeakOver,
    Unmeasurable
}

/// <summary>
/// 一条音频的检查结果。
///
/// <see cref="Compliance"/> 直接来自 <see cref="VoiceLoudnessCompliance.Evaluate"/> ——
/// 和语音页 DB 列**同一份判定与数字**，显示层再调 <see cref="VoiceLoudnessDisplay"/>
/// 染色，两边看到的是同一套结论（2026-12-12 用户要求显示也复用）。
/// </summary>
internal sealed record AudioNormalizeItem(
    string Path,
    VoiceComplianceItem Compliance,
    AudioNormalizeVerdict Verdict,
    string? FailureReason = null)
{
    public string FileName => System.IO.Path.GetFileName(Path);

    public VoiceLoudnessMeasurement? Measurement =>
        Compliance.Measurement.IsUsable ? Compliance.Measurement : null;

    public bool NeedsFix => Verdict is AudioNormalizeVerdict.Off or AudioNormalizeVerdict.PeakOver;
}

/// <summary>
/// 「音频规整」的执行层：任意 wav / 音频文件的测量、统一规格、按口径规整。
///
/// 所有音频处理都复用语音那一套（<see cref="VoiceBatchProcessor"/> + ffmpeg），
/// 这里只负责：按口径（语音 / BGM / 音效）重新判定、音效的峰值规整、统一格式与备份。
/// 不依赖项目、章节、素材库 —— 散在磁盘上的音频也能处理。
/// </summary>
internal sealed class AudioNormalizeService
{
    private readonly VoiceBatchProcessor _batch = new();

    /// <summary>测量一批文件并按口径判定。只读，不改文件。</summary>
    public async Task<List<AudioNormalizeItem>> MeasureAsync(
        string ffmpegPath,
        IReadOnlyList<string> files,
        AudioNormalizeProfile profile,
        IProgress<VoiceBatchProgress>? progress,
        CancellationToken cancellationToken)
    {
        var report = await _batch
            .MeasureAsync(ffmpegPath, files, profile.Preset, progress, cancellationToken)
            .ConfigureAwait(false);

        return report.Items
            .Select(item => new AudioNormalizeItem(item.SourcePath, item, Judge(profile, item)))
            .ToList();
    }

    /// <summary>按口径规整一批文件（就地覆盖）。</summary>
    public async Task<List<AudioNormalizeItem>> NormalizeAsync(
        string ffmpegPath,
        IReadOnlyList<string> files,
        AudioNormalizeProfile profile,
        IProgress<VoiceBatchProgress>? progress,
        CancellationToken cancellationToken)
    {
        // 音效走峰值链，其它走语音那套「一次增益 + 前瞻限幅」。
        var result = profile.PeakOnly
            ? await _batch
                .NormalizePeakAsync(
                    ffmpegPath,
                    files,
                    profile.Preset.PeakCeilingDbtp,
                    profile.Preset,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false)
            : await _batch
                .NormalizeAsync(ffmpegPath, files, profile.Preset, progress, cancellationToken)
                .ConfigureAwait(false);

        return result.Outcomes
            .Select(outcome =>
            {
                var compliance = VoiceLoudnessCompliance
                    .Evaluate(profile.Preset, [(outcome.SourcePath, outcome.After)])
                    .Items[0];
                return new AudioNormalizeItem(
                    outcome.SourcePath,
                    compliance,
                    outcome.Succeeded
                        ? Judge(profile, compliance)
                        : AudioNormalizeVerdict.Unmeasurable,
                    outcome.Succeeded ? null : outcome.FailureReason ?? "规整失败");
            })
            .ToList();
    }

    /// <summary>
    /// 统一输入：把不像 "wav" 的文件转成 wav；.wav 但规格不对的就地转成 48 kHz / 16 bit。
    ///
    /// 非 wav（mp3 / flac…）**保留原文件**，另存一份同名 `.wav` —— 不替用户删素材；
    /// 结果表里换成新文件继续处理。
    /// </summary>
    public async Task<(List<string> Files, int Converted, int Failed)> PrepareInputsAsync(
        string ffmpegPath,
        IReadOnlyList<string> files,
        CancellationToken cancellationToken)
    {
        var result = new List<string>(files.Count);
        var converted = 0;
        var failed = 0;

        await Task.Run(() =>
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var isWav = string.Equals(Path.GetExtension(file), ".wav", StringComparison.OrdinalIgnoreCase);
                    if (isWav && VoiceAudioFormat.IsCanonicalWav(file))
                    {
                        result.Add(file);
                        continue;
                    }

                    var folder = Path.GetDirectoryName(file)!;
                    var stem = Path.GetFileNameWithoutExtension(file);

                    if (isWav)
                    {
                        // .wav 但规格不对：就地转（临时件 + 替换），路径不变。
                        var tempPath = file + ".galaudio-format-tmp.wav";
                        VoiceAudioFormat.Convert(ffmpegPath, file, tempPath, out _);
                        File.Move(tempPath, file, overwrite: true);
                        result.Add(file);
                        converted++;
                        continue;
                    }

                    // 非 wav：另存一份 <stem>.wav，原文件不动。重名就加序号。
                    var target = Path.Combine(folder, stem + ".wav");
                    var index = 1;
                    while (File.Exists(target))
                    {
                        target = Path.Combine(folder, $"{stem}-{index++}.wav");
                    }

                    VoiceAudioFormat.Convert(ffmpegPath, file, target, out _);
                    result.Add(target);
                    converted++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error)
                {
                    failed++;
                    ToolboxLog.Warn($"统一音频格式失败：{Path.GetFileName(file)}", error);
                    // 转换失败也把原文件带下去：至少还能测量 / 看判定。
                    result.Add(file);
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        return (result, converted, failed);
    }

    /// <summary>
    /// 规整前备份：落到每个文件所在目录的 <c>_AudioNormalizeBackups/&lt;时间戳&gt;/</c>。
    ///
    /// 【为什么放源目录】散文件的来源是用户自己的磁盘，把备份放到工作区会
    /// 让"这些备份和原文件在一起"这个最直观的线索断掉；同目录也保证同卷、拷贝快。
    /// </summary>
    public static List<string> BackupFiles(IReadOnlyList<string> files, string timestamp)
    {
        var backups = new List<string>(files.Count);
        foreach (var file in files)
        {
            try
            {
                if (!File.Exists(file))
                {
                    continue;
                }

                var folder = Path.GetDirectoryName(file)!;
                var backupFolder = Path.Combine(folder, "_AudioNormalizeBackups", timestamp);
                Directory.CreateDirectory(backupFolder);

                var name = Path.GetFileName(file);
                var target = Path.Combine(backupFolder, name);
                var index = 1;
                while (File.Exists(target))
                {
                    target = Path.Combine(
                        backupFolder,
                        $"{Path.GetFileNameWithoutExtension(name)}-{index++}{Path.GetExtension(name)}");
                }

                File.Copy(file, target, overwrite: false);
                backups.Add(target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"音频规整备份失败：{Path.GetFileName(file)}", error);
            }
        }

        return backups;
    }

    /// <summary>
    /// 按一档口径判一条。
    ///
    /// 非音效口径**直接用 <see cref="VoiceLoudnessCompliance.Evaluate"/> 的结论**（LUFS ± 容差、
    /// 峰值量化带），和语音页完全同一把尺子；音效口径不看 LUFS，只看峰值。
    /// </summary>
    public static AudioNormalizeVerdict Judge(AudioNormalizeProfile profile, VoiceComplianceItem item)
    {
        if (!item.Measurement.IsUsable)
        {
            return AudioNormalizeVerdict.Unmeasurable;
        }

        if (profile.PeakOnly)
        {
            // 短音效只看峰值（规范：剧情内 −4.5 dBTP / 系统 −8 dBTP）；
            // 余量只剩 0.5 dB 时算贴边，提醒一下。
            if (item.PeakVerdict == VoicePeakVerdict.Over)
            {
                return AudioNormalizeVerdict.PeakOver;
            }

            return item.PeakHeadroomDb <= 0.5d
                ? AudioNormalizeVerdict.Near
                : AudioNormalizeVerdict.Pass;
        }

        if (item.PeakVerdict == VoicePeakVerdict.Over)
        {
            return AudioNormalizeVerdict.PeakOver;
        }

        return item.LoudnessVerdict switch
        {
            VoiceLoudnessVerdict.Off => AudioNormalizeVerdict.Off,
            VoiceLoudnessVerdict.Near => AudioNormalizeVerdict.Near,
            _ => AudioNormalizeVerdict.Pass
        };
    }
}
