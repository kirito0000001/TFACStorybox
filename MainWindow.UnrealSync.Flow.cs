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
        /// <summary>点「全部重新同步」：走同一条同步流程，但强制全量重建计划。</summary>
        private async Task RunUnrealSyncWithFullResyncAsync()
        {
            await RunUnrealSyncFlowAsync(forceFullSync: true, actionName: "全部重新同步");
        }

        /// <summary>点「确认同步到虚幻」：完整同步流程。</summary>
        private Task RunUnrealSyncFlowAsync() => RunUnrealSyncFlowAsync(forceFullSync: false, actionName: "确认同步到虚幻");

        private async Task RunUnrealSyncFlowAsync(bool forceFullSync, string actionName)
        {
            if (!TryBeginUnrealSyncOperation(actionName))
            {
                return;
            }

            try
            {
                await RunUnrealSyncFlowCoreAsync(forceFullSync);
            }
            finally
            {
                EndUnrealSyncOperation();
            }
        }

        private async Task RunUnrealSyncFlowCoreAsync(bool forceFullSync)
        {
            SaveUnrealSyncSettingsFromUi();
            var validation = ValidateUnrealSync();
            ApplyUnrealSyncValidation(validation);
            if (!validation.CanSync || validation.Context is null)
            {
                AppendLog(
                    LogKind.User,
                    $"同步未开始：{validation.Title}。{validation.Message}");
                return;
            }

            // 进度条按阶段加权分配（见 UnrealSyncProgressPlan）：各段耗时差得很远
            // —— 写清单不到一秒、Unreal 执行几十秒、同步前提交在 LFS 工程上可能几分钟 ——
            // 平摊会让快的阶段一闪而过、慢的阶段一路龟速。
            var progressPlan = UnrealSyncProgressPlan.ForSync();
            var csvExportBand = progressPlan[UnrealSyncProgressPlan.StoryCsvExport];
            var detectBand = progressPlan[UnrealSyncProgressPlan.Detect];

            // 这里的顺序是"先导出剧情 CSV、再做差异检测"，所以进度也从 CSV 那一段开始报 ——
            // 原来这一段被硬编码成 4%，和计划里其它阶段的百分比互相打架。
            SetUnrealSyncProgress(
                true,
                progressPlan.Caption(UnrealSyncProgressPlan.StoryCsvExport, "正在从 StoryDocument 生成剧情 CSV..."),
                false,
                csvExportBand.At(5));
            SyncPanel.SummaryText = forceFullSync ? "正在准备全量重新同步…" : "正在计算变更…";
            var syncCancellationToken = GetGlobalProgressCancellationToken();
            UnrealSyncChangePlan changePlan;
            // 崩溃/取消时用来做「部分成功」补偿：拿到计划之后才赋值，
            // 没走到检测就失败的（生成 CSV 失败）为 null，那种情况本来也没有可记的。
            UnrealSyncChangePlan? planForRecovery = null;
            DateTime? unrealExecutionStartedAtUtc = null;
            try
            {
                // 开一个新日志批次。之后每一行都带 run= 与 step=，
                // 出了错一眼看得出是哪一次、哪一段（以前没有这个，翻日志分不出谁是谁）。
                BeginLogRun($"同步到虚幻 · {validation.Context.Project.Name}");
                AppendLog(
                    LogKind.User,
                    forceFullSync ? "开始全量重新同步到虚幻。" : "开始增量同步到虚幻。");
                syncCancellationToken.ThrowIfCancellationRequested();

                EnterLogStep(1, "生成剧情 CSV");
                await PrepareStoryCsvForUnrealSyncAsync(validation.Context.Project);
                syncCancellationToken.ThrowIfCancellationRequested();

                EnterLogStep(2, "检测虚幻同步差异");
                SetUnrealSyncProgress(
                    true,
                    progressPlan.Caption(UnrealSyncProgressPlan.Detect, "正在检测虚幻同步差异..."),
                    false,
                    detectBand.At(5));

                // 图集模式：先补打该重打的图集，再建计划。
                // 顺序不能反 —— 导入组要按"图集 png 到底在不在"决定列哪些文件。
                // 纯图片模式这里直接返回空，不产生任何开销。
                var atlasPreparation = await PrepareLustrationAtlasesAsync(validation.Context, syncCancellationToken);
                syncCancellationToken.ThrowIfCancellationRequested();
                if (atlasPreparation.Packed.Count > 0)
                {
                    var packedSpriteCount = atlasPreparation.Packed.Sum(item => item.Result.FramesByOrdinal.Count);
                    AppendLog(
                        LogKind.Info,
                        $"立绘图集：补打 {atlasPreparation.Packed.Count} 份，共 {packedSpriteCount} 个精灵。");
                }

                // 装不进一页的合集已经退回普通贴图了。**必须说出来** ——
                // 不说的话，用户会以为这一组也是精灵，然后在引擎里看到一堆单独的贴图。
                foreach (var skip in atlasPreparation.Skipped)
                {
                    AppendLog(
                        LogKind.Warning,
                        $"立绘图集跳过「{skip.AtlasName}」：{skip.Reason}。这一组会按普通贴图同步。");
                }

                // ── 能复用就复用 ─────────────────────────────────────────
                // 「重新检测差异」刚算过一份、或者连着点两次同步时，输入根本没变，
                // 没必要把整份计划（读 73 个 CSV、7 份章节文档、枚举所有图层目录）
                // 再算一遍。
                //
                // ⚠️ 复用**只**发生在 IsPlanReusable 点头的时候：它逐个 stat 源文件和
                // 计划依赖的元数据 JSON（角色 / 章节 / 语音映射 / 语种）、逐个比目录写入时间，
                // 任何一处对不上就返回 false。反过来（多算一次）的代价是一两秒，
                // 正向错了的代价是"按过期计划去删改资产"—— 不对等。
                // 全量同步时也一律不复用：那条路的语义就是从头重建。
                // ⚠️ 图集模式不复用：检测那趟**不打包**（不碰 Pillow），算出来的计划里
                // 没有每格的矩形；真同步前必须重新打包才能建精灵。复用一份"没打过包"
                // 的计划，等于把图集同步整段跳过。
                var canReusePlan =
                    !forceFullSync &&
                    validation.Context.LustrationMode == LustrationSyncMode.ImageOnly;
                var reusablePlan = canReusePlan ? await TakeReusableSyncPlanAsync(validation.Context) : null;
                if (reusablePlan is not null)
                {
                    changePlan = reusablePlan;
                    planForRecovery = changePlan;
                    AppendLog(LogKind.Info, "输入没有任何变化，沿用上一次检测的结果，跳过整轮扫描。");
                }
                else
                {
                    changePlan = await Task.Run(() => BuildUnrealSyncChangePlan(validation.Context, forceFullSync, atlasPreparation));
                    planForRecovery = changePlan;
                }
                syncCancellationToken.ThrowIfCancellationRequested();
            }
            catch (UnrealSyncBlockedException blocked)
            {
                // 产品规则拦住的（例如项目配了三种语言、而虚幻只有两个语音槽位）。
                // 这不是故障，所以不写 Error 堆栈，改成"说清楚 + 弹窗"。
                SetUnrealSyncProgress(false, string.Empty);
                SetUnrealSyncStatus(InfoBarSeverity.Warning, "同步已阻止", blocked.Message);
                SyncPanel.SummaryText = "同步已阻止，原因见弹窗。";
                AppendLog(LogKind.Warning, blocked.Message);
                EndLogStep("同步被阻止");
                await ShowUnrealSyncBlockedDialogAsync(blocked.Message);
                return;
            }
            catch (OperationCanceledException)
            {
                SetUnrealSyncProgress(false, string.Empty);
                SetUnrealSyncStatus(InfoBarSeverity.Warning, "同步已取消", "本次同步在准备阶段被取消，Unreal 工程没有被改动。");
                SyncPanel.SummaryText = string.Empty;
                AppendLog(LogKind.Warning, "同步准备阶段已取消。");
                EndLogStep("准备阶段已取消");
                return;
            }
            catch (Exception ex)
            {
                SetUnrealSyncProgress(false, string.Empty);
                // 这一段现在同时罩着三件事：导出剧情 CSV、检测差异、图集打包。
                // 报错口径按"同步准备"写，别再把图集打包失败说成"剧情CSV失败" ——
                // 那样用户会去翻 CSV，而真正出错的地方根本不在那儿。
                SetUnrealSyncStatus(InfoBarSeverity.Error, "同步准备失败", ex.Message);
                SyncPanel.SummaryText = $"同步准备失败：{ex.Message}";
                AppendLog(LogKind.Error, "同步准备失败（剧情CSV / 差异检测 / 图集打包）。", ex);
                EndLogStep("同步准备失败");
                return;
            }
            ApplyUnrealSyncChangePlan(changePlan);
            if (!changePlan.HasChanges)
            {
                SetUnrealSyncProgress(false, string.Empty);
                SetUnrealSyncStatus(InfoBarSeverity.Informational, "无需同步", "没有检测到素材、CSV 或立绘数据资产变动，本次不会启动虚幻同步。");
                SyncPanel.SummaryText = string.Empty;
                EndLogStep("没有检测到变化，本次不启动虚幻同步");
                return;
            }

            SetUnrealSyncProgress(
                true,
                progressPlan.Caption(UnrealSyncProgressPlan.Detect, "差异检测完成，准备执行同步..."),
                false,
                detectBand.At(100));
            // ⚠️ 这里原来会弹一个「检测到编辑器正在运行，建议先关闭」的对话框，
            // 并可选"关闭后同步"。在线执行上线之后**那条建议正好是反的**：
            // 编辑器开着才是我们要的 —— 在线走的就是它，比冷启一个无头实例快约十倍；
            // 真连不上，RunWithOfflineFallbackAsync 会自己退回离线并在日志里留痕。
            // 所以那段连同 CloseRunningUnrealEditors 一起删了（2026-10-12）。
            SetUnrealSyncStatus(InfoBarSeverity.Informational, "正在同步", "正在生成导入清单并调用 Unreal Editor，请等待引擎完成资源导入。");

            // 遮罩放在这里而不是更早：检测阶段有两条提前返回（CSV 生成失败 / 无需同步），
            // 早显示就得在每个出口补一次 Hide，漏一个就把界面锁死。
            VoiceBusyOverlay.Show("正在同步到虚幻…", BusyOverlayStyle.ScanRadar);
            try
            {
                // 同步前的回退点：**全量本地提交**（取代原先给 Unreal 工程打 zip）。
                //
                // 口径：只提交、不推送。同步是高频动作，顺手往远端推是在替用户做他没同意的事。
                // 没有仓库、或提交失败，都**不阻断同步** —— 那只是回退点，不是前置条件；
                // 但必须说清楚"这次没有可回退的提交点"，用户以为有、实际没有是最坏的情况。
                var commitBand = progressPlan[UnrealSyncProgressPlan.LocalCommit];
                EnterLogStep(3, "提交同步前的本地改动");
                SetUnrealSyncProgress(
                    true,
                    progressPlan.Caption(UnrealSyncProgressPlan.LocalCommit, "正在提交同步前的本地改动..."),
                    false,
                    commitBand.At(0));
                var unrealProjectRoot = Path.GetDirectoryName(validation.Context.UnrealProjectPath) ?? string.Empty;
                UnrealSyncGitCommitResult commitResult;
                try
                {
                    commitResult = await UnrealSyncGitCommitService.CommitEverythingAsync(
                        unrealProjectRoot,
                        $"同步前快照：{DateTime.Now:yyyy-MM-dd HH:mm:ss}（{validation.Context.Project.Name}）",
                        commitProgress =>
                        {
                            // ⚠️ **必须 marshal 回 UI 线程**。
                            // 这个回调是从 UnrealSyncProcessRunner 的轮询循环里发出来的，
                            // 而那个循环在线程池线程上（它内部用了 ConfigureAwait(false)）——
                            // 直接在回调里动界面是跨线程访问 UI，轻则 COM 异常、重则界面状态乱掉。
                            // （同步那条路没这个问题：它用的是 Progress<T>，那个自己会 marshal；
                            //   而这里传的是裸 Action<string>，没有任何 marshalling。2026-10-13 实测踩到。）
                            if (!DispatcherQueue.HasThreadAccess)
                            {
                                DispatcherQueue.TryEnqueue(() => ApplyCommitProgress(commitProgress));
                                return;
                            }

                            ApplyCommitProgress(commitProgress);
                        },
                        syncCancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // 用户是通过进度条上的取消按钮中止的，不是 git 提交失败。
                    // 这里必须原样放行给下面的 OperationCanceledException 分支：
                    // 否则会被当成「没有回退点」再弹一次"仍然继续同步 / 取消同步"，
                    // 用户明明刚按了取消，却收到一个问要不要继续的框。
                    throw;
                }
                catch (Exception commitError)
                {
                    // 异常信息可能是空的（某些 COM 异常就是没有 Message），
                    // 那样上面那句提示就变成"失败："后面什么都没有 —— 等于没说。
                    // 所以空的时候退成类型名，并且**把完整异常写进日志**（文件里能看堆栈）。
                    var reason = string.IsNullOrWhiteSpace(commitError.Message)
                        ? commitError.GetType().Name
                        : commitError.Message;
                    AppendLog(LogKind.Error, "同步前的本地提交失败。", commitError);
                    commitResult = new UnrealSyncGitCommitResult(
                        false,
                        false,
                        string.Empty,
                        $"同步前的本地提交失败：{reason}。",
                        Failed: true);
                }

                // 提交进度：既进进度条也进日志。
                // 抽成方法是为了让上面的 marshal 能复用同一段逻辑 ——
                // 两条路径（UI 线程直调 / 排队回来）做的事情必须一模一样。
                void ApplyCommitProgress(UnrealSyncGitCommitProgress commitProgress)
                {
                    // 这一段 git add -A 在 LFS 工程上可能几分钟，
                    // 只进日志等于进度条在这段是冻的 —— 用户看到的就是卡死。
                    SetUnrealSyncProgress(
                        true,
                        progressPlan.Caption(UnrealSyncProgressPlan.LocalCommit, commitProgress.Message),
                        false,
                        commitBand.At(commitProgress.SubPercent));
                    if (!commitProgress.IsTick)
                    {
                        AppendLog(LogKind.Info, $"[Sync Commit] {commitProgress.Message}");
                    }
                }

                SetUnrealSyncProgress(
                    true,
                    progressPlan.Caption(UnrealSyncProgressPlan.LocalCommit, "同步前的本地提交已完成"),
                    false,
                    commitBand.At(100));

                if (commitResult.Failed)
                {
                    // **提交失败 = 没有回退点**，而下一步就要动 Unreal 工程了 ——
                    // 万一同步把东西弄坏，回不去。所以这里必须问一次。
                    //
                    // 注意和下面那条区分开："不是仓库"是**预期内**的（用户可能故意不用
                    // 版本控制），提示一句就够；而失败是**出了意外**，得让人明确决定。
                    var proceed = await _dialogService.ShowAsync(new DialogRequest(
                        "同步前的本地提交失败",
                        $"{commitResult.Detail}\n\n"
                        + "现在继续的话，这一次没有可回退的提交点 —— "
                        + "万一同步结果不对，只能在 Unreal 里手动改回去。\n\n"
                        + "可以先取消，把 git 那边的问题解决掉再来。常见原因是："
                        + "git 不在 PATH 里、工程所在的盘不可写、或者有别的进程占着 .git/index.lock。",
                        "仍然继续同步",
                        "取消同步"));
                    if (proceed != DialogResultKind.Primary)
                    {
                        SetUnrealSyncStatus(
                            InfoBarSeverity.Warning,
                            "已取消同步",
                            "同步前的本地提交失败，你选择了先不同步。Unreal 工程没有被改动。");
                        AppendLog(LogKind.User, "同步前的本地提交失败，用户选择先不同步。");
                        EndLogStep("用户取消：本地提交失败，没有回退点");
                        return;
                    }

                    AppendLog(LogKind.Warning, "同步前的本地提交失败，用户选择继续（本次没有回退点）。");
                }
                else if (commitResult.IsRepository)
                {
                    AppendLog(LogKind.User, commitResult.Detail);
                }
                else
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "没有可回退的提交点",
                        commitResult.Detail + " 建议把 Unreal 工程纳入 git，或在同步前自行备份。");
                }
                syncCancellationToken.ThrowIfCancellationRequested();

                // Unreal 这一段有**两个进度来源**，必须分开映射：
                //   · Prepare —— C# 在写清单、写脚本、构造启动参数（RunAsync 早期那几条，
                //     Stage 标成 prepare）；
                //   · 脚本自己 —— 它的百分比从 60 起步（60 之后才到 100），
                //     见 UnrealSyncProgressPlan.NormalizeScriptPercent。
                // 以前不区分来源、一律按 Execute 段算，于是"写清单"那一刻进度条会直接
                // 顶到执行段的 60% 位置，脚本一启动又跳一次；Prepare 段成了永远走不到的摆设。
                var executeBand = progressPlan[UnrealSyncProgressPlan.Execute];
                var prepareBand = progressPlan[UnrealSyncProgressPlan.Prepare];
                EnterLogStep(4, "执行 Unreal 同步（导入 / 改名 / 清理 / 写变量）");
                // 记"上一个报过的阶段名"，只在阶段**变了**的时候写日志 ——
                // 进度文件每几百毫秒更新一次，每次都写会把日志刷爆。
                string? lastLoggedUnrealStage = null;
                var progress = new Progress<UnrealSyncProgressUpdate>(update =>
                {
                    // 「细节」：脚本报的项数（例如"已导入 3/12"）原来在 C# 侧被丢掉了，现在带上。
                    var countText = string.IsNullOrWhiteSpace(update.CountText)
                        ? string.Empty
                        : $"（{update.CountText}）";
                    var isPreparePhase = string.Equals(
                        update.Stage,
                        UnrealSyncProgressPlan.Prepare,
                        StringComparison.Ordinal);
                    var phase = isPreparePhase
                        ? UnrealSyncProgressPlan.Prepare
                        : UnrealSyncProgressPlan.Execute;
                    var phaseBand = isPreparePhase ? prepareBand : executeBand;
                    // 准备段直接用它自己的 0..100；脚本段要把 60..100 摊成 0..100。
                    var subPercent = isPreparePhase
                        ? update.Percent
                        : UnrealSyncProgressPlan.NormalizeScriptPercent(update.Percent);
                    SetUnrealSyncProgress(
                        true,
                        progressPlan.Caption(phase, update.Message + countText),
                        false,
                        phaseBand.At(subPercent));

                    // 每换一个阶段就记一行 —— 报错时看得出现在走到哪了。
                    // 以前只有进度条会动、日志不跟着记，出了错看不出是在哪一段出的
                    // （2026-10-12 就是这个问题：报错在状态条上，日志里却没有上下文）。
                    if (!string.IsNullOrWhiteSpace(update.Stage) &&
                        !string.Equals(update.Stage, lastLoggedUnrealStage, StringComparison.Ordinal))
                    {
                        lastLoggedUnrealStage = update.Stage;
                        // 英文方括号标签 + key=value —— 照零境的写法（它的是
                        // `[Backup] character=... path=...`、`[Step5 Detection Summary] added=1 ...`）。
                        // 这样是**机器可读**的：出问题时一眼看得出在哪个阶段、第几项，
                        // 也方便事后按 stage= 去搜。界面上给人看的话在状态条那边，不冲突。
                        var logPhase = isPreparePhase ? "Prepare" : "Execute";
                        AppendLog(
                            LogKind.Info,
                            $"[Sync {logPhase}] stage={update.Stage} completed={update.Completed} total={update.Total} message={update.Message}");
                    }
                });
                // 从真正开始执行 Unreal 之前取补偿记账的基准时刻，避免把
                // 准备 / git 阶段的其它进程写入误算成本轮导入。
                unrealExecutionStartedAtUtc = DateTime.UtcNow;
                var result = await RunUnrealSyncAsync(validation.Context, changePlan, progress, syncCancellationToken);
                var report = result.Report;
                // ⚠️ 这里**不看 ExitCode**。判成败的口径是：
                // ① 结果文件是这一轮写的（RunAsync 里的 verdict 已经把关）；
                // ② 结果里的逐项计数对得上；
                // ③ 复扫验证全过（下面那条）。
                // commandlet 只要工程里别处有编译错误就会返回非 0，那跟本轮成不成无关 ——
                // 之前这里留着 `result.ExitCode == 0`，等于同一个决定有两个判据，
                // 结果就是"结果新鲜、内容也对，却报同步未完整完成"。
                // 退出码仍然会显示在下面那些话里，那是给人看的参考，不是判据。
                // **复扫验证**：脚本执行完会再扫一遍实际状态，逐项核对计划里的每一条
                // （该导入的资产在不在、该删掉的资产是不是真没了）。
                //
                // 这是零境那边最该学的一层：光比计数拦不住"数对但内容是错的"——
                // 导入了 27 个文件、但不是那 27 个，计数照样对得上。
                var expectedVerificationCount =
                    changePlan.ImportGroups.Sum(group => group.Files.Count) +
                    changePlan.DeleteGroups.Sum(group => group.Assets.Count) +
                    changePlan.Renames.Count;
                var failedVerifications = report?.Verification
                    .Where(entry => !entry.Ok)
                    .Select(entry => entry.DisplayName)
                    .ToList() ?? [];
                var verificationPassed =
                    report is not null &&
                    report.Verification.Count >= expectedVerificationCount &&
                    failedVerifications.Count == 0;

                // 变量列表也要对账：脚本写入 / 确认未变的组数，必须等于计划里的请求数。
                // 这一段以前完全不在判据里 —— 写变量失败会 add_error，但"脚本根本没走到
                // 变量段"（异常吞掉 / 清单缺字段）时可能一条 error 都没有，最后报成功。
                var plannedVariableCount = changePlan.VariablePlan.Requests.Count;
                var confirmedVariableCount = report is null
                    ? 0
                    : report.VariablesWritten + report.VariablesUnchanged;
                var variablesComplete = report is not null && confirmedVariableCount == plannedVariableCount;

                // 图集精灵也要对账：数组里每一格都是精灵路径，少建一只就是一个空引用，
                // 而"导入计数"看不出来（导入的是图集，不是精灵）。
                // 没打包时两边都是 0，这条判断自然成立。
                var plannedAtlasSpriteCount = changePlan.PackedAtlases
                    .Sum(item => item.Result.FramesByOrdinal.Count);
                var atlasSpritesComplete =
                    report is not null && report.SpritesConfirmed == plannedAtlasSpriteCount;

                var reportSuccess =
                    report is { ProtocolVersion: 1, Completed: true, Success: true } &&
                    report.ImportedCount == changePlan.ImportGroups.Sum(group => group.Files.Count) &&
                    report.StoryTableCount == changePlan.StoryTables.Count &&
                    (!changePlan.StoryBranchesChanged || report.StoryBranchesUpdated) &&
                    (!changePlan.VoiceMapsChanged || report.VoiceMapsUpdated) &&
                    (!changePlan.LustrationChanged || report.LustrationUpdated) &&
                    (!changePlan.PortraitsChanged || report.PortraitsUpdated) &&
                    variablesComplete &&
                    atlasSpritesComplete &&
                    verificationPassed;
                SetUnrealSyncStatus(
                    reportSuccess ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                    reportSuccess ? "同步完成" : "同步未完整完成",
                    reportSuccess
                        ? $"Unreal 已确认导入 {report!.ImportedCount} 项、更新 {report.StoryTableCount} 张表{(report.StoryBranchesUpdated ? "，并刷新剧情选项分支" : string.Empty)}{(report.VoiceMapsUpdated ? "，并刷新剧情语音映射" : string.Empty)}{(plannedVariableCount > 0 ? $"，并确认 {confirmedVariableCount} 组变量" : string.Empty)}，复扫 {report.Verification.Count} 项全部核对通过。"
                        : report is null
                            ? $"退出码 {result.ExitCode}，但没有收到结构化结果文件：{result.ResultPath}"
                            : failedVerifications.Count > 0
                                ? $"复扫验证没通过：{string.Join("；", failedVerifications.Take(6))}"
                                  + (failedVerifications.Count > 6 ? $" 等 {failedVerifications.Count} 项" : string.Empty)
                                : !variablesComplete
                                    ? $"变量列表没有全部确认：计划 {plannedVariableCount} 组，结果只确认了 {confirmedVariableCount} 组。"
                                    : string.Join(" ", report.Errors.DefaultIfEmpty($"退出码 {result.ExitCode}，部分计划项没有完成。")));
                // 回退点那一行：以前是 zip 备份路径，现在是本地提交的 HEAD。
                // 完成后不再往面板里铺清单：结果看上面那条状态，明细看日志。
                SyncPanel.SummaryText = string.Empty;

                // ⚠️ **错误和警告要一条不落进日志。**
                //
                // 以前它们只进了状态条和进度浮层 —— 而那两个都是"看过去就没了"的东西：
                // 状态条会被下一次操作覆盖、浮层会自己消失。事后能拿来对账的只有日志，
                // 尤其是 runtime.log 那份全量文件。
                //
                // 2026-10-13 用户的原话：「你的 log 甚至没有提醒写的多」——
                // 说的就是：状态条里那一大串错误，日志里一条都找不到，
                // 于是想把它贴出来的时候无从下手。
                if (!reportSuccess && report is not null)
                {
                    foreach (var error in report.Errors)
                    {
                        AppendLog(LogKind.Error, error);
                    }
                }

                // 警告**成功时也要记**。
                // 「清理跳过」「旧资产被编辑器占用」「图集跳过」这类都在警告里，
                // 原来只在失败时输出，于是同步显示"成功"、图上却留着一批没删掉的资产，
                // 用户完全没线索（2026-12-04 图集删不掉就是这么被藏住的）。
                // 只展开前 12 条，避免一次几百条把面板刷爆；完整内容在 Unreal 输出日志里。
                if (report is not null && report.Warnings.Count > 0)
                {
                    foreach (var warning in report.Warnings.Take(12))
                    {
                        AppendLog(LogKind.Warning, warning);
                    }

                    if (report.Warnings.Count > 12)
                    {
                        AppendLog(
                            LogKind.Warning,
                            $"……另有 {report.Warnings.Count - 12} 条警告未展开（完整内容见 Unreal 输出日志）。");
                    }
                }

                if (reportSuccess)
                {
                    await Task.Run(() => _unrealSyncService.WriteState(validation.Context, changePlan));
                    SetUnrealSyncProgress(true, "同步完成 100%", false, 100);
                    _unrealSyncCanSync = false;
                    SyncPanel.SyncButtonEnabled = false;
                    SyncPanel.ClearDiffRows();
                    SyncPanel.AddDiffRow(
                        "本次同步",
                        $"已应用 {changePlan.TotalChangedItems} 项",
                        "计划已经执行完毕；如需继续，请先重新检测差异。");
                    // 成功文案不再带退出码：退出码只是参考值，可能因为工程别处的编译错误
                    // 返回非 0。既然判据已经不采信它，就别把它摆在"完成"的结论旁边，
                    // 否则用户会以为"完成"和"退出码非 0"是两件互相矛盾的事。
                    CompleteGlobalProgress("虚幻同步完成", $"处理 {changePlan.TotalChangedItems} 项");
                }
                else
                {
                    // ⚠️ **部分成功也要记，而且必须记。**
                    //
                    // 以前这里是"什么都不记"，后果是：只要有一项没过，下次就把**全部**
                    // 重新导一遍 —— 用户 2026-10-13 的原话是「每次都要全量导入」，
                    // 368 个素材每次重导几分钟，而其中绝大多数上一次就已经导好了。
                    //
                    // 现在把这次**确实成功了的**记下来：
                    // 失败的下次还会来（不会漏），成功的下次不再重做（不再全量）。
                    // 部分成功只记「复扫确实通过」的导入 —— 计划里的导入项减掉它们就是：
                    // 复扫失败的、以及根本不在复扫结果里的（脚本提前退出 / 源文件缺失）。
                    // 不能只拿 Ok=false 的条目当失败清单：复扫条目少了同样意味着没导入，
                    // 记进状态后下一轮会被当成「已同步」永久跳过。
                    var plannedImportPaths = changePlan.ImportGroups
                        .SelectMany(group => group.Files.Select(file =>
                            UnrealSyncService.BuildAssetObjectPath(group.Destination, file)))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var failedVerificationPaths = report?.Verification
                        .Where(entry => !entry.Ok)
                        .Select(entry => entry.ObjectPath)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase)
                        ?? [];
                    var verifiedImportPaths = report?.Verification
                        .Where(entry => entry.Ok && !failedVerificationPaths.Contains(entry.ObjectPath))
                        .Select(entry => entry.ObjectPath)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase)
                        ?? [];
                    var failedImportPaths = plannedImportPaths
                        .Where(path => !verifiedImportPaths.Contains(path))
                        .ToList();
                    var tablesComplete = report is not null &&
                        report.StoryTableCount == changePlan.StoryTables.Count;
                    await Task.Run(() => _unrealSyncService.WriteState(
                        validation.Context,
                        changePlan,
                        failedImportPaths,
                        tablesComplete: tablesComplete,
                        wholeRunSucceeded: false));

                    var totalImports = changePlan.ImportGroups.Sum(group => group.Files.Count);
                    var recorded = Math.Max(totalImports - (failedImportPaths?.Count ?? 0), 0);
                    CompleteGlobalProgress("虚幻同步未完整完成", report is null
                        ? "Unreal 未返回结构化结果，本次没有可记录的成功项。"
                        : $"已记下成功的 {recorded} 项，下次只会补做没成的那些。 "
                          + string.Join("；", report.Errors.DefaultIfEmpty("部分计划项没有完成。")));
                }

                // 日志颜色也跟**同一套判据**走。以前这里看退出码，于是会出现
                // 「状态条说同步完成、日志却标黄并写着退出码」的自相矛盾 ——
                // 而用户恰恰会拿日志去和状态条对账。
                AppendLog(reportSuccess ? LogKind.User : LogKind.Warning, $"虚幻同步结束，退出码：{result.ExitCode}（仅作参考）");
                // 给这一步收尾，并写清结论 —— 结论就是上面那条状态条上的话，
                // 不另造一套说法（零境那边也是复用各步已有的摘要文案）。
                EndLogStep(reportSuccess
                    ? $"完成，导入 {report!.ImportedCount} 项、复扫 {report.Verification.Count} 项全部通过"
                    : "未完整完成，详情见上");
                if (!_closeAfterUnrealSync)
                {
                    NotifyUnrealSyncFinishedIfInactive(result, changePlan, reportSuccess);
                    try
                    {
                        await ShowUnrealSyncFinishedDialogAsync(validation.Context, result, changePlan, reportSuccess);
                    }
                    catch (Exception dialogError)
                    {
                        // 弹窗 / 打开项目 / 打开日志目录都是**收尾动作**，它们失败不能倒过来
                        // 把已经成功的同步改判成失败（同步状态在前面已经写好了）。
                        AppendLog(LogKind.Warning, "同步结束后的收尾操作没有完成（不影响同步结果）。", dialogError);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                CompleteGlobalProgress("虚幻同步已取消", "已停止当前同步步骤；如果 Unreal 命令进程已经启动，工具箱会尝试一并终止。");
                SetUnrealSyncStatus(InfoBarSeverity.Warning, "同步已取消", "本次虚幻同步没有完成。已写入的临时清单或 Unreal 侧中途导入结果可能会保留。");
                AppendLog(LogKind.Warning, "虚幻同步已取消。");
                await TryRecordPartialImportsAsync(validation.Context, planForRecovery, unrealExecutionStartedAtUtc);
                EndLogStep("已取消");
            }
            catch (Exception ex)
            {
                CompleteGlobalProgress("虚幻同步失败", ex.Message);
                SetUnrealSyncStatus(InfoBarSeverity.Error, "同步失败", ex.Message);
                // 这条 Error 会带完整异常（含内部异常）—— 用户就是靠它把报错贴出来定位的。
                AppendLog(LogKind.Error, "虚幻同步失败。", ex);
                // 崩溃时结果文件根本没有，正常那条 WriteState 走不到 ——
                // 不在这儿补一刀，这一轮已经导好的东西下次会原样重导一遍。
                await TryRecordPartialImportsAsync(validation.Context, planForRecovery, unrealExecutionStartedAtUtc);
                EndLogStep($"失败：{ex.Message}");
            }
            finally
            {
                // 这份计划已经把该做的做完了（成功、失败、取消都算一次尝试），
                // 留着它只会让下一次同步重新执行一遍同样的动作。
                ForgetReusableSyncPlan();
                if (_closeAfterUnrealSync)
                {
                    HideGlobalProgress();
                }
                else
                {
                    await HideGlobalProgressAfterDelayAsync();
                }
                VoiceBusyOverlay.Hide();
                // 同步可能已经往 Unreal 里建了目录 / 导了资产，配置层的磁盘检查结果会过期；
                // 这里顺手重扫一遍，而不是让用户对着一张旧的红字表。
                RunUnrealSyncPreflightCheck();
                RefreshWorkbenchUnrealSyncTip();
            }
        }

        /// <summary>
        /// 同步被产品规则拦住时的说明弹窗（例如"项目里配了三种语言，虚幻只有两个槽位"）。
        ///
        /// <para>用弹窗而不是只写状态条：这类问题的解决办法在**另一个页面**（语音工具栏），
        /// 用户必须知道去哪里改；只写一行状态条，关掉窗口就再也找不到了。</para>
        /// </summary>
        private async Task ShowUnrealSyncBlockedDialogAsync(string message)
        {
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap
            });

            await _dialogService.ShowContentAsync(new ContentDialogRequest(
                "同步已阻止",
                panel,
                "知道了",
                "关闭"));
        }
    }
}
