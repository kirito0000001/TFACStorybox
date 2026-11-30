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
/// 【两种模式的语义（用户明确）】
/// <list type="bullet">
/// <item><b>替换</b>：完全按包的来 —— 勾选范围内，包里没有的文件**一律删掉**。</item>
/// <item><b>合并</b>：只补目标里没有的文件，已存在的一律不动。</item>
/// </list>
/// 所以「想保留目标里的东西」就必须走合并；替换是"让目标等于包"。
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
                var relativePath = entry.FullName.Replace('\\', '/').TrimStart('/');
                var targetFile = Path.Combine(stagingRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
                var targetDirectory = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                entry.ExtractToFile(targetFile, overwrite: true);
                copiedBytes += entry.Length;
                progress?.Report(new ProjectPackageImportProgress(
                    $"正在解压 {index + 1}/{entries.Count}",
                    Math.Min(60, copiedBytes * 60d / Math.Max(1, totalBytes)),
                    relativePath));
            }

            // ---------- 第二步：把内容写进目标（**先写，不删任何东西**）----------
            //
            // 顺序是刻意这样的（用户 2026-11-30 明确：等到完全替换完成才删多余的）。
            // 先删后写的话，中途断电/关机就会留下一个被掏空的项目。
            // 现在的顺序下，任何时刻中断，目标里至少是"旧的 + 新的"，不会丢。
            progress?.Report(new ProjectPackageImportProgress("正在写入…", 62));

            // 包里有哪些文件（相对项目根、正斜杠），删多余文件时要用。
            var packageRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var written = 0;
            var skipped = 0;
            var staged = 0;
            foreach (var file in Directory.EnumerateFiles(stagingRoot, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(stagingRoot, file);
                var normalizedRelativePath = relativePath.Replace(Path.DirectorySeparatorChar, '/');
                packageRelativePaths.Add(normalizedRelativePath);

                var targetFile = Path.Combine(projectPath, relativePath);
                var targetDirectory = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                // 合并模式：已存在的**一律不动**（用户明确：要保留就走合并）。
                if (!replaceMode && File.Exists(targetFile))
                {
                    skipped++;
                    staged++;
                    continue;
                }

                File.Copy(file, targetFile, overwrite: true);
                written++;
                staged++;
                progress?.Report(new ProjectPackageImportProgress(
                    $"正在写入 {staged}/{entries.Count}",
                    62 + staged * 18d / Math.Max(1, entries.Count),
                    normalizedRelativePath));
            }

            // ---------- 第三步：校验写入结果（大小对一遍）----------
            progress?.Report(new ProjectPackageImportProgress("正在校验写入结果…", 82));
            var failures = new List<string>();
            foreach (var relativePath in packageRelativePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stagedFile = Path.Combine(stagingRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
                var targetFile = Path.Combine(projectPath, relativePath.Replace('/', Path.DirectorySeparatorChar));

                if (!File.Exists(targetFile))
                {
                    failures.Add($"{relativePath} 缺失");
                    continue;
                }

                // 合并模式下已存在文件是被跳过的，不该拿来比大小 —— 只在替换模式做严格比对。
                if (replaceMode &&
                    new FileInfo(stagedFile).Length != new FileInfo(targetFile).Length)
                {
                    failures.Add($"{relativePath} 大小不一致");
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
            return new ProjectPackageImportResult(written, deleted, replaceMode, projectPath);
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

                File.Delete(file);
                deleted++;
            }
        }

        return deleted;
    }

    private static bool IsDirectoryEntry(string fullName)
    {
        return fullName.EndsWith('/') || fullName.EndsWith('\\');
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
