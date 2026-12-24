using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace GalExcleTools.Controls;

public sealed partial class SourceBrowserView : UserControl
{
    // ---------------- 拖入导入 ----------------

    /// <summary>导入服务（懒建，只有真的拖了才 new）。</summary>
    private SourceImportService? _importService;

    private enum ProgressOperation
    {
        None,
        Import,
        DuplicateScan
    }

    /// <summary>当前进度条所属操作的取消令牌。</summary>
    private CancellationTokenSource? _progressCancellation;
    private ProgressOperation _progressOperation;

    /// <summary>同一时间只允许一批导入（进度条和取消令牌都只有一份）。</summary>
    private bool _isImporting;

    /// <summary>进度操作批次号：旧操作的延迟收起或回调不能影响新操作。</summary>
    private int _progressRunVersion;

    /// <summary>
    /// 统计阶段的宽限时间（毫秒）：在这之内完成的批次不显示进度条，避免闪烁。
    /// </summary>
    private const int StatisticsGraceDelayMs = 180;

    /// <summary>进度条收起来之前留一眼的时间（"100%" 得让人看见）。</summary>
    private async Task HideProgressAfterDelayAsync(int runVersion)
    {
        await Task.Delay(1400);
        // 期间又开了新一批：旧批次的延迟收起不能动新批次的进度条。
        if (runVersion == _progressRunVersion)
        {
            OperationProgress.Hide();
        }
    }

    /// <summary>进度环被点：确认后取消当前操作（导入或查重）。</summary>
    private async void Progress_CancelRequested(object? sender, EventArgs e)
    {
        var cancellation = _progressCancellation;
        var operation = _progressOperation;
        if (cancellation is null || cancellation.IsCancellationRequested)
        {
            return;
        }

        var (title, message, confirmText, keepText) = operation == ProgressOperation.DuplicateScan
            ? ("取消查重？", "查重不会改动任何文件。", "取消查重", "继续查重")
            : ("取消导入？", "已经拷进来的文件会留着，没拷完的会停下。", "取消导入", "继续等待");
        var confirmed = await ToolboxDialog.ConfirmAsync(
            XamlRoot,
            title,
            message,
            confirmText,
            keepText);
        // 确认框开着时这一批可能已经结束（令牌被释放）；此时不能再碰它。
        if (!confirmed || !ReferenceEquals(cancellation, _progressCancellation))
        {
            return;
        }

        cancellation.Cancel();
        OperationProgress.Update(
            "正在取消...",
            0,
            operation == ProgressOperation.DuplicateScan ? "等待当前文件比对完。" : "等待当前文件拷完。");
    }

    private void WireDrop()
    {
        var host = BrowserHost.CardsHost;
        if (host is null)
        {
            return;
        }

        host.AllowDrop = true;
        host.DragOver += CardsHost_DragOver;
        host.Drop += CardsHost_Drop;
    }

    private void CardsHost_DragOver(object sender, DragEventArgs e)
    {
        if (!CanImport || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "导入到这里";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void CardsHost_Drop(object sender, DragEventArgs e)
    {
        if (!CanImport || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items
                .Select(item => item.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path)
                               && (File.Exists(path) || Directory.Exists(path)))
                .ToList();
            if (paths.Count == 0)
            {
                return;
            }

            await ImportAsync(paths);
        }
        catch (Exception error)
        {
            // 事件处理器边界：记录并提示，避免异常从 async void 逸出。
            ToolboxLog.Warn("导入源文件失败。", error);
            TipToast.Show(TipToastSeverity.Error, "导入源文件失败", error.Message, owner: this);
        }
        finally
        {
            deferral.Complete();
            Fill();
        }
    }

    /// <summary>
    /// 把一批路径导入当前目录。同一时间只跑一批：进度条和取消令牌都是单例，
    /// 两批叠在一起会互相顶掉进度/取消，还可能给同一个重名文件抢同一个落点。
    /// </summary>
    private async Task ImportAsync(IReadOnlyList<string> paths)
    {
        if (string.IsNullOrEmpty(_sourceRoot) || paths.Count == 0)
        {
            return;
        }

        if (_isImporting || _isDuplicateScanning)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                _isImporting ? "已经有一批在导入" : "正在查重",
                "等当前操作完成或取消后，再拖下一批。",
                owner: this);
            return;
        }

        _isImporting = true;
        _progressOperation = ProgressOperation.Import;
        var runVersion = ++_progressRunVersion;
        try
        {
            await ImportCoreAsync(paths, runVersion);
        }
        finally
        {
            _isImporting = false;
            _progressCancellation?.Dispose();
            _progressCancellation = null;
            _progressOperation = ProgressOperation.None;
            // 取消/异常也可能已经拷进了一部分：摘要缓存照样作废，随后的 Fill 才看得到新文件。
            InvalidateFolderSummaries();
        }
    }

    /// <summary>
    /// 执行导入；统计与拷贝共用取消令牌，小批量在宽限期内完成时不显示进度条。
    /// </summary>
    private async Task ImportCoreAsync(IReadOnlyList<string> paths, int runVersion)
    {
        if (IsDropIntoSelf(paths))
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "不能拖进它自己里面",
                "选中的文件夹就在这个目录里，拖进来会无限套娃。换个目录。",
                owner: this);
            return;
        }

        var targetDirectory = CurrentPath;
        try
        {
            Directory.CreateDirectory(targetDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn("创建源文件导入目标目录失败。", error);
            TipToast.Show(TipToastSeverity.Error, "无法创建目标目录", error.Message, owner: this);
            return;
        }

        _importService ??= new SourceImportService();

        var cancellation = new CancellationTokenSource();
        _progressCancellation = cancellation;
        var cancellationToken = cancellation.Token;
        var statisticTask = _importService.PrepareImportAsync(paths, cancellationToken);

        if (await Task.WhenAny(statisticTask, Task.Delay(StatisticsGraceDelayMs)) != statisticTask)
        {
            OperationProgress.Start("正在统计", "准备中…");
            OperationProgress.Update("正在统计", 0, null, isIndeterminate: true);
        }

        SourceImportPlan plan;
        try
        {
            plan = await statisticTask;
        }
        catch (OperationCanceledException)
        {
            OperationProgress.Hide();
            TipToast.Show(
                TipToastSeverity.Warning,
                "统计已取消",
                "还没有开始拷贝，文件夹里什么都没变。",
                owner: this);
            LogUserAction("[导入] 已取消（统计阶段）");
            return;
        }
        catch (Exception error)
        {
            OperationProgress.Hide();
            ToolboxLog.Warn("统计导入内容失败。", error);
            TipToast.Show(TipToastSeverity.Error, "统计导入内容失败", error.Message, owner: this);
            return;
        }

        var showProgress = plan.ShouldShowProgress;
        LogUserAction($"[导入] 开始导入 {plan.TotalItems} 项 → {BuildBreadcrumb()}");
        if (showProgress)
        {
            OperationProgress.Start("导入源文件", $"共 {plan.TotalItems} 项");
        }
        else
        {
            OperationProgress.Hide();
        }

        var progress = new Progress<SourceImportProgress>(update =>
        {
            if (showProgress && _isImporting && runVersion == _progressRunVersion)
            {
                OperationProgress.Update(update.Message, update.Percent, update.Detail);
            }
        });

        try
        {
            var result = await _importService.ImportAsync(targetDirectory, plan, progress, cancellationToken);

            // 拷完由调用方重铺（拖入在 drop deferral 的 finally、选择器在 await 之后）：
            // 中途重铺会让卡片跳来跳去，而摘要在 ImportAsync 的 finally 里统一作废。

            var location = BuildBreadcrumb();
            var summary = result.FolderCount > 0
                ? $"{result.FileCount} 个文件 / {result.FolderCount} 个文件夹"
                : $"{result.FileCount} 个文件";

            if (result.HasImported)
            {
                TipToast.Show(
                    TipToastSeverity.Success,
                    "已导入源文件",
                    $"{summary} → {location}",
                    owner: this);
                LogUserAction($"[导入] {summary} → {location}");

                if (result.Failures.Count > 0)
                {
                    ToolboxLog.Warn($"[导入] {result.Failures.Count} 项没搬成 —— "
                        + string.Join("；", result.Failures.Take(5).Select(item => $"{Path.GetFileName(item.Path)}（{item.Reason}）")));
                }
            }
            else
            {
                var reason = result.Failures.Count > 0
                    ? result.Failures[0].Reason
                    : "拖进来的内容里没有文件或文件夹。";
                TipToast.Show(TipToastSeverity.Warning, "没有导入任何东西", reason, owner: this);
                LogUserAction($"[导入] 没有导入任何东西：{reason}");
            }
        }
        catch (OperationCanceledException)
        {
            TipToast.Show(
                TipToastSeverity.Warning,
                "导入已取消",
                "已经拷进来的文件留着了，没拷完的没有。",
                owner: this);
            LogUserAction("[导入] 已取消");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ToolboxLog.Warn("导入源文件失败。", error);
            TipToast.Show(TipToastSeverity.Error, "导入源文件失败", error.Message, owner: this);
        }
        finally
        {
            if (showProgress)
            {
                _ = HideProgressAfterDelayAsync(runVersion);
            }
        }
    }

    /// <summary>是否有目录被拖进它自己或自己的子目录。</summary>
    private bool IsDropIntoSelf(IReadOnlyList<string> sourcePaths)
    {
        foreach (var path in sourcePaths)
        {
            if (Directory.Exists(path) && SourceFileRules.IsSameOrUnder(CurrentPath, path))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>弹出多选文件选择器，把选中的文件导入当前目录。</summary>
    public async Task PickAndImportAsync()
    {
        if (HostWindow is null || !CanImport)
        {
            return;
        }

        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
                // 源文件什么格式都有，不能按扩展名过滤 —— psd/clip 正是这个分区要收的东西。
                ViewMode = Windows.Storage.Pickers.PickerViewMode.List
            };
            // ⚠️ FileOpenPicker 至少要一个过滤器，否则 PickMultipleFilesAsync 直接返回空。
            picker.FileTypeFilter.Add("*");

            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                WinRT.Interop.WindowNative.GetWindowHandle(HostWindow));

            var selected = await picker.PickMultipleFilesAsync();
            if (selected.Count == 0)
            {
                return;
            }

            LogUserAction($"[导入] 选择文件：{selected.Count} 个 → {BuildBreadcrumb()}");
            await ImportAsync(selected.Select(file => file.Path).ToList());
            Fill();
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("从文件选择器导入源文件失败。", error);
            TipToast.Show(TipToastSeverity.Error, "导入源文件失败", error.Message, owner: this);
        }
    }
}
