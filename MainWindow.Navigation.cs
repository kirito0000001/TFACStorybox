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
        private async void ShowProjectRootHelpButton_Click(object sender, RoutedEventArgs e)
        {
            await _dialogService.ShowContentAsync(new ContentDialogRequest(
                "整体项目位置说明",
                DialogContentFactory.CreateProjectRootHelpContent(),
                string.Empty,
                "关闭",
                DefaultButton: ContentDialogButton.Close,
                PrimarySound: DialogSoundIntent.None));
        }

        private async void ShowLogHelpButton_Click(object sender, RoutedEventArgs e)
        {
            await _dialogService.ShowContentAsync(new ContentDialogRequest(
                "辅助显示说明",
                DialogContentFactory.CreateLogHelpContent(),
                string.Empty,
                "关闭",
                DefaultButton: ContentDialogButton.Close,
                PrimarySound: DialogSoundIntent.None));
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
            ResetCreateProjectForm();
            _currentAssetLibrary = null;
            // 「回到项目列表」= 当前没有在做某个项目 → 左栏后半段锁上
            // （用户 2026-11-30 第二轮：点了返回、回到首页，下面的锁要回来）。
            //
            // 这跟"点分区1 不该丢选中项目"不冲突：分区1 现在**不再回列表**，
            // 而是直接显示当前项目的概览（ShowProjectOverviewPage）。
            // 只有真的点了「返回」才落到列表，那时锁上是正确的。
            // ⚠️ 不清 _currentProject：从列表再点分区1 还能直接回到这个项目。
            SetNavigationHasProject(false);
            WorkbenchPage.Visibility = Visibility.Visible;
            ProjectDetailPage.Visibility = Visibility.Collapsed;
            StoryEditorPage.Visibility = Visibility.Collapsed;
            AssetLibraryPage.Visibility = Visibility.Collapsed;
            AssetLibraryDetailPage.Visibility = Visibility.Collapsed;
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            ProjectTextToolPage.Visibility = Visibility.Collapsed;
            CreateProjectPage.Visibility = Visibility.Collapsed;
            CreateAssetLibraryPage.Visibility = Visibility.Collapsed;
            SyncPanel.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            if (!ReferenceEquals(ShellNavigation.SelectedItem, WorkbenchNavItem))
            {
                SelectShellNavigationItem(WorkbenchNavItem);
            }
            LoadProjects();
            RefreshWorkbenchUnrealSyncTip();
            PlayPageEntrance(WorkbenchPage);
        }

        private void ShowAssetLibraryPage()
        {
            // 离开素材库：上一轮没落地的"移动素材"不能带出去。
            _assetLibraryNavigationVersion++;
            CancelMoveBackgroundImage();
            // 从章节卡页切到素材页：章节卡模式必须清掉，
            // 否则素材页的「返回」会被误判成章节卡的返回（见 AssetBrowser_BackRequested）。
            _chapterBrowserMode = null;
            ClearRememberedAssetLibrarySession();
            ResetCreateAssetLibraryForm();
            _currentAssetLibrary = null;

            // 【项目自包含】素材就在项目里，没有"素材库列表"这一层了。
            // 直接进当前项目的素材分类卡；否则删掉老素材库目录后这里会是一片空白，
            // 而素材其实好好躺在 <项目>/Assets 下 —— 那是最容易让人以为"数据没了"的假象。
            if (_currentProject is not null &&
                Directory.Exists(WorkspacePathUtility.GetProjectAssetsFolderPath(_currentProject)))
            {
                ShowAssetLibraryDetailPage(
                    ProjectWorkspaceService.BuildSelfContainedAssetLibrary(_currentProject));

                // 恢复「素材分区上次停在哪个分类」（跟项目走，重启也在）。
                // 分类被删/改名时找不到就停在分类卡首页。
                var rememberedCategory = ReadProjectViewState().AssetCategoryKey;
                if (IsKnownAssetCategoryKey(rememberedCategory))
                {
                    RunAssetLibraryLoad(OpenAssetCategoryAsync(rememberedCategory!));
                }

                return;
            }

            WorkbenchPage.Visibility = Visibility.Collapsed;
            ProjectDetailPage.Visibility = Visibility.Collapsed;
            StoryEditorPage.Visibility = Visibility.Collapsed;
            AssetLibraryPage.Visibility = Visibility.Visible;
            AssetLibraryDetailPage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            ProjectTextToolPage.Visibility = Visibility.Collapsed;
            CreateProjectPage.Visibility = Visibility.Collapsed;
            CreateAssetLibraryPage.Visibility = Visibility.Collapsed;
            SyncPanel.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            if (!ReferenceEquals(ShellNavigation.SelectedItem, AssetLibraryNavItem))
            {
                SelectShellNavigationItem(AssetLibraryNavItem);
            }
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
            EnsureAssetLibraryCategoryFolders(assetLibrary);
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

            WorkbenchPage.Visibility = Visibility.Collapsed;
            ProjectDetailPage.Visibility = Visibility.Collapsed;
            StoryEditorPage.Visibility = Visibility.Collapsed;
            AssetLibraryPage.Visibility = Visibility.Collapsed;
            AssetLibraryDetailPage.Visibility = Visibility.Visible;
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            VideoDetailPage.Visibility = Visibility.Collapsed;
            FunctionDetailPage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            ProjectTextToolPage.Visibility = Visibility.Collapsed;
            CreateProjectPage.Visibility = Visibility.Collapsed;
            CreateAssetLibraryPage.Visibility = Visibility.Collapsed;
            SyncPanel.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            if (!ReferenceEquals(ShellNavigation.SelectedItem, AssetLibraryNavItem))
            {
                SelectShellNavigationItem(AssetLibraryNavItem);
            }
            // 旧背景网格的填充已退休（这里只铺分类卡，素材卡点进分类时才填）。
            // 这里原来调三次 RefreshAudioCardsAsync 填旧音频网格 —— 网格已删，且音频规范化
            // 现在由 RefreshAssetLibraryDetailSections 统一负责（同一打开路径上），所以整段去掉。
            // 打开素材库时不再刷新旧函数网格（同上：函数卡在点开函数分类时填）。
            // 打开素材库时不再刷新旧角色网格（同上）。
            // 打开素材库时不再刷新旧滤镜网格（浏览器由分类卡点击时填充）。
            ApplyAssetLibraryMetadataToUi(assetLibrary);
            if (!restoreSession)
            {
                // 占用统计不在打开页面时跑：Flyout 打开时才后台递归统计（见 AssetLibraryMetadataFlyout_Opened）。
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

        private void ShowCreateProjectPage()
        {
            LoadAssetLibraryOptions();
            WorkbenchPage.Visibility = Visibility.Collapsed;
            ProjectDetailPage.Visibility = Visibility.Collapsed;
            StoryEditorPage.Visibility = Visibility.Collapsed;
            AssetLibraryPage.Visibility = Visibility.Collapsed;
            AssetLibraryDetailPage.Visibility = Visibility.Collapsed;
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            ProjectTextToolPage.Visibility = Visibility.Collapsed;
            CreateProjectPage.Visibility = Visibility.Visible;
            CreateAssetLibraryPage.Visibility = Visibility.Collapsed;
            SyncPanel.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            PlayPageEntrance(CreateProjectPage);

            if (ProjectAssetLibraryComboBox.Items.Count == 0)
            {
                ShowCreateProjectError("还没有素材库，请先到“素材库”页面创建素材库。");
            }
        }

        private void ShowCreateAssetLibraryPage()
        {
            WorkbenchPage.Visibility = Visibility.Collapsed;
            ProjectDetailPage.Visibility = Visibility.Collapsed;
            StoryEditorPage.Visibility = Visibility.Collapsed;
            AssetLibraryPage.Visibility = Visibility.Collapsed;
            AssetLibraryDetailPage.Visibility = Visibility.Collapsed;
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            ProjectTextToolPage.Visibility = Visibility.Collapsed;
            CreateProjectPage.Visibility = Visibility.Collapsed;
            CreateAssetLibraryPage.Visibility = Visibility.Visible;
            SyncPanel.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            PlayPageEntrance(CreateAssetLibraryPage);
        }

        private void ShowUnrealSyncPage()
        {
            LoadUnrealSyncProjectOptions();
            ApplyUnrealSyncSettingsToUi();
            _currentAssetLibrary = null;
            WorkbenchPage.Visibility = Visibility.Collapsed;
            ProjectDetailPage.Visibility = Visibility.Collapsed;
            StoryEditorPage.Visibility = Visibility.Collapsed;
            AssetLibraryPage.Visibility = Visibility.Collapsed;
            AssetLibraryDetailPage.Visibility = Visibility.Collapsed;
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            ProjectTextToolPage.Visibility = Visibility.Collapsed;
            CreateProjectPage.Visibility = Visibility.Collapsed;
            CreateAssetLibraryPage.Visibility = Visibility.Collapsed;
            SyncPanel.Visibility = Visibility.Visible;
            SettingsPage.Visibility = Visibility.Collapsed;
            if (!ReferenceEquals(ShellNavigation.SelectedItem, UnrealSyncNavItem))
            {
                SelectShellNavigationItem(UnrealSyncNavItem);
            }

            RefreshUnrealSyncStatus();
            PlayPageEntrance(SyncPanel);
        }

        private void ShowSettingsPage()
        {
            _currentAssetLibrary = null;
            WorkbenchPage.Visibility = Visibility.Collapsed;
            ProjectDetailPage.Visibility = Visibility.Collapsed;
            StoryEditorPage.Visibility = Visibility.Collapsed;
            AssetLibraryPage.Visibility = Visibility.Collapsed;
            AssetLibraryDetailPage.Visibility = Visibility.Collapsed;
            CharacterDetailPage.Visibility = Visibility.Collapsed;
            BackgroundImageViewerPage.Visibility = Visibility.Collapsed;
            BgmDetailPage.Visibility = Visibility.Collapsed;
            ProjectTextToolPage.Visibility = Visibility.Collapsed;
            CreateProjectPage.Visibility = Visibility.Collapsed;
            CreateAssetLibraryPage.Visibility = Visibility.Collapsed;
            SyncPanel.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Visible;
            UpdateFFmpegStatusText();
            PlayPageEntrance(SettingsPage);
        }

        private void SelectShellNavigationItem(NavigationViewItem item)
        {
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

        /// <summary>
        /// 退场动画：**入场怎么进来的，就怎么退回去**（向左滑出 + 淡出），
        /// 动画结束才调 <paramref name="onCompleted"/>（通常是把页面收起）。
        ///
        /// 【为什么要有】入场有动画、退场直接消失，观感上像"点了一下就没了"，
        /// 用户 2026-11-30 报的就是这个。
        ///
        /// ⚠️ 收起动作**必须放在 Completed 里**：先 Collapsed 再 Begin，
        /// WinUI 不会为一个已隐藏的元素播动画，用户只会看到瞬间消失。
        /// </summary>
        private static void PlayPageExit(FrameworkElement page, Action? onCompleted)
        {
            if (page.Visibility != Visibility.Visible)
            {
                // 本来就不在屏幕上：没有可播的东西，直接收尾。
                onCompleted?.Invoke();
                return;
            }

            page.Transitions = null;
            page.Resources.Remove("PageExitStoryboard");

            if (page.RenderTransform is not TranslateTransform transform)
            {
                transform = new TranslateTransform();
                page.RenderTransform = transform;
            }

            transform.X = 0;
            transform.Y = 0;
            page.Opacity = 1;

            var easing = new CubicEase { EasingMode = EasingMode.EaseIn };

            var slideAnimation = new DoubleAnimation
            {
                To = PageEntranceOffsetX,
                Duration = PageEntranceDuration,
                EasingFunction = easing
            };
            Storyboard.SetTarget(slideAnimation, transform);
            Storyboard.SetTargetProperty(slideAnimation, nameof(TranslateTransform.X));

            var fadeAnimation = new DoubleAnimation
            {
                To = 0,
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
                // 复位：下次入场从干净状态开始，不然会带着上一次的位移/透明度。
                transform.X = 0;
                transform.Y = 0;
                page.Opacity = 1;
                page.Resources.Remove("PageExitStoryboard");
                onCompleted?.Invoke();
            };
            page.Resources["PageExitStoryboard"] = storyboard;
            storyboard.Begin();
        }

    }
}
