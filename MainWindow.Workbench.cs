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
using AxTools.UpdateKit;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private void LoadAllCards()
        {
            LoadAssetLibraries();
            LoadProjects();
        }

        private List<AssetLibraryInfo> GetAssetLibraries()
        {
            return _projectWorkspaceService.GetAssetLibraries(_projectRootPath);
        }

        private List<ProjectInfo> GetProjects()
        {
            return _projectWorkspaceService.GetProjects(_projectRootPath);
        }

        /// <summary>项目卡目标列数：用户 2026-11-30「普通分辨率下一行放下三个」。</summary>
        private const int ProjectCardColumns = 3;

        /// <summary>卡宽下限：窗口再窄也别把封面压成缩略图。</summary>
        private const double ProjectCardMinWidth = 260;

        /// <summary>卡宽上限：宽屏上别让一张卡拉满整行。</summary>
        private const double ProjectCardMaxWidth = 460;

        /// <summary>
        /// 换行余量：滚动条占位、取整误差、卡片自身 12 的右边距都会偷吃几像素。
        /// 不扣这一截时"刚好整除"会把第三张挤到下一行
        /// （背景图那边 2026-11-24 就踩过：算出来正好等于可用宽度，结果仍排少一列）。
        /// </summary>
        private const double ProjectGridWrapSlack = 32;

        /// <summary>项目封面的解码宽度：卡最多 460 宽，854 够清楚又不至于按原图解码。</summary>
        private const int ProjectThumbnailDecodePixelWidth = 854;

        /// <summary>项目名那一行的高度（含与封面之间的间距）。</summary>
        private const double ProjectCardCaptionHeight = 30;

        /// <summary>
        /// 勾选树导出服务。**懒建**：只有真的点导出才 new，平时不占资源。
        /// </summary>
        private PackageSelectionService? _currentProjectPackageService;

        /// <summary>项目包导入服务（同样懒建）。</summary>
        private ProjectPackageImportService? _projectImportService;

        /// <summary>上次排布用的卡宽，用来判断窗口尺寸变化是否需要重排。</summary>
        private double _projectCardWidthForLayout;

        private void LoadProjects()
        {
            ProjectsGridView.Items.Clear();

            var cardWidth = ComputeProjectCardWidth();
            _projectCardWidthForLayout = cardWidth;

            var projects = GetProjects();
            var query = ProjectSearchBox?.Text?.Trim();
            if (!string.IsNullOrEmpty(query))
            {
                projects = projects
                    .Where(project =>
                        project.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        project.Code.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            var sortMode = (ProjectSortBox?.SelectedItem as ComboBoxItem)?.Tag as string ?? "activity";
            if (string.Equals(sortMode, "name", StringComparison.OrdinalIgnoreCase))
            {
                projects = projects
                    .OrderBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(project => project.Code, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            else if (string.Equals(sortMode, "edited", StringComparison.OrdinalIgnoreCase))
            {
                projects = projects
                    .OrderByDescending(project => project.LastEditedAt)
                    .ThenBy(project => project.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }

            foreach (var project in projects)
            {
                ProjectsGridView.Items.Add(CreateProjectCard(project, cardWidth));
            }

            ProjectsGridView.Items.Add(CreateProjectAddCard(cardWidth));
        }

        private void ProjectSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            LoadProjects();
        }

        private void ProjectSortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            LoadProjects();
        }

        /// <summary>
        /// 项目卡的宽度：按项目列表当前的可用宽度排 3 列，再夹在 [260, 460]。
        ///
        /// 不写死尺寸的原因和背景图一样：不同分辨率/缩放（1080p@100%、2K@175%）
        /// 可用宽度差很多，写死一个值就会在某档分辨率上排成 2 列或 4 列。
        /// </summary>
        private double ComputeProjectCardWidth()
        {
            var available = ProjectsScrollViewer?.ActualWidth ?? 0;
            if (double.IsNaN(available) || available <= 0)
            {
                // 第一次填充时布局还没量出来：按常见宽度兜底，SizeChanged 会再重排一次。
                available = 1400;
            }

            var usable = available - ProjectGridWrapSlack;
            var width = Math.Floor(usable / ProjectCardColumns) - CardShell.CardGap;
            return Math.Clamp(width, ProjectCardMinWidth, ProjectCardMaxWidth);
        }

        /// <summary>
        /// 窗口宽度变了就重排项目卡。
        ///
        /// 只在宽度变化超过一个卡片间距时才重排 —— 每次像素级拖动都重建一遍卡片
        /// 会让缩略图反复解码，观感上就是"拖窗口卡顿"。
        /// </summary>
        private void ProjectsScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var width = ComputeProjectCardWidth();
            if (Math.Abs(width - _projectCardWidthForLayout) < CardShell.CardGap)
            {
                return;
            }

            _projectCardWidthForLayout = width;
            LoadProjects();
        }

        /// <summary>
        /// 一张项目卡：**新的卡片样式**（CardShell，和素材页同一套外观）+ 封面 + 只有项目名。
        ///
        /// 【用户 2026-11-30】「旧的卡片样式删除，用新的卡片样式，底下只显示项目名称」。
        /// 所以卡面上不再出现英文代号、素材库名、上次打开时间 ——
        /// 这些信息在右键菜单和项目详情里都有，挂在卡面上只会把卡撑乱。
        /// </summary>
        private Button CreateProjectCard(ProjectInfo project, double cardWidth)
        {
            // 封面 16:9：项目封面通常是横构图（截图/主视觉），竖着裁会把内容切掉。
            var imageHeight = Math.Round(cardWidth * 9d / 16d);
            var capture = new Image
            {
                Width = cardWidth - 16,
                Height = imageHeight,
                Stretch = Stretch.UniformToFill
            };

            if (string.IsNullOrWhiteSpace(project.ThumbnailPath))
            {
                // 没设封面：用默认图占位，别留一块空白。
                capture.Source = ThumbnailFactory.CreateDefaultBitmap();
            }
            else
            {
                _ = ThumbnailFactory.LoadThumbnailFromFileAsync(
                    capture,
                    project.ThumbnailPath,
                    ProjectThumbnailDecodePixelWidth);
            }

            var content = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Children =
                {
                    capture,
                    CreateCenteredCardTitle(project.Name)
                }
            };

            var cardHeight = imageHeight + ProjectCardCaptionHeight + 16;
            var card = CardShell.CreateCardShell(
                cardWidth,
                cardHeight,
                new Thickness(8),
                project,
                content);

            // 卡面只有项目名，所以悬停提示补上代号与上次打开时间（信息不至于无处可查）。
            var openedText = project.LastOpenedAt is { } opened
                ? $"上次打开 {opened:yyyy-MM-dd HH:mm}"
                : "尚未打开";
            ToolTipService.SetToolTip(
                card,
                $"{project.Name}{Environment.NewLine}{project.Code} · 上次修改 {project.LastEditedAt:yyyy-MM-dd HH:mm}{Environment.NewLine}{openedText}");

            card.Click += (_, _) =>
            {
                PlaySelectionSound();
                _projectWorkspaceService.TouchProjectLastOpenedAt(project);
                ShowProjectDetailPage(_projectWorkspaceService.ReadProjectInfo(project.Path));
                RequestDelayedRefresh();
                AppendLog(LogKind.User, $"打开项目：{project.Name}");
            };

            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("打开文件夹", (_, _) => OpenFolderInExplorer(project.Path)),
                GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteProjectAsync(project)));

            return card;
        }

        /// <summary>
        /// 「新建 / 导入项目」卡：和项目卡同尺寸的 CardShell 壳，居中一个大加号 + 标题。
        ///
        /// 【2026-12-09 用户改的流程】点一下不再进表单页：直接建一个空项目（名字用时间戳），
        /// 进详情页，再问「要不要从项目包导入内容」。旧的 <c>CreateProjectPage</c> 整个删掉。
        /// </summary>
        private Button CreateProjectAddCard(double cardWidth)
        {
            var imageHeight = Math.Round(cardWidth * 9d / 16d);
            var cardHeight = imageHeight + ProjectCardCaptionHeight + 16;

            var content = new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        // Segoe 图标字体的「加号」。
                        Glyph = "\uE710",
                        FontSize = 36,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = "新建/导入项目",
                        FontSize = 16,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextAlignment = TextAlignment.Center
                    }
                }
            };

            var card = CardShell.CreateCardShell(
                cardWidth,
                cardHeight,
                new Thickness(8),
                string.Empty,
                content);
            // CardButtonStyle 默认左对齐，加号卡要正中 —— 单独覆盖这一张。
            card.HorizontalContentAlignment = HorizontalAlignment.Center;
            card.VerticalContentAlignment = VerticalAlignment.Center;

            ToolTipService.SetToolTip(card, "建一个空项目（名字用时间戳），或从项目包导入内容");
            card.Click += async (_, _) =>
            {
                PlayPositiveSound();
                await CreateProjectFromAddCardAsync();
            };

            return card;
        }

        /// <summary>新建项目的默认代号（之后可在项目详情里改）。</summary>
        private const string DefaultNewProjectCode = "NEW";

        /// <summary>
        /// 「新建 / 导入项目」卡点下去：直接建一个空项目（时间戳命名）→ 进详情 → 问要不要导入。
        ///
        /// 【2026-12-09 用户】不要表单页了：点一下就先有项目，导入是可选项；
        /// 不导入就留在空项目里，自己改设置。
        /// </summary>
        private async Task CreateProjectFromAddCardAsync()
        {
            if (!EnsureProjectRootDirectory(_projectRootPath))
            {
                return;
            }

            var projectName = BuildTimestampProjectName();
            ProjectInfo project;
            try
            {
                project = _projectWorkspaceService.CreateProject(
                    _projectRootPath,
                    projectName,
                    DefaultNewProjectCode);
            }
            catch (IOException error)
            {
                ShowFloatingTip(InfoBarSeverity.Error, "新建项目失败", error.Message, error, "新建项目失败");
                return;
            }

            LoadProjects();
            ShowProjectDetailPage(project);
            RequestDelayedRefresh();
            AppendLog(LogKind.User, $"新建项目：{project.Name}");

            var wantImport = await _dialogService.ConfirmAsync(new DialogRequest(
                "新建项目",
                $"已创建「{project.Name}」。\n\n要现在从项目包导入内容吗？\n"
                + "· 选「导入」：打开选包窗口，把包里的内容并进这个新项目（导完会采用包里的项目名与代号）；\n"
                + "· 选「先不用」：留在空项目里，之后可以在详情页改设置或再导入。",
                "导入",
                "先不用"));
            if (!wantImport)
            {
                return;
            }

            await ImportProjectFromUiAsync(project, adoptManifestIdentity: true);
        }

        /// <summary>新项目的默认名字：时间戳，避免「未命名项目 2、3」这种事后认不出的名字。</summary>
        private string BuildTimestampProjectName()
        {
            var baseName = $"新项目_{DateTime.Now:yyyyMMdd_HHmmss}";
            var candidate = baseName;
            var index = 2;
            while (Directory.Exists(_projectWorkspaceService.BuildProjectFolderPath(_projectRootPath, candidate)))
            {
                candidate = $"{baseName}_{index}";
                index++;
            }

            return candidate;
        }

        /// <summary>
        /// 卡片标题（居中版）。
        ///
        /// <see cref="CardShell.CreateTitle"/> 只管字号/省略，不设对齐；
        /// 项目卡是「封面 + 名字」的竖排结构，名字居左会显得偏。
        /// </summary>
        private static TextBlock CreateCenteredCardTitle(string text)
        {
            var title = CardShell.CreateTitle(text, null, 14);
            title.TextAlignment = TextAlignment.Center;
            title.HorizontalAlignment = HorizontalAlignment.Stretch;
            return title;
        }

        // ---------------- 项目详情：大小统计 ----------------

        /// <summary>
        /// 一次大小统计的结果。
        /// </summary>
        /// <param name="AssetBytes">净素材：会进游戏的那部分。</param>
        /// <param name="TotalBytes">整个项目目录。</param>
        private sealed record ProjectSizeStats(long AssetBytes, long TotalBytes);

        /// <summary>
        /// 按项目路径缓存统计结果。
        ///
        /// 扫 6 G 目录要几秒，但同一个项目连着打开好几次是常态（返回列表再进来）。
        /// 缓存只活在本次运行里：素材变了下次启动会重算 —— 不做失效判断，
        /// 因为"什么时候变了"这件事没有便宜的答案，而重算一次也就几秒。
        /// </summary>
        private readonly Dictionary<string, ProjectSizeStats> _projectSizeCache =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>统计请求序号：切到别的项目后，旧请求回来不要覆盖新界面。</summary>
        private int _projectSizeStatsRequest;

        /// <summary>
        /// 开始统计（异步）。
        ///
        /// 【为什么必须异步】用户 2026-11-30：「每次打开详情页都要卡很久，我猜是在做大小统计」。
        /// 猜对了一半 —— 真正卡的是原来那句同步的 <c>LoadProjectTextPanels</c>（读全项目文本），
        /// 但大小统计同样是扫盘，一起丢后台。
        ///
        /// 【每次都重算，不靠缓存跳过】用户 2026-11-30 定的口径：
        /// 后台跑 + 弹一条轻提示，这样
        ///   · 详情页**秒开**；
        ///   · 数字**不会过期**（素材随时在变）；
        ///   · 不用额外做刷新按钮。
        /// 缓存只用来在重算期间先顶上旧值，避免每次进来都闪一下「统计中…」。
        /// </summary>
        private void StartProjectDetailSizeStats(ProjectInfo project)
        {
            // 有上次的结果就先顶上，界面立刻有数（可能略旧，马上会被后台结果覆盖）。
            if (_projectSizeCache.TryGetValue(project.Path, out var cached))
            {
                ApplyProjectSizeStats(cached);
            }
            else
            {
                ProjectDetailAssetSizeRow.Value = "统计中…";
                ProjectDetailTotalSizeRow.Value = "统计中…";
            }

            ShowFloatingTip(
                InfoBarSeverity.Informational,
                "正在后台刷新数据",
                "大小统计完成后会自动更新。");

            var request = ++_projectSizeStatsRequest;
            _ = LoadProjectSizeStatsAsync(project, request);
        }

        private async Task LoadProjectSizeStatsAsync(ProjectInfo project, int request)
        {
            ProjectSizeStats stats;
            try
            {
                stats = await Task.Run(() =>
                {
                    var assetBytes = MeasureProjectAssetBytes(project);
                    var totalBytes = FileSystemUtility.CountDirectoryBytes(project.Path);
                    return new ProjectSizeStats(assetBytes, totalBytes);
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (request == _projectSizeStatsRequest)
                {
                    ProjectDetailAssetSizeRow.Value = "统计失败";
                    ProjectDetailTotalSizeRow.Value = "统计失败";
                }

                AppendLog(LogKind.Warning, "统计项目大小失败。", error);
                return;
            }

            // 已经切到别的项目 / 关掉了详情：这次结果作废，别覆盖新界面。
            if (request != _projectSizeStatsRequest)
            {
                return;
            }

            _projectSizeCache[project.Path] = stats;
            ApplyProjectSizeStats(stats);
        }

        private void ApplyProjectSizeStats(ProjectSizeStats stats)
        {
            ProjectDetailAssetSizeRow.Value = FileSystemUtility.FormatFileSize(stats.AssetBytes);
            ProjectDetailTotalSizeRow.Value = FileSystemUtility.FormatFileSize(stats.TotalBytes);
        }

        /// <summary>
        /// 净素材大小 = <c>Assets/</c> 下除「源文件」以外的分类 + <c>Voice/</c>，
        /// **再刨掉图集缓存与孤儿数据**（2026-12-09）。
        ///
        /// 【口径】
        ///   · <c>Assets/源文件</c> 不算（PSD 等原始件不进游戏）；
        ///   · <c>Derived/</c> 不算（可丢弃的派生数据）；
        ///   · <c>Tools/</c> 不算（工具箱自己的账）；
        ///   · 图集缓存（立绘/&lt;角色&gt;/tool）与分类里认不出来的孤儿文件不算 ——
        ///     它们在导出树里是单独两项、默认不勾，净素材要跟导出勾选对得上；
        ///   · <c>Voice/</c> 算（配音是真正进游戏的素材，只是它不在 Assets 下）。
        /// </summary>
        private static long MeasureProjectAssetBytes(ProjectInfo project)
        {
            long total = 0;
            var assetsRoot = WorkspacePathUtility.GetProjectAssetsFolderPath(project);
            var sourceRoot = WorkspacePathUtility.GetProjectSourceFileFolderPath(project);

            if (Directory.Exists(assetsRoot))
            {
                var extra = AssetExtraDataService.Scan(project);
                var excludedFullPaths = extra.AtlasCachePaths
                    .Concat(extra.OrphanFiles)
                    .Select(relativePath => Path.GetFullPath(Path.Combine(
                        project.Path,
                        relativePath.Replace('/', Path.DirectorySeparatorChar))))
                    .ToList();

                foreach (var categoryFolder in Directory.EnumerateDirectories(assetsRoot))
                {
                    if (FileSystemUtility.PathsEqual(categoryFolder, sourceRoot))
                    {
                        continue;
                    }

                    foreach (var file in Directory.EnumerateFiles(categoryFolder, "*", SearchOption.AllDirectories))
                    {
                        if (IsUnderAnyFullPath(file, excludedFullPaths))
                        {
                            continue;
                        }

                        try
                        {
                            total += new FileInfo(file).Length;
                        }
                        catch (IOException)
                        {
                            // 被占用/刚好删掉：跳过，不为一个文件让整次统计失败。
                        }
                    }
                }

                // Assets 根下直接放的文件（正常不会有，但别漏算）。
                foreach (var file in Directory.EnumerateFiles(assetsRoot))
                {
                    try
                    {
                        total += new FileInfo(file).Length;
                    }
                    catch (IOException)
                    {
                        // 同上。
                    }
                }
            }

            var voiceRoot = WorkspacePathUtility.GetProjectVoiceFolderPath(project);
            if (Directory.Exists(voiceRoot))
            {
                total += FileSystemUtility.CountDirectoryBytes(voiceRoot);
            }

            return total;
        }

        /// <summary>文件是不是等于某个排除文件、或落在某个排除目录下。</summary>
        private static bool IsUnderAnyFullPath(string filePath, IReadOnlyList<string> excludedFullPaths)
        {
            if (excludedFullPaths.Count == 0)
            {
                return false;
            }

            var candidate = Path.GetFullPath(filePath);
            foreach (var excluded in excludedFullPaths)
            {
                if (string.Equals(excluded, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var directoryPrefix = excluded.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (candidate.StartsWith(directoryPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 关掉详情 / 切项目时把未完成的统计作废。
        /// 不改这个序号的话，旧请求回来会把新项目的数字盖上去。
        /// </summary>
        private void CancelProjectDetailSizeStats()
        {
            _projectSizeStatsRequest++;
        }

        private void LoadAssetLibraries()
        {
            AssetLibrariesGridView.Items.Clear();

            foreach (var assetLibrary in GetAssetLibraries())
            {
                AssetLibrariesGridView.Items.Add(CreateAssetLibraryCard(assetLibrary));
            }

            AssetLibrariesGridView.Items.Add(CreateAddCard("新建素材库", "创建素材合集", AddAssetLibraryCard_Tapped));
        }

        private GridViewItem CreateAssetLibraryCard(AssetLibraryInfo assetLibrary)
        {
            return DashboardCardFactory.CreateInfoCard(
                assetLibrary,
                assetLibrary.ThumbnailPath,
                assetLibrary.Name,
                "素材合集",
                $"上次编辑时间 {assetLibrary.LastEditedAt:yyyy-MM-dd HH:mm}",
                AssetLibraryCard_Tapped,
                GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameAssetLibraryAsync(assetLibrary)),
                GridViewItemFactory.CreateMenuItem("打开文件夹", (_, _) => OpenFolderInExplorer(assetLibrary.Path)),
                GridViewItemFactory.CreateMenuItem("备份", async (_, _) => await BackupAssetLibraryFromUiAsync(assetLibrary)),
                GridViewItemFactory.CreateMenuItem("还原", async (_, _) => await RestoreAssetLibraryFromUiAsync(assetLibrary)),
                GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteAssetLibraryAsync(assetLibrary))));
        }

        private void OpenFolderInExplorer(string folderPath)
        {
            if (!Directory.Exists(folderPath))
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = folderPath,
                UseShellExecute = true
            });
        }

                /// <summary>
        /// 导出项目（2026-12-08 起是整页）。
        ///
        /// 这里只负责进页面：勾选树、体积统计、加密与导出都在
        /// <see cref="ShowProjectPackagePage"/>（MainWindow.PackageExport.cs）里。
        /// 弹窗版已经退役（用户：不做弹窗，详情页里一整个页面）。
        /// </summary>
        private async Task ExportProjectWithSelectionAsync(ProjectInfo project)
        {
            ShowProjectPackagePage(project);
            await Task.CompletedTask;
        }

        /// <summary>导出项目（勾选树版）。</summary>
        private async void ProjectDetailExportRow_Click(object sender, RoutedEventArgs e)
        {
            if (_currentProject is null)
            {
                return;
            }

            PlaySelectionSound();
            await ExportProjectWithSelectionAsync(_currentProject);
        }

        /// <summary>
        /// 导入项目（识别 → 勾选 → 替换/合并）。
        ///
        /// 【2026-12-09】可选入参给「新建/导入项目」那条路用：
        /// targetOverride 指定目标项目（不再按清单名字找），adoptManifestIdentity 导完采用包里的名字与代号。
        /// 详情页「导入项目」不传，行为不变：同名项目就地导入，不新建；替换 = 按包镜像，要保留就走合并。
        /// </summary>
        private async Task ImportProjectFromUiAsync(
            ProjectInfo? targetOverride = null,
            bool adoptManifestIdentity = false)
        {
            _projectImportService ??= new ProjectPackageImportService();
            var service = _projectImportService;

            // ---- 1. 选包 ----
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".zip");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var packageFile = await picker.PickSingleFileAsync();
            if (packageFile is null || string.IsNullOrWhiteSpace(packageFile.Path))
            {
                return;
            }

            // ---- 1.5 加密包：先要密钥，解密到临时目录再走原流程 ----
            //
            // 老包（明文 zip）不走这里 —— 前 8 字节不是魔数就直接过，
            // 所以这条改动对现有的包完全透明。
            var sourcePath = packageFile.Path;
            string? plainTempPath = null;
            try
            {
                if (ExportEncryption.IsEncryptedPackage(sourcePath))
                {
                    var header = ExportEncryption.TryReadHeader(sourcePath);
                    if (header is null)
                    {
                        ShowFloatingTip(InfoBarSeverity.Error, "读不了加密包头部", "文件可能损坏。");
                        return;
                    }

                    var key = await PromptForExportKeyAsync(header, Path.GetFileName(sourcePath));
                    if (key is null)
                    {
                        return;
                    }

                    plainTempPath = await DecryptPackageToTempAsync(sourcePath, key);
                }

                var workingPath = plainTempPath ?? sourcePath;

                // ---- 2. 识别 ----
                ProjectPackageInspection inspection;
                try
                {
                    inspection = await Task.Run(() => service.Inspect(workingPath));
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    ShowFloatingTip(InfoBarSeverity.Error, "读不了这个包", error.Message, error, "导入项目：读取包失败");
                    return;
                }

                if (inspection.Tree.DisplayNodes.Count == 0)
                {
                    ShowFloatingTip(InfoBarSeverity.Warning, "这个包里没有内容", Path.GetFileName(sourcePath));
                    return;
                }

                if (!inspection.LooksLikeProjectPackage)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "这不是项目包",
                        "包里没有项目清单，也没有 Tools/project.meta.json。");
                    return;
                }

                await RunProjectImportAsync(service, workingPath, sourcePath, inspection, targetOverride, adoptManifestIdentity);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                ShowFloatingTip(InfoBarSeverity.Error, "导入项目失败", error.Message, error, "导入项目失败");
            }
            finally
            {
                // 明文临时包用完立刻删 —— 留着等于没加密。
                TryDeletePlainTemp(plainTempPath);
            }
        }

        /// <summary>
        /// 导入的「勾选 → 替换/合并 → 执行」这一段。
        /// 从 <see cref="ImportProjectFromUiAsync"/> 拆出来，是因为加密包要先解密
        /// 拿到 <paramref name="workingPath"/>，两条路的后续完全一样。
        /// </summary>
        private async Task RunProjectImportAsync(
            ProjectPackageImportService service,
            string workingPath,
            string sourcePath,
            ProjectPackageInspection inspection,
            ProjectInfo? targetOverride = null,
            bool adoptManifestIdentity = false)
        {
            // ---- 3. 找同名项目（普通入口）；新建那条路直接指定目标 ----
            var manifest = inspection.Manifest;
            var targetProject = targetOverride ?? (manifest is null
                ? _currentProject
                : GetProjects().FirstOrDefault(project =>
                    string.Equals(project.FolderName, manifest.FolderName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(project.Name, manifest.Name, StringComparison.OrdinalIgnoreCase)));

            if (targetProject is null)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "找不到对应项目",
                    manifest is null
                        ? "这个包没有清单，请先打开要导入的项目，再从这里导入。"
                        : $"工作区里没有名为「{manifest.Name}」的项目。导入是就地合并/替换，不会新建项目。");
                return;
            }

            // ---- 4. 勾选 + 替换/合并（按包内条目建的树）----
            var importContent = ProjectImportView.Build(inspection, targetProject.Name);
            var confirmed = await Controls.ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"导入项目：{Path.GetFileName(sourcePath)}",
                importContent.Content,
                "开始导入",
                "取消");
            if (!confirmed)
            {
                return;
            }

            var selection = importContent.Selection;
            if (selection.CheckedKeys().Count == 0)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有勾选内容", "至少勾一项才能导入。");
                return;
            }

            var replaceMode = importContent.ReplaceMode;

            // ---- 5. 替换模式再确认一次（它会删文件）----
            if (replaceMode)
            {
                // 把「会删多少个」算出来：只有一句"会被删除"没人有概念，
                // 合作场景下对方发回来的常常只有几个文件的增量包，
                // 这时替换会清掉本地几乎所有内容 —— 数字必须摆出来。
                var deleteCount = 0;
                try
                {
                    var scopeRoots = selection.ExpandPaths();
                    deleteCount = await Task.Run(() => service.CountFilesThatReplaceWouldDelete(
                        targetProject.Path,
                        scopeRoots,
                        inspection.PackageRelativePaths));
                }
                catch (Exception error)
                {
                    // 预演失败不该挡住导入本身，只是少了那个数字。
                    AppendLog(LogKind.Warning, "统计替换将删除的文件数失败。", error);
                }

                var packageFileCount = inspection.PackageRelativePaths.Count;

                var detail = deleteCount > 0
                    ? $"· 包里没有的文件**会被删除**：按当前勾选范围，这次会删掉 {deleteCount} 个文件。\n"
                    : "· 按当前勾选范围，没有会被删掉的文件。\n";

                var warning = deleteCount >= Math.Max(20, packageFileCount * 3)
                    ? "\n⚠ 这个包很小，替换会大范围清理本地内容。\n"
                        + "如果你只是想用对方的改动覆盖同名文件，请改用「合并」。\n\n"
                    : "\n";

                var confirmReplace = await _dialogService.ConfirmAsync(new DialogRequest(
                    "确认替换",
                    $"将把「{targetProject.Name}」勾选范围内改成包里的内容：\n"
                    + "· 同名文件会被包里的覆盖；\n"
                    + detail
                    + "· 删除放在所有内容都写完并校验通过之后才做，中途中断不会丢数据。\n"
                    + warning
                    + "只想覆盖、不想删任何东西的话请改用「合并」。确定替换吗？",
                    "替换",
                    "取消"));
                if (!confirmReplace)
                {
                    return;
                }
            }

            // ---- 6. 执行 ----
            ShowGlobalProgress(replaceMode ? "正在替换项目" : "正在合并项目", targetProject.Name);
            try
            {
                var progress = new Progress<ProjectPackageImportProgress>(update =>
                    UpdateGlobalProgress(update.Message, update.Percent, update.Detail));
                var importResult = await service.ImportAsync(
                    workingPath,
                    targetProject.Path,
                    selection,
                    inspection.RootPrefix,
                    replaceMode,
                    progress,
                    GetGlobalProgressCancellationToken());

                CompleteGlobalProgress("导入完成", importResult.Summary);
                HideGlobalProgress();

                // 数据变了：重读项目、刷新列表与详情。
                var refreshed = _projectWorkspaceService.ReadProjectInfo(targetProject.Path);
                LoadProjects();
                if (_currentProject is not null &&
                    string.Equals(_currentProject.Path, refreshed.Path, StringComparison.OrdinalIgnoreCase))
                {
                    _projectSizeCache.Remove(refreshed.Path);
                    ShowProjectDetailPage(refreshed);
                }

                // 新建项目那条路：导完采用包里的项目名与代号（文件夹跟着改名）。
                if (adoptManifestIdentity && manifest is not null && !string.IsNullOrWhiteSpace(manifest.Name))
                {
                    try
                    {
                        var adoptedCode = string.IsNullOrWhiteSpace(manifest.Code) ? refreshed.Code : manifest.Code;
                        var adopted = _projectWorkspaceService.UpdateProjectInfo(
                            _projectRootPath,
                            refreshed,
                            manifest.Name,
                            adoptedCode);
                        LoadProjects();
                        if (_currentProject is not null &&
                            string.Equals(_currentProject.Path, refreshed.Path, StringComparison.OrdinalIgnoreCase))
                        {
                            _projectSizeCache.Remove(refreshed.Path);
                            _currentProject = adopted;
                            ShowProjectDetailPage(adopted);
                        }

                        refreshed = adopted;
                        AppendLog(LogKind.User, $"导入后采用包里的项目名：{adopted.Name}（{adopted.Code}）");
                    }
                    catch (IOException error)
                    {
                        // 改名失败不影响已经导进来的内容。
                        ShowFloatingTip(
                            InfoBarSeverity.Warning,
                            "没改成包里的项目名",
                            error.Message,
                            error,
                            "导入后改名失败");
                    }
                }

                AppendLog(LogKind.User, $"导入项目：{Path.GetFileName(sourcePath)} → {refreshed.Name}（{importResult.Summary}）");

                // 【为什么要弹窗】进度面板收尾后一秒就消失，用户回头只看到页面
                // 变了一下，分不清「导入成功但内容一样」和「根本没生效」
                //（2026-12-11 用户：「导入完成之后也没有任何的弹窗提示，我都不清楚到底有没有更改」）。
                // 这里把真实数字摆出来：写了几份、几份没变、删了几份。
                await _dialogService.ShowAsync(new DialogRequest(
                    "导入完成",
                    $"「{refreshed.Name}」\n\n"
                        + $"新增 {importResult.AddedFiles} 个文件\n"
                        + $"更新 {importResult.UpdatedFiles} 个文件\n"
                        + $"内容相同、跳过 {importResult.UnchangedFiles} 个"
                        + (importResult.WasReplaceMode
                            ? $"\n删除（包里没有的）{importResult.DeletedFiles} 个"
                            : string.Empty)
                        + (importResult.WrittenFiles == 0 && importResult.DeletedFiles == 0
                            ? "\n\n这个项目和包里的内容完全一致，没有任何改动。"
                            : string.Empty),
                    "好",
                    "关闭"));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                CompleteGlobalProgress("导入失败", error.Message);
                ShowFloatingTip(InfoBarSeverity.Error, "导入项目失败", error.Message, error, "导入项目失败");
            }
        }

        /// <summary>导入项目。</summary>
        private async void ProjectDetailImportRow_Click(object sender, RoutedEventArgs e)
        {
            PlaySelectionSound();
            await ImportProjectFromUiAsync();
        }

        /// <summary>
        /// 删除当前项目（详情页「操作」里的危险行）。
        ///
        /// 【删完必须退回列表】详情页指向的文件夹已经被删了，留在这一页没有意义：
        /// 大小统计、更换头图、导出全都会对着一个不存在的路径干活。
        /// </summary>
        private async void ProjectDetailDeleteRow_Click(object sender, RoutedEventArgs e)
        {
            if (_currentProject is null)
            {
                return;
            }

            var project = _currentProject;
            PlayNegativeSound();

            // 确认 + 删除 + 刷新列表，都走项目卡右键「删除」那条既有实现。
            await DeleteProjectAsync(project);

            // 删成功了才退（用户取消的话文件夹还在）。
            if (Directory.Exists(project.Path))
            {
                return;
            }

            _currentProject = null;
            ForgetLastOpenedProject();
            CloseProjectOverviewOverlay();
        }

        private async Task BackupAssetLibraryFromUiAsync(AssetLibraryInfo assetLibrary)
        {
            try
            {
                var note = await ShowBackupNoteDialogAsync("备份素材库", assetLibrary.Name);
                if (note is null)
                {
                    return;
                }

                var backup = await ShowFolderBackupProgressDialogAsync(
                    "正在备份素材库",
                    assetLibrary.Name,
                    progress => Task.Run(() => _folderBackupService.CreateBackup(assetLibrary.Path, AssetLibraryBackupsFolderName, assetLibrary.FolderName, note, progress, GetGlobalProgressCancellationToken())));
                LoadAssetLibraries();
                LoadProjects();
                RequestDelayedRefresh();
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "素材库已备份",
                    backup.DisplayName,
                    logMessage: $"备份素材库：{assetLibrary.Name} -> {backup.Path}");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "素材库备份失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "备份素材库失败。");
            }
        }

        private async Task RestoreAssetLibraryFromUiAsync(AssetLibraryInfo assetLibrary)
        {
            try
            {
                var backups = _folderBackupService.GetBackups(assetLibrary.Path, AssetLibraryBackupsFolderName);
                if (backups.Count == 0)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "没有素材库备份",
                        assetLibrary.Name,
                        logMessage: $"素材库没有可还原的备份：{assetLibrary.Name}");
                    return;
                }

                var selectedBackup = await ShowFolderRestoreDialogAsync("还原素材库", assetLibrary.Name, backups);
                if (selectedBackup is null)
                {
                    return;
                }

                ShowGlobalProgress("还原素材库", assetLibrary.Name);
                UpdateGlobalProgress("正在还原素材库备份...", 15, selectedBackup.DisplayName);
                await Task.Run(() => _folderBackupService.Restore(assetLibrary.Path, AssetLibraryBackupsFolderName, selectedBackup));
                CompleteGlobalProgress("素材库还原完成", selectedBackup.DisplayName);
                await HideGlobalProgressAfterDelayAsync();
                LoadAssetLibraries();
                LoadProjects();
                RequestDelayedRefresh();
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "素材库已还原",
                    selectedBackup.DisplayName,
                    logMessage: $"还原素材库：{assetLibrary.Name} <- {selectedBackup.Path}");
            }
            catch (Exception ex)
            {
                CompleteGlobalProgress("素材库还原失败", ex.Message);
                await HideGlobalProgressAfterDelayAsync();
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "素材库还原失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "还原素材库失败。");
            }
        }

        private GridViewItem CreateAddCard(string title, string subtitle, TappedEventHandler tappedHandler)
        {
            return DashboardCardFactory.CreateAddCard(title, subtitle, tappedHandler);
        }

        private async Task LoadStoryPreviewImageAsync(
            Image image,
            string imagePath,
            int decodePixelWidth,
            CancellationToken cancellationToken = default)
        {
            var hotPath = Stopwatch.StartNew();
            var joinedExistingLoad = false;
            try
            {
                var loaded = await GetCachedStoryPreviewImageAsync(imagePath, decodePixelWidth, cancellationToken);
                joinedExistingLoad = loaded.JoinedExistingLoad;
                cancellationToken.ThrowIfCancellationRequested();
                image.Source = loaded.Bitmap;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                image.Source = ThumbnailFactory.CreateDefaultBitmap();
            }
            finally
            {
                // 同图并发时只有起头的那位真的在解码（实际耗时由加载任务记）；
                // 后来的是"等已有解码"，单独记一行，免得看起来像同一张图被反复解了。
                if (joinedExistingLoad)
                {
                    LogStoryHotPath($"预览等待 {System.IO.Path.GetFileName(imagePath)}", hotPath);
                }
            }
        }

        /// <summary>
        /// 缓存键：路径 + 解码宽度 + 源文件大小 / 最后写入时间。
        ///
        /// 必须带宽度：背景按 1080 解、立绘按 1280 解，同一个字典里混着存，
        /// 不带宽度就会出现"先要 1080、后要 1280，拿到的是那张 1080 的"。
        /// 带文件元数据是为了让内存缓存在跨章保留时能自己识别"同一个路径的图被换了"。
        /// </summary>
        private static string GetStoryPreviewImageCacheKey(string imagePath, int decodePixelWidth)
        {
            try
            {
                var info = new FileInfo(imagePath);
                if (info.Exists)
                {
                    return $"{imagePath}|{decodePixelWidth}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
                }
            }
            catch (Exception)
            {
                // 图片不存在 / 路径读不到时沿用旧 key，让真正的加载路径照旧报错。
            }

            return $"{imagePath}|{decodePixelWidth}";
        }

        private async Task<(BitmapImage Bitmap, bool JoinedExistingLoad)> GetCachedStoryPreviewImageAsync(
            string imagePath,
            int decodePixelWidth,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = GetStoryPreviewImageCacheKey(imagePath, decodePixelWidth);
            if (_storyPreviewImageCache.TryGetValue(cacheKey, out var cached))
            {
                return (cached, false);
            }

            if (_storyPreviewImageLoadTasks.TryGetValue(cacheKey, out var pending))
            {
                var joined = await pending;
                cancellationToken.ThrowIfCancellationRequested();
                return (joined, true);
            }

            var loadTask = LoadAndCacheStoryPreviewImageAsync(imagePath, decodePixelWidth, cacheKey);
            _storyPreviewImageLoadTasks[cacheKey] = loadTask;
            var bitmap = await loadTask;
            cancellationToken.ThrowIfCancellationRequested();
            return (bitmap, false);
        }

        private async Task<BitmapImage> LoadAndCacheStoryPreviewImageAsync(
            string imagePath,
            int decodePixelWidth,
            string cacheKey)
        {
            var hotPath = Stopwatch.StartNew();
            var loadedFromDiskCache = false;
            var cacheFolderPath = _currentProject is null
                ? null
                : GetProjectDerivedStoryPreviewFolderPath(_currentProject);
            StoryPreviewDiskCache.NotifyPreviewLoadStarted();
            try
            {
                BitmapImage? bitmap = null;
                var diskCachePath = cacheFolderPath is null
                    ? null
                    : StoryPreviewDiskCache.TryGetExistingCachePath(
                        cacheFolderPath,
                        imagePath,
                        decodePixelWidth);
                if (diskCachePath is not null)
                {
                    bitmap = await TryLoadStoryPreviewImageFromDiskCacheAsync(diskCachePath, decodePixelWidth);
                    if (bitmap is not null)
                    {
                        loadedFromDiskCache = true;
                    }
                    else
                    {
                        // 缓存坏了就删掉，下一次回退到源图重新写一份。
                        try
                        {
                            File.Delete(diskCachePath);
                        }
                        catch
                        {
                        }
                    }
                }

                if (bitmap is null)
                {
                    var file = await StorageFile.GetFileFromPathAsync(imagePath);
                    using var stream = await file.OpenReadAsync();
                    bitmap = new BitmapImage
                    {
                        DecodePixelWidth = decodePixelWidth
                    };
                    await bitmap.SetSourceAsync(stream);
                    // 缓存写入放到后台串行队列：当前预览先显示，不要为了写缓存多等一轮编码。
                    if (cacheFolderPath is not null)
                    {
                        StoryPreviewDiskCache.QueueCreate(cacheFolderPath, imagePath, decodePixelWidth);
                    }
                }

                while (_storyPreviewImageCache.Count >= MaxStoryPreviewImageCacheCount &&
                       _storyPreviewImageCacheOrder.TryDequeue(out var oldestPath))
                {
                    _storyPreviewImageCache.Remove(oldestPath);
                }

                _storyPreviewImageCache[cacheKey] = bitmap;
                _storyPreviewImageCacheOrder.Enqueue(cacheKey);
                return bitmap;
            }
            finally
            {
                // 起的任务结束后再把占位摘掉，后续请求才能接手新一轮加载。
                _storyPreviewImageLoadTasks.Remove(cacheKey);
                StoryPreviewDiskCache.NotifyPreviewLoadFinished();
                // 实测（2026-11-24 日志）：单张首次解码 60–425 ms，冷启动的背景能到 1.8 s ——
                // 是这套预览里**单价最贵**的一步，实际解码只在这里记一次。
                // 磁盘缓存命中单独记一行（即使不到 50 ms），方便看缓存有没有真的在起作用。
                LogStoryHotPath(
                    $"{(loadedFromDiskCache ? "预览盘命中" : "解码")} {System.IO.Path.GetFileName(imagePath)}",
                    hotPath,
                    loadedFromDiskCache ? 0 : StoryHotPathLogThresholdMs);
            }
        }

        private static async Task<BitmapImage?> TryLoadStoryPreviewImageFromDiskCacheAsync(
            string cachePath,
            int decodePixelWidth)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(cachePath);
                using var stream = await file.OpenReadAsync();
                var bitmap = new BitmapImage
                {
                    DecodePixelWidth = decodePixelWidth
                };
                await bitmap.SetSourceAsync(stream);
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private void AddAssetLibraryCard_Tapped(object sender, TappedRoutedEventArgs e)
        {
            PlayPositiveSound();
            ShowCreateAssetLibraryPage();
            AppendLog(LogKind.User, "打开创建素材库页面。");
            e.Handled = true;
        }

        private void AssetLibraryCard_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (sender is GridViewItem { Tag: AssetLibraryInfo assetLibrary })
            {
                PlaySelectionSound();
                TouchAssetLibraryLastEditedAt(assetLibrary);
                ShowAssetLibraryDetailPage(assetLibrary);
                AppendLog(LogKind.User, $"打开素材库：{assetLibrary.Name}");
                e.Handled = true;
            }
        }

        private void ShowProjectDetailPage(ProjectInfo project)
        {
            _workbenchReturnPage = WorkbenchReturnPage.ProjectDetail;
            StopStoryEditorAudio();
            _currentProject = project;

            // 源文件「自动归档」→「规整前原件」的目录改名（2026-12-08）。幂等，没有旧目录就是空操作。
            SourceArchiveMigrationService.EnsureRenamed(project);

            // 有了项目：左栏后半段（素材/剧情/语音/本地化/同步）解锁。
            SetNavigationHasProject(true);
            // 记住「我在做哪个项目」：重启后直接回到这里，不用重新点。
            RememberLastOpenedProject(project);
            // 换项目 = 浏览位置缓存作废，避免读到上一个项目的位置。
            _projectViewStateService.Invalidate();
            Directory.CreateDirectory(GetChaptersFolderPath(project));

            // ---- 信息栏（先填现成字段；自动完成度与大小统计都丢后台）----
            // 用户 2026-11-30 定的顺序：英文代号 → 中文代号 → 上次修改时间 →
            // 完成度 / 当前状态（自动估算后台刷新）→ 项目介绍 / 制作人员 / 平台 →
            // 净素材大小 / 总大小（异步）。
            ProjectDetailCodeRow.Value = project.Code;
            ProjectDetailNameRow.Value = project.Name;
            ProjectDetailLastEditedRow.Value = project.LastEditedAt.ToString("yyyy-MM-dd HH:mm");
            // 完成度 / 当前状态：先按已存设置填（有缓存就用缓存），自动估算由后台补上。
            // 口径与弹窗在 MainWindow.ProjectCompletion.cs。
            StartProjectDetailCompletionStats(project);
            // 项目介绍：一句话简介或已填分类数；点行弹编辑框，自动保存到 project.intro.json。
            UpdateProjectDetailIntroRow(project);
            // 制作人员：主创或已填分类数；点行弹编辑框，自动保存到 project.credits.json。
            UpdateProjectDetailCreditsRow(project);
            // 平台：Windows / PlayStation 5 …；点行弹编辑框，勾选即写回 project.meta.json。
            UpdateProjectDetailPlatformRow(project);
            // 发行信息：类型 / 标签、时长、语言、上线日期、分级、售价、链接、系统需求；
            // 读 Tools/project.release.json，逐行点开编辑，自动保存。
            UpdateProjectDetailReleaseRows(project);
            ShowProjectDataLoadWarnings(project);

            // ---- 封面 ----
            if (string.IsNullOrWhiteSpace(project.ThumbnailPath))
            {
                ProjectDetailCoverImage.Source = ThumbnailFactory.CreateDefaultBitmap();
            }
            else
            {
                _ = ThumbnailFactory.LoadThumbnailFromFileAsync(
                    ProjectDetailCoverImage,
                    project.ThumbnailPath);
            }

            // ---- 大小：后台刷新 ----
            // ⚠️ 这里**绝不能同步扫盘**：原来打开详情就同步读全项目文本 + 统计字数，
            // 6 G 的工程要卡好几秒（用户 2026-11-30 报的"每次打开详情页都要卡很久"）。
            // 现在把大小整体丢后台：详情页秒开，算完自动回填，还顺带弹一条轻提示。
            StartProjectDetailSizeStats(project);

            // ---- 页面可见性 ----
            // 用户 2026-11-30：详情页从「覆盖层」改成**整页**，和剧情/文本工具/设置一致：
            // 显示详情就把项目列表收起来，返回时反过来。
            // 收哪些页归 ShowShellPage 管（清单只有 MainWindow.PageShell.cs 那一份）。
            ShowShellPage(ProjectDetailPage, WorkbenchNavItem);
            PlayPageEntrance(ProjectDetailPage);
            // 顶栏删了：焦点落在封面上（它就是返回按钮），键盘操作不至于没落点。
            ProjectDetailCoverSurface.Focus(FocusState.Programmatic);
        }

        // CreateProjectDetailInfoText 已删（2026-11-30）：
        // 详情页原来把「名字 / 代号 / 素材库 / 上次打开 / 字数」拼成一行长文本，
        // 现在换成右栏的 SettingRowButton 逐行显示，那一行拼接法没有用处了。

        /// <summary>
        /// 左栏大版图 = 返回按钮（用户 2026-11-30：去掉旧版顶栏，图本身就是返回）。
        /// </summary>
        private void ProjectDetailCoverSurface_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            CloseProjectDetailButton_Click(sender, e);
        }

        /// <summary>更换项目头图（详情页左边那张大版图）。</summary>
        private async void ProjectDetailChangeCoverRow_Click(object sender, RoutedEventArgs e)
        {
            await ChangeProjectImageAsync(isIcon: false);
        }

        /// <summary>更换项目 ICON（列表/标题用的小方图，和头图分开存）。</summary>
        private async void ProjectDetailChangeIconRow_Click(object sender, RoutedEventArgs e)
        {
            await ChangeProjectImageAsync(isIcon: true);
        }

        private async Task ChangeProjectImageAsync(bool isIcon)
        {
            if (_currentProject is null)
            {
                return;
            }

            PlaySelectionSound();
            var selectedPath = await PickThumbnailPathAsync();
            if (selectedPath is null)
            {
                return;
            }

            try
            {
                var updated = _projectWorkspaceService.UpdateProjectImage(_currentProject, selectedPath, isIcon);
                var noun = isIcon ? "ICON" : "头图";
                if (!isIcon)
                {
                    // 头图要就地刷新：重开详情页会闪，而且会打断用户。
                    if (string.IsNullOrWhiteSpace(updated.ThumbnailPath))
                    {
                        ProjectDetailCoverImage.Source = ThumbnailFactory.CreateDefaultBitmap();
                    }
                    else
                    {
                        _ = ThumbnailFactory.LoadThumbnailFromFileAsync(
                            ProjectDetailCoverImage,
                            updated.ThumbnailPath);
                    }
                }

                _currentProject = updated;
                // 列表卡上的缩略图也要跟着换。
                LoadProjects();
                ShowFloatingTip(InfoBarSeverity.Success, $"已更换项目{noun}", Path.GetFileName(selectedPath));
                AppendLog(LogKind.User, $"已更换项目{noun}：{Path.GetFileName(selectedPath)}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "更换项目图片失败",
                    "详情已写入 Log。",
                    error,
                    "更换项目图片失败");
            }
        }

        private void CloseProjectDetailButton_Click(object sender, RoutedEventArgs e)
        {
            PlayNegativeSound();
            // 覆盖式详情：关掉 = 回到下面的项目卡列表，**不重载列表**
            // （重载会把滚动位置冲掉，而且没有必要 —— 数据没变）。
            CloseProjectOverviewOverlay();
        }

        /// <summary>
        /// 关掉项目概览的覆盖层，回到项目卡列表。
        ///
        /// 和 <see cref="ShowWorkbenchPage"/> 的区别：那个是「回到工作台根」，
        /// 会重置新建表单、重新加载列表；这里只是把浮层收起来 ——
        /// 列表本来就一直在下面，收起来就看见了。
        ///
        /// 【门禁】回到列表 = 当前没有在做某个项目，左栏后半段要锁上
        /// （用户 2026-11-30 第二轮：「回到首页时，下方的锁没了」）。
        /// ⚠️ 但**不清 `_currentProject`**：从列表再点分区1 仍能直接回到它。
        /// </summary>
        private void CloseProjectOverviewOverlay()
        {
            // 整页替换回项目列表（详情页和列表互斥，只走 ShowShellPage 这一条路）。
            ShowShellPage(WorkbenchPage, WorkbenchNavItem);
            // 未算完的大小统计作废：关掉页面再回来会重新发起，
            // 旧请求回来不该覆盖新界面上的数字。
            CancelProjectDetailSizeStats();
            CancelProjectDetailCompletionStats();
            SetNavigationHasProject(false);

            // 【全项目的规矩：动画只属于「到达方」】
            // 离开详情 = 瞬间收掉，不给它播退场；回到项目列表 = 由**列表这一页**播入场。
            // 用户 2026-11-30：详情页已从覆盖层改成整页，所以这里是**整页替换**的量级，
            // 用 PlayPageEntrance（96px / 280ms），不再是 PlayLayerSlide 的换层量级（28px）。
            PlayPageEntrance(WorkbenchPage);
        }

        // SaveProjectInlineSettingsButton_Click 与 ProjectDetailChangeAssetLibraryButton_Click 已删
        // （2026-11-30）：详情页底部那条编辑栏去掉了。改名走项目卡右键「重命名」，
        // 改素材库走右键「更改目标素材库」—— 功能都还在，只是不再占着详情页底部。

        /// <summary>
        /// 章节增删改之后统一走这里。
        ///
        /// 【为什么不再是"铺章节卡"】项目详情页已经改成占位，章节卡归左栏
        /// 「剧情 / 语音 / 本地化」三个分区的章节卡页（<see cref="ShowChapterBrowser"/>）。
        /// 但各处（新建/删除/修复/导入导出章节）仍然会调这个方法，
        /// 所以它现在做两件事：确保章节目录存在、正停在章节卡页时就地重铺。
        /// </summary>
        private void LoadChapters(ProjectInfo project, bool preserveChapterScroll = false)
        {
            try
            {
                Directory.CreateDirectory(GetChaptersFolderPath(project));
            }
            catch (Exception ex)
            {
                AppendLog(LogKind.Error, "加载章节卡失败。", ex);
                return;
            }

            // 正停在章节卡页 → 就地重铺，否则删除章节后卡片还停在旧的上面。
            if (_chapterBrowserMode is { } mode &&
                _currentProject is not null &&
                FileSystemUtility.PathsEqual(_currentProject.Path, project.Path) &&
                AssetLibraryDetailPage.Visibility == Visibility.Visible)
            {
                FillChapterBrowser(mode, preserveChapterScroll);
            }

            AppendLog(LogKind.Info, "章节数据已刷新。");
        }


    }
}
