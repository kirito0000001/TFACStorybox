using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 项目包导入：**识别 → 按包建树 → 勾选 → 替换/合并**。
///
/// 【两种模式的语义】两种模式**都覆盖同名文件**（`Tools/voice-locks.json` 例外：与本地锁取并集）；差别只在结尾：
///   · <b>替换</b>：勾选范围内、包里没有的文件**删掉**（让目标等于包）；
///   · <b>合并</b>：不删任何东西，只做"同名覆盖 + 补新增"。
///
/// 【删除范围从哪来】<see cref="PackageSelectionState.ExpandPaths"/> —— 和导出打包
/// 同一个实现。树里每个节点的 OwnPaths 都写死到具体目录，所以替换模式**只会在
/// 用户勾中的那些目录里删**，绝不会出现"整片 Assets"这种宽范围。
///
/// 【写入与回滚】解压到临时目录 → 通过 <see cref="ImportFileTransaction"/> 写入并记录旧状态 →
/// SHA-256 校验 → 替换模式通过事务删除多余文件 → 提交。任一步失败都回滚；
/// 回滚本身失败时保留事务备份并在异常里带出路径。
///
/// 【语音文件锁】不随普通文件覆盖：导入时把包里的锁与本地锁取并集，替换模式也不会删除本地锁文件。
/// </summary>
internal sealed class ProjectPackageImportService
{
    /// <summary>包里清单条目的名字（<see cref="WorkspacePackageManifest.FileName"/>）。</summary>
    private const string ManifestEntryName = WorkspacePackageManifest.FileName;

    /// <summary>
    /// 识别一个包：读清单 + 按包内条目建树。
    ///
    /// 只读条目表，不解压——6 G 的包也能瞬间给出统计。
    /// </summary>
    public ProjectPackageInspection Inspect(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        // 加密容器不是 zip —— 先认出来，给调用方一个能区分的信号
        // （报"包坏了"的话，用户会以为文件损坏，其实只是要密钥）。
        var encryptor = new ExportEncryptionService();
        if (encryptor.IsEncryptedPackage(packagePath))
        {
            var header = encryptor.TryReadHeader(packagePath)
                ?? throw new InvalidDataException("这是加密包，但头部读不出来（文件可能损坏）。");
            throw new EncryptedPackageException(
                header.KdfId == ExportEncryptionService.KdfPbkdf2
                    ? "这个包用口令加密，需要输入口令才能导入。"
                    : "这个包用恢复码加密，需要输入恢复码才能导入。",
                header);
        }

        using var archive = ZipFile.OpenRead(packagePath);

        WorkspacePackageManifest? manifest = null;
        var manifestEntry = archive.Entries.FirstOrDefault(entry =>
            string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase));
        if (manifestEntry is not null)
        {
            try
            {
                using var stream = manifestEntry.Open();
                using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
                manifest = JsonSerializer.Deserialize<WorkspacePackageManifest>(reader.ReadToEnd());
            }
            catch (Exception error) when (error is IOException or JsonException)
            {
                // 清单坏了不影响后面的"按目录猜"，只是识别信息少一点。
                manifest = null;
            }
        }

        // 只收内容条目（目录条目与清单自己不算）。条目名统一成"正斜杠、无前导斜杠"。
        var rawEntries = new List<PackageArchiveEntry>();
        foreach (var entry in archive.Entries)
        {
            if (IsDirectoryEntry(entry.FullName))
            {
                continue;
            }

            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            rawEntries.Add(new PackageArchiveEntry(
                PackageArchiveLayout.NormalizePath(entry.FullName),
                entry.Length));
        }

        // 别人右键压出来的包会多一层根目录：先识别再剥掉，后面全按扁平布局处理。
        var rootPrefix = PackageArchiveLayout.DetectRootPrefix(
            rawEntries.Select(entry => entry.RelativePath).ToList());
        var entries = new List<PackageArchiveEntry>(rawEntries.Count);
        foreach (var entry in rawEntries)
        {
            var relativePath = PackageArchiveLayout.StripPrefix(entry.RelativePath, rootPrefix);
            if (relativePath.Length == 0)
            {
                continue;
            }

            entries.Add(entry with { RelativePath = relativePath });
        }

        var hasProjectMeta = entries.Any(entry =>
            entry.RelativePath.EndsWith("Tools/project.meta.json", StringComparison.OrdinalIgnoreCase));
        var tree = PackageTreeBuilder.BuildImportTree(entries, out var skippedFileCount);
        var totalBytes = entries.Sum(entry => entry.Length);

        return new ProjectPackageInspection(
            manifest,
            tree,
            rootPrefix,
            totalBytes,
            hasProjectMeta,
            skippedFileCount)
        {
            PackageRelativePaths = new HashSet<string>(
                entries.Select(entry => entry.RelativePath),
                StringComparer.OrdinalIgnoreCase)
        };
    }

    /// <summary>
    /// 执行导入。
    /// </summary>
    /// <param name="packagePath">zip 路径（加密包由调用方先解密到临时文件）。</param>
    /// <param name="projectPath">导到哪个项目（同名就地导入）。</param>
    /// <param name="selection">导入树上的勾选（写入与删除范围都从它展开）。</param>
    /// <param name="rootPrefix">识别时得到的包内根目录前缀（扁平包为空串）。</param>
    /// <param name="replaceMode">true = 替换：勾选范围内包里没有的文件删掉；false = 合并。</param>
    public async Task<ProjectPackageImportResult> ImportAsync(
        string packagePath,
        string projectPath,
        PackageSelectionState selection,
        string rootPrefix,
        bool replaceMode,
        IProgress<ProjectPackageImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(selection);

        // 勾选展开出来的目录/文件：写入只收落在这些路径下的条目，替换模式也只删这些范围。
        var scopePaths = selection.ExpandPaths();
        if (scopePaths.Count == 0)
        {
            throw new InvalidOperationException("没有勾选任何要导入的内容。");
        }

        using var archive = ZipFile.OpenRead(packagePath);
        var voiceLockExistedBefore = File.Exists(
            Path.Combine(projectPath, VoiceFileLockStore.RelativePath.Replace('/', Path.DirectorySeparatorChar)));

        var entries = new List<(ZipArchiveEntry Entry, string RelativePath)>();
        foreach (var entry in archive.Entries)
        {
            if (IsDirectoryEntry(entry.FullName))
            {
                continue;
            }

            // 清单只在识别时用，不再写进项目目录（那里没人读它）。
            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relativePath = PackageArchiveLayout.StripPrefix(
                PackageArchiveLayout.NormalizePath(entry.FullName),
                rootPrefix);
            if (relativePath.Length == 0 || !IsUnderAnyScope(relativePath, scopePaths))
            {
                continue;
            }

            entries.Add((entry, relativePath));
        }

        if (entries.Count == 0)
        {
            throw new InvalidOperationException("勾选的内容在这个包里没有任何文件。");
        }

        // ---------- 第一步：解压到临时目录（顺便把坏 zip 拦在这里）----------
        var stagingRoot = AppCachePathService.GetTempSubdirectoryPath("ProjectImport");
        Directory.CreateDirectory(stagingRoot);

        // 这几项在 Task.Run 里累加、在外面的第四步里用，所以提到 lambda 外声明。
        var packageRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        var updated = 0;
        var unchanged = 0;
        string? stagedVoiceLockFile = null;
        using var transaction = new ImportFileTransaction(projectPath);

        try
        {
            // 【为什么整段包进 Task.Run】解压、逐文件 SHA-256 比对、拷贝全是同步 IO。
            // 直接在这条 async 方法里跑等于在 UI 线程上跑：2.7GB 的包会把界面卡死，
            // 进度条也刷不出来（2026-12-11 用户报「导入之后直接卡死」）。
            await Task.Run(() =>
            {
                long totalBytes = entries.Sum(item => item.Entry.Length);
                long copiedBytes = 0;
                for (var index = 0; index < entries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (entry, relativePath) = entries[index];

                    // 路径安全：条目名可能含 ".."，规范化后必须仍在暂存目录内，否则整包作废。
                    if (!TryResolveInside(stagingRoot, relativePath, out var targetFile))
                    {
                        throw new InvalidDataException(
                            $"包里有非法路径，已停止导入（可能是损坏或被篡改的包）：{entry.FullName}");
                    }

                    var targetDirectory = Path.GetDirectoryName(targetFile);
                    if (!string.IsNullOrEmpty(targetDirectory))
                    {
                        Directory.CreateDirectory(targetDirectory);
                    }

                    // 【为什么不用 ExtractToFile】它把整个条目一次解压完，中途没有取消点：
                    // 一个几百 MB 的素材要等它写完才停得下来。这里自己分块拷贝，
                    // 每块查一次取消，取消延迟降到「一块」。
                    ExtractEntryInChunks(entry, targetFile, cancellationToken);

                    // 解压结果必须与 zip 里记的长度一致：坏包会留下截断文件。
                    if (new FileInfo(targetFile).Length != entry.Length)
                    {
                        throw new InvalidDataException(
                            $"解压结果不完整，已停止导入：{entry.FullName}（期望 {entry.Length}，实际 {new FileInfo(targetFile).Length}）");
                    }

                    copiedBytes += entry.Length;
                    progress?.Report(new ProjectPackageImportProgress(
                        $"正在解压 {index + 1}/{entries.Count}",
                        Math.Min(60, copiedBytes * 60d / Math.Max(1, totalBytes)),
                        relativePath));
                }

                // ---------- 第二步：把内容写进目标（**先写，不删任何东西**）----------
                progress?.Report(new ProjectPackageImportProgress("正在比对并写入…", 62));

                var staged = 0;
                var stagedFiles = Directory
                    .EnumerateFiles(stagingRoot, "*", SearchOption.AllDirectories)
                    .ToList();

                foreach (var file in stagedFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var relativePath = Path.GetRelativePath(stagingRoot, file);
                    var normalizedRelativePath = relativePath.Replace(Path.DirectorySeparatorChar, '/');
                    staged++;

                    // 语音文件锁不直接覆盖目标：先留在暂存区，导入成功后再与本地锁合并。
                    if (IsVoiceLockPath(normalizedRelativePath))
                    {
                        stagedVoiceLockFile = file;
                        Report(staged);
                        continue;
                    }

                    packageRelativePaths.Add(normalizedRelativePath);

                    // 路径安全：条目名可能含 ".."，规范化后必须仍落在项目目录内。
                    if (!TryResolveInside(projectPath, normalizedRelativePath, out var targetFile))
                    {
                        throw new InvalidDataException(
                            $"包里有非法路径，已停止导入（可能是损坏或被篡改的包）：{normalizedRelativePath}");
                    }

                    if (File.Exists(targetFile))
                    {
                        // 同内容 → 什么都不做。这一步既省 IO，也是"有没有改动"的判定来源。
                        if (FileSystemUtility.HashesEqual(file, targetFile))
                        {
                            unchanged++;
                            Report(staged);
                            continue;
                        }

                        var targetDirectory = Path.GetDirectoryName(targetFile);
                        if (!string.IsNullOrEmpty(targetDirectory))
                        {
                            Directory.CreateDirectory(targetDirectory);
                        }

                        transaction.WriteFile(file, targetFile);
                        updated++;
                        Report(staged);
                        continue;
                    }

                    var newDirectory = Path.GetDirectoryName(targetFile);
                    if (!string.IsNullOrEmpty(newDirectory))
                    {
                        Directory.CreateDirectory(newDirectory);
                    }

                    transaction.WriteFile(file, targetFile);
                    added++;
                    Report(staged);
                }

                void Report(int done)
                {
                    progress?.Report(new ProjectPackageImportProgress(
                        $"正在比对并写入 {done}/{stagedFiles.Count}",
                        62 + done * 18d / Math.Max(1, stagedFiles.Count),
                        null));
                }

                // ---------- 第三步：校验写入结果（**哈希**，不是大小）----------
                progress?.Report(new ProjectPackageImportProgress("正在校验写入结果（SHA-256）…", 82));
                var failures = new List<string>();
                foreach (var relativePath in packageRelativePaths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var stagedFile = Path.Combine(stagingRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
                    if (!TryResolveInside(projectPath, relativePath, out var targetFile))
                    {
                        continue;
                    }

                    if (!File.Exists(targetFile))
                    {
                        failures.Add($"{relativePath} 缺失");
                        continue;
                    }

                    if (!FileSystemUtility.HashesEqual(stagedFile, targetFile))
                    {
                        failures.Add($"{relativePath} 内容校验失败");
                    }
                }

                if (failures.Count > 0)
                {
                    // **停在这里，不删任何多余文件**：宁可留下旧文件，也不要删了却发现没写完。
                    throw new IOException(
                        $"导入校验失败（{failures.Count} 项），已停止且**没有删除任何文件**。第一项：{failures[0]}");
                }
            }, cancellationToken);

            // ---------- 第四步：确认写完之后，才删掉包里没有的多余文件 ----------
            var deleted = 0;
            if (replaceMode)
            {
                progress?.Report(new ProjectPackageImportProgress("正在清理包里没有的文件…", 92));
                deleted = await Task.Run(
                    () => DeleteFilesOutsidePackage(projectPath, scopePaths, packageRelativePaths, transaction, cancellationToken),
                    cancellationToken);
            }

            // 到这里写入、校验、替换删除全部成功；确认后才丢回滚备份。
            transaction.Commit();

            // 锁文件取并集：包里的锁合并进来，本地已有的锁始终保留；文件写失败也不影响已成功的导入。
            switch (MergeImportedVoiceLocks(projectPath, stagedVoiceLockFile, voiceLockExistedBefore))
            {
                case VoiceLockImportOutcome.Added:
                    added++;
                    break;
                case VoiceLockImportOutcome.Updated:
                    updated++;
                    break;
                case VoiceLockImportOutcome.Unchanged:
                    unchanged++;
                    break;
            }

            progress?.Report(new ProjectPackageImportProgress("导入完成。", 100));
            return new ProjectPackageImportResult(added, updated, unchanged, deleted, replaceMode, projectPath);
        }
        catch (Exception error)
        {
            var rollbackError = transaction.Rollback();
            if (rollbackError is not null)
            {
                ToolboxLog.Error($"导入失败后回滚不完整：{rollbackError}", error);
                throw new IOException($"{error.Message}\n{rollbackError}", error);
            }

            ToolboxLog.Warn($"项目包导入失败，已回滚本次写入：{error.Message}", error);
            throw;
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
        }
    }

    /// <summary>这条包内相对路径落在勾选展开出来的哪个范围里。</summary>
    private static bool IsUnderAnyScope(string relativePath, IReadOnlyList<string> scopePaths)
    {
        foreach (var scope in scopePaths)
        {
            var normalizedScope = PackageArchiveLayout.NormalizePath(scope).TrimEnd('/');
            if (normalizedScope.Length == 0)
            {
                continue;
            }

            if (string.Equals(relativePath, normalizedScope, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (relativePath.StartsWith(normalizedScope + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 替换模式**最后一步**：删掉勾选范围内、但包里没有的文件。
    ///
    /// 【为什么放在最后】用户 2026-11-30：「等到完全替换完成才会删除其他的」——
    /// 中途断电/关机时，目标里至少还有"旧的 + 新的"，不会变成被掏空的项目。
    ///
    /// 【边界】只看 <paramref name="scopeRoots"/> 罩住的路径；未勾选的项一概不碰。
    /// </summary>
    /// <summary>
    /// 替换模式下「这次会删掉多少个文件」的预演（**只统计，不删**）。
    ///
    /// 【为什么要有】替换是按包镜像：包里没有的文件都会被删。合作时对方发回来的
    /// 往往只有一个「本次修改」包（几个文件），如果误点替换，本地一个月的活儿会被清掉。
    /// 确认框里把真实数字摆出来，比一句「会被删除」有用得多。
    ///
    /// 判定口径必须和 <see cref="DeleteFilesOutsidePackage"/> **逐条一致**：
    /// 同样的范围根、同样的包内路径集合、同样只保留语音文件锁（两边都必须跳过它，
    /// 否则会出现「说删 10 个、实际删 200 个」，那比不提示更坏）。
    /// </summary>
    public int CountFilesThatReplaceWouldDelete(
        string projectPath,
        IReadOnlyList<string> scopeRoots,
        IReadOnlySet<string> packageRelativePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(scopeRoots);
        ArgumentNullException.ThrowIfNull(packageRelativePaths);

        var count = 0;
        foreach (var relativeRoot in scopeRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var normalizedRoot = PackageArchiveLayout.NormalizePath(relativeRoot).TrimEnd('/');
            if (normalizedRoot.Length == 0)
            {
                continue;
            }

            var absoluteRoot = Path.Combine(
                projectPath,
                normalizedRoot.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(absoluteRoot))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(absoluteRoot, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(projectPath, file)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (IsVoiceLockPath(relativePath))
                {
                    continue;
                }

                if (packageRelativePaths.Contains(relativePath))
                {
                    continue;
                }

                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 把一个 zip 条目分块解压到文件，每块检查一次取消。
    ///
    /// 【为什么要自己解】<c>ExtractToFile</c> 是「整个条目一次写完」，中途没有回调点，
    /// 用户点了取消也要等那个大文件解完（2026-12-09 用户报打包取消要等十几秒，
    /// 导入这边是同一类问题，一并修掉）。
    /// </summary>
    private static void ExtractEntryInChunks(
        ZipArchiveEntry entry,
        string targetFile,
        CancellationToken cancellationToken)
    {
        const int bufferSize = 1024 * 1024;
        var buffer = new byte[bufferSize];
        using var input = entry.Open();
        using var output = new FileStream(
            targetFile,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
        }
    }

    private static int DeleteFilesOutsidePackage(
        string projectPath,
        IReadOnlyList<string> scopeRoots,
        IReadOnlySet<string> packageRelativePaths,
        ImportFileTransaction transaction,
        CancellationToken cancellationToken)
    {
        var deleted = 0;
        foreach (var relativeRoot in scopeRoots)
        {
            var normalizedRoot = PackageArchiveLayout.NormalizePath(relativeRoot).TrimEnd('/');
            if (normalizedRoot.Length == 0)
            {
                continue;
            }

            var absoluteRoot = Path.Combine(projectPath, normalizedRoot.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(absoluteRoot))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(absoluteRoot, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(projectPath, file)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (IsVoiceLockPath(relativePath))
                {
                    continue;
                }

                if (packageRelativePaths.Contains(relativePath))
                {
                    continue;
                }

                transaction.DeleteFile(file);
                deleted++;
            }
        }

        return deleted;
    }

    private enum VoiceLockImportOutcome
    {
        Skipped,
        Added,
        Updated,
        Unchanged
    }

    private static bool IsVoiceLockPath(string relativePath) =>
        string.Equals(relativePath, VoiceFileLockStore.RelativePath, StringComparison.OrdinalIgnoreCase);

    private static VoiceLockImportOutcome MergeImportedVoiceLocks(
        string projectPath,
        string? stagedLockFile,
        bool lockExistedBefore)
    {
        if (stagedLockFile is null)
        {
            return VoiceLockImportOutcome.Skipped;
        }

        var store = new VoiceFileLockStore();
        var current = store.ReadFromProject(projectPath);
        var merged = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
        merged.UnionWith(store.ReadFile(stagedLockFile, projectPath));
        if (merged.Count == current.Count)
        {
            return VoiceLockImportOutcome.Unchanged;
        }

        if (!store.WriteToProject(projectPath, merged))
        {
            ToolboxLog.Warn($"导入项目时合并语音文件锁失败，本地锁保持不变：{projectPath}");
            return VoiceLockImportOutcome.Skipped;
        }

        return lockExistedBefore && current.Count > 0
            ? VoiceLockImportOutcome.Updated
            : VoiceLockImportOutcome.Added;
    }

    private static bool IsDirectoryEntry(string fullName)
    {
        return fullName.EndsWith('/') || fullName.EndsWith('\\');
    }

    /// <summary>
    /// 把 <paramref name="entryName"/>（zip 条目名或相对路径）解析到 <paramref name="rootPath"/> 内。
    ///
    /// 【为什么必须有】zip 条目名可以是 <c>../../evil.txt</c> 或 <c>C:\Windows\x</c>，
    /// 直接 <c>Path.Combine</c> 再写就会**跑到目录外面**（zip-slip）。
    /// 这里规范化后必须仍以根目录开头，否则返回 false，调用方当作"不可信的包"处理。
    /// </summary>
    private static bool TryResolveInside(string rootPath, string entryName, out string fullPath)
    {
        fullPath = string.Empty;

        var normalizedEntry = entryName.Replace('\\', '/').TrimStart('/');
        if (normalizedEntry.Length == 0)
        {
            return false;
        }

        // 绝对路径（C: / \\server）直接拒：包里不该出现。
        if (Path.IsPathRooted(normalizedEntry) || normalizedEntry.Contains(':'))
        {
            return false;
        }

        var rootFull = Path.GetFullPath(rootPath);
        var candidate = Path.GetFullPath(
            Path.Combine(rootFull, normalizedEntry.Replace('/', Path.DirectorySeparatorChar)));

        // 规范化之后必须仍在根目录之内（注意带分隔符比，避免 "C:\Proj2" 被 "C:\Proj" 前缀误判）。
        var rootWithSeparator = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理失败不影响导入结果。
        }
    }
}
