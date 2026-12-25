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

        /// <summary>
        /// 缓存的身份：换项目（路径 / 代号 / 名称）、换素材库（路径 / 小预览开关）、
        /// 换目标工程、换立绘形态，旧计划一律作废。
        /// </summary>
        private string BuildReusablePlanKey(UnrealSyncContext context)
        {
            return string.Join(
                "|",
                context.Project.Path,
                context.Project.Code,
                context.Project.Name,
                context.AssetLibrary.Path,
                context.AssetLibrary.IsPortraitPreviewEnabled,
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
        private async Task<UnrealSyncChangePlan?> TakeReusableSyncPlanAsync(UnrealSyncContext context)
        {
            var plan = _reusableSyncPlan;
            if (plan is null)
            {
                return null;
            }

            if (!string.Equals(_reusableSyncPlanKey, BuildReusablePlanKey(context), StringComparison.OrdinalIgnoreCase))
            {
                ForgetReusableSyncPlan();
                return null;
            }

            // 逐个 stat 全部依赖文件 / 目录可能在慢盘上卡住 UI，放到后台判断。
            if (await Task.Run(() => UnrealSyncService.IsPlanReusable(plan)))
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
        /// 目标 .uasset 的修改时间不早于 Unreal 开始执行。文件「存在」不算数 ——
        /// 那只能说明历史上导过。
        ///
        /// 这一步失败只记一条警告：整次同步已经失败了，补偿记不上几条不该再抛。
        /// </summary>
        private async Task TryRecordPartialImportsAsync(
            UnrealSyncContext? context,
            UnrealSyncChangePlan? changePlan,
            DateTime? startedAtUtc)
        {
            if (context is null || changePlan is null || startedAtUtc is null)
            {
                return;
            }

            try
            {
                var recorded = await Task.Run(
                    () => _unrealSyncService.RecordImportsWrittenSince(context, changePlan, startedAtUtc.Value));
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
                    configuredPythonPath: ConfiguredAtlasPythonPath,
                    progress,
                    cancellationToken),
                cancellationToken);
        }
    }
}
