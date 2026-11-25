using System;
using GalExcleTools.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private void ShowFloatingTip(
            InfoBarSeverity severity,
            string title,
            string message,
            Exception? exception = null,
            string? logMessage = null)
        {
            // 和 AppendLog 同一个道理：提示也可能从后台线程发出来（选路回调、进程轮询……），
            // 而它会动界面。不兜住就是 0x8001010E（RPC_E_WRONG_THREAD），
            // 而且那种 COM 异常的 **Message 是空的** —— 外面只报一句"同步失败"，
            // 看不出任何线索。2026-10-13 实测踩到，查了很久。
            if (!DispatcherQueue.HasThreadAccess)
            {
                DispatcherQueue.TryEnqueue(
                    () => ShowFloatingTip(severity, title, message, exception, logMessage));
                return;
            }

            var normalizedSeverity = RecordFloatingTip(severity, title, message, exception, logMessage);

            // 顶部居中的轻提示（见 Controls/TipToast.cs）。
            // 原来是右上角堆 InfoBar —— 2026-11-04 按用户要求换成「居中、圆角、白/黄/红字」。
            // 这里是**唯一**的出口：所有调用点用的都是这个签名，换实现不用动它们。
            //
            // 剧情编辑器（2026-11-25）也并进来了：它以前自己有一块 StoryFloatingTipsPanel
            // （InfoBar 贴在画布右上角，绿/白两色、还有一条常驻的"背景切换模式"）。
            // 「本句」面板做出来之后那些都是重复信息，用户要求删掉，统一走这个轻提示。
            TipToast.Show(ToTipToastSeverity(normalizedSeverity), title, message);
        }

        private static InfoBarSeverity NormalizeFloatingTipSeverity(InfoBarSeverity severity)
        {
            return severity switch
            {
                InfoBarSeverity.Informational => InfoBarSeverity.Informational,
                InfoBarSeverity.Warning => InfoBarSeverity.Warning,
                InfoBarSeverity.Error => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Success
            };
        }

        /// <summary>InfoBar 的档位 → TipToast 的档位。一一对应；TipToast 不引用 WinUI 控件类型，方便单独搬走。</summary>
        private static TipToastSeverity ToTipToastSeverity(InfoBarSeverity severity) => severity switch
        {
            InfoBarSeverity.Warning => TipToastSeverity.Warning,
            InfoBarSeverity.Error => TipToastSeverity.Error,
            InfoBarSeverity.Success => TipToastSeverity.Success,
            _ => TipToastSeverity.Info
        };

        /// <summary>
        /// 记日志 + 报错时复制到剪贴板。
        ///
        /// 【为什么和显示分开】换了样式之后最怕"日志却没记"，那种缺口只有出事时才会发现，
        /// 所以"记录"这一步留在显示之前，任何档位都先落日志。
        /// </summary>
        private InfoBarSeverity RecordFloatingTip(
            InfoBarSeverity severity,
            string title,
            string message,
            Exception? exception,
            string? logMessage)
        {
            var normalizedSeverity = NormalizeFloatingTipSeverity(severity);
            var effectiveLogMessage = string.IsNullOrWhiteSpace(logMessage)
                ? string.IsNullOrWhiteSpace(message) ? title : $"{title}：{message}"
                : logMessage;

            AppendLog(GetFloatingTipLogKind(normalizedSeverity), effectiveLogMessage, exception);

            if (normalizedSeverity == InfoBarSeverity.Error)
            {
                CopyErrorLogToClipboard(effectiveLogMessage, exception);
            }

            return normalizedSeverity;
        }

        private static LogKind GetFloatingTipLogKind(InfoBarSeverity severity)
        {
            return severity switch
            {
                InfoBarSeverity.Error => LogKind.Error,
                InfoBarSeverity.Warning => LogKind.Warning,
                _ => LogKind.User
            };
        }

        private void CopyErrorLogToClipboard(string logMessage, Exception? exception)
        {
            try
            {
                var (_, copyText) = CreateLogText(LogKind.Error, logMessage, exception, DateTime.Now);
                CopyTextToClipboard(copyText, flush: true);
            }
            catch (Exception clipboardException)
            {
                AppendLog(LogKind.Warning, "复制错误日志到剪贴板失败。", clipboardException);
            }
        }
    }
}
