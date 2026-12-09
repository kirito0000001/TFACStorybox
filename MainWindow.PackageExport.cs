using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AxTools.UpdateKit;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;
using static GalExcleTools.Services.TextUtility;

namespace GalExcleTools
{
    /// <summary>
    /// 「导出项目」整页（2026-12-08）。
    ///
    /// 【为什么从弹窗换成一整页】用户：不做弹窗，详情页里一整个页面，勾选做详细一些。
    /// 于是这一页有三块：左边勾选树（三态、可展开到源文件/派生的子目录）、
    /// 右边选中项的详情 + 加密与导出、顶部汇总（已选多少、多大）。
    ///
    /// 【勾选语义只有一份】全选 / 半选 / 未选的展开在
    /// <see cref="PackageSelectionState.ExpandPaths"/> 里，导出与导入删除范围共用。
    /// 页面只负责把树铺出来、把用户的选择喂回去。
    /// </summary>
    public sealed partial class MainWindow
    {
        private PackageTree? _packageTree;
        private PackageSelectionState? _packageSelection;
        private PackageNode? _packageSelectedNode;
        private readonly HashSet<string> _packageExpanded = new(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource? _packageMeasureCts;
        private int _packageMeasureVersion;
        private bool _packageMeasureRunning;
        private bool _packagePageBuilt;

        private TextBlock? _packageTitleText;
        private TextBlock? _packageSummaryText;
        private StackPanel? _packageTreePanel;
        private ScrollViewer? _packageTreeScroll;
        private StackPanel? _packageDetailHost;
        private TextBox? _packageSearchBox;
        private CheckBox? _packageOnlyCheckedCheck;
        private CheckBox? _packageEncryptCheck;
        private RadioButton? _packagePassphraseRadio;
        private PasswordBox? _packagePassphraseBox;
        private Button? _packageExportButton;

        /// <summary>
        /// 打开导出页。tree 每次现造（源文件 / 派生按磁盘现状展开），
        /// 勾选优先读上次记住的，没有就用默认口径。
        /// </summary>
        private void ShowProjectPackagePage(ProjectInfo project)
        {
            _currentProject = project;
            EnsurePackageExportPageBuilt();
            var service = _currentProjectPackageService ??= new PackageSelectionService();

            _packageMeasureCts?.Cancel();
            _packageMeasureCts?.Dispose();
            _packageMeasureCts = null;
            _packageMeasureRunning = false;

            _packageTree = PackageTreeBuilder.BuildExportTree(project);
            var remembered = service.ReadCheckedKeys(project);
            _packageSelection = new PackageSelectionState(_packageTree, remembered);
            if (remembered is null)
            {
                _packageSelection.ResetToDefault();
            }

            _packageSelectedNode = null;
            _packageExpanded.Clear();
            // 默认只展开「素材」那一层：源文件 / 派生先收着，别一上来就被几十 G 砸脸。
            _packageExpanded.Add(PackageTreeBuilder.AssetsKey);

            if (_packageTitleText is not null)
            {
                _packageTitleText.Text = $"导出项目：{project.Name}";
            }

            ShowShellPage(ProjectPackagePage);
            if (!ReferenceEquals(ShellNavigation.SelectedItem, WorkbenchNavItem))
            {
                SelectShellNavigationItem(WorkbenchNavItem);
            }

            RebuildPackageTreeRows();
            RefreshPackageSummary();
            RefreshPackageDetail();
            PlayPageEntrance(ProjectPackagePage);

            _ = StartPackageMeasureAsync(project);
        }

        /// <summary>返回项目详情。离开前把勾选规范化后落盘（没点导出也不算白勾）。</summary>
        private void BackFromProjectPackagePage()
        {
            _packageMeasureCts?.Cancel();

            var project = _currentProject;
            var selection = _packageSelection;
            if (project is not null && selection is not null)
            {
                _currentProjectPackageService?.WriteCheckedKeys(project, selection.CheckedKeys());
            }

            _packageTree = null;
            _packageSelection = null;
            _packageSelectedNode = null;

            if (project is not null)
            {
                ShowProjectDetailPage(project);
            }
            else
            {
                CloseProjectOverviewOverlay();
            }
        }

        // ============================== 页面骨架 ==============================

        private void EnsurePackageExportPageBuilt()
        {
            if (_packagePageBuilt)
            {
                return;
            }

            _packagePageBuilt = true;

            var root = ProjectPackagePage;
            root.RowDefinitions.Clear();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // ---- 第 0 行：返回 + 标题 ----
            var header = new Grid { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var back = new Button
            {
                Width = 36,
                Height = 36,
                Padding = new Thickness(0),
                Content = new SymbolIcon(Symbol.Back)
            };
            ToolTipService.SetToolTip(back, "返回项目详情");
            back.Click += (_, _) => BackFromProjectPackagePage();

            var title = new TextBlock
            {
                FontSize = 26,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _packageTitleText = title;
            Grid.SetColumn(title, 1);

            header.Children.Add(back);
            header.Children.Add(title);
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // ---- 第 1 行：汇总 + 全选/默认/清空 ----
            var summary = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0) };
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var summaryText = new TextBlock
            {
                Opacity = 0.85,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            _packageSummaryText = summaryText;
            summary.Children.Add(summaryText);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            actions.Children.Add(BuildPackageActionButton("全选", () => SetAllPackageNodesChecked(true)));
            actions.Children.Add(BuildPackageActionButton("恢复默认", ResetPackageSelectionToDefault));
            actions.Children.Add(BuildPackageActionButton("清空", () => SetAllPackageNodesChecked(false)));
            Grid.SetColumn(actions, 1);
            summary.Children.Add(actions);

            Grid.SetRow(summary, 1);
            root.Children.Add(summary);

            // ---- 第 2 行：左树 + 右详情 ----
            var main = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 8, 0, 0) };
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

            var treePanel = new StackPanel { Spacing = 2 };
            var treeScroll = new ScrollViewer
            {
                Content = treePanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(0, 4, 8, 4)
            };
            _packageTreePanel = treePanel;
            _packageTreeScroll = treeScroll;

            // 树区工具条：搜索 / 只看已勾 / 展开收起。页面"详细"的一半在这里。
            var toolbar = new Grid { ColumnSpacing = 8 };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var searchBox = new TextBox
            {
                PlaceholderText = "搜索节点…",
                MinWidth = 160
            };
            _packageSearchBox = searchBox;
            searchBox.TextChanged += (_, _) => RebuildPackageTreeRows();
            toolbar.Children.Add(searchBox);

            var onlyChecked = new CheckBox
            {
                Content = "只看已勾",
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center
            };
            _packageOnlyCheckedCheck = onlyChecked;
            onlyChecked.Click += (_, _) => RebuildPackageTreeRows();
            Grid.SetColumn(onlyChecked, 1);
            toolbar.Children.Add(onlyChecked);

            var expandButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            expandButtons.Children.Add(BuildPackageActionButton("展开全部", ExpandAllPackageNodes));
            expandButtons.Children.Add(BuildPackageActionButton("收起全部", CollapseAllPackageNodes));
            Grid.SetColumn(expandButtons, 2);
            toolbar.Children.Add(expandButtons);

            var leftGrid = new Grid { RowSpacing = 8 };
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            leftGrid.Children.Add(toolbar);
            Grid.SetRow(treeScroll, 1);
            leftGrid.Children.Add(treeScroll);

            main.Children.Add(leftGrid);

            var rightScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8, 4, 0, 4)
            };
            var rightStack = new StackPanel { Spacing = 14 };

            var detailHost = new StackPanel { Spacing = 8 };
            _packageDetailHost = detailHost;
            rightStack.Children.Add(detailHost);
            rightStack.Children.Add(new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                Opacity = 0.3
            });
            rightStack.Children.Add(BuildPackageEncryptionSection());

            var exportButton = new Button
            {
                Content = "选择保存位置并导出",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 40,
                IsEnabled = false
            };
            _packageExportButton = exportButton;
            exportButton.Click += async (_, _) => await ExportPackageFromPageAsync();
            rightStack.Children.Add(exportButton);

            rightScroll.Content = rightStack;
            Grid.SetColumn(rightScroll, 1);
            main.Children.Add(rightScroll);

            Grid.SetRow(main, 2);
            root.Children.Add(main);
        }

        private static Button BuildPackageActionButton(string text, Action action)
        {
            var button = new Button
            {
                Content = text,
                Padding = new Thickness(10, 2, 10, 2)
            };
            button.Click += (_, _) => action();
            return button;
        }

        private UIElement BuildPackageEncryptionSection()
        {
            var section = new StackPanel { Spacing = 8 };

            var encryptCheck = new CheckBox { Content = "加密这个包" };
            _packageEncryptCheck = encryptCheck;

            var randomKeyRadio = new RadioButton
            {
                Content = "随机密钥（推荐）",
                GroupName = "PackageExportKeyMode",
                IsChecked = true
            };
            var passphraseRadio = new RadioButton
            {
                Content = "自定义口令",
                GroupName = "PackageExportKeyMode"
            };
            _packagePassphraseRadio = passphraseRadio;

            var passphraseBox = new PasswordBox
            {
                Header = $"口令（至少 {ExportEncryptionService.MinPassphraseLength} 个字符）",
                Visibility = Visibility.Collapsed
            };
            _packagePassphraseBox = passphraseBox;

            var extra = new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(24, 0, 0, 0),
                Visibility = Visibility.Collapsed
            };
            extra.Children.Add(randomKeyRadio);
            extra.Children.Add(passphraseRadio);
            extra.Children.Add(passphraseBox);

            section.Children.Add(encryptCheck);
            section.Children.Add(new TextBlock
            {
                FontSize = 12,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
                Text = "加密后只有本工具能打开；密钥丢了就再也打不开，没有找回。"
                    + "随机密钥会在导出完成后给出恢复码，也可以存成 .tfcakey。"
            });
            section.Children.Add(extra);

            encryptCheck.Checked += (_, _) => extra.Visibility = Visibility.Visible;
            encryptCheck.Unchecked += (_, _) => extra.Visibility = Visibility.Collapsed;
            passphraseRadio.Checked += (_, _) => passphraseBox.Visibility = Visibility.Visible;
            randomKeyRadio.Checked += (_, _) => passphraseBox.Visibility = Visibility.Collapsed;

            return section;
        }

        // ============================== 树 ==============================

        private void RebuildPackageTreeRows()
        {
            var panel = _packageTreePanel;
            var tree = _packageTree;
            var selection = _packageSelection;
            if (panel is null || tree is null || selection is null)
            {
                return;
            }

            var offset = _packageTreeScroll?.VerticalOffset ?? 0;
            var rootTotalBytes = tree.Root.TotalBytes;
            var selectedNode = _packageSelectedNode;
            var expanded = _packageExpanded;
            var search = _packageSearchBox?.Text?.Trim() ?? string.Empty;
            var onlyChecked = _packageOnlyCheckedCheck?.IsChecked == true;
            panel.Children.Clear();

            bool Matches(PackageNode node)
            {
                if (search.Length == 0)
                {
                    return true;
                }

                return node.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                       node.Key.Contains(search, StringComparison.OrdinalIgnoreCase);
            }

            bool HasMatchInSubtree(PackageNode node)
            {
                if (Matches(node))
                {
                    return true;
                }

                foreach (var child in node.Children)
                {
                    if (HasMatchInSubtree(child))
                    {
                        return true;
                    }
                }

                return false;
            }

            void AddVisible(PackageNode node, int depth)
            {
                // 只看已勾：整枝都没勾的连行都不出现（子项自然跟着没有）。
                if (onlyChecked && selection.StateOf(node) == PackageNodeState.Unchecked)
                {
                    return;
                }

                // 搜索：没有命中也不含命中的子项就整枝跳过；命中时自动展开。
                if (search.Length > 0 && !HasMatchInSubtree(node))
                {
                    return;
                }

                var isExpanded = search.Length > 0 || expanded.Contains(node.Key);
                panel.Children.Add(PackageTreeRowFactory.BuildRow(new PackageTreeRowModel
                {
                    Node = node,
                    Depth = depth,
                    State = selection,
                    IsExpanded = isExpanded,
                    IsSelected = ReferenceEquals(node, selectedNode),
                    RootTotalBytes = rootTotalBytes,
                    ToggleExpand = TogglePackageNodeExpanded,
                    ToggleChecked = TogglePackageNodeChecked,
                    Select = SelectPackageNode
                }));

                if (!node.HasChildren || !isExpanded)
                {
                    return;
                }

                foreach (var child in node.Children)
                {
                    AddVisible(child, depth + 1);
                }
            }

            foreach (var top in tree.Root.Children)
            {
                AddVisible(top, 0);
            }

            if (_packageTreeScroll is not null && offset > 0)
            {
                _packageTreeScroll.ChangeView(null, offset, null, true);
            }
        }

        private void TogglePackageNodeExpanded(PackageNode node)
        {
            if (!_packageExpanded.Remove(node.Key))
            {
                _packageExpanded.Add(node.Key);
            }

            RebuildPackageTreeRows();
        }

        private void ExpandAllPackageNodes()
        {
            var tree = _packageTree;
            if (tree is null)
            {
                return;
            }

            foreach (var node in tree.DisplayNodes)
            {
                if (node.HasChildren)
                {
                    _packageExpanded.Add(node.Key);
                }
            }

            RebuildPackageTreeRows();
        }

        private void CollapseAllPackageNodes()
        {
            _packageExpanded.Clear();
            RebuildPackageTreeRows();
        }

        private void TogglePackageNodeChecked(PackageNode node)
        {
            if (_packageSelection is null)
            {
                return;
            }

            _packageSelection.Toggle(node);
            RebuildPackageTreeRows();
            RefreshPackageSummary();
            RefreshPackageDetail();
        }

        private void SelectPackageNode(PackageNode node)
        {
            _packageSelectedNode = node;
            RebuildPackageTreeRows();
            RefreshPackageDetail();
        }

        private void SetAllPackageNodesChecked(bool value)
        {
            if (_packageSelection is null || _packageTree is null)
            {
                return;
            }

            foreach (var top in _packageTree.Root.Children)
            {
                _packageSelection.SetChecked(top, value);
            }

            RebuildPackageTreeRows();
            RefreshPackageSummary();
            RefreshPackageDetail();
        }

        private void ResetPackageSelectionToDefault()
        {
            if (_packageSelection is null)
            {
                return;
            }

            _packageSelection.ResetToDefault();
            RebuildPackageTreeRows();
            RefreshPackageSummary();
            RefreshPackageDetail();
        }

        private void RefreshPackageSummary()
        {
            if (_packageSummaryText is null || _packageSelection is null)
            {
                return;
            }

            if (_packageMeasureRunning)
            {
                _packageSummaryText.Text = "正在统计体积…";
                return;
            }

            var (files, bytes, topNodes) = _packageSelection.SelectedTotals();
            _packageSummaryText.Text = topNodes == 0
                ? "没有勾选任何内容。"
                : $"已选 {topNodes} 项 · {PackageSizeFormatter.FormatBytes(bytes)} · {files} 个文件";
        }

        private void RefreshPackageDetail()
        {
            var host = _packageDetailHost;
            var tree = _packageTree;
            if (host is null || tree is null)
            {
                return;
            }

            host.Children.Clear();
            host.Children.Add(PackageTreeRowFactory.BuildDetail(
                _packageSelectedNode,
                tree.Root.TotalBytes,
                _packageSelection,
                RevealPackageNodePath));
        }

        /// <summary>
        /// 「打开到位置」：目录直接打开，文件在资源管理器里选中它。
        /// 给「缓存数据 / 孤儿数据」用 —— 用户要看着位置去删。
        /// </summary>
        private void RevealPackageNodePath(string relativePath)
        {
            var project = _currentProject;
            if (project is null)
            {
                return;
            }

            var projectRoot = Path.GetFullPath(project.Path);
            var fullPath = string.IsNullOrWhiteSpace(relativePath) || relativePath == "."
                ? projectRoot
                : Path.GetFullPath(Path.Combine(projectRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));

            // 目标被删/还没建时，往上找到最近一个存在的目录再打开，别点了没反应。
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                var parent = Path.GetDirectoryName(fullPath);
                while (!string.IsNullOrEmpty(parent) &&
                       !Directory.Exists(parent) &&
                       !File.Exists(parent))
                {
                    parent = Path.GetDirectoryName(parent);
                }

                fullPath = parent ?? projectRoot;
            }

            try
            {
                if (File.Exists(fullPath))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"")
                    {
                        UseShellExecute = true
                    });
                }
                else if (Directory.Exists(fullPath))
                {
                    Process.Start(new ProcessStartInfo { FileName = fullPath, UseShellExecute = true });
                }
            }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "打开位置失败", error.Message, error, "打开素材位置失败");
            }
        }

        private void SetPackageExportEnabled(bool enabled)
        {
            if (_packageExportButton is not null)
            {
                _packageExportButton.IsEnabled = enabled;
            }
        }

        // ============================== 体积统计 ==============================

        private async Task StartPackageMeasureAsync(ProjectInfo project)
        {
            var service = _currentProjectPackageService;
            var tree = _packageTree;
            if (service is null || tree is null)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _packageMeasureCts = cts;
            var version = ++_packageMeasureVersion;
            _packageMeasureRunning = true;
            SetPackageExportEnabled(false);
            RefreshPackageSummary();

            try
            {
                // 页面不显示逐节点进度：树在扫盘期间就能看、能勾，扫完数字一次性填上。
                await service.MeasureAsync(project.Path, tree, progress: null, cancellationToken: cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 统计失败不该把导出也堵死：体积显示 0，勾选和导出照常。
                if (ReferenceEquals(_packageMeasureCts, cts))
                {
                    _packageMeasureRunning = false;
                }

                RefreshPackageSummary();
                SetPackageExportEnabled(true);
                ShowFloatingTip(
                    InfoBarSeverity.Warning,
                    "统计体积失败",
                    "体积会显示 0，导出仍然可用。详情已写入 Log。",
                    error,
                    "导出项目：统计体积失败");
                return;
            }
            finally
            {
                if (ReferenceEquals(_packageMeasureCts, cts))
                {
                    _packageMeasureRunning = false;
                }
            }

            if (cts.IsCancellationRequested || version != _packageMeasureVersion)
            {
                return;
            }

            RebuildPackageTreeRows();
            RefreshPackageSummary();
            RefreshPackageDetail();
            SetPackageExportEnabled(true);
        }

        // ============================== 导出 ==============================

        private async Task ExportPackageFromPageAsync()
        {
            var project = _currentProject;
            var tree = _packageTree;
            var selection = _packageSelection;
            if (project is null || tree is null || selection is null)
            {
                return;
            }

            if (_packageMeasureRunning)
            {
                ShowFloatingTip(InfoBarSeverity.Informational, "还在统计", "等体积统计完再导出，免得包比预想的大。");
                return;
            }

            var scopes = selection.ExpandScopes();
            if (scopes.Count == 0)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, "没有勾选内容", "至少勾一项才能导出。");
                return;
            }

            ExportEncryptionOptions? encryption = null;
            ExportKeyMaterial? keyMaterial = null;
            if (_packageEncryptCheck?.IsChecked == true)
            {
                var usePassphrase = _packagePassphraseRadio?.IsChecked == true;
                encryption = new ExportEncryptionOptions
                {
                    Enabled = true,
                    Mode = usePassphrase ? ExportKeyMode.Passphrase : ExportKeyMode.Random
                };

                if (usePassphrase)
                {
                    var passphrase = _packagePassphraseBox?.Password ?? string.Empty;
                    if (passphrase.Trim().Length < ExportEncryptionService.MinPassphraseLength)
                    {
                        ShowFloatingTip(
                            InfoBarSeverity.Warning,
                            "口令太短",
                            $"至少 {ExportEncryptionService.MinPassphraseLength} 个字符。");
                        return;
                    }

                    encryption.Passphrase = passphrase;
                    keyMaterial = ExportKeyMaterial.CreatePassphrase(passphrase);
                }
                else
                {
                    keyMaterial = ExportKeyMaterial.CreateRandom();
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

            // 清单口径和导入一致：导入侧靠它判断"这是什么包"。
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

            var service = _currentProjectPackageService ??= new PackageSelectionService();
            ShowGlobalProgress("正在导出项目", project.Name);
            try
            {
                var progress = new Progress<PackageSelectionProgress>(update =>
                    UpdateGlobalProgress(update.Message, update.Percent, update.Detail));

                await service.CreatePackageAsync(
                    project.Path,
                    scopes,
                    exportFile.Path,
                    manifest,
                    encryption,
                    keyMaterial,
                    progress,
                    GetGlobalProgressCancellationToken());

                CompleteGlobalProgress(
                    keyMaterial is null ? "项目已导出" : "项目已导出（已加密）",
                    Path.GetFileName(exportFile.Path));
                await HideGlobalProgressAfterDelayAsync(900);

                // 记住这次的勾选（规范化：全选的父项只存父项）。
                service.WriteCheckedKeys(project, selection.CheckedKeys());
                AppendLog(
                    LogKind.User,
                    $"导出项目：{Path.GetFileName(exportFile.Path)}"
                    + $"（勾选 {selection.CheckedKeys().Count} 项{(keyMaterial is null ? string.Empty : "，已加密")}）");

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
    }
}
