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
        private void RegisterCharacterDetailExpanderLazyLoading()
        {
            CharacterClothExpander.Expanding += CharacterClothExpander_Expanding;
            CharacterFaceExpander.Expanding += CharacterFaceExpander_Expanding;
            CharacterAdornExpander.Expanding += CharacterAdornExpander_Expanding;
            CharacterVfxExpander.Expanding += CharacterVfxExpander_Expanding;
        }

        private void RefreshAssetLibraryDetailSections(AssetLibraryInfo assetLibrary)
        {
            // 打开素材库时只做后台规范化：背景图重新编号并同步 BGindex，音频三类建目录并规范化。
            RunAssetLibraryLoad(NormalizeBackgroundImagesOnOpenAsync(assetLibrary));
            RunAssetLibraryLoad(NormalizeAudioKindAsync(assetLibrary, AudioAssetKind.Music));
            RunAssetLibraryLoad(NormalizeAudioKindAsync(assetLibrary, AudioAssetKind.Ambient));
            RunAssetLibraryLoad(NormalizeAudioKindAsync(assetLibrary, AudioAssetKind.SoundEffect));
        }

        private void CharacterClothExpander_Expanding(Expander sender, ExpanderExpandingEventArgs e)
        {
            LoadCharacterDetailLayerOnExpand(CharacterLayerKind.Cloth);
        }

        private void CharacterFaceExpander_Expanding(Expander sender, ExpanderExpandingEventArgs e)
        {
            LoadCharacterDetailLayerOnExpand(CharacterLayerKind.Face);
        }

        private void CharacterAdornExpander_Expanding(Expander sender, ExpanderExpandingEventArgs e)
        {
            LoadCharacterDetailLayerOnExpand(CharacterLayerKind.Adorn);
        }

        private void CharacterVfxExpander_Expanding(Expander sender, ExpanderExpandingEventArgs e)
        {
            LoadCharacterDetailLayerOnExpand(CharacterLayerKind.Vfx);
        }

        private void LoadCharacterDetailLayerOnExpand(CharacterLayerKind layerKind)
        {
            if (_currentCharacter is null)
            {
                return;
            }

            RunCharacterDetailLoad(LoadCharacterDetailLayerAsync(_currentCharacter, layerKind, GetCharacterDetailLoadToken(), true));
        }

        private async Task NormalizeBackgroundImagesOnOpenAsync(AssetLibraryInfo assetLibrary)
        {
            var backgroundFolderPath = GetBackgroundFolderPath(assetLibrary);
            Directory.CreateDirectory(backgroundFolderPath);

            if (!_isNormalizingBackgroundImages)
            {
                _isNormalizingBackgroundImages = true;
                try
                {
                    // 这一步会把整个目录重新编号（jpg/webp 转成 png，再按名字重排成 BG00…）。
                    // 剧情里的 BGindex 是排序后 png 列表的下标，所以重新编号必须和旧位置到新位置的映射一起做完。
                    var beforeOrderedPaths = ImageSetService.GetFilePaths(backgroundFolderPath);
                    var normalizeOrder = ImageSetService.GetNormalizeSourcePaths(backgroundFolderPath);
                    var normalizeRemap = BuildPositionalAssetIndexRemap(beforeOrderedPaths, normalizeOrder);
                    await NormalizeBackgroundImagesAsync(backgroundFolderPath);
                    MigrateAssetTagPaths(
                        beforeOrderedPaths,
                        ImageSetService.GetFilePaths(backgroundFolderPath));
                    if (normalizeRemap.Count > 0)
                    {
                        LogAssetIndexRemapEvidence("背景图（打开素材库时的自动规范化）", beforeOrderedPaths, normalizeOrder);
                        var normalizeLabels = BuildPositionalLabelMaps(beforeOrderedPaths, normalizeOrder);
                        var normalizeSyncResult = await SyncStoryGlobalAssetIndexesWithProgressAsync(
                            assetLibrary,
                            "背景图",
                            "BGindex",
                            normalizeRemap,
                            normalizeLabels.OldLabels,
                            normalizeLabels.NewLabels,
                            normalizeOrder.Count);
                        if (normalizeSyncResult.ChangedCsvCount > 0)
                        {
                            AppendLog(LogKind.Info, $"背景图重新编号后已同步 {normalizeSyncResult.ChangedCsvCount} 个章节 CSV 的背景图索引。");
                        }
                    }
                }
                finally
                {
                    _isNormalizingBackgroundImages = false;
                }
            }
        }

        private async Task DeleteFunctionAsync(FunctionEntry function)
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            var confirmed = await ShowDeleteConfirmDialogAsync("删除函数", $"确定删除函数 {function.Name}（{function.Indicator}）吗？已经填入剧情 CSV 的 Custom 字段不会自动清空。");
            if (!confirmed)
            {
                return;
            }

            var functions = StoryFunctionService.ReadFunctions(_currentAssetLibrary, _jsonOptions)
                .Where(entry => entry.Id != function.Id)
                .ToList();
            StoryFunctionService.WriteFunctions(_currentAssetLibrary, functions, _jsonOptions);
            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
        }

        // LoadCharacterFiltersAsync 与 LoadCharacterFilters 已删：旧滤镜网格的填充与同步包装。
        // 日志「已加载角色滤镜：N 个」与末尾的「回写修复」都已搬到新骨架的
        // FillAssetBrowserWithCharacterFilters（见 b90c900）。

        private void ApplyAssetLibraryMetadataToUi(AssetLibraryInfo assetLibrary)
        {
            _isApplyingAssetLibraryMetadata = true;
            try
            {
                AssetLibraryPortraitPreviewEnabledCheckBox.IsChecked = assetLibrary.IsPortraitPreviewEnabled;
            }
            finally
            {
                _isApplyingAssetLibraryMetadata = false;
            }
        }

        private void OnAssetLibrarySettingsOpened(object? sender, EventArgs e)
        {
            // 设置面板跟着当前位置走：素材库页面显示对应设置，源文件/章节页只显示无专属设置。
            UpdateAssetLibrarySettingsSectionsForCurrentLocation();
            SyncVariantToggle();
        }

        /// <summary>
        /// 旧的"底部状态条"已删除（用户要求底部不再有任何固定 UI）。
        /// 代码里还有十几处直接赋 Text 的地方，这里用**属性回调**把赋值转成轻提示，
        /// 保证信息不丢、又不用改所有调用点。
        ///
        /// 注意：TextBlock 没有 TextChanged 事件（那是 TextBox 的），
        /// 只能走 RegisterPropertyChangedCallback —— 之前写在 XAML 里直接编译不过。
        /// </summary>
        private void HookAssetLibraryStatusShim()
        {
            if (AssetLibraryDetailStatusText is null)
            {
                return;
            }

            AssetLibraryDetailStatusText.RegisterPropertyChangedCallback(
                TextBlock.TextProperty,
                (_, _) =>
                {
                    var text = AssetLibraryDetailStatusText.Text;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        ShowFloatingTip(InfoBarSeverity.Informational, "素材库", text);
                    }
                });
        }

        private void AssetLibraryPortraitPreviewEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isApplyingAssetLibraryMetadata || _currentAssetLibrary is null)
            {
                return;
            }

            var isEnabled = AssetLibraryPortraitPreviewEnabledCheckBox.IsChecked == true;
            _currentAssetLibrary = _projectWorkspaceService.SetAssetLibraryPortraitPreviewEnabled(_currentAssetLibrary, isEnabled);
            AssetLibraryDetailStatusText.Text = isEnabled
                ? "已启用小预览；未设置的小预览会在虚幻同步前提示。"
                : "已关闭小预览；虚幻同步不会写入 DA_Portraits。";
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            ReloadCharacterDetailLayersPreservingScroll();
            AppendLog(LogKind.User, isEnabled ? "已启用素材库小预览。" : "已关闭素材库小预览。");
        }

        private async Task RepairStoredCharacterFiltersAsync(
            AssetLibraryInfo assetLibrary,
            IReadOnlyList<CharacterFilterEntry> oldFilters,
            IReadOnlyList<CharacterFilterEntry> newFilters)
        {
            if (_isRepairingCharacterFilters)
            {
                return;
            }

            _isRepairingCharacterFilters = true;
            try
            {
                var indexRemap = CharacterFilterService.BuildIndexRemap(oldFilters, newFilters);
                var oldLabels = oldFilters.Select((filter, index) => (filter, index)).ToDictionary(item => item.index, item => item.filter.Remark);
                var newLabels = newFilters.Select((filter, index) => (filter, index)).ToDictionary(item => item.index, item => item.filter.Remark);
                _characterFilterService.Write(assetLibrary, newFilters);

                AssetIndexSyncResult? syncResult = null;
                if (indexRemap.Count > 0)
                {
                    syncResult = await SyncStoryCharacterFilterIndexesWithProgressAsync(assetLibrary, indexRemap, oldLabels, newLabels, newFilters.Count);
                }

                TouchAssetLibraryLastEditedAt(assetLibrary);
                if (ReferenceEquals(_currentAssetLibrary, assetLibrary) ||
                    string.Equals(_currentAssetLibrary?.Path, assetLibrary.Path, StringComparison.OrdinalIgnoreCase))
                {
                    RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
                }

                RequestDelayedRefresh();
                if (syncResult?.ChangedCsvCount > 0)
                {
                    AppendLog(LogKind.Info, $"已同步 {syncResult.ChangedCsvCount} 个章节 CSV 的角色滤镜索引。");
                }

                AppendLog(LogKind.User, "已修复角色滤镜索引：保留唯一 VFX00 空项。");
            }
            catch (Exception ex)
            {
                AppendLog(LogKind.Error, "修复角色滤镜索引失败。", ex);
            }
            finally
            {
                _isRepairingCharacterFilters = false;
            }
        }

        private List<CharacterFilterEntry> GetStoryCharacterFilters()
        {
            return _currentStoryAssetLibrary is null ? [] : _characterFilterService.Read(_currentStoryAssetLibrary);
        }

        private string? ResolveStoryCharacterFilterName(int index)
        {
            if (index <= 0)
            {
                return null;
            }

            var filters = GetStoryCharacterFilters();
            var resolvedIndex = ResolveStoryAssetIndex(index, filters.Count);
            return resolvedIndex is null ? null : CharacterFilterService.GetDisplayName(filters[resolvedIndex.Value], resolvedIndex.Value);
        }

        private async Task AddCharacterFilterAsync()
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            var filters = _characterFilterService.Read(_currentAssetLibrary);
            var remark = await ShowCharacterFilterRemarkDialogAsync(
                "新建滤镜",
                string.Empty,
                filters.Count);
            if (remark is null)
            {
                return;
            }

            filters.Add(new CharacterFilterEntry(Guid.NewGuid().ToString("N"), remark));
            _characterFilterService.Write(_currentAssetLibrary, CharacterFilterService.Normalize(filters));
            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            AppendLog(LogKind.User, $"已新增角色滤镜：{remark}");
        }

        private async Task RenameCharacterFilterAsync(CharacterFilterEntry filter)
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            if (CharacterFilterService.IsEmpty(filter))
            {
                return;
            }

            var filtersBefore = _characterFilterService.Read(_currentAssetLibrary);
            var filterIndex = filtersBefore.FindIndex(entry => entry.Id == filter.Id);
            var remark = await ShowCharacterFilterRemarkDialogAsync(
                "重命名滤镜",
                filter.Remark,
                Math.Max(0, filterIndex));
            if (remark is null)
            {
                return;
            }

            var oldRemark = filter.Remark;
            var filters = filtersBefore
                .Select(entry => entry.Id == filter.Id ? entry with { Remark = remark } : entry)
                .ToList();
            _characterFilterService.Write(_currentAssetLibrary, CharacterFilterService.Normalize(filters));
            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            AppendLog(LogKind.User, $"已修改角色滤镜：{oldRemark} -> {remark}");
        }

        private async Task DeleteCharacterFilterAsync(CharacterFilterEntry filter)
        {
            if (_currentAssetLibrary is null)
            {
                return;
            }

            if (CharacterFilterService.IsEmpty(filter))
            {
                return;
            }

            var confirmed = await _dialogService.ConfirmAsync(new DialogRequest(
                "删除滤镜",
                $"确定删除 {filter.Remark} 吗？引用它的剧情行会重置为 VFX00，后续滤镜索引会同步前移。",
                "删除",
                "取消"));
            if (!confirmed)
            {
                return;
            }

            var oldFilters = _characterFilterService.Read(_currentAssetLibrary);
            var filters = CharacterFilterService.Normalize(oldFilters
                .Where(entry => entry.Id != filter.Id)
                .ToList());
            var indexRemap = CharacterFilterService.BuildIndexRemap(oldFilters, filters);
            var oldLabels = oldFilters.Select((entry, index) => (entry, index)).ToDictionary(item => item.index, item => item.entry.Remark);
            var newLabels = filters.Select((entry, index) => (entry, index)).ToDictionary(item => item.index, item => item.entry.Remark);
            _characterFilterService.Write(_currentAssetLibrary, filters);
            var syncResult = await SyncStoryCharacterFilterIndexesWithProgressAsync(_currentAssetLibrary, indexRemap, oldLabels, newLabels, filters.Count);
            TouchAssetLibraryLastEditedAt(_currentAssetLibrary);
            RunAssetLibraryLoad(RefreshCurrentAssetCategoryAsync());
            RequestDelayedRefresh();
            if (syncResult.ChangedCsvCount > 0)
            {
                AppendLog(LogKind.Info, $"已同步 {syncResult.ChangedCsvCount} 个章节 CSV 的角色滤镜索引。");
            }

            AppendLog(LogKind.User, $"已删除角色滤镜：{filter.Remark}");
        }

        private async Task<string?> ShowCharacterFilterRemarkDialogAsync(
            string title,
            string currentRemark,
            int previewIndex)
        {
            var input = await TwoPartRemarkDialog.ShowAsync(
                RootGrid.XamlRoot,
                title,
                currentRemark,
                remark => $"VFX{previewIndex:00}_{remark}",
                "例如：RainCold",
                "例如：冷色调（下雨）",
                "滤镜名");
            return string.IsNullOrWhiteSpace(input) ? null : input;
        }

        // CreateAddCharacterCard 与 CreateCharacterCard 已删：旧立绘网格的卡片工厂
        //（150×220 的 AssetCardFactory 版本，调用者 LoadCharactersAsync 已随旧网格删除）。
        // 新骨架的立绘卡是 CardShell 扁平小卡（中文名 + 英文代号，点开进角色详情页）。


        private string? GetCharacterPortraitPreviewWarningMessage(CharacterInfo character)
        {
            if (_currentAssetLibrary?.IsPortraitPreviewEnabled != true)
            {
                return null;
            }

            var missing = _characterLayerAssetService.GetMissingPortraitPreviewLayerNames(character);
            return missing.Count == 0
                ? null
                : $"{character.Name} 有 {missing.Count} 个立绘素材还没有设置小预览：{string.Join(", ", missing.Take(8))}{(missing.Count > 8 ? "..." : string.Empty)}";
        }

        private string? GetCharacterLayerPortraitPreviewWarningMessage(string imagePath, CharacterLayerKind layerKind)
        {
            if (_currentAssetLibrary?.IsPortraitPreviewEnabled != true ||
                _currentCharacter is null ||
                layerKind is not (CharacterLayerKind.Cloth or CharacterLayerKind.Face or CharacterLayerKind.Adorn))
            {
                return null;
            }

            return _characterLayerAssetService.ResolvePortraitPreviewPath(_currentCharacter, Path.GetFileName(imagePath)) is null
                ? $"{GetCharacterLayerDisplayName(layerKind)} {Path.GetFileNameWithoutExtension(imagePath)} 还没有设置小预览。右键选择“设置预览”后，同步会写入 DA_Portraits。"
                : null;
        }

        private UIElement CreateWarningBadgeOverlay(UIElement content, string message, bool topRight = false)
        {
            var badge = new Button
            {
                Width = 26,
                Height = 26,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = topRight ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                Margin = topRight ? new Thickness(0, 6, 6, 0) : new Thickness(0, 0, 6, 6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Gold),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.DarkGoldenrod),
                BorderThickness = new Thickness(1),
                Content = new FontIcon
                {
                    Glyph = "\uE7BA",
                    FontSize = 14,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black)
                }
            };
            ToolTipService.SetToolTip(badge, "缺少小预览");
            badge.Tapped += (_, args) =>
            {
                args.Handled = true;
            };
            badge.PointerPressed += (_, args) =>
            {
                args.Handled = true;
            };
            badge.Click += async (_, args) =>
            {
                PlaySelectionSound();
                await ShowPortraitPreviewWarningAsync(message);
            };

            return new Grid
            {
                Children =
                {
                    content,
                    badge
                }
            };
        }

        private async Task ShowPortraitPreviewWarningAsync(string message)
        {
            ShowFloatingTip(InfoBarSeverity.Warning, "缺少小预览", message);
            await _dialogService.ShowAsync(new DialogRequest(
                "缺少小预览",
                message,
                PrimaryButtonText: string.Empty,
                CloseButtonText: "知道了",
                PrimarySound: DialogSoundIntent.None,
                CloseSound: DialogSoundIntent.Selection));
        }

        /// <summary>
        /// 函数卡 —— **第一批换成新卡片外壳的样板**（用户 2026-10-17：先做函数卡看观感）。
        ///
        /// 口径照隔壁零境工具箱：卡片就是 Button 自己、280×76 扁平、圆角 8、1px 主题描边、
        /// **不设底色**（悬停/按下交给系统状态色）。原来那张 260×126 的卡里挤了三行字
        /// （名称 / 目录摘要 / 介绍），正是"样式很花"的来源之一 —— 现在卡面只留
        /// 一行标题 + 一行副标题，介绍和选项备注都挪进 ToolTip。
        /// </summary>
        private Button CreateFunctionCard(FunctionEntry function)
        {
            var choiceNotes = function.ChoiceNotes ?? [];
            var description = string.IsNullOrWhiteSpace(function.Description) ? "暂无介绍" : function.Description;

            var content = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    CardShell.CreateTitle(function.Name),
                    CardShell.CreateSubtitle(StoryFunctionService.BuildFunctionCatalogSummary(function))
                }
            };

            var card = CardShell.CreateFlatCard(function, content);
            var toolTipLines = new List<string> { description };
            toolTipLines.AddRange(choiceNotes.Select((note, index) => $"{index + 1}. {note}"));
            ToolTipService.SetToolTip(card, string.Join(Environment.NewLine, toolTipLines));

            var definition = FunctionDefinitionRegistry.For(FunctionTypeIds.Resolve(function));
            card.Click += async (_, _) =>
            {
                if (await TryCompleteMoveAssetAsync(new FunctionMoveItem(function.Id, function.Name)))
                {
                    return;
                }

                await ShowFunctionDetailPageAsync(function.Id);
            };
            card.PointerMoved += Card_PointerMoved;
            card.ContextRequested += Card_ContextRequested;
            card.RightTapped += Card_RightTapped;
            var menuItems = new List<MenuFlyoutItem>
            {
                GridViewItemFactory.CreateMenuItem("打开详情", async (_, _) => await ShowFunctionDetailPageAsync(function.Id)),
                GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveAsset(
                    new FunctionMoveItem(function.Id, function.Name), card))
            };
            if (!definition.AllLocked)
            {
                menuItems.Add(GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteFunctionAsync(function)));
            }

            card.ContextFlyout = GridViewItemFactory.CreateMenu(menuItems.ToArray());
            return card;
        }

        private Button CreateAddFunctionCard()
        {
            // 照零境那张新建卡**抄全**（用户 2026-10-17 指着零境的卡确认）：
            // 一枚居中加号、**不带文字**，用途靠 ToolTip 说 —— 零境那边也是
            // ToolTipService.ToolTip 写「新建文件夹」，卡面只有一个 +。
            var content = new FontIcon
            {
                FontSize = 20,
                Glyph = "\uE710",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var card = CardShell.CreateFlatCard(null, content);
            card.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToolTipService.SetToolTip(card, "新建函数");
            card.Click += async (_, _) => await ShowFunctionDetailPageAsync(null, isNew: true);
            return card;
        }

        private Button CreateCharacterFilterCard(CharacterFilterEntry filter, int index)
        {
            var canEdit = !CharacterFilterService.IsEmpty(filter);
            // 换到新卡片外壳（用户 2026-10-17 看到的那排"白框"就是这张旧卡：
            // 220x92 的旧工厂 + 自绘内容）。现在 = 扁平卡 280x76：VFX 编号 + 备注。
            // Tag 仍然是 filter 本身 —— 旧拖拽处理器与新的「移动素材」都按它认卡片。
            var content = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    CardShell.CreateTitle($"VFX{index:00}"),
                    CardShell.CreateSubtitle(string.IsNullOrWhiteSpace(filter.Remark) ? "（空）" : filter.Remark)
                }
            };

            var card = CardShell.CreateFlatCard(filter, content);
            card.ContextFlyout = canEdit
                ? GridViewItemFactory.CreateMenu(
                    // 空滤镜（VFX00 固定为空）不给「移动素材」：把第 0 位挪走会把所有索引顶掉。
                    GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveAsset(filter, card)),
                    GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteCharacterFilterAsync(filter)))
                : null;
            return card;
        }

        private Button CreateAddCharacterFilterCard()
        {
            // 和新建函数卡同一条口径（用户 2026-10-17 确认过）：一枚居中加号、不带文字、用途走 ToolTip。
            var card = CardShell.CreateFlatCard(null, new FontIcon
            {
                FontSize = 20,
                Glyph = "\uE710",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            card.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToolTipService.SetToolTip(card, "新建角色滤镜");
            card.Click += async (_, _) => await AddCharacterFilterAsync();
            return card;
        }

        private GridViewItem CreateAudioCard(AudioAssetKind kind, string musicPath)
        {
            return AssetCardFactory.CreateCard(
                220,
                92,
                AssetCardContentFactory.CreateIconAssetCardContent(
                    Symbol.Audio,
                    Path.GetFileNameWithoutExtension(musicPath)),
                musicPath,
                (_, _) =>
                {
                    PlaySelectionSound();
                    _ = ShowBgmDetailPageAsync(musicPath, kind);
                },
                GridViewItemFactory.CreateMenu(
                    GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameAudioAsync(kind, musicPath)),
                    GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceAudioAsync(kind, musicPath)),
                    GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteAudioAsync(kind, musicPath))));
        }

    }
}
