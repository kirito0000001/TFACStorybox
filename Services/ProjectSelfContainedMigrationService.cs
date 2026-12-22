using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace GalExcleTools.Services;

/// <summary>迁移过程中的一步。</summary>
internal enum ProjectMigrationStage
{
    Scanning,
    CopyingAssets,
    CopyingDerived,
    CopyingTools,
    Verifying,
    WritingMeta,
    Done
}

/// <param name="Stage">当前阶段。</param>
/// <param name="Message">给人看的一句话。</param>
/// <param name="Percent">0~100。</param>
/// <param name="Detail">当前处理的相对路径（可选）。</param>
internal sealed record ProjectMigrationProgress(
    ProjectMigrationStage Stage,
    string Message,
    double Percent,
    string? Detail = null);

/// <summary>一个项目迁移的结果。</summary>
/// <param name="ProjectPath">项目目录。</param>
/// <param name="CopiedFileCount">复制了多少个文件。</param>
/// <param name="SkippedFileCount">因为已经复制过而跳过的文件数（可续跑）。</param>
/// <param name="DeletedPaths">按口径删掉的遗留路径（孤儿快照、函数备份等）。</param>
/// <param name="Duration">耗时。</param>
internal sealed record ProjectMigrationResult(
    string ProjectPath,
    int CopiedFileCount,
    int SkippedFileCount,
    IReadOnlyList<string> DeletedPaths,
    TimeSpan Duration)
{
    public string Summary =>
        $"复制 {CopiedFileCount} 个文件（跳过已存在 {SkippedFileCount} 个）"
        + (DeletedPaths.Count > 0 ? $"，清理 {DeletedPaths.Count} 项遗留" : string.Empty)
        + $"，耗时 {Duration.TotalSeconds:0.#} 秒";
}

/// <summary>
/// 项目自包含改造的数据迁移（施工计划第 8 步）。
///
/// 【它做什么】把「项目 + 关联素材库」这套老结构搬成「项目自包含」：
///
/// <code>
///   老：项目-xxx/{Chapters,Tools,Voice}  +  素材库-yyy/{九个分类, Tools}
///   新：项目-xxx/{Chapters,Tools,Voice,Assets,Derived}
/// </code>
///
/// 【它不做什么】**绝不删旧目录**。校验通过后把结论报出来，
/// 由人确认后再手动删（用户 2026-11-30 定：迁移由人手动执行和确认）。
/// 这条是刻意的：3.7G 的素材删错了没有后悔药。
///
/// 【可续跑】所有复制都「目标已存在且大小一致就跳过」。
/// 中途中断（断电、手滑关窗口）重跑一次就接着来，不会重复拷几 G。
///
/// 【校验】逐个文件比对大小 + SHA-256。任何一项对不上就**立即停住**并报出是哪个文件，
/// 不继续、不写 meta。这是「复制 → 校验 → 保存设置 → 删旧」里的前两步。
/// </summary>
internal sealed class ProjectSelfContainedMigrationService
{
    /// <summary>
    /// 素材库的分类文件夹名。
    ///
    /// 【主工程里它是唯一清单】正常情况下这份清单只在
    /// <see cref="WorkspacePathUtility.AssetLibraryCategoryFolderNames"/> 里有一份，
    /// 这里转发过去，避免漂移。
    ///
    /// 【独立跑迁移时】迁移执行器是一个不引 WinUI 的小控制台程序，
    /// 它链接不了整个 <c>WorkspacePathUtility</c>（那条依赖链会拖进
    /// AssetLibraryModels → PortraitCanvasGuidePresets → CharacterLayerAssetService …）。
    /// 所以那段用 <c>MIGRATION_STANDALONE</c> 给一份等价清单。
    /// 加分类时**两处都要改** —— 已经有
    /// <c>Scripts/Test-AssetLibraryCategories.ps1</c> 做数量断言兜底。
    /// </summary>
#if MIGRATION_STANDALONE
    private static readonly string[] AssetCategoryFolderNames =
    [
        "背景图", "道具图片", "立绘", "音乐", "环境音", "特殊音效", "函数", "角色滤镜", "视频"
    ];
#else
    private static IReadOnlyList<string> AssetCategoryFolderNames =>
        WorkspacePathUtility.AssetLibraryCategoryFolderNames;
#endif

    /// <summary>可丢弃派生数据的根。<c>&lt;项目&gt;/Derived</c>。</summary>
    private static string GetDerivedFolderPath(string projectPath)
    {
        return Path.Combine(projectPath, "Derived");
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,

        // 保持和现有 meta 一致的转义风格：中文写成 \uXXXX（老文件就是这么存的）。
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default
    };

    /// <summary>
    /// 迁移一个项目。
    /// </summary>
    /// <param name="projectPath">项目目录的绝对路径。</param>
    /// <param name="assetLibraryPath">它关联的素材库目录；没有就传 null。</param>
    /// <param name="workspaceRoot">工作区根（用来清理漂移的 Tools/）。</param>
    public ProjectMigrationResult Migrate(
        string projectPath,
        string? assetLibraryPath,
        string workspaceRoot,
        IProgress<ProjectMigrationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

        var startedAt = DateTime.Now;
        var project = new DirectoryInfo(projectPath);
        if (!project.Exists)
        {
            throw new DirectoryNotFoundException($"项目目录不存在：{projectPath}");
        }

        var copied = 0;
        var skipped = 0;
        var deleted = new List<string>();

        // 已经迁过就不再做：判据和代码里的读时判断一致（看 Assets/ 在不在）。
        var assetsFolderPath = Path.Combine(projectPath, "Assets");
        if (Directory.Exists(assetsFolderPath) &&
            File.Exists(Path.Combine(projectPath, "Tools", "asset-index.json")))
        {
            progress?.Report(new ProjectMigrationProgress(
                ProjectMigrationStage.Done, "该项目已经是新结构，跳过。", 100));
            return new ProjectMigrationResult(projectPath, 0, 0, [], DateTime.Now - startedAt);
        }

        // ---------- 1. 扫描 ----------
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new ProjectMigrationProgress(
            ProjectMigrationStage.Scanning, "正在清点要搬的东西...", 0));

        var assetCategories = CollectAssetCategorySources(assetLibraryPath);
        var derivedMoves = BuildDerivedMoves(projectPath, assetLibraryPath, workspaceRoot);

        // ---------- 2. 素材分类 ----------
        var categoryCount = Math.Max(1, assetCategories.Count);
        for (var index = 0; index < assetCategories.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (sourceFolder, targetFolderName) = assetCategories[index];
            var targetFolder = Path.Combine(assetsFolderPath, targetFolderName);
            var percent = 2 + index * 40d / categoryCount;
            progress?.Report(new ProjectMigrationProgress(
                ProjectMigrationStage.CopyingAssets,
                $"正在复制素材：{targetFolderName}",
                percent,
                targetFolderName));

            var (c, s) = CopyDirectoryResumable(sourceFolder, targetFolder, skipSubfolders: null, cancellationToken);
            copied += c;
            skipped += s;
        }

        // ---------- 3. 派生数据 ----------
        var moveCount = Math.Max(1, derivedMoves.Count);
        for (var index = 0; index < derivedMoves.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var move = derivedMoves[index];
            var percent = 42 + index * 30d / moveCount;
            progress?.Report(new ProjectMigrationProgress(
                ProjectMigrationStage.CopyingDerived,
                $"正在复制派生数据：{Path.GetFileName(move.Target)}",
                percent,
                Path.GetFileName(move.Target)));

            var (c, s) = CopyDirectoryResumable(move.Source, move.Target, move.SkipSubfolders, cancellationToken);
            copied += c;
            skipped += s;
        }

        // ---------- 4. Tools / Chapters / Voice 原样保留 ----------
        // 这三处**不搬**：它们本来就在项目根下，位置不变。
        // 但要用整目录复制保证到新结构里一份不少 —— 见下面的校验。
        progress?.Report(new ProjectMigrationProgress(
            ProjectMigrationStage.CopyingTools,
            "整理项目私有文件...", 74));

        EnsureAssetIndex(projectPath, assetLibraryPath);

        // ---------- 5. 校验 ----------
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new ProjectMigrationProgress(
            ProjectMigrationStage.Verifying, "正在逐个文件校验（大小 + SHA-256）...", 78));

        var failures = new List<string>();
        VerifyCopies(assetCategories, assetsFolderPath, failures, cancellationToken);
        VerifyMoves(derivedMoves, failures, cancellationToken);
        if (failures.Count > 0)
        {
            throw new IOException(
                $"迁移校验失败（{failures.Count} 项）。旧目录**没有删除**，可以修好后重跑。第一项：{failures[0]}");
        }

        // ---------- 6. 写 meta ----------
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new ProjectMigrationProgress(
            ProjectMigrationStage.WritingMeta, "正在更新项目元数据...", 92));
        WriteProjectMeta(projectPath, assetLibraryPath);

        // ---------- 7. 清理按口径不要的遗留 ----------
        // 用户 2026-11-30 定：孤儿快照与函数备份直接删；响度缓存搬走。
        deleted.AddRange(DeleteObsoleteLeftovers(projectPath, workspaceRoot));

        progress?.Report(new ProjectMigrationProgress(
            ProjectMigrationStage.Done, "迁移完成（旧素材库目录保留，确认后手动删）。", 100));

        return new ProjectMigrationResult(projectPath, copied, skipped, deleted, DateTime.Now - startedAt);
    }

    /// <summary>
    /// 素材库九个分类 → <c>Assets/{分类}</c> 的对应关系。
    ///
    /// 素材库不存在（项目没关联库）时返回空 —— 那就只迁派生数据与 meta。
    /// </summary>
    private static List<(string Source, string TargetName)> CollectAssetCategorySources(string? assetLibraryPath)
    {
        var result = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(assetLibraryPath) || !Directory.Exists(assetLibraryPath))
        {
            return result;
        }

        foreach (var folderName in AssetCategoryFolderNames)
        {
            var source = Path.Combine(assetLibraryPath, folderName);
            if (Directory.Exists(source))
            {
                result.Add((source, folderName));
            }
        }

        return result;
    }

    /// <summary>
    /// 派生数据从哪搬到哪（设计 §4.5 那张表）。
    ///
    /// 只列**存在的**来源；不存在就跳过 —— 不代表有问题，
    /// 只是这个项目还没做过那类处理。
    /// </summary>
    /// <param name="SkipSubfolders">
    /// 这个来源里**不要搬**的子目录名（按名字精确匹配，任意层级）。
    ///
    /// 目前只有一处：<c>VoiceDenoise/work</c>。它是去噪的中间工作目录，
    /// 属于临时文件而不是数据（设计 §9.5 就把它列为设计瑕疵）。
    /// 2026-11-30 实测真实工作区里就躺着 9 MB 这种残留，
    /// 不排除的话会被当成"派生数据"一路搬进 Derived/。
    /// </param>
    private static List<DerivedMove> BuildDerivedMoves(
        string projectPath,
        string? assetLibraryPath,
        string workspaceRoot)
    {
        var moves = new List<DerivedMove>();
        var toolsPath = Path.Combine(projectPath, "Tools");
        var derivedPath = GetDerivedFolderPath(projectPath);

        void Add(string? source, string[]? skipSubfolders, params string[] targetParts)
        {
            if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source))
            {
                return;
            }

            var target = targetParts.Aggregate(derivedPath, Path.Combine);
            moves.Add(new DerivedMove(source, target, skipSubfolders ?? []));
        }

        // #1 语音原始版：项目/Tools/VoiceOriginals → Derived/Originals/Voice
        Add(Path.Combine(toolsPath, "VoiceOriginals"), null, "Originals", "Voice");

        // #2/#3 语音快照：项目/Tools/Backups/VoiceFormat|VoiceOrphans → Derived/Snapshots/*
        Add(Path.Combine(toolsPath, "Backups", "VoiceFormat"), null, "Snapshots", "VoiceFormat");
        Add(Path.Combine(toolsPath, "Backups", "VoiceOrphans"), null, "Snapshots", "VoiceOrphans");

        // 响度缓存：项目/Tools/VoiceLoudness → Derived/Loudness/Voice
        // （用户 2026-11-30 明确要搬，不重算）
        Add(Path.Combine(toolsPath, "VoiceLoudness"), null, "Loudness", "Voice");

        // 去噪标记：项目/Tools/VoiceDenoise → Derived/Denoise
        // ⚠️ **排除 work/**：那是临时工作目录，不是数据。
        Add(Path.Combine(toolsPath, "VoiceDenoise"), ["work"], "Denoise");

        if (!string.IsNullOrWhiteSpace(assetLibraryPath) && Directory.Exists(assetLibraryPath))
        {
            // #7 立绘原始版：素材库/Tools/PortraitOriginals → Derived/Originals/Portrait
            Add(Path.Combine(assetLibraryPath, "Tools", "PortraitOriginals"), null, "Originals", "Portrait");
        }

        // #4/#5/#6 三套漂在**工作区根**的 Tools 下，按设计 §4.5 归位。
        var rootTools = Path.Combine(workspaceRoot, "Tools");
        if (Directory.Exists(rootTools))
        {
            // BgmOriginals 下按类别（音乐/环境音/特殊音效）各一个子目录，
            // 直接整个搬进 Originals/ 即可 —— 子目录名就是类别名，和设计一致。
            var bgmOriginals = Path.Combine(rootTools, "BgmOriginals");
            if (Directory.Exists(bgmOriginals))
            {
                foreach (var kindFolder in Directory.EnumerateDirectories(bgmOriginals))
                {
                    var kindName = Path.GetFileName(kindFolder);
                    moves.Add(new DerivedMove(
                        kindFolder,
                        Path.Combine(derivedPath, "Originals", kindName),
                        []));
                }
            }

            // 视频原始版和音轨原始版在运行期放在「Assets/源文件/规整前原件」下，
            // 和上面的语音/立绘一样属于源文件原件，不放进 Derived。
            var videoArchiveRoot = Path.Combine(
                projectPath,
                "Assets",
                "源文件",
                "规整前原件",
                "视频");
            var videoOriginals = Path.Combine(rootTools, "VideoOriginals");
            if (Directory.Exists(videoOriginals))
            {
                moves.Add(new DerivedMove(videoOriginals, videoArchiveRoot, []));
            }

            var videoAudioOriginals = Path.Combine(rootTools, "VideoAudioOriginals");
            if (Directory.Exists(videoAudioOriginals))
            {
                moves.Add(new DerivedMove(
                    videoAudioOriginals,
                    Path.Combine(videoArchiveRoot, "VideoAudio"),
                    []));
            }
            // ⚠️ 直接落到 Derived/Loudness 下、**不要再套一层子目录**：
            // BgmLoudnessCacheService.ResolveCacheFile 找的是
            // `<项目>/Derived/Loudness/{类别}.json`。套一层 Assets/ 会让缓存集体失效
            // （不丢数据，但所有 BGM 的检查结果都要重量一遍）。
            Add(Path.Combine(rootTools, "BgmLoudness"), null, "Loudness");
        }

        return moves;
    }

    /// <summary>一条派生数据的搬迁：从哪到哪，以及路上要跳过的子目录。</summary>
    private sealed record DerivedMove(string Source, string Target, string[] SkipSubfolders);

    /// <summary>
    /// 复制一个目录，**目标已存在且大小一致的文件跳过**。
    ///
    /// 返回（复制数, 跳过数）。跳过是给「上次跑到一半」准备的：
    /// 重跑时几 G 的素材不会重拷一遍。
    /// </summary>
    /// <param name="skipSubfolders">按名字跳过的子目录（任意层级），见 <see cref="DerivedMove"/>。</param>
    private static (int Copied, int Skipped) CopyDirectoryResumable(
        string sourceFolder,
        string targetFolder,
        IReadOnlyCollection<string>? skipSubfolders,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(targetFolder);
        var copied = 0;
        var skipped = 0;

        foreach (var sourceFile in EnumerateFilesSkipping(sourceFolder, skipSubfolders))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = Path.GetRelativePath(sourceFolder, sourceFile);
            var targetFile = Path.Combine(targetFolder, relativePath);
            var targetDirectory = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            var sourceInfo = new FileInfo(sourceFile);
            var targetInfo = new FileInfo(targetFile);
            if (targetInfo.Exists && targetInfo.Length == sourceInfo.Length)
            {
                skipped++;
                continue;
            }

            File.Copy(sourceFile, targetFile, overwrite: true);
            copied++;
        }

        return (copied, skipped);
    }

    /// <summary>
    /// 列出一个目录下的文件，跳过指定的子目录名。
    ///
    /// <c>EnumerateFiles(AllDirectories)</c> 没法排除子目录，所以这里自己走一层：
    /// 遇到命中 <paramref name="skipSubfolders"/> 的目录就整棵剪掉。
    /// </summary>
    private static IEnumerable<string> EnumerateFilesSkipping(
        string folder,
        IReadOnlyCollection<string>? skipSubfolders)
    {
        if (skipSubfolders is not { Count: > 0 })
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                yield return file;
            }

            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly))
        {
            yield return file;
        }

        foreach (var subfolder in Directory.EnumerateDirectories(folder))
        {
            var name = Path.GetFileName(subfolder);
            if (skipSubfolders.Any(skip => string.Equals(skip, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            foreach (var file in EnumerateFilesSkipping(subfolder, skipSubfolders))
            {
                yield return file;
            }
        }
    }

    /// <summary>逐个文件比对大小与 SHA-256；对不上就记进 <paramref name="failures"/>。</summary>
    private static void VerifyCopies(
        IReadOnlyList<(string Source, string TargetName)> categories,
        string assetsFolderPath,
        List<string> failures,
        CancellationToken cancellationToken)
    {
        foreach (var (sourceFolder, targetName) in categories)
        {
            var targetFolder = Path.Combine(assetsFolderPath, targetName);
            foreach (var sourceFile in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(sourceFolder, sourceFile);
                var targetFile = Path.Combine(targetFolder, relativePath);
                VerifyOne(sourceFile, targetFile, $"{targetName}/{relativePath}", failures);
            }
        }
    }

    private static void VerifyMoves(
        IReadOnlyList<DerivedMove> moves,
        List<string> failures,
        CancellationToken cancellationToken)
    {
        foreach (var move in moves)
        {
            foreach (var sourceFile in EnumerateFilesSkipping(move.Source, move.SkipSubfolders))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(move.Source, sourceFile);
                var targetFile = Path.Combine(move.Target, relativePath);
                VerifyOne(sourceFile, targetFile, relativePath, failures);
            }
        }
    }

    private static void VerifyOne(string sourceFile, string targetFile, string label, List<string> failures)
    {
        if (!File.Exists(targetFile))
        {
            failures.Add($"{label} 缺失");
            return;
        }

        var sourceInfo = new FileInfo(sourceFile);
        var targetInfo = new FileInfo(targetFile);
        if (sourceInfo.Length != targetInfo.Length)
        {
            failures.Add($"{label} 大小不一致（{sourceInfo.Length} vs {targetInfo.Length}）");
            return;
        }

        if (!HashesEqual(sourceFile, targetFile))
        {
            failures.Add($"{label} 内容校验失败");
        }
    }

    private static bool HashesEqual(string left, string right)
    {
        using var leftStream = File.OpenRead(left);
        using var rightStream = File.OpenRead(right);
        var leftHash = SHA256.HashData(leftStream);
        var rightHash = SHA256.HashData(rightStream);
        return leftHash.AsSpan().SequenceEqual(rightHash);
    }

    /// <summary>
    /// 素材索引（标签 + 备注）落到新位置。
    ///
    /// 【老结构在哪】标签元数据老名字是 <c>asset-metadata.json</c>，
    /// 位置是**素材库**的 Tools 下（<c>AssetMetadataService</c> 的口径）。
    /// 新结构是项目级的 <c>Tools/asset-index.json</c>。
    ///
    /// 【键必须重写】标签文件的键是**相对素材库根**的路径
    /// （<c>AssetMetadataService.GetAssetKey</c>：`GetRelativePath(assetLibrary.Path, assetPath)`）。
    /// 迁移后基准变成**项目根**、素材又在 `Assets/` 下，
    /// 键从 `背景图/BG00_x.png` 变成 `Assets/背景图/BG00_x.png`。
    /// 原样拷过去的话所有键都对不上 —— 表现就是「标签全没了」。
    ///
    /// 【找不到就建空的】不能没有：代码按它读标签，缺文件会退化成"全部无标签"。
    /// </summary>
    private static void EnsureAssetIndex(string projectPath, string? assetLibraryPath)
    {
        var indexTargetPath = Path.Combine(projectPath, "Tools", "asset-index.json");
        if (File.Exists(indexTargetPath))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(indexTargetPath)!);

        // 老位置的标签文件：先项目内（键本来就是项目相对，不用改），再素材库（键要加 Assets/ 前缀）。
        var candidates = new List<(string Path, bool NeedsAssetsPrefix)>
        {
            (Path.Combine(projectPath, "Tools", "asset-metadata.json"), false)
        };
        if (!string.IsNullOrWhiteSpace(assetLibraryPath))
        {
            candidates.Add((Path.Combine(assetLibraryPath, "Tools", "asset-metadata.json"), true));
        }

        foreach (var (candidatePath, needsPrefix) in candidates)
        {
            if (!File.Exists(candidatePath))
            {
                continue;
            }

            try
            {
                var migrated = RewriteAssetIndexKeys(File.ReadAllText(candidatePath), needsPrefix);
                if (migrated is not null)
                {
                    File.WriteAllText(
                        indexTargetPath,
                        migrated,
                        new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    return;
                }
            }
            catch (Exception error) when (error is IOException or JsonException)
            {
                // 老文件坏了就继续走「建空索引」，不让它挡住迁移。
            }
        }

        File.WriteAllText(
            indexTargetPath,
            JsonSerializer.Serialize(
                new { version = 1, tags = new Dictionary<string, object>(), assets = new Dictionary<string, List<string>>() },
                JsonOptions),
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// 把老标签文件转成新结构：<c>assets</c> 的键加上 <c>Assets/</c> 前缀（需要时）。
    ///
    /// 只动键，不动 tags 定义与值顺序。解析不了返回 null，由调用方回退到空索引。
    /// </summary>
    private static string? RewriteAssetIndexKeys(string json, bool needsAssetsPrefix)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var version = root.TryGetProperty("version", out var versionElement) && versionElement.TryGetInt32(out var v)
            ? v
            : 1;

        var tags = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("tags", out var tagsElement) && tagsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var tag in tagsElement.EnumerateObject())
            {
                var color = tag.Value.ValueKind == JsonValueKind.Object &&
                            tag.Value.TryGetProperty("color", out var colorElement) &&
                            colorElement.ValueKind == JsonValueKind.String
                    ? colorElement.GetString()
                    : null;

                tags[tag.Name] = color is null
                    ? new Dictionary<string, object>()
                    : new Dictionary<string, object> { ["color"] = color };
            }
        }

        var assets = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in assetsElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var key = entry.Name.Replace('\\', '/');
                if (needsAssetsPrefix &&
                    !key.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                {
                    key = "Assets/" + key;
                }

                var values = entry.Value
                    .EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!)
                    .ToList();
                assets[key] = values;
            }
        }

        return JsonSerializer.Serialize(
            new { version, tags, assets },
            JsonOptions);
    }

    /// <summary>
    /// 改写 <c>project.meta.json</c>：删掉素材库关联字段，把小预览开关搬过来。
    ///
    /// 【为什么要改】迁移完成后素材就在项目里，那两个字段再留着会让
    /// <c>ResolveProjectAssetLibrary</c> 继续去找一个即将被删的素材库目录。
    ///
    /// 【小预览开关必须搬】它在老结构的 <c>素材库/Tools/asset-library.meta.json</c> 里。
    /// 不搬的话，删掉素材库目录就等于把用户「启用了小预览」的选择一起丢了
    /// —— 而且是静默的：界面只会突然不再显示小预览缺图提示。
    /// </summary>
    private static void WriteProjectMeta(string projectPath, string? assetLibraryPath)
    {
        var metaPath = Path.Combine(projectPath, "Tools", "project.meta.json");
        if (!File.Exists(metaPath))
        {
            return;
        }

        // 先读老素材库的 meta（可能没有）。
        var portraitPreviewEnabled = false;
        if (!string.IsNullOrWhiteSpace(assetLibraryPath))
        {
            var libraryMetaPath = Path.Combine(assetLibraryPath, "Tools", "asset-library.meta.json");
            if (File.Exists(libraryMetaPath))
            {
                try
                {
                    using var libraryDocument = JsonDocument.Parse(File.ReadAllText(libraryMetaPath));
                    if (libraryDocument.RootElement.TryGetProperty("IsPortraitPreviewEnabled", out var flag) &&
                        flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        portraitPreviewEnabled = flag.GetBoolean();
                    }
                }
                catch (JsonException)
                {
                    // 老 meta 坏了不影响迁移：按默认（不启用）处理。
                }
            }
        }

        using var document = JsonDocument.Parse(File.ReadAllText(metaPath));
        var root = document.RootElement;
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is "AssetLibraryName" or "AssetLibraryFolderName")
            {
                continue;
            }

            values[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.TryGetInt64(out var l) ? l : property.Value.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => property.Value.GetRawText()
            };
        }

        // 迁移完成的标记：代码据此判断"这是新结构"。
        values["SchemaVersion"] = 2;
        values["IsPortraitPreviewEnabled"] = portraitPreviewEnabled;

        File.WriteAllText(
            metaPath,
            JsonSerializer.Serialize(values, JsonOptions),
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// 删掉按口径不再要的遗留（用户 2026-11-30：直接删）。
    ///
    /// 只删这两类，**其他一概不碰**：
    /// <list type="bullet">
    /// <item><c>项目/Tools/VoiceOriginals_孤儿_*</c> —— 旧命名习惯的快照目录。</item>
    /// <item><c>工作区根/Tools/函数备份-*.zip</c> —— 手工函数备份。</item>
    /// </list>
    /// </summary>
    private static List<string> DeleteObsoleteLeftovers(string projectPath, string workspaceRoot)
    {
        var deleted = new List<string>();

        var toolsPath = Path.Combine(projectPath, "Tools");
        if (Directory.Exists(toolsPath))
        {
            foreach (var folder in Directory.EnumerateDirectories(toolsPath, "VoiceOriginals_孤儿_*"))
            {
                RecycleBinUtility.DeleteDirectory(folder);
                deleted.Add(folder);
            }
        }

        var rootTools = Path.Combine(workspaceRoot, "Tools");
        if (Directory.Exists(rootTools))
        {
            foreach (var file in Directory.EnumerateFiles(rootTools, "函数备份-*.zip"))
            {
                RecycleBinUtility.DeleteFile(file);
                deleted.Add(file);
            }
        }

        return deleted;
    }
}
