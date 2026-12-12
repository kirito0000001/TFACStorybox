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
        private void ApplyUnrealSyncSettingsToUi()
        {
            if (SyncPanel is null)
            {
                return;
            }

            // 形态先铺：面板的 setter 内部会压住 Checked 事件，
            // 所以这里不会反过来触发一次"用户切换"。
            SyncPanel.LustrationMode = LustrationSyncModeExtensions.Parse(_appSettings.LustrationSyncMode);
            SelectUnrealSyncProject(_appSettings.UnrealToolProjectFolderName);
            ApplySelectedUnrealProjectBindingToUi();
        }

        private void LoadUnrealSyncProjectOptions()
        {
            var selectedFolderName = GetSelectedUnrealSyncProject()?.FolderName ?? _appSettings.UnrealToolProjectFolderName;
            _isLoadingUnrealSyncProjects = true;
            SyncPanel.BeginProjectOptions();
            try
            {
                foreach (var project in GetProjects())
                {
                    // 卡片内容归窗口的业务（CreateUnrealSyncProjectCard 用的是窗口的资源），
                    // 面板只负责把卡片和它对应的下拉项一起放进去。
                    SyncPanel.AddProjectOption(
                        project.FolderName,
                        $"{project.Name} / {project.Code}",
                        CreateUnrealSyncProjectCard(project, selectedFolderName));
                }

                SelectUnrealSyncProject(selectedFolderName);
            }
            finally
            {
                _isLoadingUnrealSyncProjects = false;
            }
        }

        private GridViewItem CreateUnrealSyncProjectCard(ProjectInfo project, string? selectedFolderName)
        {
            var isSelected = string.Equals(project.FolderName, selectedFolderName, StringComparison.OrdinalIgnoreCase);
            var binding = _projectWorkspaceService.ReadProjectUnrealBinding(project);
            var footer = binding.IsComplete
                ? "已保存虚幻关联"
                : "未完整关联";
            if (isSelected)
            {
                footer = $"当前选择 · {footer}";
            }

            var item = DashboardCardFactory.CreateInfoCard(
                project,
                project.ThumbnailPath,
                project.Name,
                $"{project.Code} | {project.AssetLibraryName}",
                footer,
                UnrealSyncProjectCard_Tapped);
            if (isSelected)
            {
                DashboardCardFactory.MarkSelected(item);
            }

            return item;
        }

        private void UnrealSyncProjectCard_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (sender is not GridViewItem { Tag: ProjectInfo project })
            {
                return;
            }

            _appSettings.UnrealToolProjectFolderName = project.FolderName;
            SaveAppSettings();
            SelectUnrealSyncProject(project.FolderName);
            ApplySelectedUnrealProjectBindingToUi();
            LoadUnrealSyncProjectOptions();
            RefreshUnrealSyncStatus();
            AppendLog(LogKind.User, $"选择虚幻同步工作台项目：{project.Name}");
            e.Handled = true;
        }

        private void SelectUnrealSyncProject(string? folderName)
        {
            SyncPanel?.SelectProjectByTag(folderName);
        }

        private ProjectInfo? GetSelectedUnrealSyncProject()
        {
            var folderName = SyncPanel?.SelectedProjectTag
                ?? _appSettings.UnrealToolProjectFolderName;
            if (string.IsNullOrWhiteSpace(folderName))
            {
                return null;
            }

            return GetProjects()
                .FirstOrDefault(project => string.Equals(project.FolderName, folderName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 把选中项目的 Unreal 绑定铺到界面上。
        ///
        /// 【真源口径（用户 2026-11-30 定：收）】**以项目里的 project.meta.json 为准**。
        /// <c>AppSettings</c> 里那三个 Unreal 路径只是「新建项目时的默认值 / 上次用过的值」，
        /// 不再是权威来源。
        ///
        /// 【老项目怎么办】以前只写了全局设置、项目里那份是空的。
        /// 这里遇到「项目绑定不完整 + 全局正好是这个项目」时，**把全局值写进项目**（认领），
        /// 从此这个项目就有自己的绑定，全局那份退回"默认值"的角色。
        /// 不认领的话，两条路径会永远各存一份、谁优先说不清。
        /// </summary>
        private void ApplySelectedUnrealProjectBindingToUi()
        {
            var project = GetSelectedUnrealSyncProject();
            if (project is null)
            {
                // 没选项目：显示全局默认值（给新建项目用）。
                var defaults = new UnrealProjectBinding(
                    _appSettings.UnrealEnginePath,
                    _appSettings.UnrealProjectPath,
                    _appSettings.UnrealContentFolderPath);
                ApplyBindingToPanel(defaults);
                return;
            }

            var binding = _projectWorkspaceService.ReadProjectUnrealBinding(project);
            if (!binding.IsComplete &&
                string.Equals(project.FolderName, _appSettings.UnrealToolProjectFolderName, StringComparison.OrdinalIgnoreCase))
            {
                // 认领：把全局那份搬进项目，让它成为唯一真源。
                var adopted = new UnrealProjectBinding(
                    _appSettings.UnrealEnginePath,
                    _appSettings.UnrealProjectPath,
                    _appSettings.UnrealContentFolderPath);
                if (adopted.IsComplete)
                {
                    try
                    {
                        _projectWorkspaceService.SaveProjectUnrealBinding(
                            project,
                            adopted.EnginePath ?? string.Empty,
                            adopted.ProjectPath ?? string.Empty,
                            adopted.ContentFolderPath ?? string.Empty);
                        binding = adopted;
                        AppendLog(LogKind.Info, $"已把全局 Unreal 路径认领为项目绑定：{project.Name}");
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // 写不进去就先用着，不挡住界面。
                        AppendLog(LogKind.Warning, "项目 Unreal 绑定写入失败，本次先用全局默认值。", error);
                        binding = adopted;
                    }
                }
            }

            ApplyBindingToPanel(binding);
        }

        private void ApplyBindingToPanel(UnrealProjectBinding binding)
        {
            SyncPanel.EnginePath = binding.EnginePath ?? string.Empty;
            SyncPanel.ProjectPath = binding.ProjectPath ?? string.Empty;
            SyncPanel.TargetFolderText = binding.ContentFolderPath ?? string.Empty;
        }

        /// <summary>点「选择引擎」。原来是 XAML 直接挂的处理函数，现在由面板发事件叫过来。</summary>
        private async Task ChooseUnrealEngineAsync()
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add(".exe");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            var selectedFile = await picker.PickSingleFileAsync();
            if (selectedFile is null)
            {
                return;
            }

            SyncPanel.EnginePath = selectedFile.Path;
            SaveUnrealSyncSettingsFromUi();
            RefreshUnrealSyncStatus();
        }

        /// <summary>点「选择 .uproject」。原来是 XAML 直接挂的处理函数，现在由面板发事件叫过来。</summary>
        private async Task ChooseUnrealProjectAsync()
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add(".uproject");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            var selectedFile = await picker.PickSingleFileAsync();
            if (selectedFile is null)
            {
                return;
            }

            SyncPanel.ProjectPath = selectedFile.Path;
            SaveUnrealSyncSettingsFromUi();
            RefreshUnrealSyncStatus();
        }

        // ChooseUnrealContentFolderButton_Click 已删除（2026-10-12）：
        // 目标落点不再由用户手选 —— 它固定是 <工程>/Content/AssetMaterial，由 .uproject 推导。
        // 老方案是"手选一个夹 + 硬性要求它叫 Narrative"，新落点跨了 /Game 下三个顶层目录，
        // 选一个"目标夹"已经没有意义；界面那个框改成只读，显示推导结果。

        /// <summary>
        /// 换了工作台项目。
        /// <c>_isLoadingUnrealSyncProjects</c> 那道闸门在这儿 —— 它是窗体的状态，
        /// 所以面板不掺和：面板只管发"选中项变了"，要不要响应由窗口说了算。
        /// </summary>
        private void OnUnrealSyncProjectSelectionChanged()
        {
            if (_isLoadingUnrealSyncProjects)
            {
                return;
            }

            SaveUnrealSyncSettingsFromUi();
            RefreshUnrealSyncStatus();
        }

        /// <summary>点「重新检测」：只做检测，不跑 Unreal。</summary>
        private async Task RunUnrealSyncDetectionAsync()
        {
            SaveUnrealSyncSettingsFromUi();
            var validation = ValidateUnrealSync(useUiValues: true);
            ApplyUnrealSyncValidation(validation);
            if (!validation.CanSync || validation.Context is null)
            {
                AppendLog(LogKind.User, "已重新检测虚幻同步台关联状态。");
                return;
            }

            // 「重新检测」也要有自己的批次号与步号 —— 不然它和完整同步的日志
            // 在面板上混成一坨，报错时分不出是"检测"还是"同步"出的。
            BeginLogRun($"重新检测同步差异 · {validation.Context.Project.Name}");

            // 原来是靠 sender 反推"是哪个按钮"再置灰它；现在事件里只有面板，
            // 所以走面板自己的属性 —— 也比从 sender 反推稳。
            SyncPanel.CheckButtonEnabled = false;
            // 「重新检测」这条路不跑 Unreal，但它的头两步和完整同步是一样的：
            // 先导出剧情 CSV，再做全量扫描比较。所以也走计划区间，别再硬编码百分比。
            var detectionPlan = UnrealSyncProgressPlan.ForDetection();
            SetUnrealSyncProgress(
                true,
                detectionPlan.Caption(UnrealSyncProgressPlan.StoryCsvExport, "正在从 StoryDocument 生成剧情 CSV..."),
                false,
                detectionPlan[UnrealSyncProgressPlan.StoryCsvExport].At(5));
            SyncPanel.SummaryText = "正在检测差异…";
            try
            {
                EnterLogStep(1, "生成剧情 CSV");
                await PrepareStoryCsvForUnrealSyncAsync(validation.Context.Project);
                EnterLogStep(2, "扫描并比较差异");
                SetUnrealSyncProgress(
                    true,
                    detectionPlan.Caption(UnrealSyncProgressPlan.Detect, "正在检测虚幻同步差异..."),
                    false,
                    detectionPlan[UnrealSyncProgressPlan.Detect].At(10));
                var changePlan = await Task.Run(() => BuildUnrealSyncChangePlan(validation.Context));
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
            catch (Exception ex)
            {
                SetUnrealSyncProgress(false, string.Empty);
                SetUnrealSyncStatus(InfoBarSeverity.Error, "检测差异失败", ex.Message);
                SyncPanel.SummaryText = $"检测差异失败：{ex.Message}";
                AppendLog(LogKind.Error, "重新检测虚幻同步差异失败。", ex);
                EndLogStep($"失败：{ex.Message}");
            }
            finally
            {
                SyncPanel.CheckButtonEnabled = true;
            }
        }

        /// <summary>点「全部重新同步」：先立个牌子，再走同一条同步流程。</summary>
        private async Task RunUnrealSyncWithFullResyncAsync()
        {
            _runFullUnrealSyncRequested = true;
            await RunUnrealSyncFlowAsync();
        }

        /// <summary>点「确认同步到虚幻」：完整同步流程。</summary>
        private async Task RunUnrealSyncFlowAsync()
        {
            SaveUnrealSyncSettingsFromUi();
            var forceFullSync = _runFullUnrealSyncRequested;
            _runFullUnrealSyncRequested = false;
            var validation = ValidateUnrealSync(useUiValues: true);
            ApplyUnrealSyncValidation(validation);
            if (!validation.CanSync || validation.Context is null)
            {
                return;
            }

            SyncPanel.SyncButtonEnabled = false;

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
            UnrealSyncChangePlan changePlan;
            // 崩溃/取消时用来做「部分成功」补偿：拿到计划之后才赋值，
            // 没走到检测就失败的（生成 CSV 失败）为 null，那种情况本来也没有可记的。
            UnrealSyncChangePlan? planForRecovery = null;
            var runStartedAtUtc = DateTime.UtcNow;
            try
            {
                // 开一个新日志批次。之后每一行都带 run= 与 step=，
                // 出了错一眼看得出是哪一次、哪一段（以前没有这个，翻日志分不出谁是谁）。
                BeginLogRun($"同步到虚幻 · {validation.Context.Project.Name}");

                EnterLogStep(1, "生成剧情 CSV");
                await PrepareStoryCsvForUnrealSyncAsync(validation.Context.Project);

                EnterLogStep(2, "检测虚幻同步差异");
                SetUnrealSyncProgress(
                    true,
                    progressPlan.Caption(UnrealSyncProgressPlan.Detect, "正在检测虚幻同步差异..."),
                    false,
                    detectBand.At(5));

                // 图集模式：先补打该重打的图集，再建计划。
                // 顺序不能反 —— 导入组要按"图集 png 到底在不在"决定列哪些文件。
                // 纯图片模式这里直接返回空，不产生任何开销。
                //
                // 令牌在这里**单独取一次**：真正执行用的那个是下面第二个 try 里才声明的
                // （它跟"提交前快照"共用），这一段跑在它前面。
                // GetGlobalProgressCancellationToken() 在没有进度遮罩时返回 None，
                // 所以这里取到令牌这件事本身不会因为时机而炸。
                var atlasCancellationToken = GetGlobalProgressCancellationToken();
                var atlasPreparation = await PrepareLustrationAtlasesAsync(validation.Context, atlasCancellationToken);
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
                // 「重新检测」刚算过一份、或者连着点两次同步时，输入根本没变，
                // 没必要把整份计划（读 73 个 CSV、7 份章节文档、枚举所有图层目录）
                // 再算一遍。
                //
                // ⚠️ 复用**只**发生在 IsPlanReusable 点头的时候：它逐个 stat 源文件、
                // 逐个比目录写入时间，任何一处对不上就返回 false。反过来（多算一次）
                // 的代价是一两秒，正向错了的代价是"按过期计划去删改资产"—— 不对等。
                // 全量同步时也一律不复用：那条路的语义就是从头重建。
                // ⚠️ 图集模式不复用：检测那趟**不打包**（不碰 Pillow），算出来的计划里
                // 没有每格的矩形；真同步前必须重新打包才能建精灵。复用一份"没打过包"
                // 的计划，等于把图集同步整段跳过。
                var canReusePlan =
                    !forceFullSync &&
                    validation.Context.LustrationMode == LustrationSyncMode.ImageOnly;
                var reusablePlan = canReusePlan ? TakeReusableSyncPlan(validation.Context) : null;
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
                SyncPanel.SyncButtonEnabled = true;
                await ShowUnrealSyncBlockedDialogAsync(blocked.Message);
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
                SyncPanel.SyncButtonEnabled = true;
                return;
            }
            ApplyUnrealSyncChangePlan(changePlan);
            if (!changePlan.HasChanges)
            {
                SetUnrealSyncProgress(false, string.Empty);
                SetUnrealSyncStatus(InfoBarSeverity.Informational, "无需同步", "没有检测到素材、CSV 或立绘数据资产变动，本次不会启动虚幻同步。");
                SyncPanel.SummaryText = string.Empty;
                EndLogStep("没有检测到变化，本次不启动虚幻同步");
                SyncPanel.SyncButtonEnabled = true;
                return;
            }

            SetUnrealSyncProgress(
                true,
                progressPlan.Caption(UnrealSyncProgressPlan.Detect, "差异检测完成，等待确认同步..."),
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
                var cancellationToken = GetGlobalProgressCancellationToken();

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
                        cancellationToken);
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
                var result = await RunUnrealSyncAsync(validation.Context, changePlan, progress, cancellationToken);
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
                    _unrealSyncService.WriteState(validation.Context, changePlan);
                    SetUnrealSyncProgress(true, "同步完成 100%", false, 100);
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
                    var failedImportPaths = report?.Verification
                        .Where(entry => !entry.Ok)
                        .Select(entry => entry.ObjectPath)
                        .ToList();
                    var tablesComplete = report is not null &&
                        report.StoryTableCount == changePlan.StoryTables.Count;
                    _unrealSyncService.WriteState(
                        validation.Context,
                        changePlan,
                        failedImportPaths,
                        tablesComplete: tablesComplete,
                        wholeRunSucceeded: false);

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
                NotifyUnrealSyncFinishedIfInactive(result, changePlan, reportSuccess);
                await ShowUnrealSyncFinishedDialogAsync(validation.Context, result, changePlan, reportSuccess);
            }
            catch (OperationCanceledException)
            {
                CompleteGlobalProgress("虚幻同步已取消", "已停止当前同步步骤；如果 Unreal 命令进程已经启动，工具箱会尝试一并终止。");
                SetUnrealSyncStatus(InfoBarSeverity.Warning, "同步已取消", "本次虚幻同步没有完成。已写入的临时清单或 Unreal 侧中途导入结果可能会保留。");
                AppendLog(LogKind.Warning, "虚幻同步已取消。");
                TryRecordPartialImports(validation.Context, planForRecovery, runStartedAtUtc);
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
                TryRecordPartialImports(validation.Context, planForRecovery, runStartedAtUtc);
                EndLogStep($"失败：{ex.Message}");
            }
            finally
            {
                // 这份计划已经把该做的做完了（成功、失败、取消都算一次尝试），
                // 留着它只会让下一次同步重新执行一遍同样的动作。
                ForgetReusableSyncPlan();
                await HideGlobalProgressAfterDelayAsync();
                VoiceBusyOverlay.Hide();
                SyncPanel.SyncButtonEnabled = true;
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

        /// <summary>
        /// 上一次算好的同步计划，供「检测差异」之后的同步、或连着点两次同步时复用。
        ///
        /// <para>复用前必须过 <see cref="UnrealSyncService.IsPlanReusable"/> 那一关
        /// （逐个 stat 源文件 + 比目录写入时间）。任何一处对不上就重算 —— 这份缓存
        /// 只会让"确定没变"的情况变快，不会让"变了"的情况走错。</para>
        ///
        /// <para>执行完立刻清掉：那份计划已经把该做的事做完了，再执行一次只会重复导入。</para>
        /// </summary>
        private UnrealSyncChangePlan? _reusableSyncPlan;

        private string? _reusableSyncPlanKey;

        /// <summary>缓存的身份：换项目 / 换素材库 / 换目标工程 / 换立绘形态，旧计划一律作废。</summary>
        private string BuildReusablePlanKey(UnrealSyncContext context)
        {
            return string.Join(
                "|",
                context.Project.Path,
                context.AssetLibrary.Path,
                context.UnrealProjectPath,
                context.LustrationMode.ToSettingValue());
        }

        private void RememberReusableSyncPlan(UnrealSyncContext context, UnrealSyncChangePlan plan)
        {
            _reusableSyncPlan = plan;
            _reusableSyncPlanKey = BuildReusablePlanKey(context);
        }

        private void ForgetReusableSyncPlan()
        {
            _reusableSyncPlan = null;
            _reusableSyncPlanKey = null;
        }

        /// <summary>
        /// 能复用就返回那份计划；不能就返回 null，并顺手把失效的缓存丢掉。
        ///
        /// <para>两道关：先比"看的是不是同一个项目/工程"，再过
        /// <see cref="UnrealSyncService.IsPlanReusable"/>（文件与目录有没有被碰过）。</para>
        /// </summary>
        private UnrealSyncChangePlan? TakeReusableSyncPlan(UnrealSyncContext context)
        {
            var plan = _reusableSyncPlan;
            if (plan is null)
            {
                return null;
            }

            if (string.Equals(_reusableSyncPlanKey, BuildReusablePlanKey(context), StringComparison.OrdinalIgnoreCase) &&
                UnrealSyncService.IsPlanReusable(plan))
            {
                return plan;
            }

            ForgetReusableSyncPlan();
            return null;
        }

        /// <summary>
        /// 崩溃/取消之后按**磁盘证据**补偿：把这一轮真正写进去的资产记进同步状态，
        /// 免得下一次检测把它们当成「还没做」再导一遍。
        ///
        /// 判据在 <see cref="UnrealSyncService.RecordImportsWrittenSince"/> 里：
        /// 目标 .uasset 的修改时间不早于这次运行开始。文件「存在」不算数 ——
        /// 那只能说明历史上导过。
        ///
        /// 这一步失败只记一条警告：整次同步已经失败了，补偿记不上几条不该再抛。
        /// </summary>
        private void TryRecordPartialImports(
            UnrealSyncContext? context,
            UnrealSyncChangePlan? changePlan,
            DateTime startedAtUtc)
        {
            if (context is null || changePlan is null)
            {
                return;
            }

            try
            {
                var recorded = _unrealSyncService.RecordImportsWrittenSince(context, changePlan, startedAtUtc);
                if (recorded > 0)
                {
                    AppendLog(
                        LogKind.Warning,
                        $"同步没走完，但已按磁盘时间戳记下这一轮真正写入的 {recorded} 项 —— 下次检测不会重复导入它们。");
                }
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Warning, "补偿记录部分导入结果失败（不影响其它状态）。", error);
            }
        }

        private void SaveUnrealSyncSettingsFromUi()
        {
            if (SyncPanel is null)
            {
                return;
            }

            var enginePath = SyncPanel.EnginePath.Trim();
            var unrealProjectPath = SyncPanel.ProjectPath.Trim();
            var selectedProject = GetSelectedUnrealSyncProject();
            _appSettings.UnrealToolProjectFolderName = selectedProject?.FolderName ?? SyncPanel.SelectedProjectTag;
            _appSettings.UnrealEnginePath = enginePath;
            _appSettings.UnrealProjectPath = unrealProjectPath;
            // 形态是同步策略，跟引擎/工程一起记在应用设置里：切一次以后都按它走。
            _appSettings.LustrationSyncMode = SyncPanel.LustrationMode.ToSettingValue();
            // 内容夹不再持久化：它由 .uproject 推导（UnrealSyncPathPolicy.ResolveContentFolderPath），
            // 存下来只会在换工程时变成一个过期的值、并让人以为它还能手选。
            _appSettings.UnrealContentFolderPath = null;
            SaveAppSettings();

            if (selectedProject is not null)
            {
                // 每项目那份绑定里的内容夹也写成"推导值" —— 它不再由用户选。
                // 留空会让 UnrealProjectBinding.IsComplete 判成"绑定不完整"，
                // 于是回落到全局设置，而那条路已经不再是权威来源。
                var derivedContentFolder = string.Empty;
                try
                {
                    if (!string.IsNullOrWhiteSpace(unrealProjectPath))
                    {
                        derivedContentFolder = UnrealSyncPathPolicy.ResolveTargetContentFolderPath(unrealProjectPath);
                    }
                }
                catch (Exception exception)
                {
                    AppendLog(LogKind.Warning, $"推导目标落点失败，本次不写入项目绑定：{exception.Message}");
                }

                _projectWorkspaceService.SaveProjectUnrealBinding(selectedProject, enginePath, unrealProjectPath, derivedContentFolder);
                LoadUnrealSyncProjectOptions();
            }
        }

        /// <summary>
        /// 用户在面板上切换了立绘形态。
        ///
        /// <para>只做两件事：把设置写下去、把状态与"同步前检测"刷一遍。
        /// **不在这里问"要不要现在重新同步"** —— 形态进了哈希，刷新之后差异表
        /// 自己就会变成"全量重来"，用户看着那行数字决定点不点。多弹一个框，
        /// 反而让人以为工具已经替他做了决定。</para>
        /// </summary>
        private void OnUnrealSyncLustrationModeChanged()
        {
            SaveUnrealSyncSettingsFromUi();
            RefreshUnrealSyncStatus();
            AppendLog(
                LogKind.Info,
                $"立绘形态已切到「{SyncPanel.LustrationMode.ToDisplayName()}」。下一次同步会按新形态整体重来一次。");
        }

        /// <summary>
        /// 图集模式：同步前把该重打的图集打到缓存里。
        ///
        /// <para>必须在"检测差异"**之前**调用 —— 导入组要按图集 png 到底在不在
        /// 来决定列哪些文件。纯图片模式直接返回空，不产生任何开销。</para>
        ///
        /// <para>进度条用**不确定态**：一份图集打多久取决于图的尺寸和张数，
        /// 中间没有可靠的百分比可报，硬塞一个数只会让人以为卡住了。</para>
        /// </summary>
        private async Task<LustrationAtlasPreparation> PrepareLustrationAtlasesAsync(
            UnrealSyncContext context,
            CancellationToken cancellationToken)
        {
            if (context.LustrationMode != LustrationSyncMode.Atlas)
            {
                return LustrationAtlasPreparation.Empty;
            }

            var characters = GetCharactersForAssetLibrary(context.AssetLibrary);
            // Progress 的回调会回到 UI 线程 —— SetUnrealSyncProgress 动的是界面。
            var progress = new Progress<AtlasPackProgress>(update =>
                SetUnrealSyncProgress(true, "正在打包立绘图集：" + update.Message));
            // 放到后台线程：建索引要扫图层目录、判重打要给每张成员图算哈希，
            // 几百张图时在 UI 线程上跑会让整个窗口僵住几秒。
            return await Task.Run(
                () => _unrealSyncService.PrepareLustrationAtlasesAsync(
                    context,
                    characters,
                    configuredPythonPath: null,
                    progress,
                    cancellationToken),
                cancellationToken);
        }

        private void RefreshUnrealSyncStatus()
        {
            var validation = ValidateUnrealSync(useUiValues: true);
            ApplyUnrealSyncValidation(validation);
            // 顺手把「同步前检测」也刷一遍。它只读磁盘、不跑 Unreal，所以很便宜；
            // 而它的触发点恰好和状态刷新一模一样（进页面、换项目、换引擎、换文件夹）。
            RunUnrealSyncPreflightCheck();
        }

        /// <summary>
        /// 跑一遍「同步前检测」并铺到检测层上（三层里的第二层）。
        ///
        /// 只读磁盘，所以随点随跑。检查项与判定口径都在
        /// <see cref="UnrealSyncPreflightCheck"/> 里 —— 这个方法只负责
        /// "从界面上把路径取出来、把结果交给 VM"。
        /// </summary>
        private void RunUnrealSyncPreflightCheck()
        {
            var enginePath = SyncPanel.EnginePath.Trim();
            var unrealProjectPath = SyncPanel.ProjectPath.Trim();

            // 素材库是从项目推导的（同步台不单独选它），拿不到就算了 ——
            // 检测会把这一项跳过，而不是报一条假的"目录不存在"。
            //
            // ⚠️ 项目自包含之后 AssetLibrary.Path 是**项目根**，直接传过去会让
            // 「素材库目录存在」这项永远通过（项目根当然存在），失去检查意义。
            // 这里改传真正的素材根 <项目>/Assets。
            var syncAssetLibrary = ValidateUnrealSync(useUiValues: true).Context?.AssetLibrary;
            var assetLibraryPath = syncAssetLibrary is null
                ? string.Empty
                : syncAssetLibrary.IsProjectScoped
                    ? WorkspacePathUtility.GetProjectAssetsFolderPath(syncAssetLibrary.ProjectPath!)
                    : syncAssetLibrary.Path;

            // 视频固定落 Content/Movies；预检会检查这个目录，缺了就自动建。
            try
            {
                if (!string.IsNullOrWhiteSpace(unrealProjectPath))
                {
                    var projectDirectory = Path.GetDirectoryName(unrealProjectPath);
                    if (!string.IsNullOrWhiteSpace(projectDirectory))
                    {
                        Directory.CreateDirectory(Path.Combine(projectDirectory, "Content", "Movies"));
                    }
                }
            }
            catch (Exception folderError)
            {
                ToolboxLog.Warn("创建 Content/Movies 目录失败", folderError);
            }

            try
            {
                // 注意参数顺序：Run(unrealProjectPath, enginePath, assetLibraryPath)。
                // 这里原先传反了（引擎在前），后果不只是两行显示错 ——
                // 检测发现"工程不存在"就会**提前返回**，后面十几项目录/资产检查根本没跑，
                // 于是整层只剩两条"不合规"。2026-10-12 从截图上看出来的。
                var result = UnrealSyncPreflightCheck.Run(unrealProjectPath, enginePath, assetLibraryPath);
                _applicationViewModel.UnrealSync.ApplyCheckResult(result);
            }
            catch (Exception exception)
            {
                _applicationViewModel.UnrealSync.ClearCheckResult($"检测失败：{exception.Message}");
                AppendLog(LogKind.Error, "同步前检测失败。", exception);
            }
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
            SyncPanel.SyncButtonEnabled = validation.CanSync;

            // 目标落点不再手选：它由 .uproject 推导。这里把推导结果显示出来 ——
            // 那个框留着是为了让人**看得见会同步到哪**，而不是让人填。
            //
            // ⚠️ 不能从 validation.Context 取。那个 Context 只在**关联完整**时才建出来，
            // 于是引擎路径一不合规（很常见：没选引擎、选错引擎），Context 就是 null，
            // 这个框会保留项目绑定里的旧值 —— 2026-10-12 的截图里它还显示着
            // …\AssetMaterial\Narrative，看着像"推导没生效"，其实是根本没走到推导。
            // 所以直接从 .uproject 推，与 Context 建没建出来无关。
            SyncPanel.TargetFolderText = TryResolveTargetFolderText();
        }

        /// <summary>
        /// 由界面上的 .uproject 推出目标落点文本；推不出来就返回空串。
        ///
        /// 单独抽出来，是因为它**不能**依赖 <c>validation.Context</c> ——
        /// 那个 Context 只在关联完整时才建，引擎路径一错它就是 null，
        /// 于是界面上会留着旧值，看起来像推导失效。
        /// </summary>
        private string TryResolveTargetFolderText()
        {
            var unrealProjectPath = SyncPanel.ProjectPath.Trim();
            if (string.IsNullOrWhiteSpace(unrealProjectPath))
            {
                return string.Empty;
            }

            try
            {
                return UnrealSyncPathPolicy.ResolveTargetContentFolderPath(unrealProjectPath);
            }
            catch (Exception exception)
            {
                // 路径不合法（比如填了个相对路径）不该把界面炸掉 —— 空着就是了，
                // 上面那条状态条已经在说哪里不对。
                AppendLog(LogKind.Info, $"推导目标落点失败：{exception.Message}");
                return string.Empty;
            }
        }

        private void SetUnrealSyncStatus(InfoBarSeverity severity, string title, string message)
        {
            SyncPanel.SetStatus(severity, title, message);
        }

        private void SetUnrealSyncProgress(bool isVisible, string message, bool isIndeterminate = true, double value = 0)
        {
            // 这里原来还有三行重置页面内进度面板（UnrealSyncProgressPanel / Bar / Text）的代码。
            // 那三个元素**恒为 Collapsed**、从来没显示过 —— 真正的进度走下面的全局浮层。
            // 一并删掉：死控件 + 死代码只会让人以为"页面上也有个进度条"。
            if (isVisible)
            {
                if (!_isGlobalProgressVisible)
                {
                    ShowGlobalProgress("虚幻同步", message);
                }

                UpdateGlobalProgress(message, value, "正在同步工具箱项目、素材库和 Unreal 目标目录。", isIndeterminate);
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
        /// 这里原来是"把每个文件名都列出来"（27 个背景 + 18 个 BGM + 138 个立绘……几百行），
        /// 一屏装不下、也没人看得下去。现在只报数量与目标位置 ——
        /// 想知道具体是哪些文件，去 Unreal 内容浏览器里看比在日志里翻更直接。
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
        /// 这里必须跟着 <see cref="UnrealSyncPathPolicy"/> 的落点走：落点换了而这里没换，
        /// 对比表里就会出现一串 /Game/... 路径当"类别名"。
        /// （2026-10-12 之前这里判的还是 /BackGround、/BGM、/Lustration 那套旧布局。）
        /// </summary>
        private static string GetUnrealSyncDestinationDisplayName(string destination)
        {
            // 中文名跟着落点走：映射表在 UnrealSyncPathPolicy 里（落点常量的唯一出处），
            // 这里只是转调。原来这张表在这儿另写了一份，2026-10-14 加了道具图片之后
            // 就漏了一项；同步前检测更是压根用不上它（那边在服务层，够不着窗口）。
            return UnrealSyncPathPolicy.GetDestinationDisplayName(destination);
        }

        private static string GetUnrealAssetFolderPath(string assetPath)
        {
            var separatorIndex = assetPath.LastIndexOf('/');
            return separatorIndex > 0 ? assetPath[..separatorIndex] : assetPath;
        }

    }
}
