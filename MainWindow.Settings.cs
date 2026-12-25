using System;
using System.Diagnostics;
using System.IO;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using static GalExcleTools.Services.FileSystemUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>整体设置低于这个内容宽度时收起右侧关于栏，把宽度让给设置控件（半屏/窄窗口仍可用）。</summary>
        private const double SettingsAboutHideWidth = 1060;
        private const double SettingsAboutWidth = 300;
        private readonly UISettings _systemThemeSettings = new();
        private bool _isWorkspaceMigrationBusy;

        private void SettingsPage_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var compact = e.NewSize.Width < SettingsAboutHideWidth;
            if (SettingsAboutScroll is not null)
            {
                SettingsAboutScroll.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            }

            if (SettingsPage.ColumnDefinitions.Count >= 2)
            {
                SettingsPage.ColumnDefinitions[1].Width = compact
                    ? new GridLength(0)
                    : new GridLength(SettingsAboutWidth);
            }

            var spacing = compact ? 0d : 16d;
            if (Math.Abs(SettingsPage.ColumnSpacing - spacing) > 0.1)
            {
                SettingsPage.ColumnSpacing = spacing;
            }
        }

        private async void ChooseProjectRootButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isWorkspaceMigrationBusy)
            {
                return;
            }

            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add("*");

            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            var selectedFolder = await picker.PickSingleFolderAsync();
            if (selectedFolder is null)
            {
                AppendLog(LogKind.User, "取消选择新的整体项目父目录。");
                return;
            }

            var newProjectRootPath = Settings.BuildProjectRootPathFromParent(selectedFolder.Path);
            var oldProjectRootPath = Path.GetFullPath(Settings.ProjectRootPath);
            AppendLog(LogKind.User, $"选择新的整体项目父目录：{selectedFolder.Path}");

            if (Settings.IsCurrentProjectRoot(newProjectRootPath))
            {
                SetProjectRootStatus(InfoBarSeverity.Informational, "目录未变化", $"当前已经在使用：{newProjectRootPath}");
                return;
            }

            if (Settings.IsCandidateInsideCurrentRoot(newProjectRootPath))
            {
                SetProjectRootStatus(InfoBarSeverity.Error, "无法迁移目录", "新位置不能放在旧项目总目录里面，否则迁移完成后删除旧目录时会连新目录一起删除。");
                return;
            }

            _isWorkspaceMigrationBusy = true;
            try
            {
                AppendLog(LogKind.Info, $"开始迁移整体项目目录：{oldProjectRootPath} -> {newProjectRootPath}");
                ShowGlobalProgress("迁移整体项目目录", newProjectRootPath);
                UpdateGlobalProgress("正在复制和校验项目文件...", 5, $"{oldProjectRootPath} -> {newProjectRootPath}");
                var progress = new Progress<ProgressUpdate>(update =>
                    UpdateGlobalProgress(update.Message, update.Percent, update.Detail, update.IsIndeterminate));
                var result = await Settings.ChangeProjectRootAsync(
                    newProjectRootPath,
                    progress,
                    GetGlobalProgressCancellationToken());

                // 当前打开的项目对象仍指向已删除的旧根，继续留着会让左栏门禁和其它分区拿失效路径干活。
                // 本次会话退回未选中项目状态；上次项目路径换算到新根，下次启动仍能恢复。
                var projectSessionReset = ResetProjectSessionAfterWorkspaceMigration(
                    oldProjectRootPath,
                    newProjectRootPath);
                LoadAllCards();
                _ = RefreshMaintenanceInfoAsync();
                LegacyCacheMigrationService.StartInBackground(
                    Settings.ProjectRootPath,
                    () => DispatcherQueue.TryEnqueue(() => _ = RefreshMaintenanceInfoAsync()));
                CompleteGlobalProgress("目录迁移完成", $"已迁移 {result.FileCount} 个文件、{result.DirectoryCount} 个文件夹");
                await HideGlobalProgressAfterDelayAsync();
                SetProjectRootStatus(
                    InfoBarSeverity.Success,
                    "目录迁移完成",
                    $"已迁移并校验 {result.FileCount} 个文件、{result.DirectoryCount} 个文件夹。旧目录已删除：{oldProjectRootPath}"
                    + (projectSessionReset ? "。当前项目选择已重置，请从项目列表重新打开；下次启动也会恢复迁移后的项目。" : string.Empty));
            }
            catch (Exception ex)
            {
                CompleteGlobalProgress(ex is OperationCanceledException ? "目录迁移已取消" : "目录迁移失败", ex.Message);
                await HideGlobalProgressAfterDelayAsync();
                EnsureProjectRootDirectory(Settings.ProjectRootPath);
                AppendLog(LogKind.Error, "整体项目目录迁移失败。", ex);
                SetProjectRootStatus(InfoBarSeverity.Error, "目录迁移失败", $"已保留原目录和设置，未删除旧目录。错误：{ex.Message}");
            }
            finally
            {
                _isWorkspaceMigrationBusy = false;
            }
        }

        private bool ResetProjectSessionAfterWorkspaceMigration(string oldRoot, string newRoot)
        {
            var lastProjectPath = _appSettings.LastProjectPath;
            if (!string.IsNullOrWhiteSpace(lastProjectPath)
                && IsPathInsideDirectory(lastProjectPath, oldRoot))
            {
                _appSettings.LastProjectPath = Path.Combine(
                    newRoot,
                    Path.GetRelativePath(oldRoot, lastProjectPath));
                SaveAppSettings();
            }

            if (_currentProject is null)
            {
                return false;
            }

            StopStoryEditorAudio();
            _storyEditSaveTimer?.Stop();
            _currentProject = null;
            CloseSourceBrowserWindow();
            _projectViewStateService.Invalidate();
            SetNavigationHasProject(false);
            return true;
        }

        private void SetProjectRootStatus(InfoBarSeverity severity, string title, string message)
        {
            Settings.SetProjectRootStatus(severity, title, message);

            var logKind = severity switch
            {
                InfoBarSeverity.Error => LogKind.Error,
                InfoBarSeverity.Warning => LogKind.Warning,
                _ => LogKind.Info
            };
            AppendLog(logKind, $"{title}：{message}");
        }

        private async void StartupBehaviorRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedIndex = await ShowSingleChoiceListAsync(
                "启动后打开页面",
                SettingsViewModel.StartupBehaviorLabels,
                SettingsViewModel.StartupBehaviorSummaries,
                Settings.StartupBehaviorIndex);
            if (selectedIndex is not int index || index == Settings.StartupBehaviorIndex)
            {
                return;
            }

            Settings.StartupBehaviorIndex = index;
            AppendLog(LogKind.User, $"启动后打开页面：{Settings.StartupBehaviorText}");
        }

        private async void ThemeModeRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedIndex = await ShowSingleChoiceListAsync(
                "界面主题",
                SettingsViewModel.ThemeModeLabels,
                SettingsViewModel.ThemeModeSummaries,
                Settings.ThemeModeIndex);
            if (selectedIndex is not int index || index == Settings.ThemeModeIndex)
            {
                return;
            }

            Settings.ThemeModeIndex = index;
            AppendLog(LogKind.User, $"界面主题：{Settings.ThemeModeText}");
        }

        /// <summary>按工作区状态更新行的值颜色和提示文字；路径值由 XAML 绑定到 ProjectRootPath。</summary>
        private void UpdateWorkspaceSettingsRow()
        {
            if (WorkspaceSettingsRow is null)
            {
                return;
            }

            static Brush? LookupBrush(string key) =>
                Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

            WorkspaceSettingsRow.ValueForeground = Settings.ProjectRootStatusSeverity switch
            {
                InfoBarSeverity.Error => LookupBrush("SystemFillColorCriticalBrush"),
                InfoBarSeverity.Warning => LookupBrush("SystemFillColorCautionBrush"),
                _ => LookupBrush("SystemFillColorSuccessBrush")
            };
            var status = string.IsNullOrWhiteSpace(Settings.ProjectRootStatusMessage)
                ? Settings.ProjectRootStatusTitle
                : $"{Settings.ProjectRootStatusTitle}：{Settings.ProjectRootStatusMessage}";
            ToolTipService.SetToolTip(
                WorkspaceSettingsRow,
                $"{Settings.ProjectRootPath}\n{status}\n左键更改工作区位置，右键查看工作区设置说明");
        }

        private void SaveAppSettings()
        {
            Settings.Save();
        }

        private void ApplyThemeSettings()
        {
            var isDark = Settings.IsDarkTheme;
            // 先同步应用级 Brush，再切换元素主题，保证代码后续读取 Brush 时与界面使用同一套主题资源。
            if (ApplyThemeResourceOverride(isDark) == 0)
            {
                AppendLog(
                    LogKind.Warning,
                    $"未找到可覆盖的主题画笔资源（themeKey={(isDark ? "Dark" : "Light")}），"
                    + "当前主题切换可能需重启后才会应用到全部代码读取的画笔。");
            }

            RootGrid.RequestedTheme = isDark
                ? ElementTheme.Dark
                : ElementTheme.Light;
            ApplyTitleBarTheme(isDark);
            UpdateWorkspaceSettingsRow();
        }

        private void SystemThemeSettings_ColorValuesChanged(UISettings sender, object args)
        {
            if (Settings.ThemeModeIndex != 0)
            {
                return;
            }

            // 系统主题事件可能从后台线程来；切主题会碰界面与资源字典，统一排回 UI 线程。
            DispatcherQueue.TryEnqueue(ApplyThemeSettings);
        }

        /// <summary>
        /// 把指定主题字典中的 Brush 复制到应用级资源。
        /// 应用资源索引器按应用主题解析，而 RootGrid.RequestedTheme 使用用户选择的主题；
        /// 逐项复制可让代码读取的 Brush 与当前元素主题一致。只覆盖 Brush，不复制样式资源；
        /// 找不到主题字典时返回 0，由调用方记录警告。
        /// </summary>
        private static int ApplyThemeResourceOverride(bool isDark)
        {
            var themeKey = isDark ? "Dark" : "Light";
            if (!Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out var value) ||
                value is not ResourceDictionary themeDictionary)
            {
                return 0;
            }

            var copied = 0;
            foreach (var entry in themeDictionary)
            {
                if (entry.Value is Brush brush)
                {
                    Application.Current.Resources[entry.Key] = brush;
                    copied++;
                }
            }

            return copied;
        }

        // 标题栏的系统按钮按系统深浅色绘制，不跟随 RootGrid.RequestedTheme，需要显式设置各状态颜色。
        private void ApplyTitleBarTheme(bool isDark)
        {
            var titleBar = AppWindow.TitleBar;
            var foreground = isDark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
            titleBar.ButtonForegroundColor = foreground;
            titleBar.ButtonInactiveForegroundColor = isDark
                ? Windows.UI.Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x80, 0x00, 0x00, 0x00);
            titleBar.ButtonHoverForegroundColor = foreground;
            titleBar.ButtonHoverBackgroundColor = isDark
                ? Windows.UI.Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x20, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedForegroundColor = foreground;
            titleBar.ButtonPressedBackgroundColor = isDark
                ? Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x40, 0x00, 0x00, 0x00);
        }
        /// <summary>打开「关于」栏里的外部链接（个人主页 / 仓库 / Issues / 技术交流群）。</summary>
        private void AboutLinkButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not string url ||
                !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps)
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
                AppendLog(LogKind.User, $"打开外部链接：{uri.AbsoluteUri}");
            }
            catch (Exception error)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "打不开链接",
                    error.Message,
                    error,
                    $"打开外部链接失败：{uri.AbsoluteUri}");
            }
        }
    }
}
