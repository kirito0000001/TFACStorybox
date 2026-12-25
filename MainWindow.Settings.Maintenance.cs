using System;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private int _maintenanceRefreshVersion;

        private async Task RefreshMaintenanceInfoAsync()
        {
            var version = ++_maintenanceRefreshVersion;
            var layout = AppCachePathService.CurrentLayout;
            (long Thumbnails, long Posters, long UpdateCaches, long LogArchives) sizes;
            try
            {
                sizes = await Task.Run(() => (
                    Thumbnails: AppMaintenanceService.GetDirectorySizeBytes(layout.ThumbnailCacheDirectory),
                    Posters: AppMaintenanceService.GetDirectorySizeBytes(layout.VideoPosterCacheDirectory),
                    UpdateCaches: AppMaintenanceService.GetUpdateCacheSizeBytes(layout),
                    LogArchives: AppMaintenanceService.GetRuntimeLogArchiveSizeBytes()));
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                if (version != _maintenanceRefreshVersion)
                {
                    return;
                }

                AppendLog(LogKind.Warning, "刷新储存管理占用失败。", error);
                SetMaintenanceRowValues("读取失败", "读取失败", "读取失败", "读取失败");
                return;
            }

            if (version != _maintenanceRefreshVersion)
            {
                return;
            }

            SetMaintenanceRowValues(
                FormatStorageSize(sizes.Thumbnails),
                FormatStorageSize(sizes.Posters),
                FormatStorageSize(sizes.UpdateCaches),
                FormatStorageSize(sizes.LogArchives));
        }

        private void SetMaintenanceRowValues(
            string thumbnails,
            string posters,
            string updateCaches,
            string logArchives)
        {
            SetMaintenanceRowValue(ThumbnailCacheRow, thumbnails);
            SetMaintenanceRowValue(VideoPosterCacheRow, posters);
            SetMaintenanceRowValue(UpdateCacheRow, updateCaches);
            SetMaintenanceRowValue(LogArchiveRow, logArchives);
        }

        private static void SetMaintenanceRowValue(SettingRowButton? row, string value)
        {
            if (row is not null)
            {
                row.Value = value;
            }
        }

        private static string FormatStorageSize(long bytes)
        {
            if (bytes < 1024)
            {
                return $"{bytes} B";
            }

            if (bytes < 1024 * 1024)
            {
                return $"{bytes / 1024d:0.0} KB";
            }

            if (bytes < 1024L * 1024 * 1024)
            {
                return $"{bytes / (1024d * 1024):0.0} MB";
            }

            return $"{bytes / (1024d * 1024 * 1024):0.00} GB";
        }

        private void MaintenanceRow_ContextRequested(
            UIElement sender,
            Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            args.Handled = true;
            var target = ((sender as FrameworkElement)?.Tag as string) switch
            {
                "Thumbnails" => (Path: AppMaintenanceService.ThumbnailCacheDirectory, Label: "缩略图缓存目录"),
                "VideoPosters" => (Path: AppMaintenanceService.VideoPosterCacheDirectory, Label: "视频海报缓存目录"),
                "UpdateCaches" => (Path: AppMaintenanceService.UpdateWorkDirectory, Label: "热更新目录"),
                "LogArchives" => (Path: AppMaintenanceService.LogsDirectory, Label: "日志目录"),
                _ => (Path: (string?)null, Label: (string?)null)
            };
            if (target.Path is not { } path || target.Label is not { } label)
            {
                return;
            }

            // 回调结束后再启动资源管理器，避免在输入事件栈内重入。
            DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => OpenMaintenanceDirectory(path, label));
        }

        private void OpenMaintenanceDirectory(string path, string label)
        {
            try
            {
                if (!AppMaintenanceService.OpenDirectory(path))
                {
                    ShowFloatingTip(InfoBarSeverity.Error, "打开目录失败", path);
                    return;
                }

                AppendLog(LogKind.User, $"打开{label}：{path}");
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "打开目录失败",
                    error.Message,
                    error,
                    $"打开{label}失败：{path}");
            }
        }

        private async void ClearThumbnailCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (!await ConfirmClearCacheAsync(
                    "清理缩略图缓存",
                    "缩略图会在下次打开素材时重新生成，确定清理？",
                    "缩略图缓存"))
            {
                return;
            }

            var directory = AppCachePathService.CurrentLayout.ThumbnailCacheDirectory;
            await RunClearCacheAsync(
                "缩略图缓存",
                () => AppMaintenanceService.ClearDirectory(directory));
        }

        private async void ClearVideoPosterCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (!await ConfirmClearCacheAsync(
                    "清理视频海报缓存",
                    "视频卡片会按需重新抽帧生成海报，确定清理？",
                    "视频海报缓存"))
            {
                return;
            }

            var directory = AppCachePathService.CurrentLayout.VideoPosterCacheDirectory;
            await RunClearCacheAsync(
                "视频海报缓存",
                () => AppMaintenanceService.ClearDirectory(directory));
        }

        private async void ClearLogArchivesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!await ConfirmClearCacheAsync(
                    "清理日志归档",
                    "只删除历史归档，当前正在写的 runtime.log 保留。确定清理？",
                    "日志归档"))
            {
                return;
            }

            await RunClearCacheAsync("日志归档", AppMaintenanceService.ClearRuntimeLogArchives);
        }

        private async void ClearUpdateCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (!CanClearUpdateCacheNow())
            {
                return;
            }

            if (!await ConfirmClearCacheAsync(
                    "清理热更新缓存",
                    "会删除已经下载的更新包和解包暂存；下次热更新会重新下载。更新运行器、更新日志和启动标记会保留，确定清理？",
                    "热更新缓存"))
            {
                return;
            }

            if (!CanClearUpdateCacheNow())
            {
                return;
            }

            var layout = AppCachePathService.CurrentLayout;
            await RunClearCacheAsync(
                "热更新缓存",
                () => AppMaintenanceService.ClearUpdateCache(layout));
        }

        private async Task RunClearCacheAsync(string label, Func<(int Files, long Bytes)> clear)
        {
            AppendLog(LogKind.User, $"开始清理{label}。");
            try
            {
                var cleared = await Task.Run(clear);
                var message = cleared.Files == 0
                    ? "没有可清理的文件（可能正被占用或目录为空）。"
                    : $"已清理 {cleared.Files} 个文件，释放 {FormatStorageSize(cleared.Bytes)}。";
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "清理完成",
                    $"{label}：{message}",
                    logMessage: $"{label}：{message}");
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "清理失败",
                    $"{label}未能清理：{error.Message}",
                    error,
                    $"{label}清理失败。");
            }
            finally
            {
                await RefreshMaintenanceInfoAsync();
            }
        }

        private bool CanClearUpdateCacheNow()
        {
            if (!Update.IsDownloading && !Update.IsUpdaterBusy)
            {
                return true;
            }

            var updaterBusy = Update.IsUpdaterBusy;
            ShowFloatingTip(
                InfoBarSeverity.Warning,
                updaterBusy ? "热更新程序正在运行" : "正在下载更新",
                updaterBusy
                    ? "热更新程序可能正在预检或解包；请等它结束，或确认它已退出后再清理缓存。"
                    : "下载完成前不能清理热更新缓存，请等下载结束或先在进度条上取消。");
            return false;
        }

        private async Task<bool> ConfirmClearCacheAsync(string title, string message, string label)
        {
            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(title, message, "清理", "取消"));
            if (!confirmed)
            {
                AppendLog(LogKind.User, $"取消清理{label}。");
            }

            return confirmed;
        }
    }
}
