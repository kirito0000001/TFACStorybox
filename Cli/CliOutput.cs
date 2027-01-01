using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal sealed class CliLogEntry
{
    public string Level { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string? Exception { get; set; }
}

internal sealed class CliLogSink : IToolboxLogSink
{
    private readonly object _gate = new();
    private readonly List<CliLogEntry> _entries = [];

    public void Write(ToolboxLogLevel level, string message, Exception? error)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        lock (_gate)
        {
            _entries.Add(new CliLogEntry
            {
                Level = level.ToString().ToLowerInvariant(),
                Message = message,
                Exception = error?.Message
            });
        }
    }

    public IReadOnlyList<CliLogEntry> Snapshot()
    {
        lock (_gate)
        {
            return [.. _entries];
        }
    }
}

internal sealed class CliResult
{
    public int ExitCode { get; init; }

    public string Text { get; init; } = string.Empty;

    public Dictionary<string, object?> Data { get; init; } = [];
}

internal sealed class CliFormatReport
{
    public bool ExtensionIsWav { get; set; }

    public bool Canonical { get; set; }

    public string Expected { get; set; } = "WAV / 48000 Hz / 16-bit PCM";
}

internal sealed class CliLoudnessReport
{
    public bool Usable { get; set; }

    public double? Lufs { get; set; }

    public double? TruePeakDb { get; set; }

    public double? LoudnessRangeLu { get; set; }

    public double? DurationSeconds { get; set; }

    public string LoudnessVerdict { get; set; } = string.Empty;

    public string PeakVerdict { get; set; } = string.Empty;

    public bool NeedsFix { get; set; }

    public string VerdictText { get; set; } = string.Empty;

    public double TargetLufs { get; set; }

    public double ToleranceLu { get; set; }

    public double PeakCeilingDbtp { get; set; }
}

internal sealed class CliMappingReport
{
    public List<string> MappedRows { get; set; } = [];

    public bool IsOrphan { get; set; }
}

internal sealed class CliItemReport
{
    public string File { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string Status { get; set; } = "ok";

    public bool? Locked { get; set; }

    public bool? Fixable { get; set; }

    public List<string>? Reasons { get; set; }

    public CliFormatReport? Format { get; set; }

    public CliLoudnessReport? Loudness { get; set; }

    public CliMappingReport? Mapping { get; set; }

    public string? CurrentName { get; set; }

    public string? SuggestedName { get; set; }

    public bool? HasOriginal { get; set; }

    public string? OriginalPath { get; set; }

    public string? ResultPath { get; set; }

    public string? BackupPath { get; set; }

    public string? Detail { get; set; }

    public string? Error { get; set; }
}

internal static class CliReports
{
    public static CliFormatReport Format(string filePath)
    {
        var extensionIsWav = string.Equals(
            System.IO.Path.GetExtension(filePath),
            ".wav",
            StringComparison.OrdinalIgnoreCase);
        return new CliFormatReport
        {
            ExtensionIsWav = extensionIsWav,
            Canonical = extensionIsWav && VoiceAudioFormat.IsCanonicalWav(filePath)
        };
    }

    public static CliLoudnessReport Loudness(
        VoiceComplianceItem item,
        VoiceLoudnessPreset preset)
    {
        var measurement = item.Measurement;
        return new CliLoudnessReport
        {
            Usable = measurement.IsUsable,
            Lufs = FiniteOrNull(measurement.IntegratedLufs),
            TruePeakDb = FiniteOrNull(measurement.TruePeakDb),
            LoudnessRangeLu = FiniteOrNull(measurement.LoudnessRangeLu),
            DurationSeconds = measurement.Duration is { } duration ? duration.TotalSeconds : null,
            LoudnessVerdict = item.LoudnessVerdict.ToString().ToLowerInvariant(),
            PeakVerdict = item.PeakVerdict.ToString().ToLowerInvariant(),
            NeedsFix = item.NeedsFix,
            VerdictText = item.VerdictText,
            TargetLufs = item.TargetLufs,
            ToleranceLu = preset.ToleranceLu,
            PeakCeilingDbtp = preset.PeakCeilingDbtp
        };
    }

    private static double? FiniteOrNull(double value) =>
        double.IsFinite(value) ? value : null;
}
