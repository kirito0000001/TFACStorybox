using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using AxTools.UpdateKit;

namespace GalExcleTools;

/// <summary>
/// 热更新在界面壳上的接线：把进度条、取消令牌、打开网页、起覆盖器交给
/// <c>UpdateViewModel</c>，外加启动 5 秒后的那一次自动检查、以及上一轮的延迟清理。
///
/// 为什么起进程 / 开网页这类动作必须走壳：<c>Services</c> 层只允许「准备与等待」
/// （<see cref="UpdateLaunchService"/> 就是那条线），真正 <c>Process.Start</c> 只出现在窗口里。
/// 顺带把这个类实现成 <see cref="IToolboxLogSink"/> 与 <see cref="IUpdateKitLogSink"/>：
/// 工具自己的日志与更新组件的日志都落进底部输出框。
/// </summary>
public sealed partial class MainWindow : IUpdateHost, IUpdaterProcessLauncher, IToolboxLogSink, IUpdateKitLogSink
{
    /// <summary>启动后延时多久做那一次自动检查（每次启动只做一次，没有定时器）。</summary>
    private static readonly TimeSpan UpdateStartupCheckDelay = TimeSpan.FromSeconds(5);

    private const string UpdateInstallerUrl =
        "https://github.com/kirito0000001/TFACStorybox/releases/latest/download/install.cmd";

    private static readonly HttpClient UpdateInstallerHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private string _lastUpdateTipStatus = string.Empty;
    private bool _updateTipQueued;
    private bool _isDownloadingUpdateInstaller;

    private UpdateViewModel Update => _applicationViewModel.Update;

    private async void DownloadInstallerRow_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloadingUpdateInstaller)
        {
            return;
        }

        _isDownloadingUpdateInstaller = true;
        DownloadInstallerRow.IsEnabled = false;
        DownloadInstallerRow.Value = "下载中…";
        AppendLog(LogKind.User, $"开始下载安装器：{UpdateInstallerUrl}");
        try
        {
            using var response = await UpdateInstallerHttpClient.GetAsync(
                UpdateInstallerUrl,
                HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            var installerBytes = await response.Content.ReadAsByteArrayAsync();

            var downloadsDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");
            Directory.CreateDirectory(downloadsDirectory);
            var destinationPath = Path.Combine(downloadsDirectory, "install.cmd");
            var temporaryPath = destinationPath + ".download";
            await File.WriteAllBytesAsync(temporaryPath, installerBytes);
            File.Move(temporaryPath, destinationPath, overwrite: true);

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "安装器已下载",
                destinationPath,
                logMessage: $"安装器已下载：{destinationPath}");
        }
        catch (Exception error) when (
            error is HttpRequestException or TaskCanceledException or IOException
                or UnauthorizedAccessException or NotSupportedException)
        {
            ShowFloatingTip(
                InfoBarSeverity.Error,
                "安装器下载失败",
                error.Message,
                error,
                $"下载安装器失败：{UpdateInstallerUrl}");
        }
        finally
        {
            _isDownloadingUpdateInstaller = false;
            DownloadInstallerRow.IsEnabled = true;
            DownloadInstallerRow.Value = "install.cmd";
        }
    }

    /// <summary>
    /// 把窗口接成更新流程的宿主。必须在 <c>_applicationViewModel</c> 建好之后调，
    /// 且要早于 <see cref="CheckUpdateOnStartupAsync"/> —— 没有壳的话启动检查只会记日志。
    /// </summary>
    internal void AttachUpdateHost()
    {
        Update.AttachHost(this);
        ToolboxLog.SetSink(this);
        // 组件那一侧也有自己的日志出口（它不依赖任何宿主的日志类），这里把它接到同一个输出框。
        UpdateKitLog.SetSink(this);
        Update.PropertyChanged += Update_PropertyChanged;
    }

    private void Update_PropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        QueueUpdateOutcomeTip();

    /// <summary>
    /// 更新状态可能连续改几个属性（Phase → StatusText → DetailText），等本轮通知结束再弹一条，
    /// 避免出现半截文案或连弹多条。热更新卡本身是固定四行，不再承载会伸缩的状态区。
    /// </summary>
    private void QueueUpdateOutcomeTip()
    {
        if (_updateTipQueued)
        {
            return;
        }

        _updateTipQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
            {
                _updateTipQueued = false;
                ShowUpdateOutcomeTipIfNeeded();
            }))
        {
            _updateTipQueued = false;
        }
    }

    /// <summary>
    /// 检查结果、取消和失败走顶部轻提示；下载/准备进度由全局进度条负责，不在这里刷提示。
    /// </summary>
    private void ShowUpdateOutcomeTipIfNeeded()
    {
        var status = Update.StatusText?.Trim() ?? string.Empty;
        if (status.Length == 0)
        {
            return;
        }

        // 检查中、自动检查被关闭、下载/覆盖进行中：都不是需要弹结果提示的终态。
        if (Update.IsChecking ||
            (Update.IsDownloading && Update.Phase != UpdatePhase.Failed) ||
            status.StartsWith("正在", StringComparison.Ordinal) ||
            status.StartsWith("自动检查更新已关闭", StringComparison.Ordinal))
        {
            // 下一次检查/下载开始时清掉去重键，这样重试再次得到同样失败文案仍会提示。
            _lastUpdateTipStatus = string.Empty;
            return;
        }

        if (string.Equals(status, _lastUpdateTipStatus, StringComparison.Ordinal))
        {
            return;
        }

        InfoBarSeverity severity;
        string title;
        var message = status;
        switch (Update.Phase)
        {
            case UpdatePhase.Failed:
                severity = InfoBarSeverity.Error;
                title = "热更新失败";
                if (!string.IsNullOrWhiteSpace(Update.DetailText))
                {
                    message = $"{status}\n{Update.DetailText}";
                }
                break;
            case UpdatePhase.Ready:
                severity = InfoBarSeverity.Success;
                title = "检查更新完成";
                break;
            case UpdatePhase.UpdateAvailable when status.StartsWith("发现新版本", StringComparison.Ordinal):
                severity = InfoBarSeverity.Success;
                title = "发现新版本";
                break;
            case UpdatePhase.UpdateAvailable when status.Contains("已取消", StringComparison.Ordinal):
                severity = InfoBarSeverity.Informational;
                title = "更新已取消";
                break;
            case UpdatePhase.UpdateAvailable:
                severity = InfoBarSeverity.Warning;
                title = "更新提示";
                break;
            case UpdatePhase.Idle when status.Contains("已取消", StringComparison.Ordinal):
                severity = InfoBarSeverity.Informational;
                title = status.Contains("检查", StringComparison.Ordinal) ? "检查已取消" : "操作已取消";
                break;
            default:
                return;
        }

        _lastUpdateTipStatus = status;
        ShowFloatingTip(severity, title, message, logMessage: $"{title}：{message}");
    }

    /// <summary>更新组件的日志出口：与 <see cref="IToolboxLogSink"/> 走同一条 AppendLog 路。</summary>
    void IUpdateKitLogSink.Write(UpdateKitLogLevel level, string message, Exception? error)
    {
        var kind = level switch
        {
            UpdateKitLogLevel.Warn => LogKind.Warning,
            UpdateKitLogLevel.Error => LogKind.Error,
            _ => LogKind.Info,
        };
        AppendLog(kind, message, error);
    }

    void IUpdateHost.ShowGlobalProgress(string title, string detail) => ShowGlobalProgress(title, detail);

    void IUpdateHost.UpdateGlobalProgress(string message, double percent, string? detail) =>
        UpdateGlobalProgress(message, percent, detail);

    void IUpdateHost.CompleteGlobalProgress(string message, string? detail) => CompleteGlobalProgress(message, detail);

    Task IUpdateHost.HideGlobalProgressAfterDelayAsync(int delayMilliseconds) =>
        HideGlobalProgressAfterDelayAsync(delayMilliseconds);

    CancellationToken IUpdateHost.GetGlobalProgressCancellationToken() => GetGlobalProgressCancellationToken();

    void IUpdateHost.OpenReleasePage(string url) => OpenUrlInBrowser(url);

    bool IUpdaterProcessLauncher.TryStart(UpdaterLaunchRequest request, out int processId, out string error) =>
        TryStartUpdaterProcess(request, out processId, out error);

    /// <summary>
    /// 收尾并退出主程序，把安装目录让给已经在等的那份覆盖器。
    /// <b>只能在覆盖器写出 READY 之后调用</b>：反过来（先退出再预检）一旦预检失败，
    /// 用户就只剩一个关掉的窗口和一个没更新的目录。
    ///
    /// 这里只把待落盘的章节刷下去 —— 语音播放的释放与协调器的 Dispose 交给
    /// <c>AppWindow.Closing</c> 那条正常关窗路径做（<c>Application.Exit()</c> 会触发它），
    /// 免得同一套收尾跑两遍。
    /// </summary>
    void IUpdateHost.ExitForUpdate()
    {
        ToolboxLog.Info("主程序即将退出以完成热更新。");
        try
        {
            FlushStoryBeforeExit();
        }
        catch (Exception error)
        {
            // 退出前的最后一次保存失败也要留痕，但绝不能因此卡住更新。
            ToolboxLog.Warn("退出前刷写章节保存失败，仍然继续退出。", error);
        }

        Application.Current.Exit();
    }

    /// <summary>
    /// 下载前的确认对话框。只有用户点「下载并更新」才会返回 true；
    /// 点关闭、按 Esc 都算「继续使用旧版」。
    /// </summary>
    async Task<bool> IUpdateHost.ConfirmUpdateAsync(UpdatePromptInfo info)
    {
        var request = new ContentDialogRequest(
            "发现新版本",
            DialogContentFactory.CreateUpdatePromptBody(
                info.CurrentVersion,
                info.NewVersion,
                info.ChannelText,
                info.PackageName,
                info.PackageSize,
                info.ReleaseNotes),
            "下载并更新",
            "继续使用旧版",
            DefaultButton: ContentDialogButton.Primary);
        var result = await _dialogService.ShowContentAsync(request);
        return result == DialogResultKind.Primary;
    }

    /// <summary>
    /// 启动时那一次自动检查。延时是为了让主界面先画出来；**失败绝不弹模态窗、绝不影响启动**，
    /// 检查结果与失败只通过顶部轻提示（Tips）告诉用户。
    ///
    /// 检查之前先做一次**延迟一轮的清理**：只有上一轮那个版本确实启动过，
    /// 才轮到删 <c>*.old-{版本号}</c> 与待清理清单。它跑在后台线程上、自己也从不抛异常。
    ///
    /// AX 编译的 Debug 开发版**不做**自动检查（设置页开关的悬浮提示已注明）：
    /// 开发版跑在 <c>bin\</c> 下，静默把 Release 包铺进去会把开发目录搅乱。
    /// 手动点「检查更新 / 下载并更新」不受影响。
    /// </summary>
    internal async Task CheckUpdateOnStartupAsync()
    {
#if DEBUG
        await Task.CompletedTask;
#else
        try
        {
            await Task.Run(RunStartupCleanup);
            await Task.Delay(UpdateStartupCheckDelay);
            await Update.CheckOnStartupAsync();
        }
        catch (Exception error)
        {
            // 自动检查失败不能牵动启动流程：这里吞掉，但一定留痕。
            ToolboxLog.Warn("启动时的自动检查更新失败，已忽略。", error);
            ShowFloatingTip(InfoBarSeverity.Error, "自动检查更新失败", error.Message, error);
        }
#endif
    }

    /// <summary>
    /// 启动清理：回滚窗口的延迟删除 + 待清理清单 + 过期包。
    /// 放在后台线程上是因为它要递归扫一遍程序目录；<c>UpdateCleanup</c> 自己吞掉所有异常，
    /// 这里再兜一层，保证「清理」这件事永远不可能影响启动。
    /// </summary>
    private static void RunStartupCleanup()
    {
        try
        {
            var cleanup = new UpdateCleanup();
            var outcome = cleanup.Run(ApplicationVersionReader.ReadCurrentVersionText());
            if (outcome.PreviousRunProven)
            {
                // 留一行「为什么这轮清了 / 没清」，出问题时能一眼看出回滚窗口还在不在。
                ToolboxLog.Info($"启动清理：{outcome.Message}");
            }
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("启动清理回滚文件失败，已忽略（回滚窗口多留一轮，方向是安全的）。", error);
        }
    }

    /// <summary>用系统默认浏览器打开 Release 页面。</summary>
    private void OpenUrlInBrowser(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception error)
        {
            AppendLog(LogKind.Warning, $"打开更新页面失败：{url}", error);
            ShowFloatingTip(InfoBarSeverity.Warning, "打不开更新页面", error.Message, error, $"打开更新页面失败：{url}");
        }
    }

    /// <summary>
    /// 起那份覆盖器（powershell 跑 <c>UpdateRunners\热更新覆盖.ps1</c>）。
    /// 全程 <c>ArgumentList</c>：程序名里有全角冒号、安装路径可能带中文，
    /// 自己拼引号或者过一层 <c>cmd.exe</c> 都会在这些字符上翻车。
    /// </summary>
    private bool TryStartUpdaterProcess(UpdaterLaunchRequest request, out int processId, out string error)
    {
        processId = 0;
        error = string.Empty;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = request.ExecutablePath,
                WorkingDirectory = request.WorkingDirectory,
                UseShellExecute = false,
                // 覆盖器是控制台程序，那个窗口就是它唯一的进度界面：别藏（藏了更新期间屏幕上什么都没有）。
                CreateNoWindow = false,
            };
            foreach (var argument in request.Arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            var process = Process.Start(startInfo);
            if (process is null)
            {
                error = "进程没有起来（Process.Start 返回空）。";
                return false;
            }

            using (process)
            {
                processId = process.Id;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 更新链路（Services/Update）的日志出口。它可能从任何线程被调进来，
    /// <see cref="AppendLog"/> 自己会把动作排队回 UI 线程。
    /// </summary>
    void IToolboxLogSink.Write(ToolboxLogLevel level, string message, Exception? error)
    {
        var kind = level switch
        {
            ToolboxLogLevel.Warning => LogKind.Warning,
            ToolboxLogLevel.Error => LogKind.Error,
            _ => LogKind.Info,
        };
        AppendLog(kind, message, error);
    }
}
