using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        // 进度条的实现拆到了两个地方：
        //   · 视觉与动效 → Controls/ProgressPanel（主窗口和源文件独立窗口共用同一份）；
        //   · 取消令牌、用时定时器、"小批量不显示"这些"操作"属性 → 留在这里。
        //
        // 2026-12-03 用户报「素材导入源文件时的进度条丢了」：
        // 源文件区 2026-12-01 拆出独立窗口之后，那边的导入走的是视图自己的一套，
        // 而进度条长在 MainWindow.xaml 上、绑 MainWindow 的视图模型 —— 第二个窗口里没有。
        // 现在两侧各挂一个 ProgressPanel，操作方自己往里写。

        private void ShowGlobalProgress(string title, string detail)
        {
            _globalProgressCancellation?.Dispose();
            _globalProgressCancellation = new CancellationTokenSource();
            _globalProgressOperationTitle = title;
            _isGlobalProgressVisible = true;
            _globalProgressLastPercent = 0;
            GlobalProgressPanel.Start(title, detail);
            _globalProgressElapsedTimer.Start();
        }

        private void UpdateGlobalProgress(string message, double percent, string? detail = null, bool isIndeterminate = false)
        {
            _globalProgressLastPercent = Math.Clamp(percent, 0, 100);
            GlobalProgressPanel.Update(message, percent, detail, isIndeterminate);
        }

        private void CompleteGlobalProgress(string message, string? detail = null)
        {
            _globalProgressElapsedTimer.Stop();
            _globalProgressLastPercent = 100;
            GlobalProgressPanel.Complete(message, detail);
        }

        private async Task HideGlobalProgressAfterDelayAsync(int delayMilliseconds = 1400)
        {
            var cancellation = _globalProgressCancellation;
            await Task.Delay(delayMilliseconds);
            // 延迟期间可能已经开始了一个新操作：只关自己那一份进度。
            if (cancellation is not null && ReferenceEquals(cancellation, _globalProgressCancellation))
            {
                HideGlobalProgress();
            }
        }

        private void HideGlobalProgress()
        {
            _globalProgressElapsedTimer.Stop();
            _isGlobalProgressVisible = false;
            GlobalProgressPanel.Hide();
            _globalProgressCancellation?.Dispose();
            _globalProgressCancellation = null;
        }

        private CancellationToken GetGlobalProgressCancellationToken()
        {
            return _globalProgressCancellation?.Token ?? CancellationToken.None;
        }

        /// <summary>进度条上那个环被点了：确认后取消当前操作。</summary>
        private async void GlobalProgressPanel_CancelRequested(object? sender, EventArgs e)
        {
            var cancellation = _globalProgressCancellation;
            if (!_isGlobalProgressVisible ||
                cancellation is null ||
                cancellation.IsCancellationRequested)
            {
                return;
            }

            var operationTitle = _globalProgressOperationTitle;
            try
            {
                var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                    "取消当前操作？",
                    $"正在进行：{operationTitle}\n取消后，已经写入的文件可能会保留，未完成的部分会停止。",
                    "取消操作",
                    "继续等待",
                    PrimaryButtonStyle: CreateDestructivePrimaryButtonStyle()));
                // 确认框等待期间操作可能已经结束，或者已经换成了另一个操作；
                // 此时绝不能对旧的 / 别人的取消源动手。
                if (!_isGlobalProgressVisible || !ReferenceEquals(cancellation, _globalProgressCancellation))
                {
                    if (confirmed)
                    {
                        ShowFloatingTip(InfoBarSeverity.Informational, "操作已结束", "确认期间当前操作已经结束。");
                    }

                    return;
                }

                if (confirmed)
                {
                    cancellation.Cancel();
                    UpdateGlobalProgress("正在取消...", _globalProgressLastPercent, "等待当前步骤安全停止。");
                    if (string.Equals(operationTitle, "虚幻同步", StringComparison.Ordinal))
                    {
                        AppendLog(LogKind.User, "已请求取消虚幻同步任务。");
                    }
                }
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "取消确认失败",
                    string.IsNullOrWhiteSpace(error.Message) ? "详情已写入 Log。" : error.Message,
                    error);
            }
        }

        private void GlobalProgressElapsedTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            GlobalProgressPanel.UpdateElapsed();
        }

        /// <summary>
        /// 传输速度文案（"12.3 MB/s"）。备份那类操作要在细节里带上它，
        /// 时间基准是进度条自己的秒表 —— 所以这两条留在窗口这边，控件不管业务文案。
        /// </summary>
        private string FormatProgressSpeed(long completedBytes)
        {
            var elapsedSeconds = Math.Max(0.1, GlobalProgressPanel.Elapsed.TotalSeconds);
            if (completedBytes <= 0 || elapsedSeconds <= 0)
            {
                return string.Empty;
            }

            return $"{FormatFileSize((long)(completedBytes / elapsedSeconds))}/s";
        }

        /// <summary>剩余时间。算不出来就返回 "--:--"（比显示 0 秒诚实）。</summary>
        private string FormatRemainingTime(long completedBytes, long totalBytes)
        {
            if (completedBytes <= 0 || totalBytes <= 0 || completedBytes >= totalBytes)
            {
                return "--:--";
            }

            var elapsedSeconds = Math.Max(0.1, GlobalProgressPanel.Elapsed.TotalSeconds);
            var bytesPerSecond = completedBytes / elapsedSeconds;
            if (bytesPerSecond <= 0)
            {
                return "--:--";
            }

            return FormatElapsedTime(TimeSpan.FromSeconds((totalBytes - completedBytes) / bytesPerSecond));
        }
    }
}
