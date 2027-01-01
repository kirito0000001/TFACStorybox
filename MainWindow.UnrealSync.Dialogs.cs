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
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;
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
        private async Task ShowUnrealSyncFinishedDialogAsync(
            UnrealSyncContext context,
            UnrealSyncResult result,
            UnrealSyncChangePlan changePlan,
            bool succeeded)
        {
            // 标题与正文跟状态条走同一套判据（succeeded = 窗口算出的 reportSuccess），
            // 不看退出码：commandlet 可能因工程别处的编译错误返回非 0，与本轮成败无关。
            //
            // 按钮也按结论换位：成功时主按钮是「打开虚幻项目」（该去看结果了）；
            // 没完整完成时主按钮是「打开日志目录」（该去查没过的项了）。
            // 同一个位置说不同的话，比固定文案更贴合此刻要做的事。
            var primaryText = succeeded ? "打开虚幻项目" : "打开日志目录";
            var secondaryText = succeeded ? "打开日志目录" : "打开虚幻项目";
            var detail = succeeded
                ? $"本次同步处理 {changePlan.TotalChangedItems} 项。现在可以直接打开虚幻项目检查结果。"
                : $"本次同步没有完整完成（退出码 {result.ExitCode}，仅作参考）。"
                  + "状态条里写了没过的项，日志里有逐条明细。";
            var importDetailsPath = Path.Combine(
                Path.GetDirectoryName(result.ResultPath) ?? string.Empty,
                UnrealSyncService.ImportDetailsFileName);
            if (File.Exists(importDetailsPath))
            {
                detail += $"\n逐项导入明细：{importDetailsPath}";
            }
            var dialogResult = await _dialogService.ShowAsync(new DialogRequest(
                succeeded ? "虚幻同步完成" : "虚幻同步未完整完成",
                detail,
                primaryText,
                "知道了",
                secondaryText));
            void OpenProject()
            {
                AppendLog(LogKind.User, $"同步结束后打开虚幻项目：{context.UnrealProjectPath}");
                OpenUnrealProject(context);
            }

            void OpenLogFolder()
            {
                var logsFolder = Path.Combine(Path.GetDirectoryName(context.UnrealProjectPath)!, "Saved", "Logs");
                AppendLog(LogKind.User, $"同步结束后打开 Unreal 日志目录：{logsFolder}");
                OpenUnrealLogFolder(context);
            }

            if (dialogResult == DialogResultKind.Primary)
            {
                if (succeeded)
                {
                    OpenProject();
                }
                else
                {
                    OpenLogFolder();
                }
            }
            else if (dialogResult == DialogResultKind.Secondary)
            {
                if (succeeded)
                {
                    OpenLogFolder();
                }
                else
                {
                    OpenProject();
                }
            }
        }

    }
}
