using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

/// <summary>
/// 用 Photoshop 的 OLM Smoother 8BF 滤镜打开调整页。
///
/// 通过 ScriptListener 录到的 <c>invokeCommand / commandID -530</c> 调起 OLM 的模态窗口。
/// 调整和保存由用户在 Photoshop 里完成；这里不写文件。
/// </summary>
internal sealed class PhotoshopOlMFilterService
{
    private const string ActionSetName = "GalExcleTools";
    private const string ActionName = "OLM Smoother";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// 只把当前图打开到 Photoshop，不改文件、不播放动作。
    /// OLM 的 8BF 调整界面必须由 Photoshop 自己打开；脚本接口没有按滤镜名弹窗的入口。
    /// </summary>
    public async Task<(bool Success, string Message)> OpenForAdjustmentAsync(
        string sourcePath,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !IsPhotoshopRunning())
        {
            return (false, "Photoshop 没有运行。");
        }

        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "GalExcleTools",
            "OlMOpen",
            Guid.NewGuid().ToString("N"));
        var jsxPath = Path.Combine(tempRoot, "open.jsx");
        var ps1Path = Path.Combine(tempRoot, "run.ps1");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(
                jsxPath,
                BuildOpenJsx(sourcePath),
                encoding,
                cancellationToken);
            await File.WriteAllTextAsync(
                ps1Path,
                BuildPowerShell(jsxPath),
                encoding,
                cancellationToken);
            // OLM 调整窗口是模态的：这里不能等 PowerShell 退出，否则工具箱会一直卡到用户点确定。
            if (!StartPowerShellDetached(ps1Path))
            {
                return (false, "无法启动 Photoshop 脚本。");
            }

            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(15));
                TryDeleteDirectory(tempRoot);
            });
            return (true, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            return (false, error.Message);
        }
    }

    private static bool StartPowerShellDetached(string scriptPath)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            return Process.Start(startInfo) is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildOpenJsx(string sourcePath)
    {
        var sourceLiteral = System.Text.Json.JsonSerializer.Serialize(sourcePath.Replace('\\', '/'));
        return $$"""
            #target photoshop
            (function () {
                try {
                    app.open(new File({{sourceLiteral}}));
                    app.bringToFront();
                    return "OK";
                } catch (error) {
                    return "ERR:" + error.message;
                }
            })();
            """;
    }

    public async Task<(bool Success, string Message)> TryProcessAsync(
        string sourcePath,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !IsPhotoshopRunning())
        {
            return (false, "Photoshop 没有运行。");
        }

        try
        {
            if (Type.GetTypeFromProgID("Photoshop.Application") is null)
            {
                return (false, "Photoshop COM 没有注册。");
            }
        }
        catch (Exception error)
        {
            return (false, $"读取 Photoshop COM 失败：{error.Message}");
        }

        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "GalExcleTools",
            "OlMFilter",
            Guid.NewGuid().ToString("N"));
        var jsxPath = Path.Combine(tempRoot, "olm.jsx");
        var ps1Path = Path.Combine(tempRoot, "run.ps1");
        var outputPath = Path.Combine(
            Path.GetDirectoryName(sourcePath) ?? tempRoot,
            $".olm-smooth-{Guid.NewGuid():N}.png");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(
                jsxPath,
                BuildJsx(sourcePath, outputPath),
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
                return (false, string.IsNullOrWhiteSpace(detail)
                    ? "Photoshop 没有输出处理结果。"
                    : detail);
            }

            File.Move(outputPath, sourcePath, overwrite: true);
            return (true, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            return (false, error.Message);
        }
        finally
        {
            TryDeleteFile(outputPath);
            TryDeleteDirectory(tempRoot);
        }
    }

    private static string BuildJsx(string sourcePath, string outputPath)
    {
        var sourceLiteral = System.Text.Json.JsonSerializer.Serialize(sourcePath.Replace('\\', '/'));
        var outputLiteral = System.Text.Json.JsonSerializer.Serialize(outputPath.Replace('\\', '/'));
        return $$"""
            #target photoshop
            (function () {
                var srcDoc = null;
                try {
                    srcDoc = app.open(new File({{sourceLiteral}}));
                    app.displayDialogs = DialogModes.NO;
                    app.doAction({{System.Text.Json.JsonSerializer.Serialize(ActionName)}}, {{System.Text.Json.JsonSerializer.Serialize(ActionSetName)}});
                    var png = new PNGSaveOptions();
                    png.compression = 9;
                    srcDoc.saveAs(new File({{outputLiteral}}), png, true, Extension.LOWERCASE);
                    srcDoc.close(SaveOptions.DONOTSAVECHANGES);
                    srcDoc = null;
                    return "OK";
                } catch (error) {
                    if (srcDoc) {
                        try { srcDoc.close(SaveOptions.DONOTSAVECHANGES); } catch (ignore) {}
                    }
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
                // 已退出时 Kill 会抛，这里只负责清理。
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

    private static bool IsPhotoshopRunning()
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
            // 清理失败不影响结果。
        }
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
            // 清理失败不影响结果。
        }
    }
}
