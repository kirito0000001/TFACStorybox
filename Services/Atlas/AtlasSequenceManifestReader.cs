using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace GalExcleTools.Services.Atlas;

/// <summary>
/// 读图集工具写出来的 <c>&lt;图集名&gt;_sequence.json</c>。
///
/// 它回答的问题只有一个：**每张素材落在图集的哪个矩形里**。
/// 有了它才能在一张贴图上切出 N 个 Sprite，而不是把 N 张 PNG 各导入成一个贴图。
///
/// 和 report 一样，**只认这一轮新写的文件** —— 图集产物无法自证对应的是哪一版素材，
/// 拿到上一轮的矩形去切新图，错得没有痕迹。
/// </summary>
internal static class AtlasSequenceManifestReader
{
    /// <summary>图集名 → sequence 文件路径（和 png / json 同目录）。</summary>
    public static string GetManifestPath(string outputDirectory, string atlasName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(atlasName);
        return Path.Combine(outputDirectory, $"{atlasName}_sequence.json");
    }

    /// <summary>
    /// 读 manifest 并校验它是这一轮写的。
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// 文件不存在、不是这一轮写的、或内容读不出来。
    /// </exception>
    public static AtlasSequenceManifest Read(string manifestPath, DateTime packedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);

        if (!File.Exists(manifestPath))
        {
            throw new InvalidOperationException(
                $"图集没有写出帧表（{manifestPath}）—— 没有它就没法在贴图上切出每一格。");
        }

        if (!UnrealSyncProcessRunner.IsFreshOutput(manifestPath, packedAtUtc))
        {
            throw new InvalidOperationException(
                $"图集帧表不是本轮写出的（{manifestPath}）。"
                + "上一轮的矩形不能拿来切这一轮的图，请重打一次图集。");
        }

        AtlasSequenceManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(
                File.ReadAllText(manifestPath),
                AtlasJsonContext.Default.AtlasSequenceManifest);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"图集帧表读不出来（{manifestPath}）：{error.Message}", error);
        }

        if (manifest is null || manifest.Frames.Count == 0)
        {
            throw new InvalidOperationException($"图集帧表是空的（{manifestPath}）。");
        }

        return manifest;
    }

    /// <summary>
    /// 按序号（从 1 起）索引，方便和清单里的 <c>index</c> 对起来。
    /// </summary>
    public static IReadOnlyDictionary<int, AtlasSequenceFrame> IndexByOrdinal(
        AtlasSequenceManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var result = new Dictionary<int, AtlasSequenceFrame>(manifest.Frames.Count);
        foreach (var frame in manifest.Frames)
        {
            result[frame.Index] = frame;
        }

        return result;
    }

    /// <summary>按精灵名索引。</summary>
    public static IReadOnlyDictionary<string, AtlasSequenceFrame> IndexByName(
        AtlasSequenceManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var result = new Dictionary<string, AtlasSequenceFrame>(
            manifest.Frames.Count,
            StringComparer.OrdinalIgnoreCase);
        foreach (var frame in manifest.Frames)
        {
            if (!string.IsNullOrWhiteSpace(frame.Name))
            {
                result[frame.Name] = frame;
            }
        }

        return result;
    }
}
