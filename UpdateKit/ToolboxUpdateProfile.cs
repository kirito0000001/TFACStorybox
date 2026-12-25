// <updatekit file="ToolboxUpdateProfile.cs" kit="1.0.0" origin="AxTools\Tools\UpdateKit" />
using System;

namespace AxTools.UpdateKit;

/// <summary>
/// 一个工具箱在更新链路上的**全部差异**。
///
/// 这七条以外，四个工具的更新行为必须完全一致（分卷拼接 / 增量 / 白名单 / 运行时闸门 / READY 握手 /
/// 通道判定 / 请求预算）。所以新增一个工具时，除了这份 profile 与工程引用，不该再动组件里任何一行 ——
/// 一旦有人想"给自己工具特判一下"，那说明这个差异应该变成 profile 上的一个字段，而不是组件里的 if。
/// </summary>
public sealed record ToolboxUpdateProfile
{
    /// <summary>更新清单与包内体检单里的稳定标识，例如 <c>GalExcleTools</c>。清单对不上它，客户端直接拒绝。</summary>
    public required string StableKey { get; init; }

    /// <summary>界面与日志里用的名字，例如 <c>TFAC剧情箱-轮椅版</c>。</summary>
    public required string DisplayName { get; init; }

    /// <summary>入口程序文件名，例如 <c>TFAC剧情箱-轮椅版.exe</c>。包内体检单与覆盖器都按它认人。</summary>
    public required string EntryExe { get; init; }

    /// <summary>Gitee 仓库 owner。</summary>
    public required string GiteeOwner { get; init; }

    /// <summary>Gitee 仓库名。</summary>
    public required string GiteeRepository { get; init; }

    /// <summary>GitHub 仓库 owner（留空 = 这个工具只有一个更新源）。</summary>
    public string? GithubOwner { get; init; }

    /// <summary>GitHub 仓库名。</summary>
    public string? GithubName { get; init; }

    /// <summary>HTTP User-Agent。带上工具标识，省得发布日志里分不清是谁在拉包。</summary>
    public required string UserAgent { get; init; }

    /// <summary>
    /// 默认本机工作目录名（<c>%LOCALAPPDATA%</c> 下）：<c>Updates</c> / <c>UpdateRunners</c> /
    /// <c>update-startup.json</c> / <c>PendingCleanup.txt</c> 都在这里面。
    /// 宿主提供 <see cref="WorkRootDirectory"/> 时只是回退值。
    /// </summary>
    public required string LocalAppDataFolder { get; init; }

    /// <summary>
    /// 可选的本机工作根绝对路径。留空沿用 <c>%LOCALAPPDATA%\{LocalAppDataFolder}</c>；
    /// 宿主（如 GalExcleTools）把它指到工作区私有目录，更新包缓存、覆盖器与启动标记就都不占系统盘。
    /// 默认缓存目录按当前 profile 实时解析，工作区切换后重新 Initialize 即可生效。
    /// </summary>
    public string? WorkRootDirectory { get; init; }

    /// <summary>客户端覆盖器在程序目录里的相对路径。</summary>
    public string UpdaterRelativePath { get; init; } = @"Scripts\热更新覆盖.ps1";

    /// <summary>镜像白名单相对路径（C# 与覆盖器读同一份规则，见 UpdateWhitelist）。</summary>
    public string WhitelistRelativePath { get; init; } = @"Scripts\update-whitelist.json";

    /// <summary>版本覆盖文件名：同一份源码编成不同版本号的产物时靠它，读版本时优先级高于程序集元数据。</summary>
    public string VersionOverrideFileName { get; init; } = "ax-app-version.json";

    /// <summary>是否支持在 Gitee / GitHub 之间切换更新源（两个坐标都配了才算）。</summary>
    public bool SupportsGithubSource =>
        !string.IsNullOrWhiteSpace(GithubOwner) && !string.IsNullOrWhiteSpace(GithubName);

    /// <summary>Gitee 仓库的 API 根。</summary>
    public string GiteeApiRoot => $"https://gitee.com/api/v5/repos/{GiteeOwner}/{GiteeRepository}";

    /// <summary>Release 页面地址（界面上「打开 Release 页面」用）。</summary>
    public string ReleasesPageUrl => $"https://gitee.com/{GiteeOwner}/{GiteeRepository}/releases";

    /// <summary>本机工作根：显式 <see cref="WorkRootDirectory"/>，否则 <c>%LOCALAPPDATA%\{LocalAppDataFolder}</c>。</summary>
    public string LocalWorkRoot => string.IsNullOrWhiteSpace(WorkRootDirectory)
        ? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LocalAppDataFolder)
        : WorkRootDirectory.Trim();
}

/// <summary>
/// 进程级的组件上下文：App 启动时 Initialize 一次，之后链路里各处直接取。
///
/// 为什么用静态而不是层层传参：<c>UpdateCacheStore</c> / <c>UpdateCleanup</c> /
/// <c>UpdateLaunchService</c> 都是由别的服务 new 出来的，一路传下去要改五六个构造函数；
/// 做成静态最省事，也不容易漏传。宿主通常启动时初始化一次；若工作根随工作区切换，
/// 重新 Initialize 即可，默认缓存目录按当前值实时解析。
/// 忘初始化会明确抛错，不会静默走到某个默认值上。
/// </summary>
public static class UpdateKitProfile
{
    private static ToolboxUpdateProfile? _current;

    /// <summary>当前进程使用的 profile。没初始化就抛错（宁可在启动时炸，也不要在更新时走错仓库）。</summary>
    public static ToolboxUpdateProfile Current => _current
        ?? throw new InvalidOperationException(
            "UpdateKit 尚未初始化：请在 App 启动时调用 UpdateKitProfile.Initialize(new ToolboxUpdateProfile{...})。");

    /// <summary>是否已初始化（测试或设计期读着玩时可以先问一句）。</summary>
    public static bool IsInitialized => _current is not null;

    /// <summary>
    /// 版本覆盖文件名，带兜底：启动早期（主窗口显示版本号）就要用，那时 profile 可能还没初始化。
    /// 其余 profile 成员都是"更新流程里才用"的，忘初始化直接抛错更安全；只有这一条不能抛。
    /// </summary>
    public static string VersionOverrideFileNameOrDefault =>
        _current?.VersionOverrideFileName ?? "ax-app-version.json";

    /// <summary>设置当前进程的 profile。同一个进程重复设置以最后一次为准。</summary>
    public static void Initialize(ToolboxUpdateProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _current = profile;
    }
}
