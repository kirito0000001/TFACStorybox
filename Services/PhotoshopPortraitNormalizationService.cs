using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace GalExcleTools.Services;

/// <summary>
/// 用 Photoshop 的 JSX 处理整张立绘：打开 PNG、按画布缩放、按偏移放置、导出 5282×4500。
///
/// 这里**不做分层映射**：输入就是规整页当前那张整图，输出就是同一路径的 PNG。
/// Photoshop 没启动、COM 不可用、脚本失败或超时都返回 false，由调用方回退内置重采样。
/// </summary>
internal sealed class PhotoshopPortraitNormalizationService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    private static bool _unavailableReported;
    private static bool _disabledForSession;

    public async Task<bool> TryNormalizeAsync(
        string sourcePath,
        string targetPath,
        double zoom,
        double offsetX,
        double offsetY,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || _disabledForSession || !IsRunning())
        {
            return false;
        }

        try
        {
            if (Type.GetTypeFromProgID("Photoshop.Application") is null)
            {
                ReportUnavailable("Photoshop COM 没有注册。");
                return false;
            }
        }
        catch (Exception error)
        {
            ReportUnavailable($"读取 Photoshop COM 失败：{error.Message}");
            return false;
        }

        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "GalExcleTools",
            "PhotoshopNormalize",
            Guid.NewGuid().ToString("N"));
        var jsxPath = Path.Combine(tempRoot, "normalize.jsx");
        var ps1Path = Path.Combine(tempRoot, "run.ps1");
        // 输出放在目标同盘：5282×4500 的 PNG 可能有几十 MB，跨盘 File.Move 会变成整份复制。
        // 但必须放进隐藏子目录：直接写在素材目录里，取消/失败时残留的 PNG 会被图层列表当成素材。
        var outputDirectory = Path.Combine(
            Path.GetDirectoryName(targetPath) ?? tempRoot,
            ".ps-normalize-tmp",
            Guid.NewGuid().ToString("N"));
        var outputPath = Path.Combine(outputDirectory, "output.png");
        try
        {
            Directory.CreateDirectory(tempRoot);
            Directory.CreateDirectory(outputDirectory);
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(
                jsxPath,
                BuildJsx(sourcePath, outputPath, zoom, offsetX, offsetY),
                encoding,
                cancellationToken);
            await File.WriteAllTextAsync(
                ps1Path,
                BuildPowerShell(jsxPath),
                encoding,
                cancellationToken);

            var (success, detail) = await RunPowerShellAsync(ps1Path, cancellationToken);
            if (!success || !File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    ReportUnavailable($"Photoshop 规整失败：{detail}");
                }

                return false;
            }

            File.Move(outputPath, targetPath, overwrite: true);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            ReportUnavailable($"Photoshop 规整异常：{error.Message}");
            return false;
        }
        finally
        {
            TryDeleteFile(outputPath);
            TryDeleteDirectory(outputDirectory);
            TryDeleteDirectory(tempRoot);
        }
    }

    public static bool IsRunning()
    {
        try
        {
            var processes = Process.GetProcessesByName("Photoshop");
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 启动 Photoshop 并等它真正起来。只负责启动，不负责 COM 是否已经初始化；
    /// 调用方拿到 true 后仍由 <see cref="TryNormalizeAsync"/> 自己判断成败并回退。
    /// </summary>
    public static async Task<(bool Success, string Message)> EnsureStartedAsync(
        CancellationToken cancellationToken)
    {
        if (IsRunning())
        {
            return (true, string.Empty);
        }

        if (!OperatingSystem.IsWindows())
        {
            return (false, "当前系统不是 Windows。");
        }

        if (!TryFindPhotoshopExecutable(out var executablePath))
        {
            return (false, "找不到 Photoshop.exe。");
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true
            });
        }
        catch (Exception error)
        {
            return (false, $"启动 Photoshop 失败：{error.Message}");
        }

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsRunning())
            {
                // 进程起来后 Photoshop 还要初始化 COM/工作区，留一点缓冲。
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                return (true, string.Empty);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }

        return (false, "等了 30 秒，Photoshop 还没有启动完成。");
    }

    private static bool TryFindPhotoshopExecutable(out string executablePath)
    {
        executablePath = string.Empty;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Photoshop.exe");
            if (key?.GetValue(null) is string registeredPath &&
                File.Exists(registeredPath))
            {
                executablePath = registeredPath;
                return true;
            }
        }
        catch
        {
            // 注册表读不到就继续找常见安装目录。
        }

        try
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var adobeRoot = Path.Combine(programFiles, "Adobe");
            if (Directory.Exists(adobeRoot))
            {
                var candidate = Directory.EnumerateDirectories(adobeRoot, "Adobe Photoshop*")
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .Select(path => Path.Combine(path, "Photoshop.exe"))
                    .FirstOrDefault(File.Exists);
                if (candidate is not null)
                {
                    executablePath = candidate;
                    return true;
                }
            }
        }
        catch
        {
            // 目录枚举失败只是找不到启动器。
        }

        return false;
    }

    private static string BuildJsx(
        string sourcePath,
        string outputPath,
        double zoom,
        double offsetX,
        double offsetY)
    {
        var sourceLiteral = JsonSerializer.Serialize(sourcePath.Replace('\\', '/'));
        var outputLiteral = JsonSerializer.Serialize(outputPath.Replace('\\', '/'));
        var zoomLiteral = Math.Max(0.01, zoom).ToString("0.########", CultureInfo.InvariantCulture);
        var offsetXLiteral = offsetX.ToString("0.###", CultureInfo.InvariantCulture);
        var offsetYLiteral = offsetY.ToString("0.###", CultureInfo.InvariantCulture);
        return $$"""
            #target photoshop
            (function () {
                var source = new File({{sourceLiteral}});
                var target = new File({{outputLiteral}});
                var srcDoc = app.open(source);
                var outDoc = null;
                try {
                    var sourceWidth = srcDoc.width.as('px');
                    var sourceHeight = srcDoc.height.as('px');
                    var displayWidth = 5282 * {{zoomLiteral}};
                    var displayHeight = sourceHeight * displayWidth / sourceWidth;
                    srcDoc.resizeImage(displayWidth, displayHeight, 72, ResampleMethod.BICUBICSHARPER);

                    outDoc = app.documents.add(
                        5282,
                        4500,
                        72,
                        "PortraitNormalize",
                        NewDocumentMode.RGB,
                        DocumentFill.TRANSPARENT,
                        1,
                        BitsPerChannelType.EIGHT,
                        "sRGB IEC61966-2.1");
                    app.activeDocument = srcDoc;
                    srcDoc.activeLayer.duplicate(outDoc, ElementPlacement.PLACEATBEGINNING);
                    app.activeDocument = outDoc;
                    outDoc.activeLayer.translate(
                        UnitValue({{offsetXLiteral}}, "px"),
                        UnitValue({{offsetYLiteral}}, "px"));

                    var png = new PNGSaveOptions();
                    png.compression = 9;
                    outDoc.saveAs(target, png, true, Extension.LOWERCASE);
                    outDoc.close(SaveOptions.DONOTSAVECHANGES);
                    outDoc = null;
                    srcDoc.close(SaveOptions.DONOTSAVECHANGES);
                    return "OK";
                } catch (error) {
                    if (outDoc) {
                        try { outDoc.close(SaveOptions.DONOTSAVECHANGES); } catch (ignore) {}
                    }
                    try { srcDoc.close(SaveOptions.DONOTSAVECHANGES); } catch (ignore) {}
                    return "ERR:" + error.message;
                }
            })();
            """;
    }

    private static string BuildPowerShell(string jsxPath)
    {
        var quotedPath = "'" + jsxPath.Replace("'", "''") + "'";
        return $$"""
            $ErrorActionPreference = 'Stop'
            $app = New-Object -ComObject Photoshop.Application
            $app.DisplayDialogs = 3
            $script = Get-Content -LiteralPath {{quotedPath}} -Raw -Encoding UTF8
            $result = $app.DoJavaScript($script, $null, 1)
            if ($result -ne 'OK') {
                Write-Error ('Photoshop JSX: ' + $result)
                exit 1
            }
            """;
    }

    private static async Task<(bool Success, string Detail)> RunPowerShellAsync(
        string scriptPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            return (false, "无法启动 PowerShell。");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 已经退出时 Kill 会抛；这里只负责清理。
            }

            return (false, cancellationToken.IsCancellationRequested
                ? "已取消。"
                : $"Photoshop 超过 {Timeout.TotalMinutes:0} 分钟没有完成。");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        var detail = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
        return (process.ExitCode == 0, detail);
    }

    private static void ReportUnavailable(string message)
    {
        if (_unavailableReported)
        {
            return;
        }

        _unavailableReported = true;
        _disabledForSession = true;
        ToolboxLog.Warn($"{message} 已回退内置立绘重采样。");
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
            // 临时目录清不掉不影响结果。
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 成功时文件已经 Move 走；这里只清失败残留。
        }
    }
}
