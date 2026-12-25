using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private bool _isToolLinkBusy;
        private int _toolLinkRefreshVersion;
        private readonly Dictionary<ToolLinkKind, int> _toolLinkRowVersions = [];

        private static string BrushKey(bool usable) =>
            usable ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush";

        private SettingRowButton? GetToolLinkRow(ToolLinkKind kind) => kind switch
        {
            ToolLinkKind.Ffmpeg => ToolLinkFfmpegRow,
            ToolLinkKind.AtlasPython => ToolLinkAtlasPythonRow,
            ToolLinkKind.Audition => ToolLinkAuditionRow,
            ToolLinkKind.SoundCraft => ToolLinkSoundCraftRow,
            ToolLinkKind.Photoshop => ToolLinkPhotoshopRow,
            ToolLinkKind.Sai => ToolLinkSaiRow,
            ToolLinkKind.Huashijie => ToolLinkHuashijieRow,
            _ => null
        };

        private ToolLinkConfig CaptureToolLinkConfig() => new(
            Settings.FFmpegPath,
            Settings.AtlasPythonPath,
            Settings.AudioAuditionEditorPath,
            Settings.AudioSoundCraftEditorPath);

        private int GetToolLinkRowVersion(ToolLinkKind kind) =>
            _toolLinkRowVersions.TryGetValue(kind, out var version) ? version : 0;

        private bool IsCurrentToolLinkRowVersion(ToolLinkKind kind, int version) =>
            GetToolLinkRowVersion(kind) == version;

        private async Task RefreshToolLinksAsync()
        {
            var version = ++_toolLinkRefreshVersion;
            var config = CaptureToolLinkConfig();
            var rowVersions = ToolLinkService.Definitions.ToDictionary(
                definition => definition.Kind,
                definition => GetToolLinkRowVersion(definition.Kind));
            var results = await Task.WhenAll(ToolLinkService.Definitions.Select(async definition =>
            {
                try
                {
                    var state = await Task.Run(() => ToolLinkService.Resolve(definition.Kind, config))
                        .ConfigureAwait(false);
                    return (definition.Kind, State: (ToolLinkState?)state, Error: (Exception?)null);
                }
                catch (Exception error)
                {
                    return (definition.Kind, State: (ToolLinkState?)null, Error: (Exception?)error);
                }
            }));

            if (version != _toolLinkRefreshVersion)
            {
                return;
            }

            foreach (var (kind, state, error) in results)
            {
                if (rowVersions[kind] != GetToolLinkRowVersion(kind))
                {
                    continue;
                }

                if (error is not null)
                {
                    AppendLog(
                        LogKind.Warning,
                        $"工具连结 · {ToolLinkService.Get(kind).Title}：检测状态失败。",
                        error);
                    ApplyToolLinkState(kind, DetectionFailedState(error));
                }
                else if (state is not null)
                {
                    ApplyToolLinkState(kind, state);
                }
            }
        }

        private async Task RefreshToolLinkAsync(ToolLinkKind kind)
        {
            var version = GetToolLinkRowVersion(kind) + 1;
            _toolLinkRowVersions[kind] = version;
            var config = CaptureToolLinkConfig();
            try
            {
                var state = await Task.Run(() => ToolLinkService.Resolve(kind, config));
                if (IsCurrentToolLinkRowVersion(kind, version))
                {
                    ApplyToolLinkState(kind, state);
                }
            }
            catch (Exception error)
            {
                if (!IsCurrentToolLinkRowVersion(kind, version))
                {
                    return;
                }

                AppendLog(
                    LogKind.Warning,
                    $"工具连结 · {ToolLinkService.Get(kind).Title}：检测状态失败。",
                    error);
                ApplyToolLinkState(kind, DetectionFailedState(error));
            }
        }

        private static ToolLinkState DetectionFailedState(Exception error) =>
            new(false, null, "检测失败", error.Message);

        private void ApplyToolLinkState(ToolLinkKind kind, ToolLinkState state)
        {
            var row = GetToolLinkRow(kind);
            if (row is null)
            {
                return;
            }

            row.Value = state.Value;
            row.ValueForeground = Application.Current.Resources[BrushKey(state.IsUsable)] as Brush;
            ToolTipService.SetToolTip(
                row,
                $"{state.Detail}\n\n左键：选择安装文件夹并自动寻找程序\n右键：查看用途与下载链接");
        }

        private async void ToolLinkRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not string tag ||
                !Enum.TryParse<ToolLinkKind>(tag, ignoreCase: true, out var kind))
            {
                return;
            }

            await ChooseToolLinkFolderAsync(kind);
        }

        private async Task ChooseToolLinkFolderAsync(ToolLinkKind kind)
        {
            if (_isToolLinkBusy)
            {
                return;
            }

            _isToolLinkBusy = true;
            var definition = ToolLinkService.Get(kind);
            var progressStarted = false;
            try
            {
                var picker = new FolderPicker
                {
                    SuggestedStartLocation = PickerLocationId.ComputerFolder
                };
                picker.FileTypeFilter.Add("*");
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                var selectedFolder = await picker.PickSingleFolderAsync();
                if (selectedFolder is null)
                {
                    AppendLog(LogKind.User, $"工具连结 · {definition.Title}：取消选择安装文件夹。");
                    return;
                }

                ShowGlobalProgress($"连结 {definition.Title}", $"正在 {selectedFolder.Path} 中寻找对应软件…");
                progressStarted = true;
                AppendLog(
                    LogKind.User,
                    $"工具连结 · {definition.Title}：开始在 {selectedFolder.Path} 查找程序。");
                var progressToken = GetGlobalProgressCancellationToken();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var linked = new CancellationTokenSource.CreateLinkedTokenSource(progressToken, timeout.Token);
                var result = await ToolLinkService.FindInFolderAsync(kind, selectedFolder.Path, linked.Token);
                if (!result.Found || string.IsNullOrWhiteSpace(result.ExecutablePath))
                {
                    CompleteGlobalProgress($"没有找到 {definition.Title}", selectedFolder.Path);
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        $"没有找到 {definition.Title}",
                        result.Detail,
                        logMessage: $"工具连结 · {definition.Title}：{result.Detail}");
                    await HideGlobalProgressAfterDelayAsync(1400);
                    return;
                }

                var executablePath = result.ExecutablePath;
                if (!SaveToolLinkPath(kind, executablePath))
                {
                    AppendLog(
                        LogKind.Warning,
                        $"工具连结 · {definition.Title}：程序已找到，但设置写入失败，连结未保存：{executablePath}");
                    CompleteGlobalProgress($"连结 {definition.Title} 未保存", "工具设置写入失败，详情已写入日志。");
                    await HideGlobalProgressAfterDelayAsync(1400);
                    return;
                }

                await RefreshToolLinkAsync(kind);
                CompleteGlobalProgress($"已连结 {definition.Title}", executablePath);
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    $"已连结 {definition.Title}",
                    executablePath,
                    logMessage: $"工具连结 · {definition.Title}：{selectedFolder.Path} → {executablePath}");
                await HideGlobalProgressAfterDelayAsync(900);
            }
            catch (OperationCanceledException)
            {
                if (!progressStarted)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Informational,
                        "已取消选择",
                        "没有修改任何连结。",
                        logMessage: $"工具连结 · {definition.Title}：已取消选择安装文件夹。");
                    return;
                }

                CompleteGlobalProgress("查找已停止", "没有修改任何连结。");
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "查找已停止",
                    "查找超时或被取消，没有修改原有连结。",
                    logMessage: $"工具连结 · {definition.Title}：查找已取消或超时，没有修改原有连结。");
                await HideGlobalProgressAfterDelayAsync(1000);
            }
            catch (Exception error)
            {
                if (!progressStarted)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        $"{definition.Title} 连结失败",
                        error.Message,
                        error,
                        $"工具连结 · {definition.Title}：打开文件夹选择器失败。");
                }
                else
                {
                    CompleteGlobalProgress("查找失败", error.Message);
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        $"{definition.Title} 连结失败",
                        error.Message,
                        error,
                        $"工具连结 · {definition.Title}：查找或保存连结失败。");
                    await HideGlobalProgressAfterDelayAsync(1400);
                }
            }
            finally
            {
                _isToolLinkBusy = false;
            }
        }

        private bool SaveToolLinkPath(ToolLinkKind kind, string executablePath)
        {
            switch (kind)
            {
                case ToolLinkKind.Ffmpeg:
                    Settings.FFmpegPath = executablePath;
                    return Settings.LastSaveSucceeded;
                case ToolLinkKind.AtlasPython:
                    Settings.AtlasPythonPath = executablePath;
                    return Settings.LastSaveSucceeded;
                case ToolLinkKind.Audition:
                    Settings.AudioAuditionEditorPath = executablePath;
                    return Settings.LastSaveSucceeded;
                case ToolLinkKind.SoundCraft:
                    Settings.AudioSoundCraftEditorPath = executablePath;
                    return Settings.LastSaveSucceeded;
            }

            if (ToPaintingApp(kind) is { } paintingApp)
            {
                PaintingAppLauncher.SetConfiguredExecutablePath(paintingApp, executablePath);
                return true;
            }

            return false;
        }

        private static PaintingApp? ToPaintingApp(ToolLinkKind kind) => kind switch
        {
            ToolLinkKind.Photoshop => PaintingApp.Photoshop,
            ToolLinkKind.Sai => PaintingApp.Sai,
            ToolLinkKind.Huashijie => PaintingApp.Huashijie,
            _ => null
        };

        private async void ToolLinkRow_ContextRequested(
            UIElement sender,
            Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            args.Handled = true;
            if ((sender as FrameworkElement)?.Tag is not string tag ||
                !Enum.TryParse<ToolLinkKind>(tag, ignoreCase: true, out var kind))
            {
                return;
            }

            var definition = ToolLinkService.Get(kind);
            var config = CaptureToolLinkConfig();
            ToolLinkState state;
            try
            {
                state = await Task.Run(() => ToolLinkService.Resolve(kind, config));
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Warning, $"工具连结 · {definition.Title}：检测状态失败。", error);
                state = DetectionFailedState(error);
            }

            var canClearOverride = ToolLinkService.HasManualOverride(kind, config);
            var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
                definition.Title,
                DialogContentFactory.CreateToolLinkInfoContent(definition, state, canClearOverride),
                canClearOverride ? "清除连结（恢复自动）" : string.Empty,
                "关闭",
                DefaultButton: ContentDialogButton.Close));
            if (result != DialogResultKind.Primary || !canClearOverride)
            {
                return;
            }

            ClearToolLinkOverride(kind);
            await RefreshToolLinkAsync(kind);
        }

        private bool ClearToolLinkOverride(ToolLinkKind kind)
        {
            var definition = ToolLinkService.Get(kind);
            var paintingApp = ToPaintingApp(kind);
            if (paintingApp is { } app)
            {
                if (!PaintingAppLauncher.ClearConfiguredExecutablePath(app))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Error,
                        $"{definition.Title} 清除失败",
                        "画图软件连结配置写不进去，详情已写入日志。",
                        logMessage: $"工具连结 · {definition.Title}：清除手动连结失败。");
                    return false;
                }
            }
            else if (!SaveToolLinkPath(kind, string.Empty))
            {
                AppendLog(
                    LogKind.Warning,
                    $"工具连结 · {definition.Title}：设置写入失败；当前运行中已恢复自动，但下次启动可能仍使用旧连结。");
                return false;
            }

            ShowFloatingTip(
                InfoBarSeverity.Success,
                "已恢复自动",
                $"{definition.Title} 的手动连结已清除。",
                logMessage: $"工具连结 · {definition.Title}：已清除手动连结，恢复自动探测 / 随包优先。");
            return true;
        }
    }
}
