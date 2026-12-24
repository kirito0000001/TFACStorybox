using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.Services.Atlas;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {


        /// <summary>
        /// 同步台是否有一次检测/同步正在跑。**只允许 UI 线程读写** ——
        /// 所有入口都在界面事件里，await 回来后也仍回到 UI 线程。
        /// </summary>
        private bool _isUnrealSyncOperationRunning;

        /// <summary>同步进行中用户点了关闭：先取消当前操作，结束后再真正关窗。</summary>
        private bool _closeAfterUnrealSync;

        /// <summary>
        /// 占住同步台。已经在跑时返回 false，并提示用户 —— 不抛出、不静默。
        /// 成功占住之后，配置层的「重新检测」、同步区的「重新检测差异」与「确认同步」
        /// 都会先灰掉（配置层那颗通过 VM.IsChecking 灰，它的 IsEnabled 绑的是那个属性）。
        /// </summary>
        private bool TryBeginUnrealSyncOperation(string actionName)
        {
            if (_isUnrealSyncOperationRunning)
            {
                ShowUnrealSyncBusyTip(actionName);
                return false;
            }

            if (_isGlobalProgressVisible &&
                !string.Equals(_globalProgressOperationTitle, "虚幻同步", StringComparison.Ordinal))
            {
                AppendLog(LogKind.User, $"其他操作（{_globalProgressOperationTitle}）正在进行，暂不开始同步台操作。");
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "另一个操作正在进行",
                    "请等它结束后再检测或同步。");
                return false;
            }

            // 上一次同步/检测结束后的延迟隐藏还没跑完：先收掉，避免新操作复用旧的取消源，
            // 也避免旧的延迟隐藏稍后把新进度条关掉（延迟隐藏只认自己捕获的那份取消源）。
            if (_isGlobalProgressVisible &&
                string.Equals(_globalProgressOperationTitle, "虚幻同步", StringComparison.Ordinal))
            {
                HideGlobalProgress();
            }

            _isUnrealSyncOperationRunning = true;
            _applicationViewModel.UnrealSync.IsChecking = true;
            SyncPanel.CheckButtonEnabled = false;
            SyncPanel.SyncButtonEnabled = false;
            SyncPanel.FullSyncButtonEnabled = false;
            return true;
        }

        /// <summary>
        /// 放开同步台。**不直接无条件地把「确认同步」点亮** ——
        /// 关联不完整时它本来就该是灰的，所以按最近一次校验的结果还原（见
        /// <see cref="_unrealSyncCanSync"/>）。这里不再重跑校验：一次校验要扫素材库，
        /// 放在 finally 里只会拖慢收尾；而且同步期间输入被锁住，刚校验过的结果没有理由变。
        /// </summary>
        private void EndUnrealSyncOperation()
        {
            _isUnrealSyncOperationRunning = false;
            _applicationViewModel.UnrealSync.IsChecking = false;
            SyncPanel.CheckButtonEnabled = true;
            SyncPanel.SyncButtonEnabled = _unrealSyncCanSync;
            SyncPanel.FullSyncButtonEnabled = true;
            if (_closeAfterUnrealSync)
            {
                _closeAfterUnrealSync = false;
                DispatcherQueue.TryEnqueue(() => Close());
            }
        }

        /// <summary>最近一次 <see cref="ValidateUnrealSync"/> 的结论（「确认同步」该不该亮）。</summary>
        private bool _unrealSyncCanSync;

        /// <summary>“同步台正忙”的提示。按钮已经灰了还走到这里，说明是残留点击之类的入口。</summary>
        private void ShowUnrealSyncBusyTip(string actionName)
        {
            AppendLog(LogKind.User, $"同步台正在执行其他任务，忽略这次的「{actionName}」。");
            ShowFloatingTip(
                InfoBarSeverity.Informational,
                "同步台正在执行其他任务",
                "请等当前检测或同步结束后再操作。");
        }

        /// <summary>
        /// 同步台异步事件的上报入口。
        ///
        /// async void 事件处理器里逃出去的异常会把整个进程带下去 ——
        /// 按钮处理的 lambda 都写成了 async void，里面调到的「保存设置、校验、选文件」
        /// 这些步骤原来并不都在 try 里。这里统一接住：记日志 + 弹提示，
        /// 只上报、不改业务状态：忙碌标记由各操作自己的 try / finally 收，
        /// 这里**不再补一层“自动恢复”**——那会把真正的原因盖掉，下次更难查。
        /// </summary>
        private async void RunUnrealSyncActionAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                AppendLog(LogKind.Error, "同步台操作出现未处理异常。", ex);
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "同步台操作失败",
                    string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message,
                    ex);
            }
        }
    }
}
