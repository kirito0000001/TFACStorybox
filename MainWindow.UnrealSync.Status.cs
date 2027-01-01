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

        private void RefreshUnrealSyncStatus()
        {
            var validation = ValidateUnrealSync();
            ApplyUnrealSyncValidation(validation);
            // 顺手把「同步台配置」也刷一遍。它只读磁盘、不跑 Unreal，所以很便宜；
            // 而它的触发点恰好和状态刷新一模一样（进页面、换项目、换引擎、换文件夹）。
            _ = RunUnrealSyncPreflightCheck();
        }

        /// <summary>
        /// 跑一遍「同步台配置」检测并铺到检测层上。
        ///
        /// 只读磁盘，所以随点随跑。检查项与判定口径都在
        /// <see cref="UnrealSyncPreflightCheck"/> 里 —— 这个方法只负责
        /// "从界面上把路径取出来、把结果交给 VM"。
        ///
        /// <para>⚠️ **只读、不写盘**：预检不得创建目录，否则检测会改变被检测的状态，
        /// 写错的 .uproject 路径还会在别处造出目录。真同步时脚本会按需创建 Content/Movies。</para>
        /// </summary>
        /// <returns>检测是否成功完成（失败时 VM 里已经铺好失败原因）。</returns>
        private bool RunUnrealSyncPreflightCheck()
        {
            var enginePath = SyncPanel.EnginePath.Trim();
            var unrealProjectPath = SyncPanel.ProjectPath.Trim();

            try
            {
                // 参数顺序是 Run(unrealProjectPath, enginePath)。
                var result = UnrealSyncPreflightCheck.Run(unrealProjectPath, enginePath);
                _applicationViewModel.UnrealSync.ApplyCheckResult(result);
                return true;
            }
            catch (Exception exception)
            {
                _applicationViewModel.UnrealSync.ClearCheckResult($"检测失败：{exception.Message}");
                AppendLog(LogKind.Error, "同步台配置检测失败。", exception);
                return false;
            }
        }

        /// <summary>
        /// 点「同步台配置」里的「重新检测」：重扫磁盘、刷新那十几项检查，
        /// **不跑差异检测**（那是「同步」区那颗「重新检测差异」干的事）。
        ///
        /// 【为什么分两个入口】1fed984 之前配置层的「重新检测」复用的是差异检测事件，
        /// 于是点它只会重算同步差异、配置表一行都不会变 —— 页面上最直观的按钮和
        /// 它旁边的检查项根本不是一回事。修好目录 / 资产后点它，必须能看到红项消失。
        /// </summary>
        private void RunUnrealSyncConfigCheck()
        {
            if (_isUnrealSyncOperationRunning)
            {
                ShowUnrealSyncBusyTip("重新检测配置");
                return;
            }

            AppendLog(LogKind.User, "重新检测同步台配置。");
            if (!RunUnrealSyncPreflightCheck())
            {
                return;
            }

            var checkRows = _applicationViewModel.UnrealSync.CheckRows;
            AppendLog(
                LogKind.User,
                $"已重新检测同步台配置：共 {checkRows.Count} 项，合规 {checkRows.Count(row => row.IsCompliant)} 项。");
        }

        private void RefreshWorkbenchUnrealSyncTip()
        {
            if (UnrealSyncWorkbenchTipInfoBar is null)
            {
                return;
            }

            UnrealSyncWorkbenchTipInfoBar.IsOpen = false;
        }

        private void ApplyUnrealSyncValidation(UnrealSyncValidation validation)
        {
            SetUnrealSyncStatus(validation.Severity, validation.Title, validation.Message);
            // 校验信息也铺进同一张对比表 —— 检测之前它是这张表唯一的内容。
            //
            // 那些行是 Runner 里拼好的「类别：说明」文本，所以在第一个全角冒号处切开
            // （只切第一个：说明里可以再出现冒号）。拼装格式在 Runner 的
            // CreateUnrealSyncPlanItems 里，改那边时记得这里的假设。
            SyncPanel.ClearDiffRows();
            foreach (var item in validation.PlanItems)
            {
                var separator = item.IndexOf('：');
                SyncPanel.AddDiffRow(
                    separator > 0 ? item[..separator] : item,
                    string.Empty,
                    separator > 0 ? item[(separator + 1)..] : string.Empty);
            }

            SyncPanel.SummaryText = validation.Summary;
            // 同步台忙（检测 / 同步进行中）时不能把「确认同步」点回来：
            // 一边跑着任务、一边把入口重新打开，等于把互斥锁让给了第二次点击。
            _unrealSyncCanSync = validation.CanSync;
            SyncPanel.SyncButtonEnabled = _unrealSyncCanSync && !_isUnrealSyncOperationRunning;
        }

        private void SetUnrealSyncStatus(InfoBarSeverity severity, string title, string message)
        {
            SyncPanel.SetStatus(severity, title, message);
        }

        private void SetUnrealSyncProgress(
            bool isVisible,
            string message,
            bool isIndeterminate = true,
            double value = 0,
            string? detail = null)
        {
            // 页面内没有独立进度条，进度统一走全局浮层。
            if (isVisible)
            {
                if (!_isGlobalProgressVisible)
                {
                    ShowGlobalProgress("虚幻同步", message);
                }

                UpdateGlobalProgress(
                    message,
                    value,
                    string.IsNullOrWhiteSpace(detail)
                        ? "正在同步工具箱项目、素材库和 Unreal 目标目录。"
                        : detail,
                    isIndeterminate);
            }
            else if (_isGlobalProgressVisible && string.Equals(_globalProgressOperationTitle, "虚幻同步", StringComparison.Ordinal))
            {
                HideGlobalProgress();
            }
        }

        private void NotifyUnrealSyncFinishedIfInactive(UnrealSyncResult result, UnrealSyncChangePlan changePlan, bool succeeded)
        {
            if (_isWindowActive)
            {
                return;
            }

            // ⚠️ 先问一句"这套通知 API 在这个部署形态下到底能不能用"。
            //
            // 未打包（没走 MSIX）时它用不了：会去加载
            // Microsoft.WindowsAppRuntime.Insights.Resource.dll，而那个东西只在
            // 打包部署里才有 —— 于是每次同步完都记一条
            // 「找不到指定的模块」的 Warning。
            //
            // 那是**环境限制**，不是故障，更不是用户做错了什么。
            // 每次都报只会训练人忽略日志 —— 而那正是我们最不想要的（今天已经吃过一次亏：
            // 一堆假红里夹着一条真红）。所以问一句，不支持就静默跳过。
            if (!AppNotificationManager.IsSupported())
            {
                return;
            }

            try
            {
                var manager = AppNotificationManager.Default;
                manager.Register();

                // ⚠️ 标题与状态跟**状态条同一套判据**（调用方传进来的 succeeded），
                // 不看退出码：commandlet 只要工程别处有编译错误就会返回非 0，
                // 那是工程的问题，不是这一轮同步没做成。
                var title = succeeded ? "虚幻同步完成" : "虚幻同步未完整完成";
                var status = succeeded ? "同步成功" : "同步未完整完成";
                // 失败时把退出码附在括号里并**标注"仅作参考"**：它可能只是工程别处的
                // 编译错误导致的非 0，不能当成失败结论；但排查时它又是个有用的线索。
                var body = succeeded
                    ? $"{status}，处理 {changePlan.TotalChangedItems} 项。"
                    : $"{status}，处理 {changePlan.TotalChangedItems} 项（退出码 {result.ExitCode}，仅作参考）。";
                var notification = new AppNotificationBuilder()
                    .AddText(title)
                    .AddText(body)
                    .BuildNotification();
                notification.Tag = "UnrealSync";
                notification.Group = "GalExcleTools";
                manager.Show(notification);
            }
            catch (Exception ex)
            {
                // 走到这里才是真的出了意外（支持、但发不出去）。
                // 记 Info 不记 Warning：它不影响同步结果，不该在日志里摆出"有问题"的样子。
                AppendLog(LogKind.Info, $"虚幻同步完成通知发送失败（不影响同步结果）：{ex.Message}");
            }
        }

        /// <summary>
        /// 把变更计划铺成**一张对比表**：一行 = 一个类别变了多少。
        ///
        /// 只报数量与目标位置；具体文件到 Unreal 内容浏览器或日志里看。
        /// </summary>
        private void ApplyUnrealSyncChangePlan(UnrealSyncChangePlan changePlan)
        {
            SyncPanel.ClearDiffRows();

            if (!changePlan.HasChanges)
            {
                SyncPanel.AddDiffRow("（无变化）", "当前内容与虚幻项目一致", "不会启动 Unreal，也不会做本地提交。");
                SyncPanel.SummaryText = string.Empty;
                return;
            }

            // 改名排在素材前面：它先发生，而且它和"删除"是相反的事（一个保引用、一个断引用），
            // 摆在最前面看的人才知道工具没在乱来。
            if (changePlan.Renames.Count > 0)
            {
                SyncPanel.AddDiffRow(
                    "素材改名",
                    $"改名 {changePlan.Renames.Count} 个（保留引用）",
                    string.Join("；", changePlan.Renames.Take(4).Select(entry => entry.DisplayName))
                        + (changePlan.Renames.Count > 4 ? " 等" : string.Empty));
            }

            foreach (var group in changePlan.ImportGroups)
            {
                SyncPanel.AddDiffRow(
                    GetUnrealSyncDestinationDisplayName(group.Destination),
                    $"新增或更新 {group.Files.Count} 个",
                    group.Destination);
            }

            var importReasonText = DescribeUnrealSyncImportReasons(changePlan);
            if (importReasonText.Length > 0)
            {
                SyncPanel.AddDiffRow(
                    "导入原因",
                    importReasonText,
                    "按目标资产是否存在、源文件哈希、同步状态记录判定");
                AppendLog(LogKind.Info, $"导入原因：{importReasonText}");
            }

            foreach (var group in changePlan.DeleteGroups)
            {
                SyncPanel.AddDiffRow(
                    GetUnrealSyncDestinationDisplayName(group.Destination),
                    $"清理多余素材 {group.Assets.Count} 个",
                    group.Destination);
            }

            if (changePlan.StoryTables.Count > 0)
            {
                SyncPanel.AddDiffRow(
                    "剧情表",
                    $"更新 {changePlan.StoryTables.Count} 张",
                    GetUnrealAssetFolderPath(changePlan.StoryTables[0].TableAsset));
            }

            if (changePlan.StoryBranchesChanged)
            {
                SyncPanel.AddDiffRow(
                    "剧情选项分支",
                    $"更新 {changePlan.StoryBranches.Sum(source => source.Routes.Count)} 条",
                    UnrealSyncService.StoryBranchDataTableAssetPath);
            }

            if (changePlan.VoiceMapsChanged)
            {
                SyncPanel.AddDiffRow(
                    "剧情语音映射",
                    $"写入 {changePlan.VoiceMaps.Sum(entry => entry.AssignedCount)} 条",
                    UnrealSyncService.MusicPlayerBlueprintAssetPath);
            }

            if (changePlan.LustrationChanged)
            {
                SyncPanel.AddDiffRow(
                    "立绘信息表",
                    $"更新 {changePlan.LustrationRows.Count} 个角色",
                    UnrealSyncPathPolicy.LustrationInfoAsset);
            }

            if (changePlan.PortraitsChanged)
            {
                SyncPanel.AddDiffRow(
                    "小预览数据",
                    $"更新 {changePlan.PortraitRows.Count} 个角色",
                    UnrealSyncPathPolicy.PortraitsInfoAsset);
            }

            // 变量列表：几条请求，每条都是整个数组重写（不是增量）。
            if (changePlan.VariablePlan.Requests.Count > 0)
            {
                SyncPanel.AddDiffRow(
                    "变量列表",
                    $"写入 {changePlan.VariablePlan.Requests.Count} 组",
                    // 同一个变量名可能出现在两个目标蓝图里（UI_Story 与 MusicActor 都有 BGMaps），
                    // 列名只报"写了哪几个变量"，重复的合并掉，免得看起来像写错了。
                    string.Join("、", changePlan.VariablePlan.Requests
                        .Select(request => request.VariableName)
                        .Distinct(StringComparer.Ordinal)));
            }

            SyncPanel.SummaryText = string.Empty;
        }

        /// <summary>
        /// 目标目录 → 给人看的类别名。
        ///
        /// 这里必须跟着 <see cref="UnrealSyncPathPolicy"/> 的落点走，
        /// 否则对比表里会出现一串 /Game/... 路径当"类别名"。
        /// </summary>
        private static string GetUnrealSyncDestinationDisplayName(string destination)
        {
            // 中文名映射统一在 UnrealSyncPathPolicy（落点常量的唯一出处），这里只转调。
            return UnrealSyncPathPolicy.GetDestinationDisplayName(destination);
        }

        private static string GetUnrealAssetFolderPath(string assetPath)
        {
            var separatorIndex = assetPath.LastIndexOf('/');
            return separatorIndex > 0 ? assetPath[..separatorIndex] : assetPath;
        }

        /// <summary>把导入组里记的进组原因汇总成"目标资产缺失 12 个、源文件变化 3 个"这类文字。</summary>
        private static string DescribeUnrealSyncImportReasons(UnrealSyncChangePlan changePlan)
        {
            var counts = changePlan.ImportGroups
                .SelectMany(group => group.Files.Select(group.ReasonForSourceFile))
                .Where(reason => reason != UnrealSyncImportReason.None)
                .GroupBy(reason => reason)
                .OrderByDescending(group => group.Count())
                .Select(group => $"{group.Key.ToDisplayName()} {group.Count()} 个");
            return string.Join("、", counts);
        }
    }
}
