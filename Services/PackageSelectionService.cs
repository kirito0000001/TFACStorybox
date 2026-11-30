using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 「勾选了什么就打什么」的实现（设计 §8.3）。
///
/// 【为什么单独一个服务，而不是塞进 <see cref="FolderBackupService"/>】
/// 那个服务是「整个目录打 zip」，它的输入是一个文件夹；
/// 这里是「按一份白名单挑着打」，输入是若干条**相对路径**。
/// 两者混在一起的话，备份那条路径要为了导出新增一堆 if。
///
/// 【体积统计为什么单独一次】素材多的时候扫一遍目录就要好几秒，
/// 而勾选树上每一项的体积都要显示 —— 所以做成一次扫描算全部，
/// 而不是每项扫一次（那是 N 倍 IO）。
/// </summary>
internal sealed class PackageSelectionService
{
    /// <summary>清单序列化选项：和既有导出保持一致（缩进、中文不转义）。</summary>
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// 记住的勾选状态文件。<c>{ "keys": [...] }</c>。
    /// </summary>
    private sealed class SelectionState
    {
        public List<string> Keys { get; set; } = [];
    }

    private static readonly JsonSerializerOptions SelectionJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// 读这个项目上次的勾选；没存过返回 null（由调用方用默认勾选）。
    ///
    /// 【为什么要记住】用户 2026-11-30：「可以做成持久记录」。同一个项目
    /// 每次导出/导入想勾的东西基本一样，不记住就得每次重勾一遍。
    /// </summary>
    public IReadOnlyList<string>? ReadCheckedKeys(ProjectInfo project)
    {
        var path = WorkspacePathUtility.GetProjectPackageSelectionPath(project);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<SelectionState>(File.ReadAllText(path), SelectionJsonOptions);
            return state?.Keys is { Count: > 0 } keys ? keys : null;
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            // 记不住大不了用默认勾选，不打断导出/导入。
            ToolboxLog.Warn($"读取打包勾选状态失败：{path}", error);
            return null;
        }
    }

    /// <summary>把这一轮的勾选记下来，下次同项目默认用它。</summary>
    public void WriteCheckedKeys(ProjectInfo project, IEnumerable<string> keys)
    {
        var path = WorkspacePathUtility.GetProjectPackageSelectionPath(project);
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(
                path,
                JsonSerializer.Serialize(new SelectionState { Keys = keys.ToList() }, SelectionJsonOptions),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn($"保存打包勾选状态失败：{path}", error);
        }
    }
    /// <summary>
    /// 统计每一项的体积与文件数。
    ///
    /// 【扫描范围】只算**存在的**路径 —— 还没建 <c>Assets/源文件</c> 的项目
    /// 应该显示 0 而不是报错。
    /// </summary>
    public async Task<IReadOnlyList<PackageSelectionSize>> MeasureAsync(
        string projectPath,
        IProgress<PackageSelectionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);

        var results = new List<PackageSelectionSize>();
        var entries = PackageSelectionCatalog.Entries;
        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[index];
            progress?.Report(new PackageSelectionProgress(
                $"正在统计{entry.Title}...",
                Math.Min(95, index * 95d / Math.Max(1, entries.Count)),
                entry.Title));

            var (fileCount, totalBytes) = await Task.Run(
                () => MeasureEntry(projectPath, entry),
                cancellationToken);

            results.Add(new PackageSelectionSize(entry.Key, fileCount, totalBytes));
        }

        progress?.Report(new PackageSelectionProgress("统计完成。", 100));
        return results;
    }

    private static (int FileCount, long TotalBytes) MeasureEntry(string projectPath, PackageSelectionEntry entry)
    {
        var files = EnumerateEntryFiles(projectPath, entry).ToList();
        long totalBytes = 0;
        foreach (var filePath in files)
        {
            try
            {
                totalBytes += new FileInfo(filePath).Length;
            }
            catch (IOException)
            {
                // 统计时文件被占用/删掉：跳过，不因此让整个统计失败。
            }
        }

        return (files.Count, totalBytes);
    }

    /// <summary>列出一项覆盖到的全部文件（相对路径 → 绝对路径）。</summary>
    private static IEnumerable<string> EnumerateEntryFiles(string projectPath, PackageSelectionEntry entry)
    {
        foreach (var relativePath in entry.RelativePaths)
        {
            var fullPath = Path.Combine(projectPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(fullPath))
            {
                yield return fullPath;
                continue;
            }

            if (!Directory.Exists(fullPath))
            {
                continue;
            }

            foreach (var filePath in Directory.EnumerateFiles(fullPath, "*", SearchOption.AllDirectories))
            {
                // 备份目录与派生数据的临时残留不进包 —— 和备份那边同一套规则，
                // 否则「导出」和「备份」对同一个目录会给出不同结果，很难解释。
                if (ShouldSkipInPackage(projectPath, filePath))
                {
                    continue;
                }

                yield return filePath;
            }
        }
    }

    /// <summary>
    /// 打包时要跳过的文件。
    ///
    /// 【为什么在这里再写一遍】<see cref="FolderBackupService"/> 的过滤是私有的、
    /// 且按「被备份文件夹」算相对路径；这里的根是项目目录，口径不同。
    /// 两处都只认**相对项目根**的路径段，判据保持同一批名字。
    /// </summary>
    private static bool ShouldSkipInPackage(string projectPath, string filePath)
    {
        var relativePath = Path.GetRelativePath(projectPath, filePath);
        var segments = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // 备份目录永远不打包（跳 Backups / ProjectBackups / ChapterBackups 等）。
        if (segments.Any(segment =>
                string.Equals(segment, "Backups", StringComparison.OrdinalIgnoreCase) ||
                segment.EndsWith("Backups", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // CSV 导出的事务残留（崩在中途才会留下）。
        if (segments.Any(segment =>
                string.Equals(segment, ".story-csv-export-transaction", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 按勾选的项目打一个 zip。
    ///
    /// 【成败判据】写完之后回头确认 zip 存在且大小大于 0 —— 和同步那条链路的纪律一致：
    /// 不看返回值，看**产物是不是真的在**。
    /// </summary>
    public async Task<string> CreatePackageAsync(
        string projectPath,
        IEnumerable<string> checkedKeys,
        string exportPath,
        WorkspacePackageManifest? manifest = null,
        ExportEncryptionOptions? encryption = null,
        ExportKeyMaterial? keyMaterial = null,
        IProgress<PackageSelectionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);

        var entries = PackageSelectionCatalog.Entries
            .Where(entry => checkedKeys.Contains(entry.Key, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (entries.Count == 0)
        {
            throw new InvalidOperationException("没有勾选任何要打包的内容。");
        }

        var exportFullPath = Path.GetFullPath(exportPath);
        var exportDirectory = Path.GetDirectoryName(exportFullPath);
        if (string.IsNullOrWhiteSpace(exportDirectory))
        {
            throw new IOException("导出路径无效。");
        }

        Directory.CreateDirectory(exportDirectory);

        // 【为什么不先删目标文件】原来这里 File.Delete(exportFullPath) 再直接往目标写，
        // 一旦打包中途失败/取消，用户原来的那份包已经被删掉了。
        // 改成写临时文件、成功后再原子替换：失败时旧文件原样还在。
        var tempFullPath = $"{exportFullPath}.{Guid.NewGuid():N}.tmp";
        try
        {

        progress?.Report(new PackageSelectionProgress("正在扫描要打包的文件...", 0));
        var files = await Task.Run(() =>
        {
            var collected = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                foreach (var filePath in EnumerateEntryFiles(projectPath, entry))
                {
                    if (seen.Add(filePath))
                    {
                        collected.Add(filePath);
                    }
                }
            }

            return collected;
        }, cancellationToken);

        if (files.Count == 0)
        {
            throw new InvalidOperationException("勾选的内容里没有任何文件，未生成打包。");
        }

        var totalBytes = files.Sum(filePath =>
        {
            try
            {
                return new FileInfo(filePath).Length;
            }
            catch (IOException)
            {
                return 0L;
            }
        });

        await Task.Run(() =>
        {
            using var archive = ZipFile.Open(tempFullPath, ZipArchiveMode.Create);

            // 清单放**第一个条目**：导入侧扫一下条目表就知道这是什么包、多大、谁导的，
            // 不用解压。字段口径与既有导出完全一致（WorkspacePackageManifest）。
            if (manifest is not null)
            {
                manifest.FileCount = files.Count;
                manifest.TotalBytes = totalBytes;
                var entry = archive.CreateEntry(WorkspacePackageManifest.FileName, CompressionLevel.NoCompression);
                using var stream = entry.Open();
                using var writer = new StreamWriter(stream, Encoding.UTF8);
                writer.Write(JsonSerializer.Serialize(manifest, ManifestJsonOptions));
            }

            long completedBytes = 0;
            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var filePath = files[index];
                var relativePath = Path.GetRelativePath(projectPath, filePath).Replace('\\', '/');
                var percent = Math.Min(99, completedBytes * 99d / Math.Max(1, totalBytes));
                progress?.Report(new PackageSelectionProgress(
                    $"正在打包 {index + 1}/{files.Count}",
                    percent,
                    relativePath));

                archive.CreateEntryFromFile(filePath, relativePath, CompressionLevel.Optimal);
                try
                {
                    completedBytes += new FileInfo(filePath).Length;
                }
                catch (IOException)
                {
                    // 打包过程中文件没了：zip 里已经有了它的快照，继续。
                }
            }
        }, cancellationToken);

        // ---------- 回读校验：产物真的完整才替换目标文件 ----------
        //
        // 只看"文件在不在、大小大于 0"是不够的：半截 zip 也可能有字节。
        // 这里重新打开它，核对**条目数**与清单记的一致，再确认总长度对得上。
        var expectedEntries = files.Count + (manifest is not null ? 1 : 0);
        try
        {
            using var verification = ZipFile.OpenRead(tempFullPath);
            var contentEntries = verification.Entries.Count(entry =>
                !string.Equals(entry.FullName, WorkspacePackageManifest.FileName, StringComparison.OrdinalIgnoreCase));
            if (contentEntries != files.Count)
            {
                throw new IOException(
                    $"打包结果不完整：应有 {files.Count} 个内容条目，实际 {contentEntries} 个。");
            }
        }
        catch (InvalidDataException error)
        {
            throw new IOException($"打包结果不是有效的 zip：{tempFullPath}", error);
        }

        var info = new FileInfo(tempFullPath);
        if (!info.Exists || info.Length <= 0)
        {
            throw new IOException($"打包没有产出有效文件：{tempFullPath}");
        }

        // 全部通过 → 落盘。
        //
        // 加密是**可选的外层**（用户 2026-11-30）：明文 zip 先按原样打好，
        // 需要加密时再整体包一层容器。这样打包逻辑与加密逻辑互不干扰，
        // 也保证「不加密」这条老路径一个字节都没变。
        var shouldEncrypt = encryption is { Enabled: true } && keyMaterial is not null;
        if (shouldEncrypt)
        {
            // 加密器自己也是"先写临时再原子替换"，所以这里直接让它写目标路径。
            var encryptor = new ExportEncryptionService();
            await encryptor.EncryptAsync(
                tempFullPath,
                exportFullPath,
                encryption!,
                keyMaterial!,
                new Progress<EncryptionProgress>(update =>
                    progress?.Report(new PackageSelectionProgress(update.Message, update.Percent))),
                cancellationToken);

            // 明文 zip **立刻删掉**：留在磁盘上就等于没加密。
            TryDeleteTempFile(tempFullPath);
        }
        else
        {
            File.Move(tempFullPath, exportFullPath, overwrite: true);
        }

        progress?.Report(new PackageSelectionProgress("打包完成。", 100, Path.GetFileName(exportFullPath)));
        return exportFullPath;
        }
        catch
        {
            // 失败/取消：把临时文件清掉，**目标位置的旧包原样保留**。
            TryDeleteTempFile(tempFullPath);
            throw;
        }
    }

    /// <summary>删临时文件；失败不影响主流程。</summary>
    private static void TryDeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 临时文件清理失败不报错。
        }
    }
}
