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
        /// <summary>点「重新检测差异」：只算变更计划，不跑 Unreal。现在是「同步」区那颗按钮的入口。</summary>
        private async Task RunUnrealSyncDetectionAsync()
        {
            if (!TryBeginUnrealSyncOperation("重新检测差异"))
            {
                return;
            }

            try
            {
                await RunUnrealSyncDetectionCoreAsync();
            }
            finally
            {
                EndUnrealSyncOperation();
            }
        }

        private async Task RunUnrealSyncDetectionCoreAsync()
        {
            SaveUnrealSyncSettingsFromUi();
            var validation = ValidateUnrealSync();
            ApplyUnrealSyncValidation(validation);
            if (!validation.CanSync || validation.Context is null)
            {
                AppendLog(
                    LogKind.User,
                    $"重新检测同步台关联状态：{validation.Title}。{validation.Message}");
                return;
            }

            // 「重新检测差异」也要有自己的批次号与步号 —— 不然它和完整同步的日志
            // 在面板上混成一坨，报错时分不出是"检测"还是"同步"出的。
            BeginLogRun($"重新检测同步差异 · {validation.Context.Project.Name}");
            AppendLog(LogKind.User, "开始重新检测虚幻同步差异。");

            // 「重新检测差异」这条路不跑 Unreal，但它的头两步和完整同步是一样的：
            // 先导出剧情 CSV，再做全量扫描比较。所以也走计划区间，别再硬编码百分比。
            var detectionPlan = UnrealSyncProgressPlan.ForDetection();
            SetUnrealSyncProgress(
                true,
                detectionPlan.Caption(UnrealSyncProgressPlan.StoryCsvExport, "正在从 StoryDocument 生成剧情 CSV..."),
                false,
                detectionPlan[UnrealSyncProgressPlan.StoryCsvExport].At(5));
            // 进度浮条上的取消环也要对这条「不跑 Unreal」的路生效。
            // ShowGlobalProgress（上面那次 SetUnrealSyncProgress）刚建好这一轮的取消源，
            // 所以令牌要在这之后取，并且跑在 try 之前 —— catch 里要用它判断是否被取消。
            var cancellationToken = GetGlobalProgressCancellationToken();
            SyncPanel.SummaryText = "正在检测差异…";
            try
            {
                EnterLogStep(1, "生成剧情 CSV");
                await PrepareStoryCsvForUnrealSyncAsync(validation.Context.Project);
                cancellationToken.ThrowIfCancellationRequested();
                EnterLogStep(2, "扫描并比较差异");
                SetUnrealSyncProgress(
                    true,
                    detectionPlan.Caption(UnrealSyncProgressPlan.Detect, "正在检测虚幻同步差异..."),
                    false,
                    detectionPlan[UnrealSyncProgressPlan.Detect].At(10));
                var changePlan = await Task.Run(() => BuildUnrealSyncChangePlan(validation.Context));
                // 计划构建本身不接受令牌（它要读遍所有素材），所以取消只能在两步之间认。
                // 但认了就不能再铺结果：用户已经按了取消，却在几秒后看到一张“检测结果”表，
                // 会以为取消没生效。
                cancellationToken.ThrowIfCancellationRequested();
                RememberReusableSyncPlan(validation.Context, changePlan);
                // 变更细节已经并进 ApplyUnrealSyncChangePlan 了（原来还有一个
                // AppendUnrealSyncDiffDetails 往同一块区域再铺一遍、把每个文件名都列出来）。
                ApplyUnrealSyncChangePlan(changePlan);
                SetUnrealSyncStatus(
                    changePlan.HasChanges ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                    changePlan.HasChanges ? "检测到同步差异" : "没有同步差异",
                    changePlan.HasChanges ? "差异文件已列在下方。" : "工具箱项目、素材库和虚幻目标目录已经一致。");
                SetUnrealSyncProgress(false, string.Empty);
                AppendLog(LogKind.User, $"已重新检测虚幻同步差异：{changePlan.TotalChangedItems} 项。");
                EndLogStep(changePlan.HasChanges
                    ? $"检测到 {changePlan.TotalChangedItems} 项差异"
                    : "没有差异");
            }
            catch (OperationCanceledException)
            {
                SetUnrealSyncProgress(false, string.Empty);
                SetUnrealSyncStatus(InfoBarSeverity.Warning, "检测已取消", "本次差异检测没有完成。");
                SyncPanel.SummaryText = string.Empty;
                AppendLog(LogKind.Warning, "重新检测虚幻同步差异已取消。");
                EndLogStep("已取消");
            }
            catch (UnrealSyncBlockedException blocked)
            {
                SetUnrealSyncProgress(false, string.Empty);
                SetUnrealSyncStatus(InfoBarSeverity.Warning, "检测已阻止", blocked.Message);
                SyncPanel.SummaryText = "检测已阻止，原因见弹窗。";
                AppendLog(LogKind.Warning, blocked.Message);
                EndLogStep("检测被阻止");
                await ShowUnrealSyncBlockedDialogAsync(blocked.Message);
            }
            catch (Exception ex)
            {
                SetUnrealSyncProgress(false, string.Empty);
                SetUnrealSyncStatus(InfoBarSeverity.Error, "检测差异失败", ex.Message);
                SyncPanel.SummaryText = $"检测差异失败：{ex.Message}";
                AppendLog(LogKind.Error, "重新检测虚幻同步差异失败。", ex);
                EndLogStep($"失败：{ex.Message}");
            }
        }
    }
}
