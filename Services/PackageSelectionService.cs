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
/// 「勾选树上勾了什么就打什么」的实现（2026-12-08 由平表改成树）。
///
/// 【为什么拆成两步】统计体积要扫盘、打包要写盘，两件事互不需要对方的中间结果：
///   · <see cref="MeasureAsync"/> 只负责把每个节点的文件数 / 体积填进树；
///   · <see cref="CreatePackageAsync"/> 只吃**已经展开好的相对路径**。
/// 展开（全选 / 半选 / 未选）是 <see cref="PackageSelectionState"/> 的事，
/// 导出与导入删除范围共用它 —— 这样"界面勾了什么"和"实际动了什么"只有一份解释。
///
/// 【体积为什么不按子项重叠】父节点只统计直属文件（不递归），子项自己算自己的：
/// 源文件那 19 GB 全落在子目录上，父项不会和子项重叠。
/// </summary>
internal sealed class PackageSelectionService
{
    /// <summary>
    /// 打包时每次读写的块大小。1 MB 是「够大不至于系统调用太碎」和
    /// 「够小以至于取消能在一瞬间被看到」之间的折中：
    /// 真正的取消延迟上限就是「压缩一块」的时间。
    /// </summary>
    private const int BufferSize = 1024 * 1024;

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

    /// <summary>把这一轮的勾选记下来，下次同项目默认用它。传进来的是**规范化后**的 key。</summary>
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
    /// 统计每个节点的文件数与体积，填进树里。
    ///
    /// 【口径】有子项的节点只算 <see cref="PackageNode.OwnPaths"/> 的**直属文件**（不递归）；
    /// 叶子递归统计自己的 OwnPaths。最后 <see cref="PackageTreeStats.Aggregate"/> 把子项合进父项。
    /// </summary>
    public async Task MeasureAsync(
        string projectPath,
        PackageTree tree,
        IProgress<PackageSelectionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(tree);

        var nodes = tree.DisplayNodes;
        for (var index = 0; index < nodes.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = nodes[index];
            progress?.Report(new PackageSelectionProgress(
                $"正在统计{node.Title}…",
                Math.Min(95, index * 95d / Math.Max(1, nodes.Count)),
                node.Title));

            await Task.Run(() => MeasureNode(projectPath, node), cancellationToken);
        }

        PackageTreeStats.Aggregate(tree.Root);
        progress?.Report(new PackageSelectionProgress("统计完成。", 100));
    }

    /// <summary>
    /// 按勾选展开出来的相对路径打一个 zip。
    ///
    /// 【成败判据】写完回头再打开 zip 核对**条目数**，产物真的完整才替换目标文件 ——
    /// 和同步那条链路的纪律一致：不看返回值，看产物。
    /// </summary>
    public async Task<string> CreatePackageAsync(
        string projectPath,
        IReadOnlyList<PackagePathScope> scopes,
        string exportPath,
        WorkspacePackageManifest? manifest = null,
        ExportEncryptionOptions? encryption = null,
        ExportKeyMaterial? keyMaterial = null,
        IProgress<PackageSelectionProgress>? progress = null,
        CancellationToken cancellationToken = default,
        DateTimeOffset? modifiedSince = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);
        ArgumentNullException.ThrowIfNull(scopes);

        if (scopes.Count == 0)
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

        // 写临时文件、成功后再原子替换：失败时用户原来的那份包原样还在。
        var tempFullPath = $"{exportFullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            progress?.Report(new PackageSelectionProgress("正在扫描要打包的文件...", 0));
            var files = await Task.Run(
                () => EnumerateFiles(projectPath, scopes, modifiedSince),
                cancellationToken);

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

            // 实际写进 zip 的内容条目数：在 lambda 外声明，校验时要用。
            // 它可能小于 files.Count —— 扫描之后被删掉/被独占的文件会被跳过。
            var writtenEntryCount = 0;
            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(tempFullPath, ZipArchiveMode.Create);

                // 清单放**第一个**条目：导入侧扫一下条目表就知道这是什么包、多大、谁导的。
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
                var buffer = new byte[BufferSize];
                var lastReportedPercent = -1d;
                for (var index = 0; index < files.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var filePath = files[index];
                    var relativePath = Path.GetRelativePath(projectPath, filePath).Replace('\\', '/');
                    var entryPercent = Math.Min(99, completedBytes * 99d / Math.Max(1, totalBytes));
                    progress?.Report(new PackageSelectionProgress(
                        $"正在打包 {index + 1}/{files.Count}",
                        entryPercent,
                        relativePath));
                    lastReportedPercent = entryPercent;

                    // 【为什么不用 CreateEntryFromFile】那个方法把整个文件的压缩/拷贝
                    // 关在一次 native 调用里，中途**没有任何机会**响应取消：
                    // 用户点了暂停，遇到一个几百 MB 的视频仍要干等它压完
                    //（2026-12-09 用户报「点了暂停还是等了十几秒」）。
                    // 这里自己开流、分块拷贝，每块查一次取消；同时按字节细粒度报进度。
                    var baseBytes = completedBytes;
                    var (written, entryCreated) = CopyFileIntoEntry(
                        archive,
                        filePath,
                        relativePath,
                        buffer,
                        baseBytes,
                        totalBytes,
                        cancellationToken,
                        percent =>
                        {
                            // 百分比每涨 1% 才报一次，避免大文件狂刷 UI 线程。
                            if (percent - lastReportedPercent < 1)
                            {
                                return;
                            }

                            lastReportedPercent = percent;
                            progress?.Report(new PackageSelectionProgress(
                                $"正在打包 {index + 1}/{files.Count}",
                                percent,
                                relativePath));
                        });

                    if (entryCreated)
                    {
                        writtenEntryCount++;
                    }

                    completedBytes = baseBytes + written;
                }
            }, cancellationToken);

            // ---------- 回读校验：条目数对得上才替换目标 ----------
            // 基准是「实际写进去的条目数」，不是「扫描到的文件数」：
            // 扫描之后被删掉的文件会被跳过（不写空条目），拿扫描数去比会误判成坏包。
            if (writtenEntryCount == 0)
            {
                // 一个都没写进去：包是空的，等同于失败。不能产出一个只有清单的假包。
                throw new IOException("要打包的文件在打包过程中都不见了，没有生成有效的内容。");
            }

            try
            {
                using var verification = ZipFile.OpenRead(tempFullPath);
                var contentEntries = verification.Entries.Count(entry =>
                    !string.Equals(entry.FullName, WorkspacePackageManifest.FileName, StringComparison.OrdinalIgnoreCase));
                if (contentEntries != writtenEntryCount)
                {
                    throw new IOException(
                        $"打包结果不完整：应有 {writtenEntryCount} 个内容条目，实际 {contentEntries} 个。");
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

            // 加密是可选的外层：明文 zip 先按原样打好，需要加密时再整体包一层容器。
            var shouldEncrypt = encryption is { Enabled: true } && keyMaterial is not null;
            if (shouldEncrypt)
            {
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

    /// <summary>
    /// 把展开出来的"范围 + 排除"铺成文件清单（去掉重叠、备份/本机工件、缓存与被刨掉的路径）。
    ///
    /// 【排除为什么按段算】缓存与孤儿数据有自己的勾选项；勾了「素材」不该把它们带上，
    /// 但单独勾「缓存数据」时它自己的文件必须照常进包 —— 所以排除只在这一段的枚举里生效。
    /// </summary>
    /// <summary>
    /// 把一个文件分块写进 zip 条目，每块检查一次取消。返回实际写入的字节数。
    ///
    /// 【为什么不用 <c>CreateEntryFromFile</c>】它把「打开 + 压缩 + 拷贝」关在一次
    /// native 调用里，中途没有回调点；一个 300 MB 的视频压到一半用户点取消，
    /// 也要等它压完才停（表现为「点了暂停还得等十几秒」）。
    /// 这里把循环拿回托管侧，取消延迟从「整个文件」降到「一块（1 MB）」。
    /// </summary>
    private static (long Written, bool EntryCreated) CopyFileIntoEntry(
        ZipArchive archive,
        string filePath,
        string entryName,
        byte[] buffer,
        long bytesAlreadyDone,
        long totalBytes,
        CancellationToken cancellationToken,
        Action<double>? onPercent)
    {
        FileStream source;
        try
        {
            // 素材可能正被预览/编辑器占用：共享读，不独占。
            source = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                BufferSize,
                FileOptions.SequentialScan);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 扫描之后文件没了 / 被独占：跳过这一个，不要毁掉整次导出。
            // 【注意】这种情况**不创建条目**，否则 zip 里会留一个 0 字节的假文件；
            // 调用方用 EntryCreated 决定校验时的基准条目数。
            return (0, false);
        }

        using (source)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            long written = 0;
            using var destination = entry.Open();

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = source.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }

                cancellationToken.ThrowIfCancellationRequested();
                destination.Write(buffer, 0, read);
                written += read;

                if (onPercent is not null)
                {
                    var percent = Math.Min(99, (bytesAlreadyDone + written) * 99d / Math.Max(1, totalBytes));
                    onPercent(percent);
                }
            }

            return (written, true);
        }
    }

    private static List<string> EnumerateFiles(
        string projectPath,
        IReadOnlyList<PackagePathScope> scopes,
        DateTimeOffset? modifiedSince = null)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var scope in scopes)
        {
            if (string.IsNullOrWhiteSpace(scope.RelativePath))
            {
                continue;
            }

            var fullPath = Path.Combine(projectPath, scope.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(fullPath))
            {
                if (!IsPathExcluded(projectPath, fullPath, scope.ExcludedPaths)
                    && IsModifiedSince(fullPath, modifiedSince)
                    && seen.Add(fullPath))
                {
                    files.Add(fullPath);
                }

                continue;
            }

            if (!Directory.Exists(fullPath))
            {
                continue;
            }

            foreach (var filePath in Directory.EnumerateFiles(fullPath, "*", SearchOption.AllDirectories))
            {
                if (ShouldSkipInPackage(projectPath, filePath))
                {
                    continue;
                }

                if (IsPathExcluded(projectPath, filePath, scope.ExcludedPaths))
                {
                    continue;
                }

                if (!IsModifiedSince(filePath, modifiedSince))
                {
                    continue;
                }

                if (seen.Add(filePath))
                {
                    files.Add(filePath);
                }
            }
        }

        return files;
    }

    /// <summary>
    /// 只统计「<paramref name="modifiedSince"/> 之后改过」的文件数与体积。
    ///
    /// 【为什么不复用 MeasureAsync】那条路是按树逐节点统计、还要聚合，用来做
    /// 「本次修改」的预览太重：这里只关心总数，扫一遍就够。
    /// </summary>
    public Task<(int FileCount, long TotalBytes)> MeasureModifiedSinceAsync(
        string projectPath,
        IReadOnlyList<PackagePathScope> scopes,
        DateTimeOffset? modifiedSince,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(scopes);

        return Task.Run(() =>
        {
            var files = EnumerateFiles(projectPath, scopes, modifiedSince);
            long total = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 读不到大小就当 0，不让一个坏文件毁掉整次预览。
                }
            }

            return (files.Count, total);
        }, cancellationToken);
    }

    /// <summary>
    /// 文件是不是在 <paramref name="modifiedSince"/> 之后改过。
    ///
    /// 【为什么用修改时间而不是 git】短期合作时对方可能根本没装 git；
    /// 「本次修改」只要答得出「上次导出之后我动过哪些文件」，时间就够用。
    /// 拿不到时间戳（文件刚被删/被占用）时按「改过」处理 —— 宁可多带，不要漏带。
    /// </summary>
    private static bool IsModifiedSince(string filePath, DateTimeOffset? modifiedSince)
    {
        if (modifiedSince is not { } threshold)
        {
            return true;
        }

        try
        {
            return File.GetLastWriteTimeUtc(filePath) >= threshold.UtcDateTime;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>这个文件是不是落在这段范围要刨掉的路径里（文件精确匹配，或目录前缀）。</summary>
    private static bool IsPathExcluded(
        string projectPath,
        string filePath,
        IReadOnlyList<string> excludedPaths)
    {
        if (excludedPaths.Count == 0)
        {
            return false;
        }

        var candidate = Path.GetFullPath(filePath);
        foreach (var excludedPath in excludedPaths)
        {
            var full = Path.GetFullPath(Path.Combine(
                projectPath,
                excludedPath.Replace('/', Path.DirectorySeparatorChar)));

            if (string.Equals(full, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var directoryPrefix = full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (candidate.StartsWith(directoryPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>统计一个节点自己的文件（有子项 → 直属；叶子 → 递归）。</summary>
    private static void MeasureNode(string projectPath, PackageNode node)
    {
        var recursive = !node.HasChildren;
        foreach (var relativePath in node.OwnPaths)
        {
            var fullPath = Path.Combine(projectPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(fullPath))
            {
                if (!IsPathExcluded(projectPath, fullPath, node.ExcludedPaths))
                {
                    AddFile(node, fullPath);
                }

                continue;
            }

            if (!Directory.Exists(fullPath))
            {
                continue;
            }

            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (var filePath in Directory.EnumerateFiles(fullPath, "*", option))
            {
                if (ShouldSkipInPackage(projectPath, filePath))
                {
                    continue;
                }

                if (IsPathExcluded(projectPath, filePath, node.ExcludedPaths))
                {
                    continue;
                }

                AddFile(node, filePath);
            }
        }
    }

    private static void AddFile(PackageNode node, string filePath)
    {
        long length = 0;
        try
        {
            length = new FileInfo(filePath).Length;
        }
        catch (IOException)
        {
            // 统计时文件被占用/删掉：跳过它的大小，不让整个统计失败。
        }

        node.OwnFileCount++;
        node.OwnTotalBytes += length;

        var extension = Path.GetExtension(filePath);
        if (!string.IsNullOrWhiteSpace(extension))
        {
            var key = extension.ToLowerInvariant();
            node.ExtensionCounts[key] = node.ExtensionCounts.GetValueOrDefault(key) + 1;
        }

        if (node.SampleFiles.Count < 5)
        {
            node.SampleFiles.Add(Path.GetFileName(filePath));
        }
    }

    /// <summary>
    /// 打包时要跳过的文件。
    ///
    /// 【判据分两层】
    ///   1. **备份目录**：两种模式都不进包（备份套娃），判据在这里；
    ///   2. **本机工件**：判据只有一份，见 <see cref="ExportIgnoreRules"/>。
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

        // 本机工件：同步状态、同步中间产物、AI 填表备份、语音映射的迁移备份。
        return ExportIgnoreRules.ShouldSkipLocalArtifact(relativePath);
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
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 临时文件删不掉时，至少别把导出流程搞崩。
        }
    }
}
