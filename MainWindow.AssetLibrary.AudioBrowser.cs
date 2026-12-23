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
using GalExcleTools.Controls;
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

        /// <summary>
        /// 音频三类（音乐 / 环境音 / 特殊音效）铺进浏览器：扁平卡（音符图标 + 文件名）。
        /// 点击进详情页、右键菜单按 kind 分发；顺序调整会同步到剧情索引。
        /// </summary>
        private void FillAssetBrowserWithAudio(Controls.AssetBrowser browser, AudioAssetKind kind, AssetLibraryInfo assetLibrary)
        {
            var displayName = AudioAssetService.GetDisplayName(kind);
            var folderPath = GetAudioFolderPath(assetLibrary, kind);
            var readWatch = Stopwatch.StartNew();
            // 清理被忽略的旁挂文件，避免其进入音频卡片与计数。
            AudioAssetService.DeleteIgnoredSidecarFiles(kind, folderPath);
            var orderedPaths = AudioAssetService.GetFilePaths(folderPath);
            var readMilliseconds = readWatch.ElapsedMilliseconds;
            AppendLog(LogKind.Info, $"已加载{displayName}：{orderedPaths.Count} 个文件。");
            SetAssetLibraryPath(folderPath);
            // 移动素材：读取当前类路径列表，并由 ApplyAudioOrderAsync 按 kind 落位。
            ConfigureMoveAsset(
                () => AudioAssetService.GetFilePaths(GetAudioFolderPath(assetLibrary, kind)).Cast<object>().ToList(),
                items => ApplyAudioOrderAsync(kind, items.Cast<string>().ToList()));

            var categoryKey = GetAudioCategoryKey(kind);
            var variantsExpanded = IsVariantsExpanded(categoryKey);
            var groupWatch = Stopwatch.StartNew();
            var groups = variantsExpanded
                ? orderedPaths.Select(path => AssetVariantGroup.Single(path)).ToList()
                : AssetVariantGroupingService.BuildGroups(
                    orderedPaths,
                    path => AudioAssetService.ParseFileName(kind, path).Remark);
            var groupMilliseconds = groupWatch.ElapsedMilliseconds;

            var buildWatch = Stopwatch.StartNew();
            var cards = new List<object>();
            var variantGroupCount = 0;
            foreach (var group in groups)
            {
                if (group.IsVariantGroup)
                {
                    variantGroupCount++;
                }

                var path = group.CoverPath;
                // 和立绘卡同一套读法：上面中文备注，下面小字"代号 · 英文"。
                var (cardTitle, cardSubtitle) = AudioAssetService.BuildCardText(kind, path);
                var titleStack = new StackPanel
                {
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        CardShell.CreateTitle(group.IsVariantGroup ? group.Key : cardTitle),
                        CardShell.CreateSubtitle(
                            group.IsVariantGroup ? $"{group.Paths.Count} 个版本" : cardSubtitle)
                    }
                };
                var content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new FontIcon
                        {
                            FontSize = 16,
                            Glyph = "\uE8D6",
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        titleStack
                    }
                };

                var card = CardShell.CreateFlatCard(group, content);
                if (variantsExpanded || !group.IsVariantGroup)
                {
                    // 展开模式，或本来就只有一条：单张音频保持原来的右键四项、移动、详情全目录翻页。
                    AttachAudioCardInteractions(card, kind, path);
                }
                else
                {
                    // 只有真正的差分组才是组入口，单张不在这里。
                    AttachVariantCardInteractions(
                        card,
                        group,
                        coverPath => _ = ShowBgmDetailPageAsync(coverPath, kind),
                        categoryKey);
                }

                cards.Add(card);
            }

            cards.Add(CreateAddAudioPlaceholderCard(kind));
            var buildMilliseconds = buildWatch.ElapsedMilliseconds;
            var setCardsWatch = Stopwatch.StartNew();
            browser.SetCards(cards);
            // 缓存条目按文件名索引：改名 / 删除移位漏迁留下的孤儿在后台按指纹认领，避免阻塞铺卡。
            _ = ReconcileAudioCacheAsync(assetLibrary, kind, folderPath, orderedPaths);
            AppendLog(
                LogKind.Info,
                $"[性能] {displayName}分类：读目录+清旁挂 {readMilliseconds} ms / 分组 {groupMilliseconds} ms / 建卡 {buildMilliseconds} ms / SetCards {setCardsWatch.ElapsedMilliseconds} ms（{orderedPaths.Count} 个文件，{cards.Count} 张卡，{variantGroupCount} 个差分组合）");
        }

        private static string GetAudioCategoryKey(AudioAssetKind kind) => kind switch
        {
            AudioAssetKind.Music => "music",
            AudioAssetKind.Ambient => "ambient",
            _ => "soundeffects"
        };

        private bool IsCurrentAudioCategory(AudioAssetKind kind)
            => string.Equals(
                _currentAssetCategoryKey,
                GetAudioCategoryKey(kind),
                StringComparison.OrdinalIgnoreCase);

        private async Task ReconcileAudioCacheAsync(
            AssetLibraryInfo assetLibrary,
            AudioAssetKind kind,
            string folderPath,
            IReadOnlyList<string> filePaths)
        {
            var displayName = AudioAssetService.GetDisplayName(kind);
            var watch = Stopwatch.StartNew();
            try
            {
                var recovered = await Task.Run(() => BgmLoudnessCacheService.ReconcileFolder(
                    assetLibrary.Path,
                    displayName,
                    folderPath,
                    filePaths));
                if (recovered > 0)
                {
                    AppendLog(LogKind.Info, $"响度缓存按指纹找回 {recovered} 条（{displayName}）。");
                }

                AppendLog(
                    LogKind.Info,
                    $"[性能] 音频缓存对账：{displayName} {watch.ElapsedMilliseconds} ms（{recovered} 条）");
            }
            catch (Exception error)
            {
                ToolboxLog.Warn($"音频缓存对账失败：{displayName}", error);
            }
        }

        /// <summary>
        /// 单张音频卡的交互：点开详情 / 移动落位；右键菜单延迟到首次悬停或获得焦点时才创建，
        /// 避免进入特殊音效分类时一次把几十张卡的 4–5 个菜单项全建出来（同背景图 / 道具的做法）。
        /// </summary>
        private void AttachAudioCardInteractions(Button card, AudioAssetKind kind, string path)
        {
            card.Click += async (_, _) =>
            {
                if (await TryCompleteMoveAssetAsync(path))
                {
                    return;
                }

                PlaySelectionSound();
                await ShowBgmDetailPageAsync(path, kind);
            };
            card.PointerMoved += Card_PointerMoved;
            card.ContextRequested += Card_ContextRequested;
            card.RightTapped += Card_RightTapped;

            void EnsureContextMenu()
            {
                if (IsMovingAsset || card.ContextFlyout is not null)
                {
                    return;
                }

                card.ContextFlyout = CreateAudioCardMenu(card, kind, path);
            }

            card.PointerEntered += (_, _) => EnsureContextMenu();
            card.GotFocus += (_, _) => EnsureContextMenu();
            card.ContextRequested += (_, _) => EnsureContextMenu();
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
                card,
                Path.GetFileNameWithoutExtension(path));
        }

        private MenuFlyout CreateAudioCardMenu(Button card, AudioAssetKind kind, string path)
        {
            var menuItems = new List<MenuFlyoutItem>
            {
                GridViewItemFactory.CreateMenuItem("重命名", async (_, _) => await RenameAudioAsync(kind, path)),
                GridViewItemFactory.CreateMenuItem("移动素材", (_, _) => BeginMoveAsset(path, card)),
                GridViewItemFactory.CreateMenuItem("替换素材", async (_, _) => await ReplaceAudioAsync(kind, path)),
                GridViewItemFactory.CreateMenuItem("删除", async (_, _) => await DeleteAudioAsync(kind, path))
            };
            if (kind == AudioAssetKind.SoundEffect)
            {
                // 副本插入在源文件后面；Scene_n 是位置索引，所以复制后要整体重排 + 同步剧情。
                menuItems.Insert(1, GridViewItemFactory.CreateMenuItem(
                    "创建副本",
                    async (_, _) => await DuplicateSoundEffectAsync(path)));
            }

            return GridViewItemFactory.CreateMenu(menuItems.ToArray());
        }

        private Button CreateAddAudioPlaceholderCard(AudioAssetKind kind)
        {
            var content = new FontIcon
            {
                FontSize = 20,
                Glyph = "\uE710",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var card = CardShell.CreateFlatCard(null, content);
            card.HorizontalContentAlignment = HorizontalAlignment.Center;
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(
                card,
                $"新建{AudioAssetService.GetDisplayName(kind)}占位（复制 SoundAir 静音音频，之后用替换素材实装）");
            card.Click += async (_, _) =>
            {
                if (IsMovingAsset)
                {
                    CancelMoveAsset();
                    return;
                }

                await AddAudioPlaceholderAsync(kind);
            };
            return card;
        }
    }
}
