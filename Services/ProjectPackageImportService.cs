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
/// 项目包导入：**识别 → 勾选 → 替换/合并**（用户 2026-11-30 定的流程）。
///
/// 【两种模式的语义（用户 2026-11-30 定）】
/// <list type="bullet">
/// <item>两种模式**都覆盖同名文件** —— 包里的新版本替换目标里的旧的。</item>
/// <item><b>替换</b>：勾选范围内，包里没有的文件**删掉**（让目标等于包）。</item>
/// <item><b>合并</b>：不删任何东西，只做"同名覆盖 + 补新增"。</item>
/// </list>
/// 所以两者唯一的差别是**删不删**，不是"动不动"。
/// 想保留目标里有、包里没有的东西 → 合并；想让目标完全等于包 → 替换。
///
/// 【安全顺序】替换会删数据，所以按「先解压到临时目录做完整校验 → 再删目标范围 → 最后落位」
/// 走。任何一步失败都停在原地，目标是「宁可没导，也不要有半截」。
/// </summary>
internal sealed class ProjectPackageImportService
{
    /// <summary>包里清单条目的名字（<see cref="WorkspacePackageManifest.FileName"/>）。</summary>
    private const string ManifestEntryName = WorkspacePackageManifest.FileName;

    /// <summary>
    /// 识别一个包：读清单 + 按勾选项归类条目。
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

        // 按勾选项归类：同一组的条目数与解压后大小都加起来。
        var counters = new Dictionary<string, (int Files, long Bytes, bool HasMeta)>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            // 目录条目（以 / 或 \ 结尾）跳过；清单本身不算内容。
            if (IsDirectoryEntry(entry.FullName))
            {
                continue;
            }

            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var key = ClassifyEntry(entry.FullName);
            var isProjectMeta = entry.FullName.Replace('\\', '/')
                .EndsWith("Tools/project.meta.json", StringComparison.OrdinalIgnoreCase);

            counters.TryGetValue(key, out var current);
            counters[key] = (
                current.Files + 1,
                current.Bytes + entry.Length,
                current.HasMeta || isProjectMeta);
            totalBytes += entry.Length;
        }

        // 按清单顺序输出，界面上的顺序就稳定了。
        var groups = PackageSelectionCatalog.Entries
            .Where(entry => counters.ContainsKey(entry.Key))
            .Select(entry => new PackageEntryGroup(
                entry.Key,
                counters[entry.Key].Files,
                counters[entry.Key].Bytes,
                counters[entry.Key].HasMeta))
            .ToList();

        return new ProjectPackageInspection(manifest, groups, totalBytes);
    }

    /// <summary>
    /// 把一个条目归到哪个勾选项。
    ///
    /// 规则和 <see cref="PackageSelectionCatalog"/> 的 RelativePaths 对齐：
    ///   <c>Assets/源文件/…</c> → 源文件；<c>Assets/&lt;分类&gt;/…</c> → 该分类；
    ///   <c>Voice/…</c> → 语音；<c>Derived/…</c> → 派生；
    ///   其余（Chapters / Tools / 根下文件）→ 项目数据。
    /// </summary>
    private static string ClassifyEntry(string entryPath)
    {
        var normalized = entryPath.Replace('\\', '/').TrimStart('/');

        if (normalized.StartsWith("Assets/源文件/", StringComparison.OrdinalIgnoreCase))
        {
            return PackageSelectionCatalog.SourceFilesKey;
        }

        if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
        {
            var rest = normalized["Assets/".Length..];
            var slash = rest.IndexOf('/');
            var category = slash < 0 ? rest : rest[..slash];
            var categoryKey = "assets." + category;
            return PackageSelectionCatalog.Find(categoryKey) is not null
                ? categoryKey
                : PackageSelectionCatalog.AssetsKey;
        }

        if (normalized.StartsWith("Voice/", StringComparison.OrdinalIgnoreCase))
        {
            return PackageSelectionCatalog.VoiceKey;
        }

        if (normalized.StartsWith("Derived/", StringComparison.OrdinalIgnoreCase))
        {
            return PackageSelectionCatalog.DerivedKey;
        }

        return PackageSelectionCatalog.ProjectDataKey;
    }

    /// <summary>
    /// 执行导入。
    /// </summary>
    /// <param name="packagePath">zip 路径。</param>
    /// <param name="projectPath">导到哪个项目（同名就地导入，用户明确不新建）。</param>
    /// <param name="checkedKeys">勾选的项；只有落在这些项范围内的条目会被写入/删除。</param>
    /// <param name="replaceMode">
    /// true = 替换：勾选范围内，包里没有的文件删掉；
    /// false = 合并：只补缺失，已存在的不动。
    /// </param>
    public async Task<ProjectPackageImportResult> ImportAsync(
        string packagePath,
        string projectPath,
        IReadOnlyCollection<string> checkedKeys,
        bool replaceMode,
        IProgress<ProjectPackageImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);

        var checkedSet = checkedKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (checkedSet.Count == 0)
        {
            throw new InvalidOperationException("没有勾选任何要导入的内容。");
        }

        // 勾选项覆盖的相对根（用于"替换模式"圈定删除范围）。
        var scopeRoots = PackageSelectionCatalog.Entries
            .Where(entry => checkedSet.Contains(entry.Key))
            .SelectMany(entry => entry.RelativePaths)
            .Select(path => path.Replace('\\', '/').Trim('/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        using var archive = ZipFile.OpenRead(packagePath);

        // 只挑勾选范围内的条目（清单本身也带上，导入完目标里还是自描述的）。
        var entries = new List<ZipArchiveEntry>();
        foreach (var entry in archive.Entries)
        {
            if (IsDirectoryEntry(entry.FullName))
            {
                continue;
            }

            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                entries.Add(entry);
                continue;
            }

            if (checkedSet.Contains(ClassifyEntry(entry.FullName)))
            {
                entries.Add(entry);
            }
        }

        if (entries.Count == 0)
        {
            throw new InvalidOperationException("勾选的内容在这个包里没有任何文件。");
        }

        // ---------- 第一步：解压到临时目录（顺便把坏 zip 拦在这里）----------
        var stagingRoot = Path.Combine(
            Path.GetTempPath(),
            "GalExcleTools",
            "ProjectImport",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);

        try
        {
            long totalBytes = entries.Sum(entry => entry.Length);
            long copiedBytes = 0;
            for (var index = 0; index < entries.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[index];
                // 路径安全：zip 条目可能含 ".."，直接 Path.Combine 会写到项目外面。
                // 规范化后必须仍在暂存目录内，否则整包作废 —— 这种包不可信。
                if (!TryResolveInside(stagingRoot, entry.FullName, out var targetFile))
                {
                    throw new InvalidDataException(
                        $"包里有非法路径，已停止导入（可能是损坏或被篡改的包）：{entry.FullName}");
                }

                var targetDirectory = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                entry.ExtractToFile(targetFile, overwrite: true);

                // 解压结果必须与 zip 里记的长度一致：坏包会留下截断文件而 ExtractToFile 不一定抛。
                if (new FileInfo(targetFile).Length != entry.Length)
                {
                    throw new InvalidDataException(
                        $"解压结果不完整，已停止导入：{entry.FullName}（期望 {entry.Length}，实际 {new FileInfo(targetFile).Length}）");
                }

                copiedBytes += entry.Length;
                progress?.Report(new ProjectPackageImportProgress(
                    $"正在解压 {index + 1}/{entries.Count}",
                    Math.Min(60, copiedBytes * 60d / Math.Max(1, totalBytes)),
                    entry.FullName));
            }

            // ---------- 第二步：把内容写进目标（**先写，不删任何东西**）----------
            //
            // 顺序是刻意这样的（用户 2026-11-30 明确：等到完全替换完成才删多余的）。
            // 先删后写的话，中途断电/关机就会留下一个被掏空的项目。
            // 现在的顺序下，任何时刻中断，目标里至少是"旧的 + 新的"，不会丢。
            //
            // **用哈希判定要不要写**（用户 2026-11-30）：
            //   目标里已有且内容完全一样 → 跳过，不碰磁盘；
            //   内容不一样 → 覆盖；
            //   目标里没有 → 新增。
            // 这样大工程重复导入同一份包时几乎是瞬时的，也能给出"到底动了什么"的统计。
            progress?.Report(new ProjectPackageImportProgress("正在比对并写入…", 62));

            // 包里有哪些文件（相对项目根、正斜杠），删多余文件时要用。
            var packageRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var added = 0;
            var updated = 0;
            var unchanged = 0;
            var staged = 0;
            var stagedFiles = Directory
                .EnumerateFiles(stagingRoot, "*", SearchOption.AllDirectories)
                .ToList();

            foreach (var file in stagedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(stagingRoot, file);
                var normalizedRelativePath = relativePath.Replace(Path.DirectorySeparatorChar, '/');
                packageRelativePaths.Add(normalizedRelativePath);

                // 路径安全：条目名可能含 ".."，规范化后必须仍落在项目目录内。
                if (!TryResolveInside(projectPath, normalizedRelativePath, out var targetFile))
                {
                    throw new InvalidDataException(
                        $"包里有非法路径，已停止导入（可能是损坏或被篡改的包）：{normalizedRelativePath}");
                }

                staged++;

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

                    File.Copy(file, targetFile, overwrite: true);
                    updated++;
                    Report(staged);
                    continue;
                }

                var newDirectory = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(newDirectory))
                {
                    Directory.CreateDirectory(newDirectory);
                }

                File.Copy(file, targetFile, overwrite: false);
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
            //
            // 大小相同但内容不同是可能的（尤其是改了几个字节的文本/图片），
            // 所以这里逐文件比 SHA-256：只有哈希一致才算写对。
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

            // ---------- 第四步：确认写完之后，才删掉包里没有的多余文件 ----------
            var deleted = 0;
            if (replaceMode)
            {
                progress?.Report(new ProjectPackageImportProgress("正在清理包里没有的文件…", 92));
                deleted = await Task.Run(
                    () => DeleteFilesOutsidePackage(projectPath, scopeRoots, packageRelativePaths, cancellationToken),
                    cancellationToken);
            }

            progress?.Report(new ProjectPackageImportProgress("导入完成。", 100));
            return new ProjectPackageImportResult(added, updated, unchanged, deleted, replaceMode, projectPath);
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
        }
    }

    /// <summary>
    /// 替换模式**最后一步**：删掉勾选范围内、但包里没有的文件。
    ///
    /// 【为什么放在最后】用户 2026-11-30：「等到完全替换完成才会删除其他的」——
    /// 中途断电/关机时，目标里至少还有"旧的 + 新的"，不会变成被掏空的项目。
    ///
    /// 【边界】只看 <paramref name="scopeRoots"/> 罩住的路径；未勾选的项一概不碰。
    /// </summary>
    private static int DeleteFilesOutsidePackage(
        string projectPath,
        IReadOnlyList<string> scopeRoots,
        IReadOnlySet<string> packageRelativePaths,
        CancellationToken cancellationToken)
    {
        var deleted = 0;
        foreach (var relativeRoot in scopeRoots)
        {
            var absoluteRoot = Path.Combine(projectPath, relativeRoot.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(absoluteRoot))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(absoluteRoot, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(projectPath, file)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (packageRelativePaths.Contains(relativePath))
                {
                    continue;
                }

                RecycleBinUtility.DeleteFile(file);
                deleted++;
            }
        }

        return deleted;
    }

    private static bool IsDirectoryEntry(string fullName)
    {
        return fullName.EndsWith('/') || fullName.EndsWith('\\');
    }

    /// <summary>
    /// 把 <paramref name="entryName"/>（zip 条目名或相对路径）解析到 <paramref name="rootPath"/> 内。
    ///
    /// 【为什么必须有】zip 条目名可以是 <c>../../evil.txt</c> 或 <c>C:\Windows\x</c>，
    /// 直接 <c>Path.Combine</c> 再写就会**跑到目录外面**（zip slip）。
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
