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
        private void StoryEditorCanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                element.Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
                };
            }

            UpdateStoryItemImageBounds(e.NewSize.Width, e.NewSize.Height);
        }

        /// <summary>
        /// 道具图的大小上限：画布的 **1/3**（用户 2026-12-05 口径）。
        ///
        /// <para>编辑器这边只要能看出"有个道具图出现了"就够，不必按引擎里的实际尺寸还原 ——
        /// 道具图原图是 2560×1440 的整屏图，照原比例铺出来会把立绘和背景全盖掉。
        /// 压到 1/3 之后它是一张小图浮在中间，既不挡内容又一眼能看见。</para>
        ///
        /// <para>用 MaxWidth/MaxHeight + Uniform：宽高各自封顶，图片按自身比例缩，
        /// 不会被拉变形。容器尺寸变了要重算，所以挂在 SizeChanged 上。</para>
        /// </summary>
        private void UpdateStoryItemImageBounds(double hostWidth, double hostHeight)
        {
            if (StoryItemImage is null || hostWidth <= 0 || hostHeight <= 0)
            {
                return;
            }

            StoryItemImage.MaxWidth = hostWidth / 3;
            StoryItemImage.MaxHeight = hostHeight / 3;
        }

        private async Task RefreshStoryPreviewAsync()
        {
            var hotPath = Stopwatch.StartNew();
            _storyPreviewRefreshCancellation?.Cancel();
            _storyPreviewRefreshCancellation?.Dispose();
            var cancellation = new CancellationTokenSource();
            _storyPreviewRefreshCancellation = cancellation;
            var cancellationToken = cancellation.Token;
            if (_storyRows.Count == 0)
            {
                return;
            }

            var row = _storyRows[_currentStoryRowIndex].Clone();
            try
            {
                // ⚠️ **并发解码，别串行 await。**
                // 实测（2026-11-24 日志，7 个章节）：一次预览刷新 60–663 ms，
                // 其中 85–95% 是单张图解码（60–425 ms，冷启动背景 1.8 s），而一行常要 3~6 张。
                // WIC 的解码本来就在后台线程跑，串行 await 等于把并行度白白丢掉：
                // 三张 200 ms 的图串起来是 600 ms，并发起来只等最慢的那张。
                //
                // 各立绘位/说话人/背景互不相干（各自刷自己的 Border / Image），
                // 所以可以一起起跑；取消仍然靠同一个 token —— 后一次刷新会取消前一次，
                // 被取消的那几路在各自的 ThrowIfCancellationRequested 处退出，不会画到新句上。
                var backgroundTask = SetStoryBackgroundAsync(
                    ParseInt(row.Get("BGindex")),
                    cancellationToken);
                // 道具图：显示的**是第几张**要从前缀状态表查（有状态，不能只看本句）。
                var itemTask = SetStoryItemPreviewAsync(
                    _storyPersistentState.GetVisibleItemIndex(_storyRows, _currentStoryRowIndex),
                    cancellationToken);
                var speakerTask = SetStorySpeakerPreviewAsync(
                    row.Get("TalkChar"),
                    ParseInt(row.Get("TalkBody")),
                    ParseInt(row.Get("TalkFace")),
                    ParseInt(row.Get("TalkAdorn")),
                    ParseInt(row.Get("TalkVfx")),
                    cancellationToken);
                await Task.WhenAll(
                    backgroundTask,
                    itemTask,
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot1, 1, row, cancellationToken),
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot2, 2, row, cancellationToken),
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot3, 3, row, cancellationToken),
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot4, 4, row, cancellationToken),
                    RefreshStoryCharacterSlotAsync(StoryCharacterSlot5, 5, row, cancellationToken),
                    speakerTask);
                cancellationToken.ThrowIfCancellationRequested();
                UpdateStoryCharacterSlotLayout();
                // ⚠️ **工具栏不在这里刷。**
                // 「本句检查器」里的背景 / BGM / 环境音 / 函数 / 分支由 LoadStoryRowIntoUi 同步刷
                // （换句、撤销、重做、换小节都走那条）；会改到这些字段的编辑路径
                // （换素材、连续更换、函数增删、选项编辑、粘贴）也都各自显式调了
                // UpdateStoryToolbarCurrentInfo。挂在这儿就会刷两遍 —— 这个函数连
                // "改个字、切个图层"都会走，而一遍就是 3 次目录枚举 + 一次函数目录解析。
                //
                // 例外：「说话人」分区（角色 / 服装 / 表情 / 滤镜）**挂在下面单独刷**。
                // 它只读一个角色的三个图层目录，角色解析还走缓存，成本远小于整个检查器；
                // 而改服装 / 表情 / 滤镜的路径有十几条（右键、快捷键、连续更换、粘贴…），
                // 一条条去加 UpdateStorySpeakerInspector 必漏 —— 2026-12-04 用户报的
                // 「改了参数右栏不刷新」就是这么来的。
                UpdateStorySpeakerInspector();
                UpdateStoryPersistingFunctionsInspector();
                _storyEditorViewModel.AssetStatusText = _currentStoryAssetLibrary is null
                    ? "当前项目未关联素材库。"
                    : $"素材库：{_currentStoryAssetLibrary.Name} | 立绘：{(ShowFullCharacterArtCheckBox?.IsChecked == true ? "完整" : "上半身")}";
                // 当前这一句画完了，顺手把前后两句的立绘预热上（见 ScheduleStoryPreviewPreload）。
                ScheduleStoryPreviewPreload();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }

            LogStoryHotPath("预览刷新", hotPath);
        }

        /// <summary>
        /// 刷新「道具图」那张预览图（2026-12-05）。
        ///
        /// <para><b>为什么不能只看本句的 Custom</b>：道具图是**有状态**的 ——
        /// 第 50 句写了 <c>ItemShow_3</c>，第 51 句什么都没写，图仍然要挂在屏幕上，
        /// 直到某句写了 <c>ItemOFF</c>。所以下标从前缀状态表查
        /// （<see cref="StoryPersistentStateService.GetVisibleItemIndex"/>），
        /// 和 BGM 暂停、转场模式同一套口径。</para>
        /// </summary>
        private async Task SetStoryItemPreviewAsync(int visibleItemIndex, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 没有要显示的道具 → 收起来。
            // ⚠️ 和背景 / 立绘一样，**key 只在真正画成功之后才记**，
            // 否则快速切句时解码被取消，key 却是新的，下次会误判成"已经画过了"。
            //
            // 收起来这一步**不设条件**：key 可能是 null（从没显示过）、空串、或上一张图的路径，
            // 三种都该落到"没有图"这个状态。以前套了个 `!= string.Empty` 的判断，
            // 漏掉一种就得再排查半天 —— 清理本来就是幂等的，直接做。
            if (_currentStoryAssetLibrary is null || visibleItemIndex < 0)
            {
                StoryItemImage.Visibility = Visibility.Collapsed;
                StoryItemImage.Source = null;
                _storyItemPreviewKey = string.Empty;
                return;
            }

            var props = ImageSetService.GetFilePaths(GetPropImageFolderPath(_currentStoryAssetLibrary));
            if (visibleItemIndex >= props.Count)
            {
                StoryItemImage.Visibility = Visibility.Collapsed;
                StoryItemImage.Source = null;
                _storyItemPreviewKey = string.Empty;
                return;
            }

            var path = props[visibleItemIndex];
            if (string.Equals(_storyItemPreviewKey, path, StringComparison.OrdinalIgnoreCase) &&
                StoryItemImage.Source is not null)
            {
                return;
            }

            await LoadStoryPreviewImageAsync(StoryItemImage, path, StoryItemPreviewDecodeWidth, cancellationToken);
            // 尺寸上限兜一次：SetStoryItemPreviewAsync 可能早于第一次 SizeChanged 跑，
            // 那时 MaxWidth/MaxHeight 还是默认的无穷大，图会按原尺寸铺满整屏闪一下。
            UpdateStoryItemImageBounds(StoryEditorCanvasHost.ActualWidth, StoryEditorCanvasHost.ActualHeight);
            StoryItemImage.Visibility = Visibility.Visible;
            _storyItemPreviewKey = path;
        }

        private async Task SetStoryBackgroundAsync(
            int index,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_currentStoryAssetLibrary is null)
            {
                if (_storyBackgroundPreviewKey != string.Empty)
                {
                    StoryBackgroundImage.Source = null;
                    _storyBackgroundPreviewKey = string.Empty;
                }

                return;
            }

            var backgrounds = ImageSetService.GetFilePaths(GetBackgroundFolderPath(_currentStoryAssetLibrary));
            var resolvedIndex = ResolveStoryAssetIndex(index, backgrounds.Count);
            if (resolvedIndex is null)
            {
                if (_storyBackgroundPreviewKey != string.Empty)
                {
                    StoryBackgroundImage.Source = null;
                    _storyBackgroundPreviewKey = string.Empty;
                }

                return;
            }

            var path = backgrounds[resolvedIndex.Value];
            if (string.Equals(_storyBackgroundPreviewKey, path, StringComparison.OrdinalIgnoreCase) &&
                StoryBackgroundImage.Source is not null)
            {
                return;
            }

            // ⚠️ **刷新被取消时，绝不能让 key 先落地**（2026-12-04 用户报的"切快了素材不换"）。
            //
            // 原来这两行是反的：先把 key 写成新路径，再 await 解码。
            // 而快速切句时 `RefreshStoryPreviewAsync` 会取消上一次的 token，
            // 解码在 `ThrowIfCancellationRequested` 处退出 —— **图没换，key 却已经记成新路径**。
            // 下次再回到这一句：key 相同、Source 又不为 null（还是上一张旧图），
            // 于是直接 return，背景永远停在错的那张，只有切到"背景不同的另一句"才恢复。
            //
            // 正确顺序：**先画成功，再记 key**。取消了就什么都不记，下次自然会重画。
            await LoadStoryPreviewImageAsync(StoryBackgroundImage, path, StoryBackgroundPreviewDecodeWidth, cancellationToken);
            _storyBackgroundPreviewKey = path;
        }

        /// <summary>
        /// 立绘预加载：当前句停稳之后，把**上一句 / 下一句**用到的立绘先在后台解码进
        /// <c>_storyPreviewImageCache</c>，这样按 ←/→ 或鼠标侧键切过去时是命中缓存、立刻出图。
        ///
        /// 【为什么值得做】实测（你那份素材库）：
        ///   · 单张大图首次解码 50–95 ms（DecodePixelWidth=1280，PNG 必须整张解出来再缩放）；
        ///   · 第三章 533 行里，相邻两句**立绘组合不同**的占 54%（532 次切换里 289 次），
        ///     每次要解 2–6 张 → 一次切句 0.1–0.6 秒的"图慢半拍"。
        /// 路径在**排程时**（UI 线程、很便宜：查角色已走缓存、列目录 0.04 ms）就先算好，
        /// 异步那段只负责解码 —— 免得排队期间用户换了句、拿着旧状态乱解。
        /// 解码本身是 WIC 在后台线程做的（SetSourceAsync），所以不会把 UI 卡住。
        ///
        /// 【边界】只预热相邻两句、只预热立绘（不含背景图）：缓存上限 48 张、
        /// 每张 1280px 位图约 5 MB，预加载太多会把有用的挤出去、也白占内存。
        /// </summary>
        private void ScheduleStoryPreviewPreload()
        {
            var paths = CollectStoryPreviewPreloadPaths();
            if (paths.Count == 0)
            {
                return;
            }

            _storyPreviewPreloadCancellation?.Cancel();
            _storyPreviewPreloadCancellation?.Dispose();
            var cancellation = new CancellationTokenSource();
            _storyPreviewPreloadCancellation = cancellation;
            _ = PreloadStoryPreviewImagesAsync(paths, cancellation.Token);
        }

        private List<string> CollectStoryPreviewPreloadPaths()
        {
            var paths = new List<string>();
            if (_currentStoryAssetLibrary is null || _storyRows.Count == 0)
            {
                return paths;
            }

            foreach (var offset in new[] { 1, -1 })
            {
                var index = _currentStoryRowIndex + offset;
                if (index < 0 || index >= _storyRows.Count)
                {
                    continue;
                }

                var row = _storyRows[index];
                AddStorySlotPreviewPaths(row, "Talk", paths);
                var visibleSlots = GetVisibleStoryCharacterSlotCount();
                for (var slotIndex = 1; slotIndex <= visibleSlots; slotIndex++)
                {
                    AddStorySlotPreviewPaths(row, slotIndex.ToString(CultureInfo.InvariantCulture), paths);
                }
            }

            // 鼠标停着的那一位：把它**相邻索引**的图层也预热上。
            // 用户是按 A/D/Z/C/Q/E 一路翻着挑的（日志里那种连按），
            // 预热 ±1 之后"下一张"基本都命中缓存，只有这一串里的第一下要等解码。
            if (_hoveredStoryCharacterSlotIndex is int hoveredSlot)
            {
                AddStorySlotNeighborPreviewPaths(_storyRows[_currentStoryRowIndex], hoveredSlot, paths);
            }

            return paths;
        }

        /// <summary>这一位当前索引 ±1 的图层路径（给"连按切换"预热用）。</summary>
        private void AddStorySlotNeighborPreviewPaths(StoryRow row, int slotIndex, List<string> paths)
        {
            var columnSuffix = slotIndex == 0 ? "Talk" : slotIndex.ToString(CultureInfo.InvariantCulture);
            var characterFieldName = slotIndex == 0 ? "TalkChar" : $"Chara{columnSuffix}";
            var character = ResolveStoryCharacter(row.Get(characterFieldName));
            if (character is null)
            {
                return;
            }

            foreach (var (layerKind, columnName) in new[]
            {
                (CharacterLayerKind.Cloth, $"Body{columnSuffix}"),
                (CharacterLayerKind.Face, $"Face{columnSuffix}"),
                (CharacterLayerKind.Adorn, $"Adorn{columnSuffix}")
            })
            {
                var currentIndex = ParseInt(row.Get(columnName));
                foreach (var delta in new[] { 1, -1 })
                {
                    // GetStoryLayerPath 自己管装饰的偏移与越界（越界返回 null）。
                    var path = CharacterLayerAssetService.GetStoryLayerPath(character, layerKind, currentIndex + delta);
                    if (IsPreviewableImagePath(path) && !paths.Contains(path!))
                    {
                        paths.Add(path!);
                    }
                }
            }
        }

        /// <summary>把这一行某一位会用到的立绘图片路径收进来（<paramref name="columnSuffix"/> 是 "Talk" 或 "1"~"5"）。</summary>
        private void AddStorySlotPreviewPaths(StoryRow row, string columnSuffix, List<string> paths)
        {
            var characterFieldName = columnSuffix == "Talk" ? "TalkChar" : $"Chara{columnSuffix}";
            var character = ResolveStoryCharacter(row.Get(characterFieldName));
            if (character is null)
            {
                return;
            }

            var candidates = new[]
            {
                CharacterLayerAssetService.GetStoryLayerPath(character, CharacterLayerKind.Cloth, ParseInt(row.Get($"Body{columnSuffix}"))),
                CharacterLayerAssetService.GetStoryLayerPath(character, CharacterLayerKind.Face, ParseInt(row.Get($"Face{columnSuffix}"))),
                CharacterLayerAssetService.GetStoryLayerPath(character, CharacterLayerKind.Adorn, ParseInt(row.Get($"Adorn{columnSuffix}")))
            };

            foreach (var path in candidates)
            {
                if (IsPreviewableImagePath(path) && !paths.Contains(path!))
                {
                    paths.Add(path!);
                }
            }
        }

        private async Task PreloadStoryPreviewImagesAsync(List<string> paths, CancellationToken cancellationToken)
        {
            try
            {
                // 停一下再开始：连续翻页时每一页都会取消上一次预加载，
                // 所以这条只在"用户停在这一句上"时才真的跑。
                await Task.Delay(StoryPreviewPreloadDelay, cancellationToken);
                foreach (var path in paths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // 预热的是立绘图层（宽度和渲染那条一致），键要带上解码宽度。
                    var cacheKey = GetStoryPreviewImageCacheKey(path, StoryCharacterPreviewDecodeWidth);
                    if (_storyPreviewImageCache.ContainsKey(cacheKey))
                    {
                        continue;
                    }

                    await GetCachedStoryPreviewImageAsync(path, StoryCharacterPreviewDecodeWidth, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // 预加载纯属加速：失败就当没做，绝不冒泡到界面。
            }
        }

        /// <summary>
        /// 刷新一个立绘位（1~5 号位，列名就是 Chara{n} / Body{n} / Face{n} / Adorn{n} / Vfx{n}）。
        ///
        /// ⚠️ **折叠着的位直接跳过。** 4 / 5 号位默认是收起来的，但以前照样按行数据
        /// 去查素材、解码图片 —— 一次刷新最多白解 6 张图（每张实测 50–95 ms）。
        /// 跳过的位不写预览 key，所以等它被展开时（key 里含可见位数量）会自己重建。
        /// </summary>
        private async Task RefreshStoryCharacterSlotAsync(
            Border slot,
            int slotIndex,
            StoryRow row,
            CancellationToken cancellationToken)
        {
            if (slot.Visibility != Visibility.Visible)
            {
                return;
            }

            await SetStoryCharacterSlotAsync(
                slot,
                slotIndex,
                row.Get($"Chara{slotIndex}"),
                ParseInt(row.Get($"Body{slotIndex}")),
                ParseInt(row.Get($"Face{slotIndex}")),
                ParseInt(row.Get($"Adorn{slotIndex}")),
                ParseInt(row.Get($"Vfx{slotIndex}")),
                cancellationToken);
        }

        private async Task SetStoryCharacterSlotAsync(Border slot, int slotIndex, string characterName, int bodyIndex, int faceIndex, int adornIndex, int vfxIndex, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            slot.Tag = slotIndex;
            // 下面这三样每次预览刷新都会走到，但**内容从不改变**：画笔是常量、
            // 右键菜单只跟 slotIndex 有关。以前每刷一次就给 6 个位重新 new 一遍
            // （画笔 + 一个 MenuFlyout + 5 个 MenuFlyoutItem + 5 个 lambda），
            // 编辑时那是每秒好几次的白活，还顺带让合成器反复失效。
            if (!ReferenceEquals(slot.Background, StorySlotIdleBrush))
            {
                slot.Background = StorySlotIdleBrush;
            }

            if (slot.ContextFlyout is null)
            {
                slot.ContextFlyout = CreateStoryCharacterSlotMenu(slotIndex);
            }

            slot.PointerMoved -= StoryCharacterSlot_PointerMoved;
            slot.PointerExited -= StoryCharacterSlot_PointerExited;
            slot.PointerMoved += StoryCharacterSlot_PointerMoved;
            slot.PointerExited += StoryCharacterSlot_PointerExited;
            ClipPreviewBorderToBounds(slot);
            // 立绘位统一走"合成预览"这条路（SetStoryCharacterPreviewAsync 自己带 previewKey 去重）。
            // 这里原来还留着一套旧的"一位一个 Grid、逐层加 Image"的实现，被
            // `var useUnifiedPreview = true;` 挡住永远走不到 —— 顺手删掉：它每次刷新
            // 都会先白建一个 Grid，还占着一版容易改错的口径（分层兼容性只在前者里做）。
            await SetStoryCharacterPreviewAsync(
                slot,
                characterName,
                bodyIndex,
                faceIndex,
                adornIndex,
                vfxIndex,
                $"{slotIndex}号位",
                false,
                cancellationToken);
        }

        private async Task SetStorySpeakerPreviewAsync(string characterName, int bodyIndex, int faceIndex, int adornIndex, int vfxIndex, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StorySpeakerPreviewSlot.Tag = 0;
            if (StorySpeakerPreviewSlot.ContextFlyout is null)
            {
                StorySpeakerPreviewSlot.ContextFlyout = CreateStorySpeakerSlotMenu();
            }
            StorySpeakerPreviewSlot.PointerMoved -= StoryCharacterSlot_PointerMoved;
            StorySpeakerPreviewSlot.PointerExited -= StoryCharacterSlot_PointerExited;
            StorySpeakerPreviewSlot.PointerMoved += StoryCharacterSlot_PointerMoved;
            StorySpeakerPreviewSlot.PointerExited += StoryCharacterSlot_PointerExited;
            ClipPreviewBorderToBounds(StorySpeakerPreviewSlot);

            await SetStoryCharacterPreviewAsync(
                StorySpeakerPreviewSlot,
                characterName,
                bodyIndex,
                faceIndex,
                adornIndex,
                vfxIndex,
                "说话人",
                true,
                cancellationToken);
        }

        private async Task SetStoryCharacterPreviewAsync(
            Border slot,
            string characterName,
            int bodyIndex,
            int faceIndex,
            int adornIndex,
            int vfxIndex,
            string positionLabel,
            bool compact,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var showFull = ShowFullCharacterArtCheckBox?.IsChecked == true;
            var previewSlotIndex = slot.Tag is int tagIndex ? tagIndex : -1;
            // 绑定状态也进 key：主角色被删 / 被找回来时，角色的代号和图号可能一个都没变，
            // 只有"绑得上"变成"绑不上"（或反过来）—— 不带上它就不会重画，
            // 会一直显示旧的那块"绑定失效"标签（或该有的提示出不来）。
            var brokenLinkMarker = IsStoryCharacterLinkBroken(ResolveStoryCharacter(characterName)) ? "1" : "0";
            var previewKey = string.Join(
                "|",
                characterName,
                bodyIndex,
                faceIndex,
                adornIndex,
                vfxIndex,
                positionLabel,
                compact,
                showFull,
                brokenLinkMarker,
                GetVisibleStoryCharacterSlotCount());
            if (_storyCharacterPreviewKeys.TryGetValue(previewSlotIndex, out var existingKey) &&
                string.Equals(existingKey, previewKey, StringComparison.Ordinal) &&
                slot.Child is not null)
            {
                return;
            }

            // ⚠️ **别在这里就写 key**（2026-12-04 修"切快了素材不换"）。
            //
            // 原来这行在 await 之前：先把 key 记成新的，再去解码。
            // 快速切句时 token 被取消，解码抛 OperationCanceledException 退出 ——
            // 图还是旧的，key 却已经是新的。下次回到这一句：key 相同 + Child 非 null，
            // 直接 return，立绘永远停在错的那套，只有切到"立绘不同的另一句"才恢复。
            // 表现就是"慢慢点正常、点快了就不换"。
            //
            // 正确做法：**整个这一格画完之后**再记 key。
            // 中途被取消时用 try/finally 把半成品清掉（否则会留下一个只有标签的空格子，
            // 而 Child 非 null 又会让下一次误判成"已经画过"）。
            var grid = new Grid();
            slot.Child = grid;

            var character = ResolveStoryCharacter(characterName);
            var displayName = character?.Name ?? (string.IsNullOrWhiteSpace(characterName) ? "无角色" : characterName);
            var filterName = character is null ? null : ResolveStoryCharacterFilterName(vfxIndex);
            // 表情 / 装饰的路径列表在这里就取好：标签要显示它们的**名字**，画图要它们的**路径**，
            // 分开调会把同一个目录枚举两遍 —— 而这是每次编辑、每次切句都要走的路。
            List<string> facePaths = character is null ? [] : CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Face);
            List<string> adornPaths = character is null ? [] : CharacterLayerAssetService.GetLayerPaths(character, CharacterLayerKind.Adorn);
            // 别名绑不上目标（主角色被删/改了代号）时，预览里就是一片空白 ——
            // 必须和"这位本来就没填角色"区分开，否则用户以为是自己填错了。
            var brokenLink = character is null ? null : DescribeStoryCharacterBrokenLink(character);
            var label = CreateStoryCharacterPreviewLabel(
                displayName,
                positionLabel,
                compact,
                BuildStoryCharacterPreviewDetailLines(facePaths, faceIndex, adornPaths, adornIndex, filterName),
                brokenLink is not null);

            if (_currentStoryAssetLibrary is null || string.IsNullOrWhiteSpace(characterName) || character is null)
            {
                // label 在说话人那一格是 null（那格不显示文字），主视口才会有。
                if (label is not null)
                {
                    grid.Children.Add(label);
                }
                else if (brokenLink is not null)
                {
                    // 说话人那一格虽然没有文字标签，但"绑定失效"必须还能看出来 ——
                    // 否则右栏说绑定断了、预览却和"没配角色"一模一样。
                    grid.Children.Add(CreateBrokenLinkBadge());
                }

                // 这种情况没有图要解，画完就是画完，可以立刻记 key。
                _storyCharacterPreviewKeys[previewSlotIndex] = previewKey;
                return;
            }

            var bodyPath = CharacterLayerAssetService.GetStoryLayerPath(character, CharacterLayerKind.Cloth, bodyIndex);
            var facePath = CharacterLayerAssetService.GetStoryLayerPath(facePaths, CharacterLayerKind.Face, faceIndex);
            var adornPath = CharacterLayerAssetService.GetStoryLayerPath(adornPaths, CharacterLayerKind.Adorn, adornIndex);
            var imagePaths = new[]
            {
                bodyPath,
                _characterLayerAssetService.IsCompatibleWithCloth(character, bodyPath, facePath, ComputeFileHash) ? facePath : null,
                _characterLayerAssetService.IsCompatibleWithCloth(character, bodyPath, adornPath, ComputeFileHash) ? adornPath : null
            };

            var completed = false;
            // 说话人卡按体型取景（2026-12-04）：锚点和系数都由"一个头"推出来，
            // 所以不同头身比的角色都能看到脸。主视图仍用固定值。
            var headFraming = compact
                ? GetStorySpeakerHeadFraming(character)
                : null;
            try
            {
                foreach (var imagePath in imagePaths.Where(IsPreviewableImagePath))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var image = new Image
                    {
                        Stretch = Stretch.Uniform,
                        VerticalAlignment = showFull ? VerticalAlignment.Bottom : VerticalAlignment.Stretch,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        RenderTransformOrigin = showFull
                            ? new Windows.Foundation.Point(0.5, 1.0)
                            : new Windows.Foundation.Point(
                                0.5,
                                headFraming?.AnchorY ?? StorySlotPreviewAnchorY)
                    };

                    var scale = GetStoryCharacterPreviewScale(compact, showFull, headFraming);
                    if (Math.Abs(scale - 1) > 0.01)
                    {
                        image.RenderTransform = new CompositeTransform
                        {
                            ScaleX = scale,
                            ScaleY = scale
                        };
                    }

                    grid.Children.Add(image);
                    await LoadStoryPreviewImageAsync(image, imagePath!, StoryCharacterPreviewDecodeWidth, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (label is not null)
                {
                    grid.Children.Add(label);
                }

                completed = true;
            }
            finally
            {
                // 只有**整格画完**才记 key；被取消则把半成品撤掉，
                // 让下一次刷新看到 Child == null 时重新画。
                if (completed)
                {
                    _storyCharacterPreviewKeys[previewSlotIndex] = previewKey;
                }
                else
                {
                    _storyCharacterPreviewKeys.Remove(previewSlotIndex);
                    slot.Child = null;
                }
            }

        }

        /// <summary>
        /// 这个角色的别名绑定还成立吗。
        ///
        /// <para>两个调用点（预览 key 和标签）共用它，免得"判一次"和"画一次"两套口径 ——
        /// 那样迟早出现"key 说是好的、标签说断了"这种对不上的状态。</para>
        /// </summary>
        private bool IsStoryCharacterLinkBroken(CharacterInfo? character)
        {
            return character is not null && DescribeStoryCharacterBrokenLink(character) is not null;
        }

        /// <summary>别名绑不上时的那条提示；正常角色 / 独立角色返回 <c>null</c>。</summary>
        private string? DescribeStoryCharacterBrokenLink(CharacterInfo character)
        {
            return StoryCharacterAvailabilityService.DescribeBrokenLink(
                character,
                code => _currentStoryAssetLibrary is null
                    ? null
                    : _characterWorkspaceService.FindCharacterByCode(_currentStoryAssetLibrary, code));
        }

        /// <summary>
        /// 主视口立绘提示框的「下面几行」：表情 / 装饰 / 滤镜。
        ///
        /// <para>都是「有才显示」：这三层在剧情里本来就是可选的（装饰 0 = 无装饰，
        /// 滤镜 0 = 无滤镜），写一堆「—」只会把框撑大、挡住立绘。</para>
        ///
        /// <para>索引语义和 <see cref="CharacterLayerAssetService.GetStoryLayerDisplayName"/> 走同一份实现
        /// —— 装饰 1 起、其余 0 起这条差异只在那里写一次。</para>
        /// </summary>
        private static List<string> BuildStoryCharacterPreviewDetailLines(
            IReadOnlyList<string> facePaths,
            int faceIndex,
            IReadOnlyList<string> adornPaths,
            int adornIndex,
            string? filterName)
        {
            var lines = new List<string>();

            var faceName = CharacterLayerAssetService.GetStoryLayerDisplayName(facePaths, CharacterLayerKind.Face, faceIndex);
            if (!string.IsNullOrWhiteSpace(faceName))
            {
                lines.Add($"表情：{faceName}");
            }

            var adornName = CharacterLayerAssetService.GetStoryLayerDisplayName(adornPaths, CharacterLayerKind.Adorn, adornIndex);
            if (!string.IsNullOrWhiteSpace(adornName))
            {
                lines.Add($"装饰：{adornName}");
            }

            if (!string.IsNullOrWhiteSpace(filterName))
            {
                lines.Add($"滤镜：{filterName}");
            }

            return lines;
        }

        /// <summary>
        /// 立绘位上那块文字标签（顶部：几号位 / 名称 / 表情 / 装饰 / 滤镜）。
        ///
        /// <para><b>说话人那一格（<paramref name="compact"/>）返回 <c>null</c>：不显示任何文字</b>
        /// （用户 2026-12-04：「整个黑框包括文本都去掉，因为信息已经在右栏了」）。
        /// 右栏「本句 → 说话人」分区已经把角色 / 服装 / 表情 / 滤镜四行都列出来了，
        /// 这一格再叠一块黑底只会挡住脸，而且和右边重复。</para>
        ///
        /// <para>**主视口（1~5 号位）放在顶部**（用户 2026-12-05）：原来居中挡住脸，
        /// 顶上去之后人脸和身体都露出来了。第一行是位置、第二行是名称，
        /// 后面几行按需追加（见 <see cref="BuildStoryCharacterPreviewDetailLines"/>）。</para>
        /// </summary>
        private static Border? CreateStoryCharacterPreviewLabel(
            string displayName,
            string positionLabel,
            bool compact,
            IReadOnlyList<string> detailLines,
            bool brokenLink = false)
        {
            // 说话人那一格：信息已经在右栏分区里，这里什么都不放。
            if (compact)
            {
                return null;
            }

            var lines = new List<string> { positionLabel, displayName };
            lines.AddRange(detailLines);
            if (brokenLink)
            {
                lines.Add("绑定失效");
            }

            // 一行一个 TextBlock（而不是拼 "a\nb\nc"）：第一行（几号位）要小一号、
            // 名称要加粗，而 TextBlock 的 FontWeight / FontSize 是整块生效的。
            // 提示框是纯展示：**别拦鼠标**。拦了的话鼠标压在文字上就收不到
            // 立绘位的 PointerMoved —— 高亮不亮、快捷键也按不动（Tab 清空 / Ctrl+C 复制）。
            var stack = new StackPanel
            {
                Spacing = 1,
                IsHitTestVisible = false
            };
            for (var i = 0; i < lines.Count; i++)
            {
                var isPosition = i == 0;
                var isName = i == 1;
                var isBrokenBadge = brokenLink && i == lines.Count - 1;
                stack.Children.Add(new TextBlock
                {
                    Text = lines[i],
                    Foreground = isBrokenBadge
                        ? StoryPortraitLabelBrokenTextBrush
                        : StoryPortraitLabelTextBrush,
                    FontSize = isPosition ? 12 : 13,
                    FontWeight = isPosition || isName
                        ? Microsoft.UI.Text.FontWeights.SemiBold
                        : Microsoft.UI.Text.FontWeights.Normal,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    // 宽度上限：标签是居中自适应宽度，若不封顶，长文件名在窄格子里
                    // 会横向溢出被 Clip 切掉（5 号位一格只有一百多像素）。
                    // 封顶后到宽度就换行，标签自己长高，不会出格。
                    MaxWidth = 150
                });
            }

            return new Border
            {
                // 居中、宽度随内容（2026-12-05 用户：「标签不要平铺占满」）。
                //
                // 之前我把它改成 Stretch 拉满一条，理由是「5 号位每格只有一百多像素，
                // 居中会超出格子被 Clip 从两侧切掉」。但拉满之后每一格顶部都顶着一条
                // 贯穿整格的黑底，看着比切字更碍眼 —— 用户要的是小标签，不是横幅。
                //
                // 切字的风险交给下面 TextBlock 的 MaxWidth 兜：宽度有上限，
                // 到上限自然换行，不会再横向溢出。
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                // 上边距 28 是被编辑器标题栏逼出来的（2026-12-05 用户报「顶上有些遮挡」）：
                // 标题栏占 Row0 的 48px，而 3 号位那排格子的容器边距是 -24（见
                // UpdateStoryCharacterSlotLayout）—— 格子顶实际落在页面 y≈24，
                // 标签原来只让 8，顶到 y≈32，第一行（几号位，12px）正好被标题栏吃掉。
                // 28 让标签顶落到 y≈52，离标题栏 4px，第一行完整露出。
                //
                // ⚠️ 别想着改容器的 -24 来"腾地方"：那是立绘的取景位置，一动立绘就整体下沉。
                Margin = new Thickness(4, 28, 4, 0),
                Padding = new Thickness(8, 5, 8, 6),
                CornerRadius = new CornerRadius(6),
                Background = StoryPortraitLabelBackgroundBrush,
                BorderBrush = brokenLink ? StoryPortraitLabelBrokenBorderBrush : null,
                BorderThickness = brokenLink ? new Thickness(1) : new Thickness(0),
                IsHitTestVisible = false,
                Child = stack
            };
        }

        /// <summary>
        /// 说话人那一格专用的「绑定失效」小标。
        ///
        /// <para>那一格平时**不显示任何文字**（信息都在右栏），但绑定断了是例外：
        /// 主角色被删之后这格就是空的，如果和"没配角色"长得一模一样，
        /// 用户只会觉得"图没了"，不知道是绑定坏了。所以留一个极小的角标。</para>
        /// </summary>
        private static Border CreateBrokenLinkBadge()
        {
            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 2, 0),
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 60, 40, 10)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 230, 160, 60)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "绑定失效",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
                }
            };
        }

        private int GetVisibleStoryCharacterSlotCount()        {
            var count = 3;
            if (ShowCharacterSlot4CheckBox?.IsChecked == true)
            {
                count++;
            }

            if (ShowCharacterSlot5CheckBox?.IsChecked == true)
            {
                count++;
            }

            return count;
        }

        /// <summary>
        /// 立绘缩放的中心点（RenderTransformOrigin，0..1 相对图片元素本身）。
        ///
        /// <para><b>方向容易记反：值越小 = 镜头越靠上 = 人物在框里越靠下。</b>
        /// 可见区间 = <c>[y - y/scale, y + (1-y)/scale]</c>。</para>
        ///
        /// <para>⚠️ 主视图的锚点是一个常量，说话人卡的**不再是常量** ——
        /// 那一格按角色体型算（见 <see cref="GetStorySpeakerHeadFraming"/>），
        /// 因为不同头身比的头在画布上根本不是一个高度。两件事别混：
        /// 主视图是"头顶到腰"（和头身关系不大），说话人卡是"只看脸"（强依赖体型）。</para>
        /// </summary>
        private static readonly double StorySlotPreviewAnchorY = 0.34;

        /// <summary>
        /// 说话人小卡的取景：**按角色体型算**，不再写死（2026-12-04）。
        ///
        /// <para>那一格是 9 倍放大，可见高度约 1/9 ≈ 0.111 —— 差不多正好一个头。
        /// 而不同体型的头在画布上的位置差很多：</para>
        /// <list type="bullet">
        /// <item>青少年：头顶 0.233</item>
        /// <item>小学生：头顶 0.356</item>
        /// </list>
        /// <para>写死 0.23 的锚点，小学生体型只剩脖子以下，脸在画面之外（用户报的问题）。</para>
        ///
        /// <para>算法在 <see cref="StorySpeakerService.GetHeadFraming"/>：
        /// 头高 = (脚底 - 头顶) / 头身数，锚点放在头的中心。体型从角色记的
        /// <c>PortraitCanvas.ReferencePreset</c> 读；没记录的角色退回默认体型（原行为不变）。</para>
        /// </summary>
        private StorySpeakerHeadFraming GetStorySpeakerHeadFraming(CharacterInfo? character)
        {
            var presetId = character is null
                ? null
                : _characterWorkspaceService.GetPortraitCanvasProfile(character)?.ReferencePreset;
            return StorySpeakerService.GetHeadFraming(presetId, PortraitCanvasSpec.Height);
        }

        /// <summary>
        /// 立绘的显示缩放。
        ///
        /// <para>2026-12-04：立绘标准变了（画布 5282×4500，人物占比比旧素材小），
        /// 原来这组数显得人小。**只在这一组数字上放大 1.4 倍**，其它任何地方都不动 ——
        /// 之前我改了 Stretch、锚点、边距，绕了一大圈，反而不对。</para>
        ///
        /// <para>同一位上三层（服装/表情/装饰）共用同一个系数，所以调这里不会让脸和衣服错位。</para>
        /// </summary>
        /// <param name="headFraming">
        /// 说话人卡的体型取景（只有 compact 才非空）。见 <see cref="GetStorySpeakerHeadFraming"/>。
        /// </param>
        private double GetStoryCharacterPreviewScale(bool compact, bool showFull, StorySpeakerHeadFraming? headFraming = null)
        {
            if (compact)
            {
                // 说话人那一格（190×124）只看得见头。
                //
                // 系数**按体型自适应**（2026-12-04）：目标是"一个头正好填满这一格"。
                // 小学生（5.5 头身）和成年人（7 头身）的头高占比不同，
                // 固定 9 倍会让小学生只剩半张脸 —— 所以由
                // StorySpeakerService.GetHeadFraming 直接给出该体型该用的倍数。
                //
                // 没记体型的角色走默认体型（青少年），算出来约 8.9≈9，和以前基本一致。
                if (showFull)
                {
                    return 1.75;
                }

                return headFraming?.Scale ?? 9.0;
            }

            return GetVisibleStoryCharacterSlotCount() switch
            {
                <= 3 => showFull ? 2.05 : 4.4,
                4 => showFull ? 1.85 : 3.85,
                _ => showFull ? 1.7 : 3.4
            };
        }

        private static bool IsPreviewableImagePath(string? imagePath)
        {
            return !string.IsNullOrWhiteSpace(imagePath) &&
                File.Exists(imagePath) &&
                ImageSetService.Extensions.Contains(Path.GetExtension(imagePath), StringComparer.OrdinalIgnoreCase);
        }

        // ── 立绘位那几个"一直长这样"的画刷 ──────────────────────────────────
        // 预览是**每次编辑、每次切句**都要重刷的（RefreshStoryPreviewAsync），
        // 以前每次都给 6 个位 new 一遍 SolidColorBrush / RectangleGeometry —— 白扔对象，
        // 还会让合成器反复失效。这几个颜色是常量，共享一份就够。
        private static readonly SolidColorBrush StorySlotIdleBrush =
            new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        private static readonly SolidColorBrush StorySpeakerIdleBrush =
            new(Windows.UI.Color.FromArgb(34, 255, 255, 255));

        private static readonly SolidColorBrush StorySlotHoverBrush =
            new(Windows.UI.Color.FromArgb(42, 255, 255, 255));

        private static readonly SolidColorBrush StorySlotHoverBorderBrush =
            new(Microsoft.UI.Colors.White);

        // 顶部提示框那几样（2026-12-05）：和上面几个同理 —— 标签每次界面刷新都会重建，
        // 每次 new 5 个 Brush 纯属白扔。颜色是常量，共享一份。
        private static readonly SolidColorBrush StoryPortraitLabelBackgroundBrush =
            new(Windows.UI.Color.FromArgb(140, 0, 0, 0));

        private static readonly SolidColorBrush StoryPortraitLabelTextBrush =
            new(Microsoft.UI.Colors.White);

        private static readonly SolidColorBrush StoryPortraitLabelBrokenTextBrush =
            new(Windows.UI.Color.FromArgb(255, 230, 160, 60));

        private static readonly SolidColorBrush StoryPortraitLabelBrokenBorderBrush =
            new(Windows.UI.Color.FromArgb(255, 230, 160, 60));

        private static void ClipPreviewBorderToBounds(Border border)
        {
            border.SizeChanged -= StoryPreviewBorder_SizeChanged;
            border.SizeChanged += StoryPreviewBorder_SizeChanged;
            UpdatePreviewBorderClip(border, border.ActualWidth, border.ActualHeight);
        }

        private static void StoryPreviewBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is Border border)
            {
                UpdatePreviewBorderClip(border, e.NewSize.Width, e.NewSize.Height);
            }
        }

        private static void UpdatePreviewBorderClip(Border border, double width, double height)
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            // 尺寸没变就别换几何体：换一次就是一次布局 / 合成失效，
            // 而这个函数在每次预览刷新、每次 SizeChanged 上都会被调到。
            if (border.Clip is RectangleGeometry existing &&
                Math.Abs(existing.Rect.Width - width) < 0.5 &&
                Math.Abs(existing.Rect.Height - height) < 0.5)
            {
                return;
            }

            border.Clip = new RectangleGeometry
            {
                Rect = new Windows.Foundation.Rect(0, 0, width, height)
            };
        }

    }
}
