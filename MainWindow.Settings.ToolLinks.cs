using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        // ============================== 工具连结 ==============================

        private bool _isToolLinkBusy;
        private int _toolLinkRefreshVersion;

        private static string BrushKey(bool usable) =>
            usable ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush";

        private GalExcleTools.Controls.SettingRowButton? GetToolLinkRow(ToolLinkKind kind) => kind switch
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

        private async Task RefreshToolLinksAsync()
        {
            var version = ++_toolLinkRefreshVersion;
            var config = CaptureToolLinkConfig();
            (ToolLinkKind Kind, ToolLinkState State)[] states;
            try
            {
                states = await Task.Run(() => ToolLinkService.Definitions
                    .Select(definition => (definition.Kind, State: ToolLinkService.Resolve(definition.Kind, config)))
                    .ToArray());
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Warning, "刷新工具连结状态失败。", error);
                if (version == _toolLinkRefreshVersion)
                {
                    foreach (var definition in ToolLinkService.Definitions)
                    {
                        ApplyToolLinkState(
                            definition.Kind,
                            new ToolLinkState(false, null, "检测失败", error.Message));
                    }
                }
                return;
            }

            if (version != _toolLinkRefreshVersion)
            {
                return;
            }

            foreach (var (kind, state) in states)
            {
                ApplyToolLinkState(kind, state);
            }
        }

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
                    return;
                }

                ShowGlobalProgress($"连结 {definition.Title}", $"正在 {selectedFolder.Path} 中寻找对应软件…");
                var progressToken = GetGlobalProgressCancellationToken();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(progressToken, timeout.Token);
                var result = await ToolLinkService.FindInFolderAsync(kind, selectedFolder.Path, linked.Token);
                if (!result.Found || string.IsNullOrWhiteSpace(result.ExecutablePath))
                {
                    AppendLog(LogKind.Warning, $"工具连结 · {definition.Title}：{result.Detail}");
                    CompleteGlobalProgress($"没有找到 {definition.Title}", selectedFolder.Path);
                    ShowFloatingTip(InfoBarSeverity.Warning, $"没有找到 {definition.Title}", result.Detail);
                    await HideGlobalProgressAfterDelayAsync(1400);
                    return;
                }

                var executablePath = result.ExecutablePath;
                if (!SaveToolLinkPath(kind, executablePath))
                {
                    throw new IOException("程序已找到，但工具连结设置写入失败。");
                }
                AppendLog(
                    LogKind.User,
                    $"工具连结 · {definition.Title}：{selectedFolder.Path} → {executablePath}");
                await RefreshToolLinksAsync();
                CompleteGlobalProgress($"已连结 {definition.Title}", executablePath);
                ShowFloatingTip(InfoBarSeverity.Success, $"已连结 {definition.Title}", executablePath);
                await HideGlobalProgressAfterDelayAsync(900);
            }
            catch (OperationCanceledException)
            {
                AppendLog(LogKind.Info, $"工具连结 · {definition.Title}：查找已取消或超时。");
                CompleteGlobalProgress("查找已停止", "没有修改任何连结。");
                ShowFloatingTip(InfoBarSeverity.Warning, "查找已停止", "查找超时或被取消，没有修改原有连结。");
                await HideGlobalProgressAfterDelayAsync(1000);
            }
            catch (Exception error)
            {
                AppendLog(LogKind.Error, $"工具连结 · {definition.Title}：查找失败。", error);
                CompleteGlobalProgress("查找失败", error.Message);
                ShowFloatingTip(InfoBarSeverity.Error, $"{definition.Title} 连结失败", error.Message, error);
                await HideGlobalProgressAfterDelayAsync(1400);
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
                case ToolLinkKind.Photoshop:
                    PaintingAppLauncher.SetConfiguredExecutablePath(PaintingApp.Photoshop, executablePath);
                    return true;
                case ToolLinkKind.Sai:
                    PaintingAppLauncher.SetConfiguredExecutablePath(PaintingApp.Sai, executablePath);
                    return true;
                case ToolLinkKind.Huashijie:
                    PaintingAppLauncher.SetConfiguredExecutablePath(PaintingApp.Huashijie, executablePath);
                    return true;
                default:
                    return false;
            }
        }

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
                state = new ToolLinkState(false, null, "检测失败", error.Message);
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

            // 即便落盘失败（已由 SaveFailed 报错），内存里的当前连结也已变化；刷新行以反映本次运行的真实状态。
            ClearToolLinkOverride(kind);
            await RefreshToolLinksAsync();
        }

        private bool ClearToolLinkOverride(ToolLinkKind kind)
        {
            var definition = ToolLinkService.Get(kind);
            try
            {
                switch (kind)
                {
                    case ToolLinkKind.Ffmpeg:
                        Settings.FFmpegPath = string.Empty;
                        if (!Settings.LastSaveSucceeded)
                        {
                            return false;
                        }
                        break;
                    case ToolLinkKind.AtlasPython:
                        Settings.AtlasPythonPath = string.Empty;
                        if (!Settings.LastSaveSucceeded)
                        {
                            return false;
                        }
                        break;
                    case ToolLinkKind.Audition:
                        Settings.AudioAuditionEditorPath = string.Empty;
                        if (!Settings.LastSaveSucceeded)
                        {
                            return false;
                        }
                        break;
                    case ToolLinkKind.SoundCraft:
                        Settings.AudioSoundCraftEditorPath = string.Empty;
                        if (!Settings.LastSaveSucceeded)
                        {
                            return false;
                        }
                        break;
                    case ToolLinkKind.Photoshop:
                        if (!PaintingAppLauncher.ClearConfiguredExecutablePath(PaintingApp.Photoshop))
                        {
                            ShowFloatingTip(InfoBarSeverity.Error, $"{definition.Title} 清除失败", "画图软件连结配置写不进去，详情已写入日志。");
                            return false;
                        }
                        break;
                    case ToolLinkKind.Sai:
                        if (!PaintingAppLauncher.ClearConfiguredExecutablePath(PaintingApp.Sai))
                        {
                            ShowFloatingTip(InfoBarSeverity.Error, $"{definition.Title} 清除失败", "画图软件连结配置写不进去，详情已写入日志。");
                            return false;
                        }
                        break;
                    case ToolLinkKind.Huashijie:
                        if (!PaintingAppLauncher.ClearConfiguredExecutablePath(PaintingApp.Huashijie))
                        {
                            ShowFloatingTip(InfoBarSeverity.Error, $"{definition.Title} 清除失败", "画图软件连结配置写不进去，详情已写入日志。");
                            return false;
                        }
                        break;
                }

                AppendLog(LogKind.User, $"工具连结 · {definition.Title}：已清除手动连结，恢复自动探测 / 随包优先。");
                ShowFloatingTip(InfoBarSeverity.Success, "已恢复自动", $"{definition.Title} 的手动连结已清除。");
                return true;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                AppendLog(LogKind.Error, $"工具连结 · {definition.Title}：清除手动连结失败。", error);
                ShowFloatingTip(InfoBarSeverity.Error, $"{definition.Title} 清除失败", error.Message, error);
                return false;
            }
        }
    }
}
