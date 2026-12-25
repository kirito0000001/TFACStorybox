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
using GalExcleTools.Services;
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
        private async void WorkspaceSettingsRow_ContextRequested(
            UIElement sender,
            Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            args.Handled = true;
            await ShowWorkspaceSettingsHelpAsync();
        }

        private async Task ShowWorkspaceSettingsHelpAsync()
        {
            await _dialogService.ShowContentAsync(new ContentDialogRequest(
                "工作区设置说明",
                DialogContentFactory.CreateProjectRootHelpContent(),
                string.Empty,
                "关闭",
                DefaultButton: ContentDialogButton.Close));
        }

        private async void ShowLogHelpButton_Click(object sender, RoutedEventArgs e)
        {
            await _dialogService.ShowContentAsync(new ContentDialogRequest(
                "辅助显示说明",
                DialogContentFactory.CreateLogHelpContent(),
                string.Empty,
                "关闭",
                DefaultButton: ContentDialogButton.Close));
        }

        /// <summary>
        /// 左栏「项目概览」的入口。
        ///
        /// 【为什么单独一个方法】左栏每一项都应该去**它自己的页面**，
        /// 而不是"回到工作台里上次停的地方"。原来这里走
        /// <see cref="RestoreRememberedWorkbenchPage"/>，于是一直显示的是
        /// 上一次在项目里待的页面；而回到了 Root 之后就变成项目列表，
        /// 看起来像"点分区1 把选中的项目丢了"。
        ///
        /// 【现在的行为】有当前项目 → 直接显示它的概览；没有 → 项目列表。
        /// 列表随时可以从概览的「返回」进去，不必占着分区1 的入口。
        /// </summary>
        private void ShowProjectOverviewPage()
        {
            if (_currentProject is not null && Directory.Exists(_currentProject.Path))
            {
                ShowProjectDetailPage(_projectWorkspaceService.ReadProjectInfo(_currentProject.Path));
                return;
            }

            ShowWorkbenchPage();
        }

        private void ShowWorkbenchPage()
        {
            _workbenchReturnPage = WorkbenchReturnPage.Root;
            _currentAssetLibrary = null;
            // 回项目列表：源文件分流开关也关掉（那一套状态已经不属于任何分区）。
            LeaveSourceFilesPartition();
            // 「回到项目列表」= 当前没有在做某个项目 → 左栏后半段锁上
            // （用户 2026-11-30 第二轮：点了返回、回到首页，下面的锁要回来）。
            //
            // 这跟"点分区1 不该丢选中项目"不冲突：分区1 现在**不再回列表**，
            // 而是直接显示当前项目的概览（ShowProjectOverviewPage）。
            // 只有真的点了「返回」才落到列表，那时锁上是正确的。
            // ⚠️ 不清 _currentProject：从列表再点分区1 还能直接回到这个项目。
            SetNavigationHasProject(false);
            // 整页切换只走 ShowShellPage（清单在 MainWindow.PageShell.cs），别再各抄一份。
            // 左栏选中跟页面一起切：从别的分区跳回来时高亮不会停在旧分区上。
            ShowShellPage(WorkbenchPage, WorkbenchNavItem);
            LoadProjects();
            RefreshWorkbenchUnrealSyncTip();
            PlayPageEntrance(WorkbenchPage);
        }

        private void ShowAssetLibraryPage()
        {
            // 离开素材库：上一轮没落地的"移动素材"不能带出去。
            _assetLibraryNavigationVersion++;
            CancelMoveAsset();
            // 从章节卡页切到素材页：章节卡模式必须清掉，
            // 否则素材页的「返回」会被误判成章节卡的返回（见 AssetBrowser_BackRequested）。
            _chapterBrowserMode = null;
            // 从「源文件」分区切过来：分流开关必须关掉，
            // 否则这里的分类点击会继续走源文件那套填充。
            LeaveSourceFilesPartition();
            ClearRememberedAssetLibrarySession();
            ResetCreateAssetLibraryForm();
            _currentAssetLibrary = null;

            // 【项目自包含】素材就在项目里，没有"素材库列表"这一层了。
            // 直接进当前项目的素材分类卡；否则删掉老素材库目录后这里会是一片空白，
            // 而素材其实好好躺在 <项目>/Assets 下 —— 那是最容易让人以为"数据没了"的假象。
            if (_currentProject is not null &&
                Directory.Exists(WorkspacePathUtility.GetProjectAssetsFolderPath(_currentProject)))
            {
                // 打开库这一下压制“写浏览记忆”：随后会读取 last-view 并恢复，
                // 不能在这之前用分类层覆盖掉刚读出的层栈。
                _suppressAssetLayerPush = true;
                try
                {
                    ShowAssetLibraryDetailPage(
                        ProjectWorkspaceService.BuildSelfContainedAssetLibrary(_currentProject));
                }
                finally
                {
                    _suppressAssetLayerPush = false;
                }

                // 恢复上次停在的位置（跟项目走，重启也在）。
                // 现在恢复的是**整条层栈**，不只是分类 key —— 只记分类的话，
                // "素材 → 立绘 → 某个角色 → 某一层"回来只能落回角色列表
                //（用户 2026-12-03：「立绘的页面记录也没有」）。
                // 栈里解析不出来的层会在那里截断，最差退成分类卡首页。
                RunAssetLibraryLoad(RestoreAssetLocationAsync());

                return;
            }

            ShowShellPage(AssetLibraryPage, AssetLibraryNavItem);
            LoadAssetLibraries();
            PlayPageEntrance(AssetLibraryPage);
        }

        private void ShowAssetLibraryDetailPage(AssetLibraryInfo assetLibrary, bool restoreSession = false)
        {
            _assetLibraryNavigationVersion++;
            var openWatch = Stopwatch.StartNew();
            var cancellationToken = ResetAssetLibraryLoadCancellation();
            _currentAssetLibrary = assetLibrary;
            if (!restoreSession)
            {
                // 正常从库列表进入 = 开一个新会话，旧的上次浏览位置作废。
                ClearRememberedAssetLibrarySession();
            }

            var prepareMilliseconds = openWatch.ElapsedMilliseconds;
            // ⚠️ 传**整个 AssetLibraryInfo**而不是 .Path：项目自包含之后 Path 是项目根，
            // 传路径会在项目根下建出九个分类文件夹（位置全错）。
            ProjectWorkspaceService.EnsureAssetLibraryCategoryFolders(assetLibrary);
            // 默认素材（黑白透明三张背景 + BGM/环境音的 SoundAir）缺了就在这里补齐。
            // 幂等：已有就一个字节都不动，所以每次打开都调也没关系。
            DefaultAssetService.EnsureDefaults(assetLibrary);
            var defaultsMilliseconds = openWatch.ElapsedMilliseconds - prepareMilliseconds;
            var categoriesMilliseconds = 0L;
            if (!restoreSession)
            {
                // 新骨架：打开素材库 = 在**唯一那个浏览器**里铺分类文件夹卡。
                // ⚠️ 必须放在这条打开路径上（不是背景图那条懒加载）：后者挂在一个被折叠、
                // 永不展开的 Expander 上，填充根本不会跑（2026-10-17 页面空掉就是这个）。
                FillAssetBrowserWithCategories(assetLibrary);
                categoriesMilliseconds = openWatch.ElapsedMilliseconds - prepareMilliseconds - defaultsMilliseconds;
            }

            // 进共享壳：整页切换 + 左栏选中（素材库）+ 素材详情层归零
            //（详情层要不要再亮起来由层栈回放决定）。
            EnterAssetDetailShell(AssetLibraryNavItem);
            // 旧背景网格的填充已退休（这里只铺分类卡，素材卡点进分类时才填）。
            // 这里原来调三次 RefreshAudioCardsAsync 填旧音频网格 —— 网格已删，且音频规范化
            // 现在由 RefreshAssetLibraryDetailSections 统一负责（同一打开路径上），所以整段去掉。
            // 打开素材库时不再刷新旧函数网格（同上：函数卡在点开函数分类时填）。
            // 打开素材库时不再刷新旧角色网格（同上）。
            // 打开素材库时不再刷新旧滤镜网格（浏览器由分类卡点击时填充）。
            ApplyAssetLibraryMetadataToUi(assetLibrary);
            AppendLog(LogKind.User, $"进入素材：{assetLibrary.Name}");
            if (!restoreSession)
            {
                // 占用统计不在打开页面时跑：Flyout 打开时才后台递归统计（见 OnAssetLibrarySettingsOpened）。
                // 打开素材库时跑一次规范化 + 位置索引同步（背景图 + 音频三类）。
                // 2026-11-24 接回：2026-10-17 迁移时这条链被搬进 RefreshAssetLibraryDetailSections，
                // 但它唯一的调用点在延迟刷新计时器里，而那个开关全项目没人打开过 —— 等于规范化断了。
                // 只在真的需要重排时才会弹索引同步进度框（映射为空不弹），稳定目录上是一次空跑。
                RefreshAssetLibraryDetailSections(assetLibrary);
                PlayPageEntrance(AssetLibraryDetailPage);
                AppendLog(
                    LogKind.Info,
                    $"[性能] 打开素材库页：{openWatch.ElapsedMilliseconds} ms（准备 {prepareMilliseconds} / 默认素材 {defaultsMilliseconds} / 分类卡 {categoriesMilliseconds}）");
            }
        }

        private void ShowCreateAssetLibraryPage()
        {
            ShowShellPage(CreateAssetLibraryPage, WorkbenchNavItem);
            PlayPageEntrance(CreateAssetLibraryPage);
        }

        private void ShowUnrealSyncPage()
        {
            ApplyUnrealSyncSettingsToUi();
            _currentAssetLibrary = null;
            ShowShellPage(SyncPanel, UnrealSyncNavItem);

            AppendLog(
                LogKind.User,
                _currentProject is null
                    ? "进入同步台：未打开工作台项目。"
                    : $"进入同步台：{_currentProject.Name}（{_currentProject.Code}）。");
            RefreshUnrealSyncStatus();
            PlayPageEntrance(SyncPanel);
        }

        private void ShowSettingsPage()
        {
            _currentAssetLibrary = null;
            ShowShellPage(SettingsPage, GlobalSettingsNavItem);
            UpdateFFmpegStatusText();
            RefreshStoryVoiceLanguageOptions();
            RefreshExternalToolSettings();
            _ = RefreshMaintenanceInfoAsync();
            UpdateWorkspaceSettingsRow();
            PlayPageEntrance(SettingsPage);
        }

        /// <summary>下拉被程序填充时置位，避免 SelectionChanged 把"填入"当成"用户选了"。</summary>
        private bool _isUpdatingStoryVoiceLanguage;

        /// <summary>
        /// 整体设置 →「剧情编辑器 · 播放语种」（2026-12-12）。
        ///
        /// <para>语种列表是**项目级**的（<c>Tools/voice.settings.json</c>），所以没打开项目时
        /// 这一行置灰并提示"先打开一个项目"，而不是给一份空列表让人以为坏了。</para>
        /// </summary>
        private void RefreshStoryVoiceLanguageOptions()
        {
            if (StoryVoiceLanguageComboBox is null)
            {
                return;
            }

            _isUpdatingStoryVoiceLanguage = true;
            try
            {
                StoryVoiceLanguageComboBox.Items.Clear();
                if (_currentProject is null)
                {
                    StoryVoiceLanguageComboBox.IsEnabled = false;
                    StoryVoiceLanguageComboBox.PlaceholderText = "先打开一个项目";
                    return;
                }

                // 设置可能在语音页刚改过（新建 / 删除语种），这里现读一次。
                _voiceTrackSettings = _voiceTrackSettingsStore.Read(_currentProject);
                StoryVoiceLanguageComboBox.IsEnabled = true;
                StoryVoiceLanguageComboBox.PlaceholderText = "选择语种";
                var current = _voiceTrackSettings.GetStoryPlaybackLanguage();
                foreach (var language in _voiceTrackSettings.Languages)
                {
                    StoryVoiceLanguageComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = language,
                        Tag = language,
                        IsSelected = string.Equals(language, current, StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
            finally
            {
                _isUpdatingStoryVoiceLanguage = false;
            }
        }

        private void StoryVoiceLanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingStoryVoiceLanguage || _currentProject is null)
            {
                return;
            }

            if (StoryVoiceLanguageComboBox.SelectedItem is not ComboBoxItem { Tag: string language })
            {
                return;
            }

            if (string.Equals(
                    _voiceTrackSettings.GetStoryPlaybackLanguage(),
                    language,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _voiceTrackSettings.StoryPlaybackLanguage = language;
            _voiceTrackSettingsStore.Write(_currentProject, _voiceTrackSettings);

            // 剧情编辑器开着就立刻按新语种重播当前句，并把右栏「语音」那行刷新掉 ——
            // 否则要切一句才生效，看着像没改成功。
            if (StoryEditorPage.Visibility == Visibility.Visible && _currentStoryDocumentPath is not null)
            {
                UpdateStoryToolbarCurrentInfo();
                _ = PlayCurrentStoryVoiceFromUiAsync();
            }
        }

        /// <summary>
        /// 把左栏选中项拨到指定分区。**幂等**：已经是它就什么都不做 ——
        /// 不然每次 <see cref="ShowShellPage"/> 都会再触发一次 SelectionChanged，
        /// 白白把目标分区重新打开一遍。
        /// </summary>
        private void SelectShellNavigationItem(NavigationViewItem item)
        {
            if (ReferenceEquals(ShellNavigation.SelectedItem, item))
            {
                return;
            }

            _isChangingShellSelectionInternally = true;
            try
            {
                ShellNavigation.SelectedItem = item;
            }
            finally
            {
                _isChangingShellSelectionInternally = false;
            }
        }

        private static void PlayPageEntrance(FrameworkElement page)
        {
            if (page.Visibility != Visibility.Visible)
            {
                return;
            }

            page.Transitions = null;
            page.Resources["PageEntranceStoryboard"] = null;

            if (page.RenderTransform is not TranslateTransform transform)
            {
                transform = new TranslateTransform();
                page.RenderTransform = transform;
            }

            transform.X = PageEntranceOffsetX;
            transform.Y = 0;
            page.Opacity = 0;

            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            var slideAnimation = new DoubleAnimation
            {
                From = PageEntranceOffsetX,
                To = 0,
                Duration = PageEntranceDuration,
                EasingFunction = easing
            };
            Storyboard.SetTarget(slideAnimation, transform);
            Storyboard.SetTargetProperty(slideAnimation, nameof(TranslateTransform.X));

            var fadeAnimation = new DoubleAnimation
            {
                From = 0.82,
                To = 1,
                Duration = PageEntranceDuration,
                EasingFunction = easing
            };
            Storyboard.SetTarget(fadeAnimation, page);
            Storyboard.SetTargetProperty(fadeAnimation, nameof(UIElement.Opacity));

            var storyboard = new Storyboard();
            storyboard.Children.Add(slideAnimation);
            storyboard.Children.Add(fadeAnimation);
            storyboard.Completed += (_, _) =>
            {
                transform.X = 0;
                transform.Y = 0;
                page.Opacity = 1;
                page.Resources.Remove("PageEntranceStoryboard");
            };
            page.Resources["PageEntranceStoryboard"] = storyboard;
            storyboard.Begin();
        }

    }
}
