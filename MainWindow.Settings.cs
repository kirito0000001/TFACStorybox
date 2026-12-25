using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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
using Microsoft.UI.Xaml.Controls.Primitives;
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
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>整体设置低于这个内容宽度时收起右侧关于栏，把宽度让给设置控件（半屏/窄窗口仍可用）。</summary>
        private const double SettingsAboutHideWidth = 1060;
        private const double SettingsAboutWidth = 300;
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

            var logKind = severity == InfoBarSeverity.Error
                ? LogKind.Error
                : severity == InfoBarSeverity.Warning
                    ? LogKind.Warning
                    : LogKind.Info;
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

        /// <summary>
        /// 工作区设置那一行：右侧值按状态染色。已就绪/已确认走成功绿；失败走错误红；
        /// 警告按组件规范走黄。路径本身不在这里赋值，由 XAML 绑定到 ProjectRootPath。
        /// </summary>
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

        private DispatcherQueueTimer? _mixerSaveTimer;
        private bool _hasPendingMixerSettingsSave;
        private readonly UISettings _systemThemeSettings = new();

        /// <summary>
        /// 取混音设置。老存档里没有这一段（或显式写了 null）时补一个默认值 ——
        /// CurrentSettings.Mixer 是非空属性，这里集中兜底，调用处就不必各自判空。
        /// </summary>
        private VoiceMixerSettings GetOrCreateMixer()
        {
            var settings = Settings.CurrentSettings;
            if (settings.Mixer is null)
            {
                settings.Mixer = new VoiceMixerSettings();
            }

            return settings.Mixer;
        }



        // ---------------------------------------------------------------------
        // 音频合成器：主音量 × 各有效播放通道；只保留真的接到播放器的滑块
        // ---------------------------------------------------------------------

        /// <summary>启动时把设置里的合成器档位灌进界面一次。</summary>
        private void InitializeMixerControls()
        {
            var mixer = GetOrCreateMixer();

            void Apply(double value, Slider slider, TextBlock label)
            {
                slider.Value = Math.Clamp(value, 0, 100);
                label.Text = ((int)Math.Round(slider.Value)).ToString();
            }

            Apply(mixer.Master, MixerMasterSlider, MixerMasterValue);
            Apply(mixer.Voice, MixerVoiceSlider, MixerVoiceValue);
            Apply(mixer.Bgm, MixerBgmSlider, MixerBgmValue);
            Apply(mixer.BgmDuringVoice, MixerBgmDuringVoiceSlider, MixerBgmDuringVoiceValue);
            Apply(mixer.SceneSe, MixerSceneSeSlider, MixerSceneSeValue);
            Apply(mixer.Movie, MixerMovieSlider, MixerMovieValue);
            Apply(mixer.BgvNormal, MixerBgvNormalSlider, MixerBgvNormalValue);

            MixerKeepBgmCheckBox.IsChecked = mixer.KeepBgmDuringVoice;
            ApplyMixerVolumes();
        }

        private void MixerSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (sender is not Slider slider || slider.Tag is not string key)
            {
                return;
            }

            var percent = Math.Round(e.NewValue);
            var mixer = GetOrCreateMixer();

            switch (key)
            {
                case "Master": mixer.Master = percent; break;
                case "Voice": mixer.Voice = percent; break;
                case "Bgm": mixer.Bgm = percent; break;
                case "BgmDuringVoice": mixer.BgmDuringVoice = percent; break;
                case "SceneSe": mixer.SceneSe = percent; break;
                case "Movie": mixer.Movie = percent; break;
                case "BgvNormal": mixer.BgvNormal = percent; break;
                default: return;
            }

            UpdateMixerValueLabel(key, percent);
            ApplyMixerVolumes();
            ScheduleMixerSettingsSave();
        }

        private void MixerKeepBgmCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            GetOrCreateMixer().KeepBgmDuringVoice = MixerKeepBgmCheckBox.IsChecked == true;
            ApplyMixerVolumes();
            ScheduleMixerSettingsSave();
        }

        private void UpdateMixerValueLabel(string key, double percent)
        {
            var text = ((int)percent).ToString();
            switch (key)
            {
                case "Master": MixerMasterValue.Text = text; break;
                case "Voice": MixerVoiceValue.Text = text; break;
                case "Bgm": MixerBgmValue.Text = text; break;
                case "BgmDuringVoice": MixerBgmDuringVoiceValue.Text = text; break;
                case "SceneSe": MixerSceneSeValue.Text = text; break;
                case "Movie": MixerMovieValue.Text = text; break;
                case "BgvNormal": MixerBgvNormalValue.Text = text; break;
            }
        }

        /// <summary>当前是否真的有语音在播（剧情台词或试听），决定 BGM 是否进 ducking 档位。</summary>
        private bool IsVoiceAudible =>
            _storyVoicePlayback.IsPlaying ||
            (_voicePlayingRowId is not null
             && !_voicePreviewPaused
             && !_voiceAwaitingPlayback
             && _projectVoicePreviewPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing
             && !string.Equals(_voiceCompletedRowId, _voicePlayingRowId, StringComparison.Ordinal));

        /// <summary>
        /// 把百分比算成 0~1 的媒体音量。**主音量是乘数**，各通道再乘一次 ——
        /// 这样"主音量拉到 0 全部静音"和"单独调 BGM"同时成立。
        /// </summary>
        private void ApplyMixerVolumes()
        {
            var mixer = GetOrCreateMixer();
            static double P(double percent) => Math.Clamp(percent / 100d, 0d, 1d);

            var master = P(mixer.Master);

            _projectVoicePreviewPlayer.Volume = master * P(mixer.Voice);

            var bgmPercent = IsVoiceAudible && !mixer.KeepBgmDuringVoice
                ? mixer.BgmDuringVoice
                : mixer.Bgm;
            if (BgmPlayerElement?.MediaPlayer is { } musicPlayer)
            {
                musicPlayer.Volume = master * P(bgmPercent);
            }

            // 剧情编辑器的四路音频（BGM / 环境音 / 音效 / 语音）各自对到混音器通道，
            // 这样在编辑器里切分区、播 BGM 就能直接试出音量是否合适。
            var storyBgmVolume = master * P(bgmPercent);
            if (_isStoryPreviewAudioDucking)
            {
                // 正在弹窗里试听素材：BGM 压到 40%，不压住试听那首。
                storyBgmVolume *= StoryPreviewBgmDuckingFactor;
            }

            _storyBgmPlayback.Volume = storyBgmVolume;
            _storyScenePlayback.Volume = master * P(mixer.BgvNormal);
            _storySoundEffectPlayback.Volume = master * P(mixer.SceneSe);
            _storyVoicePlayback.Volume = master * P(mixer.Voice);
            _videoAudioPlayer.Volume = master * P(mixer.Movie);
            _videoPlayer.Volume = master * P(mixer.Movie);
            _storyVideoAudioPlayer.Volume = master * P(mixer.Movie);
            if (_storyVideoPlayer is not null)
            {
                _storyVideoPlayer.Volume = master * P(mixer.Movie);
            }
        }

        /// <summary>
        /// 选择弹窗开始 / 结束试听时调用：把编辑器 BGM 压低 / 恢复。
        /// 音量统一由 <see cref="ApplyMixerVolumes"/> 算，这里只改状态再让它重算一遍。
        /// </summary>
        private void SetStoryPreviewAudioDucking(bool ducking)
        {
            // MediaPlayer 的事件不一定在 UI 线程上回调；这里要改 MediaPlayer 音量、
            // 会连带碰 UI 相关服务，所以统一排回 UI 线程（幂等，重复进来会被状态拦掉）。
            if (!DispatcherQueue.HasThreadAccess)
            {
                DispatcherQueue.TryEnqueue(() => SetStoryPreviewAudioDucking(ducking));
                return;
            }

            if (_isStoryPreviewAudioDucking == ducking)
            {
                return;
            }

            _isStoryPreviewAudioDucking = ducking;
            ApplyMixerVolumes();
        }

        /// <summary>
        /// 滑块的 ValueChanged 会连发几十次，写盘必须防抖 ——
        /// 否则拖一次音量条就是几十次 JSON 落盘。
        /// </summary>
        private void ScheduleMixerSettingsSave()
        {
            _hasPendingMixerSettingsSave = true;
            _mixerSaveTimer ??= DispatcherQueue.CreateTimer();
            _mixerSaveTimer.Interval = TimeSpan.FromMilliseconds(400);
            _mixerSaveTimer.IsRepeating = false;
            _mixerSaveTimer.Tick -= MixerSaveTimer_Tick;
            _mixerSaveTimer.Tick += MixerSaveTimer_Tick;
            _mixerSaveTimer.Stop();
            _mixerSaveTimer.Start();
        }

        private void MixerSaveTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            PersistPendingMixerSettings();
        }

        /// <summary>音频合成器滑块的防抖落盘；窗口关闭前也走这里，避免最后一次拖动丢在 400ms 防抖窗口里。</summary>
        private void PersistPendingMixerSettings()
        {
            if (!_hasPendingMixerSettingsSave)
            {
                return;
            }

            _hasPendingMixerSettingsSave = false;
            _mixerSaveTimer?.Stop();
            try
            {
                SaveAppSettings();
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                AppendLog(LogKind.Warning, "保存音频合成器设置失败，本次更改可能只在当前运行中有效。", error);
            }
        }

        private void SaveAppSettings()
        {
            Settings.Save();
        }

        private void ApplyThemeSettings()
        {
            var isDark = Settings.IsDarkTheme;
            // 先盖画笔再换元素主题：这一页之后建出来的东西（卡片、对比表那些**在代码里**
            // 取画笔的地方）都得取到"工具正在显示的那一套"。
            // 返回 0 表示一个画笔都没取到 —— 那条路这次没兜住，留一行日志好排查。
            if (ApplyThemeResourceOverride(isDark) == 0)
            {
                AppendLog(
                    LogKind.Warning,
                    $"主题画笔覆盖没取到任何画笔（themeKey={(isDark ? "Dark" : "Light")}）："
                    + "应用级那条查找路可能摸不到系统主题字典，切换主题后颜色也许不会立刻跟上，重启即可。");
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
        /// 把**当前主题那一套画笔**提到应用级资源里。
        ///
        /// 【为什么非有这一步】代码里取画笔只能写 <c>Application.Current.Resources["…Brush"]</c>，
        /// 而那个索引器按**应用主题**解析（<c>Application.RequestedTheme</c>），
        /// 跟 <c>RootGrid.RequestedTheme</c>（「整体设置 → 界面主题」定的主题）**是两回事**：
        ///   · XAML 里的 <c>{ThemeResource}</c> 跟着**元素**主题走 → 对；
        ///   · 代码里取的却是那条应用级的路 → 另一套 → 错。
        /// 2026-10-16 实测（系统白天、界面也浅色）那条路落在**深色**那套上：素材库里图片名字
        /// 取到 <c>TextFillColorSecondaryBrush</c> 的深色值（#C5FFFFFF，压在浅色卡片上就是
        /// 看不见的白字），同步对比表的行取到纯白（整片空白）。截图取样核过：
        /// 文字像素比底色**更亮**，正是深色主题那套笔画上去的结果。
        ///
        /// 【根治在别处】启动时 <c>App.ApplySavedThemeBeforeFirstWindow</c> 已经把
        /// <c>Application.RequestedTheme</c> 钉成用户设置的主题了，所以开机那次本来就是对的。
        /// 这里是**运行中切换开关**的兜底：那个属性过时就设不动，只能把目标主题的画笔盖上来。
        ///
        /// 【做法】把目标主题那份字典里的画笔逐个盖到应用级：之后无论 XAML 还是代码，
        /// 取到的都是同一套（工具真正在显示的那套）。**值本来就相同时是空操作**，所以安全。
        ///
        /// ⚠️ 只覆盖 Brush：样式（AccentButtonStyle 之类）在应用级没有这个主题差异问题，
        /// 复制一份出来反而会和控件模板打架。
        /// ⚠️ 高对比度主题不受这里影响（工具本来就强制 Light/Dark，这是既有行为，没动它）。
        /// ⚠️ 万一这份字典摸不到系统主题画笔（返回 0），调用方会记一条警告 —— 那种情况下
        /// 切换主题得重启才彻底生效。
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

        // 最小化/最大化/关闭这三个按钮是系统画的，不跟 RootGrid.RequestedTheme 走，
        // 而是按系统深浅色决定字形颜色。强制浅色时（系统可能正是深色）字形会保持浅色，
        // 压在浅色标题栏上就看不见了，所以这里跟着主题显式指定。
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

        private async void ShellNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)        {
            if (args.SelectedItemContainer?.Tag is not string tag)
            {
                return;
            }

            var module = _applicationViewModel.FindModuleByTag(tag);

            // 程序自己拨的左栏（ShowShellPage 切页时同步 / 启动恢复 / 门禁回滚）：
            // 页面已经由调用方切好了，这里**只更新"当前分区"的记忆**，不再跑一遍分区入口。
            // 再跑会在跳转途中把目标页重新打开一次 —— 从素材库引用跳剧情时，
            // 编辑器会被重新加载，滚动位置和刚定位好的那一行都被冲掉（2026-12-12）。
            if (_isChangingShellSelectionInternally)
            {
                if (module is not null)
                {
                    _applicationViewModel.SelectedModule = module.Key;
                    RememberLastModule(module.Key);
                }

                if (module?.Key != ToolboxModuleKey.AssetLibrary)
                {
                    RememberAssetLibrarySession();
                }

                return;
            }

            var navigationRequestId = ++_shellNavigationRequestId;

            if (module is not null)
            {
                _applicationViewModel.SelectedModule = module.Key;
                // 记住"我在哪个分区"：重启后回到这里，而不是永远回项目概览。
                RememberLastModule(module.Key);
            }

            // 离开素材库模块前记住库/层/滚动位置；项目、设置、同步都用同一份。
            if (module?.Key != ToolboxModuleKey.AssetLibrary)
            {
                RememberAssetLibrarySession();
            }

            if (module?.Key == ToolboxModuleKey.Settings)
            {
                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                ShowSettingsPage();
                return;
            }

            if (module?.Key == ToolboxModuleKey.UnrealSync)
            {
                if (!CanEnterModule(ToolboxModuleKey.UnrealSync))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                ShowUnrealSyncPage();
                return;
            }

            // 「素材」= 原来的素材库入口（合并成项目自包含之后不再是独立实体，
            // 只是项目里的一批素材目录）。
            if (module?.Key == ToolboxModuleKey.AssetLibrary)
            {
                if (!CanEnterModule(ToolboxModuleKey.AssetLibrary))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }

                if (await RestoreRememberedAssetLibraryAsync())
                {
                    return;
                }

                ShowAssetLibraryPage();
                return;
            }

            // 「剧情」先落在章节卡列表，再由用户点章节进编辑器（第 6 步）。
            if (module?.Key == ToolboxModuleKey.StoryEditor)
            {
                if (!CanEnterModule(ToolboxModuleKey.StoryEditor))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                OpenStoryModuleEntry();
                return;
            }

            // 「文本」：表格形态的章节文本工作台（用户 2026-12-08）。
            // 不需要章节卡这一层 —— 它直接显示"剧情编辑器当前那一章"，
            // 换章节在页面顶部那个按钮里换。
            if (module?.Key == ToolboxModuleKey.Text)
            {
                if (!CanEnterModule(ToolboxModuleKey.Text))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                ShowTextTablePage();
                return;
            }

            // 「语音」「本地化」共用 ProjectTextToolPage，只是 mode 不同。
            if (module?.Key == ToolboxModuleKey.Voice)
            {
                if (!CanEnterModule(ToolboxModuleKey.Voice))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                OpenProjectTextToolFromNavigation(ProjectTextToolMode.Voice);
                return;
            }

            if (module?.Key == ToolboxModuleKey.Localization)
            {
                if (!CanEnterModule(ToolboxModuleKey.Localization))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                OpenProjectTextToolFromNavigation(ProjectTextToolMode.Localization);
                return;
            }

            // 「源文件」：按素材用途分类的原始件（设计 §8）。
            // 和其它分区同一个骨架：先过门禁，再切「工作台会话」，最后进页面。
            if (module?.Key == ToolboxModuleKey.SourceFiles)
            {
                if (!CanEnterModule(ToolboxModuleKey.SourceFiles))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }
                ShowSourceFilesPage();
                return;
            }

            // 「协作」：版本管理、推送、更新与合并请求（用户 2026-12-09）。
            // 和别的分区同一个骨架：先过门禁，再切「工作台会话」，最后进页面。
            if (module?.Key == ToolboxModuleKey.Collaboration)
            {
                if (!CanEnterModule(ToolboxModuleKey.Collaboration))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }

                ShowCollaborationPage();
                return;
            }

            // 「工具箱」：目前是音频规整（2026-12-12）。和别的分区同一个骨架：
            // 先过门禁，再切「工作台会话」，最后进页面。
            if (module?.Key == ToolboxModuleKey.Toolbox)
            {
                if (!CanEnterModule(ToolboxModuleKey.Toolbox))
                {
                    RestoreShellSelectionToCurrent();
                    return;
                }

                await PrepareWorkbenchSessionForModuleChangeAsync();
                if (navigationRequestId != _shellNavigationRequestId)
                {
                    return;
                }

                ShowAudioToolPage();
                return;
            }

            // 左栏「项目概览」= 它自己的页面（有项目看概览，没有看列表），
            // 不是"回到工作台里上次停的地方"。见 ShowProjectOverviewPage 的注释。
            ShowProjectOverviewPage();
        }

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
                AppendLog(LogKind.Warning, $"打开外部链接失败：{uri.AbsoluteUri}", error);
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
