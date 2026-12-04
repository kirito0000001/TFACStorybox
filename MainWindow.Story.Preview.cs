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
                var speakerTask = SetStorySpeakerPreviewAsync(
                    row.Get("TalkChar"),
                    ParseInt(row.Get("TalkBody")),
                    ParseInt(row.Get("TalkFace")),
                    ParseInt(row.Get("TalkAdorn")),
                    ParseInt(row.Get("TalkVfx")),
                    cancellationToken);
                await Task.WhenAll(
                    backgroundTask,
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

            _storyBackgroundPreviewKey = path;
            await LoadStoryPreviewImageAsync(StoryBackgroundImage, path, StoryBackgroundPreviewDecodeWidth, cancellationToken);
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

            _storyCharacterPreviewKeys[previewSlotIndex] = previewKey;
            var grid = new Grid();
            slot.Child = grid;

            var character = ResolveStoryCharacter(characterName);
            var displayName = character?.Name ?? (string.IsNullOrWhiteSpace(characterName) ? "无角色" : characterName);
            var filterName = character is null ? null : ResolveStoryCharacterFilterName(vfxIndex);
            // 别名绑不上目标（主角色被删/改了代号）时，预览里就是一片空白 ——
            // 必须和"这位本来就没填角色"区分开，否则用户以为是自己填错了。
            var brokenLink = character is null ? null : DescribeStoryCharacterBrokenLink(character);
            var label = CreateStoryCharacterPreviewLabel(displayName, positionLabel, compact, filterName, brokenLink is not null);

            if (_currentStoryAssetLibrary is null || string.IsNullOrWhiteSpace(characterName) || character is null)
            {
                grid.Children.Add(label);
                return;
            }

            var bodyPath = CharacterLayerAssetService.GetStoryLayerPath(character, CharacterLayerKind.Cloth, bodyIndex);
            var facePath = CharacterLayerAssetService.GetStoryLayerPath(character, CharacterLayerKind.Face, faceIndex);
            var adornPath = CharacterLayerAssetService.GetStoryLayerPath(character, CharacterLayerKind.Adorn, adornIndex);
            var imagePaths = new[]
            {
                bodyPath,
                _characterLayerAssetService.IsCompatibleWithCloth(character, bodyPath, facePath, ComputeFileHash) ? facePath : null,
                _characterLayerAssetService.IsCompatibleWithCloth(character, bodyPath, adornPath, ComputeFileHash) ? adornPath : null
            };

            foreach (var imagePath in imagePaths.Where(IsPreviewableImagePath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var image = new Image
                {
                    // ⚠️ **UniformToFill 而不是 Uniform**（2026-12-04 立的规矩，别改回去）。
                    //
                    // 立绘画布是 5282×4500（宽大于高），人物只占纵向 73%，左右全是透明。
                    // 用 Uniform 的话：立绘位是竖长的 → 图按**宽度**贴进去 → 高度只占一小截
                    // → 人物在那 73% 里再缩一次 → 怎么调系数都显得小。
                    //
                    // UniformToFill 按**高度**填满（竖长容器里高度先到限），
                    // 画布整个高度都在，人物天然占满纵向 73%；
                    // 左右溢出的透明由 Border 的 Clip 裁掉，正合适。
                    Stretch = Stretch.UniformToFill,
                    VerticalAlignment = showFull ? VerticalAlignment.Bottom : VerticalAlignment.Stretch,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    // 和 GetStoryCharacterPreviewScale 同属一套：系数管多大、锚点管从哪儿长开。
                    RenderTransformOrigin = GetStoryCharacterPreviewAnchor(compact, showFull)
                };

                var scale = GetStoryCharacterPreviewScale(compact, showFull);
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
            grid.Children.Add(label);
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

        private static Border CreateStoryCharacterPreviewLabel(            string displayName,
            string positionLabel,
            bool compact,
            string? filterName,
            bool brokenLink = false)
        {
            var text = string.IsNullOrWhiteSpace(filterName)
                ? $"{displayName}\n{positionLabel}"
                : $"{displayName}\n{positionLabel}\n{filterName}";
            if (brokenLink)
            {
                text += "\n绑定失效";
            }

            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 4, 8, 4),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(148, 0, 0, 0)),
                BorderBrush = brokenLink
                    ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 230, 160, 60))
                    : null,
                BorderThickness = brokenLink ? new Thickness(1) : new Thickness(0),
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    FontSize = compact ? 11 : 14,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                }
            };
        }

        private int GetVisibleStoryCharacterSlotCount()
        {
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
        /// 立绘画布里**人物实际占的纵向区间**（0..1）。
        ///
        /// <para>数字来自立绘规整那套规范（<see cref="PortraitCanvasGuidePresets"/> +
        /// <see cref="PortraitCanvasSpec"/>）：画布 5282×4500，默认体型（青少年）头在 1050、
        /// 脚在 4340 —— <b>人物只占画布高度的 73%，左右还各有大片透明</b>。</para>
        ///
        /// <para><b>为什么预览必须知道这件事</b>：画布是 1.17:1（宽大于高），
        /// 而立绘位是竖长的。如果让整张画布参与匹配，不管怎么缩都是"按宽度贴" →
        /// 高度被压扁 → 人物在 73% 里再缩一次 → 看着永远比预期小。
        /// 只有"按人物区间来算"，调数字才有意义。</para>
        /// </summary>
        private static readonly double StoryCharacterBandTop =
            PortraitCanvasGuidePresets.Default.HeadTop / (double)PortraitCanvasSpec.Height;

        private static readonly double StoryCharacterBandBottom =
            PortraitCanvasGuidePresets.Default.FootBottom / (double)PortraitCanvasSpec.Height;

        /// <summary>
        /// 立绘的显示缩放。
        ///
        /// <para><b>2026-12-04 重做</b>：上一版只把系数从 3.15 调到 3.75，结果看着**更小** ——
        /// 因为底子用错了：<c>Stretch=Uniform</c> 让整张 5282×4500 画布按宽度塞进竖长的立绘位，
        /// 高度只剩一点点，人物又只占画布 73%，怎么放大都是在"放大一小块"。</para>
        ///
        /// <para>现在改成 <c>UniformToFill</c>（见 <see cref="SetStoryCharacterPreviewAsync"/>），
        /// 立绘位是竖长的 → 图按**高度**填满 → 画布整个高度都在，人物天然占 73%。
        /// 所以这里的系数只用来"再微调一点点"，量级回到 1 附近，不再需要 3~4 倍。</para>
        /// </summary>
        private double GetStoryCharacterPreviewScale(bool compact, bool showFull)
        {
            if (compact)
            {
                // 说话人那一列又窄又矮，填满之后还要再放大一些才看清脸。
                return showFull ? 1.15 : 1.6;
            }

            // 完整立绘：填满即可（脚要留在底部，别再裁）。
            // 上半身：稍微再放大，让头和肩占满立绘位。
            return showFull ? 1.0 : 1.25;
        }

        /// <summary>
        /// 立绘缩放的中心点（RenderTransformOrigin，0..1 相对各自那个 Border）。
        ///
        /// <para>Border 上有 <c>Clip</c>（<see cref="ClipPreviewBorderToBounds"/>），
        /// RenderTransform 不参与布局，所以放大后出界的部分会被裁掉；
        /// <b>锚点决定"放大之后看的是哪一段"</b>：可见区间（图内坐标）=
        /// <c>[y - y/scale, y + (1-y)/scale]</c>，<b>y 越小看到的位置越高</b>。</para>
        ///
        /// <para>这里锚点用**人物区间**算，不再用画布坐标 ——
        /// 这样"往高调"和"人物在哪"是同一个坐标系，不会出现
        /// "系数调大了、结果画面跑到画布上方空白里"的情况。</para>
        /// </summary>
        private static Windows.Foundation.Point GetStoryCharacterPreviewAnchor(bool compact, bool showFull)
        {
            var bandHeight = StoryCharacterBandBottom - StoryCharacterBandTop;

            if (showFull)
            {
                // 完整立绘：钉在人物脚底，放大时往上长，脚始终留在立绘位底部。
                return new Windows.Foundation.Point(0.5, StoryCharacterBandBottom);
            }

            // 上半身：锚在人物区间靠上的位置（头顶往下 25%~30%），
            // 放大后看到的是头 → 胸口这一段，视觉上就是"人要高一些"。
            var upperBodyOffset = compact ? 0.3 : 0.25;
            return new Windows.Foundation.Point(
                0.5,
                StoryCharacterBandTop + bandHeight * upperBodyOffset);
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
