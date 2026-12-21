using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using LibGit2Sharp;

namespace GalExcleTools.Services;

/// <summary>
/// 素材增量包（P4）：把「清单里新增/变化的文件」打成一个可人工传输的 zip。
///
/// 【和普通导出包的区别】普通导出是「整个项目一份」，用来入伙；
/// 增量包只装「和上次导出相比变了的文件」，用来日常更新。两者共用导出页。
///
/// 【为什么基准是 git 提交】包里的 sha256 必须能对上清单；用「上次导出的提交」
/// 当基准，对方导入后清单和内容就是同一个版本，不会出现时间对了内容不对。
///
/// 【分卷】每个分卷都是**独立完整的 zip**（自带 pack.json 和这一卷的文件），
/// 而不是把一个大 zip 切成二进制块 —— 这样任何一卷都能单独校验、单独导入，
/// 传丢一卷也不用重传全部。
/// </summary>
internal sealed class AssetPackService
{
    public const string PackFormat = "TFAC-ASSET-PACK";
    public const string PackManifestEntryName = "pack.json";

    public const string SyncStateRelativePath = "Tools/.asset-sync-state.json";

    /// <summary>分卷建议值（导出页的下拉框用它）。0 = 不分卷。</summary>
    public static readonly (string Label, long Bytes)[] ChunkOptions =
    [
        ("不分卷", 0),
        ("256 MB / 卷", 256L * 1024 * 1024),
        ("512 MB / 卷", 512L * 1024 * 1024),
        ("1 GB / 卷", 1024L * 1024 * 1024),
        ("2 GB / 卷", 2L * 1024 * 1024 * 1024)
    ];

    private const int BufferSize = 1 << 20;

    private readonly AssetManifestService _manifestService = new();
    private readonly ExportEncryptionService _encryptionService = new();

    public string GetSyncStatePath(string projectPath) =>
        Path.Combine(projectPath, "Tools", ".asset-sync-state.json");

    /// <summary>
    /// 算这次要发什么：当前清单 vs「上次导出的提交」里的清单。
    ///
    /// 【没扫过清单就发不了】清单是包的目录；没有它就只能全量打包，
    /// 那是入伙包的事，不是增量包该干的。
    /// </summary>
    public AssetPackPlan BuildPlan(ProjectInfo project)
    {
        var manifest = _manifestService.ReadManifest(project.Path);
        if (manifest.Entries.Count == 0)
        {
            throw new InvalidOperationException("还没有素材清单：先在协作页「素材清单」里扫描一次。");
        }

        var baselineCommit = ReadSyncState(project.Path)?.LastExportedCommit ?? string.Empty;
        var baseline = string.IsNullOrWhiteSpace(baselineCommit)
            ? new AssetManifestFile()
            : ReadManifestAtCommit(project.Path, baselineCommit);

        var items = new List<AssetPackItem>();
        foreach (var (path, entry) in manifest.Entries)
        {
            if (baseline.Entries.TryGetValue(path, out var old)
                && old.Size == entry.Size
                && string.Equals(old.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fullPath = Path.Combine(project.Path, path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                continue;
            }

            items.Add(new AssetPackItem(path, entry.Size, entry.Sha256));
        }

        items.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        return new AssetPackPlan(baselineCommit, items);
    }

    /// <summary>
    /// 导出增量包。返回实际落盘的文件（加密后是 .tfacasset）。
    /// 导出成功后把「这次导出到的提交」记进本机状态，下次只发之后的改动。
    /// </summary>
    public AssetPackExportResult Export(
        ProjectInfo project,
        AssetPackPlan plan,
        string outputDirectory,
        long chunkBytes,
        string? passphrase,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (plan.IsEmpty)
        {
            throw new InvalidOperationException("没有要发的素材：清单和上次导出相比没有变化。");
        }

        Directory.CreateDirectory(outputDirectory);
        var headSha = GetHeadSha(project.Path) ?? string.Empty;
        if (headSha.Length == 0)
        {
            // 包里的 From/To 提交是对方对账的依据；没有提交就导出，包会没有归属。
            throw new InvalidOperationException("先提交一次再导出素材包：包要记录对应的提交。");
        }

        var parts = Partition(plan.Items, chunkBytes);
        var writtenFiles = new List<string>();

        for (var index = 0; index < parts.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var partNumber = index + 1;
            var baseName = BuildPackFileName(project, headSha, partNumber, parts.Count);
            var zipPath = Path.Combine(outputDirectory, baseName + ".zip");

            progress?.Report($"打包第 {partNumber}/{parts.Count} 卷（{parts[index].Count} 个文件）…");
            WritePartZip(
                project,
                zipPath,
                plan,
                parts[index],
                headSha,
                partNumber,
                parts.Count,
                cancellationToken);

            var finalPath = zipPath;
            if (!string.IsNullOrWhiteSpace(passphrase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report($"加密第 {partNumber}/{parts.Count} 卷…");
                var encryptedPath = Path.Combine(outputDirectory, baseName + ".tfacasset");
                _encryptionService
                    .EncryptAsync(
                        zipPath,
                        encryptedPath,
                        new ExportEncryptionOptions
                        {
                            Enabled = true,
                            Mode = ExportKeyMode.Passphrase,
                            Passphrase = passphrase
                        },
                        ExportKeyMaterial.CreatePassphrase(passphrase),
                        progress: null,
                        cancellationToken: cancellationToken)
                    .GetAwaiter()
                    .GetResult();
                AtomicFileWriter.TryDelete(zipPath);
                finalPath = encryptedPath;
            }

            writtenFiles.Add(finalPath);
        }

        WriteSyncState(project.Path, headSha);
        return new AssetPackExportResult(writtenFiles, plan.Items.Count, plan.TotalBytes);
    }

    /// <summary>
    /// 预览一个包：会新增多少、覆盖多少、跳过多少。
    ///
    /// 【预览不逐个算 hash】那样打开一个 2 GB 的包要先把所有文件读一遍；
    /// 这里用清单判断「同路径同 sha256 = 跳过」，真正的校验留到导入时做。
    /// </summary>
    public AssetPackPreview Inspect(ProjectInfo project, string packPath, byte[]? decryptionKey)
    {
        var plainZip = ResolvePlainZip(packPath, decryptionKey, out var tempZip);
        try
        {
            using var archive = ZipFile.OpenRead(plainZip);
            var pack = ReadPackManifest(archive);
            var manifest = _manifestService.ReadManifest(project.Path);

            var entries = new List<AssetPackPreviewEntry>(pack.Entries.Count);
            foreach (var entry in pack.Entries)
            {
                var action = AssetPackImportAction.Added;
                if (manifest.Entries.TryGetValue(entry.Path, out var known)
                    && string.Equals(known.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
                    && known.Size == entry.Size)
                {
                    action = AssetPackImportAction.Skipped;
                }
                else if (File.Exists(ResolveTargetPath(project.Path, entry.Path)))
                {
                    action = AssetPackImportAction.Overwritten;
                }

                entries.Add(new AssetPackPreviewEntry(entry.Path, entry.Size, action));
            }

            return new AssetPackPreview(
                pack.ProjectCode,
                pack.FromCommit,
                pack.ToCommit,
                pack.Part,
                pack.Parts,
                entries);
        }
        finally
        {
            if (!string.Equals(tempZip, packPath, StringComparison.OrdinalIgnoreCase))
            {
                AtomicFileWriter.TryDelete(tempZip);
            }
        }
    }

    /// <summary>
    /// 导入一个包：逐个校验 sha256 → 原子写入 → 成功后（可选）删除包。
    /// 中途失败会保留包，并把失败文件报出来。
    /// </summary>
    public AssetPackImportResult Import(
        ProjectInfo project,
        string packPath,
        byte[]? decryptionKey,
        bool deletePackAfterSuccess,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var plainZip = ResolvePlainZip(packPath, decryptionKey, out var tempZip);
        var added = 0;
        var overwritten = 0;
        var skipped = 0;
        var succeeded = false;
        using var transaction = new ImportFileTransaction(project.Path);
        try
        {
            using var archive = ZipFile.OpenRead(plainZip);
            var pack = ReadPackManifest(archive);

            foreach (var entry in pack.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report($"校验并写入 {entry.Path}…");

                var targetPath = ResolveTargetPath(project.Path, entry.Path);
                var zipEntry = archive.GetEntry(entry.Path)
                    ?? throw new InvalidDataException($"包里缺少文件：{entry.Path}");

                var extracted = ExtractToTemp(zipEntry);
                try
                {
                    var actualHash = HashFile(extracted);
                    if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"文件校验失败（sha256 不一致）：{entry.Path}");
                    }

                    if (File.Exists(targetPath))
                    {
                        if (string.Equals(HashFile(targetPath), actualHash, StringComparison.OrdinalIgnoreCase))
                        {
                            skipped++;
                            continue;
                        }

                        transaction.WriteFile(extracted, targetPath);
                        overwritten++;
                    }
                    else
                    {
                        transaction.WriteFile(extracted, targetPath);
                        added++;
                    }
                }
                finally
                {
                    AtomicFileWriter.TryDelete(extracted);
                }
            }

            transaction.Commit();
            succeeded = true;
        }
        catch (Exception error)
        {
            var rollbackError = transaction.Rollback();
            if (rollbackError is not null)
            {
                ToolboxLog.Error($"素材包导入失败后回滚不完整：{rollbackError}", error);
                throw new IOException($"{error.Message}\n{rollbackError}", error);
            }

            ToolboxLog.Warn($"素材增量包导入失败，已回滚本次写入：{error.Message}", error);
            throw;
        }
        finally
        {
            if (!string.Equals(tempZip, packPath, StringComparison.OrdinalIgnoreCase))
            {
                AtomicFileWriter.TryDelete(tempZip);
            }
        }

        var deleted = false;
        if (succeeded && deletePackAfterSuccess)
        {
            deleted = AtomicFileWriter.TryDelete(packPath);
        }

        return new AssetPackImportResult(added, overwritten, skipped, deleted);
    }

    // ============================== 打包 ==============================

    private void WritePartZip(
        ProjectInfo project,
        string zipPath,
        AssetPackPlan plan,
        IReadOnlyList<AssetPackItem> items,
        string headSha,
        int part,
        int parts,
        CancellationToken cancellationToken)
    {
        var temporaryPath = $"{zipPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var manifestEntry = archive.CreateEntry(PackManifestEntryName, CompressionLevel.NoCompression);
                using (var manifestStream = manifestEntry.Open())
                using (var writer = new Utf8JsonWriter(manifestStream, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    writer.WriteString("Format", PackFormat);
                    writer.WriteNumber("Version", 1);
                    writer.WriteString("ProjectCode", project.Code);
                    writer.WriteString("FromCommit", plan.BaselineCommit);
                    writer.WriteString("ToCommit", headSha);
                    writer.WriteString("CreatedAt", DateTimeOffset.Now);
                    writer.WriteNumber("Part", part);
                    writer.WriteNumber("Parts", parts);
                    writer.WriteStartArray("Entries");
                    foreach (var item in items)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("Path", item.Path);
                        writer.WriteNumber("Size", item.Size);
                        writer.WriteString("Sha256", item.Sha256);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                foreach (var item in items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var sourcePath = Path.Combine(
                        project.Path,
                        item.Path.Replace('/', Path.DirectorySeparatorChar));
                    // 素材可能正被预览占用：共享读，不独占。
                    using var source = new FileStream(
                        sourcePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite,
                        BufferSize,
                        FileOptions.SequentialScan);
                    var entry = archive.CreateEntry(item.Path, CompressionLevel.NoCompression);
                    using var destination = entry.Open();

                    // 【为什么不用 CopyTo】它把整个文件一次拷完，中途没有取消点；
                    // 一个几百 MB 的视频压到一半用户点取消，仍要等它拷完才停。
                    // 自己分块，取消延迟从「整个文件」降到「一块」。
                    var chunk = new byte[BufferSize];
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var read = source.Read(chunk, 0, chunk.Length);
                        if (read <= 0)
                        {
                            break;
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        destination.Write(chunk, 0, read);
                    }
                }
            }

            AtomicFileWriter.Replace(temporaryPath, zipPath);
        }
        catch
        {
            AtomicFileWriter.TryDelete(temporaryPath);
            throw;
        }
    }

    private static List<List<AssetPackItem>> Partition(
        IReadOnlyList<AssetPackItem> items,
        long chunkBytes)
    {
        if (chunkBytes <= 0)
        {
            return [items.ToList()];
        }

        var parts = new List<List<AssetPackItem>>();
        var current = new List<AssetPackItem>();
        long currentSize = 0;
        foreach (var item in items)
        {
            // 单个文件比卷还大时独占一卷：文件不能切，切了就不是合法素材了。
            if (current.Count > 0 && currentSize + item.Size > chunkBytes)
            {
                parts.Add(current);
                current = new List<AssetPackItem>();
                currentSize = 0;
            }

            current.Add(item);
            currentSize += item.Size;
        }

        if (current.Count > 0)
        {
            parts.Add(current);
        }

        return parts;
    }

    private static string BuildPackFileName(
        ProjectInfo project,
        string headSha,
        int part,
        int parts)
    {
        var shortSha = headSha.Length >= 7 ? headSha[..7] : "待提交";
        var code = SanitizeFileName(project.Code);
        var suffix = parts > 1 ? $"_p{part}of{parts}" : string.Empty;
        return $"素材包_{code}_{shortSha}_{DateTime.Now:yyyyMMdd_HHmm}{suffix}";
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(invalid.Contains(ch) ? '_' : ch);
        }

        return builder.Length == 0 ? "project" : builder.ToString();
    }

    // ============================== 读取包 ==============================

    private sealed record PackManifest(
        string ProjectCode,
        string FromCommit,
        string ToCommit,
        int Part,
        int Parts,
        IReadOnlyList<AssetPackItem> Entries);

    private static PackManifest ReadPackManifest(ZipArchive archive)
    {
        var entry = archive.GetEntry(PackManifestEntryName)
            ?? throw new InvalidDataException("这不是素材增量包：缺少 pack.json。");

        using var stream = entry.Open();
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;

        var format = root.TryGetProperty("Format", out var formatValue)
            ? formatValue.GetString()
            : null;
        if (!string.Equals(format, PackFormat, StringComparison.Ordinal))
        {
            throw new InvalidDataException("这不是素材增量包：格式标记不对。");
        }

        var entries = new List<AssetPackItem>();
        if (root.TryGetProperty("Entries", out var entriesValue)
            && entriesValue.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in entriesValue.EnumerateArray())
            {
                var path = item.TryGetProperty("Path", out var pathValue)
                    ? pathValue.GetString() ?? string.Empty
                    : string.Empty;
                if (path.Length == 0)
                {
                    continue;
                }

                entries.Add(new AssetPackItem(
                    path,
                    item.TryGetProperty("Size", out var sizeValue) && sizeValue.TryGetInt64(out var size)
                        ? size
                        : 0,
                    item.TryGetProperty("Sha256", out var shaValue)
                        ? shaValue.GetString() ?? string.Empty
                        : string.Empty));
            }
        }

        return new PackManifest(
            root.TryGetProperty("ProjectCode", out var code) ? code.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("FromCommit", out var from) ? from.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("ToCommit", out var to) ? to.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("Part", out var part) && part.TryGetInt32(out var partNumber) ? partNumber : 1,
            root.TryGetProperty("Parts", out var parts) && parts.TryGetInt32(out var partCount) ? partCount : 1,
            entries);
    }

    /// <summary>
    /// 加密包先解到临时目录，返回可直接读的 zip 路径；明文包原样返回。
    /// 调用方用 <paramref name="tempZip"/> 判断要不要删临时文件。
    /// </summary>
    private string ResolvePlainZip(string packPath, byte[]? decryptionKey, out string tempZip)
    {
        tempZip = packPath;
        if (!_encryptionService.IsEncryptedPackage(packPath))
        {
            return packPath;
        }

        if (decryptionKey is null || decryptionKey.Length != 32)
        {
            throw new InvalidOperationException("这个素材包是加密的，需要口令或恢复码。");
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "GalExcleTools", "AssetPack");
        Directory.CreateDirectory(tempRoot);
        tempZip = Path.Combine(tempRoot, Guid.NewGuid().ToString("N") + ".zip");
        _encryptionService
            .DecryptAsync(packPath, tempZip, decryptionKey, null, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        return tempZip;
    }

    // ============================== 文件系统 ==============================

    /// <summary>把包内路径落到项目目录，并挡住 <c>..</c> / 绝对路径（zip-slip）。</summary>
    private static string ResolveTargetPath(string projectPath, string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':'))
        {
            throw new InvalidDataException($"包内路径不是项目相对路径：{relativePath}");
        }

        var segments = normalized.Split('/');
        if (segments.Any(segment => segment == ".."))
        {
            throw new InvalidDataException($"包内路径越界：{relativePath}");
        }

        var root = Path.GetFullPath(projectPath);
        var target = Path.GetFullPath(Path.Combine(
            root,
            normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"包内路径越界：{relativePath}");
        }

        return target;
    }

    private static string ExtractToTemp(ZipArchiveEntry entry)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "GalExcleTools", "AssetPack");
        Directory.CreateDirectory(tempRoot);
        var tempPath = Path.Combine(tempRoot, Guid.NewGuid().ToString("N") + ".bin");

        try
        {
            using var input = entry.Open();
            using var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize);
            input.CopyTo(output, BufferSize);
            return tempPath;
        }
        catch
        {
            AtomicFileWriter.TryDelete(tempPath);
            throw;
        }
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, BufferSize, FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    // ============================== git / 状态 ==============================

    private AssetManifestFile ReadManifestAtCommit(string projectPath, string committish)
    {
        try
        {
            using var repo = new Repository(projectPath);
            var commit = repo.Lookup<Commit>(committish);
            var tree = commit?.Tree;
            var entry = tree?["Tools/asset-manifest.json"];
            if (entry?.Target is not Blob blob)
            {
                return new AssetManifestFile();
            }

            using var stream = blob.GetContentStream();
            using var reader = new StreamReader(stream);
            return _manifestService.ParseManifest(reader.ReadToEnd());
        }
        catch (LibGit2SharpException)
        {
            return new AssetManifestFile();
        }
    }

    private static string? GetHeadSha(string projectPath)
    {
        using var repo = new Repository(projectPath);
        return repo.Info.IsHeadUnborn ? null : repo.Head.Tip?.Sha;
    }

    private AssetSyncState? ReadSyncState(string projectPath)
    {
        var path = GetSyncStatePath(projectPath);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AssetSyncState>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteSyncState(string projectPath, string headSha)
    {
        var state = new AssetSyncState
        {
            LastExportedCommit = headSha,
            LastExportedAt = DateTimeOffset.Now
        };
        AtomicFileWriter.WriteAllText(
            GetSyncStatePath(projectPath),
            JsonSerializer.Serialize(state));
    }
}
