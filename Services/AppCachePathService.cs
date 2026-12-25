using System;
using System.IO;
using System.Threading;

namespace GalExcleTools.Services;

/// <summary>
/// 某一次解析出来的工作区私有缓存位置。
///
/// <para>对外一次给齐整份布局，调用方要在一次操作里固定目标目录时直接持有它，
/// 不要一边算路径一边读可变的静态当前值 —— 工作区迁移可能正好发生在中间。</para>
/// </summary>
internal sealed record WorkspaceCacheLayout(
    string WorkspaceRoot,
    string DataDirectory,
    string CacheDirectory,
    string ThumbnailCacheDirectory,
    string VideoPosterCacheDirectory,
    string PythonCacheDirectory,
    string TempDirectory,
    string UpdateWorkDirectory,
    string UpdatePackagesDirectory,
    string UpdateStagingDirectory);

/// <summary>
/// 工具箱级缓存的位置（唯一口径）。
///
/// <para>项目自己的可丢弃数据（响度、图集、剧情预览等）仍放在项目内的 <c>Derived/</c>；
/// 这里收的是跨项目的工具箱缓存、处理中转和热更新工作文件。它们全部放进工作区根的
/// <c>.GalExcleTools</c>，不再写进 <c>%LOCALAPPDATA%\GalExcleTools</c> 或 <c>%TEMP%</c>。</para>
///
/// <para>这个目录不是项目：没有 <c>Tools/project.meta.json</c>，不会被项目/素材库枚举；
/// 工作区搬迁时整份跳过复制，旧目录随旧工作区一起处理。工作区换了之后缓存键里的绝对路径
/// 本来就已失效，直接在新工作区重建即可。</para>
/// </summary>
internal static class AppCachePathService
{
    /// <summary>工作区根下的工具箱私有目录名（对用户可见时带前导点，一眼看出不是项目）。</summary>
    public const string WorkspaceDataFolderName = ".GalExcleTools";

    public const string CacheFolderName = "Cache";
    public const string TempFolderName = "Temp";
    public const string UpdateWorkFolderName = "Update";
    public const string ThumbnailCacheFolderName = "ThumbnailCache";
    public const string VideoPosterFolderName = "VideoPosters";
    public const string PythonCacheFolderName = "Python";
    public const string UpdatePackagesFolderName = "Updates";
    public const string UpdateStagingFolderName = "UpdateStaging";

    private static WorkspaceCacheLayout _layout = BuildLayout(NormalizeWorkspaceRoot(null));

    public static string WorkspaceRoot => Volatile.Read(ref _layout).WorkspaceRoot;

    /// <summary>当前整份布局的快照；一次复合操作（统计/清理多个目录）只取一次，避免跨工作区混读。</summary>
    public static WorkspaceCacheLayout CurrentLayout => Volatile.Read(ref _layout);

    public static string DataDirectory => Volatile.Read(ref _layout).DataDirectory;

    public static string CacheDirectory => Volatile.Read(ref _layout).CacheDirectory;

    public static string ThumbnailCacheDirectory => Volatile.Read(ref _layout).ThumbnailCacheDirectory;

    public static string VideoPosterCacheDirectory => Volatile.Read(ref _layout).VideoPosterCacheDirectory;

    public static string PythonCacheDirectory => Volatile.Read(ref _layout).PythonCacheDirectory;

    public static string TempDirectory => Volatile.Read(ref _layout).TempDirectory;

    public static string UpdateWorkDirectory => Volatile.Read(ref _layout).UpdateWorkDirectory;

    public static string UpdatePackagesDirectory => Volatile.Read(ref _layout).UpdatePackagesDirectory;

    public static string UpdateStagingDirectory => Volatile.Read(ref _layout).UpdateStagingDirectory;

    /// <summary>把当前缓存根切到工作区；空值或坏路径回落到默认工作区（与设置服务同一口径）。</summary>
    public static void SetWorkspaceRoot(string? workspaceRoot)
    {
        var next = BuildLayout(NormalizeWorkspaceRoot(workspaceRoot));
        var current = Volatile.Read(ref _layout);
        if (string.Equals(current.WorkspaceRoot, next.WorkspaceRoot, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Volatile.Write(ref _layout, next);
    }

    /// <summary>按指定工作区算一份固定布局（后台迁移先捕获它，不随当前设置漂移）。</summary>
    public static WorkspaceCacheLayout GetLayout(string? workspaceRoot) =>
        BuildLayout(NormalizeWorkspaceRoot(workspaceRoot));

    /// <summary>在专用临时根下取一个新的 GUID 子目录路径；只算路径，不创建目录。</summary>
    public static string GetTempSubdirectoryPath(string category) =>
        Path.Combine(TempDirectory, category, Guid.NewGuid().ToString("N"));

    private static string NormalizeWorkspaceRoot(string? workspaceRoot)
    {
        var candidate = string.IsNullOrWhiteSpace(workspaceRoot)
            ? AppSettingsService.DefaultProjectRootPath
            : workspaceRoot.Trim();
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppSettingsService.DefaultProjectRootPath));
        }
    }

    private static WorkspaceCacheLayout BuildLayout(string workspaceRoot)
    {
        var dataDirectory = Path.Combine(workspaceRoot, WorkspaceDataFolderName);
        var cacheDirectory = Path.Combine(dataDirectory, CacheFolderName);
        var updateWorkDirectory = Path.Combine(dataDirectory, UpdateWorkFolderName);
        return new WorkspaceCacheLayout(
            workspaceRoot,
            dataDirectory,
            cacheDirectory,
            Path.Combine(cacheDirectory, ThumbnailCacheFolderName),
            Path.Combine(cacheDirectory, VideoPosterFolderName),
            Path.Combine(cacheDirectory, PythonCacheFolderName),
            Path.Combine(dataDirectory, TempFolderName),
            updateWorkDirectory,
            Path.Combine(updateWorkDirectory, UpdatePackagesFolderName),
            Path.Combine(updateWorkDirectory, UpdateStagingFolderName));
    }
}
