using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>拖入导入的进度。</summary>
/// <param name="Message">主文案（显示在进度条上方）。</param>
/// <param name="Detail">细节（当前在拷哪个文件）。</param>
/// <param name="Percent">0~100。</param>
internal sealed record SourceImportProgress(string Message, string Detail, double Percent);

/// <summary>拖入导入的结果。</summary>
/// <param name="FileCount">成功送进目标目录的文件数（含文件夹里的）。</param>
/// <param name="FolderCount">成功送进来的文件夹数。</param>
/// <param name="Failures">没搬成的（路径 + 原因），用来提示和写日志。</param>
internal sealed record SourceImportResult(
    int FileCount,
    int FolderCount,
    IReadOnlyList<SourceImportFailure> Failures)
{
    public bool HasImported => FileCount > 0 || FolderCount > 0;
}

/// <summary>一个没搬成的项。</summary>
internal sealed record SourceImportFailure(string Path, string Reason);

/// <summary>
/// 一次导入的清单：在**落盘之前**算好，用来决定"要不要显示进度条"。
///
/// <para>
/// 【为什么要单独拿出来】拖进一个文件夹，用户看到的是"1 项"，
/// 但进度条要按里面的文件数算 —— 不先展开就永远停在 0%。
/// 而算清单要枚举目录，不能算两遍：调用方先 <see cref="SourceImportService.PrepareImportAsync"/>
/// 拿到它，再 <see cref="SourceImportService.ImportAsync"/> 复用同一份。
/// </para>
/// <para>
/// 【空文件夹也留在清单里】它是用户整理结构的一部分，不能因为没文件就当没有。
/// </para>
/// </summary>
internal sealed class SourceImportPlan
{
    internal SourceImportPlan(
        IReadOnlyList<(string Path, bool IsDirectory, long Size)> entries,
        IReadOnlyList<SourceImportFailure> failures,
        long totalBytes,
        int totalItems,
        int totalFileCount,
        int totalFolderCount)
    {
        Entries = entries;
        Failures = failures;
        TotalBytes = totalBytes;
        TotalItems = totalItems;
        TotalFileCount = totalFileCount;
        TotalFolderCount = totalFolderCount;
    }

    /// <summary>拖进来的顶层项（读作"要拷几样东西"）。</summary>
    internal IReadOnlyList<(string Path, bool IsDirectory, long Size)> Entries { get; }

    /// <summary>枚举阶段就失败的（文件已经不在、没权限）。</summary>
    internal IReadOnlyList<SourceImportFailure> Failures { get; }

    internal long TotalBytes { get; }

    /// <summary>顶层项数。**进度按它算** —— 和循环里搬的东西一一对应。</summary>
    internal int TotalItems { get; }

    /// <summary>展开之后的真实文件数（文件夹里的也算）。给提示文案用。</summary>
    internal int TotalFileCount { get; }

    /// <summary>展开之后的真实文件夹数（含顶层那些）。给提示文案用。</summary>
    internal int TotalFolderCount { get; }

    /// <summary>
    /// 这批东西值不值得显示进度条：又小又少就不值得 ——
    /// 几十个小 png 闪一下比不闪更烦。
    /// </summary>
    public bool ShouldShowProgress =>
        TotalBytes >= SourceImportService.ProgressByteThreshold ||
        TotalItems >= SourceImportService.ProgressItemThreshold;
}

/// <summary>
/// 源文件分区的拖入导入（设计见 <c>Docs/2026-12-01-源文件分区-拖入导入-设计.md</c>）。
///
/// 【和素材区导入的区别 —— 这是本服务的立身之本】
/// 素材区导入是**加工**：改名成 BG0、转 PNG、摊平进分类目录、同步剧情索引。
/// 源文件导入是**收着**：原名原样、原封不动、就落在用户当前看的那一层、不碰剧情。
/// 所以两边代码不合并 —— 合并会让素材那套 switch 的语义变形。
///
/// 【重名】按设计 §二·命名：加 <c>_2</c>、<c>_3</c>。**不覆盖、不跳过、不弹框问**。
/// 用户已经在拖了，中途弹"要不要覆盖"会把批量拖入变成弹窗地狱。
///
/// 【不做导入时查重】设计 §9.5 第 3 条，用户明确否掉。导入只管导入。
/// </summary>
internal sealed class SourceImportService
{
    /// <summary>低于这个字节数不显示进度条。</summary>
    public const long ProgressByteThreshold = 20L * 1024 * 1024;

    /// <summary>低于这个数量不显示进度条（和体积门槛是"或"的关系）。</summary>
    public const int ProgressItemThreshold = 4;

    /// <summary>
    /// 算清单：把拖进来的一批路径展开成"要拷什么"。
    ///
    /// <para>
    /// 【为什么是 async 且自带 Task.Run】用户 2026-12-01：「导入感觉好卡」——
    /// 拖一个文件夹进来时这里要枚举整棵树（上万文件就是上万次文件系统调用），
    /// 早先直接在 UI 线程同步跑，枚举期间界面完全不动，看起来像卡死。
    /// 现在整段扔到线程池，调用方 await 回来后界面一直是活的。
    /// </para>
    /// <para>
    /// 枚举本身不读内容，所以不会有额外的 IO 压力；慢的是"调用次数多"。
    /// </para>
    /// </summary>
    public Task<SourceImportPlan> PrepareImportAsync(
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        return Task.Run(() => PrepareImportCore(sourcePaths, cancellationToken), cancellationToken);
    }

    private static SourceImportPlan PrepareImportCore(
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken)
    {
        var entries = new List<(string Path, bool IsDirectory, long Size)>();
        var failures = new List<SourceImportFailure>();
        var totalBytes = 0L;
        var totalFileCount = 0;
        var totalFolderCount = 0;

        foreach (var path in sourcePaths)
        {
            // 统计大目录可能要几十秒，取消按钮在这时按下去必须真的停。
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (Directory.Exists(path))
            {
                var (bytes, fileCount, folderCount) = SafeMeasureDirectory(path, cancellationToken);
                entries.Add((path, true, bytes));
                totalBytes += bytes;
                // 顶层这个文件夹自己也算一个，其余是它里面的。
                totalFileCount += fileCount;
                totalFolderCount += folderCount + 1;
                continue;
            }

            if (File.Exists(path))
            {
                var size = SafeMeasureFile(path);
                entries.Add((path, false, size));
                totalBytes += size;
                totalFileCount++;
                continue;
            }

            failures.Add(new SourceImportFailure(path, "文件不存在或已经没有访问权限"));
        }

        return new SourceImportPlan(
            entries,
            failures,
            totalBytes,
            entries.Count,
            totalFileCount,
            totalFolderCount);
    }

    /// <summary>
    /// 按清单把东西复制到 <paramref name="targetDirectory"/>。
    ///
    /// 文件和文件夹都收：文件按原名落地，文件夹整个递归拷进去。
    /// 目标不存在会**自己建**（拖进一个还没建好的自由层目录时不该报错）。
    /// </summary>
    /// <param name="targetDirectory">落点，绝对路径，必须是源文件区里的目录。</param>
    /// <param name="plan">由 <see cref="PrepareImportAsync"/> 算好的清单。</param>
    /// <param name="progress">进度；小批量时调用方不会显示进度条。</param>
    /// <param name="cancellationToken">全局进度条上的取消按钮。</param>
    public async Task<SourceImportResult> ImportAsync(
        string targetDirectory,
        SourceImportPlan plan,
        IProgress<SourceImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.Entries.Count == 0)
        {
            return new SourceImportResult(0, 0, plan.Failures);
        }

        Directory.CreateDirectory(targetDirectory);

        // ⚠️ 整个拷贝循环必须在线程池里跑（用户 2026-12-01：「导入感觉好卡」）。
        //
        // 以前这里是 async 方法里直接 foreach + File.Copy —— 那是**同步阻塞**，
        // 跑在 UI 线程上，靠每 16 个文件 await Task.Yield() 让出一次。
        // 结果：拷一个几百兆的 psd 就硬卡几秒（一个文件都还没让出），
        // 小批量也卡是因为"让出"本身不等于"拷贝在后台"。
        //
        // Progress<T> 会自己把回调 marshal 回 UI 线程，所以进度条不受影响。
        return await Task.Run(() =>
        {
            var importedFiles = 0;
            var importedFolders = 0;
            var failures = new List<SourceImportFailure>(plan.Failures);
            var completedItems = 0;

            foreach (var (sourcePath, isDirectory, _) in plan.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    // 文件撞了在扩展名前加 _2；文件夹撞了在名字末尾加 _2（文件夹名里的点不是扩展名）。
                    var uniquePath = GetUniquePath(
                        targetDirectory,
                        Path.GetFileName(sourcePath),
                        isDirectory);

                    if (isDirectory)
                    {
                        CopyDirectoryRecursive(sourcePath, uniquePath, cancellationToken);
                        importedFolders++;
                    }
                    else
                    {
                        File.Copy(sourcePath, uniquePath);
                        importedFiles++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 一个失败不该让整批停下：拷到一半碰到占用/权限是常事，
                    // 剩下的大概率没问题，先搬完再一起报。
                    failures.Add(new SourceImportFailure(sourcePath, error.Message));
                }

                completedItems++;
                if (progress is not null)
                {
                    var percent = plan.TotalItems == 0
                        ? 100
                        : Math.Clamp(completedItems * 100d / plan.TotalItems, 0, 100);
                    var detail = $"{completedItems} / {plan.TotalItems}：{Path.GetFileName(sourcePath)}";
                    progress.Report(new SourceImportProgress("正在导入", detail, percent));
                }
            }

            return new SourceImportResult(importedFiles, importedFolders, failures);
        }, cancellationToken);
    }

    private static long SafeMeasureFile(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// 量一个目录：总字节 / 文件数 / 子目录数。
    ///
    /// 【为什么一次量三样】这三样是给不同地方用的（体积判进度条、文件数给汇总文案），
    /// 分三次枚举同一棵树就是白扫三遍 —— 以后是上万个文件的虚幻备份，这很要命。
    /// </summary>
    private static (long TotalBytes, int FileCount, int FolderCount) SafeMeasureDirectory(
        string path,
        CancellationToken cancellationToken = default)
    {
        long totalBytes = 0;
        var fileCount = 0;
        var folderCount = 0;

        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                // ⚠️ 枚举大目录本身可能要几十秒：每个文件检查一次取消，
                // 而不是等整棵树走完才响应（那时候用户已经以为程序死了）。
                cancellationToken.ThrowIfCancellationRequested();
                totalBytes += SafeMeasureFile(file);
                fileCount++;
            }

            foreach (var _ in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                folderCount++;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 量到一半没权限：已量的照用，剩下的按 0 记 —— 不值得为它整批失败。
        }

        return (totalBytes, fileCount, folderCount);
    }

    /// <summary>
    /// 递归拷贝一个目录。
    ///
    /// <para>
    /// 【为什么不判"拷到自己子目录里"】这个判断的输入是"用户拖了什么"和"当前目录"，
    /// 由调用方在**落下之前**做（<c>IsSourceDropIntoSelf</c>）——
    /// 到这里再判就晚了，而且服务层不该知道源文件区的层级结构。
    /// </para>
    /// </summary>
    private static void CopyDirectoryRecursive(
        string sourceDirectory,
        string targetDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(targetDirectory);

        foreach (var file in Directory.EnumerateFiles(sourceDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Copy(file, Path.Combine(targetDirectory, Path.GetFileName(file)));
        }

        foreach (var child in Directory.EnumerateDirectories(sourceDirectory))
        {
            CopyDirectoryRecursive(child, Path.Combine(targetDirectory, Path.GetFileName(child)), cancellationToken);
        }
    }

    /// <summary>
    /// 在 <paramref name="directory"/> 里给 <paramref name="fileName"/> 找一个不撞的名字。
    ///
    /// 规则（设计 §二·命名）：<c>洗澡中心_v3.psd</c> 撞了 → <c>洗澡中心_v3_2.psd</c>，
    /// 再撞 → <c>_3</c>。文件夹同名同理（并列，不合并）；文件夹在名字末尾加后缀，
    /// 不按扩展名拆（<c>UE5.3备份</c> → <c>UE5.3备份_2</c>）。
    /// </summary>
    public static string GetUniquePath(string directory, string fileName, bool isDirectory = false)
    {
        var candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate) && !Directory.Exists(candidate))
        {
            return candidate;
        }

        if (isDirectory)
        {
            // 文件夹名里的点不是扩展名：`UE5.3备份` 撞了必须是 `UE5.3备份_2`，
            // 不能按文件那套把后缀插到点前面变成 `UE5_2.3备份`。
            for (var index = 2; index < int.MaxValue; index++)
            {
                candidate = Path.Combine(directory, $"{fileName}_{index}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                {
                    return candidate;
                }
            }

            throw new IOException($"无法为「{fileName}」找到不重名的名字。");
        }

        // 后缀加在扩展名**之前**：`a.psd` → `a_2.psd`，不是 `a.psd_2`。
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        // 没有扩展名的文件，GetFileNameWithoutExtension 会原样返回，
        // 这时 extension 是空串，拼出来就是 `名字_2`，正好。
        if (string.IsNullOrEmpty(baseName))
        {
            // 以点开头的文件（`.gitignore`）：整串都是名字，不是扩展名。
            baseName = fileName;
            extension = string.Empty;
        }

        for (var index = 2; index < int.MaxValue; index++)
        {
            candidate = Path.Combine(directory, $"{baseName}_{index}{extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        // 理论上到不了这里（int.MaxValue 个同名）。
        throw new IOException($"无法为「{fileName}」找到不重名的名字。");
    }
}
