using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GalExcleTools.Services;

internal sealed class AppSettingsExportDocument
{
    public string Format { get; set; } = AppMaintenanceService.SettingsExportFormat;

    public int Version { get; set; } = AppMaintenanceService.SettingsExportVersion;

    public AppSettings? Settings { get; set; }

    /// <summary>画图软件的显式路径（自动探测结果不导出）。</summary>
    public Dictionary<string, string>? PaintingApps { get; set; }
}

internal sealed record AppSettingsImportResult(
    AppSettings Settings,
    Dictionary<string, string> PaintingApps);

/// <summary>
/// 整体设置页的本机维护：缓存/日志大小与清理、设置导出导入。
///
/// <para>这里只触碰应用自己的数据目录；项目文件、用户素材、同步目标永远不在这里清。</para>
/// </summary>
internal static class AppMaintenanceService
{
    public const string SettingsExportFormat = "GalExcleTools.Settings";

    public const int SettingsExportVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    public static string RoamingDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GalExcleTools");

    public static string LocalDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GalExcleTools");

    public static string LogsDirectory => Path.Combine(LocalDirectory, "Logs");

    public static string ThumbnailCacheDirectory => Path.Combine(LocalDirectory, "ThumbnailCache");

    public static string VideoPosterCacheDirectory => Path.Combine(LocalDirectory, "VideoPosters");

    /// <summary>目录体积；不存在 / 读不动都返回 0，不抛。</summary>
    public static long GetDirectorySizeBytes(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return 0;
        }

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }

        return total;
    }

    /// <summary>清空应用级缓存目录（文件永久删除，目录本身保留）。返回成功删除的文件数与字节数。</summary>
    public static (int Files, long Bytes) ClearDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return (0, 0);
        }

        var files = 0;
        long bytes = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList())
            {
                try
                {
                    var length = new FileInfo(file).Length;
                    File.Delete(file);
                    files++;
                    bytes += length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 被占用 / 没权限的单文件跳过，其余继续清。
                }
            }

            foreach (var directory in Directory
                         .EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                         .OrderByDescending(item => item.Length)
                         .ToList())
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        Directory.Delete(directory);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }

        return (files, bytes);
    }

    /// <summary>删掉运行日志的历史归档（当前正在写的 runtime.log 不动）。</summary>
    public static (int Files, long Bytes) ClearRuntimeLogArchives()
    {
        var files = 0;
        long bytes = 0;
        foreach (var archive in RuntimeLogFile.ListArchives(LogsDirectory))
        {
            try
            {
                var length = new FileInfo(archive).Length;
                File.Delete(archive);
                files++;
                bytes += length;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }

        return (files, bytes);
    }

    public static bool OpenDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ToolboxLog.Warn($"打开目录失败：{path}", error);
            return false;
        }
    }

    public static string SerializeSettingsExport(
        AppSettings settings,
        IReadOnlyDictionary<string, string>? paintingApps)
    {
        var clone = JsonSerializer.Deserialize<AppSettings>(
                        JsonSerializer.Serialize(settings, JsonOptions),
                        JsonOptions)
                    ?? new AppSettings();

        // 本机路径和运行状态不随偏好走；导入时也保留目标机器自己的值。
        clone.ProjectRootPath = null;
        clone.LastProjectPath = null;
        clone.LastModuleKey = null;
        clone.UpdateLastCheckAt = null;
        clone.UpdateLastStatus = null;

        var document = new AppSettingsExportDocument
        {
            Settings = clone,
            PaintingApps = paintingApps?.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.OrdinalIgnoreCase)
        };
        return JsonSerializer.Serialize(document, JsonOptions);
    }

    public static AppSettingsImportResult DeserializeSettingsImport(string json)
    {
        AppSettingsExportDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<AppSettingsExportDocument>(json, JsonOptions);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("这不是有效的设置文件：JSON 格式不正确。", error);
        }

        if (document is null ||
            !string.Equals(document.Format, SettingsExportFormat, StringComparison.Ordinal) ||
            document.Settings is null)
        {
            throw new InvalidDataException("这不是本工具导出的设置文件（缺少格式标识）。");
        }

        if (document.Version != SettingsExportVersion)
        {
            throw new InvalidDataException($"不支持的设置文件版本：{document.Version}。");
        }

        var paintingApps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (document.PaintingApps is not null)
        {
            foreach (var pair in document.PaintingApps)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    paintingApps[pair.Key] = pair.Value;
                }
            }
        }

        return new AppSettingsImportResult(document.Settings, paintingApps);
    }
}
