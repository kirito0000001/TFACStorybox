using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GalExcleTools.Services;

/// <summary>
/// 语音「文件锁」的落盘存储：<c>{项目}/Tools/voice-locks.json</c>。
///
/// <para>锁按**文件路径**记（相对项目存，项目外的保持绝对路径），不绑在映射表里：
/// 同一个 wav 即使被多行引用也只锁一份；映射本身坏了/重写了，锁仍然认这个文件。
/// 放在独立的 Tools 文件里，不碰 <c>story.voice-map.json</c> 的结构。</para>
///
/// <para>读坏了按"未锁定"处理并记警告 —— 锁是保护，但读不出来时不能把语音页整个挡住；
/// 写失败返回 false，由调用方提示并没有真的锁定。</para>
/// </summary>
internal sealed class VoiceFileLockStore
{
    private const string FileName = "voice-locks.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private sealed class Document
    {
        public List<string> LockedFiles { get; set; } = [];
    }

    /// <summary>读取锁集合，返回规范化后的绝对路径（不区分大小写）。</summary>
    public HashSet<string> Read(ProjectInfo project)
    {
        var locked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path = GetPath(project);
        if (!File.Exists(path))
        {
            return locked;
        }

        try
        {
            var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), JsonOptions);
            if (document?.LockedFiles is null)
            {
                return locked;
            }

            foreach (var raw in document.LockedFiles)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                try
                {
                    var resolved = Path.IsPathRooted(raw)
                        ? raw
                        : Path.Combine(project.Path, raw);
                    locked.Add(Path.GetFullPath(resolved));
                }
                catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
                {
                    ToolboxLog.Warn($"语音文件锁里有无效路径，已跳过：{raw}", error);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            ToolboxLog.Warn($"语音文件锁读取失败，按未锁定处理：{path}", error);
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        return locked;
    }

    /// <summary>原子写入锁集合；成功返回 true。</summary>
    public bool Write(ProjectInfo project, IEnumerable<string> lockedPaths)
    {
        var path = GetPath(project);
        try
        {
            var projectRoot = Path.GetFullPath(project.Path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var projectPrefix = projectRoot + Path.DirectorySeparatorChar;
            var portable = new List<string>();
            foreach (var raw in lockedPaths)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var fullPath = Path.GetFullPath(raw);
                portable.Add(
                    fullPath.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase)
                        ? Path.GetRelativePath(projectRoot, fullPath)
                        : fullPath);
            }

            var document = new Document
            {
                LockedFiles = portable
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            };
            AtomicFileWriter.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ToolboxLog.Warn($"语音文件锁保存失败：{path}", error);
            return false;
        }
    }

    /// <summary>
    /// 章节代号变更后，把锁路径里的旧语音目录同步到新代号。返回改动条数。
    /// 写入失败时保留原文件并记警告，不让迁移因此中断。
    /// </summary>
    public int RemapChapterCodes(ProjectInfo project, IReadOnlyDictionary<string, string> chapterCodeMap)
    {
        var locked = Read(project);
        if (locked.Count == 0)
        {
            return 0;
        }

        var voiceRoot = Path.GetFullPath(WorkspacePathUtility.GetProjectVoiceFolderPath(project));
        var remapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = 0;
        foreach (var path in locked)
        {
            var targetPath = path;
            foreach (var (oldCode, newCode) in chapterCodeMap)
            {
                if (string.Equals(oldCode, newCode, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var oldPrefix = Path.Combine(voiceRoot, TextUtility.SanitizeCharacterFolderName(oldCode))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!path.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                targetPath = Path.Combine(
                    voiceRoot,
                    TextUtility.SanitizeCharacterFolderName(newCode),
                    path[oldPrefix.Length..]);
                break;
            }

            if (!string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                changed++;
            }

            remapped.Add(targetPath);
        }

        if (changed > 0 && !Write(project, remapped))
        {
            ToolboxLog.Warn($"语音文件锁章节路径重映射失败，保留原锁文件：{GetPath(project)}");
        }

        return changed;
    }

    private static string GetPath(ProjectInfo project) =>
        Path.Combine(project.Path, WorkspacePathUtility.ToolsFolderName, FileName);
}
