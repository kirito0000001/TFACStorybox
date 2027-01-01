using System;
using System.Collections.Generic;
using System.IO;
using GalExcleTools;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

/// <summary>
/// CLI 对语音响度缓存的更新规则。
/// 缓存是桌面端 DB 列的数据源：CLI 测量/规整后必须把结果写回去，
/// 同时只保留仍与工作文件（大小 + 修改时间）对得上的旧条目。
/// </summary>
internal static class CliVoiceCache
{
    public static void UpdateLoudness(
        CliProject project,
        string chapterCode,
        string language,
        VoiceLoudnessPreset preset,
        IReadOnlyList<VoiceComplianceItem> measured)
    {
        var service = new VoiceLoudnessCacheService();
        var existing = service.Read(project.Info, chapterCode, language, preset.TargetLufs);
        var entriesByName = new Dictionary<string, VoiceLoudnessCacheEntry>(StringComparer.OrdinalIgnoreCase);
        if (existing?.Entries is { } existingEntries)
        {
            foreach (var entry in existingEntries)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.FileName))
                {
                    continue;
                }

                entriesByName[entry.FileName] = entry;
            }
        }

        foreach (var item in measured)
        {
            if (!string.Equals(Path.GetExtension(item.SourcePath), ".wav", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = Path.GetFileName(item.SourcePath);
            entriesByName.Remove(name);
            if (!item.Measurement.IsUsable)
            {
                continue;
            }

            try
            {
                var info = new FileInfo(item.SourcePath);
                if (!info.Exists)
                {
                    continue;
                }

                entriesByName[name] = VoiceLoudnessCacheEntry.FromMeasurement(
                    name,
                    info.Length,
                    info.LastWriteTimeUtc.Ticks,
                    item.Measurement);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"写响度缓存时读文件信息失败：{item.SourcePath}", error);
            }
        }

        var folder = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(project.Info, chapterCode, language);
        var entries = new List<VoiceLoudnessCacheEntry>();
        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.wav", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (!entriesByName.TryGetValue(name, out var entry))
                {
                    continue;
                }

                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists && entry.Matches(info.Length, info.LastWriteTimeUtc.Ticks))
                    {
                        entries.Add(entry);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    ToolboxLog.Warn($"更新响度缓存时跳过文件：{file}", error);
                }
            }
        }

        entries.Sort((left, right) =>
            string.Compare(left.FileName, right.FileName, StringComparison.OrdinalIgnoreCase));
        service.Write(project.Info, chapterCode, language, preset.TargetLufs, entries);
    }

    /// <summary>
    /// 文件被原地统一格式，或改名后：把原缓存条目的文件名/大小/时间跟上，
    /// 保住之前的响度值。桌面端的「规整语音」也会这样沿用测量值，避免只做格式转换后 DB 列清空。
    /// </summary>
    public static void OnFilesRewritten(
        CliProject project,
        string chapterCode,
        string language,
        VoiceLoudnessPreset preset,
        IReadOnlyList<(string OldPath, string NewPath)> changes)
    {
        if (changes.Count == 0)
        {
            return;
        }

        var service = new VoiceLoudnessCacheService();
        var existing = service.Read(project.Info, chapterCode, language, preset.TargetLufs);
        if (existing?.Entries is not { } existingEntries)
        {
            return;
        }

        var entriesByName = new Dictionary<string, VoiceLoudnessCacheEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in existingEntries)
        {
            if (entry is not null && !string.IsNullOrWhiteSpace(entry.FileName))
            {
                entriesByName[entry.FileName] = entry;
            }
        }

        foreach (var (oldPath, newPath) in changes)
        {
            var oldName = Path.GetFileName(oldPath);
            if (!entriesByName.Remove(oldName, out var entry))
            {
                continue;
            }

            if (!string.Equals(Path.GetExtension(newPath), ".wav", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var info = new FileInfo(newPath);
                if (!info.Exists)
                {
                    continue;
                }

                entry.FileName = info.Name;
                entry.Length = info.Length;
                entry.LastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks;
                entriesByName[info.Name] = entry;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ToolboxLog.Warn($"更新响度缓存时读文件信息失败：{newPath}", error);
            }
        }

        var folder = WorkspacePathUtility.GetProjectChapterVoiceFolderPath(project.Info, chapterCode, language);
        var finalEntries = new List<VoiceLoudnessCacheEntry>();
        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.wav", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (!entriesByName.TryGetValue(name, out var entry))
                {
                    continue;
                }

                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists && entry.Matches(info.Length, info.LastWriteTimeUtc.Ticks))
                    {
                        finalEntries.Add(entry);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    ToolboxLog.Warn($"更新响度缓存时跳过文件：{file}", error);
                }
            }
        }

        finalEntries.Sort((left, right) =>
            string.Compare(left.FileName, right.FileName, StringComparison.OrdinalIgnoreCase));
        service.Write(project.Info, chapterCode, language, preset.TargetLufs, finalEntries);
    }
}
