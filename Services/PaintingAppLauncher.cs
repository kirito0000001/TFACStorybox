using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace GalExcleTools.Services;

/// <summary>能把 .psd 打开的第三方画图软件。</summary>
internal enum PaintingApp
{
    /// <summary>画世界（画世界Pro）。</summary>
    Huashijie,

    Photoshop,

    /// <summary>PaintTool SAI。</summary>
    Sai
}

/// <summary>一次"用某个软件打开"的结果 —— 调用方据此决定要不要提示、提示什么。</summary>
internal enum PaintingAppOpenResult
{
    /// <summary>拉起来了。</summary>
    Opened,

    /// <summary>没挑到程序（用户取消了选择）。</summary>
    Cancelled,

    /// <summary>程序找到了但启动失败（路径失效 / 被拦，细节进 Log）。</summary>
    Failed
}

/// <summary>
/// 把文件交给指定的画图软件打开（用户 2026-12-02：PSD 右键菜单要能选「用哪个开」）。
///
/// 【为什么不是改文件关联】改 .psd 的系统关联是**机器级**的副作用，而且只能有一个默认值；
/// 用户要的是"这次用 PS 看，下次用 SAI 改"——那是**每次点的时候选**，不是改默认。
///
/// 【程序路径哪来】优先级写死在 <see cref="Resolve"/> 里：
///   1. 自己记的配置（第一次选过一次就记住，<c>%APPDATA%\GalExcleTools\painting-apps.json</c>）；
///   2. 自动探测（App Paths 注册表 / .psd 当前关联 / Program Files 下的安装目录）；
///   3. 都没有 → 让用户点一下那个 exe，然后记住。
///
/// 【为什么不塞进 settings.json】那是主窗口启动时读、改设置时**整份写回**的对象 ——
/// 这里另写一个文件就不会被那一次整份写回冲掉（同一类"全量写入互相覆盖"的坑，
/// 双开程序那次已经吃过）。
/// </summary>
internal static class PaintingAppLauncher
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>需要用户点一下 exe 时给什么样的筛选。</summary>
    private const string ExecutableFilter = ".exe";

    private static Dictionary<string, string>? _remembered;

    /// <summary>菜单里叫它什么。</summary>
    public static string DisplayName(PaintingApp app) => app switch
    {
        PaintingApp.Huashijie => "画世界",
        PaintingApp.Photoshop => "PS",
        _ => "SAI"
    };

    /// <summary>
    /// 用指定的软件打开文件。
    /// 找不到程序会让用户点一次 exe（然后记住）；用户取消就什么都不做。
    /// </summary>
    public static async Task<PaintingAppOpenResult> OpenAsync(Window? hostWindow, PaintingApp app, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return PaintingAppOpenResult.Failed;
        }

        var executable = Resolve(app);
        if (executable is null)
        {
            executable = await PickExecutableAsync(hostWindow, app);
            if (executable is null)
            {
                return PaintingAppOpenResult.Cancelled;
            }

            Remember(app, executable);
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                // 路径可能带空格，必须自己加引号（UseShellExecute 下不会替我们转义）。
                Arguments = $"\"{filePath}\"",
                UseShellExecute = true
            });
            ToolboxLog.Info($"[画图软件] 用 {DisplayName(app)} 打开：{filePath}（{executable}）");
            return PaintingAppOpenResult.Opened;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            ToolboxLog.Warn($"[画图软件] 启动 {DisplayName(app)} 失败：{executable}", error);
            return PaintingAppOpenResult.Failed;
        }
    }

    /// <summary>解析出这个软件的 exe：配置 → 自动探测。</summary>
    public static string? Resolve(PaintingApp app)
    {
        var remembered = LoadRemembered().GetValueOrDefault(app.ToString());
        if (IsExecutable(remembered))
        {
            return remembered;
        }

        var detected = app switch
        {
            PaintingApp.Photoshop => DetectPhotoshop(),
            PaintingApp.Sai => DetectSai(),
            _ => DetectHuashijie()
        };

        if (detected is not null)
        {
            ToolboxLog.Info($"[画图软件] 自动找到 {DisplayName(app)}：{detected}");
        }

        return detected;
    }

    /// <summary>设置页用：返回用户显式配置过的 exe；没配或文件已不在返回 null。</summary>
    public static string? GetConfiguredExecutablePath(PaintingApp app)
    {
        var remembered = LoadRemembered().GetValueOrDefault(app.ToString());
        return IsExecutable(remembered) ? remembered : null;
    }

    /// <summary>设置页用：把用户选择的 exe 记进配置文件（覆盖自动探测）。</summary>
    public static void SetConfiguredExecutablePath(PaintingApp app, string executablePath)
    {
        if (!IsExecutable(executablePath))
        {
            throw new InvalidOperationException("请选择存在的 .exe 程序。");
        }

        var map = LoadRemembered();
        map[app.ToString()] = executablePath;
        SaveRemembered(map);
        ToolboxLog.Info($"[画图软件] 设置页配置 {DisplayName(app)}：{executablePath}");
    }

    /// <summary>设置页用：清掉显式配置，之后恢复自动探测。</summary>
    public static void ClearConfiguredExecutablePath(PaintingApp app)
    {
        var map = LoadRemembered();
        if (map.Remove(app.ToString()))
        {
            SaveRemembered(map);
            ToolboxLog.Info($"[画图软件] 设置页清除 {DisplayName(app)} 的显式路径。");
        }
    }

    /// <summary>供设置导出使用的显式配置快照（不含自动探测结果）。</summary>
    public static Dictionary<string, string> ExportConfiguredPaths()
    {
        return new Dictionary<string, string>(LoadRemembered(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>导入或恢复默认时整份替换显式配置；非法键/失效路径直接忽略。</summary>
    public static void ReplaceConfiguredPaths(IReadOnlyDictionary<string, string>? paths)
    {
        var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (paths is not null)
        {
            foreach (var pair in paths)
            {
                if (Enum.TryParse<PaintingApp>(pair.Key, ignoreCase: true, out var app) &&
                    IsExecutable(pair.Value))
                {
                    next[app.ToString()] = pair.Value;
                }
            }
        }

        _remembered = next;
        SaveRemembered(next);
    }

    // ---------------- 记住用户选的路径 ----------------

    private static string ConfigFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GalExcleTools",
        "painting-apps.json");

    private static Dictionary<string, string> LoadRemembered()
    {
        if (_remembered is not null)
        {
            return _remembered;
        }

        try
        {
            if (File.Exists(ConfigFilePath))
            {
                var json = File.ReadAllText(ConfigFilePath);
                _remembered = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                    ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // 读坏了就当没配过：自动探测还能救回来。
            ToolboxLog.Warn("[画图软件] 读取 painting-apps.json 失败，改为自动探测。", error);
        }

        _remembered ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return _remembered;
    }

    private static void Remember(PaintingApp app, string executable)
    {
        var map = LoadRemembered();
        map[app.ToString()] = executable;
        SaveRemembered(map);
        ToolboxLog.Info($"[画图软件] 记住 {DisplayName(app)}：{executable}");
    }

    private static void SaveRemembered(Dictionary<string, string> map)
    {
        try
        {
            AtomicFileWriter.WriteAllText(ConfigFilePath, JsonSerializer.Serialize(map, JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 记不住不影响这次打开，下次再问一遍而已。
            ToolboxLog.Warn("[画图软件] 写入 painting-apps.json 失败。", error);
        }
    }

    // ---------------- 让用户点一次 exe ----------------

    private static async Task<string?> PickExecutableAsync(Window? hostWindow, PaintingApp app)
    {
        if (hostWindow is null)
        {
            return null;
        }

        // 提示先弹：文件选择器一开就是模态的，用户看到上面的字才知道在选什么。
        ToolboxLog.Info($"[画图软件] 第一次用 {DisplayName(app)}，让用户选 exe。");

        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
            ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
            // 选的是程序本身，不是素材。
            CommitButtonText = $"用这个打开（{DisplayName(app)}）"
        };
        picker.FileTypeFilter.Add(ExecutableFilter);

        WinRT.Interop.InitializeWithWindow.Initialize(
            picker,
            WinRT.Interop.WindowNative.GetWindowHandle(hostWindow));

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    // ---------------- 自动探测 ----------------

    /// <summary>Photoshop：先问注册表 App Paths，再扫 Adobe 安装目录（取版本号最大的那个）。</summary>
    private static string? DetectPhotoshop()
    {
        var fromRegistry = Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Photoshop.exe",
            string.Empty,
            null) as string;
        if (IsExecutable(fromRegistry))
        {
            return fromRegistry;
        }

        foreach (var root in ProgramRoots().Select(root => Path.Combine(root, "Adobe")))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                var candidate = Directory
                    .EnumerateDirectories(root, "Adobe Photoshop*")
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .Select(path => Path.Combine(path, "Photoshop.exe"))
                    .FirstOrDefault(IsExecutable);
                if (candidate is not null)
                {
                    return candidate;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 某个版本目录读不了就跳过，别的还能找。
            }
        }

        return null;
    }

    /// <summary>
    /// SAI：先看 .psd 现在绑的是谁（用户说默认就是 SAI，那条命令直接可用），
    /// 再去 Program Files 下找 SAI 目录。
    /// </summary>
    private static string? DetectSai()
    {
        var defaultHandler = DetectDefaultPsdHandler();
        if (defaultHandler is not null &&
            Path.GetFileName(defaultHandler).Contains("sai", StringComparison.OrdinalIgnoreCase))
        {
            return defaultHandler;
        }

        foreach (var root in ProgramRoots())
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                var candidate = Directory
                    .EnumerateDirectories(root)
                    .Where(path => Path.GetFileName(path).Contains("sai", StringComparison.OrdinalIgnoreCase))
                    .Select(FindMainExecutable)
                    .FirstOrDefault(executable => executable is not null);
                if (candidate is not null)
                {
                    return candidate;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 同上：读不了就换下一个根目录。
            }
        }

        return null;
    }

    /// <summary>画世界：程序目录名里带中文名或拼音，进去挑主程序。</summary>
    private static string? DetectHuashijie()
    {
        string[] keywords = ["画世界", "huashijie", "hsj"];

        foreach (var root in ProgramRoots())
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var directory in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(directory);
                    if (!keywords.Any(keyword => name.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var executable = FindMainExecutable(directory);
                    if (executable is not null)
                    {
                        return executable;
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 同上。
            }
        }

        return null;
    }

    /// <summary>这些根目录下面找已安装的程序（用户级安装也常见，所以带 LocalAppData\Programs）。</summary>
    private static IEnumerable<string> ProgramRoots()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs");
    }

    /// <summary>
    /// 一个安装目录里的主程序：排除卸载器/更新器之类的杂物；
    /// 有多个就取体积最大的那个（主程序一定比工具大）。
    /// </summary>
    private static string? FindMainExecutable(string directory)
    {
        string[] noise = ["unins", "uninst", "setup", "update", "crash", "report", "vc_redist", "helper"];

        try
        {
            var candidates = Directory
                .EnumerateFiles(directory, "*.exe", SearchOption.TopDirectoryOnly)
                .Where(path => !noise.Any(word =>
                    Path.GetFileName(path).Contains(word, StringComparison.OrdinalIgnoreCase)))
                .Select(path => new FileInfo(path))
                .Where(info => info.Length > 0)
                .OrderByDescending(info => info.Length)
                .ToList();

            return candidates.Count > 0 ? candidates[0].FullName : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>.psd 当前的默认打开命令指向哪个 exe。</summary>
    private static string? DetectDefaultPsdHandler()
    {
        var progId = ReadDefaultString(
                Registry.CurrentUser,
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.psd\UserChoice",
                "ProgId")
            // 没有 UserChoice（协会是安装程序写的那种）就看 .psd 类本身登记的 ProgId。
            ?? ReadDefaultString(Registry.CurrentUser, @"Software\Classes\.psd", string.Empty)
            ?? ReadDefaultString(Registry.LocalMachine, @"SOFTWARE\Classes\.psd", string.Empty);

        if (string.IsNullOrWhiteSpace(progId))
        {
            return null;
        }

        var command = ReadDefaultString(
                Registry.CurrentUser,
                $@"Software\Classes\{progId}\shell\open\command",
                string.Empty)
            ?? ReadDefaultString(
                Registry.LocalMachine,
                $@"SOFTWARE\Classes\{progId}\shell\open\command",
                string.Empty);

        return ExtractExecutablePath(command);
    }

    /// <summary>读某个注册表键的默认值（或指定值）；读不到 / 没权限都返回 null。</summary>
    private static string? ReadDefaultString(RegistryKey root, string subKey, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>从 <c>"C:\x\y.exe" "%1"</c> 这种命令行里抠出 exe 路径。</summary>
    private static string? ExtractExecutablePath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var text = commandLine.Trim();
        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            if (end > 1)
            {
                return NormalizeExecutable(text[1..end]);
            }
        }

        // 没引号：按第一个空格前切（路径带空间的这种情况本来就解析不了，交给下一步兜底）。
        var space = text.IndexOf(' ');
        return NormalizeExecutable(space < 0 ? text : text[..space]);
    }

    private static string? NormalizeExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim().Trim('"');
        return IsExecutable(trimmed) ? trimmed : null;
    }

    private static bool IsExecutable(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(path);
}
