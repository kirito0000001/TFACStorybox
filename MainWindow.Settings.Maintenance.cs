using System;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        // ============================== 存储与维护 ==============================

        private int _maintenanceRefreshVersion;

        private async Task RefreshMaintenanceInfoAsync()
        {
            var version = ++_maintenanceRefreshVersion;
            var layout = AppCachePathService.CurrentLayout;
            (long Thumbnails, long Posters, long UpdateCaches, long LogArchives) sizes;
            try
            {
                sizes = await Task.Run(() =>
                {
                    var logs = AppMaintenanceService.LogsDirectory;
                    long archiveBytes = 0;
                    foreach (var archive in RuntimeLogFile.ListArchives(logs))
                    {
                        try
                        {
                            archiveBytes += new FileInfo(archive).Length;
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                        }
                    }

                    return (
                        Thumbnails: AppMaintenanceService.GetDirectorySizeBytes(layout.ThumbnailCacheDirectory),
                        Posters: AppMaintenanceService.GetDirectorySizeBytes(layout.VideoPosterCacheDirectory),
                        UpdateCaches: AppMaintenanceService.GetUpdateCacheSizeBytes(layout),
                        LogArchives: archiveBytes);
                });
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                if (version != _maintenanceRefreshVersion)
                {
                    return;
                }

                AppendLog(LogKind.Warning, "刷新储存管理占用失败。", error);
                if (ThumbnailCacheRow is not null)
                {
                    ThumbnailCacheRow.Value = "读取失败";
                }

                if (VideoPosterCacheRow is not null)
                {
                    VideoPosterCacheRow.Value = "读取失败";
                }

                if (UpdateCacheRow is not null)
                {
                    UpdateCacheRow.Value = "读取失败";
                }

                if (LogArchiveRow is not null)
                {
                    LogArchiveRow.Value = "读取失败";
                }

                return;
            }

            if (version != _maintenanceRefreshVersion)
            {
                return;
            }

            if (ThumbnailCacheRow is not null)
            {
                ThumbnailCacheRow.Value = FormatStorageSize(sizes.Thumbnails);
            }

            if (VideoPosterCacheRow is not null)
            {
                VideoPosterCacheRow.Value = FormatStorageSize(sizes.Posters);
            }

            if (UpdateCacheRow is not null)
            {
                UpdateCacheRow.Value = FormatStorageSize(sizes.UpdateCaches);
            }

            if (LogArchiveRow is not null)
            {
                LogArchiveRow.Value = FormatStorageSize(sizes.LogArchives);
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

            // 不在 ContextRequested 回调栈内同步起 Explorer：等事件返回后再开，避免输入分发重入。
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
                AppendLog(LogKind.Error, $"打开{label}失败：{path}", error);
                ShowFloatingTip(InfoBarSeverity.Error, "打开目录失败", error.Message, error);
            }
        }

        private async void ClearThumbnailCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (!await ConfirmClearCacheAsync(
                    "清理缩略图缓存",
                    "缩略图会在下次打开素材时重新生成，确定清理？"))
            {
                return;
            }

            var cleared = await Task.Run(() =>
                AppMaintenanceService.ClearDirectory(AppMaintenanceService.ThumbnailCacheDirectory));
            ReportCacheCleared("缩略图缓存", cleared);
            await RefreshMaintenanceInfoAsync();
        }

        private async void ClearVideoPosterCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (!await ConfirmClearCacheAsync(
                    "清理视频海报缓存",
                    "视频卡片会按需重新抽帧生成海报，确定清理？"))
            {
                return;
            }

            var cleared = await Task.Run(() =>
                AppMaintenanceService.ClearDirectory(AppMaintenanceService.VideoPosterCacheDirectory));
            ReportCacheCleared("视频海报缓存", cleared);
            await RefreshMaintenanceInfoAsync();
        }

        private async void ClearLogArchivesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!await ConfirmClearCacheAsync(
                    "清理日志归档",
                    "只删除历史归档，当前正在写的 runtime.log 保留。确定清理？"))
            {
                return;
            }

            var cleared = await Task.Run(AppMaintenanceService.ClearRuntimeLogArchives);
            ReportCacheCleared("日志归档", cleared);
            await RefreshMaintenanceInfoAsync();
        }

        private async void ClearUpdateCacheButton_Click(object sender, RoutedEventArgs e)
        {
            if (!CanClearUpdateCacheNow())
            {
                return;
            }

            if (!await ConfirmClearCacheAsync(
                    "清理热更新缓存",
                    "会删除已经下载的更新包和解包暂存；下次热更新会重新下载。更新运行器、更新日志和启动标记会保留，确定清理？"))
            {
                return;
            }

            if (!CanClearUpdateCacheNow())
            {
                return;
            }

            var cleared = await Task.Run(AppMaintenanceService.ClearUpdateCache);
            ReportCacheCleared("热更新缓存", cleared);
            await RefreshMaintenanceInfoAsync();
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

        private async Task<bool> ConfirmClearCacheAsync(string title, string message)
        {
            return await _dialogService.ConfirmAsync(new DialogRequest(title, message, "清理", "取消"));
        }

        private void ReportCacheCleared(string label, (int Files, long Bytes) cleared)
        {
            var message = cleared.Files == 0
                ? "没有可清理的文件（可能正被占用或目录为空）。"
                : $"已清理 {cleared.Files} 个文件，释放 {FormatStorageSize(cleared.Bytes)}。";
            AppendLog(LogKind.User, $"{label}：{message}");
            ShowFloatingTip(InfoBarSeverity.Success, "清理完成", $"{label}：{message}");
        }
    }
}
