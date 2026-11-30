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
            LoadAssetLibraryOptions();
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

            foreach (var project in GetProjects())
            {
                ProjectsGridView.Items.Add(CreateProjectCard(project, cardWidth));
            }

            ProjectsGridView.Items.Add(CreateProjectAddCard(cardWidth));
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
            ToolTipService.SetToolTip(
                card,
                $"{project.Name}{Environment.NewLine}{project.Code} · 上次打开 {project.LastEditedAt:yyyy-MM-dd HH:mm}");

            card.Click += (_, _) =>
            {
                PlaySelectionSound();
                TouchProjectLastEditedAt(project);
                ShowProjectDetailPage(_projectWorkspaceService.ReadProjectInfo(project.Path));
                RequestDelayedRefresh();
                AppendLog(LogKind.User, $"打开项目：{project.Name}");
            };

            card.ContextFlyout = GridViewItemFactory.CreateMenu(
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameProjectAsync(project)),
                GridViewItemFactory.CreateMenuItem("更改目标素材库", async (_, _) => await ChangeProjectAssetLibraryAsync(project)),
                GridViewItemFactory.CreateMenuItem("打开文件夹", (_, _) => OpenFolderInExplorer(project.Path)),
                GridViewItemFactory.CreateMenuItem("导出", async (_, _) => await ExportProjectFromUiAsync(project)),
                GridViewItemFactory.CreateMenuItem("备份", async (_, _) => await BackupProjectFromUiAsync(project)),
                GridViewItemFactory.CreateMenuItem("还原", async (_, _) => await RestoreProjectFromUiAsync(project)),
                GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteProjectAsync(project)));

            return card;
        }

        /// <summary>
        /// 「新建项目」卡：和项目卡同尺寸的 CardShell 壳，居中一个大加号 + 「新建项目」。
        ///
        /// 【用户 2026-11-30】原先把「新建项目」放在副标题样式里（12 号），
        /// 既太小又靠左；现在换成 16 号居中，加号也用 FontIcon 放到 36 号。
        /// <see cref="SymbolIcon"/> 没有字号可调，只能用 FontIcon 才能把加号放大。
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
                        Text = "新建项目",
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

            ToolTipService.SetToolTip(card, "创建项目文件夹");
            card.Click += (_, _) =>
            {
                PlayPositiveSound();
                ShowCreateProjectPage();
                AppendLog(LogKind.User, "打开创建项目页面。");
            };

            return card;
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
        /// 净素材大小 = <c>Assets/</c> 下除「源文件」以外的分类 + <c>Voice/</c>。
        ///
        /// 【口径】用户 2026-11-30：「不包含源文件等其他非进入项目的素材」。
        /// 所以：
        ///   · <c>Assets/源文件</c> 不算（PSD 等原始件不进游戏）；
        ///   · <c>Derived/</c> 不算（可丢弃的派生数据）；
        ///   · <c>Tools/</c> 不算（工具箱自己的账）；
        ///   · <c>Voice/</c> 算（配音是真正进游戏的素材，只是它不在 Assets 下）。
        /// </summary>
        private static long MeasureProjectAssetBytes(ProjectInfo project)
        {
            long total = 0;
            var assetsRoot = WorkspacePathUtility.GetProjectAssetsFolderPath(project);
            var sourceRoot = WorkspacePathUtility.GetProjectSourceFileFolderPath(project);

            if (Directory.Exists(assetsRoot))
            {
                foreach (var categoryFolder in Directory.EnumerateDirectories(assetsRoot))
                {
                    if (FileSystemUtility.PathsEqual(categoryFolder, sourceRoot))
                    {
                        continue;
                    }

                    total += FileSystemUtility.CountDirectoryBytes(categoryFolder);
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
                        // 被占用/刚好删掉：跳过，不为一个文件让整次统计失败。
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

        private void LoadAssetLibraryOptions()
        {
            var selectedFolderName = (ProjectAssetLibraryComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            ProjectAssetLibraryComboBox.Items.Clear();

            foreach (var assetLibrary in GetAssetLibraries().OrderBy(library => library.Name))
            {
                var item = new ComboBoxItem
                {
                    Content = assetLibrary.Name,
                    Tag = assetLibrary.FolderName
                };
                ProjectAssetLibraryComboBox.Items.Add(item);

                if (assetLibrary.FolderName == selectedFolderName)
                {
                    ProjectAssetLibraryComboBox.SelectedItem = item;
                }
            }

            if (ProjectAssetLibraryComboBox.SelectedItem is null && ProjectAssetLibraryComboBox.Items.Count > 0)
            {
                ProjectAssetLibraryComboBox.SelectedIndex = 0;
            }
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
                GridViewItemFactory.CreateMenuItem("导出", async (_, _) => await ExportAssetLibraryFromUiAsync(assetLibrary)),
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

        private async Task BackupProjectFromUiAsync(ProjectInfo project)
        {
            try
            {
                var note = await ShowBackupNoteDialogAsync("备份项目", project.Name);
                if (note is null)
                {
                    return;
                }

                var backup = await ShowFolderBackupProgressDialogAsync(
                    "正在备份项目",
                    project.Name,
                    progress => Task.Run(() => _folderBackupService.CreateBackup(project.Path, ProjectBackupsFolderName, project.Code, note, progress, GetGlobalProgressCancellationToken())));
                LoadProjects();
                RequestDelayedRefresh();
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "项目已备份",
                    backup.DisplayName,
                    logMessage: $"备份项目：{project.Name} -> {backup.Path}");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "项目备份失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "备份项目失败。");
            }
        }

        /// <summary>
        /// 导出项目（勾选树版）。
        ///
        /// 【流程】统计体积 → 弹勾选树 → 选保存位置 → 按勾选打 zip → 记住这次的勾选。
        /// 用户 2026-11-30：「导出之前我们已经设计过了」—— 勾选项清单就是
        /// <see cref="PackageSelectionCatalog"/>，和导入共用同一份。
        /// </summary>
        private async Task ExportProjectWithSelectionAsync(ProjectInfo project)
        {
            if (_currentProjectPackageService is null)
            {
                _currentProjectPackageService = new PackageSelectionService();
            }

            var service = _currentProjectPackageService;

            // 体积统计要扫盘，先给个提示；项目小的时侯几乎瞬间。
            ShowFloatingTip(InfoBarSeverity.Informational, "正在统计体积", "统计完会弹出勾选项。");
            IReadOnlyList<PackageSelectionSize> sizes;
            try
            {
                sizes = await service.MeasureAsync(project.Path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ShowFloatingTip(InfoBarSeverity.Error, "统计体积失败", "详情已写入 Log。", error, "导出项目：统计体积失败");
                return;
            }

            // 上次勾过就用上次的，否则用清单里的默认勾选。
            var remembered = service.ReadCheckedKeys(project);
            var initialKeys = remembered ?? PackageSelectionCatalog.DefaultExportKeys;
            var result = new PackageSelectionResult();
            var content = PackageSelectionView.Build(sizes, initialKeys, result);

            var confirmed = await Controls.ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"导出项目：{project.Name}",
                content,
                "选择保存位置…",
                "取消");
            if (!confirmed)
            {
                return;
            }

            var checkedKeys = result.GetCheckedKeys();
            if (checkedKeys.Count == 0)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有勾选内容", "至少勾一项才能导出。");
                return;
            }

            // ---- 加密准备（用户 2026-11-30：可选，用于发给别人做备份件）----
            ExportKeyMaterial? keyMaterial = null;
            if (result.Encryption.Enabled)
            {
                keyMaterial = result.Encryption.Mode == ExportKeyMode.Passphrase
                    ? ExportKeyMaterial.CreatePassphrase(result.Encryption.Passphrase)
                    : ExportKeyMaterial.CreateRandom();

                if (result.Encryption.Mode == ExportKeyMode.Passphrase &&
                    result.Encryption.Passphrase.Trim().Length < ExportEncryptionService.MinPassphraseLength)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "口令太短",
                        $"至少 {ExportEncryptionService.MinPassphraseLength} 个字符。");
                    return;
                }
            }

            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"{SanitizeBackupFileName(project.Name)}_{DateTime.Now:yyyyMMdd_HHmmss}"
            };
            picker.FileTypeChoices.Add("TFACStorybox 项目包", [".zip"]);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            var exportFile = await picker.PickSaveFileAsync();
            if (exportFile is null || string.IsNullOrWhiteSpace(exportFile.Path))
            {
                return;
            }

            // 清单口径和既有导入一致：导入侧靠它判断"这是什么包"。
            var manifest = new WorkspacePackageManifest
            {
                PackageType = WorkspacePackageManifest.ProjectPackageTypeValue,
                PackageId = Guid.NewGuid().ToString("N"),
                ExportedAt = DateTimeOffset.Now,
                ToolVersion = AppVersionService.GetDisplayVersion(),
                Name = project.Name,
                Code = project.Code,
                FolderName = project.FolderName,
                ChapterCount = _projectWorkspaceService.GetChapters(project).Count
            };

            ShowGlobalProgress("正在导出项目", project.Name);
            try
            {
                var progress = new Progress<PackageSelectionProgress>(update =>
                    UpdateGlobalProgress(update.Message, update.Percent, update.Detail));
                await service.CreatePackageAsync(
                    project.Path,
                    checkedKeys,
                    exportFile.Path,
                    manifest,
                    result.Encryption.Enabled ? result.Encryption : null,
                    keyMaterial,
                    progress,
                    GetGlobalProgressCancellationToken());

                CompleteGlobalProgress(
                    keyMaterial is null ? "项目已导出" : "项目已导出（已加密）",
                    Path.GetFileName(exportFile.Path));
                await HideGlobalProgressAfterDelayAsync(900);

                // 记住这次的勾选（持久记录：同一个项目下次默认还是这套）。
                service.WriteCheckedKeys(project, checkedKeys);
                AppendLog(
                    LogKind.User,
                    $"导出项目：{Path.GetFileName(exportFile.Path)}"
                    + $"（勾选 {checkedKeys.Count} 项{(keyMaterial is null ? string.Empty : "，已加密")}）");

                // 随机密钥模式：把恢复码交给用户 —— 没有它这个包就打不开了。
                if (keyMaterial is { IsPassphrase: false })
                {
                    await ShowExportRecoveryCodeAsync(project, exportFile.Path, keyMaterial);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                CompleteGlobalProgress("导出失败", error.Message);
                ShowFloatingTip(InfoBarSeverity.Error, "导出项目失败", "详情已写入 Log。", error, "导出项目失败");
            }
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
        /// 【用户 2026-11-30】同名项目**就地导入，不新建**；替换 = 按包镜像，
        /// 要保留目标里的东西就走合并。
        /// </summary>
        private async Task ImportProjectFromUiAsync()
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

                if (inspection.Groups.Count == 0)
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

                await RunProjectImportAsync(service, workingPath, sourcePath, inspection);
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
            ProjectPackageInspection inspection)
        {
            // ---- 3. 找同名项目（不新建）----
            var manifest = inspection.Manifest;
            var targetProject = manifest is null
                ? _currentProject
                : GetProjects().FirstOrDefault(project =>
                    string.Equals(project.FolderName, manifest.FolderName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(project.Name, manifest.Name, StringComparison.OrdinalIgnoreCase));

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

            // ---- 4. 勾选 + 替换/合并 ----
            var result = new ProjectImportResult();
            var content = ProjectImportView.Build(inspection, targetProject.Name, result);
            var confirmed = await Controls.ToolboxDialog.ShowAsync(
                RootGrid.XamlRoot,
                $"导入项目：{Path.GetFileName(sourcePath)}",
                content,
                "开始导入",
                "取消");
            if (!confirmed)
            {
                return;
            }

            var checkedKeys = result.GetCheckedKeys();
            if (checkedKeys.Count == 0)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有勾选内容", "至少勾一项才能导入。");
                return;
            }

            var replaceMode = result.ReplaceMode;

            // ---- 5. 替换模式再确认一次（它会删文件）----
            if (replaceMode)
            {
                var confirmReplace = await _dialogService.ConfirmAsync(new DialogRequest(
                    "确认替换",
                    $"将把「{targetProject.Name}」勾选范围内改成包里的内容：\n"
                    + "· 同名文件会被包里的覆盖；\n"
                    + "· 包里没有的文件**会被删除**；\n"
                    + "· 删除放在所有内容都写完并校验通过之后才做，中途中断不会丢数据。\n\n"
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
                    checkedKeys,
                    replaceMode,
                    progress,
                    GetGlobalProgressCancellationToken());

                CompleteGlobalProgress("导入完成", importResult.Summary);
                await HideGlobalProgressAfterDelayAsync(900);

                // 数据变了：重读项目、刷新列表与详情。
                var refreshed = _projectWorkspaceService.ReadProjectInfo(targetProject.Path);
                LoadProjects();
                if (_currentProject is not null &&
                    string.Equals(_currentProject.Path, refreshed.Path, StringComparison.OrdinalIgnoreCase))
                {
                    _projectSizeCache.Remove(refreshed.Path);
                    ShowProjectDetailPage(refreshed);
                }

                AppendLog(LogKind.User, $"导入项目：{Path.GetFileName(sourcePath)} → {refreshed.Name}（{importResult.Summary}）");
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

        private async Task ExportProjectFromUiAsync(ProjectInfo project)
        {
            try
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    // 项目中文名在前、日期序号在后（和章节编辑包一个规矩）：这东西是发给别人的，
                    // 收件人一眼就知道是哪个项目、哪一次导的。
                    SuggestedFileName = $"{SanitizeBackupFileName(project.Name)}_{DateTime.Now:yyyyMMdd_HHmmss}"
                };
                picker.FileTypeChoices.Add("TFACStorybox 项目包", [".zip"]);
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

                var exportFile = await picker.PickSaveFileAsync();
                if (exportFile is null)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(exportFile.Path))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "项目未导出",
                        "请选择本机文件夹里的保存位置。",
                        logMessage: "导出项目失败：请选择本机文件夹里的保存位置。");
                    return;
                }

                // 包里带一份清单：对方（以及以后的导入逻辑）不用靠猜就知道这是什么包、
                // 该配哪个素材库。清单里的文件数 / 字节数由导出那边填。
                var manifest = new WorkspacePackageManifest
                {
                    PackageType = WorkspacePackageManifest.ProjectPackageTypeValue,
                    PackageId = Guid.NewGuid().ToString("N"),
                    ExportedAt = DateTimeOffset.Now,
                    ToolVersion = AppVersionService.GetDisplayVersion(),
                    Name = project.Name,
                    Code = project.Code,
                    FolderName = project.FolderName,
                    AssetLibraryName = project.AssetLibraryName,
                    AssetLibraryFolderName = project.AssetLibraryFolderName,
                    ChapterCount = _projectWorkspaceService.GetChapters(project).Count
                };

                var export = await ShowFolderBackupProgressDialogAsync(
                    "正在导出项目",
                    project.Name,
                    progress => Task.Run(() => _folderBackupService.ExportToZip(
                        project.Path,
                        exportFile.Path,
                        "项目",
                        progress,
                        GetGlobalProgressCancellationToken(),
                        manifest)));
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "项目已导出",
                    Path.GetFileName(export.Path),
                    logMessage: $"导出项目：{project.Name} -> {export.Path}");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "项目导出失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "导出项目失败。");
            }
        }

        private async Task RestoreProjectFromUiAsync(ProjectInfo project)
        {
            try
            {
                var backups = _folderBackupService.GetBackups(project.Path, ProjectBackupsFolderName);
                if (backups.Count == 0)
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "没有项目备份",
                        project.Name,
                        logMessage: $"项目没有可还原的备份：{project.Name}");
                    return;
                }

                var selectedBackup = await ShowFolderRestoreDialogAsync("还原项目", project.Name, backups);
                if (selectedBackup is null)
                {
                    return;
                }

                ShowGlobalProgress("还原项目", project.Name);
                UpdateGlobalProgress("正在还原项目备份...", 15, selectedBackup.DisplayName);
                await Task.Run(() => _folderBackupService.Restore(project.Path, ProjectBackupsFolderName, selectedBackup));
                CompleteGlobalProgress("项目还原完成", selectedBackup.DisplayName);
                await HideGlobalProgressAfterDelayAsync();
                LoadProjects();
                RequestDelayedRefresh();
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "项目已还原",
                    selectedBackup.DisplayName,
                    logMessage: $"还原项目：{project.Name} <- {selectedBackup.Path}");
            }
            catch (Exception ex)
            {
                CompleteGlobalProgress("项目还原失败", ex.Message);
                await HideGlobalProgressAfterDelayAsync();
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "项目还原失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "还原项目失败。");
            }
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
                LoadAssetLibraryOptions();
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

        private async Task ExportAssetLibraryFromUiAsync(AssetLibraryInfo assetLibrary)
        {
            try
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    // 素材库中文名在前、日期序号在后（和项目包 / 章节包一个规矩）。
                    // 注意用 Name 而不是 FolderName —— 后者带着"素材库-"前缀。
                    SuggestedFileName = $"{SanitizeBackupFileName(assetLibrary.Name)}_{DateTime.Now:yyyyMMdd_HHmmss}"
                };
                picker.FileTypeChoices.Add("TFACStorybox 素材库包", [".zip"]);
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

                var exportFile = await picker.PickSaveFileAsync();
                if (exportFile is null)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(exportFile.Path))
                {
                    ShowFloatingTip(
                        InfoBarSeverity.Warning,
                        "素材库未导出",
                        "请选择本机文件夹里的保存位置。",
                        logMessage: "导出素材库失败：请选择本机文件夹里的保存位置。");
                    return;
                }

                // 清单里带上"导出时的文件夹名"：对方按同名导入，项目的关联才不会断。
                var manifest = new WorkspacePackageManifest
                {
                    PackageType = WorkspacePackageManifest.AssetLibraryPackageTypeValue,
                    PackageId = Guid.NewGuid().ToString("N"),
                    ExportedAt = DateTimeOffset.Now,
                    ToolVersion = AppVersionService.GetDisplayVersion(),
                    Name = assetLibrary.Name,
                    FolderName = assetLibrary.FolderName
                };

                var export = await ShowFolderBackupProgressDialogAsync(
                    "正在导出素材库",
                    assetLibrary.Name,
                    progress => Task.Run(() => _folderBackupService.ExportToZip(
                        assetLibrary.Path,
                        exportFile.Path,
                        "素材库",
                        progress,
                        GetGlobalProgressCancellationToken(),
                        manifest)));
                ShowFloatingTip(
                    InfoBarSeverity.Success,
                    "素材库已导出",
                    Path.GetFileName(export.Path),
                    logMessage: $"导出素材库：{assetLibrary.Name} -> {export.Path}");
            }
            catch (Exception ex)
            {
                ShowFloatingTip(
                    InfoBarSeverity.Error,
                    "素材库导出失败",
                    "错误详情已复制到剪贴板，并写入 Log。",
                    ex,
                    "导出素材库失败。");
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
                LoadAssetLibraryOptions();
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
            try
            {
                var bitmap = await GetCachedStoryPreviewImageAsync(imagePath, decodePixelWidth, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                image.Source = bitmap;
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
                // 实测（2026-11-24 日志）：单张首次解码 60–425 ms，冷启动的背景能到 1.8 s ——
                // 是这套预览里**单价最贵**的一步，每次解码都过一眼阈值，日志里就能看出卡在哪张图上。
                LogStoryHotPath($"解码 {System.IO.Path.GetFileName(imagePath)}", hotPath);
            }
        }

        /// <summary>
        /// 缓存键：路径 + 解码宽度。
        ///
        /// 必须带宽度：背景按 1080 解、立绘按 1280 解，同一个字典里混着存，
        /// 不带宽度就会出现"先要 1080、后要 1280，拿到的是那张 1080 的"。
        /// </summary>
        private static string GetStoryPreviewImageCacheKey(string imagePath, int decodePixelWidth)
        {
            return $"{imagePath}|{decodePixelWidth}";
        }

        private async Task<BitmapImage> GetCachedStoryPreviewImageAsync(
            string imagePath,
            int decodePixelWidth,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = GetStoryPreviewImageCacheKey(imagePath, decodePixelWidth);
            if (_storyPreviewImageCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            var file = await StorageFile.GetFileFromPathAsync(imagePath);
            using var stream = await file.OpenReadAsync();
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = decodePixelWidth
            };
            await bitmap.SetSourceAsync(stream);
            cancellationToken.ThrowIfCancellationRequested();
            while (_storyPreviewImageCache.Count >= MaxStoryPreviewImageCacheCount &&
                   _storyPreviewImageCacheOrder.TryDequeue(out var oldestPath))
            {
                _storyPreviewImageCache.Remove(oldestPath);
            }

            _storyPreviewImageCache[cacheKey] = bitmap;
            _storyPreviewImageCacheOrder.Enqueue(cacheKey);
            return bitmap;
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
            // 有了项目：左栏后半段（素材/剧情/语音/本地化/同步）解锁。
            SetNavigationHasProject(true);
            // 记住「我在做哪个项目」：重启后直接回到这里，不用重新点。
            RememberLastOpenedProject(project);
            // 换项目 = 浏览位置缓存作废，避免读到上一个项目的位置。
            _projectViewStateService.Invalidate();
            Directory.CreateDirectory(GetChaptersFolderPath(project));

            // ---- 信息栏（全部走现成字段，不做任何扫描）----
            // 用户 2026-11-30 定的顺序：英文代号 → 中文代号 → 上次修改时间 →
            // 完成度(占位) → 当前状态(占位) → 项目介绍 / 制作人员 / 平台 →
            // 净素材大小 / 总大小（异步）。
            ProjectDetailCodeRow.Value = project.Code;
            ProjectDetailNameRow.Value = project.Name;
            ProjectDetailLastEditedRow.Value = project.LastEditedAt.ToString("yyyy-MM-dd HH:mm");
            // 完成度与当前状态先占位：口径还没定（制作中 / demo / 完结 / 已上线），
            // 定之前不假装有数据。
            ProjectDetailCompletionRow.Value = "—";
            ProjectDetailStatusRow.Value = "制作中（占位）";
            // 三段长文本走多文本模式；没填就显示「（未设置）」由控件兜底。
            ProjectDetailIntroRow.Value = project.Intro ?? string.Empty;
            ProjectDetailCreditsRow.Value = project.Credits ?? string.Empty;
            ProjectDetailPlatformRow.Value = project.Platform ?? string.Empty;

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
            //
            // ⚠️ ProjectDetailPage 以前是 WorkbenchPage 的子元素，那时父级 Collapsed
            // 会把子级一起藏掉；现在它是同级页，两边各管各的可见性。
            WorkbenchPage.Visibility = Visibility.Collapsed;
            ProjectDetailPage.Visibility = Visibility.Visible;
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
            ProjectDetailPage.Visibility = Visibility.Collapsed;
            // 未算完的大小统计作废：关掉页面再回来会重新发起，
            // 旧请求回来不该覆盖新界面上的数字。
            CancelProjectDetailSizeStats();
            SetNavigationHasProject(false);
            WorkbenchPage.Visibility = Visibility.Visible;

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
        private void LoadChapters(ProjectInfo project)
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
                FillChapterBrowser(mode);
            }

            AppendLog(LogKind.Info, "章节数据已刷新。");
        }


    }
}
