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
        // ShowUnrealBackupDialogAsync 已删除（2026-10-12）：同步前的回退点从
        // "问要不要打 zip" 改成"直接做一次全量本地提交"，不再需要询问。
        // 见 Services/UnrealSync/UnrealSyncGitCommitService。

        // ShowRunningUnrealEditorDialogAsync 已删除（2026-10-12）：
        // 它建议"先关闭正在运行的编辑器"，而在线执行上线之后那条建议正好是反的 ——
        // 编辑器开着才是我们要的（在线走的就是它，快约十倍）。
        // 真连不上时 RunWithOfflineFallbackAsync 自己会退回离线并留痕，不需要问用户。
        // 配套的 CloseRunningUnrealEditors 也一起删了 —— 它的唯一调用点就在那段里。

        private async Task ShowUnrealSyncFinishedDialogAsync(
            UnrealSyncContext context,
            UnrealSyncResult result,
            UnrealSyncChangePlan changePlan,
            bool succeeded)
        {
            // 标题与正文跟状态条走**同一套判据**（succeeded = 窗口算出的 reportSuccess），
            // 不再看退出码：commandlet 只要工程别处有编译错误就会返回非 0，
            // 那是"工程的问题"，不是"这一轮同步没做成"。以前这里按退出码说话，
            // 于是会出现"状态条说完成、弹窗却让你去查退出码"的自相矛盾。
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
